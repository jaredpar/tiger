using Microsoft.Data.Sqlite;

namespace Tiger.Dashboard;

public static class Investigation
{
    public static void ApplyKindFilter(string? kindPattern, List<string> where, string prColumnExpr = "b.pr_number")
    {
        if (kindPattern is null)
        {
            return;
        }
        if (kindPattern.Equals("pr", StringComparison.OrdinalIgnoreCase))
        {
            where.Add($"{prColumnExpr} IS NOT NULL");
        }
        else if (kindPattern.Equals("ci", StringComparison.OrdinalIgnoreCase))
        {
            where.Add($"{prColumnExpr} IS NULL");
        }
    }

    public static (string Pattern, bool IsExact) ToSqlPattern(string input)
    {
        if (input.EndsWith('!'))
        {
            return (input[..^1], true);
        }

        var pattern = input.Replace("*", "%");
        if (!pattern.Contains('%'))
        {
            pattern = $"%{pattern}%";
        }
        return (pattern, false);
    }

    /// <summary>
    /// Applies a comma-separated list of patterns against a column, adding the resulting
    /// clause(s) to <paramref name="where"/> and any needed parameters to <paramref name="cmd"/>.
    /// Each comma-separated token is matched with <see cref="ToSqlPattern"/>. A token prefixed
    /// with <c>!</c> excludes matches (e.g. <c>!Serialization</c>); tokens without the prefix
    /// include matches. Include tokens are combined with OR, exclude tokens are combined with AND NOT.
    /// </summary>
    public static void ApplyMultiPattern(SqliteCommand cmd, List<string> where, string columnExpr,
        string rawPattern, string paramPrefix)
    {
        var includeClauses = new List<string>();
        var excludeClauses = new List<string>();
        var tokens = rawPattern.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var index = 0;
        foreach (var token in tokens)
        {
            var isExclude = token.StartsWith('!');
            var value = isExclude ? token[1..] : token;
            if (value.Length == 0)
            {
                continue;
            }

            var (pattern, isExact) = ToSqlPattern(value);
            var paramName = $"@{paramPrefix}{index++}";
            var clause = isExact ? $"{columnExpr} = {paramName}" : $"{columnExpr} LIKE {paramName}";
            cmd.Parameters.AddWithValue(paramName, pattern);

            if (isExclude)
            {
                excludeClauses.Add($"NOT ({clause})");
            }
            else
            {
                includeClauses.Add(clause);
            }
        }

        if (includeClauses.Count > 0)
        {
            where.Add("(" + string.Join(" OR ", includeClauses) + ")");
        }
        where.AddRange(excludeClauses);
    }

    public static string SimplifyBranch(string branch)
    {
        if (branch.StartsWith("refs/heads/", StringComparison.Ordinal))
        {
            return branch["refs/heads/".Length..];
        }
        if (branch.StartsWith("refs/pull/", StringComparison.Ordinal))
        {
            return branch["refs/pull/".Length..];
        }
        return branch;
    }

    /// <summary>
    /// Data model for test failure detail rendering.
    /// </summary>
    public record TestDetailInfo(
        string TestName, string Org, string Project,
        int BuildId, string RunName, int BuildCount,
        string? ErrorMessage, string? StackTrace,
        string? HelixJobName, string? HelixWorkItemName,
        List<(string Name, string? Uri)>? HelixFiles = null,
        bool IsHelixDeadletter = false,
        int? HelixExitCode = null,
        List<string>? Branches = null,
        HelixDetail? Helix = null);

    /// <summary>
    /// Loads test detail info from the database.
    /// </summary>
    public static TestDetailInfo? LoadTestDetail(TigerDatabase db, string? org, string? project, string testName,
        FailureIdentity? occurrence = null)
    {
        var detail = TestQueries.GetOccurrence(db, testName, occurrence, org, project);
        if (detail is null)
        {
            return null;
        }

        return LoadFailureDetail(db, detail, org, project);
    }

