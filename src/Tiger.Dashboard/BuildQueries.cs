using Microsoft.Data.Sqlite;

namespace Tiger.Dashboard;

/// <summary>
/// One cached build as shown in a build list (BLD-1).
/// </summary>
public sealed record BuildSummary(
    string Organization, string Project, int BuildId, string BuildNumber,
    string DefinitionName, string? Result, string SourceBranch,
    int? PrNumber, string? FinishTime, string IngestionStatus,
    int DefinitionId, string? RepositoryName)
{
    /// <summary>
    /// True once tests, timeline issues and Helix data have all been ingested, so their
    /// absence means "no failures" rather than "not known yet".
    /// </summary>
    public bool IsIngestionComplete => IngestionStatus == BuildQueries.IngestionComplete;
}

/// <summary>
/// A cached build plus the ingestion bookkeeping shown on the build detail (BLD-3).
/// </summary>
public sealed record BuildRecord(
    BuildSummary Summary, int IngestionAttempts, string? IngestionLastError, string? IngestionNextRetryTime);

public sealed record FailedTestRow(string RunName, string Title, string Error, int RunId, int ResultId);

public sealed record HelixFailureRow(string JobName, string? WorkItemName, string? State, int? ExitCode, bool IsDeadletter, string? ConsoleUri = null);

public sealed record TimelineIssue(string Job, string Record, string Type, string Message, string? LogUrl);

/// <summary>
/// Build queries shared by the console build browser and the web Builds pages so both read the
/// same cached data the same way.
/// </summary>
internal static class BuildQueries
{
    public const string IngestionComplete = "complete";

    /// <summary>
    /// The build list shows at most this many of the most recently finished cached builds.
    /// </summary>
    public const int ListLimit = 50;

    public const int FailedTestLimit = 50;

    public const int HelixFailureLimit = 15;

