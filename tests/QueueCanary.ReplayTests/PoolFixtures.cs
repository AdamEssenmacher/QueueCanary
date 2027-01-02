using System.Globalization;
using QueueCanary.App;
using QueueCanary.Core;
using static System.FormattableString;

/// Runner pools, docs/end-state.md section 2.3.5: jobs grouped by owner and kind, with the limits and sizes the user sees.
/// Each case runs under three cultures, as the cases of WordsFixtures do, because Text is shown as it is.
[ReplayFixture]
internal static class PoolFixtures
{
    private const int Now = 50000;
    private const string Me = "me", Org = "org", Linux = "linux, self-hosted, x64";
    private static readonly Repository Home = new("home", Me, "Home"), Tools = new("tools", Me, "Tools"), Far = new("far", Org, "Far"),
        Guest = new("guest", "guest", "Guest");
    private static long next;

    private static void Check(bool condition, string description)
    {
        if (!condition) throw new InvalidOperationException(description);
    }

    private static Job Task(Repository project, JobStatus status = JobStatus.Running, Runner runner = Runner.Mac, string labels = "xcode-27", long run = 1) =>
        new(Invariant($"{project.Id}-{++next}"), project, "Tests", "CI", "topic", (int)run, 1, runner, labels, status, Now - 60, RunId: run);

    private static Job Hosted(Repository project, JobStatus status = JobStatus.Running) => Task(project, status, Runner.Linux, "ubuntu-latest");
    private static Job Own(Repository project, JobStatus status = JobStatus.Running, string labels = "self-hosted, linux, x64", long run = 1) =>
        Task(project, status, Runner.SelfHosted, labels, run);

    private static Workflow Run(long id, string branch = "topic", int pull = 0) => new(id, 1, (int)id, "CI", branch, "in_progress")
    {
        Origin = new(pull > 0 ? "pull_request" : "push", Invariant($"Title {id}"), Invariant($"c{id}"), "me/home", Me, pull), Created = Now - 300
    };

    private static GlanceSource Source(Repository project, Job[] jobs, Workflow[]? runs = null, bool fresh = true, int age = 5) =>
        new(project, runs ?? [], Change.Group(project, runs ?? [], jobs, Me), jobs, fresh, Now - age);

    // The first owner may run 5 Macs and 20 hosted jobs, the second 2 and 8.
    private static Pool[] Build(GlanceSource[] sources, (string, int)[]? set = null, (string, int)[]? seen = null, string[]? owners = null,
        ReferenceLimits? hosted = null) => Pools.Build(sources, new(hosted ?? new(5, 20, 2, 8), set ?? []), seen ?? [], owners ?? [Me], Now);

    private static Pool One(Pool[] pools, string key) => pools.SingleOrDefault(p => p.Key == key) ?? throw new InvalidOperationException(
        $"No pool {key} among: {string.Join("; ", pools.Select(p => p.Key))}");

    // "me|macOS [macOS] 2 of 5, 1 queued, seen 2, held by Home #7: 2 of 5 running", with "set", "adjustable" and "incomplete" where they hold.
    private static string Show(Pool p) => Invariant($"{p.Key} [{p.Title}] {p.Running} of {p.Limit}, {p.Queued} queued, seen {p.Seen}") +
        $"{(p.Set ? ", set" : "")}{(p.Adjustable ? ", adjustable" : "")}{(p.Complete ? "" : ", incomplete")}, held by {string.Join("; ", p.Holders)}: {p.Text}";
    private static string Show(Pool[] pools) => string.Join("\n", pools.Select(Show));
    private static string Keys(Pool[] pools) => string.Join("; ", pools.Select(p => p.Key));

    public static void Run()
    {
        var before = CultureInfo.CurrentCulture;
        try
        {
            foreach (string culture in new[] { "", "tr-TR", "ar-SA" })
            {
                CultureInfo.CurrentCulture = new CultureInfo(culture);
                Kinds();
                HostedLimits();
                SetLimits();
                SeenSizes();
                Readings();
                Owners();
                Holders();
                Demo();
            }
        }
        finally { CultureInfo.CurrentCulture = before; }
        Console.WriteLine("PASS pools");
    }

