namespace Tiger.Dashboard.Web.Components;

/// <summary>
/// States rendered by <see cref="StateNotice"/>. Only states with a consumer exist.
/// </summary>
public enum StateKind
{
    Unavailable,
    NotFound,
    Error,
    NotReady,
    Disconnected,
    Empty,
}
