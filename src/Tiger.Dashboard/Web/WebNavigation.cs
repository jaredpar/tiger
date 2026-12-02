namespace Tiger.Dashboard.Web;

/// <summary>
/// One of the seven top-level areas of the web command center (NAV-1).
/// </summary>
public sealed record WebArea(string Key, string Label, string Description)
{
    public string Path => $"/{Key}";
}

public static class WebAreas
{
    public static readonly WebArea Builds = new("builds", "Builds", "Recent builds, failures and ingestion state.");
    public static readonly WebArea Tests = new("tests", "Tests", "Failing tests across builds.");
    public static readonly WebArea Health = new("health", "Health", "State-of-the-build health reports.");
    public static readonly WebArea Analysis = new("analysis", "Analysis", "Automated build failure analyses.");
    public static readonly WebArea Agents = new("agents", "Agents", "Copilot agent tasks.");
    public static readonly WebArea Configuration = new("config", "Configuration", "Pipeline sources and polling settings.");
    public static readonly WebArea Status = new("status", "Status", "Live background service log.");

    public static readonly IReadOnlyList<WebArea> All = [Builds, Tests, Health, Analysis, Agents, Configuration, Status];

    /// <summary>
    /// Returns the area that owns a local path, based on its first segment.
    /// </summary>
    public static WebArea? FindForPath(string path)
    {
        var end = path.IndexOfAny(['/', '?', '#'], 1);
        var key = end < 0 ? path[1..] : path[1..end];
        return All.FirstOrDefault(area => string.Equals(area.Key, key, StringComparison.OrdinalIgnoreCase));
    }
}

/// <summary>
/// A breadcrumb entry. The last entry is the current page and has no link.
/// </summary>
public sealed record Breadcrumb(string Label, string? Href = null);

/// <summary>
/// Origin/list context passed between pages in the <c>from</c> query parameter. Only safe
/// local paths are accepted; anything else is ignored so pages fall back to their default
/// breadcrumbs. The value is only ever rendered as a same-site link, never used to redirect.
/// </summary>
public sealed record NavigationContext(string? ReturnPath)
{
    public const string FromParameter = "from";
    private const int MaxReturnPathLength = 2048;

    public static NavigationContext Parse(string? from) => new(IsSafeLocalPath(from) ? from : null);

    /// <summary>
    /// True for an absolute local path such as <c>/builds?filter=x</c>. Rejects absolute URLs,
    /// scheme-relative (<c>//host</c>) and backslash forms, whitespace and control characters
    /// (which browsers may strip to form <c>//host</c>), and overly long values.
    /// </summary>
    public static bool IsSafeLocalPath(string? value)
    {
        if (string.IsNullOrEmpty(value) || value.Length > MaxReturnPathLength || value[0] != '/')
        {
            return false;
        }

        if (value.Length > 1 && (value[1] == '/' || value[1] == '\\'))
        {
            return false;
        }

        foreach (var c in value)
        {
            if (c == '\\' || char.IsControl(c) || char.IsWhiteSpace(c))
            {
                return false;
            }
        }

        return Uri.TryCreate(value, UriKind.Relative, out _);
    }

    /// <summary>
    /// Breadcrumbs for a page in <paramref name="area"/>. Default: Tiger > Area [> current].
    /// A return path into the same area links the area crumb back to it (keeping list
    /// filters); a return path into another area inserts that area's crumb as the origin.
    /// </summary>
    public IReadOnlyList<Breadcrumb> BreadcrumbsFor(WebArea area, string? current)
    {
        var crumbs = new List<Breadcrumb> { new("Tiger", "/") };
        var origin = ReturnPath is null ? null : WebAreas.FindForPath(ReturnPath);
        if (origin is not null && origin != area)
        {
            crumbs.Add(new(origin.Label, ReturnPath));
        }

        if (current is null)
        {
            crumbs.Add(new(area.Label));
        }
        else
        {
            crumbs.Add(new(area.Label, origin == area ? ReturnPath : area.Path));
            crumbs.Add(new(current));
        }

        return crumbs;
    }
}
