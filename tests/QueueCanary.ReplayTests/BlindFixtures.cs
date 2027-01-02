using QueueCanary.Core;

/// What QueueCanary cannot see and the report to copy, docs/end-state.md section 2.3.13.
[ReplayFixture]
internal static class BlindFixtures
{
    private static readonly string[] Keys = ["closed", "polling", "limits", "orgs", "selfhosted", "unwatched", "logs", "approvals",
        "concurrency", "incident", "private", "notices", "devices"];

    // A Mac signed in through the GitHub CLI, notifications on, status page read, nothing unusual seen.
    private static readonly BlindInput Desktop = new(Cli: true, Token: false, Background: true, Browser: false, Tray: true, Notices: true,
        SelfHosted: false, OtherOwners: false, Private: false, Unwatched: 0, StatusFeed: true, Demo: false);
    private static readonly BlindInput Phone = Desktop with { Cli = false, Token = true, Background = false, Tray = false };
    private static readonly BlindInput Tab = Phone with { Browser = true };
    private static readonly BlindInput Terminal = Desktop with { Background = false, Tray = false };

    private static void Check(bool condition, string description)
    {
        if (!condition) throw new InvalidOperationException(description);
    }

    private static string Now(BlindInput input) => string.Join(" ", Blindspots.All(input).Where(b => b.Now).Select(b => b.Key));
    private static string Detail(BlindInput input, string key) => Blindspots.All(input).Single(b => b.Key == key).Detail;

    public static void Run()
    {
        Spots();
        Notes();
        Health();
        Report();
        Console.WriteLine("PASS blindspots and diagnostics");
    }

    private static void Spots()
    {
        var quiet = Blindspots.All(Desktop);
        Check(quiet.Select(b => b.Key).SequenceEqual(Keys), $"Thirteen keys in the listed order: {string.Join(" ", quiet.Select(b => b.Key))}");
        Check(quiet.All(b => b.Title.Length > 0 && b.Detail.EndsWith('.') && !b.Now), "Each has a title and a sentence, and none is marked on a quiet desktop");
        Check(quiet.Select(b => b.Title).Distinct().Count() == 13, "Thirteen different titles");

        // Every device and every reading: the same thirteen, the marked ones first, each part in the listed order.
        string[] never = ["polling", "limits", "logs", "approvals", "concurrency", "devices"];
        for (int bits = 0; bits < 1 << 11; bits++)
        foreach (int unwatched in new[] { 0, 1, 7 })
        {
            bool Bit(int n) => (bits >> n & 1) == 1;
            var all = Blindspots.All(new(Bit(0), Bit(1), Bit(2), Bit(3), Bit(4), Bit(5), Bit(6), Bit(7), Bit(8), unwatched, Bit(9), Bit(10)));
            var expected = Keys.Where(k => all.Single(b => b.Key == k).Now).Concat(Keys.Where(k => !all.Single(b => b.Key == k).Now));
            Check(all.Length == 13 && all.Select(b => b.Key).SequenceEqual(expected), $"Input {bits}, {unwatched}: thirteen, marked first");
            Check(!all.Any(b => b.Now && never.Contains(b.Key)), $"Input {bits}, {unwatched}: what is true everywhere is never marked");
        }

        Check(Now(Phone) == "closed private", $"A phone stops checking when suspended and reads with a token: {Now(Phone)}");
        Check(Now(Tab) == "closed private", $"A browser tab: {Now(Tab)}");
        Check(Now(Terminal) == "closed", $"A terminal checks only while it runs: {Now(Terminal)}");
        Check(Now(Desktop) == "", $"A desktop on the GitHub CLI: {Now(Desktop)}");
        Check(Now(Desktop with { Token = true }) == "private", "A desktop on a token cannot see what the token cannot read");
        Check(Now(Desktop with { Private = true }) == "private", "A repository known to be out of reach is marked on any sign-in");
        Check(Now(Desktop with { Notices = false }) == "notices" && Now(Desktop with { StatusFeed = false }) == "incident", "Notifications off, status page unread");
        Check(Now(Desktop with { SelfHosted = true, OtherOwners = true, Unwatched = 2 }) == "orgs selfhosted unwatched", "What the readings show");
        // The demo reads nothing, so only what its readings show is marked: three on every device.
        var demo = new BlindInput(false, false, false, false, false, true, SelfHosted: true, OtherOwners: true, Private: true, Unwatched: 1, StatusFeed: false, Demo: true);
        Check(Now(demo) == "orgs selfhosted unwatched" && Now(demo with { Cli = true, Background = true, Tray = true }) == Now(demo), $"The demo marks three: {Now(demo)}");

        string[] closed = [Detail(Desktop, "closed"), Detail(Desktop with { Tray = false }, "closed"), Detail(Phone, "closed"), Detail(Tab, "closed"), Detail(Terminal, "closed")];
        Check(closed.Distinct().Count() == 5 && closed[3].Contains("this tab") && closed[4].Contains("terminal") && closed[2].Contains("suspends"),
            "Each kind of device says when it stops checking");
        Check(Detail(Desktop, "unwatched").StartsWith("Repositories that are not watched are checked about every ten minutes")
            && Detail(Desktop with { Unwatched = 1 }, "unwatched").StartsWith("1 repository is not watched. It is checked")
            && Detail(Desktop with { Unwatched = 7 }, "unwatched").StartsWith("7 repositories are not watched. They are checked"), "Unwatched repositories are counted in words");
        Check(Detail(Phone, "private").Contains("your token") && Detail(Desktop, "private").Contains("your sign-in"), "The private entry names the sign-in");
        Check(Detail(Desktop, "incident") != Detail(Desktop with { StatusFeed = false }, "incident") && Detail(Desktop, "notices") != Detail(Phone with { Notices = false }, "notices"),
            "The status page and notification entries say which way the switch is");
    }

