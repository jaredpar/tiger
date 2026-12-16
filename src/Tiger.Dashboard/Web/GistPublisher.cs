using System.Diagnostics;

namespace Tiger.Dashboard.Web;

/// <summary>Creates GitHub gists through the user's gh CLI authentication.</summary>
internal static class GistPublisher
{
    public const string InvalidUrlMessage =
        "GitHub did not return a valid HTTPS gist URL. Check your gists before retrying; publication may have succeeded.";

    public static Func<string, CancellationToken, Task<string>> Create(string fileName, bool isPublic) =>
        (content, ct) => PublishAsync(content, fileName, isPublic, ct);

    public static bool IsGistUrl(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme == "https" && uri.Host == "gist.github.com"
        && uri.UserInfo.Length == 0;

    private static async Task<string> PublishAsync(string content, string fileName, bool isPublic, CancellationToken ct)
    {
        var startInfo = new ProcessStartInfo("gh")
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            ArgumentList = { "gist", "create" },
        };
        if (isPublic)
        {
            startInfo.ArgumentList.Add("--public");
        }
        startInfo.ArgumentList.Add("--filename");
        startInfo.ArgumentList.Add(fileName);
        startInfo.ArgumentList.Add("-");
        using var process = new Process { StartInfo = startInfo };
        process.Start();
        using var registration = ct.Register(() =>
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        });
        var output = process.StandardOutput.ReadToEndAsync(ct);
        var error = process.StandardError.ReadToEndAsync(ct);
        await process.StandardInput.WriteAsync(content.AsMemory(), ct);
        process.StandardInput.Close();
        await process.WaitForExitAsync(ct);
        var stdout = await output;
        var stderr = await error;
        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException($"gh gist create failed (exit {process.ExitCode}): {stderr.Trim()}. Check your gists before retrying.");
        }
        return stdout.Trim();
    }
}
