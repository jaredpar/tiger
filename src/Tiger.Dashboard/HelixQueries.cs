using System.Text.Json;
using System.Text.Json.Serialization;

namespace Tiger.Dashboard;

public sealed record CachedHelixFile(
    [property: JsonPropertyName("fileName")] string? Name,
    [property: JsonPropertyName("uri")] string? Uri);

public sealed record HelixDetail(
    string Job, string? WorkItem, bool IsCached, string? State, int? ExitCode,
    bool IsDeadletter, string? ConsoleUri, IReadOnlyList<CachedHelixFile> Files, string? FilesError);

internal static class HelixQueries
{
    public static HelixDetail Load(TigerDatabase db, string job, string? workItem) =>
        db.WithCommand(cmd =>
        {
            cmd.CommandText = """
                SELECT state, exit_code, is_deadletter, console_output_uri, files
                FROM helix_work_items WHERE job_name = @job AND work_item_name = @item
                """;
            cmd.Parameters.AddWithValue("@job", job);
            cmd.Parameters.AddWithValue("@item", (object?)workItem ?? DBNull.Value);
            using var reader = cmd.ExecuteReader();
            if (!reader.Read())
            {
                return new HelixDetail(job, workItem, false, null, null, false, null, [], null);
            }

            IReadOnlyList<CachedHelixFile> files = [];
            string? filesError = null;
            if (!reader.IsDBNull(4) && !string.IsNullOrWhiteSpace(reader.GetString(4)))
            {
                try
                {
                    files = JsonSerializer.Deserialize<List<CachedHelixFile>>(reader.GetString(4)) ?? [];
                    if (files.Any(file => file is null))
                    {
                        files = [];
                        filesError = "Cached file metadata is invalid. No file links can be shown.";
                    }
                }
                catch (JsonException)
                {
                    filesError = "Cached file metadata is invalid. No file links can be shown.";
                }
            }

            return new HelixDetail(job, workItem, true, reader.GetString(0),
                reader.IsDBNull(1) ? null : reader.GetInt32(1), reader.GetInt32(2) != 0,
                reader.IsDBNull(3) ? null : reader.GetString(3), files, filesError);
        });
}
