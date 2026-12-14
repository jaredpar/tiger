using Microsoft.Extensions.Hosting;

namespace Tiger.Dashboard.Web;

public sealed record AgentTaskDraft(string Target, string Repository, string AgentName, string Title,
    string Context, bool RequireInstructions, string ReturnPath, bool AllBuilds = false);

public sealed record AgentSubmission(string Id, AgentTaskDraft Draft, string Prompt, string FilePath,
    string State, string Message, DateTimeOffset ReviewedAt, DateTimeOffset? AcceptedAt = null,
    DateTimeOffset? FinishedAt = null, string? SessionId = null, string? ReusedId = null);

/// <summary>Single-use reviews and host-owned submissions, independent of browser requests.</summary>
internal sealed class AgentSubmissions(AgentTasks agents, TimeProvider timeProvider) : IHostedService, IDisposable
{
    private readonly object _lock = new();
    private readonly Dictionary<string, AgentSubmission> _entries = [];
    private readonly Dictionary<string, Task> _tasks = [];
    private readonly CancellationTokenSource _shutdown = new();
    private bool _stopping;

    public AgentSubmission? Find(string id)
    {
        lock (_lock)
        {
            return _entries.GetValueOrDefault(id);
        }
    }

    public AgentSubmission Review(TigerRuntime runtime, AgentTaskDraft draft, string instructions)
    {
        var prompt = AgentPrompts.BuildPrompt(draft.Title, draft.Context, instructions);
        if (prompt.Length > 1_000_000)
        {
            throw new InvalidOperationException("The final prompt exceeds 1,000,000 characters. Nothing was submitted.");
        }
        lock (_lock)
        {
            if (_stopping)
            {
                throw new InvalidOperationException("Tiger is shutting down. Nothing was submitted.");
            }
            while (_entries.Count >= 500 || _entries.Values.Sum(entry => entry.Prompt.Length) + prompt.Length > 5_000_000)
            {
                var oldest = _entries.Values.FirstOrDefault(entry => entry.State != "Running")
                    ?? throw new InvalidOperationException("The task review registry is full. Wait for active submissions to finish.");
                _entries.Remove(oldest.Id);
                _tasks.Remove(oldest.Id);
            }
            var id = Guid.NewGuid().ToString("N");
            var directory = Path.Combine(runtime.Context.ConfigDirectory, "agent-tasks");
            Directory.CreateDirectory(directory);
            var file = Path.Combine(directory, $"{id}.md");
            File.WriteAllText(file, prompt);
            var entry = new AgentSubmission(id, draft, prompt, file, "Review", "Nothing has been submitted.", timeProvider.GetUtcNow());
            _entries.Add(id, entry);
            return entry;
        }
    }

    public AgentSubmission? Cancel(string id)
    {
        lock (_lock)
        {
            if (!_entries.TryGetValue(id, out var entry) || entry.State != "Review")
            {
                return entry;
            }
            return Update(entry with { State = "Canceled", Message = "Review canceled. Nothing was submitted." });
        }
    }

    /// <summary>
    /// Consumes the review and waits for GitHub to create the task. The work uses the host shutdown
    /// token rather than the request's, so a browser disconnect never interrupts an in-flight create.
    /// </summary>
    public async Task<AgentSubmission?> SubmitAsync(TigerRuntime runtime, string id)
    {
        Task work;
        lock (_lock)
        {
            if (!_entries.TryGetValue(id, out var entry) || entry.State != "Review")
            {
                return entry;
            }
            if (_stopping || !runtime.IsRunning)
            {
                return Update(entry with { State = "Failed", Message = "Tiger is stopping. Nothing was submitted. Start a new review after restarting." });
            }
            var active = _entries.Values.FirstOrDefault(other => other.Draft.Target == entry.Draft.Target && other.State == "Running");
            if (active is not null)
            {
                return Update(entry with { State = "Reused", ReusedId = active.Id,
                    Message = "A submission for this context is already running. This reviewed prompt was not submitted; view the existing submission." });
            }
            entry = Update(entry with { State = "Running", AcceptedAt = timeProvider.GetUtcNow(),
                Message = "Submitting reviewed task to GitHub." });
            work = _tasks[id] = Task.Run(() => CreateAsync(runtime, entry));
        }
        await work;
        return Find(id);
    }

    private async Task CreateAsync(TigerRuntime runtime, AgentSubmission entry)
    {
        string? session = null;
        try
        {
            if (await File.ReadAllTextAsync(entry.FilePath, _shutdown.Token) != entry.Prompt)
            {
                throw new InvalidOperationException("The saved prompt changed after review. Nothing was submitted.");
            }
            session = await agents.CreateAsync(entry.FilePath, entry.Draft.Repository, _shutdown.Token);
            runtime.Database.InsertAgentTask(session, entry.Draft.Repository, entry.Draft.AgentName, entry.FilePath);
            Finish(entry with { State = "Succeeded", SessionId = session, Message = "Agent task created and tracked by Tiger." });
        }
        catch (Exception ex)
        {
            var detail = ex is OperationCanceledException ? "Submission interrupted by server shutdown." : ex.Message;
            if (detail.Length > 4_000)
            {
                detail = detail[..4_000] + " (truncated)";
            }
            var message = detail + (session is null
                ? " Check GitHub before starting a new review; the external task may have been created. This confirmation will not retry."
                : " The task was created, but Tiger tracking failed. Do not resubmit. This confirmation will not retry.");
            runtime.ServiceLog.Error("Agents", message);
            Finish(entry with { State = "Failed", SessionId = session, Message = message });
        }
    }

    private AgentSubmission Update(AgentSubmission entry) => _entries[entry.Id] =
        entry.State is "Review" or "Running" ? entry : entry with { FinishedAt = timeProvider.GetUtcNow() };

    private void Finish(AgentSubmission entry)
    {
        lock (_lock)
        {
            Update(entry);
        }
    }

    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        Task[] tasks;
        lock (_lock)
        {
            _stopping = true;
            tasks = _tasks.Values.ToArray();
        }
        await _shutdown.CancelAsync();
        await Task.WhenAll(tasks).WaitAsync(cancellationToken);
    }

    public void Dispose() => _shutdown.Dispose();
}
