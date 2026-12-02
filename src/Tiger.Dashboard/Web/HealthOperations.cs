using System.Diagnostics;
using Microsoft.Extensions.Hosting;

namespace Tiger.Dashboard.Web;

public sealed record HealthOperation(string Id, string Kind, HealthReport Report, string Content,
    string State, string Message, string? Url, DateTimeOffset AcceptedAt, string? ReusedOperationId = null);

/// <summary>Process-owned work and single-use publication snapshots, never tied to a browser request.</summary>
internal sealed class HealthOperations(TimeProvider timeProvider) : IHostedService, IDisposable
{
    private const int Capacity = 500;
    private const int SnapshotCharacterCapacity = 5_000_000;
    private readonly object _lock = new();
    private readonly Dictionary<string, HealthOperation> _operations = [];
    private readonly Dictionary<string, Task> _tasks = [];
    private readonly CancellationTokenSource _shutdown = new();

    internal Func<string, CancellationToken, Task<string>> Publisher { get; set; } = PublishAsync;

    internal Task WaitAsync(string id)
    {
        lock (_lock)
        {
            return _tasks.GetValueOrDefault(id) ?? Task.CompletedTask;
        }
    }

    public HealthOperation? LatestEvaluation(HealthReport report)
    {
        lock (_lock)
        {
            return _operations.Values.Where(operation => operation.Kind == "evaluation"
                && operation.Report.RepositoryDirectory == report.RepositoryDirectory
                && operation.Report.DefinitionDirectory == report.DefinitionDirectory).MaxBy(operation => operation.AcceptedAt);
        }
    }

    public HealthOperation? Find(string? id, HealthReport report)
    {
        lock (_lock)
        {
            return id is not null && _operations.TryGetValue(id, out var operation)
                && operation.Report.RepositoryDirectory == report.RepositoryDirectory
                && operation.Report.DefinitionDirectory == report.DefinitionDirectory ? operation : null;
        }
    }

    public HealthOperation Preview(HealthReport report, string content)
    {
        lock (_lock)
        {
            return Add(report, "gist", content, "Preview", "Nothing has been published.");
        }
    }

    public HealthOperation Evaluate(TigerRuntime runtime, HealthReport report)
    {
        lock (_lock)
        {
            var active = Active(report, "evaluation");
            if (active is not null)
            {
                return active;
            }
            var operation = Add(report, "evaluation", "", "Running", "Health evaluation is running. Reload to check progress. The current report is retained.");
            var (work, isNew) = runtime.Health.AcceptEvaluation(report.EvaluationRepository!, report.EvaluationDefinition!);
            if (!isNew)
            {
                operation = operation with { Message = "Joined the active health evaluation; no additional evaluator was started. Reload to check progress." };
                _operations[operation.Id] = operation;
            }
            _tasks[operation.Id] = CompleteEvaluationAsync(operation, work);
            return operation;
        }
    }

    public HealthOperation? Publish(TigerRuntime runtime, HealthOperation preview)
    {
        lock (_lock)
        {
            if (!_operations.TryGetValue(preview.Id, out var current))
            {
                return null;
            }
            if (current.State != "Preview")
            {
                return current;
            }
            var active = Active(current.Report, "gist");
            if (active is not null)
            {
                current = current with
                {
                    State = "Reused",
                    Message = "Another public gist publication is already active. This preview was not published; view the existing publication instead.",
                    ReusedOperationId = active.Id,
                };
                _operations[current.Id] = current;
                return current;
            }
            current = current with { State = "Running", Message = "Publishing public gist. Reload to check progress." };
            _operations[current.Id] = current;
            _tasks[current.Id] = Task.Run(async () =>
            {
                try
                {
                    var url = await Publisher(current.Content, _shutdown.Token);
                    if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != "https" || uri.Host != "gist.github.com"
                        || uri.UserInfo.Length != 0)
                    {
                        throw new InvalidOperationException("GitHub did not return a valid HTTPS gist URL. Check your gists before retrying; publication may have succeeded.");
                    }
                    Finish(current, "Succeeded", "Public gist published.", url);
                }
                catch (Exception ex)
                {
                    var message = ex is OperationCanceledException
                        ? "Publication interrupted by shutdown. Check your gists before retrying; publication may have succeeded."
                        : ex.Message;
                    runtime.ServiceLog.Error("Health", $"Public gist publication failed: {message}");
                    Finish(current, "Failed", message);
                }
            });
            return current;
        }
    }

    private async Task CompleteEvaluationAsync(HealthOperation operation, Task<HealthEvaluationResult> work)
    {
        var result = await work;
        Finish(operation, result.Succeeded ? "Succeeded" : "Failed", result.Message);
    }

    private void Finish(HealthOperation operation, string state, string message, string? url = null)
    {
        lock (_lock)
        {
            _operations[operation.Id] = operation with { State = state, Message = message, Url = url };
        }
    }

    private HealthOperation? Active(HealthReport report, string kind) => _operations.Values.FirstOrDefault(operation =>
        operation.Report.RepositoryDirectory == report.RepositoryDirectory && operation.Report.DefinitionDirectory == report.DefinitionDirectory
        && operation.Kind == kind && operation.State == "Running");

    private HealthOperation Add(HealthReport report, string kind, string content, string state, string message)
    {
        while (_operations.Count >= Capacity || _operations.Values.Sum(operation => operation.Content.Length) + content.Length > SnapshotCharacterCapacity)
        {
            var oldest = _operations.Values.Where(operation => operation.State != "Running").MinBy(operation => operation.AcceptedAt)
                ?? throw new InvalidOperationException("The health operation registry is full. Wait for active work to finish.");
            _operations.Remove(oldest.Id);
            _tasks.Remove(oldest.Id);
        }
        var operation = new HealthOperation(Guid.NewGuid().ToString("N"), kind, report, content, state, message, null, timeProvider.GetUtcNow());
        _operations.Add(operation.Id, operation);
        return operation;
    }

    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    public void Dispose() => _shutdown.Dispose();

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        await _shutdown.CancelAsync();
        Task[] tasks;
        lock (_lock)
        {
            // Evaluations are stopped and awaited by HealthAgentService, after this hosted service.
            tasks = _tasks.Where(pair => _operations[pair.Key].Kind == "gist").Select(pair => pair.Value).ToArray();
        }
        await Task.WhenAll(tasks).WaitAsync(cancellationToken);
    }

    private static async Task<string> PublishAsync(string content, CancellationToken ct)
    {
        using var process = new Process
        {
            StartInfo = new ProcessStartInfo("gh")
            {
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
                ArgumentList = { "gist", "create", "--public", "--filename", "health.md", "-" },
            },
        };
        process.Start();
        using var registration = ct.Register(() =>
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        });
        var output = process.StandardOutput.ReadToEndAsync(ct);
        var error = process.StandardError.ReadToEndAsync(ct);
        await process.StandardInput.WriteAsync(content.AsMemory(), ct);
        process.StandardInput.Close();
        await process.WaitForExitAsync(ct);
        var stdout = await output;
        var stderr = await error;
        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException($"gh gist create failed (exit {process.ExitCode}): {stderr.Trim()}. Check your gists before retrying.");
        }
        return stdout.Trim();
    }
}