    public static List<BuildSummary> ListBuilds(TigerDatabase db, BuildFilter filter, int limit = ListLimit,
        Action<SqliteCommand, List<string>>? additionalConditions = null)
    {
        return db.WithCommand(cmd =>
        {
            var where = new List<string>();
            filter.AddConditions(cmd, where);
            additionalConditions?.Invoke(cmd, where);
            var whereClause = where.Count > 0 ? "WHERE " + string.Join(" AND ", where) : "";

            cmd.CommandText = $"""
                SELECT b.organization, b.project, b.build_id, b.build_number, b.definition_name,
                       b.result, b.source_branch, b.pr_number, b.finish_time,
                       b.ingestion_status,
                       b.definition_id, b.repository_name
                FROM builds b
                {whereClause}
                ORDER BY b.finish_time DESC, b.ingested_at DESC, b.organization, b.project, b.build_id DESC
                LIMIT @limit
                """;
            cmd.Parameters.AddWithValue("@limit", limit);

            var builds = new List<BuildSummary>();
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                builds.Add(new BuildSummary(
                    reader.GetString(0),
                    reader.GetString(1),
                    reader.GetInt32(2),
                    reader.GetString(3),
                    reader.GetString(4),
                    reader.IsDBNull(5) ? null : reader.GetString(5),
                    reader.GetString(6),
                    reader.IsDBNull(7) ? null : reader.GetInt32(7),
                    reader.IsDBNull(8) ? null : reader.GetString(8),
                    reader.GetString(9),
                    reader.GetInt32(10),
                    reader.IsDBNull(11) ? null : reader.GetString(11)));
            }
            return builds;
        });
    }

    /// <summary>
    /// True when any build is cached; distinguishes "nothing ingested yet" from "no matches".
    /// </summary>
    public static bool HasBuilds(TigerDatabase db) =>
        db.WithCommand(cmd =>
        {
            cmd.CommandText = "SELECT EXISTS (SELECT 1 FROM builds)";
            return Convert.ToInt64(cmd.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture) != 0;
        });

    /// <summary>
    /// Returns the cached build, or null when it is not (or no longer) in the cache, for example
    /// after retention removed it.
    /// </summary>
    public static BuildRecord? GetBuild(TigerDatabase db, string organization, string project, int buildId)
    {
        return db.WithCommand(cmd =>
        {
            cmd.CommandText = """
                SELECT build_number, definition_name, result, source_branch, pr_number, finish_time,
                       ingestion_status, definition_id, repository_name,
                       ingestion_attempts, ingestion_last_error, ingestion_next_retry_time
                FROM builds
                WHERE organization = @org AND project = @proj AND build_id = @buildId
                """;
            cmd.Parameters.AddWithValue("@org", organization);
            cmd.Parameters.AddWithValue("@proj", project);
            cmd.Parameters.AddWithValue("@buildId", buildId);

            using var reader = cmd.ExecuteReader();
            if (!reader.Read())
            {
                return null;
            }

            var summary = new BuildSummary(
                organization,
                project,
                buildId,
                reader.GetString(0),
                reader.GetString(1),
                reader.IsDBNull(2) ? null : reader.GetString(2),
                reader.GetString(3),
                reader.IsDBNull(4) ? null : reader.GetInt32(4),
                reader.IsDBNull(5) ? null : reader.GetString(5),
                reader.GetString(6),
                reader.GetInt32(7),
                reader.IsDBNull(8) ? null : reader.GetString(8));
            return new BuildRecord(
                summary,
                reader.GetInt32(9),
                reader.IsDBNull(10) ? null : reader.GetString(10),
                reader.IsDBNull(11) ? null : reader.GetString(11));
        });
    }

    public static (string Title, string Author)? GetPullRequest(TigerDatabase db, string repository, int prNumber)
    {
        return db.WithCommand<(string Title, string Author)?>(cmd =>
        {
            cmd.CommandText = "SELECT title, author FROM pull_requests WHERE repository = @repo AND pr_number = @pr";
            cmd.Parameters.AddWithValue("@repo", repository);
            cmd.Parameters.AddWithValue("@pr", prNumber);
            using var reader = cmd.ExecuteReader();
            if (reader.Read() && !reader.IsDBNull(0))
            {
                return (reader.GetString(0), reader.IsDBNull(1) ? string.Empty : reader.GetString(1));
            }
            return null;
        });
    }

    /// <summary>
    /// Names of jobs with cached error issues. Only meaningful once ingestion is complete.
    /// </summary>
    public static List<string> GetFailedJobs(TigerDatabase db, string organization, int buildId)
    {
        return db.WithCommand(cmd =>
        {
            cmd.CommandText = """
                SELECT DISTINCT parent_name
                FROM build_timeline_issues
                WHERE organization = @org AND build_id = @buildId
                  AND parent_name IS NOT NULL AND issue_type = 'error'
                ORDER BY parent_name
                """;
            cmd.Parameters.AddWithValue("@org", organization);
            cmd.Parameters.AddWithValue("@buildId", buildId);

            var names = new List<string>();
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                names.Add(reader.GetString(0));
            }

            return names;
        });
    }

    public static List<TimelineIssue> GetTimelineIssues(TigerDatabase db, string organization, int buildId) =>
        db.WithCommand(cmd =>
        {
            cmd.CommandText = """
                SELECT CASE WHEN record_type = 'Job' THEN record_name ELSE COALESCE(parent_name, record_name) END AS job,
                       record_name, issue_type, issue_message, log_url
                FROM build_timeline_issues
                WHERE organization = @org AND build_id = @id
                ORDER BY job, record_name, issue_type, rowid
                """;
            cmd.Parameters.AddWithValue("@org", organization);
            cmd.Parameters.AddWithValue("@id", buildId);
            using var reader = cmd.ExecuteReader();
            var issues = new List<TimelineIssue>();
            while (reader.Read())
            {
                issues.Add(new(reader.GetString(0), reader.GetString(1), reader.GetString(2),
                    reader.GetString(3), reader.IsDBNull(4) ? null : reader.GetString(4)));
            }
            return issues;
        });

    /// <summary>
    /// Failed test results ordered by run and title, capped at <paramref name="limit"/>. Only
    /// meaningful once ingestion is complete.
    /// </summary>
    public static List<FailedTestRow> GetFailedTests(TigerDatabase db, string organization, string project, int buildId, int limit = FailedTestLimit)
    {
        return db.WithCommand(cmd =>
        {
            cmd.CommandText = """
                SELECT r.run_name, tr.test_case_title, tr.error_message, tr.run_id, tr.result_id
                FROM test_results tr
                JOIN test_runs r ON tr.organization = r.organization AND tr.project = r.project AND tr.run_id = r.run_id
                WHERE r.organization = @org AND r.project = @proj AND r.build_id = @buildId
                      AND tr.outcome = 'Failed'
                ORDER BY r.run_name, tr.run_id, tr.test_case_title, tr.result_id
                LIMIT @limit
                """;
            cmd.Parameters.AddWithValue("@org", organization);
            cmd.Parameters.AddWithValue("@proj", project);
            cmd.Parameters.AddWithValue("@buildId", buildId);
            cmd.Parameters.AddWithValue("@limit", limit);

            var tests = new List<FailedTestRow>();
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                tests.Add(new FailedTestRow(reader.GetString(0), reader.GetString(1),
                    reader.IsDBNull(2) ? string.Empty : reader.GetString(2), reader.GetInt32(3), reader.GetInt32(4)));
            }
            return tests;
        });
    }

    public static int CountFailedTests(TigerDatabase db, string organization, string project, int buildId)
    {
        return db.WithCommand(cmd =>
        {
            cmd.CommandText = """
                SELECT COUNT(*)
                FROM test_results tr
                JOIN test_runs r ON tr.organization = r.organization AND tr.project = r.project AND tr.run_id = r.run_id
                WHERE r.organization = @org AND r.project = @proj AND r.build_id = @buildId
                      AND tr.outcome = 'Failed'
                """;
            cmd.Parameters.AddWithValue("@org", organization);
            cmd.Parameters.AddWithValue("@proj", project);
            cmd.Parameters.AddWithValue("@buildId", buildId);
            return Convert.ToInt32(cmd.ExecuteScalar());
        });
    }

    /// <summary>
    /// Helix work items behind failed test results, capped at <paramref name="limit"/>.
    /// </summary>
    public static List<HelixFailureRow> GetFailedHelixItems(TigerDatabase db, string organization, string project, int buildId, int limit = HelixFailureLimit)
    {
        return db.WithCommand(cmd =>
        {
            cmd.CommandText = """
                SELECT DISTINCT tr.helix_job_name, tr.helix_work_item_name, hw.state, hw.exit_code, hw.is_deadletter, hw.console_output_uri
                FROM test_results tr
                JOIN test_runs trn ON tr.organization = trn.organization
                    AND tr.project = trn.project AND tr.run_id = trn.run_id
                LEFT JOIN helix_work_items hw ON tr.helix_job_name = hw.job_name
                    AND tr.helix_work_item_name = hw.work_item_name
                WHERE trn.organization = @org AND trn.project = @proj AND trn.build_id = @buildId
                  AND tr.outcome = 'Failed'
                  AND tr.helix_job_name IS NOT NULL
                ORDER BY tr.helix_job_name, tr.helix_work_item_name
                LIMIT @limit
                """;
            cmd.Parameters.AddWithValue("@org", organization);
            cmd.Parameters.AddWithValue("@proj", project);
            cmd.Parameters.AddWithValue("@buildId", buildId);
            cmd.Parameters.AddWithValue("@limit", limit);

            var items = new List<HelixFailureRow>();
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                items.Add(new HelixFailureRow(
                    reader.GetString(0),
                    reader.IsDBNull(1) ? null : reader.GetString(1),
                    reader.IsDBNull(2) ? null : reader.GetString(2),
                    reader.IsDBNull(3) ? null : reader.GetInt32(3),
                    !reader.IsDBNull(4) && reader.GetInt32(4) != 0,
                    reader.IsDBNull(5) ? null : reader.GetString(5)));
            }
            return items;
        });
    }

    public static string AzdoBuildUrl(string organization, string project, int buildId) =>
        $"https://dev.azure.com/{Uri.EscapeDataString(organization)}/{Uri.EscapeDataString(project)}/_build/results?buildId={buildId}";

    public static string AzdoOrganizationUrl(string organization) =>
        $"https://dev.azure.com/{Uri.EscapeDataString(organization)}";

    public static string AzdoProjectUrl(string organization, string project) =>
        $"{AzdoOrganizationUrl(organization)}/{Uri.EscapeDataString(project)}";

    public static string GitHubProfileUrl(string author) =>
        $"https://github.com/{Uri.EscapeDataString(author)}";

    public static string PullRequestUrl(string repository, int prNumber) =>
        $"https://github.com/{repository}/pull/{prNumber}";
}
