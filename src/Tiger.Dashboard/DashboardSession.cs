using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Tiger.Dashboard;

internal sealed partial class DashboardSession
{
    internal const string MetadataFileName = "session.json";
    private readonly string _root;
    private SessionState? _state;

    public string Name { get; }
    public string DirectoryPath { get; }
    public string CookieName { get; }

    public DashboardSession(string root, string name)
    {
        if (!IsValidName(name))
        {
            throw new ArgumentException(NameError, nameof(name));
        }

        _root = Path.GetFullPath(root);
        Name = name.ToLowerInvariant();
        DirectoryPath = Path.Combine(_root, "sessions", Name);
        var identity = OperatingSystem.IsWindows() ? DirectoryPath.ToUpperInvariant() : DirectoryPath;
        CookieName = ".Tiger.Antiforgery." + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity)));
    }

    internal const string NameError = "--session must start with an ASCII letter or digit and contain only ASCII letters, digits, hyphens or underscores (maximum 64 characters).";

    public static bool IsValidName(string name) => SessionNamePattern().IsMatch(name);

    [GeneratedRegex(@"\A[a-zA-Z0-9][a-zA-Z0-9_-]{0,63}\z")]
    private static partial Regex SessionNamePattern();

    // The caller holds this session's ownership lock for initialization and port updates.
    public int Initialize(int requestedPort)
    {
        var metadataPath = Path.Combine(DirectoryPath, MetadataFileName);
        if (File.Exists(metadataPath))
        {
            _state = JsonSerializer.Deserialize<SessionState>(File.ReadAllText(metadataPath))
                ?? throw new JsonException($"Session metadata must be an object: {metadataPath}");
            if (_state.Version != 1 || _state.Port is < 1 or > 65535)
            {
                throw new JsonException($"Invalid session version or port: {metadataPath}");
            }
        }
        else
        {
            Seed("config.json", JsonSerializer.Serialize(TigerConfig.CreateDefault(), JsonOptions.Indented));
            Seed("helix.txt");
            _state = new SessionState { Version = 1, Port = null };
            SaveState(_state);
        }

        return requestedPort == 0 ? _state.Port ?? 0 : requestedPort;
    }

    public void RememberPort(int port)
    {
        if (port is < 1 or > 65535)
        {
            throw new ArgumentOutOfRangeException(nameof(port));
        }

        var state = (_state ?? throw new InvalidOperationException("Session has not been initialized.")) with { Port = port };
        SaveState(state);
        _state = state;
    }

    private void Seed(string fileName, string? defaultContent = null)
    {
        var destination = Path.Combine(DirectoryPath, fileName);
        if (File.Exists(destination))
        {
            return;
        }

        var source = Path.Combine(_root, fileName);
        if (File.Exists(source))
        {
            WriteAtomic(destination, File.ReadAllText(source));
        }
        else if (defaultContent is not null)
        {
            WriteAtomic(destination, defaultContent);
        }
    }

    private void SaveState(SessionState state) =>
        WriteAtomic(Path.Combine(DirectoryPath, MetadataFileName), JsonSerializer.Serialize(state, JsonOptions.Indented));

    private static void WriteAtomic(string path, string content)
    {
        var temporary = path + ".tmp";
        try
        {
            File.WriteAllText(temporary, content);
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    private sealed record SessionState
    {
        [JsonPropertyName("version")]
        public required int Version { get; init; }
        [JsonPropertyName("port")]
        public required int? Port { get; init; }
    }
}
