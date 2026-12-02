using System.Net.Http.Headers;
using System.Text.Json;

namespace Tiger.Core;

public sealed partial class HelixClient
{
    private const string BaseUrl = "https://helix.dot.net/";
    private const string ApiVersion = "2019-06-17";

    private static readonly JsonSerializerOptions s_jsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
    };

    private HttpClient HttpClient { get; }

    private HelixClient(HttpClient httpClient)
    {
        HttpClient = httpClient;
    }

    /// <summary>
    /// Creates a new <see cref="HelixClient"/>. If a bearer token is provided it
    /// will be used for authentication; otherwise requests are unauthenticated
    /// (sufficient for all read-only endpoints).
    /// </summary>
    public static HelixClient Create(string? bearerToken = null)
    {
        var httpClient = new HttpClient { BaseAddress = new Uri(BaseUrl) };
        if (bearerToken is not null)
        {
            httpClient.DefaultRequestHeaders.Authorization =
                new AuthenticationHeaderValue("Bearer", bearerToken);
        }

        return new HelixClient(httpClient);
    }

    /// <summary>
    /// Creates a <see cref="HelixClient"/> with a custom <see cref="HttpMessageHandler"/>
    /// for testing purposes.
    /// </summary>
    public static HelixClient Create(HttpMessageHandler handler)
    {
        var httpClient = new HttpClient(handler) { BaseAddress = new Uri(BaseUrl) };
        return new HelixClient(httpClient);
    }

    /// <inheritdoc cref="Create"/>
    public static Task<HelixClient> CreateAsync(string? bearerToken = null) =>
        Task.FromResult(Create(bearerToken));

    /// <summary>
    /// Returns the URL to the console output for a specific work item.
    /// </summary>
    public static string GetConsoleUrl(string jobName, string workItemName) =>
        $"{BaseUrl}api/{ApiVersion}/jobs/{Uri.EscapeDataString(jobName)}/workitems/{Uri.EscapeDataString(workItemName)}/console";

    /// <summary>
    /// Get summary information about a single job.
    /// </summary>
    public async Task<HelixJob> GetJobAsync(string jobName, CancellationToken ct = default)
    {
        var url = $"api/jobs/{Uri.EscapeDataString(jobName)}?api-version={ApiVersion}";
        return await GetAsync<HelixJob>(url, ct);
    }

    /// <summary>
    /// List all work items for a given job.
    /// </summary>
    public async Task<List<HelixWorkItemSummary>> GetWorkItemsAsync(string jobName, CancellationToken ct = default)
    {
        var url = $"api/jobs/{Uri.EscapeDataString(jobName)}/workitems?api-version={ApiVersion}";
        return await GetAsync<List<HelixWorkItemSummary>>(url, ct);
    }

    /// <summary>
    /// Get detailed information about a single work item.
    /// </summary>
    public async Task<HelixWorkItem> GetWorkItemAsync(string jobName, string workItemName, CancellationToken ct = default)
    {
        var url = $"api/jobs/{Uri.EscapeDataString(jobName)}/workitems/{Uri.EscapeDataString(workItemName)}?api-version={ApiVersion}";
        return await GetAsync<HelixWorkItem>(url, ct);
    }

    /// <summary>
    /// Get console output for a specific work item.
    /// </summary>
    public async Task<HelixWorkItemConsole> GetConsoleAsync(string jobName, string workItemName, CancellationToken ct = default)
    {
        var url = $"api/jobs/{Uri.EscapeDataString(jobName)}/workitems/{Uri.EscapeDataString(workItemName)}/console?api-version={ApiVersion}";
        var response = await HttpClient.GetAsync(url, ct);
        response.EnsureSuccessStatusCode();
        var text = await response.Content.ReadAsStringAsync(ct);
        return new HelixWorkItemConsole
        {
            Job = jobName,
            WorkItemName = workItemName,
            Text = text,
        };
    }

    /// <summary>
    /// Get console output for multiple work items.
    /// </summary>
    public async Task<List<HelixWorkItemConsole>> GetConsolesAsync(string jobName, List<HelixWorkItemSummary> workItems, CancellationToken ct = default)
    {
        var list = new List<HelixWorkItemConsole>();
        foreach (var workItem in workItems)
        {
            var console = await GetConsoleAsync(jobName, workItem.Name, ct);
            list.Add(console);
        }
        return list;
    }

    /// <summary>
    /// List files uploaded from a specific work item.
    /// </summary>
    public async Task<List<HelixUploadedFile>> GetFilesAsync(string jobName, string workItemName, CancellationToken ct = default)
    {
        var url = $"api/jobs/{Uri.EscapeDataString(jobName)}/workitems/{Uri.EscapeDataString(workItemName)}/files?api-version={ApiVersion}";
        return await GetAsync<List<HelixUploadedFile>>(url, ct);
    }

    /// <summary>
    /// Download a specific file from a work item to a local path.
    /// </summary>
    public async Task DownloadFileAsync(string jobName, string workItemName, string fileName, string outputPath, CancellationToken ct = default)
    {
        var url = $"api/jobs/{Uri.EscapeDataString(jobName)}/workitems/{Uri.EscapeDataString(workItemName)}/files/{Uri.EscapeDataString(fileName)}?api-version={ApiVersion}";
        var response = await HttpClient.GetAsync(url, ct);
        response.EnsureSuccessStatusCode();
        var bytes = await response.Content.ReadAsByteArrayAsync(ct);
        var dir = Path.GetDirectoryName(outputPath);
        if (dir is not null)
        {
            Directory.CreateDirectory(dir);
        }
        await File.WriteAllBytesAsync(outputPath, bytes, ct);
    }

    /// <summary>
    /// Download all files from a work item to a directory.
    /// </summary>
    public async Task DownloadFilesAsync(string jobName, string workItemName, string outputDir, CancellationToken ct = default)
    {
        var files = await GetFilesAsync(jobName, workItemName, ct);
        using var httpClient = new HttpClient();
        foreach (var file in files)
        {
            if (file.Name is null || file.Link is null)
                continue;
            var filePath = Path.Combine(outputDir, jobName, workItemName, file.Name);
            var dir = Path.GetDirectoryName(filePath);
            if (dir is not null)
            {
                Directory.CreateDirectory(dir);
            }
            var bytes = await httpClient.GetByteArrayAsync(file.Link, ct);
            await File.WriteAllBytesAsync(filePath, bytes, ct);
        }
    }

    private async Task<T> GetAsync<T>(string url, CancellationToken ct = default)
    {
        var response = await HttpClient.GetAsync(url, ct);
        response.EnsureSuccessStatusCode();
        var json = await response.Content.ReadAsStringAsync(ct);
        return JsonSerializer.Deserialize<T>(json, s_jsonOptions)
            ?? throw new InvalidOperationException($"Failed to deserialize response from {url}");
    }

    [System.Text.RegularExpressions.GeneratedRegex(@"^Helix work item '([^']+)' in job '([^']+)'", System.Text.RegularExpressions.RegexOptions.IgnoreCase)]
    private static partial System.Text.RegularExpressions.Regex ExceededPattern();

    /// <summary>
    /// Attempts to parse helix work item information from a test result's comment and error message.
    /// Returns (JobName, WorkItemName) if this is a helix work item, null otherwise.
    /// </summary>
    public static (string JobName, string WorkItemName)? TryParseHelixWorkItem(string? comment, string? errorMessage)
    {
        (string JobName, string WorkItemName)? FromComment()
        {
            if (comment is null || !comment.Contains("HelixJobId", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            try
            {
                using var doc = JsonDocument.Parse(comment);
                var root = doc.RootElement;
                var jobName = root.GetStringProperty("HelixJobId");
                var workItemName = root.GetStringProperty("HelixWorkItemName");
                if (jobName is not null && workItemName is not null)
                {
                    return (jobName, workItemName);
                }
            }
            catch (JsonException) { }

            return null;
        }

        (string JobName, string WorkItemName)? FromErrorMessage()
        {
            if (errorMessage is null)
            {
                return null;
            }

            var match = ExceededPattern().Match(errorMessage);
            if (match.Success)
            {
                return (match.Groups[2].Value, match.Groups[1].Value);
            }

            return null;
        }

        return FromComment() ?? FromErrorMessage();
    }
}