    private static void Kinds()
    {
        foreach (var job in new[] { Task(Home), Hosted(Home), Task(Home, runner: Runner.Windows, labels: "windows-latest"), Own(Home),
            Task(Home, runner: Runner.SelfHostedMac, labels: "self-hosted, macOS, ARM64"), Task(Home, runner: Runner.Unknown, labels: "big-runner") })
            Check(Pools.KindOf(job) == RunnerWait.KindOf(job), $"KindOf forwards for {job.Labels}");

        // Label order, spacing and case do not split a pool, whatever the machine's language does to a capital I. Another label does.
        var pools = Build([Source(Home, [Own(Home), Own(Home, labels: "X64,LINUX , SELF-HOSTED"), Own(Home, JobStatus.Queued, "linux, x64, self-hosted"),
            Own(Home, labels: "self-hosted, linux, x64, gpu")])], hosted: new(0, 0));
        Check(Keys(pools) == $"me|gpu, {Linux}; me|{Linux}", $"Two label sets are two pools, in title order: {Keys(pools)}");
        var pool = One(pools, $"me|{Linux}");
        Check(pool is { Owner: Me, Kind: Linux, Title: Linux, Running: 2, Queued: 1, Limit: 0, Set: false, Adjustable: true }, $"One pool for one label set: {Show(pool)}");
        // The label set "macos" is not the pool of GitHub's Macs.
        Check(Keys(Build([Source(Home, [Task(Home), Task(Home, runner: Runner.SelfHostedMac, labels: "macOS")])])) == "me|macOS; me|Hosted; me|macos",
            "A self-hosted label that reads like a hosted kind stays its own pool");

        // Only jobs that run or wait for a runner count. A job with no labels names no runners.
        var idle = Build([Source(Home, [Own(Home, JobStatus.Completed), Own(Home, JobStatus.Pending), Own(Home, JobStatus.Waiting), Own(Home, JobStatus.Requested),
            Own(Home, JobStatus.Other), Task(Home, runner: Runner.Unknown, labels: ""), Task(Home, JobStatus.Queued, Runner.Unknown, "")])], hosted: new(0, 0));
        Check(idle.Length == 0, $"Pools with nothing running or queued and no limit are left out: {Keys(idle)}");
        Check(Build([], hosted: new(0, 0)).Length == 0 && Build([], owners: []).Length == 0, "Nothing read and no limit gives no pool");
    }

    private static void HostedLimits()
    {
        Job[] jobs = [Task(Home), Task(Tools), Hosted(Home), Task(Home, JobStatus.Queued, Runner.Windows, "windows-latest"), Task(Tools, JobStatus.Queued)];
        GlanceSource[] sources = [Source(Home, jobs.Where(j => j.Project == Home).ToArray()), Source(Tools, jobs.Where(j => j.Project == Tools).ToArray())];
        // A limit set on a hosted pool of the viewer's own is ignored: those limits are in Settings.
        var pools = Build(sources, set: [("me|macOS", 1), ("me|Hosted", 1)]);
        Check(Keys(pools) == "me|macOS; me|Hosted", $"The Mac pool comes before the hosted one: {Keys(pools)}");
        Check(pools[0] is { Kind: "macOS", Title: "macOS", Running: 2, Queued: 1, Limit: 5, Set: false, Adjustable: false, Complete: true, Text: "2 of 5 running" },
            $"Macs take the reference limit: {Show(pools[0])}");
        // Every GitHub-hosted job counts toward the hosted limit, Macs too.
        Check(pools[1] is { Kind: "Hosted", Title: "Hosted", Running: 3, Queued: 2, Limit: 20, Set: false, Adjustable: false, Text: "3 of 20 running" },
            $"Hosted runners take the reference limit: {Show(pools[1])}");

        var empty = Build([Source(Home, [])]);
        Check(Show(empty) == "me|macOS [macOS] 0 of 5, 0 queued, seen 0, held by : 0 of 5 running\nme|Hosted [Hosted] 0 of 20, 0 queued, seen 0, held by : 0 of 20 running",
            $"A pool with a limit is listed with nothing running:\n{Show(empty)}");
        var full = Build([Source(Home, Enumerable.Range(0, 5).Select(_ => Task(Home)).ToArray())], hosted: new(5, 5));
        Check(full[0].Text == "Full" && full[1].Text == "Full", "At the limit a pool is full");
        Check(Build([Source(Home, Enumerable.Range(0, 6).Select(_ => Task(Home)).ToArray())])[0] is { Running: 6, Text: "Full" }, "And over it");

        // No reference limit: still not adjustable here, and the size is not known.
        var unknown = Build(sources, set: [("me|macOS", 3)], hosted: new(0, 0));
        Check(unknown[0] is { Key: "me|macOS", Limit: 0, Set: false, Adjustable: false, Text: "At least 2 running" }, $"Unknown Mac limit: {Show(unknown[0])}");
        Check(One(Build(sources, hosted: new(-4, 100000)), "me|Hosted").Text == "3 of 100000 running" && Build(sources, hosted: new(-4, 100000))[0].Limit == 0,
            "A large limit is written plainly and a negative one is unknown");
    }

