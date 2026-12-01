using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Data.Sqlite;
using Tiger.Commands;

namespace Tiger;

public sealed class TestFilter
{
    private static readonly JsonSerializerOptions s_jsonOptions = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public string? TestNamePattern { get; set; }
    public string? RepoPattern { get; set; }
    public string? DefinitionPattern { get; set; }
    public string? KindPattern { get; set; }
    public int? PrNumber { get; set; }
    public bool ShowHelixWorkItems { get; set; }

    [JsonIgnore]
    public IReadOnlyList<string> IgnoredTerms { get; private set; } = [];

    public bool IsActive => TestNamePattern is not null || BuildFilter.IsActive || ShowHelixWorkItems;

    private BuildFilter BuildFilter => new()
    {
        RepoPattern = RepoPattern,
        DefinitionPattern = DefinitionPattern,
        KindPattern = KindPattern,
        PrNumber = PrNumber,
    };

    public void Clear()
    {
        TestNamePattern = RepoPattern = DefinitionPattern = KindPattern = null;
        PrNumber = null;
        ShowHelixWorkItems = false;
        IgnoredTerms = [];
    }

    public static TestFilter Parse(string? expression)
    {
        var filter = new TestFilter();
        filter.ParseExpression(expression ?? "");
        return filter;
    }

    public void ParseExpression(string expression)
    {
        Clear();
        var ignored = new List<string>();
        foreach (var term in expression.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            var split = term.IndexOf(':');
            var value = split < 0 ? "" : term[(split + 1)..];
            switch (split < 0 ? "" : term[..split].ToLowerInvariant())
            {
                case "test" when value.Length > 0:
                    TestNamePattern = value;
                    break;
                case "repo" when value.Length > 0:
                    RepoPattern = value;
                    break;
                case "def" when value.Length > 0:
                    DefinitionPattern = value;
                    break;
                case "kind" when value.Length > 0:
                    KindPattern = value;
                    break;
                case "pr" when int.TryParse(value, out var pr):
                    PrNumber = pr;
                    break;
                case "helix" when value.Equals("on", StringComparison.OrdinalIgnoreCase):
                    ShowHelixWorkItems = true;
                    break;
                case "helix" when value.Equals("off", StringComparison.OrdinalIgnoreCase):
                    ShowHelixWorkItems = false;
                    break;
                default:
                    ignored.Add(term);
                    break;
            }
        }
        IgnoredTerms = ignored;
    }

    public string ToExpression() => string.Join(" ", new[]
    {
        TestNamePattern is null ? "" : $"test:{TestNamePattern}",
        BuildFilter.ToExpression(),
        ShowHelixWorkItems ? "helix:on" : "",
    }.Where(part => part.Length > 0));

    public override string ToString() => IsActive ? ToExpression() : "(none)";

    internal void AddConditions(SqliteCommand cmd, List<string> where)
    {
        BuildFilter.AddConditions(cmd, where);
        if (!ShowHelixWorkItems)
        {
            where.Add("tr.is_helix_work_item = 0");
        }
        if (TestNamePattern is not null)
        {
            BrowserUI.ApplyMultiPattern(cmd, where, "tr.test_case_title", TestNamePattern, "test");
        }
    }

    public static TestFilter Load(string configDirectory)
    {
        var path = Path.Combine(configDirectory, "test-filter.json");
        if (!File.Exists(path))
        {
            return new TestFilter();
        }
        return JsonSerializer.Deserialize<TestFilter>(File.ReadAllText(path), s_jsonOptions) ?? new TestFilter();
    }

    public void Save(string configDirectory) =>
        File.WriteAllText(Path.Combine(configDirectory, "test-filter.json"),
            JsonSerializer.Serialize(this, s_jsonOptions));
}