    private static void Notes()
    {
        Check(Blindspots.AlertNote(Desktop) == "" && Blindspots.AlertNote(Desktop with { Tray = false, Token = true }) == "", "A desktop with notifications on has no note");
        Check(Blindspots.AlertNote(Phone) == "Alerts arrive only while QueueCanary is open on screen.", "Phone note");
        Check(Blindspots.AlertNote(Tab) == "Alerts arrive only while this tab is open.", "Browser note");
        Check(Blindspots.AlertNote(Terminal) == "Alerts are a bell in this terminal, and only while it runs." && Blindspots.AlertNote(Terminal with { Token = true }) == Blindspots.AlertNote(Terminal),
            "Terminal note, whatever the sign-in");
        foreach (var device in new[] { Desktop, Phone, Tab, Terminal })
            Check(Blindspots.AlertNote(device with { Notices = false }) == "Notifications are off for QueueCanary in system settings.", "Denied note comes first on every device");
    }

    private static void Health()
    {
        var facts = new SessionFacts(Started: 1000, Requests: 42, Failures: 3, Refreshes: 9, SkippedStarts: 2, Disappeared: 1, Gaps: 4, LastSuccess: 4000, RateLimitedUntil: 0);
        var health = DiagnosticRules.Health(facts, "", 4600);
        Check(health.Select(f => f.Title).SequenceEqual(["Last complete watchlist check", "GitHub requests", "Watchlist refreshes", "Incomplete checks or gaps",
            "Queued → finished between checks", "Queued → no longer visible", "History"]), "Seven facts: today's six, then History");
        Check(health.Select(f => f.Detail).SequenceEqual(["10m ago", "42 · 3 failed", "9", "4", "2", "1", "Saved on this device"]), $"Their values: {string.Join(" | ", health.Select(f => f.Detail))}");
        Check(DiagnosticRules.Health(facts, "", 4059)[0].Detail == "Just now" && DiagnosticRules.Health(facts with { LastSuccess = 0 }, "", 4600)[0].Detail == "None yet", "A check under a minute old, and none yet");
        Check(DiagnosticRules.Health(facts, "the disk is full", 4600)[6].Detail == "Can't be saved: the disk is full. Alerts may repeat after a restart."
            && DiagnosticRules.Health(facts, " The disk is full. ", 4600)[6].Detail == "Can't be saved: The disk is full. Alerts may repeat after a restart.", "History that can't be saved says why, with one full stop");
        var zero = DiagnosticRules.Health(new(0, 0, 0, 0, 0, 0, 0, 0, 0), "", 0);
        Check(zero.Length == 7 && zero.All(f => f.Detail.Length > 0), "Zero counts still give seven facts");

        var meanings = DiagnosticRules.Meanings;
        Check(meanings.Select(m => m.Title).SequenceEqual(["Queued", "Waiting", "Pending", "Requested"]) && meanings.All(m => m.Detail.EndsWith('.')), "Four status meanings");
        meanings[0] = ("Changed", "");
        Check(DiagnosticRules.Meanings[0].Title == "Queued", "A caller cannot change the meanings for the next one");
    }

