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
    private readonly Func<string?> find;

    public GitHubCli() : this(Locate) { }

    /// Fixtures say where the CLI is, so no test runs the one that is installed.
    internal GitHubCli(Func<string?> find) => this.find = find;

    /// The CLI a request would run, or null when this machine has none. It is looked up for every request,
    /// so a CLI installed while the app runs is found.
    public static string? Locate() =>
        CliLookup.Find(Runnable, Environment.GetEnvironmentVariable("PATH"), OperatingSystem.IsWindows());

    /// A shell passes over a file it may not run, so a stray `gh` earlier on PATH does not hide the real one.
    internal static bool Runnable(string file)
    {
        if (!File.Exists(file)) return false;
        if (OperatingSystem.IsWindows()) return true;
        try { return (File.GetUnixFileMode(file) & (UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute)) != 0; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    public async Task<JsonElement> GetAsync(string path, CancellationToken cancellation)
    {
        var binary = find() ?? throw new FeedException("GitHub CLI missing");
        string[] arguments = ["api", "--hostname", "github.com", "--method", "GET", path];
        var start = new ProcessStartInfo(binary)
        {
            UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
            WorkingDirectory = Path.GetTempPath()
        };
        // cmd.exe runs a .cmd shim and would read the & of a query as the end of the command. Quote for it, or send nothing.
        if (CliLookup.Shim(binary)) start.Arguments = CliLookup.ShimArguments(arguments) ?? throw new FeedException("GitHub unavailable");
        else foreach (string argument in arguments) start.ArgumentList.Add(argument);
        start.Environment["GH_PROMPT_DISABLED"] = "1";
        start.Environment["GH_NO_UPDATE_NOTIFIER"] = "1";
        start.Environment.Remove("GH_DEBUG");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        timeout.CancelAfter(TimeSpan.FromSeconds(18));
        cancellation.ThrowIfCancellationRequested();
        using var process = Launch(start);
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

    /// The file can go, or prove not to be a program, between the lookup and here.
    private static Process Launch(ProcessStartInfo start)
    {
        try { return Process.Start(start) ?? throw new FeedException("Cannot launch gh"); }
        catch (System.ComponentModel.Win32Exception) { throw new FeedException("Cannot launch gh"); }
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
