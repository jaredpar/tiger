using Microsoft.Extensions.Hosting;

namespace Tiger.Dashboard.Web;

public sealed record FailureGistOperation(string Id, string TestName, FailureIdentity? Identity, string Content,
    string State, string Message, string? Url, DateTimeOffset AcceptedAt, string? ReusedOperationId = null);

/// <summary>
/// Single-use secret gist snapshots of test failures. Publication is process-owned and never tied
/// to a browser request; at most one publication per test name runs at a time.
/// </summary>
internal sealed class FailureGistOperations(TimeProvider timeProvider) : IHostedService, IDisposable
{
    public const int PublicationLimit = 1_000_000;
    private const int Capacity = 500;
    private const int SnapshotCharacterCapacity = 5_000_000;
    private readonly object _lock = new();
    private readonly Dictionary<string, FailureGistOperation> _operations = [];
    private readonly Dictionary<string, Task> _tasks = [];
    private readonly CancellationTokenSource _shutdown = new();

    internal Func<string, CancellationToken, Task<string>> Publisher { get; set; } = GistPublisher.Create("test-failure.md", isPublic: false);

    internal Task WaitAsync(string id)
    {
        lock (_lock)
        {
            return _tasks.GetValueOrDefault(id) ?? Task.CompletedTask;
        }
    }

    public FailureGistOperation? Find(string? id, string testName, FailureIdentity? identity)
    {
        lock (_lock)
        {
            return id is not null && _operations.TryGetValue(id, out var operation)
                && operation.TestName == testName && operation.Identity == identity ? operation : null;
        }
    }

    public FailureGistOperation Preview(string testName, FailureIdentity? identity, string content)
    {
        lock (_lock)
        {
            while (_operations.Count >= Capacity || _operations.Values.Sum(item => item.Content.Length) + content.Length > SnapshotCharacterCapacity)
            {
                var oldest = _operations.Values.Where(item => item.State != "Running").MinBy(item => item.AcceptedAt)
                    ?? throw new InvalidOperationException("The gist operation registry is full. Wait for active publications to finish.");
                _operations.Remove(oldest.Id);
                _tasks.Remove(oldest.Id);
            }
            var operation = new FailureGistOperation(Guid.NewGuid().ToString("N"), testName, identity, content,
                "Preview", "Nothing has been published.", null, timeProvider.GetUtcNow());
            _operations.Add(operation.Id, operation);
            return operation;
        }
    }

    public FailureGistOperation? Publish(TigerRuntime runtime, FailureGistOperation preview)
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
            var active = _operations.Values.FirstOrDefault(item => item.TestName == current.TestName && item.State == "Running");
            if (active is not null)
            {
                current = current with
                {
                    State = "Reused",
                    Message = "Another secret gist publication for this test is already active. This preview was not published; view the existing publication instead.",
                    ReusedOperationId = active.Id,
                };
                _operations[current.Id] = current;
                return current;
            }
            current = current with { State = "Running", Message = "Publishing secret gist. Reload to check progress." };
            _operations[current.Id] = current;
            var running = current;
            _tasks[current.Id] = Task.Run(async () =>
            {
                try
                {
                    var url = await Publisher(running.Content, _shutdown.Token);
                    if (!GistPublisher.IsGistUrl(url))
                    {
                        throw new InvalidOperationException(GistPublisher.InvalidUrlMessage);
                    }
                    Finish(running, "Succeeded", "Secret gist published. Anyone with the link can read it.", url);
                }
                catch (Exception ex)
                {
                    var message = ex is OperationCanceledException
                        ? "Publication interrupted by shutdown. Check your gists before retrying; publication may have succeeded."
                        : ex.Message;
                    runtime.ServiceLog.Error("Tests", $"Secret gist publication failed: {message}");
                    Finish(running, "Failed", message);
                }
            });
            return current;
        }
    }

    private void Finish(FailureGistOperation operation, string state, string message, string? url = null)
    {
        lock (_lock)
        {
            _operations[operation.Id] = operation with { State = state, Message = message, Url = url };
        }
    }

    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    public void Dispose() => _shutdown.Dispose();

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        await _shutdown.CancelAsync();
        Task[] tasks;
        lock (_lock)
        {
            tasks = [.. _tasks.Values];
        }
        await Task.WhenAll(tasks).WaitAsync(cancellationToken);
    }
}
