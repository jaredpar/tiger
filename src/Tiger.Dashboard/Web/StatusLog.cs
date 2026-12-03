using System.Globalization;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;
using Tiger.Dashboard.Web.Components;

namespace Tiger.Dashboard.Web;

/// <summary>
/// The Status area (OPS-1): the page, its polling endpoint and its script. Both read the
/// shared runtime's <see cref="ServiceLog"/>; nothing here starts or stops services.
/// </summary>
internal static class StatusLog
{
    public const string PagePath = "/status";
    public const string EntriesPath = "/status/entries";
    public const string ScriptPath = "/status.js";
    public const string LevelParameter = "level";
    public const string SearchParameter = "q";
    public const string ProblemsPagePath = $"{PagePath}?{LevelParameter}=warning&{LevelParameter}=error";

    // Pre-dropdown links used ?filter=problems; it still selects Warning and Error.
    private const string LegacyFilterParameter = "filter";
    private const string LegacyProblemsFilter = "problems";

    private static readonly string[] ReadMethods = [HttpMethods.Get, HttpMethods.Head];
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private static readonly Lazy<byte[]> Script = new(() => WebShell.LoadResource("Tiger.Dashboard.Web.status.js"));

    public static void MapStatus(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapMethods(PagePath, ReadMethods, (TigerRuntimeHostedService runtimeHost, HttpContext context) =>
        {
            var log = runtimeHost.Runtime?.ServiceLog;
            return new RazorComponentResult<StatusPage>(new Dictionary<string, object?>
            {
                [nameof(StatusPage.Snapshot)] = log?.GetEntriesAfter(0),
                [nameof(StatusPage.TimeZone)] = log?.LocalTimeZone ?? TimeZoneInfo.Local,
                [nameof(StatusPage.Filter)] = ParseFilter(context.Request.Query),
            })
            {
                StatusCode = log is null ? StatusCodes.Status503ServiceUnavailable : StatusCodes.Status200OK,
            };
        });

        endpoints.MapMethods(EntriesPath, ReadMethods, (TigerRuntimeHostedService runtimeHost, HttpContext context) =>
        {
            var log = runtimeHost.Runtime?.ServiceLog;
            if (log is null)
            {
                return Results.Text("service log not available yet\n", statusCode: StatusCodes.Status503ServiceUnavailable);
            }

            var afterValues = context.Request.Query["after"];
            long after = 0;
            if (afterValues.Count > 1 || (afterValues.Count == 1 && !TryParseSequence(afterValues[0], out after)))
            {
                return Results.Text("invalid after: expected a non-negative integer sequence number\n", statusCode: StatusCodes.Status400BadRequest);
            }

            return Results.Json(ToResponse(log.GetEntriesAfter(after), log.LocalTimeZone), JsonOptions);
        });

        endpoints.MapMethods($"{PagePath}/{{**rest}}", ReadMethods, (HttpContext context) => WebShell.NotFound(context.Request.Path.Value ?? PagePath));
        endpoints.MapMethods(ScriptPath, ReadMethods, () => Results.Bytes(Script.Value, "text/javascript; charset=utf-8"));
    }

    public static string LevelName(ServiceLogLevel level) => level.ToString().ToLowerInvariant();

    /// <summary>
    /// Reads the page's filter. Without <c>level</c> every level is shown; with it, only the
    /// listed levels are (unknown values are ignored, so <c>?level=none</c> shows no level).
    /// <c>q</c> is a case-insensitive substring of the service or message.
    /// </summary>
    public static StatusFilter ParseFilter(IQueryCollection query)
    {
        var levelValues = query[LevelParameter];
        IEnumerable<ServiceLogLevel> levels = StatusFilter.AllLevels;
        if (levelValues.Count > 0)
        {
            levels = StatusFilter.AllLevels.Where(l => levelValues.Any(v => string.Equals(v, LevelName(l), StringComparison.OrdinalIgnoreCase)));
        }
        else if (string.Equals(query[LegacyFilterParameter], LegacyProblemsFilter, StringComparison.OrdinalIgnoreCase))
        {
            levels = [ServiceLogLevel.Warning, ServiceLogLevel.Error];
        }

        return new StatusFilter(levels.ToHashSet(), (query[SearchParameter].FirstOrDefault() ?? "").Trim());
    }

    public static string FormatTimestamp(ServiceLogEntry entry) =>
        entry.Timestamp.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);

    public static string FormatTime(ServiceLogEntry entry, TimeZoneInfo timeZone) =>
        TimeZoneInfo.ConvertTimeFromUtc(entry.Timestamp, timeZone).ToString("HH:mm:ss", CultureInfo.InvariantCulture);

    private static bool TryParseSequence(string? value, out long sequence) =>
        long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out sequence);

    private static EntriesResponse ToResponse(ServiceLogSnapshot snapshot, TimeZoneInfo timeZone) => new(
        snapshot.InstanceId,
        snapshot.OldestSequence,
        snapshot.LatestSequence,
        ServiceLog.MaxEntries,
        snapshot.Entries.Select(e => new EntryResponse(
            e.Sequence,
            FormatTimestamp(e),
            FormatTime(e, timeZone),
            LevelName(e.Level),
            e.Service,
            e.Message)).ToList());

    /// <summary>
    /// <c>GET /status/entries</c> response. <see cref="Oldest"/> and <see cref="Latest"/> let the
    /// client detect evicted entries; a changed <see cref="LogId"/> means the process restarted.
    /// </summary>
    internal sealed record EntriesResponse(string LogId, long Oldest, long Latest, int Capacity, IReadOnlyList<EntryResponse> Entries);

    internal sealed record EntryResponse(long Sequence, string Timestamp, string Time, string Level, string Service, string Message);
}

/// <summary>
/// The Status page's level selection and search text.
/// </summary>
public sealed record StatusFilter(IReadOnlySet<ServiceLogLevel> Levels, string Search)
{
    public static IReadOnlyList<ServiceLogLevel> AllLevels { get; } = Enum.GetValues<ServiceLogLevel>();

    public bool MatchesSearch(ServiceLogEntry entry) =>
        Search.Length == 0
        || entry.Service.Contains(Search, StringComparison.OrdinalIgnoreCase)
        || entry.Message.Contains(Search, StringComparison.OrdinalIgnoreCase);

    public bool Shows(ServiceLogEntry entry) => Levels.Contains(entry.Level) && MatchesSearch(entry);

    /// <summary>
    /// Text of the Levels dropdown button: "All", "None" or the selected levels in order.
    /// </summary>
    public string LevelsSummary =>
        Levels.Count == AllLevels.Count ? "All"
        : Levels.Count == 0 ? "None"
        : string.Join(", ", AllLevels.Where(Levels.Contains));
}