    public static TestDetailInfo LoadFailureDetail(TigerDatabase db, FailureOccurrence detail,
        string? org = null, string? project = null)
    {
        var testName = detail.TestName;
        var (buildCount, branches) = TestQueries.Statistics(db, testName, org, project);

        var helix = detail.HelixJob is null ? null : HelixQueries.Load(db, detail.HelixJob, detail.HelixWorkItem);
        var helixFiles = helix is { Files.Count: > 0 } ? helix.Files.Select(file => (file.Name ?? "unknown", file.Uri)).ToList() : null;

        return new TestDetailInfo(testName, detail.Identity.Organization, detail.Identity.Project,
            detail.Build.BuildId, detail.RunName, buildCount,
            detail.Error, detail.Stack, detail.HelixJob, detail.HelixWorkItem, helixFiles,
            helix?.IsDeadletter ?? false, helix?.ExitCode, branches, helix);
    }

    internal static string? GetBuildRepository(TigerDatabase db, string organization, int buildId) =>
        db.WithCommand(cmd =>
        {
            cmd.CommandText = """
                SELECT repository_name FROM builds
                WHERE organization = @org AND build_id = @buildId
                """;
            cmd.Parameters.AddWithValue("@org", organization);
            cmd.Parameters.AddWithValue("@buildId", buildId);
            return cmd.ExecuteScalar() as string;
        });

    internal static string BuildTestAgentContext(TestDetailInfo info, string repoName,
        IReadOnlyList<BuildSummary>? builds = null)
    {
        var buildUrl = $"https://dev.azure.com/{Uri.EscapeDataString(info.Org)}/{Uri.EscapeDataString(info.Project)}/_build/results?buildId={info.BuildId}";

        // Build the context markdown (everything except instructions)
        static void AppendContext(System.Text.StringBuilder sb, TestDetailInfo info, string repoName, string buildUrl)
        {
            sb.AppendLine("## Failure Details");
            sb.AppendLine();
            sb.AppendLine($"- **Test:** `{info.TestName}`");
            sb.AppendLine($"- **Repository:** {repoName}");
            sb.AppendLine($"- **Build:** [#{info.BuildId}]({buildUrl})");
            sb.AppendLine($"- **Run:** {info.RunName}");
            sb.AppendLine($"- **Failed in:** {info.BuildCount} build(s)");
            if (info.HelixJobName is not null)
            {
                sb.AppendLine($"- **Helix Job:** `{info.HelixJobName}`");
            }
            if (info.HelixWorkItemName is not null)
            {
                sb.AppendLine($"- **Helix Work Item:** `{info.HelixWorkItemName}`");
            }
            sb.AppendLine();

            if (info.ErrorMessage is not null)
            {
                sb.AppendLine("## Error Message");
                sb.AppendLine();
                sb.AppendLine("```");
                sb.AppendLine(info.ErrorMessage);
                sb.AppendLine("```");
                sb.AppendLine();
            }

            if (info.StackTrace is not null)
            {
                sb.AppendLine("## Stack Trace");
                sb.AppendLine();
                sb.AppendLine("```");
                sb.AppendLine(info.StackTrace);
                sb.AppendLine("```");
                sb.AppendLine();
            }
        }

        var preview = new System.Text.StringBuilder();
        AppendContext(preview, info, repoName, buildUrl);
        if (builds is not null)
        {
            preview.AppendLine("## Builds With This Failure");
            preview.AppendLine();
            preview.AppendLine($"Latest {builds.Count} of {info.BuildCount} failing build(s) across all sources:");
            preview.AppendLine();
            foreach (var build in builds)
            {
                var url = BuildQueries.AzdoBuildUrl(build.Organization, build.Project, build.BuildId);
                var branch = build.PrNumber is { } pr ? $"PR #{pr}" : SimplifyBranch(build.SourceBranch);
                var finished = build.FinishTime is null ? "" : $" — finished {build.FinishTime}";
                preview.AppendLine($"- [{build.Organization}/{build.Project} #{build.BuildId}]({url}) — {build.DefinitionName} — {branch}{finished}");
            }
            preview.AppendLine();
        }
        return preview.ToString();
    }
}
