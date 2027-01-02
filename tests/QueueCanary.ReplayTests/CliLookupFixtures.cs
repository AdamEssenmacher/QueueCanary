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
    }

    /// cmd.exe runs a .cmd file and reads its command line by its own rules.
    private static void Shims()
    {
        Check(CliLookup.Shim(@"C:\Tools\gh.cmd") && CliLookup.Shim(@"C:\Tools\GH.CMD") && CliLookup.Shim(@"C:\Tools\gh.bat"), "A .cmd or .bat file is a shim");
        Check(!CliLookup.Shim(@"C:\Tools\gh.exe") && !CliLookup.Shim("/usr/bin/gh") && !CliLookup.Shim(@"C:\gh.cmd\gh.exe"), "A program is not a shim");
        Check(CliLookup.ShimArguments(["api", "--method", "GET", "repos/o/r/actions/runs?status=queued&per_page=100"])
            == "\"api\" \"--method\" \"GET\" \"repos/o/r/actions/runs?status=queued&per_page=100\"", "Every argument to a shim is quoted, so & stays in the query");
        Check(CliLookup.ShimArguments(["a b", "c|d>e<f^g"]) == "\"a b\" \"c|d>e<f^g\"", "Quotes make cmd.exe's other characters plain");
        foreach (string unsafeArgument in new[] { "a\"&calc&\"", "%PATH%", "users/%41", "!x!", "a\nb", "a\rb", @"a\" })
            Check(CliLookup.ShimArguments(["api", unsafeArgument]) is null, $"A shim is not given {unsafeArgument.ReplaceLineEndings("<line break>")}");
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

            var cli = new GitHubCli(() => CliLookup.Find(GitHubCli.Runnable, path, false));
            var answer = await cli.GetAsync("user/repos?affiliation=owner&per_page=100", default);
            Check(answer.GetProperty("count").GetInt32() == 6
                && answer.GetProperty("arguments").GetString() == "api --hostname github.com --method GET user/repos?affiliation=owner&per_page=100",
                "The CLI that was found is run with a read-only request, and the query arrives whole");
            Check(answer.GetProperty("prompt").GetString() == "1" && answer.GetProperty("notifier").GetString() == "1"
                && answer.GetProperty("debug").GetString() == "", "The CLI is told not to prompt, not to look for updates and not to trace");
            var refused = await Failure(new GitHubCli(() => script), "missing");
            Check(refused is { Message: "Access unavailable", NotFound: true }, "A failed request is still read from the CLI's error text");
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
