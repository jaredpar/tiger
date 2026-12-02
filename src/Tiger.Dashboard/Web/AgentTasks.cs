using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;

namespace Tiger.Dashboard.Web;

internal sealed record AgentCommandResult(int ExitCode, string Output, string Error);

/// <summary>Live GitHub commands; Tiger tracking is queried separately from SQLite.</summary>
internal sealed class AgentTasks
{
    internal const string Fields = "id,name,state,repository,createdAt,updatedAt,pullRequestNumber,pullRequestUrl,pullRequestState";
    internal Func<IReadOnlyList<string>, CancellationToken, Task<AgentCommandResult>> Run { get; set; } = RunAsync;

    public async Task<IReadOnlyList<AgentTaskInfo>> ListAsync(CancellationToken ct)
    {
        var output = await ExecuteAsync(["agent-task", "list", "--json", Fields, "--limit", "30"], ct);
        var tasks = JsonSerializer.Deserialize<List<AgentTaskInfo>>(output);
        if (tasks is null || tasks.Count > 30 || tasks.Any(task => task is null || !ValidId(task.Id)))
        {
            throw new JsonException("Invalid agent task list.");
        }
        return tasks;
    }

    public async Task<AgentTaskInfo?> FindAsync(string id, CancellationToken ct)
    {
        var output = await ExecuteAsync(["agent-task", "view", id, "--json", Fields], ct);
        var task = JsonSerializer.Deserialize<AgentTaskInfo>(output);
        if (task is not null && !string.Equals(task.Id, id, StringComparison.OrdinalIgnoreCase))
        {
            throw new JsonException("Agent task identity did not match the requested session.");
        }
        return task;
    }

    public Task<string> LogsAsync(AgentTaskInfo task, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(task.Repository))
        {
            throw new InvalidOperationException("GitHub did not return a repository for this task, so logs cannot be requested.");
        }
        return ExecuteAsync(["agent-task", "view", task.Id!, "--log", "-R", task.Repository], ct);
    }

    public static bool ValidId(string? id) => id is { Length: > 0 and <= 256 }
        && id[0] != '-' && id.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');

    public async Task<string> CreateAsync(string file, string repository, CancellationToken ct)
    {
        var output = await ExecuteAsync(["agent-task", "create", "-F", file, "-R", repository], ct);
        return AgentPrompts.ExtractSessionId(output)
            ?? throw new InvalidOperationException("GitHub did not return a session ID. Submission may have succeeded.");
    }

    private async Task<string> ExecuteAsync(IReadOnlyList<string> arguments, CancellationToken ct)
    {
        var result = await Run(arguments, ct);
        if (result.ExitCode != 0)
        {
            var error = result.Error.Trim();
            if (error.Length > 4_000)
            {
                error = error[..4_000] + " (truncated)";
            }
            throw new InvalidOperationException($"gh agent-task failed (exit {result.ExitCode}). "
                + (error.Length == 0 ? "No error details were returned. Check gh authentication and agent-task support." : error));
        }
        return result.Output;
    }

    private static Task<AgentCommandResult> RunAsync(IReadOnlyList<string> arguments, CancellationToken ct) =>
        RunProcessAsync("gh", arguments, ct);

    internal static async Task<AgentCommandResult> RunProcessAsync(string executable, IReadOnlyList<string> arguments, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        using var process = new Process
        {
            StartInfo = new ProcessStartInfo(executable)
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            },
        };
        foreach (var argument in arguments)
        {
            process.StartInfo.ArgumentList.Add(argument);
        }
        process.StartInfo.Environment["GH_PROMPT_DISABLED"] = "1";
        process.StartInfo.Environment["GH_PAGER"] = "cat";
        try
        {
            process.Start();
        }
        catch (Win32Exception ex)
        {
            throw new InvalidOperationException("Could not start gh. Install the GitHub CLI and make it available on the Tiger server's PATH.", ex);
        }
        try
        {
            var output = process.StandardOutput.ReadToEndAsync(timeout.Token);
            var error = process.StandardError.ReadToEndAsync(timeout.Token);
            await Task.WhenAll(output, error, process.WaitForExitAsync(timeout.Token));
            return new(process.ExitCode, await output, await error);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new InvalidOperationException("gh agent-task timed out after 30 seconds. The external operation's outcome is unknown.");
        }
        finally
        {
            if (!process.HasExited)
            {
                try
                {
                    process.Kill(entireProcessTree: true);
                }
                catch (InvalidOperationException) when (process.HasExited)
                {
                    // The command exited between the check and cancellation.
                }
                await process.WaitForExitAsync(CancellationToken.None);
            }
        }
    }
}
