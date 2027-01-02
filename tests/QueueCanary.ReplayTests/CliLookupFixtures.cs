using System.Reflection;
using System.Text.Json;
using QueueCanary.Core;
using QueueCanary.GitHub;

/// Where QueueCanary looks for the GitHub CLI, asked of file systems that exist only here.
/// The last part starts a stand-in script through GitHubCli. No test runs an installed CLI.
[ReplayFixture]
internal static class CliLookupFixtures
{
    private const string Programs = @"C:\Program Files";
    private static readonly string[] UnixPlaces =
        ["/opt/homebrew/bin/gh", "/usr/local/bin/gh", "/usr/bin/gh", "/home/linuxbrew/.linuxbrew/bin/gh"];

    private static void Check(bool condition, string description)
    {
        if (!condition) throw new InvalidOperationException(description);
    }

    /// One lookup on a file system that holds only `files`. Every question it was asked is kept in `Asked`.
    private sealed class Disk(params string[] files)
    {
        public readonly List<string> Asked = [];

        private bool Exists(string file)
        {
            Asked.Add(file);
            return files.Contains(file, StringComparer.Ordinal);
        }

        public string? Unix(string? path) => CliLookup.Find(Exists, path, false);
        public string? Windows(string? path, string? programs = Programs) => CliLookup.Find(Exists, path, true, programs);
    }

    public static void Run() => UiThread.Run(Body);

    private static async Task Body()
    {
        Unix();
        Windows();
        Shims();
        await FeedPaths();
        await Launches();
        Console.WriteLine("PASS cli lookup");
    }

    private static void Unix()
    {
        // PATH comes first and keeps its order.
        Check(new Disk("/srv/tools/bin/gh", "/opt/homebrew/bin/gh").Unix("/srv/empty:/srv/tools/bin:/opt/homebrew/bin") == "/srv/tools/bin/gh",
            "A CLI on PATH is found before the fixed places");
        Check(new Disk("/srv/a/gh", "/srv/b/gh").Unix("/srv/b:/srv/a") == "/srv/b/gh", "The first PATH entry that has the CLI wins");
        Check(new Disk("/srv/tools/bin/gh").Unix("/srv/tools/bin/") == "/srv/tools/bin/gh", "A trailing slash on a PATH entry is not doubled");
        Check(new Disk("/gh").Unix("/") == "/gh", "The root folder is a PATH entry like any other");
        Check(new Disk("/srv/my tools/gh").Unix("/srv/my tools") == "/srv/my tools/gh", "A space is part of a Unix folder name");
        Check(new Disk("/srv/a;/srv/b/gh").Unix("/srv/a;/srv/b") == "/srv/a;/srv/b/gh", "A semicolon does not separate Unix entries");

        // Then the fixed places, in the stated order, each one on its own too.
        var none = new Disk();
        Check(none.Unix(null) is null && none.Asked.SequenceEqual(UnixPlaces), "With no PATH the four fixed places are asked about in order, and nothing else");
        Check(new Disk().Unix("") is null, "An empty PATH and no CLI gives nothing");
        foreach (string place in UnixPlaces)
            Check(new Disk(place).Unix("/srv/empty") == place, $"{place} is found when PATH has no CLI");
        Check(new Disk(UnixPlaces).Unix(null) == UnixPlaces[0] && new Disk(UnixPlaces[1..]).Unix(null) == UnixPlaces[1],
            "The fixed places keep their order");

        // An empty or relative entry is the working directory to a shell. The lookup never asks about it.
        var relative = new Disk("gh", "./gh", "bin/gh", "/gh", "~/bin/gh", " /srv/a/gh");
        Check(relative.Unix(":.:bin::~/bin: /srv/a:") is null, "Empty and relative PATH entries are passed over");
        Check(relative.Asked.SequenceEqual(UnixPlaces), "Nothing is asked about a relative PATH entry");

        // Unix looks for `gh` only, and never in the Windows place.
        var foreign = new Disk("/srv/a/gh.exe", "/srv/a/gh.cmd", @"C:\Program Files\GitHub CLI\gh.exe");
        Check(foreign.Unix("/srv/a") is null && foreign.Asked.All(file => file.EndsWith("/gh", StringComparison.Ordinal) && !file.Contains('\\')),
            "Unix asks only about files named gh");
        var twice = new Disk();
        Check(twice.Unix("/usr/bin:/usr/bin") is null && twice.Asked.Count(file => file == "/usr/bin/gh") == 1, "A place is asked about once");
    }

