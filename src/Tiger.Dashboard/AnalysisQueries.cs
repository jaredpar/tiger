using System.Text.RegularExpressions;

namespace Tiger.Dashboard;

/// <summary>
/// One known-issue entry of a known-issue analysis. <see cref="Label"/> and <see cref="Url"/>
/// are set when the issue can be linked; otherwise <see cref="Text"/> is the whole line.
/// </summary>
public sealed record KnownIssueLine(string Text, string? Label = null, string? Url = null);

/// <summary>
/// The readable portion of an analysis log. <see cref="Content"/> holds at most the requested
/// number of characters; <see cref="IsTruncated"/> says whether more follows.
/// </summary>
public sealed record AnalysisLogContent(AnalysisLogState State, string Content = "", bool IsTruncated = false, long SizeBytes = 0, string? Error = null);

public enum AnalysisLogState
{
    /// <summary>The analysis has no log path recorded.</summary>
    None,
    /// <summary>A log path is recorded but the file no longer exists.</summary>
    Missing,
    /// <summary>The log path is outside Tiger's analysis log directory, so it is not served.</summary>
    OutsideLogDirectory,
    /// <summary>The file exists but could not be read.</summary>
    Unreadable,
    Available,
}

/// <summary>
/// Analysis presentation rules shared by the another process and the web command center:
/// diagnosis recovery, known-issue parsing, list previews and log access.
/// </summary>
public static partial class AnalysisQueries
{
    public const int PreviewLength = 80;
    public const int LogDisplayLimit = 10_000;
    private const string KnownBuildErrorPrefix = "[Known Build Error]";

    /// <summary>
    /// The full diagnosis. Older analyses stored only the first 500 characters (plus "...");
    /// those are recovered from the log's transcript when it is still available.
    /// </summary>
    public static string? GetDiagnosisSummary(BuildAnalysisInfo analysis)
    {
        var summary = analysis.DiagnosisSummary;

        // Recover from the transcript, not the prompt (which also contains a Diagnosis heading).
        if (summary is { Length: 503 } && summary.EndsWith("...", StringComparison.Ordinal)
            && AnalysisQueries.ReadLog(analysis.LogPath, maxCharacters: null) is { State: AnalysisLogState.Available } content)
        {
            var log = content.Content.ReplaceLineEndings("\n");
            const string transcriptHeading = "\n## Transcript\n";
            var transcriptIndex = log.IndexOf(transcriptHeading, StringComparison.Ordinal);
            if (transcriptIndex >= 0)
            {
                var transcript = log[(transcriptIndex + transcriptHeading.Length)..];
                var diagnosis = BuildAnalysisService.ParseResponse(transcript).DiagnosisSummary;
                if (diagnosis is not null
                    && diagnosis.StartsWith(summary[..500].ReplaceLineEndings("\n"), StringComparison.Ordinal))
                {
                    return diagnosis;
                }
            }
        }

        return summary;
    }

    /// <summary>
    /// The one-line list preview of a diagnosis, or null when there is none.
    /// </summary>
    public static string? GetPreview(string? diagnosisSummary)
    {
        if (diagnosisSummary is null)
        {
            return null;
        }

        var firstLine = StripKnownBuildErrorPrefix(diagnosisSummary.Split('\n')[0].Trim());
        return firstLine.Length > PreviewLength ? firstLine[..(PreviewLength - 3)] + "..." : firstLine;
    }

