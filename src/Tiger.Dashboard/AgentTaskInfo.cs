using System.Text.Json.Serialization;

namespace Tiger.Dashboard;

public sealed class AgentTaskInfo
{
    [JsonPropertyName("id")]
    public string? Id { get; set; }

    [JsonPropertyName("name")]
    public string? Name { get; set; }

    [JsonPropertyName("state")]
    public string? State { get; set; }

    [JsonPropertyName("repository")]
    public string? Repository { get; set; }

    [JsonPropertyName("createdAt")]
    public string? CreatedAt { get; set; }

    [JsonPropertyName("updatedAt")]
    public string? UpdatedAt { get; set; }

    [JsonPropertyName("pullRequestNumber")]
    public int? PullRequestNumber { get; set; }

    [JsonPropertyName("pullRequestUrl")]
    public string? PullRequestUrl { get; set; }

    [JsonPropertyName("pullRequestState")]
    public string? PullRequestState { get; set; }
}
