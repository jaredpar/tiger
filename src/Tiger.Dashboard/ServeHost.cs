using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Connections;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Spectre.Console;
using Microsoft.AspNetCore.DataProtection;
using System.Net;
using Tiger.Dashboard.Web;

namespace Tiger.Dashboard;

/// <summary>
/// Builds and runs the in-process web host for <c>dashboard</c>. <see cref="Build"/> is
/// the single place the pipeline is composed so tests can host the same pipeline in
/// memory with <c>UseTestServer</c>.
/// </summary>
internal static class ServeHost
{
    public const int DefaultPort = 5199;
    public const string ReadinessPath = "/ready";

    public static string GetUrl(int port) => $"http://127.0.0.1:{port}";

    /// <summary>
    /// Composes the serve pipeline. Kestrel listens only on 127.0.0.1:<paramref name="port"/>.
    /// The host is built with no configuration sources and without Kestrel configuration
    /// binding, so ASPNETCORE_URLS, appsettings or launch settings cannot widen the binding.
    /// <paramref name="configureEndpoints"/> is a test hook for mapping extra endpoints behind
    /// the same middleware and request protections.
    /// </summary>
    public static WebApplication Build(
        int port,
        Func<IServiceProvider, TigerRuntime> runtimeFactory,
        Action<IWebHostBuilder>? configureWebHost = null,
        Action<WebApplication>? configureEndpoints = null,
        string? cookieName = null,
        string? sessionName = null)
    {
        var builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions
        {
            ApplicationName = typeof(ServeHost).Assembly.GetName().Name,
            ContentRootPath = AppContext.BaseDirectory,
        });

        builder.WebHost.UseKestrelCore();
        builder.WebHost.ConfigureKestrel(options => options.Listen(IPAddress.Loopback, port));
        builder.WebHost.UseSetting(WebHostDefaults.PreferHostingUrlsKey, "false");
        builder.Services.AddRoutingCore();
        builder.Services.AddRazorComponents();
        builder.Services.AddAntiforgery(options =>
        {
            if (cookieName is not null)
            {
                options.Cookie.Name = cookieName;
            }
        });
        // Keys live only in memory: tokens are per process, and nothing is written to the user profile.
        builder.Services.AddDataProtection().UseEphemeralDataProtectionProvider();
        builder.Services.Configure<ConsoleLifetimeOptions>(options => options.SuppressStatusMessages = true);

        builder.Services.AddSingleton(runtimeFactory);
        builder.Services.AddSingleton<TigerRuntimeHostedService>();
        builder.Services.TryAddSingleton(TimeProvider.System);
        builder.Services.AddSingleton<BuildPrioritizer>();
        builder.Services.AddSingleton<AnalysisOperations>();
        builder.Services.AddSingleton<HealthOperations>();
        builder.Services.AddSingleton<FailureGistOperations>();
        builder.Services.AddSingleton<AgentTasks>();
        builder.Services.AddSingleton<AgentSubmissions>();
        builder.Services.AddSingleton<ConfigurationOperations>();
        builder.Services.AddSingleton(new DashboardWebContext(sessionName));
        builder.Services.AddHostedService(sp => sp.GetRequiredService<TigerRuntimeHostedService>());
        builder.Services.AddHostedService(sp => sp.GetRequiredService<HealthOperations>());
        builder.Services.AddHostedService(sp => sp.GetRequiredService<FailureGistOperations>());
        builder.Services.AddHostedService(sp => sp.GetRequiredService<AgentSubmissions>());

        configureWebHost?.Invoke(builder.WebHost);

        var app = builder.Build();

        app.UseSecurityHeaders();
        app.UseServerErrorPage();
        app.UseHostAndMethodFiltering(port);
        app.UseMutationProtection();
        app.UseRouting();
        // Global mutation protection already validated every POST; this also lets later
        // form-binding endpoints, which require the antiforgery middleware, run.
        app.UseAntiforgery();

        app.MapGet(ReadinessPath, (TigerRuntimeHostedService runtimeHost) =>
            runtimeHost.IsReady
                ? Results.Text("ready\n")
                : Results.Text("not ready\n", statusCode: StatusCodes.Status503ServiceUnavailable));
        app.MapWebShell();
        configureEndpoints?.Invoke(app);