    /// <summary>
    /// Parses a known-issue diagnosis into one entry per non-empty line. Handles the current
    /// <c>[repo#n](url): title</c> format and the older <c>#n: title</c> format, whose repository
    /// is looked up in the known_issues table. Either may carry the "Matches known issue(s):"
    /// prefix on its first line.
    /// </summary>
    public static List<KnownIssueLine> ParseKnownIssues(TigerDatabase db, string diagnosisSummary)
    {
        var lines = new List<KnownIssueLine>();
        foreach (var rawLine in diagnosisSummary.Split('\n'))
        {
            var line = rawLine.Trim();
            if (line.Length == 0)
            {
                continue;
            }

            line = MatchesPrefixRegex().Replace(line, "", 1);
            var match = NewFormatRegex().Match(line);
            if (match.Success)
            {
                lines.Add(new KnownIssueLine(
                    StripKnownBuildErrorPrefix(match.Groups["title"].Value),
                    $"{match.Groups["repo"].Value}#{match.Groups["num"].Value}",
                    match.Groups["url"].Value));
                continue;
            }

            var oldMatch = OldFormatRegex().Match(line);
            if (oldMatch.Success && int.TryParse(oldMatch.Groups["num"].Value, out var issueNumber))
            {
                var title = StripKnownBuildErrorPrefix(oldMatch.Groups["title"].Value);
                var repo = db.WithCommand(cmd =>
                {
                    cmd.CommandText = "SELECT repository FROM known_issues WHERE issue_number = @num LIMIT 1";
                    cmd.Parameters.AddWithValue("@num", issueNumber);
                    using var reader = cmd.ExecuteReader();
                    return reader.Read() ? reader.GetString(0) : null;
                });

                lines.Add(repo is null
                    ? new KnownIssueLine($"#{issueNumber}: {title}")
                    : new KnownIssueLine(title, $"{repo}#{issueNumber}", $"https://github.com/{repo}/issues/{issueNumber}"));
                continue;
            }

            lines.Add(new KnownIssueLine(StripKnownBuildErrorPrefix(line)));
        }

        return lines;
    }

    /// <summary>
    /// Strips the "[Known Build Error]" prefix from issue titles.
    /// </summary>
    public static string StripKnownBuildErrorPrefix(string text)
    {
        var trimmed = text.TrimStart();
        if (trimmed.StartsWith(KnownBuildErrorPrefix, StringComparison.OrdinalIgnoreCase))
        {
            return trimmed[KnownBuildErrorPrefix.Length..].TrimStart();
        }

        return text;
    }

    /// <summary>
    /// Reads up to <paramref name="maxCharacters"/> of an analysis log (all of it when null).
    /// When <paramref name="logDirectory"/> is given, only files beneath it are read.
    /// </summary>
    public static AnalysisLogContent ReadLog(string? logPath, int? maxCharacters, string? logDirectory = null)
    {
        if (string.IsNullOrEmpty(logPath))
        {
            return new(AnalysisLogState.None);
        }

        if (logDirectory is not null && !IsUnder(logPath, logDirectory))
        {
            return new(AnalysisLogState.OutsideLogDirectory);
        }

        if (!File.Exists(logPath))
        {
            return new(AnalysisLogState.Missing);
        }

        try
        {
            var size = new FileInfo(logPath).Length;
            using var reader = new StreamReader(logPath);
            if (maxCharacters is not { } max)
            {
                return new(AnalysisLogState.Available, reader.ReadToEnd(), false, size);
            }

            var buffer = new char[max + 1];
            var read = reader.ReadBlock(buffer, 0, buffer.Length);
            return read > max
                ? new(AnalysisLogState.Available, new string(buffer, 0, max), true, size)
                : new(AnalysisLogState.Available, new string(buffer, 0, read), false, size);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new(AnalysisLogState.Unreadable, Error: ex.Message);
        }
    }

    private static bool IsUnder(string path, string directory)
    {
        var fullPath = Path.GetFullPath(path);
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory)) + Path.DirectorySeparatorChar;
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        return fullPath.StartsWith(root, comparison);
    }

    [GeneratedRegex(@"^Matches known issue\(s\):\s*")]
    private static partial Regex MatchesPrefixRegex();

    // New format: [repo#number](url): title
    [GeneratedRegex(@"^\[(?<repo>[^\]]+)#(?<num>\d+)\]\((?<url>[^)]+)\):\s*(?<title>.+)$")]
    private static partial Regex NewFormatRegex();

    // Old format: #number: title
    [GeneratedRegex(@"^#(?<num>\d+):\s*(?<title>.+)$")]
    private static partial Regex OldFormatRegex();
}
