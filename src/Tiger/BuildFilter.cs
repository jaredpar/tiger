using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Data.Sqlite;
using Tiger.Commands;

namespace Tiger;

/// <summary>
/// The build list filter shared by the console build browser and the web Builds page (BLD-2).
/// An expression such as <c>repo:roslyn def:*-CI result:failed</c> sets one pattern per field.
/// Patterns match as "contains" by default, <c>*</c> is a wildcard and a trailing <c>!</c>
/// means exact; fields combine with AND. The console persists it to <c>filter.json</c>; the web
/// carries it in the URL only.
/// </summary>
public sealed class BuildFilter
{
    private const string FileName = "filter.json";

    private static readonly JsonSerializerOptions s_jsonOptions = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public string? RepoPattern { get; set; }
    public string? DefinitionPattern { get; set; }
    public string? ResultPattern { get; set; }
    public string? IdPattern { get; set; }
    public string? KindPattern { get; set; }
    public string? BranchPattern { get; set; }
    public int? PrNumber { get; set; }

    /// <summary>
    /// Terms of the last parsed expression that were not recognized (unknown prefixes or a
    /// non-numeric PR number) and therefore ignored.
    /// </summary>
    [JsonIgnore]
    public IReadOnlyList<string> IgnoredTerms { get; private set; } = [];

    public bool IsActive => RepoPattern is not null || DefinitionPattern is not null
        || ResultPattern is not null || IdPattern is not null || KindPattern is not null
        || BranchPattern is not null || PrNumber is not null;

    public void Clear()
    {
        RepoPattern = null;
        DefinitionPattern = null;
        ResultPattern = null;
        IdPattern = null;
        KindPattern = null;
        BranchPattern = null;
        PrNumber = null;
        IgnoredTerms = [];
    }

    public static BuildFilter Parse(string? expression)
    {
        var filter = new BuildFilter();
        filter.ParseExpression(expression ?? "");
        return filter;
    }

    public static BuildFilter Load(string configDirectory)
    {
        var path = Path.Combine(configDirectory, FileName);
        if (!File.Exists(path))
        {
            return new BuildFilter();
        }

        try
        {
            var json = File.ReadAllText(path);
            return JsonSerializer.Deserialize<BuildFilter>(json, s_jsonOptions) ?? new BuildFilter();
        }
        catch
        {
            return new BuildFilter();
        }
    }

    public void Save(string configDirectory)
    {
        var path = Path.Combine(configDirectory, FileName);
        var json = JsonSerializer.Serialize(this, s_jsonOptions);
        File.WriteAllText(path, json);
    }

    /// <summary>
    /// Parses an inline filter expression like "repo:roslyn def:ci id:14*", replacing the
    /// current filter. Unrecognized terms are ignored and listed in <see cref="IgnoredTerms"/>.
    /// </summary>
    public void ParseExpression(string expression)
    {
        Clear();
        var ignored = new List<string>();
        foreach (var part in expression.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            if (part.StartsWith("repo:", StringComparison.OrdinalIgnoreCase))
                RepoPattern = part[5..];
            else if (part.StartsWith("def:", StringComparison.OrdinalIgnoreCase))
                DefinitionPattern = part[4..];
            else if (part.StartsWith("result:", StringComparison.OrdinalIgnoreCase))
                ResultPattern = part[7..];
            else if (part.StartsWith("id:", StringComparison.OrdinalIgnoreCase))
                IdPattern = part[3..];
            else if (part.StartsWith("kind:", StringComparison.OrdinalIgnoreCase))
                KindPattern = part[5..];
            else if (part.StartsWith("branch:", StringComparison.OrdinalIgnoreCase))
                BranchPattern = part[7..];
            else if (part.StartsWith("pr:", StringComparison.OrdinalIgnoreCase) && int.TryParse(part[3..], out var pr))
                PrNumber = pr;
            else
                ignored.Add(part);
        }

        IgnoredTerms = ignored;
    }

    /// <summary>
    /// The canonical expression for the active fields, or an empty string when none is set.
    /// Parsing it yields the same filter.
    /// </summary>
    public string ToExpression()
    {
        var parts = new List<string>();
        if (RepoPattern is not null) parts.Add($"repo:{RepoPattern}");
        if (DefinitionPattern is not null) parts.Add($"def:{DefinitionPattern}");
        if (ResultPattern is not null) parts.Add($"result:{ResultPattern}");
        if (KindPattern is not null) parts.Add($"kind:{KindPattern}");
        if (BranchPattern is not null) parts.Add($"branch:{BranchPattern}");
        if (PrNumber is not null) parts.Add($"pr:{PrNumber}");
        if (IdPattern is not null) parts.Add($"id:{IdPattern}");
        return string.Join(" ", parts);
    }

    public override string ToString() => IsActive ? ToExpression() : "(none)";

    /// <summary>
    /// Adds the SQL conditions for the active fields (against the <c>builds b</c> alias) to
    /// <paramref name="where"/> and their parameters to <paramref name="cmd"/>.
    /// </summary>
    public void AddConditions(SqliteCommand cmd, List<string> where)
    {
        AddPattern(cmd, where, "b.repository_name", "@repo", RepoPattern);
        AddPattern(cmd, where, "b.definition_name", "@def", DefinitionPattern);
        AddPattern(cmd, where, "b.result", "@result", ResultPattern);
        AddPattern(cmd, where, "CAST(b.build_id AS TEXT)", "@bid", IdPattern);
        BrowserUI.ApplyKindFilter(KindPattern, where);
        AddPattern(cmd, where, "b.source_branch", "@branch", BranchPattern);
        if (PrNumber is not null)
        {
            where.Add("b.pr_number = @pr");
            cmd.Parameters.AddWithValue("@pr", PrNumber.Value);
        }
    }

    private static void AddPattern(SqliteCommand cmd, List<string> where, string column, string parameter, string? value)
    {
        if (value is null)
        {
            return;
        }

        var (pattern, isExact) = BrowserUI.ToSqlPattern(value);
        where.Add(isExact ? $"{column} = {parameter}" : $"{column} LIKE {parameter}");
        cmd.Parameters.AddWithValue(parameter, pattern);
    }
}