    private static void SetLimits()
    {
        string key = $"me|{Linux}";
        Pool With(int running, params (string, int)[] set) =>
            One(Build([Source(Home, Enumerable.Range(0, running).Select(_ => Own(Home)).Append(Own(Home, JobStatus.Queued)).ToArray())], set), key);
        Check(With(1) is { Limit: 0, Set: false, Adjustable: true, Text: "At least 1 running" }, $"No limit set: {Show(With(1))}");
        Check(With(1, (key, 2)) is { Limit: 2, Set: true, Adjustable: true, Queued: 1, Text: "1 of 2 running" }, $"A set limit: {Show(With(1, (key, 2)))}");
        Check(With(2, (key, 2)).Text == "Full" && With(3, (key, 2)) is { Running: 3, Text: "Full" }, "A set limit can be reached");
        Check(With(1, (key, 0)) is { Limit: 0, Set: false } && With(1, (key, -2)) is { Limit: 0, Set: false, Text: "At least 1 running" }, "Zero or less sets no limit");
        Check(With(1, (key, 2), (key, 7)).Limit == 7 && With(1, (key, 2), (key, 0)) is { Limit: 0, Set: false }, "A later entry replaces an earlier one");
        Check(With(1, ($"Me|{Linux}", 2), ($"org|{Linux}", 2), ("me|linux, x64", 2)).Limit == 0, "A limit belongs to one owner and one label set");

        // A key may spell its labels in any order and case, as a job may. It names the same pool and no second one.
        var spelled = Build([Source(Home, [Own(Home)])], [("me|Self-Hosted,x64 , LINUX", 2)], [("me|X64, LINUX, self-hosted", 4)], hosted: new(0, 0));
        Check(Show(spelled) == $"{key} [{Linux}] 1 of 2, 0 queued, seen 4, set, adjustable, held by Home: 1 of 2 running", $"A key with its labels in another order:\n{Show(spelled)}");
        Check(With(1, (key, 2), ("me|x64, LINUX, self-hosted", 7)).Limit == 7 && With(1, ("me|x64, LINUX, self-hosted", 7), (key, 0)) is { Limit: 0, Set: false },
            "The later of two spellings of one key counts");
        // "macOS" and "Hosted" are GitHub's runners only when written so. In any other case they are labels.
        var cased = Build([Source(Guest, [])], [("guest|macOS", 3), ("guest|MacOS", 4), ("guest|HOSTED", 6)], [("guest|MACOS", 9), ("guest|Hosted", 8)], hosted: new(0, 0));
        Check(Show(cased) == "guest|macOS [macOS] 0 of 3, 0 queued, seen 0, set, adjustable, held by : 0 of 3 running\n" +
            "guest|hosted [hosted] 0 of 6, 0 queued, seen 0, set, adjustable, held by : 0 of 6 running\n" +
            "guest|macos [macos] 0 of 4, 0 queued, seen 9, set, adjustable, held by : 0 of 4 running", $"A hosted kind in another case is a label:\n{Show(cased)}");

        // A pool the user gave a limit stays listed while nothing uses it. A key that names no pool is passed over.
        var idle = Build([Source(Home, [])], [(key, 2), ("guest|macOS", 3), ("nothing", 4), ("|macOS", 4), ("me|", 4), ("guest|a|b", 1)], hosted: new(0, 0));
        Check(Show(idle) == $"{key} [{Linux}] 0 of 2, 0 queued, seen 0, set, adjustable, held by : 0 of 2 running\n" +
            "guest|macOS [macOS] 0 of 3, 0 queued, seen 0, set, adjustable, incomplete, held by : 0 of 3 running\n" +
            "guest|a|b [a|b] 0 of 1, 0 queued, seen 0, set, adjustable, incomplete, held by : 0 of 1 running", $"Set limits alone:\n{Show(idle)}");
    }