    private static void Windows()
    {
        Check(new Disk(@"C:\Tools\gh\gh.exe").Windows(@"C:\Windows\system32;C:\Tools\gh") == @"C:\Tools\gh\gh.exe", "gh.exe on PATH is found");
        Check(new Disk(@"C:\Tools\gh\gh.cmd").Windows(@"C:\Windows\system32;C:\Tools\gh") == @"C:\Tools\gh\gh.cmd", "gh.cmd on PATH is found");
        Check(new Disk(@"C:\Tools\gh.cmd", @"C:\Tools\gh.exe").Windows(@"C:\Tools") == @"C:\Tools\gh.exe", "In one folder gh.exe comes before gh.cmd");
        Check(new Disk(@"C:\First\gh.cmd", @"C:\Second\gh.exe").Windows(@"C:\First;C:\Second") == @"C:\First\gh.cmd",
            "An earlier folder's gh.cmd comes before a later folder's gh.exe");
        Check(new Disk(@"C:\Tools\gh.exe", @"C:\Program Files\GitHub CLI\gh.exe").Windows(@"C:\Tools") == @"C:\Tools\gh.exe",
            "PATH comes before Program Files");
        var order = new Disk();
        Check(order.Windows(@"C:\First;C:\Second") is null && order.Asked.SequenceEqual(
                [@"C:\First\gh.exe", @"C:\First\gh.cmd", @"C:\Second\gh.exe", @"C:\Second\gh.cmd", @"C:\Program Files\GitHub CLI\gh.exe"]),
            "Windows asks about both names in each folder, then Program Files, and nothing else");

        // The ways Windows writes an entry.
        Check(new Disk(@"C:\Program Files\Tools\gh.exe").Windows("C:\\Windows;\"C:\\Program Files\\Tools\"") == @"C:\Program Files\Tools\gh.exe",
            "Quotes around a PATH entry are dropped");
        Check(new Disk(@"C:\Tools\gh.exe").Windows(@"C:\Tools\") == @"C:\Tools\gh.exe", "A trailing backslash is not doubled");
        Check(new Disk(@"C:\gh.exe").Windows(@"C:\") == @"C:\gh.exe", "A drive's root is a PATH entry like any other");
        Check(new Disk(@"C:/Tools\gh.exe").Windows("C:/Tools/") == @"C:/Tools\gh.exe", "Forward slashes in an entry are kept");
        Check(new Disk(@"D:\Tools\gh.exe").Windows(@"C:\Windows ; D:\Tools ") == @"D:\Tools\gh.exe", "Spaces around an entry are dropped");
        Check(new Disk(@"\\server\share\bin\gh.exe").Windows(@"\\server\share\bin") == @"\\server\share\bin\gh.exe", "A network share is a full path");
        Check(new Disk(@"C:\Tools\gh.exe").Windows(@"C:\Empty;C:\Tools") == @"C:\Tools\gh.exe" && new Disk(@"C\gh.exe", @"\Tools\gh.exe").Windows(@"C:\Tools") is null,
            "A colon belongs to the drive and does not separate entries");

        // Entries that depend on where the process stands are never asked about.
        var relative = new Disk("gh.exe", @".\gh.exe", @"bin\gh.exe", @"\Tools\gh.exe", @"C:Tools\gh.exe", @"\gh.exe", @"%USERPROFILE%\bin\gh.exe", @"\\\gh.exe");
        Check(relative.Windows(@";.;bin;\Tools;C:Tools;%USERPROFILE%\bin;\\;\\\;"""";") is null, "Empty, relative and drive-relative entries are passed over");
        Check(relative.Asked.SequenceEqual([@"C:\Program Files\GitHub CLI\gh.exe"]), "Nothing is asked about a relative entry");

        // The installer's folder, wherever Program Files is.
        Check(new Disk(@"C:\Program Files\GitHub CLI\gh.exe").Windows(null) == @"C:\Program Files\GitHub CLI\gh.exe", "The installer's folder is found with no PATH");
        Check(new Disk(@"D:\Apps\GitHub CLI\gh.exe").Windows(@"C:\Windows", @"D:\Apps\") == @"D:\Apps\GitHub CLI\gh.exe", "Program Files on another drive is followed");
        foreach (string? programs in new[] { null, "", "Program Files", @"\Program Files" })
        {
            var unset = new Disk(@"GitHub CLI\gh.exe", @"\GitHub CLI\gh.exe", @"Program Files\GitHub CLI\gh.exe", @"\Program Files\GitHub CLI\gh.exe");
            Check(unset.Windows(null, programs) is null && unset.Asked.Count == 0, $"Program Files given as '{programs}' is not asked about");
        }

        // Windows never asks about a bare `gh` or a Unix place.
        var foreign = new Disk([@"C:\Tools\gh", .. UnixPlaces]);
        Check(foreign.Windows(@"C:\Tools") is null && foreign.Asked.All(file => file.EndsWith(".exe", StringComparison.Ordinal) || file.EndsWith(".cmd", StringComparison.Ordinal)),
            "Windows asks only about gh.exe and gh.cmd");

        // The signature the app calls. Found on PATH, so the machine's own Program Files is not in the answer.
        Check(CliLookup.Find(file => file == @"C:\Tools\gh.cmd", @"C:\Tools", true) == @"C:\Tools\gh.cmd"
            && CliLookup.Find(file => file == "/usr/bin/gh", null, false) == "/usr/bin/gh"
            && CliLookup.Find(_ => false, "/srv/a", false) is null, "The public lookup gives the same answers");
        // It reads Program Files from the environment. Set for this check only.
        const string installed = @"Q:\Fixture Programs\GitHub CLI\gh.exe";
        string? machine = Environment.GetEnvironmentVariable("ProgramFiles");
        try
        {
            Environment.SetEnvironmentVariable("ProgramFiles", @"Q:\Fixture Programs");
            Check(CliLookup.Find(file => file == installed, null, true) == installed, "The public lookup follows the environment's Program Files");
            Check(CliLookup.Find(file => file == installed, "/srv/a", false) is null, "Unix does not read Program Files");
        }
        finally { Environment.SetEnvironmentVariable("ProgramFiles", machine); }
    }

    /// cmd.exe runs a .cmd file and reads its command line by its own rules.
    private static void Shims()
    {
        Check(CliLookup.Shim(@"C:\Tools\gh.cmd") && CliLookup.Shim(@"C:\Tools\GH.CMD") && CliLookup.Shim(@"C:\Tools\gh.bat"), "A .cmd or .bat file is a shim");
        Check(!CliLookup.Shim(@"C:\Tools\gh.exe") && !CliLookup.Shim("/usr/bin/gh") && !CliLookup.Shim(@"C:\gh.cmd\gh.exe"), "A program is not a shim");
        Check(CliLookup.ShimArguments(["api", "--method", "GET", "repos/o/r/actions/runs?status=queued&per_page=100"])
            == "\"api\" \"--method\" \"GET\" \"repos/o/r/actions/runs?status=queued&per_page=100\"", "Every argument to a shim is quoted, so & stays in the query");
        Check(CliLookup.ShimArguments(["a b", "c|d>e<f^g"]) == "\"a b\" \"c|d>e<f^g\"", "Quotes make cmd.exe's other characters plain");
        foreach (string unsafeArgument in new[] { "a\"&calc&\"", "%PATH%", "users/%PATH%", "100%", "a%4", "a%4g", "a%g4", "%%41", "!x!", "a\nb", "a\rb", @"a\" })
            Check(CliLookup.ShimArguments(["api", unsafeArgument], _ => false) is null, $"A shim is not given {unsafeArgument.ReplaceLineEndings("<line break>")}");

        // A query's own escapes pass, because cmd.exe keeps a % that names no variable. They do not pass when it would name one.
        Check(CliLookup.ShimArguments(["api", "users/%41?created=%3E%3d1"], _ => false) == "\"api\" \"users/%41?created=%3E%3d1\"",
            "An escape of two hexadecimal digits reaches a shim as written");
        Check(CliLookup.ShimArguments(["api", "a%3E%3Db"], name => name == "3E") is null, "An escape is refused when a variable is named by the text up to the next %");
        Check(CliLookup.ShimArguments(["api", "a%41%42%43"], name => name == "42") is null, "Every % can start a variable's name, also one that ended another");
        Check(CliLookup.ShimArguments(["api", "a%41:b%42"], name => name == "41") is null, "A variable's name ends at a colon");
        Check(CliLookup.ShimArguments(["api", "a%41:b%42"], name => name == "b") is not null && CliLookup.ShimArguments(["api", "a%41"], _ => true) is not null,
            "A name that is not between two % is not looked up");
        Check(CliLookup.ShimArguments(["a%41", "b%42"], name => name == "41\" \"b") is null, "The whole line is read, across arguments");
        foreach (string computed in new[] { "users/%CD%A0", "users/%cd%A0", "a%DATE%41", "a%CD:~0,1%41" })
            Check(CliLookup.ShimArguments(["api", computed], _ => false) is null, $"A shim is not given {computed}, which cmd.exe would fill in itself");
        Check(CliLookup.ShimArguments(["api", "users/%CD"], _ => false) is not null && CliLookup.ShimArguments(["api", "a%CD%2"], _ => false) is null,
            "One escape alone names no variable, and a cut-off escape is refused");
        // Asked without a list of names, it reads the environment. Set for this check only.
        Check(CliLookup.ShimArguments(["api", "a%C0FFEE%41"]) is not null, "A name the environment does not hold passes");
        try
        {
            Environment.SetEnvironmentVariable("C0FFEE", "1");
            Check(CliLookup.ShimArguments(["api", "a%C0FFEE%41"]) is null, "A name the environment holds is refused");
        }
        finally { Environment.SetEnvironmentVariable("C0FFEE", null); }
    }

    /// Answers every read with nothing, and keeps what was asked.
    private sealed class Recorder : IGitHubApi
    {
        public readonly List<string> Paths = [];

        public Task<JsonElement> GetAsync(string path, CancellationToken token)
        {
            Paths.Add(path);
            return Task.FromResult(JsonElement.Parse(path == "user" ? """{"id":1,"login":"o"}"""
                : path == "rate_limit" ? """{"resources":{"core":{"remaining":1,"limit":1,"reset":1}}}"""
                : path.Contains("/repos?") ? "[]" : """{"total_count":0,"workflow_runs":[],"jobs":[]}"""));
        }
    }

    /// The paths the feeds really ask for. A shim must be able to take each one, or that read never works on Windows.
    private static async Task FeedPaths()
    {
        var api = new Recorder();
        var feed = new ActionsFeed(api, TimeProvider.System);
        var owners = new OwnerDiscovery(api, TimeProvider.System);
        var project = new Repository("r", "o", "r");
        await feed.FinishedSinceAsync(project, 1_800_000_000, default);
        await feed.JobsAsync(project, new Workflow(7, 2, 1, "CI", "main", "completed"), default);
        var read = await feed.RefreshAsync("o", [ProjectSample.Empty(project)], default);
        Check(read is [{ Fresh: true }], "The fixture's empty answers make a whole read");
        await owners.BudgetAsync(default);
        await owners.ListAsync("o", "o", [], default);
        await owners.ListAsync("o", "An Owner", [], default);

        string[] shapes = ["user", "rate_limit", "created=%3E%3D2027-01-15T08:00:00Z&", "created=2026-12-11T08:00:00Z..2027-01-15T08:00:00Z&",
            "status=waiting&", "runs?per_page=10", "attempts/2/jobs?", "user/repos?affiliation=owner&", "users/An%20Owner/repos?type=owner&"];
        foreach (string shape in shapes)
            Check(api.Paths.Any(path => path.Contains(shape, StringComparison.Ordinal)), $"The feeds ask for a path with {shape}");
        foreach (string path in api.Paths.Distinct())
        {
            string[] arguments = ["api", "--hostname", "github.com", "--method", "GET", path];
            Check(CliLookup.ShimArguments(arguments, _ => false) == string.Join(' ', arguments.Select(a => $"\"{a}\"")), $"A shim can be given {path}");
        }
    }

    /// GitHubCli with a stand-in for `gh`: a script that answers with what it was given.
    private static async Task Launches()
    {
        var missing = await Failure(new GitHubCli(() => null));
        Check(missing is { Message: "GitHub CLI missing", SignInRequired: false }, "No CLI anywhere is reported as missing");
        var gone = await Failure(new GitHubCli(() => Path.Combine(Path.GetTempPath(), "queuecanary-no-such-folder", "gh")));
        Check(gone is { Message: "Cannot launch gh" }, "A CLI that went after it was found is a failed read, not a crash");

        // The stand-in is a shell script. Windows runs the same lookup through the fake file systems above.
        if (OperatingSystem.IsWindows()) return;
        var folder = Directory.CreateTempSubdirectory("queuecanary-cli-");
        try
        {
            string plain = Directory.CreateDirectory(Path.Combine(folder.FullName, "plain")).FullName;
            string real = Directory.CreateDirectory(Path.Combine(folder.FullName, "real")).FullName;
            // A file named gh that may not be run, earlier on PATH.
            File.WriteAllText(Path.Combine(plain, "gh"), "not a program\n");
            File.SetUnixFileMode(Path.Combine(plain, "gh"), UnixFileMode.UserRead | UnixFileMode.UserWrite);
            string script = Path.Combine(real, "gh");
            File.WriteAllText(script, """
                #!/bin/sh
                if [ "$6" = "missing" ]; then echo "gh: Not Found (HTTP 404)" >&2; exit 1; fi
                printf '{"count":%s,"arguments":"%s","prompt":"%s","notifier":"%s","debug":"%s"}' "$#" "$*" "$GH_PROMPT_DISABLED" "$GH_NO_UPDATE_NOTIFIER" "$GH_DEBUG"

                """.ReplaceLineEndings("\n"));
            File.SetUnixFileMode(script, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

            string path = $"{plain}:{Path.Combine(folder.FullName, "absent")}:{real}";
            Check(!GitHubCli.Runnable(Path.Combine(plain, "gh")) && !GitHubCli.Runnable(real) && GitHubCli.Runnable(script),
                "Only a file that may be run counts as the CLI");
            Check(CliLookup.Find(GitHubCli.Runnable, path, false) == script, "A file that may not be run does not hide the CLI after it on PATH");
            Check(CliLookup.Find(File.Exists, path, false) == Path.Combine(plain, "gh"), "The fixture's first file is on PATH ahead of the script");

            // The app's own GitHubCli, on a PATH that holds only the fixture's folders. Checked before anything is started,
            // so a GitHubCli that looks elsewhere fails here and never runs an installed CLI.
            string? machine = Environment.GetEnvironmentVariable("PATH");
            JsonElement answer;
            try
            {
                Environment.SetEnvironmentVariable("PATH", path);
                Check(GitHubCli.Locate() == script, "Locate reads this system's PATH and passes over a file that may not be run");
                var finder = typeof(GitHubCli).GetField("find", BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(new GitHubCli()) as Func<string?>;
                Check(finder?.Method == ((Func<string?>)GitHubCli.Locate).Method, "The app's GitHubCli asks Locate where the CLI is");
                answer = await new GitHubCli().GetAsync("user/repos?affiliation=owner&per_page=100", default);
            }
            finally { Environment.SetEnvironmentVariable("PATH", machine); }
            Check(answer.GetProperty("count").GetInt32() == 6
                && answer.GetProperty("arguments").GetString() == "api --hostname github.com --method GET user/repos?affiliation=owner&per_page=100",
                "The CLI that was found is run with a read-only request, and the query arrives whole");
            Check(answer.GetProperty("prompt").GetString() == "1" && answer.GetProperty("notifier").GetString() == "1"
                && answer.GetProperty("debug").GetString() == "", "The CLI is told not to prompt, not to look for updates and not to trace");
            var refused = await Failure(new GitHubCli(() => script), "missing");
            Check(refused is { Message: "Access unavailable", NotFound: true }, "A failed request is still read from the CLI's error text");

            // A shim. Here it is a script too, so only the command line made for cmd.exe is held, not cmd.exe.
            string shim = Path.Combine(real, "gh.cmd"), ran = $"{shim}.ran";
            File.WriteAllText(shim, """
                #!/bin/sh
                echo ran >> "$0.ran"
                printf '{"count":%s,"path":"%s"}' "$#" "$6"

                """.ReplaceLineEndings("\n"));
            File.SetUnixFileMode(shim, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            var behind = new GitHubCli(() => shim);
            foreach (string asked in new[] { "repos/o/r/actions/runs?status=completed&created=%3E%3D2026-12-02T00:00:00Z&per_page=100&page=1", "search/issues?q=a b|c&per_page=1" })
            {
                var given = await behind.GetAsync(asked, default);
                Check(given.GetProperty("count").GetInt32() == 6 && given.GetProperty("path").GetString() == asked, $"A shim is given {asked} whole");
            }
            var unsafeRead = await Failure(behind, "users/%PATH%");
            Check(unsafeRead is { Message: "GitHub unavailable", SignInRequired: false, NotFound: false } && File.ReadAllLines(ran).Length == 2,
                "A path that cmd.exe would change is a failed read, and the shim is not started");
        }
        finally { folder.Delete(true); }
    }

    private static async Task<FeedException?> Failure(GitHubCli cli, string path = "user")
    {
        try { await cli.GetAsync(path, default); }
        catch (FeedException e) { return e; }
        return null;
    }
}
