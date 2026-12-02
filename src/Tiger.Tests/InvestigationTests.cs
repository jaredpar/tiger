using Xunit;

namespace Tiger.Tests;

public class InvestigationTests : IDisposable
{
    private readonly string _dbPath;
    private readonly TigerDatabase _db;
    private readonly string _configDir;

    public InvestigationTests()
    {
        _dbPath = Path.Combine(Path.GetTempPath(), $"tiger_test_{Guid.NewGuid():N}.db");
        _db = TigerDatabase.Open(_dbPath);
        _configDir = Path.Combine(Path.GetTempPath(), $"tiger_cfg_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_configDir);
    }

    public void Dispose()
    {
        _db.Dispose();

        if (File.Exists(_dbPath))
        {
            File.Delete(_dbPath);
        }

        if (Directory.Exists(_configDir))
        {
            Directory.Delete(_configDir, true);
        }
    }

    [Fact]
    public void ApplyMultiPattern_BuildsIncludeAndExcludeClauses()
    {
        _db.WithCommand(cmd =>
        {
            var where = new List<string>();
            Investigation.ApplyMultiPattern(cmd, where, "tr.test_case_title", "Foo,!Bar,!Baz!", "name");

            Assert.Equal(
                [
                    "(tr.test_case_title LIKE @name0)",
                    "NOT (tr.test_case_title LIKE @name1)",
                    "NOT (tr.test_case_title = @name2)",
                ],
                where);
            Assert.Equal("%Foo%", cmd.Parameters["@name0"].Value);
            Assert.Equal("%Bar%", cmd.Parameters["@name1"].Value);
            Assert.Equal("Baz", cmd.Parameters["@name2"].Value);
        });
    }

    [Fact]
    public void ApplyMultiPattern_ExcludeOnly_OmitsIncludeClause()
    {
        _db.WithCommand(cmd =>
        {
            var where = new List<string>();
            Investigation.ApplyMultiPattern(cmd, where, "tr.test_case_title", "!Serialization", "name");

            Assert.Equal(["NOT (tr.test_case_title LIKE @name0)"], where);
            Assert.Equal("%Serialization%", cmd.Parameters["@name0"].Value);
        });
    }

    [Fact]
    public void ApplyMultiPattern_FiltersTestResults_EndToEnd()
    {
        SeedTestResult(1, "FooTests.Serialization");
        SeedTestResult(2, "FooTests.Deserialization");
        SeedTestResult(3, "FooTests.Networking");

        var titles = _db.WithCommand(cmd =>
        {
            var where = new List<string> { "tr.outcome = 'Failed'" };
            Investigation.ApplyMultiPattern(cmd, where, "tr.test_case_title", "Foo,!Serialization", "name");
            cmd.CommandText = $"SELECT test_case_title FROM test_results tr WHERE {string.Join(" AND ", where)} ORDER BY test_case_title";

            var results = new List<string>();
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                results.Add(reader.GetString(0));
            }
            return results;
        });

        Assert.Equal(["FooTests.Networking"], titles);
    }

    private void SeedTestResult(int resultId, string testCaseTitle)
    {
        _db.WithCommand(cmd =>
        {
            cmd.CommandText = """
                INSERT OR IGNORE INTO builds
                    (organization, project, build_id, build_number, definition_name, definition_id, status, source_branch)
                VALUES ('org', 'proj', 1, '1', 'def', 1, 'completed', 'refs/heads/main')
                """;
            cmd.ExecuteNonQuery();

            cmd.CommandText = """
                INSERT OR IGNORE INTO test_runs (organization, project, build_id, run_id, run_name)
                VALUES ('org', 'proj', 1, 1, 'run')
                """;
            cmd.ExecuteNonQuery();

            cmd.CommandText = """
                INSERT INTO test_results (organization, project, run_id, result_id, test_case_title, outcome)
                VALUES ('org', 'proj', 1, @resultId, @title, 'Failed')
                """;
            cmd.Parameters.AddWithValue("@resultId", resultId);
            cmd.Parameters.AddWithValue("@title", testCaseTitle);
            cmd.ExecuteNonQuery();
        });
    }