    private static void SeenSizes()
    {
        string key = $"me|{Linux}";
        Pool With(int running, int queued, params (string, int)[] seen) => One(Build([Source(Home, Enumerable.Range(0, running).Select(_ => Own(Home))
            .Concat(Enumerable.Range(0, queued).Select(_ => Own(Home, JobStatus.Queued))).ToArray())], seen: seen), key);
        Check(With(3, 0) is { Seen: 3, Limit: 0 } && With(3, 0, (key, 1)).Seen == 3, "What runs now is seen");
        // Four were seen once. One runs now: the pool is not called full and has no limit.
        Check(With(1, 2, (key, 4)) is { Seen: 4, Limit: 0, Set: false, Text: "At least 1 running" }, $"A seen size is never a limit: {Show(With(1, 2, (key, 4)))}");
        Check(With(4, 1, (key, 4)) is { Seen: 4, Limit: 0, Text: "At least 4 running" } && With(9, 1, (key, 4)) is { Seen: 9, Limit: 0, Text: "At least 9 running" },
            "Running as many as were ever seen does not fill the pool");
        Check(With(0, 2, (key, 4)).Text == "Most seen: 4" && With(0, 2).Text == "Most seen: 0" && With(0, 1, (key, 1200)).Text == "Most seen: 1200", "With only a queue, the pool says the most it saw");
        Check(With(1, 0, (key, 2), (key, 6), (key, 3)).Seen == 6 && With(1, 0, (key, -5)).Seen == 1 && With(1, 0, ($"org|{Linux}", 9)).Seen == 1, "The largest remembered size of this key counts");

        // Fed back call after call, the size only grows.
        int seen = 0;
        foreach (var (running, expected) in new[] { (2, 2), (5, 5), (1, 5), (0, 5), (6, 6), (3, 6) })
        {
            seen = With(running, 1, (key, seen)).Seen;
            Check(seen == expected, Invariant($"With {running} running the size seen is {expected}, got {seen}"));
        }

        var hosted = Build([Source(Home, [Task(Home)])], seen: [("me|macOS", 7), ("me|Hosted", 30), ($"me|{Linux}", 3)]);
        Check(Show(hosted) == "me|macOS [macOS] 1 of 5, 0 queued, seen 7, held by Home: 1 of 5 running\nme|Hosted [Hosted] 1 of 20, 0 queued, seen 30, held by Home: 1 of 20 running",
            $"Hosted pools keep their limit whatever was seen, and a pool that is only remembered is left out:\n{Show(hosted)}");
    }

