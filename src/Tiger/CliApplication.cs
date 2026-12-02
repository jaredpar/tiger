using Spectre.Console.Cli;
using Tiger.Commands;

namespace Tiger;

internal static class CliApplication
{
    public static CommandApp Create()
    {
        var app = new CommandApp();
        app.Configure(config =>
        {
            config.SetApplicationName("tiger");
            config.AddBranch("azdo", azdo =>
            {
                azdo.SetDescription("Azure DevOps commands");
                azdo.AddCommand<AzdoWaitCommand>("wait")
                    .WithDescription("Wait for a build or matching jobs to complete");
                azdo.AddCommand<AzdoRetryCommand>("retry")
                    .WithDescription("Retry a build by ID or the latest PR build; use --failed-only to retry failed jobs");
                azdo.AddCommand<AzdoBuildsCommand>("builds")
                    .WithDescription("Get recent builds, optionally filtered by definition ID");
                azdo.AddCommand<AzdoTestsCommand>("tests")
                    .WithDescription("Get test failures for a build");
                azdo.AddCommand<AzdoTestSummaryCommand>("test-summary")
                    .WithDescription("Get test counts per job for a build");
                azdo.AddCommand<AzdoTimelineCommand>("timeline")
                    .WithDescription("Get the timeline for a build");
                azdo.AddCommand<AzdoArtifactsCommand>("artifacts")
                    .WithDescription("Get artifacts for a build");
                azdo.AddCommand<AzdoJobsCommand>("jobs")
                    .WithDescription("Get job records from a build timeline");
                azdo.AddCommand<AzdoDownloadCommand>("download")
                    .WithDescription("Download an artifact from a build");
                azdo.AddCommand<AzdoDownloadDumpsCommand>("download-dumps")
                    .WithDescription("Download crash dump files from build artifacts");
                azdo.AddCommand<AzdoPrBuildsCommand>("pr-builds")
                    .WithDescription("Get builds for a pull request");
                azdo.AddCommand<AzdoRepoBuildsCommand>("repo-builds")
                    .WithDescription("Get builds for a repository");
            });
            config.AddBranch("helix", helix =>
            {
                helix.SetDescription("Helix commands");
                helix.AddCommand<HelixWorkItemsCommand>("workitems")
                    .WithDescription("List work items for a Helix job");
                helix.AddCommand<HelixConsoleCommand>("console")
                    .WithDescription("Get console output for a Helix work item");
                helix.AddCommand<HelixFilesCommand>("files")
                    .WithDescription("List or download files from a Helix work item");
            });
        });
        return app;
    }
}