    private static void Report()
    {
        // Token shapes are put together here so that no scanner reads this file as holding one.
        string classic = "ghp" + "_" + new string('A', 18) + new string('b', 18);
        string fine = "github" + "_pat_" + new string('1', 22) + "_widgets_" + new string('Z', 50);
        string old = string.Concat(Enumerable.Repeat("0123456789abcdef", 3))[..40];
        string[] tokens = [classic, fine, old];

        var facts = new SessionFacts(1000, 42, 3, 9, 2, 1, 4, 4000, 5500);
        string[] recent = [.. Enumerable.Range(1, 25).Select(n => $"note {n:00}: Octo-Org/Widgets read failed"),
            $"header was Authorization: Bearer {classic}", $"fine-grained {fine} refused", $"old {old} refused",
            "octo-org/widgets-site and WIDGETS, owned by octo-org; solo is alone\nsecond line"];
        var shown = new DiagnosticInput("1.2.3", "macOS 27.2", ".NET 11.0.0", facts, "", 4, 2, ["octo-org/widgets", "octo-org/widgets-site", "solo"], recent, false);
        string open = DiagnosticRules.Report(shown, 4600);
        string[] lines = open.Split('\n');
        Check(lines[0] == "QueueCanary diagnostics" && lines.Contains("Version: 1.2.3") && lines.Contains("Platform: macOS 27.2") && lines.Contains("Runtime: .NET 11.0.0")
            && lines.Contains("Running for: 1h"), "The report starts with version, platform and runtime");
        Check(DiagnosticRules.Health(facts, "", 4600).All(f => lines.Contains($"{f.Title}: {f.Detail}")), "It holds the seven health facts");
        Check(lines.Contains("Watched repositories: 4") && lines.Contains("Owners: 2") && lines.Contains("Names: shown"), "It holds the counts");
        Check(lines.Contains("GitHub asked QueueCanary to slow down: for another 15m") && !DiagnosticRules.Report(shown, 5500).Contains("slow down"), "A rate limit is reported only while it lasts");
        var notes = lines.SkipWhile(l => l != "Recent:").Skip(1).ToArray();
        Check(notes.Length == 20 && notes.All(n => n.StartsWith("- ")) && notes[0] == "- note 10: Octo-Org/Widgets read failed" && !open.Contains("note 09"), "The last 20 notes, oldest first, one line each");
        Check(notes[^1] == "- octo-org/widgets-site and WIDGETS, owned by octo-org; solo is alone second line", "A note's line break does not start a new line");

        string hidden = DiagnosticRules.Report(shown with { HideNames = true, Store = "can't open octo-org/widgets.db" }, 4600);
        foreach (string name in new[] { "octo-org", "widgets", "solo" })
            Check(!hidden.Contains(name, StringComparison.OrdinalIgnoreCase), $"Hidden names: {name} is gone");
        Check(hidden.Contains("- note 10: owner-1/repo-1 read failed") && hidden.Contains("- owner-1/repo-2 and repo-1, owned by owner-1; owner-2 is alone second line"),
            "Each name keeps one placeholder, whatever its case, and a longer name is not cut by a shorter one");
        Check(hidden.Contains("History: Can't be saved: can't open owner-1/repo-1.db. Alerts") && hidden.Split('\n').Contains("Names: replaced"), "The store's reason is covered too");
        foreach (string report in new[] { open, hidden, DiagnosticRules.Report(shown with { Version = classic, Platform = fine, Runtime = old, Store = classic }, 4600) })
        foreach (string token in tokens)
            Check(!report.Contains(token) && !report.Contains(token[..24]) && !report.Contains(token[^16..]), "No planted token is in the report, whole or in part");
        Check(hidden.Contains("- fine-grained [token removed] refused") && open.Contains("Bearer [token removed]") && open.Contains("- old [token removed] refused"), "A token leaves a mark where it was");

        // A name that is a placeholder's own word, a name inside a word, and a word that is both owner and repository.
        string tricky = DiagnosticRules.Report(new("", "", "", facts, "", 0, 0, ["octo/repo", "octo/owner", "ci/ci", "octo/a"],
            ["octo/repo failed; owner passed; circle ci a1 a"], true), 4600);
        Check(tricky.Contains("- owner-1/repo-1 failed; repo-2 passed; circle repo-3 a1 repo-4"), $"Placeholders are never replaced again and whole words only: {tricky.Split('\n')[^1]}");
        Check(tricky.Contains("Version: unknown") && tricky.Contains("Platform: unknown"), "An empty field says unknown");
        Check(DiagnosticRules.Report(shown with { Recent = [], Names = [] }, 4600).EndsWith("Recent: nothing"), "No notes says so");

        string big = new('x', 3000);
        var flood = new DiagnosticInput(big, big, big, facts, big, int.MaxValue, int.MaxValue, [.. Enumerable.Range(0, 300).Select(n => $"owner{n}/repository{n}")],
            [.. Enumerable.Range(0, 100).Select(n => $"owner{n}/repository{n} {big} 😀")], true);
        string largest = DiagnosticRules.Report(flood, int.MaxValue);
        Check(largest.Length < 8000 && largest.Split('\n').Count(l => l.StartsWith("- ")) == 20, $"The largest report is under 8,000 characters: {largest.Length}");
        Check(open.Length < 8000 && hidden.Length < 8000, "An ordinary report is under 8,000 characters");
        // The cut falls between the two halves of the face, so both halves go.
        string cut = DiagnosticRules.Report(shown with { Recent = [new string('x', 198) + "😀yy"] }, 4600).Split('\n')[^1];
        Check(cut == "- " + new string('x', 198) + "…", $"A long note is cut to 200 characters and never through a character: {cut.Length}");
    }
}
