using System.Text;
using Tiger.Core;

namespace Tiger.Dashboard.Web;

/// <summary>
/// Renders a self-contained markdown snapshot of a test failure for sharing outside the local
/// dashboard. Links only point at AzDO, GitHub and Helix, never at the dashboard itself.
/// </summary>
internal static class FailureGistMarkdown
{
    public static string Render(FailureDetailModel model)
    {
        var info = model.Info;
        var build = model.Occurrence.Build;
        var history = model.History;
        var builder = new StringBuilder();
        builder.Append("# Test failure: ").Append(Escape(info.TestName)).Append("\n\n");

        builder.Append("## Severity\n\n");
        builder.Append("- **Failing builds (all sources):** ").Append(info.BuildCount).Append('\n');
        builder.Append("- **Branches (all sources):** ").Append(Escape(string.Join(", ", info.Branches ?? []))).Append('\n');
        if (history.Count > 0)
        {
            builder.Append("- **Most recent failure:** ").Append(Time(history[0].FinishTime)).Append('\n');
            builder.Append("- **Oldest failure shown:** ").Append(Time(history[^1].FinishTime)).Append('\n');
        }

        builder.Append("\n## ").Append(model.IsOccurrence ? "Selected occurrence" : "Latest occurrence").Append("\n\n");
        builder.Append("- **Organization / project:** ")
            .Append(Link(info.Org, BuildQueries.AzdoOrganizationUrl(info.Org))).Append(" / ")
            .Append(Link(info.Project, BuildQueries.AzdoProjectUrl(info.Org, info.Project))).Append('\n');
        builder.Append("- **Build:** ").Append(Link($"#{info.BuildId}", BuildQueries.AzdoBuildUrl(info.Org, info.Project, info.BuildId)))
            .Append(" (").Append(Escape(build.DefinitionName)).Append(", ").Append(BranchOrPullRequest(build, link: true)).Append(")\n");
        builder.Append("- **Run:** ").Append(Escape(info.RunName)).Append(" (").Append(model.Occurrence.Identity.RunId).Append(")\n");
        builder.Append("- **Result ID:** ").Append(model.Occurrence.Identity.ResultId).Append('\n');
        if (info.Helix is { } helix)
        {
            builder.Append("- **Helix work item:** ").Append(Escape(helix.Job));
            if (helix.WorkItem is not null)
            {
                builder.Append(" / ").Append(Escape(helix.WorkItem));
            }
            var console = DiagnosticsWeb.SafeExternalUrl(helix.ConsoleUri)
                ?? (helix.WorkItem is null ? null : HelixClient.GetConsoleUrl(helix.Job, helix.WorkItem));
            if (console is not null)
            {
                builder.Append(" (").Append(Link("console log", console)).Append(')');
            }
            builder.Append('\n');
            if (helix.ExitCode is { } exitCode)
            {
                builder.Append("- **Helix exit code:** ").Append(exitCode).Append('\n');
            }
            if (helix.IsDeadletter)
            {
                builder.Append("- **Helix dead letter:** infrastructure failure, not a real test failure.\n");
            }
        }

        builder.Append("\n## Error\n\n");
        AppendBlock(builder, info.ErrorMessage, "No error message available.");
        builder.Append("\n## Stack trace\n\n");
        AppendBlock(builder, info.StackTrace, "No stack trace available.");

        builder.Append("\n## Builds with this failure\n\n");
        builder.Append($"Latest {history.Count} of {info.BuildCount} failing builds across all sources, ordered by finish time.\n\n");
        builder.Append("| Build | Organization / project | Pipeline | Branch / PR | Finished |\n");
        builder.Append("|---|---|---|---|---|\n");
        foreach (var row in history)
        {
            builder.Append("| ").Append(Link($"#{row.BuildId}", BuildQueries.AzdoBuildUrl(row.Organization, row.Project, row.BuildId)))
                .Append(" | ").Append(Escape($"{row.Organization} / {row.Project}"))
                .Append(" | ").Append(Escape(row.DefinitionName))
                .Append(" | ").Append(BranchOrPullRequest(row, link: false))
                .Append(" | ").Append(Time(row.FinishTime))
                .Append(" |\n");
        }
        return builder.ToString();
    }

    private static string BranchOrPullRequest(BuildSummary build, bool link) => build.PrNumber is { } pr
        ? link && build.RepositoryName is { } repository ? Link($"PR #{pr}", BuildQueries.PullRequestUrl(repository, pr)) : $"PR #{pr}"
        : Escape(BuildDisplay.Branch(build));

    private static string Time(string? value) =>
        BuildDisplay.IsoTime(value) is null ? "unknown" : BuildDisplay.FormatTime(value, TimeZoneInfo.Utc) + " UTC";

    private static void AppendBlock(StringBuilder builder, string? content, string empty)
    {
        if (string.IsNullOrWhiteSpace(content))
        {
            builder.Append('_').Append(empty).Append("_\n");
            return;
        }
        var text = content.ReplaceLineEndings("\n").TrimEnd('\n');
        var fence = new string('`', Math.Max(3, LongestBacktickRun(text) + 1));
        builder.Append(fence).Append("text\n").Append(text).Append('\n').Append(fence).Append('\n');
    }

    private static int LongestBacktickRun(string text)
    {
        int longest = 0, current = 0;
        foreach (var c in text)
        {
            current = c == '`' ? current + 1 : 0;
            longest = Math.Max(longest, current);
        }
        return longest;
    }

    private static string Link(string text, string url) => $"[{Escape(text)}](<{url}>)";

    /// <summary>Escapes inline markdown and table syntax; newlines collapse to spaces.</summary>
    private static string Escape(string text)
    {
        var builder = new StringBuilder(text.Length);
        foreach (var c in text.ReplaceLineEndings(" "))
        {
            if (c is '\\' or '`' or '*' or '_' or '[' or ']' or '<' or '>' or '|' or '~' or '&')
            {
                builder.Append('\\');
            }
            builder.Append(c);
        }
        return builder.ToString();
    }
}