    private static void Readings()
    {
        Job[] home = [Task(Home), Own(Home)], tools = [Task(Tools), Task(Tools, JobStatus.Queued), Own(Tools, labels: "self-hosted, gpu")], far = [Task(Far)];
        var whole = Build([Source(Home, home), Source(Tools, tools), Source(Far, far)]);
        Check(whole.All(p => p.Complete) && One(whole, "me|macOS") is { Running: 2, Queued: 1 }, $"Every repository read:\n{Show(whole)}");

        // One repository couldn't be read. Its jobs are not counted, and every pool of that owner may hold more.
        var part = Build([Source(Home, home), Source(Tools, tools, fresh: false), Source(Far, far)]);
        Check(Keys(part) == $"me|macOS; me|Hosted; me|{Linux}; org|macOS; org|Hosted", $"A pool seen only in an unread repository is not listed: {Keys(part)}");
        Check(part.Where(p => p.Owner == Me).All(p => !p.Complete) && part.Where(p => p.Owner == Org).All(p => p.Complete), $"Only that owner is incomplete:\n{Show(part)}");
        Check(One(part, "me|macOS") is { Running: 1, Queued: 0, Text: "1 of 5 running" }, "Only what was read is counted");

        // A job that ran when a repository was read minutes ago may have ended, and two readings taken minutes apart are not one moment.
        // So a reading older than the longest pause between two checks says nothing about what runs. Leaving it out can only make a count too low.
        var old = Build([Source(Home, home), Source(Tools, tools, age: HistoryAnalysis.MaxGap + 1)]);
        Check(Show(old) == "me|macOS [macOS] 1 of 5, 1 queued, seen 1, incomplete, held by Home: 1 of 5 running\n" +
            "me|Hosted [Hosted] 1 of 20, 1 queued, seen 1, incomplete, held by Home: 1 of 20 running\n" +
            $"me|{Linux} [{Linux}] 1 of 0, 0 queued, seen 1, adjustable, incomplete, held by Home: At least 1 running",
            $"An old reading's running jobs are not counted, its queued jobs are, and the owner is incomplete:\n{Show(old)}");
        var edge = Build([Source(Home, home), Source(Tools, tools, age: HistoryAnalysis.MaxGap)]);
        Check(edge.All(p => p.Complete) && One(edge, "me|macOS").Running == 2 && One(edge, "me|gpu, self-hosted").Running == 1, $"A reading at the longest pause is current:\n{Show(edge)}");

        // One runner of the user's own. A job ran on it 540 s ago in one repository, and another runs on it now in a second one.
        string key = $"me|{Linux}";
        GlanceSource[] apart = [Source(Home, [Own(Home)]), Source(Tools, [Own(Tools), Own(Tools, JobStatus.Queued)], age: 540)];
        Check(One(Build(apart, [(key, 2)]), key) is { Running: 1, Queued: 1, Seen: 1, Complete: false, Text: "1 of 2 running", Holders: ["Home"] },
            $"Two readings minutes apart do not fill a pool of two:\n{Show(Build(apart, [(key, 2)]))}");
        Check(One(Build(apart), key) is { Running: 1, Seen: 1, Text: "At least 1 running" } && One(Build(apart, seen: [(key, 1)]), key).Seen == 1,
            $"Nor are they the most seen at once:\n{Show(Build(apart))}");
        Check(One(Build([Source(Tools, [Own(Tools), Own(Tools, JobStatus.Queued)], age: 540)], seen: [(key, 3)]), key) is { Running: 0, Queued: 1, Seen: 3, Complete: false, Text: "Most seen: 3" },
            "A queue in an old reading keeps its pool listed");
        Check(Build([Source(Tools, [Own(Tools)], age: 540)], hosted: new(0, 0)).Length == 0, "A pool that only ran in an old reading is left out");

        Check(Build([Source(Home, home, age: -60)]).All(p => p.Complete && p.Running == 1), "The demo's readings are dated ahead");
        foreach (int observed in new[] { 0, -1, int.MinValue })
        {
            var ended = Pools.Build([Source(Home, home) with { Observed = observed }], new(new(), []), [], [Me], int.MaxValue);
            Check(ended.All(p => !p.Complete && p.Running == 0), Invariant($"A reading at {observed} is not current at the end of time:\n{Show(ended)}"));
        }
        Check(Pools.Current(Source(Home, []), Now) && Pools.Current(Source(Home, [], age: HistoryAnalysis.MaxGap), Now) && !Pools.Current(Source(Home, [], age: HistoryAnalysis.MaxGap + 1), Now) &&
            !Pools.Current(Source(Home, [], fresh: false), Now), "Current is a reading that succeeded no longer ago than the longest pause");

        // Finding nothing current is not finding nothing running. The hosted pools still read "0 of 5 running": Complete false is all that
        // says the number is not known, so a caller must not show such a pool as free.
        var blind = Build([Source(Home, home, fresh: false), Source(Tools, tools, age: 540)], seen: [("me|macOS", 4)]);
        Check(Show(blind) == "me|macOS [macOS] 0 of 5, 1 queued, seen 4, incomplete, held by : 0 of 5 running\nme|Hosted [Hosted] 0 of 20, 1 queued, seen 0, incomplete, held by : 0 of 20 running",
            $"No current reading:\n{Show(blind)}");
        Check(Show(Build([])) == "me|macOS [macOS] 0 of 5, 0 queued, seen 0, incomplete, held by : 0 of 5 running\nme|Hosted [Hosted] 0 of 20, 0 queued, seen 0, incomplete, held by : 0 of 20 running",
            $"No reading at all:\n{Show(Build([]))}");

        // An owner none of whose repositories was read.
        var unread = Build([Source(Home, home)], owners: [Me, Org]);
        Check(One(unread, "org|macOS") is { Running: 0, Limit: 2, Complete: false, Text: "0 of 2 running" } && One(unread, "me|macOS").Complete, $"An unread owner:\n{Show(unread)}");

        // The same job listed twice is one job.
        var twice = Build([Source(Home, [home[0], home[0]]), Source(Home, home)]);
        Check(One(twice, "me|macOS").Running == 1 && One(twice, $"me|{Linux}").Running == 1, $"A job is counted once:\n{Show(twice)}");
    }

