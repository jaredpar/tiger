namespace Tiger.Dashboard;

public sealed record HealthReport(string RepositoryDirectory, string DefinitionDirectory, string Repository, string Definition,
    string? EvaluationRepository, string? EvaluationDefinition)
{
    public string Label => $"{Repository} / {Definition}";
}

/// <summary>Filesystem identities are kept intact; legacy underscore names cannot be decoded losslessly.</summary>
internal sealed class HealthReports(TigerRuntime runtime)
{
    public string DirectoryPath => Path.Combine(runtime.Context.ConfigDirectory, TigerUtils.HealthDirectoryName);

    public IReadOnlyList<HealthReport> List()
    {
        if (!Directory.Exists(DirectoryPath) || IsLink(DirectoryPath))
        {
            return [];
        }

        var combinations = runtime.Database.WithCommand(command =>
        {
            command.CommandText = "SELECT DISTINCT repository_name, definition_name FROM builds WHERE repository_name IS NOT NULL AND definition_name IS NOT NULL";
            using var reader = command.ExecuteReader();
            var result = new List<(string Repository, string Definition)>();
            while (reader.Read())
            {
                result.Add((reader.GetString(0), reader.GetString(1)));
            }
            return result;
        });
        var reports = new List<HealthReport>();
        foreach (var repository in Directory.GetDirectories(DirectoryPath).Where(path => !IsLink(path)))
        {
            foreach (var definition in Directory.GetDirectories(repository).Where(path => !IsLink(path)))
            {
                var repo = Path.GetFileName(repository);
                var def = Path.GetFileName(definition);
                var matches = combinations.Where(pair =>
                    RepositoryFolder(pair.Repository).Equals(repo, StringComparison.OrdinalIgnoreCase)
                    && DefinitionFolder(pair.Definition).Equals(def, StringComparison.OrdinalIgnoreCase)).ToList();
                var match = matches.Count == 1 ? matches[0] : default;
                reports.Add(new(repo, def, match.Repository ?? repo.Replace("_", "/"), match.Definition ?? def.Replace("_", " "),
                    match.Repository, match.Definition));
            }
        }
        return reports.OrderBy(report => report.Label, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public HealthReport? Find(string repository, string definition) =>
        List().SingleOrDefault(report => report.RepositoryDirectory == repository && report.DefinitionDirectory == definition);

    public IReadOnlyList<string> Runs(HealthReport report) =>
        Directory.GetFiles(ComboPath(report), "*.md")
            .Select(Path.GetFileNameWithoutExtension).OfType<string>()
            .Where(IsRun).OrderDescending(StringComparer.Ordinal).ToList();

    public AnalysisLogContent Read(HealthReport report, string? run = null, int? limit = AnalysisQueries.LogDisplayLimit)
    {
        if (run is not null && !IsRun(run))
        {
            return new(AnalysisLogState.Missing);
        }
        var path = FilePath(report, run);
        if (File.Exists(path) && IsLink(path))
        {
            return new(AnalysisLogState.OutsideLogDirectory);
        }
        return AnalysisQueries.ReadLog(path, limit, DirectoryPath);
    }

    public string FilePath(HealthReport report, string? run = null) => Path.Combine(ComboPath(report), (run ?? "state") + ".md");
    private string ComboPath(HealthReport report) => Path.Combine(DirectoryPath, report.RepositoryDirectory, report.DefinitionDirectory);
    private static bool IsLink(string path) => (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;
    internal static string RepositoryFolder(string value) => value.Replace("/", "_").Replace("\\", "_");
    internal static string DefinitionFolder(string value) => RepositoryFolder(value).Replace(" ", "_");
    private static bool IsRun(string value) => DateTime.TryParseExact(value, "yyyy-MM-dd_HH-mm-ss",
        System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out _);
}
