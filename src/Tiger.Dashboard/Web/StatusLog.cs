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
    public const string FilterParameter = "filter";
    public const string AllFilter = "all";
    public const string ProblemsFilter = "problems";
    public const string ProblemsPagePath = $"{PagePath}?{FilterParameter}={ProblemsFilter}";

    private static readonly string[] ReadMethods = [HttpMethods.Get, HttpMethods.Head];
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private static readonly Lazy<byte[]> Script = new(() => WebShell.LoadResource("Tiger.Dashboard.Web.status.js"));

    public static void MapStatus(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapMethods(PagePath, ReadMethods, (TigerRuntimeHostedService runtimeHost, HttpContext context) =>
        {
            var log = runtimeHost.Runtime?.ServiceLog;
            var problemsOnly = string.Equals(context.Request.Query[FilterParameter], ProblemsFilter, StringComparison.OrdinalIgnoreCase);
            return new RazorComponentResult<StatusPage>(new Dictionary<string, object?>
            {
                [nameof(StatusPage.Snapshot)] = log?.GetEntriesAfter(0),
                [nameof(StatusPage.TimeZone)] = log?.LocalTimeZone ?? TimeZoneInfo.Local,
                [nameof(StatusPage.ProblemsOnly)] = problemsOnly,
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
