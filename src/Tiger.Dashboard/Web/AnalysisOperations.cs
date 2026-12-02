namespace Tiger.Dashboard.Web;

/// <summary>
/// An analysis requested from the web command center (RUN-6). <see cref="Full"/> distinguishes
/// force-full analysis (which skips the known-issue check) from a normal request.
/// </summary>
public sealed record AnalysisOperation(string Organization, int BuildId, bool Full, DateTimeOffset AcceptedAt)
{
    public string ModeLabel => Full ? "Force full analysis" : "Analysis";
}

public enum AnalysisProgressState
{
    /// <summary>No analysis exists and none is queued.</summary>
    NotAnalyzed,
    /// <summary>Waiting in the analysis queue.</summary>
    Queued,
    Running,
    Succeeded,
    /// <summary>The failure matched known issues, so no AI diagnosis was run.</summary>
    KnownIssue,
    Failed,
    /// <summary>The stored analysis is pending/running but no work is in progress (Tiger stopped mid-analysis).</summary>
    Interrupted,
}

/// <summary>
/// The observable state of a build's analysis: the service's in-memory work, the stored
/// result and the web request that started it (if any).
/// </summary>
public sealed record AnalysisProgress(AnalysisProgressState State, AnalysisOperation? Operation, string Message)
{
    public bool IsActive => State is AnalysisProgressState.Queued or AnalysisProgressState.Running;

    public string StateLabel => State switch
    {
        AnalysisProgressState.NotAnalyzed => "Not analyzed",
        AnalysisProgressState.Queued => "Queued",
        AnalysisProgressState.Running => "Running",
        AnalysisProgressState.Succeeded => "Complete",
        AnalysisProgressState.KnownIssue => "Known issue",
        AnalysisProgressState.Failed => "Failed",
        AnalysisProgressState.Interrupted => "Interrupted",
        _ => State.ToString(),
    };

    public string StateClass => State switch
    {
        AnalysisProgressState.Succeeded or AnalysisProgressState.KnownIssue => "result result-succeeded",
        AnalysisProgressState.Failed or AnalysisProgressState.Interrupted => "result result-failed",
        AnalysisProgressState.Queued or AnalysisProgressState.Running => "result result-partial",
        _ => "result",
    };

    /// <summary>
    /// Derives the state. Accepted work is reported from the service while it is queued or
    /// running, then from the stored result once the service has finished with it.
    /// </summary>
    public static AnalysisProgress Describe(AnalysisWorkState work, BuildAnalysisInfo? analysis, AnalysisOperation? operation)
    {
        var mode = operation?.ModeLabel ?? "Analysis";
        return work switch
        {
            AnalysisWorkState.Queued => new(AnalysisProgressState.Queued, operation,
                $"{mode} is waiting in the analysis queue. Reload this page to check progress."),
            AnalysisWorkState.Running => new(AnalysisProgressState.Running, operation,
                $"{mode} is running. Reload this page to check progress."),
            _ => analysis?.Status switch
            {
                null when operation is not null => new(AnalysisProgressState.Failed, operation,
                    $"{mode} finished without a result. The build may no longer be in Tiger's cache."),
                null => new(AnalysisProgressState.NotAnalyzed, null, "This build has not been analyzed."),
                "complete" => new(AnalysisProgressState.Succeeded, operation, $"{mode} completed."),
                "skipped" => new(AnalysisProgressState.KnownIssue, operation,
                    $"{mode} completed: the failure matches known issues, so no AI diagnosis was run."),
                "failed" => new(AnalysisProgressState.Failed, operation, $"{mode} failed. The error is shown below."),
                "pending" or "running" => new(AnalysisProgressState.Interrupted, operation,
                    $"{mode} did not finish: it was {analysis.Status} when Tiger stopped. Re-run it to try again."),
                var status => new(AnalysisProgressState.Failed, operation, $"Unknown analysis status '{status}'."),
            },
        };
    }
}

/// <summary>
/// The RUN-6 registry for analysis requests made through the web command center. It records the
/// latest request per build (in memory, not persisted) and makes sure a build is never queued
/// again while its analysis is queued or running. The work itself runs on the runtime's
/// <see cref="BuildAnalysisService"/>, independent of browser requests.
/// </summary>
internal sealed class AnalysisOperations(TimeProvider timeProvider)
{
    public const int Capacity = 500;

    private readonly object _lock = new();
    private readonly Dictionary<(string Organization, int BuildId), AnalysisOperation> _operations = [];

    /// <summary>
    /// Why analysis cannot be queued right now, or null when it can.
    /// </summary>
    public static string? UnavailableReason(TigerRuntime runtime) =>
        runtime.Analysis.IsRunning ? null : "The analysis service is not running, so analysis cannot be queued.";

    public AnalysisOperation? Find(string organization, int buildId)
    {
        lock (_lock)
        {
            return _operations.GetValueOrDefault((organization, buildId));
        }
    }

    public AnalysisProgress GetProgress(TigerRuntime runtime, string organization, int buildId, BuildAnalysisInfo? analysis) =>
        AnalysisProgress.Describe(runtime.Analysis.GetWorkState(organization, buildId), analysis, Find(organization, buildId));

    /// <summary>
    /// Queues the build unless its analysis is already queued or running, in which case the
    /// existing work is reused and <c>IsNew</c> is false. The existing operation is null when
    /// that work was not requested from the web (for example automatic post-ingestion analysis).
    /// </summary>
    public (AnalysisOperation? Operation, bool IsNew) Accept(TigerRuntime runtime, string organization, int buildId, bool full)
    {
        lock (_lock)
        {
            if (!runtime.Analysis.TryRequestAnalysis(organization, buildId, full))
            {
                return (_operations.GetValueOrDefault((organization, buildId)), false);
            }

            var operation = new AnalysisOperation(organization, buildId, full, timeProvider.GetUtcNow());
            _operations[(organization, buildId)] = operation;
            if (_operations.Count > Capacity)
            {
                var oldest = _operations.MinBy(pair => pair.Value.AcceptedAt).Key;
                _operations.Remove(oldest);
            }

            return (operation, true);
        }
    }
}