    private static void Owners()
    {
        GlanceSource[] sources = [Source(Guest, [Task(Guest), Hosted(Guest, JobStatus.Queued)]), Source(Far, [Task(Far), Task(Far), Hosted(Far), Own(Far, labels: "self-hosted, b"),
            Own(Far, labels: "A, self-hosted")]), Source(Home, [Task(Home), Own(Home)])];
        var two = Build(sources, [("guest|macOS", 1), ("org|macOS", 9)], owners: [Me, Org]);
        Check(Keys(two) == $"me|macOS; me|Hosted; me|{Linux}; org|macOS; org|Hosted; org|a, self-hosted; org|b, self-hosted; guest|macOS; guest|Hosted",
            $"Owners in the given order, then Macs, hosted and the rest by title: {Keys(two)}");
        Check(One(two, "org|macOS") is { Running: 2, Limit: 2, Set: false, Adjustable: false, Text: "Full" } && One(two, "org|Hosted") is { Running: 3, Limit: 8, Text: "3 of 8 running" },
            $"The second owner has limits of its own:\n{Show(two)}");
        // Settings has no limit for anyone else's hosted runners, so those are set on the pool.
        Check(One(two, "guest|macOS") is { Limit: 1, Set: true, Adjustable: true, Text: "Full" } &&
            One(two, "guest|Hosted") is { Running: 1, Queued: 1, Limit: 0, Set: false, Adjustable: true, Text: "At least 1 running" }, $"Another owner's hosted pools:\n{Show(two)}");

        var turned = Build(sources, owners: [Org, Me]);
        Check(Keys(turned).StartsWith("org|macOS; org|Hosted; org|a, self-hosted; org|b, self-hosted; me|macOS") && One(turned, "org|macOS").Limit == 5 && One(turned, "me|macOS").Limit == 2,
            $"The first owner takes the first limits: {Keys(turned)}");
        var three = Build(sources, owners: ["guest", Me, Org, ""]);
        Check(Keys(three).StartsWith("guest|macOS; guest|Hosted; me|macOS") && One(three, "guest|macOS") is { Limit: 5, Adjustable: false } && One(three, "me|Hosted").Limit == 8 &&
            One(three, "org|macOS") is { Limit: 0, Adjustable: true, Text: "At least 2 running" }, $"A third owner has no limit in Settings:\n{Show(three)}");
        Check(Keys(Build(sources, owners: [])) == $"guest|macOS; guest|Hosted; me|macOS; me|Hosted; me|{Linux}; org|macOS; org|Hosted; org|a, self-hosted; org|b, self-hosted",
            "Other owners are listed by name");
        Check(Keys(Build([], owners: [Me, ""])) == "me|macOS; me|Hosted" && Keys(Build([], owners: [Me, Me])) == "me|macOS; me|Hosted", "An empty or repeated owner adds no pool");

        // The same readings in another order give the same pools.
        var shuffled = Enumerable.Reverse(sources).Select(s => s with { Jobs = Enumerable.Reverse(s.Jobs).ToArray() }).ToArray();
        Check(Show(Build(shuffled, [("org|macOS", 9), ("guest|macOS", 1)], owners: [Me, Org])) == Show(two), "The order of the input does not matter");
    }

