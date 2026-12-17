using Microsoft.Data.Sqlite;

namespace Tiger.Dashboard;

public sealed record FailureIdentity(string Organization, string Project, int RunId, int ResultId);

public sealed record FailureSummary(string TestName, int BuildCount, int SourceCount);

public sealed record FailureOccurrence(
    FailureIdentity Identity, string TestName, BuildSummary Build, string RunName,
    string? Error, string? Stack, string? HelixJob, string? HelixWorkItem,
    string? RepositoryType, string? SourceVersion);

/// <summary>
/// Failure identity is the exact title across sources. An occurrence is keyed by source,
/// run and result, never by title or a representative source.
/// </summary>
internal static class TestQueries
{
    public const int ListLimit = 50;
    public const int HistoryLimit = 30;

    private const string Joins = """
        FROM test_results tr
        JOIN test_runs r ON tr.organization = r.organization AND tr.project = r.project AND tr.run_id = r.run_id
        JOIN builds b ON r.organization = b.organization AND r.project = b.project AND r.build_id = b.build_id
        """;

    public static List<FailureSummary> List(TigerDatabase db, TestFilter filter) => db.WithCommand(cmd =>
    {
        var where = new List<string> { "tr.outcome = 'Failed'" };
        filter.AddConditions(cmd, where);
        cmd.CommandText = $"""
            SELECT test_case_title, COUNT(DISTINCT organization || char(0) || build_id),
                   COUNT(DISTINCT organization || char(0) || project)
            FROM (
                SELECT DISTINCT tr.test_case_title, b.organization, b.project, b.build_id
                {Joins}
                WHERE {string.Join(" AND ", where)}
            )
            GROUP BY test_case_title
            ORDER BY 2 DESC, test_case_title
            LIMIT {ListLimit}
            """;
        var rows = new List<FailureSummary>();
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            rows.Add(new(reader.GetString(0), reader.GetInt32(1), reader.GetInt32(2)));
        }
        return rows;
    });

    public static FailureOccurrence? GetOccurrence(TigerDatabase db, string name, FailureIdentity? identity = null,
        string? organization = null, string? project = null) => db.WithCommand(cmd =>
    {
        var where = Conditions(cmd, name, organization, project);
        if (identity is not null)
        {
            where.Add("tr.organization = @occOrg AND tr.project = @occProject AND tr.run_id = @run AND tr.result_id = @result");
            cmd.Parameters.AddWithValue("@occOrg", identity.Organization);
            cmd.Parameters.AddWithValue("@occProject", identity.Project);
            cmd.Parameters.AddWithValue("@run", identity.RunId);
            cmd.Parameters.AddWithValue("@result", identity.ResultId);
        }
        cmd.CommandText = $"""
            SELECT tr.organization, tr.project, tr.run_id, tr.result_id, r.run_name,
                   tr.error_message, tr.stack_trace, tr.helix_job_name, tr.helix_work_item_name,
                   b.build_id, b.build_number, b.definition_name, b.result, b.source_branch,
                   b.pr_number, b.finish_time, b.ingestion_status, b.definition_id, b.repository_name,
                   b.repository_type, b.source_version
            {Joins}
            WHERE {string.Join(" AND ", where)}
            ORDER BY b.finish_time DESC, b.organization, b.project, b.build_id DESC, tr.run_id DESC, tr.result_id DESC
            LIMIT 1
            """;
        using var reader = cmd.ExecuteReader();
        if (!reader.Read())
        {
            return null;
        }
        var build = new BuildSummary(reader.GetString(0), reader.GetString(1), reader.GetInt32(9),
            reader.GetString(10), reader.GetString(11), Text(reader, 12), reader.GetString(13),
            reader.IsDBNull(14) ? null : reader.GetInt32(14), Text(reader, 15), reader.GetString(16),
            reader.GetInt32(17), Text(reader, 18));
        return new FailureOccurrence(
            new(reader.GetString(0), reader.GetString(1), reader.GetInt32(2), reader.GetInt32(3)),
            name, build, reader.GetString(4), Text(reader, 5), Text(reader, 6), Text(reader, 7), Text(reader, 8),
            Text(reader, 19), Text(reader, 20));
    });

    public static List<BuildSummary> RelatedBuilds(TigerDatabase db, string name,
        string? organization = null, string? project = null) =>
        BuildQueries.ListBuilds(db, new BuildFilter(), HistoryLimit,
            (cmd, where) =>
            {
                // Non-correlated so matching failures are found once, not re-searched per cached build.
                var testWhere = Conditions(cmd, name, organization, project);
                where.Add($"""
                    (b.organization, b.project, b.build_id) IN (SELECT r.organization, r.project, r.build_id
                        FROM test_results tr
                        JOIN test_runs r ON tr.organization = r.organization AND tr.project = r.project AND tr.run_id = r.run_id
                        WHERE {string.Join(" AND ", testWhere)})
                    """);
            });

    public static (int BuildCount, List<string> Branches) Statistics(TigerDatabase db, string name,
        string? organization = null, string? project = null) => db.WithCommand(cmd =>
    {
        var where = Conditions(cmd, name, organization, project);
        cmd.CommandText = $"""
            SELECT b.organization, b.build_id,
                   CASE WHEN b.pr_number IS NOT NULL AND pr.target_branch IS NOT NULL
                       THEN pr.target_branch ELSE b.source_branch END
            {Joins}
            LEFT JOIN pull_requests pr ON b.repository_name = pr.repository AND b.pr_number = pr.pr_number
            WHERE {string.Join(" AND ", where)}
            GROUP BY b.organization, b.build_id
            """;
        var count = 0;
        var branches = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            count++;
            branches.Add(Investigation.SimplifyBranch(reader.GetString(2)));
        }
        return (count, branches.Order(StringComparer.OrdinalIgnoreCase).ToList());
    });

    private static List<string> Conditions(SqliteCommand cmd, string name, string? organization, string? project)
    {
        var where = new List<string> { "tr.outcome = 'Failed'", "tr.test_case_title = @name" };
        cmd.Parameters.AddWithValue("@name", name);
        if (organization is not null && project is not null)
        {
            where.Add("tr.organization = @org AND tr.project = @project");
            cmd.Parameters.AddWithValue("@org", organization);
            cmd.Parameters.AddWithValue("@project", project);
        }
        return where;
    }

    private static string? Text(SqliteDataReader reader, int index) => reader.IsDBNull(index) ? null : reader.GetString(index);
}