    [Fact]
    public void BuildTestAgentContext_PreservesFullFailureDetails()
    {
        var info = new Investigation.TestDetailInfo(
            "ClientTests.Shutdown(client: [1])", "org name", "proj/name", 123, "Linux [x64]", 7,
            """
            Assert.Equal() Failure
            Expected: 0
            Actual:   1
            Shutdown failed after the daemon-alive assertion passed.
            """,
            """
            at Client.Stop() in /src/Client.cs:line 123
            at ClientTests.Shutdown() in /src/ClientTests.cs:line 456
              --- End of stack trace ---
            """,
            "helix-job-123", "ClientTests [linux]");

        var expected = """
            ## Failure Details

            - **Test:** `ClientTests.Shutdown(client: [1])`
            - **Repository:** dotnet/runtime
            - **Build:** [#123](https://dev.azure.com/org%20name/proj%2Fname/_build/results?buildId=123)
            - **Run:** Linux [x64]
            - **Failed in:** 7 build(s)
            - **Helix Job:** `helix-job-123`
            - **Helix Work Item:** `ClientTests [linux]`

            ## Error Message

            ```
            Assert.Equal() Failure
            Expected: 0
            Actual:   1
            Shutdown failed after the daemon-alive assertion passed.
            ```

            ## Stack Trace

            ```
            at Client.Stop() in /src/Client.cs:line 123
            at ClientTests.Shutdown() in /src/ClientTests.cs:line 456
              --- End of stack trace ---
            ```


            """;
        Assert.Equal(expected, Investigation.BuildTestAgentContext(info, "dotnet/runtime"),
            ignoreLineEndingDifferences: true);
    }

    [Fact]
    public void BuildTestAgentContext_OmitsAbsentOptionalDetails()
    {
        var info = new Investigation.TestDetailInfo(
            "ClientTests.Shutdown", "org", "proj", 123, "Linux x64", 1,
            null, null, null, null);

        var expected = """
            ## Failure Details

            - **Test:** `ClientTests.Shutdown`
            - **Repository:** dotnet/runtime
            - **Build:** [#123](https://dev.azure.com/org/proj/_build/results?buildId=123)
            - **Run:** Linux x64
            - **Failed in:** 1 build(s)


            """;
        Assert.Equal(expected, Investigation.BuildTestAgentContext(info, "dotnet/runtime"),
            ignoreLineEndingDifferences: true);
    }

    [Fact]
    public void LoadTestDetail_UsesPullRequestTargetBranchInBranchesSection()
    {
        _db.WithCommand(cmd =>
        {
            cmd.CommandText = """
                INSERT INTO pull_requests (repository, pr_number, title, author, target_branch)
                VALUES ('dotnet/runtime', 123, 'Fix runtime test', 'dev', 'release/10.0');

                INSERT INTO builds (organization, project, build_id, build_number, definition_name, definition_id,
                    status, result, source_branch, repository_name, pr_number, finish_time, ingestion_status)
                VALUES
                    ('dnceng', 'public', 41, '20260924.1', 'runtime-CI', 100,
                        'completed', 'failed', 'refs/heads/main', 'dotnet/runtime', NULL, '2026-09-24T15:00:00Z', 'complete'),
                    ('dnceng', 'public', 42, '20260924.2', 'runtime-CI', 100,
                        'completed', 'failed', 'refs/pull/123/merge', 'dotnet/runtime', 123, '2026-09-24T16:00:00Z', 'complete');

                INSERT INTO test_runs (organization, project, build_id, run_id, run_name)
                VALUES
                    ('dnceng', 'public', 41, 410, 'Linux x64'),
                    ('dnceng', 'public', 42, 420, 'Linux x64 PR');

                INSERT INTO test_results (organization, project, run_id, result_id, test_case_title, outcome, error_message)
                VALUES
                    ('dnceng', 'public', 410, 1, 'ClientTests.Shutdown', 'Failed', 'main failure'),
                    ('dnceng', 'public', 420, 1, 'ClientTests.Shutdown', 'Failed', 'pr failure');
                """;
            cmd.ExecuteNonQuery();
        });

        var info = Investigation.LoadTestDetail(_db, "dnceng", "public", "ClientTests.Shutdown");
        Assert.NotNull(info);
        Assert.Equal("""
            main
            release/10.0
            """.ReplaceLineEndings("\n"), string.Join("\n", info.Branches!));
    }

    [Theory]
    [InlineData("refs/heads/main", "main")]
    [InlineData("refs/heads/release/8.0", "release/8.0")]
    [InlineData("refs/pull/12345/merge", "12345/merge")]
    [InlineData("main", "main")]
    [InlineData("", "")]
    public void SimplifyBranch_StripsPrefixes(string input, string expected)
    {
        Assert.Equal(expected, Investigation.SimplifyBranch(input));
    }
}
