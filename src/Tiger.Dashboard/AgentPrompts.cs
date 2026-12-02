using System.Text;
using System.Text.RegularExpressions;

namespace Tiger.Dashboard;

internal static partial class AgentPrompts
{
    internal static string BuildPrompt(string title, string context, string? instructions)
    {
        var prompt = new StringBuilder();
        prompt.AppendLine($"# {title}");
        prompt.AppendLine();
        prompt.AppendLine(context.TrimEnd());
        if (!string.IsNullOrWhiteSpace(instructions))
        {
            prompt.AppendLine();
            prompt.AppendLine("## Instructions");
            prompt.AppendLine();
            prompt.AppendLine(instructions.Trim());
        }
        return prompt.ToString();
    }

    internal static string BuildAgentContext(BuildAnalysisInfo analysis)
    {
        var context = new System.Text.StringBuilder();
        context.AppendLine(analysis.Category == "known-issue" ? "## Known Issues" : "## Diagnosis");
        context.AppendLine();
        if (AnalysisQueries.GetDiagnosisSummary(analysis) is { } diagnosis)
        {
            context.AppendLine(diagnosis);
        }
        return context.ToString();
    }

    [GeneratedRegex(@"[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}")]
    private static partial Regex SessionIdPattern();

    internal static string? ExtractSessionId(string output)
    {
        var match = SessionIdPattern().Match(output);
        return match.Success ? match.Value : null;
    }
}
