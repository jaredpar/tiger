using Spectre.Console;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Tiger.Dashboard;

/// <summary>
/// Metadata describing the process that owns a Tiger data directory. Written to the
/// <c>tiger.owner.json</c> sidecar purely to improve conflict messages.
/// </summary>
public sealed record TigerOwnerInfo(
    [property: JsonPropertyName("pid")] int Pid,
    [property: JsonPropertyName("mode")] string Mode,
    [property: JsonPropertyName("url")] string? Url,
    [property: JsonPropertyName("startedAt")] DateTimeOffset StartedAt)
{
    public const string DashboardMode = "dashboard";
    public const string ServeMode = "serve";
    public const string PollMode = "poll";

    public static TigerOwnerInfo ForCurrentProcess(string mode, string? url = null) =>
        new(Environment.ProcessId, mode, url, DateTimeOffset.UtcNow);
}

/// <summary>
/// Process-ownership guard: one service owner per data directory. The owner holds
/// <c>tiger.lock</c> open exclusively for its lifetime; the OS releases it on exit or
/// crash, so there is no stale-lock recovery. The lock is authoritative; the
/// <c>tiger.owner.json</c> sidecar is best effort.
/// </summary>
public sealed class TigerOwnershipLock : IDisposable
{
    public const string LockFileName = "tiger.lock";
    public const string OwnerFileName = "tiger.owner.json";

    private static readonly JsonSerializerOptions s_jsonOptions = new() { WriteIndented = true };

    private readonly FileStream _lockStream;
    private readonly string _ownerPath;
    private bool _disposed;

    public string DataDirectory { get; }
    public TigerOwnerInfo Owner { get; private set; }

    private TigerOwnershipLock(FileStream lockStream, string dataDirectory, TigerOwnerInfo owner)
    {
        _lockStream = lockStream;
        DataDirectory = dataDirectory;
        Owner = owner;
        _ownerPath = Path.Combine(dataDirectory, OwnerFileName);
    }

    /// <summary>
    /// Tries to take ownership of <paramref name="dataDirectory"/>. On conflict returns
    /// false and an actionable message describing the current owner.
    /// </summary>
    public static bool TryAcquire(string dataDirectory, TigerOwnerInfo owner, out TigerOwnershipLock? ownershipLock, out string? error)
    {
        Directory.CreateDirectory(dataDirectory);
        var lockPath = Path.Combine(dataDirectory, LockFileName);

        FileStream stream;
        try
        {
            stream = new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }
        catch (IOException)
        {
            ownershipLock = null;
            error = FormatConflict(dataDirectory, ReadOwner(dataDirectory));
            return false;
        }

        ownershipLock = new TigerOwnershipLock(stream, dataDirectory, owner);
        ownershipLock.WriteOwner();
        error = null;
        return true;
    }

    /// <summary>
    /// Acquires ownership or prints the conflict as an error and returns null.
    /// </summary>
    public static TigerOwnershipLock? AcquireOrReport(IAnsiConsole console, string dataDirectory, TigerOwnerInfo owner)
    {
        if (TryAcquire(dataDirectory, owner, out var ownershipLock, out var error))
        {
            return ownershipLock;
        }

        console.MarkupLine($"[red]Error:[/] {Markup.Escape(error!)}");
        return null;
    }

    /// <summary>
    /// Reads the sidecar metadata, or null when it is missing or unreadable.
    /// </summary>
    public static TigerOwnerInfo? ReadOwner(string dataDirectory)
    {
        try
        {
            // Diagnostics must not block an owner publishing its bound URL or removing the sidecar.
            using var stream = new FileStream(Path.Combine(dataDirectory, OwnerFileName),
                FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var owner = JsonSerializer.Deserialize<TigerOwnerInfo>(stream, s_jsonOptions);
            return owner is { Pid: > 0 } && !string.IsNullOrWhiteSpace(owner.Mode) ? owner : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    internal static string FormatConflict(string dataDirectory, TigerOwnerInfo? owner)
    {
        if (owner is null)
        {
            return $"Another Tiger process already owns {dataDirectory} (owner details unavailable). Stop it before starting dashboard or running dashboard reset.";
        }

        var details = owner.Url is null ? $"PID {owner.Pid}" : $"PID {owner.Pid}, {owner.Url}";
        return $"Tiger {owner.Mode} ({details}) already owns {dataDirectory}. Stop it before starting dashboard or running dashboard reset.";
    }

    private void WriteOwner()
    {
        try
        {
            File.WriteAllText(_ownerPath, JsonSerializer.Serialize(Owner, s_jsonOptions));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Best effort: the lock, not the sidecar, is authoritative.
        }
    }

    internal void UpdateUrl(string url)
    {
        Owner = Owner with { Url = url };
        WriteOwner();
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;

        // Remove the sidecar while still holding the lock so a new owner never loses its metadata.
        try
        {
            File.Delete(_ownerPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }

        _lockStream.Dispose();
    }
}
