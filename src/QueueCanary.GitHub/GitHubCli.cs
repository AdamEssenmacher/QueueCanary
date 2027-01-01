using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace QueueCanary.GitHub;

public interface IGitHubApi
{
    Task<JsonElement> GetAsync(string path, CancellationToken cancellation);
}

/// GitHub CLI owns authentication. Only parsed response bodies cross this boundary.
public sealed class GitHubCli : IGitHubApi
{
    private static readonly string[] Paths = ["/opt/homebrew/bin/gh", "/usr/local/bin/gh", "/usr/bin/gh"];

    public async Task<JsonElement> GetAsync(string path, CancellationToken cancellation)
    {
        var binary = Paths.FirstOrDefault(File.Exists) ?? throw new FeedException("GitHub CLI missing");
        var start = new ProcessStartInfo(binary)
        {
            ArgumentList = { "api", "--hostname", "github.com", "--method", "GET", path },
            UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
            WorkingDirectory = Path.GetTempPath()
        };
        start.Environment["GH_PROMPT_DISABLED"] = "1";
        start.Environment["GH_NO_UPDATE_NOTIFIER"] = "1";
        start.Environment.Remove("GH_DEBUG");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        timeout.CancelAfter(TimeSpan.FromSeconds(18));
        cancellation.ThrowIfCancellationRequested();
        using var process = Process.Start(start) ?? throw new FeedException("Cannot launch gh");
        try
        {
            var body = process.StandardOutput.ReadToEndAsync(timeout.Token);
            var errors = process.StandardError.ReadToEndAsync(timeout.Token);
            await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
            string error = await errors.ConfigureAwait(false);
            string json = await body.ConfigureAwait(false);
            if (process.ExitCode != 0) throw ClassifyError(error);
            return JsonElement.Parse(json);
        }
        catch (OperationCanceledException)
        {
            if (!process.HasExited) process.Kill();
            cancellation.ThrowIfCancellationRequested();
            throw new FeedException("GitHub timed out");
        }
    }

    internal static FeedException ClassifyError(string error)
    {
        // Transport errors include request URLs. Only an HTTP marker identifies a status code.
        string status = Regex.Match(error, @"\bHTTP ([0-9]{3})\b").Groups[1].Value;
        // Never forward raw CLI output or headers to the UI or logs.
        return new FeedException(status switch
        {
            "401" => FeedException.SignInMessage,
            "429" => "Rate limited",
            _ when error.Contains("rate limit", StringComparison.OrdinalIgnoreCase) => "Rate limited",
            _ when error.Contains("gh auth login", StringComparison.Ordinal) => FeedException.SignInMessage,
            "403" or "404" => "Access unavailable",
            _ => "GitHub unavailable"
        }) { NotFound = status == "404" };
    }
}

public sealed class FeedException(string message) : Exception(message)
{
    internal const string SignInMessage = "Sign in with gh auth login";
    /// Where the app holds the token itself, there is no GitHub CLI to sign in with.
    internal const string TokenMessage = "Sign in to GitHub";
    public bool SignInRequired => Message is SignInMessage or TokenMessage;
    /// GitHub has nothing at this address. A forbidden read is different, because the item may still exist.
    public bool NotFound { get; init; }
}