    private static void Holders()
    {
        Workflow[] runs = [Run(1, pull: 7), Run(2, "main"), Run(3, "main"), Run(4, "late", 9)];
        Job[] jobs = [Task(Home, run: 1), Task(Home, run: 1), Task(Home, run: 2), Task(Home, run: 3), Task(Home, run: 3), Hosted(Home) with { RunId = 4, Run = 4 },
            Task(Home, JobStatus.Queued, run: 4), Task(Home, run: 99), Own(Home, run: 4)];
        var pools = Build([Source(Home, jobs, runs), Source(Tools, [Task(Tools, run: 1)])]);
        // Two pushes to one branch share a name. A job whose run belongs to no known change goes by its repository.
        Check(string.Join("; ", pools[0].Holders) == "Home (main); Home #7; Home; Tools", $"Changes that hold a Mac, most jobs first: {string.Join("; ", pools[0].Holders)}");
        Check(string.Join("; ", pools[1].Holders) == "Home (main); Home #7; Home; Home #9; Tools", $"Hosted runners are also held by Mac jobs: {string.Join("; ", pools[1].Holders)}");
        Check(pools[2].Holders is ["Home #9"], "A self-hosted pool has its own holders");
        Check(Build([Source(Home, [Task(Home, JobStatus.Queued, run: 1)], runs)])[0].Holders.Length == 0, "A queued job holds nothing");
        var maps = Build([Source(Replay.Google, [Task(Replay.Google, run: 1), Task(Replay.Google, run: 1), Task(Replay.Google, run: 2), Task(Replay.Google, run: 99)],
            [Run(1, pull: 7), Run(2, "main")])], owners: [Replay.Owner]);
        Check(string.Join("; ", maps[0].Holders) == "Google APIs #7; Google APIs; Google APIs (main)", $"A repository goes by its short name: {string.Join("; ", maps[0].Holders)}");
    }

    // The demo as the session reads it: the figures docs/end-state.md 1.12 says must not move.
    private static void Demo()
    {
        const string labels = "arm64, macos, self-hosted, xcode-27.3";
        Pool[] At(int second, params (string, int)[] seen)
        {
            var rows = Replay.At(second).ToArray();
            return Pools.Build(Replay.Projects.Select(p =>
            {
                var jobs = rows.Where(j => j.Project == p).ToArray();
                var runs = Replay.Runs(jobs, second).ToArray();
                return new GlanceSource(p, runs, Change.Group(p, runs, jobs, Replay.Owner), jobs, Replay.StaleSeconds(second) == 0, second + 60);
            }).ToArray(), new(new(), []), seen, [Replay.Owner], second);
        }
        string owner = Replay.Owner, start = Show(At(0));
        Check(start == $"{owner}|macOS [macOS] 4 of 5, 6 queued, seen 4, held by OAHU #1093; Peerless (main): 4 of 5 running\n" +
            $"{owner}|Hosted [Hosted] 7 of 20, 6 queued, seen 7, held by OAHU #1093; Peerless (main): 7 of 20 running\n" +
            $"{owner}|{labels} [{labels}] 0 of 0, 2 queued, seen 0, adjustable, held by : Most seen: 0\n" +
            "TobiasBuchholz|macOS [macOS] 0 of 0, 1 queued, seen 0, adjustable, held by : Most seen: 0\n" +
            "TobiasBuchholz|Hosted [Hosted] 0 of 0, 1 queued, seen 0, adjustable, held by : Most seen: 0", $"The demo at its start:\n{start}");
        var busy = At(15, ($"{owner}|{labels}", 2));
        Check(busy[0] is { Running: 5, Text: "Full", Holders: ["OAHU #1093", "Peerless (main)", "SampleTools (main)"] } && busy[1] is { Running: 8, Queued: 6, Text: "8 of 20 running" } &&
            busy[2].Text == "Most seen: 2", $"The demo when the fifth Mac is taken:\n{Show(busy)}");
        Check(At(30)[1] is { Running: 8, Queued: 5 } && At(45).Single(p => p.Key == "TobiasBuchholz|macOS").Text == "At least 1 running", "The demo after a Mac job started");

        // From 50 to 56 GitHub cannot be reached and nothing is current. The pools with a limit stay and count nothing, and only Complete
        // says so. The view model must show their meters as not known (1.12 keeps the footer at "Full" there).
        foreach (int second in new[] { 50, 56 })
        {
            string away = Show(At(second, ($"{owner}|macOS", 5), ($"{owner}|{labels}", 2)));
            Check(away == $"{owner}|macOS [macOS] 0 of 5, 0 queued, seen 5, incomplete, held by : 0 of 5 running\n" +
                $"{owner}|Hosted [Hosted] 0 of 20, 0 queued, seen 0, incomplete, held by : 0 of 20 running", Invariant($"The demo at {second}, with GitHub out of reach:\n{away}"));
        }
        Check(At(57)[0] is { Complete: true, Running: > 0 }, "The demo when GitHub is back");
    }
}