        return app;
    }

    /// <summary>
    /// Runs <c>dashboard</c>: ownership lock, then bind, then runtime start (via the hosted
    /// adapter). Every failure releases what was acquired. Returns the process exit code.
    /// </summary>
    public static async Task<int> RunAsync(
        IAnsiConsole console,
        string dataDirectory,
        int port,
        Func<IServiceProvider, TigerRuntime> runtimeFactory,
        CancellationToken ct,
        Action<IWebHostBuilder>? configureWebHost = null,
        DashboardSession? session = null)
    {
        var url = GetUrl(port);
        var owner = TigerOwnerInfo.ForCurrentProcess(TigerOwnerInfo.DashboardMode, port == 0 ? null : url);
        var ownershipLock = TigerOwnershipLock.AcquireOrReport(console, dataDirectory, owner);
        if (ownershipLock is null)
        {
            return 1;
        }

        using (ownershipLock)
        {
            if (session is not null)
            {
                try
                {
                    port = session.Initialize(port);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
                {
                    console.WriteLine($"Error: Could not initialize session '{session.Name}': {ex.Message}");
                    return 1;
                }
            }

            if (StartupChecks.CheckConfiguration(console, dataDirectory) is int configExit)
            {
                return configExit;
            }
            var resetCommand = session is null ? "dashboard reset" : $"dashboard reset --session {session.Name}";
            if (StartupChecks.CheckDatabaseSchema(console, dataDirectory, resetCommand) is int schemaExit)
            {
                return schemaExit;
            }

            await using var app = Build(port, runtimeFactory, configureWebHost, cookieName: session?.CookieName, sessionName: session?.Name);
            string address;
            try
            {
                await app.StartAsync(ct);
                address = app.Services.GetRequiredService<Microsoft.AspNetCore.Hosting.Server.IServer>()
                    .Features.Get<IServerAddressesFeature>()?.Addresses.FirstOrDefault()
                    ?? throw new InvalidOperationException("The server did not publish its listening address.");
                port = new Uri(address).Port;
                if (session is not null)
                {
                    session.RememberPort(port);
                }
                ownershipLock.UpdateUrl(address);
            }
            catch (Exception ex)
            {
                console.MarkupLine($"[red]Error:[/] {Markup.Escape(DescribeStartFailure(ex, port, session?.Name))}");
                await StopQuietlyAsync(app);
                return 1;
            }

            if (session is not null)
            {
                console.WriteLine($"Session: {session.Name}");
            }
            console.MarkupLine($"Tiger is serving at [bold]{Markup.Escape(address)}[/]");
            console.MarkupLine($"Data directory: {Markup.Escape(dataDirectory)}");
            console.MarkupLine("Press Ctrl+C to stop.");

            await app.WaitForShutdownAsync(ct);

            console.MarkupLine("Dashboard stopped.");
            return 0;
        }
    }

    internal static string DescribeStartFailure(Exception ex, int port, string? sessionName = null)
    {
        if (ex is IOException { InnerException: AddressInUseException })
        {
            var command = sessionName is null ? "dashboard" : $"dashboard --session {sessionName}";
            return $"Port {port} on 127.0.0.1 is already in use. Stop the process using it or choose another port with `{command} --port <n>`.";
        }

        return $"Failed to start dashboard on {GetUrl(port)}: {ex.Message}";
    }

    private static async Task StopQuietlyAsync(WebApplication app)
    {
        try
        {
            await app.StopAsync();
        }
        catch (Exception)
        {
            // The original start failure has already been reported.
        }
    }
}

/// <summary>
/// The single hosted-service adapter for <see cref="TigerRuntime"/>. The runtime is
/// resolved and started in <see cref="StartedAsync"/>, which runs only after every
/// hosted service (including the web server) started, so a busy port never creates
/// or starts workers. Host shutdown stops the runtime.
/// </summary>
internal sealed class TigerRuntimeHostedService(IServiceProvider services) : IHostedLifecycleService
{
    private TigerRuntime? _runtime;

    public bool IsReady => _runtime?.IsRunning == true;

    public TigerRuntime? Runtime => _runtime;

    public Task StartingAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public async Task StartedAsync(CancellationToken cancellationToken)
    {
        _runtime = services.GetRequiredService<TigerRuntime>();
        await _runtime.StartAsync();
    }

    public Task StoppingAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        if (_runtime is not null)
        {
            await _runtime.StopAsync();
        }
    }

    public Task StoppedAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
