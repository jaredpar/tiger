using Xunit;

namespace Tiger.Tests;

public class AnalysisContextTests
{
    [Theory]
    [InlineData(false, "\n")]
    [InlineData(true, "\n")]
    [InlineData(true, "\r\n")]
    public void BuildAgentContext_OmitsAnalysisDetailsAndPreservesFullDiagnosis(bool legacySummary, string newLine)
    {
        var logPath = Path.GetTempFileName();
        try
        {
            var diagnosis = BuildAnalysisServiceTests.FullDiagnosis.ReplaceLineEndings(newLine);
            File.WriteAllText(logPath, $"""
                # Build Analysis
                ## Prompt
                ## Diagnosis
                Prompt instructions must not replace the actual diagnosis.
                ## Transcript
                ## Diagnosis
                {diagnosis}
                ## Category
                test-failure
                """.ReplaceLineEndings(newLine));
            var analysis = new BuildAnalysisInfo
            {
                Organization = "org name",
                Project = "proj/name",
                BuildId = 123,
                Status = "complete",
                DefinitionName = "CI [linux]",
                BuildNumber = "20260922.7",
                SourceBranch = "refs/pull/456/merge",
                Category = "test-failure",
                Confidence = "high",
                CreatedAt = "2026-09-22T10:00:00Z",
                CompletedAt = "2026-09-22T10:05:00Z",
                LogPath = logPath,
                DiagnosisSummary = legacySummary ? diagnosis[..500] + "..." : diagnosis,
            };

            var expected = """
                ## Diagnosis

                [Build #123](https://dev.azure.com/org/proj/_build/results?buildId=123) failed.

                The surviving client was alive before shutdown.
                Killing the other client did not stop the daemon.
                The failure occurs while the survivor shuts down.
                The daemon-alive assertions had already passed.
                The expected exit code was zero, but it returned one.
                This points to the shutdown path, not termination.
                The shutdown race itself remains unconfirmed.
                Review the client logs before assigning a root cause.
                Preserve the distinction between fact and hypothesis.
                This final sentence is beyond the old summary limit.

                """;
            Assert.Equal(expected, AgentPrompts.BuildAgentContext(analysis),
                ignoreLineEndingDifferences: true);
        }
        finally
        {
            File.Delete(logPath);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void BuildAgentContext_WithoutDiagnosisStartsWithDiagnosisHeading(bool missingLog)
    {
        var analysis = new BuildAnalysisInfo
        {
            Organization = "org",
            Project = "proj",
            BuildId = 123,
            Status = "pending",
            DefinitionName = "CI",
            BuildNumber = "123",
            SourceBranch = "refs/heads/main",
            CreatedAt = "2026-09-22",
            LogPath = missingLog ? Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid()}.md") : null,
        };

        var expected = """
            ## Diagnosis


            """;
        Assert.Equal(expected, AgentPrompts.BuildAgentContext(analysis),
            ignoreLineEndingDifferences: true);
    }

    [Fact]
    public void BuildAgentContext_PreservesKnownIssueLinksAndDescriptions()
    {
        var analysis = new BuildAnalysisInfo
        {
            Organization = "org",
            Project = "proj",
            BuildId = 123,
            Status = "skipped",
            DefinitionName = "CI",
            BuildNumber = "123",
            SourceBranch = "refs/heads/main",
            CreatedAt = "2026-09-22",
            Category = "known-issue",
            DiagnosisSummary = """
                Known Build Error: [dotnet/runtime#456](https://github.com/dotnet/runtime/issues/456): **Shutdown race** in `Client.Stop`
                [dotnet/roslyn#789](https://github.com/dotnet/roslyn/issues/789): Timeout [linux]
                """,
        };

        var expected = """
            ## Known Issues

            Known Build Error: [dotnet/runtime#456](https://github.com/dotnet/runtime/issues/456): **Shutdown race** in `Client.Stop`
            [dotnet/roslyn#789](https://github.com/dotnet/roslyn/issues/789): Timeout [linux]

            """;
        Assert.Equal(expected, AgentPrompts.BuildAgentContext(analysis),
            ignoreLineEndingDifferences: true);
    }

    [Theory]
    [InlineData("\n")]
    [InlineData("\r\n")]
    public void GetDiagnosisSummary_RecoversLegacySummaryFromTranscript(string newLine)
    {
        var diagnosis = BuildAnalysisServiceTests.FullDiagnosis.ReplaceLineEndings(newLine);
        var logPath = Path.GetTempFileName();
        try
        {
            File.WriteAllText(logPath, $"""
                # Build Analysis
                ## Prompt
                ## Diagnosis
                This is a prompt instruction, not the diagnosis.
                ## Transcript
                ## Diagnosis
                {diagnosis}
                ## Category
                test-failure
                """.ReplaceLineEndings(newLine));
            var analysis = CreateAnalysis(diagnosis[..500] + "...", logPath);

            Assert.Equal(BuildAnalysisServiceTests.FullDiagnosis.ReplaceLineEndings("\n"),
                AnalysisQueries.GetDiagnosisSummary(analysis));
        }
        finally
        {
            File.Delete(logPath);
        }
    }

    [Theory]
    [InlineData("## Prompt\n## Diagnosis\nUnrelated diagnosis.")]
    [InlineData("## Transcript\n## Diagnosis\nUnrelated diagnosis.")]
    [InlineData("## Transcript\nNo diagnosis section.")]
    public void GetDiagnosisSummary_PreservesSummaryWhenLogCannotRecoverIt(string log)
    {
        var logPath = Path.GetTempFileName();
        var summary = BuildAnalysisServiceTests.FullDiagnosis[..500] + "...";
        try
        {
            File.WriteAllText(logPath, "# Build Analysis\n" + log);

            Assert.Equal(summary, AnalysisQueries.GetDiagnosisSummary(CreateAnalysis(summary, logPath)));
        }
        finally
        {
            File.Delete(logPath);
        }
    }

    [Fact]
    public void GetDiagnosisSummary_PreservesSummaryWithoutLog()
    {
        var summary = BuildAnalysisServiceTests.FullDiagnosis[..500] + "...";

        Assert.Equal(summary, AnalysisQueries.GetDiagnosisSummary(CreateAnalysis(summary)));
        Assert.Equal(summary, AnalysisQueries.GetDiagnosisSummary(
            CreateAnalysis(summary, Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid()}.md"))));
    }

    private static BuildAnalysisInfo CreateAnalysis(string diagnosis, string? logPath = null) => new()
    {
        Organization = "org",
        Project = "proj",
        BuildId = 123,
        Status = "complete",
        DefinitionName = "CI",
        BuildNumber = "123",
        SourceBranch = "refs/heads/main",
        CreatedAt = "2026-09-22",
        Category = "test-failure",
        DiagnosisSummary = diagnosis,
        LogPath = logPath,
    };
}
