using QueueCanary.App;
using QueueCanary.Core;
using QueueCanary.GitHub;

/// The bird and popover, from fixed readings at a fixed time.
internal static class GlanceFixtures
{
    private const int Now = 1_000_000, Day = 86400;
    private const string Me = Replay.Owner;
    private static readonly Repository Home = Replay.Peerless, Busy = Replay.Oahu;
    private static readonly RunnerPool Pool = new(Me, 5, 20, true);
    private static long next;

    private static void Check(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException(message);
    }

    private static Workflow Run(long id, string status = "in_progress", string result = "", string commit = "", string branch = "topic",
        string trigger = "pull_request", string actor = Me, string name = "CI", int started = 300, int ended = 60, int attempt = 1, int pull = 7) =>
        new(id, attempt, (int)id, name, branch, result.Length > 0 ? "completed" : status, result)
        {
            Origin = new(trigger, $"Title {id}", commit.Length > 0 ? commit : $"c{id}", "home", actor, trigger == "push" ? 0 : pull),
            Created = Now - started, Finished = result.Length > 0 ? Now - ended : 0
        };

    private static Job Task(long run, JobStatus status, int seconds = 60, Runner runner = Runner.Mac, string labels = "xcode-27",
        string result = "", string name = "Tests", Repository? project = null) =>
        new($"{++next}", project ?? Home, name, "CI", "topic", (int)run, 1, runner, labels, status, Now - seconds,
            status == JobStatus.Completed ? Now - 1 : null, run, $"https://github.com/job/{next}", result, JobId: next,
            StartedAt: status == JobStatus.Queued ? null : Now - seconds) { QueuedAt = status == JobStatus.Queued ? Now - seconds : null };

    private static GlanceSource Source(Repository project, Workflow[] runs, Job[] jobs, bool fresh = true, int age = 5) =>
        new(project, runs, Change.Group(project, runs, jobs, Me), jobs, fresh, Now - age);

    private static Glance See(GlanceSource[] sources, RunnerPool? pool = null, PastWork? past = null, string offline = "", bool unseen = true) =>
        Glance.Build(new(sources, [pool ?? Pool], past ?? PastWork.None) { Offline = offline, Today = Now - 40000, Unseen = _ => unseen }, Now);

    private static Glance See(Workflow[] runs, params Job[] jobs) => See([Source(Home, runs, jobs)]);

    public static void Run()
    {
        Moods();
        LongWaits();
        Failures();
        Results();
        Explanations();
        Progress();
        Console.WriteLine("PASS every bird state, which waits are long, when failures clear, and what a wait is blamed on");
    }

    private static void Moods()
    {
        Workflow running = Run(1), failed = Run(2, result: "failure", branch: "bad", pull: 8);
        Job active = Task(1, JobStatus.Running), stuck = Task(1, JobStatus.Queued, 700);
        var covered = new HashSet<Mood>();
        void Expect(Mood mood, string text, Glance seen)
        {
            Check(seen.Bird.Mood == mood && seen.Bird.Text == text && seen.Bird.Label.StartsWith("QueueCanary. "), $"{mood}: {seen.Bird}");
            covered.Add(mood);
        }

        Expect(Mood.Quiet, "", See([]));
        Expect(Mood.Quiet, "", See([Run(1, result: "success")]));
        Expect(Mood.Working, "", See([running], active));
        Expect(Mood.Working, "", See([running], Task(1, JobStatus.Queued)));
        Expect(Mood.Waiting, "Waiting 11m", See([running], stuck));
        Expect(Mood.Failed, "Peerless failed", See([failed]));
        var both = See([running, failed], stuck);
        Expect(Mood.Failed, "Peerless failed", both);
        Check(both.Rows.Select(r => r.Section).SequenceEqual([GlanceSection.Waiting, GlanceSection.Failed]), "Red beats orange, and the popover shows both");
        Expect(Mood.Failed, "2 failed", See([failed, Run(3, result: "timed_out", branch: "worse", pull: 9)]));
        Expect(Mood.Offline, "", See([Source(Home, [running, failed], [stuck], false)], offline: "Can't reach GitHub"));
        foreach (string actor in new[] { "someone", "dependabot[bot]" })
            Expect(Mood.Quiet, "", See([Run(1, actor: actor), Run(2, result: "failure", actor: actor, branch: "b", pull: 8)], stuck));
        // The glance can't report NeedsYou until it has a Needs you section. The change that adds one adds its case here.
        Check(Enum.GetValues<Mood>().Except(covered).SequenceEqual([Mood.NeedsYou]), "Cover every state the glance reports");
    }

    private static void LongWaits()
    {
        PastWork Waits(int count, Func<int, int> seconds, string kind = RunnerWait.Mac) =>
            new(Enumerable.Range(0, count).Select(i => new RunnerWait(Me, i, "x", kind, Now, seconds(i))), []);
        bool Orange(int wait, PastWork past, Runner runner = Runner.Mac, string labels = "xcode-27") =>
            See([Source(Home, [Run(1)], [Task(1, JobStatus.Queued, wait, runner, labels)])], past: past).Bird.Mood == Mood.Waiting;

        Check(!Orange(600, PastWork.None) && Orange(601, PastWork.None), "Ten minutes without enough history");
        Check(!Orange(600, Waits(19, _ => 10)) && Orange(301, Waits(20, _ => 10)) && !Orange(300, Waits(20, _ => 10)), "Twenty waits are enough, and five minutes is the least");
        // 18 of 20 are ten minutes or less.
        var spread = Waits(20, i => i < 18 ? 400 + i : 5000);
        Check(!Orange(417, spread) && Orange(418, spread), "Longer than nine in ten");
        Check(!Orange(500, Waits(20, _ => 10, RunnerWait.Hosted)) && Orange(500, Waits(20, _ => 10, RunnerWait.Hosted), Runner.Linux, "ubuntu-latest"), "Each kind of runner has its own usual wait");
        Check(Orange(500, Waits(20, _ => 10, "arm, self-hosted"), Runner.SelfHosted, "self-hosted, ARM"), "Including self-hosted ones");

        foreach (var held in new[] { JobStatus.Waiting, JobStatus.Pending, JobStatus.Requested, JobStatus.Other })
            Check(See([Run(1)], Task(1, held, 9000)).Bird.Mood == Mood.Working, $"A job that is {held} isn't short of a runner");
        var stuck = Task(1, JobStatus.Queued, 9000);
        Check(See([Source(Home, [Run(1)], [stuck], false)]).Bird.Mood == Mood.Working, "An old reading can't say a job is still queued");
        Check(See([Source(Home with { Watched = false }, [Run(1)], [stuck])]).Bird.Mood == Mood.Working, "Nor can a repository checked every ten minutes");
        var mixed = See([Run(1)], stuck, Task(1, JobStatus.Running));
        Check(mixed.Bird.Text == "Waiting 2h 30m" && mixed.Rows.Single() is { Section: GlanceSection.Waiting, Time: "2h 30m" }, "One stuck job matters even while others run");
        Check(See([Run(1)], Task(1, JobStatus.Queued), Task(1, JobStatus.Running)).Rows.Single().Section == GlanceSection.Running, "A short wait doesn't");
        Check(See([Run(1), Run(2, commit: "new")], stuck).Bird.Mood == Mood.Working, "Ignore jobs of a commit that was replaced");
    }

    private static void Failures()
    {
        var failed = Run(1, result: "failure", trigger: "push", branch: "main");
        GlanceRow? Row(Glance seen) => seen.Rows.SingleOrDefault(r => r.Section == GlanceSection.Failed);

        var partial = See([Run(1)], Task(1, JobStatus.Completed, result: "failure", name: "Lint"), Task(1, JobStatus.Running));
        Check(partial.Bird.Mood == Mood.Working && partial.Rows.Single() is { Section: GlanceSection.Running, Problem: "Lint failed", Url: var log } && log.Contains("/job/"),
            "A failed job shows at once, but the bird waits for the change to finish");
        Check(See([Run(1, result: "failure", ended: 20)]) is { Bird.Mood: Mood.Quiet } early && Row(early) != null, "Allow time for a follow-up workflow");
        var seen = See([Source(Home, [failed], [])], unseen: false);
        Check(seen.Bird.Mood == Mood.Quiet && Row(seen) is { Subtitle: "Peerless · main · CI failed", Time: "1m ago" }, "A failure the user has opened stays listed");

        var again = See([failed, Run(2, trigger: "push", branch: "main")], Task(2, JobStatus.Running));
        Check(again.Bird.Mood == Mood.Working && Row(again) != null, "Pushing again clears the bird and keeps the failure");
        Check(See([failed, Run(2, trigger: "push", branch: "other")]).Bird.Mood == Mood.Failed, "A push to another branch doesn't");
        Check(See([failed, Run(2, trigger: "schedule", branch: "main")]).Bird.Mood == Mood.Failed, "Nor does a scheduled run");
        Check(Row(See([failed, Run(2, result: "success", trigger: "push", branch: "main")])) == null, "A later push that passes fixes it");
        Check(Row(See([failed, Run(2, result: "success", trigger: "push", branch: "main", actor: "someone")])) == null, "Whoever pushed it");
        foreach (var theirs in new[] { Run(2, trigger: "push", branch: "main", actor: "someone"),
            Run(2, result: "failure", trigger: "push", branch: "main", actor: "someone"), Run(2, result: "failure", trigger: "schedule", branch: "main") })
            Check(See([failed, theirs]) is { Bird.Mood: Mood.Failed } still && Row(still)?.Failures is [(1, 1)], $"Someone else's work can't hide the user's failure: {theirs}");
        Check(Row(See([failed, Run(2, result: "success", trigger: "push", branch: "main", name: "Other")])) != null, "Another workflow doesn't");
        foreach (string result in new[] { "cancelled", "skipped" })
            Check(Row(See([failed, Run(2, result: result, trigger: "push", branch: "main")])) != null, $"A {result} run fixes nothing");
        var worse = See([failed, Run(2, result: "failure", trigger: "push", branch: "main")]);
        Check(worse.Bird.Text == "Peerless failed" && Row(worse)!.Failures is [(2, 1)], "If the new push fails too, only it is listed");
        var pending = See([Run(1, result: "failure", trigger: "push", branch: "main", commit: "b"), Run(2, "waiting", trigger: "push", branch: "main", commit: "b", name: "Deploy"),
            Run(3, result: "failure", trigger: "push", branch: "main", commit: "c")], Task(2, JobStatus.Waiting));
        Check(pending.Rows.Select(r => r.Section).SequenceEqual([GlanceSection.Waiting, GlanceSection.Failed]) &&
            pending.Rows[0] is { Problem: "CI failed", Reason: "Needs approval." }, "A replaced failure stays while its change still needs approval");
        // GitHub reports a run that needs approval before it starts as already completed.
        var unapproved = See([Run(1, result: "failure", trigger: "push", branch: "main", commit: "b"), Run(2, result: "action_required", trigger: "push", branch: "main", commit: "b", name: "Deploy"),
            Run(3, result: "failure", trigger: "push", branch: "main", commit: "c")]);
        Check(unapproved.Rows.Select(r => r.Section).SequenceEqual([GlanceSection.Waiting, GlanceSection.Failed]) &&
            unapproved.Rows[0] is { Problem: "CI failed", Reason: "Needs approval." } && unapproved.Bird.Text == "Peerless failed",
            "And while a run that never started needs approval");
        var moved = See([Run(1, result: "failure", trigger: "workflow_dispatch", pull: 0), Run(2, result: "failure", commit: "b"), Run(3, commit: "c")], Task(3, JobStatus.Running));
        Check(Row(moved)?.Failures is [(1, 1)], "A newer failure that is no longer shown replaces nothing");
        Check(Row(See([Run(1, result: "failure", trigger: "push", branch: "main", attempt: 2), Run(2, result: "failure", trigger: "push", branch: "main", ended: Day + 1)]))
            ?.Failures is [(1, 2)], "A newer failure that has expired replaces nothing");
        Check(Row(See([Run(2, result: "timed_out", commit: "b"), Run(3, result: "failure", trigger: "workflow_dispatch", pull: 0), Run(4, result: "success", trigger: "push", commit: "b")]))
            ?.Failures is [(2, 1)], "A newer failure that was fixed replaces nothing");
        var pushed = See([Run(1, result: "failure", commit: "a"), Run(2, commit: "b", actor: "someone")], Task(2, JobStatus.Running));
        Check(pushed is { Bird.Mood: Mood.Working, Folded: "" } && pushed.Rows.Single() is { Mine: true, Section: GlanceSection.Running },
            "Someone else's push keeps my pull request in view");
        Check(See([Run(1, result: "failure", commit: "a"), Run(2, result: "failure", commit: "b", actor: "someone")]) is { Bird.Mood: Mood.Failed } both &&
            Row(both)?.Failures is [(2, 1)], "And their failed commit fails my pull request");
        Check(See([Run(1, attempt: 2)], Task(1, JobStatus.Running)).Rows.Single().Section == GlanceSection.Running, "A rerun takes it back to running");
        Check(See([Run(1, result: "failure", ended: Day + 1)]) is { Bird.Mood: Mood.Quiet, Rows.Length: 0 }, "A day later it is gone");
        Check(See([Run(1, result: "failure"), Run(2, result: "success", name: "Lint", commit: "c1")],
            Task(1, JobStatus.Completed, result: "failure", name: "iOS"), Task(1, JobStatus.Completed, result: "timed_out", name: "Mac"))
            .Rows.Single().Subtitle == "Peerless #7 · iOS and 1 more failed", "Count several failed jobs");
    }

    // Every result GitHub reports, as the popover and bird treat it.
    private static void Results()
    {
        foreach (var (result, section, mood) in new (string, GlanceSection?, Mood)[] {
            ("success", GlanceSection.Folded, Mood.Quiet), ("neutral", GlanceSection.Folded, Mood.Quiet),
            ("failure", GlanceSection.Failed, Mood.Failed), ("timed_out", GlanceSection.Failed, Mood.Failed),
            ("startup_failure", GlanceSection.Failed, Mood.Failed), ("action_required", GlanceSection.Waiting, Mood.Quiet),
            ("cancelled", GlanceSection.Folded, Mood.Quiet), ("stale", GlanceSection.Folded, Mood.Quiet), ("skipped", null, Mood.Quiet) })
        {
            var seen = See([Run(1, result: result)]);
            Check(seen.Rows.SingleOrDefault()?.Section == section && seen.Bird.Mood == mood, $"{result}: {seen}");
        }
        Check(See([Run(1, result: "action_required")]).Rows.Single().Reason == "Needs approval.", "Say it needs approval");
        Check(See([Run(1, result: "startup_failure")]).Rows.Single().Subtitle.EndsWith("CI couldn't start"), "Say how it failed");

        // Only the newest commit decides when a change has finished.
        Check(See([Run(1, commit: "old"), Run(2, result: "failure", commit: "new")], Task(1, JobStatus.Running)) is
            { Bird.Mood: Mood.Failed } late && late.Rows.Single().Section == GlanceSection.Failed, "An older run doesn't delay the result");
        var held = See([Run(1, "waiting", commit: "a"), Run(2, result: "success", commit: "a", name: "Lint")], Task(1, JobStatus.Waiting, 900));
        Check(held.Bird.Mood == Mood.Quiet && held.Rows.Single() is { Section: GlanceSection.Waiting, Reason: "Needs approval.", Hint: "", Time: "15m" }, "Only an approval remains");
        Check(See([Run(1, "waiting", commit: "a"), Run(2, result: "failure", commit: "a", name: "Lint")], Task(1, JobStatus.Waiting)).Bird.Mood == Mood.Failed, "An approval doesn't delay a failure");
        var mixed = See([Run(1, "waiting")], Task(1, JobStatus.Completed, result: "failure", name: "Lint"), Task(1, JobStatus.Waiting, 900));
        Check(mixed.Bird.Mood == Mood.Quiet && mixed.Rows.Single() is { Section: GlanceSection.Waiting, Problem: "Lint failed", Reason: "Needs approval.", Time: "15m" },
            "A failed job stays visible while its own run is held");
        Job tolerated = Task(1, JobStatus.Completed, result: "failure", name: "Optional"), real = Task(2, JobStatus.Completed, result: "failure", name: "iOS");
        Check(See([Run(1, result: "success", commit: "a", name: "Lint"), Run(2, result: "failure", commit: "a")], tolerated, real).Rows.Single() is
            { Subtitle: "Peerless #7 · iOS failed" } blamed && blamed.Url == real.Url, "Link to the job that failed the change, not a tolerated one");
        Check(See([Run(1, "pending")]).Rows.Single() is { Section: GlanceSection.Waiting, Reason: "Waiting for an earlier run." }, "Held behind another run");
        Check(See([Run(1, "queued")]).Rows.Single().Reason.StartsWith("GitHub hasn't put this in line"), "A run without jobs isn't blamed on runners");
        // A re-run keeps the time its first attempt was created, which says nothing about this wait.
        Workflow again = Run(1, "pending", attempt: 2, started: 2 * Day), recent = Run(2, "pending", branch: "b", pull: 8, started: 600);
        var rerun = See([again, recent]);
        Check(rerun.Rows.Select(r => (r.Subtitle, r.Time)).SequenceEqual([("Peerless #8", "10m"), ("Peerless #7", "")]) && rerun.Bird.Mood == Mood.Working,
            $"A re-run held behind another run shows no time and sorts after the waits that are known: {string.Join(", ", rerun.Rows.Select(r => $"{r.Subtitle} {r.Time}"))}");
        Check(See([again with { Status = "queued" }, recent]).Rows[^1] is { Subtitle: "Peerless #7", Time: "" }, "Nor does one GitHub hasn't put in line");
        Check(See([again, recent], Task(1, JobStatus.Pending, 900) with { Attempt = 2 }).Rows.Select(r => r.Time).SequenceEqual(["15m", "10m"]), "Its own jobs still say how long they have been held");
        // Another workflow of the same change, still on its first attempt, has a time that is known.
        var beside = See([Run(1, "pending", name: "Deploy", started: 7200), Run(3, "queued", commit: "c1", attempt: 2, started: 2 * Day), recent]);
        Check(beside.Rows.Select(r => (r.Subtitle, r.Time)).SequenceEqual([("Peerless #7", "2h"), ("Peerless #8", "10m")]),
            $"A re-run doesn't hide how long a first attempt beside it has been held: {string.Join(", ", beside.Rows.Select(r => $"{r.Subtitle} {r.Time}"))}");
        Check(See([Run(1, "pending", name: "Deploy", started: 600), Run(3, result: "success", commit: "c1", attempt: 2, started: 2 * Day),
            Run(4, result: "success", commit: "c1", name: "Lint", started: 7200)]).Rows.Single().Time == "10m", "Only runs that are still held count, whatever their attempt");

        var folded = See([Run(1, result: "success"), Run(2, result: "success", branch: "b", pull: 8), Run(3, result: "cancelled", branch: "c", pull: 9),
            Run(4, result: "success", branch: "d", pull: 10, ended: 41000), Run(5, actor: "someone", branch: "e", pull: 11)]);
        Check(folded.Folded == "2 passed today · 1 cancelled · 1 from others" && folded.Rows.Length == 4, folded.Folded);
    }

    private static void Explanations()
    {
        Job[] Use(int count, long run = 50, Runner runner = Runner.Mac, string labels = "xcode-27", int seconds = 60) =>
            Enumerable.Range(0, count).Select(_ => Task(run, JobStatus.Running, seconds, runner, labels, project: Busy)).ToArray();
        Workflow other = Run(50, actor: "someone", pull: 1093);
        GlanceRow Why(Job[] jobs, Job[] busy, RunnerPool? pool = null, int age = 5, PastWork? past = null, bool fresh = true)
        {
            var seen = See([Source(Home, [Run(1)], jobs), Source(Busy, [other, Run(51, branch: "b", pull: 4)], busy, fresh, age)], pool, past);
            return seen.Rows.Single(r => r.Id.Contains(Home.Id));
        }
        void Expect(string reason, GlanceRow row) => Check(row.Reason == reason, $"Expected: {reason}\nGot: {row.Reason}");
        Job wait = Task(1, JobStatus.Queued), old = Task(1, JobStatus.Queued, 200), linux = Task(1, JobStatus.Queued, 60, Runner.Linux, "ubuntu-latest");

        Expect("1 job needs a Mac. OAHU #1093 is using all 5.", Why([wait], Use(5)));
        Expect("2 jobs need a Mac. All 5 are busy: 3 in OAHU #1093 and 2 in OAHU #4.", Why([wait, old], [.. Use(3), .. Use(2, 51)]));
        Expect("1 job needs a Mac. All 5 are busy: 4 in OAHU #1093 and 1 in this change.", Why([wait, Task(1, JobStatus.Running)], Use(4)));
        Expect("1 job needs a Mac. OAHU #1093 is probably using all 5.", Why([wait], Use(5), age: 600));
        Expect("1 job needs a Mac. At least 3 of 5 are busy. QueueCanary can't tell about the rest until every repository is checked.", Why([wait], Use(3), Pool with { Complete = false }));
        Expect("1 job needs a Mac. OAHU #1093 is using all 5.", Why([wait], Use(5), Pool with { Complete = false }));
        Expect("1 job needs a Mac. One looks free, so it should start soon.", Why([wait], Use(4)));
        Expect("1 job needs a Mac. One looks free, so QueueCanary can't tell what's in the way.", Why([old], Use(4)));
        Expect($"1 job needs a Mac. QueueCanary doesn't know {Me}'s limits, so it can't tell what's in the way.", Why([wait], Use(9), new(Me, 0, 0, true)));
        Expect("1 job needs a hosted runner. OAHU #1093 is using all 20 hosted runners.", Why([linux], Use(20, runner: Runner.Linux, labels: "ubuntu-latest")));
        Expect("1 job needs a Mac. OAHU #1093 is using all 20 hosted runners.", Why([wait], Use(20, runner: Runner.Linux, labels: "ubuntu-latest")));
        Expect("1 job needs a Mac. One looks free, so it should start soon.", Why([wait], Use(9, runner: Runner.SelfHostedMac, labels: "self-hosted, macOS")));
        Expect("1 job needs a Mac. At least 0 of 5 are busy. QueueCanary can't tell about the rest until every repository is checked.",
            Why([wait], Use(5), Pool with { Complete = false }, fresh: false));
        Expect("1 job needs a Mac. OAHU #1093 is using all 5.\n1 job needs a hosted runner. One looks free, so it should start soon.", Why([old, linux], Use(5)));

        Job own = Task(1, JobStatus.Queued, 60, Runner.SelfHosted, "self-hosted, ARM");
        Expect("1 job needs a self-hosted runner. QueueCanary can't tell whether one is online.", Why([own], Use(5)));
        Expect("1 job needs a self-hosted runner. OAHU #1093 is using 2. QueueCanary can't tell how many there are.", Why([own], Use(2, runner: Runner.SelfHosted, labels: "ARM, self-hosted")));
        Expect("1 job needs a runner labeled big-box. QueueCanary can't tell whether one is online.", Why([Task(1, JobStatus.Queued, 60, Runner.Unknown, "big-box")], []));

        var apart = See([Source(Home, [Run(1)], [old]), Source(Replay.Plugin, [other], Use(5).Select(j => j with { Project = Replay.Plugin }).ToArray())]);
        Check(apart.Rows.Single(r => r.Mine).Reason.Contains("One looks free"), "Another owner's jobs don't use the user's runners");
        // Someone else's pool is never mistaken for the user's.
        var foreign = See([Source(Replay.Plugin, [Run(1)], [wait with { Project = Replay.Plugin }]), Source(Busy, [other], Use(5))]);
        Check(foreign.Rows.Single(r => r.Mine).Reason.Contains("doesn't know TobiasBuchholz's limits"), "Another owner's limits are unknown");

        var shown = See([Source(Home, [Run(1)], [wait]), Source(Busy, [other, Run(52, actor: "someone", branch: "z", pull: 5)], Use(5))]);
        Check(shown.Rows.Single(r => r.Section == GlanceSection.Running) is { Mine: false, Subtitle: "OAHU #1093" } && shown.Folded == "1 from others",
            "Show someone else's change only when it holds the runners");

        var past = new PastWork([], Enumerable.Range(0, 5).Select(i => (Busy, Run(i + 100, result: "success"), new[] { Task(1, JobStatus.Completed, 601, result: "success", project: Busy) })));
        Check(Why([wait], [.. Use(4), .. Use(1, seconds: 250)], past: past) is { Hint: "", Reason: "1 job needs a Mac. OAHU #1093 is using all 5." },
            "Say who holds the Macs, and don't guess when one frees up");
        Check(Why([wait], Use(5, seconds: 900), past: past).Hint == "" && Why([wait], Use(5)).Hint == "" && Why([wait], Use(5), age: 600, past: past).Hint == "",
            "No guess when jobs run long, history is short or readings are old");
    }

    private static void Progress()
    {
        PastWork Past(int count, string trigger = "pull_request") => new([],
            Enumerable.Range(0, count).Select(i => (Home, Run(i + 100, result: "success", started: 1200, ended: 0, trigger: trigger), Array.Empty<Job>())));
        string Left(PastWork past, params Workflow[] runs) =>
            See([Source(Home, runs, runs.Select(r => Task(r.Id, JobStatus.Running)).ToArray())], past: past).Rows.Single().Time;
        Check(Left(Past(5), Run(1, started: 360)) == "~14m left", "Estimate from past runs");
        Check(Left(Past(4), Run(1)) == "" && Left(Past(5, "push"), Run(1)) == "", "Not from too few, or from another event");
        Check(Left(Past(5), Run(1, started: 1300)) == "" && Left(Past(5), Run(1, attempt: 2)) == "", "Not once overdue, or for a rerun");
        var two = new PastWork([], new[] { "CI", "Lint" }.SelectMany(name => Enumerable.Range(0, 5).Select(i =>
            (Home, Run(i + 100, result: "success", started: 1200, ended: 0, name: name), Array.Empty<Job>()))));
        Check(Left(two, Run(1, commit: "a"), Run(2, commit: "a", name: "Lint")) == "~15m left" &&
            Left(two, Run(1, commit: "a"), Run(2, commit: "a", name: "Lint", started: 1900)) == "", "One overdue workflow rules out an estimate");
        Check(Left(Past(5), Run(1, commit: "a"), Run(2, commit: "a", name: "New")) == "", "Every workflow needs an estimate");

        var done = Task(1, JobStatus.Completed, result: "success");
        Check(See([Run(1)], done, Task(1, JobStatus.Completed, result: "skipped"), Task(1, JobStatus.Running)).Rows.Single().Subtitle == "Peerless #7 · 1 job done",
            "Show how many are done, never a total that will grow");
        Check(See([Run(1, commit: "a"), Run(2, result: "success", commit: "a", name: "Lint")], done, Task(1, JobStatus.Running)).Rows.Single().Subtitle == "Peerless #7",
            "Leave the count out when some jobs weren't loaded");
        foreach (var (seconds, text) in new[] { (0, "<1m"), (59, "<1m"), (60, "1m"), (3599, "59m"), (3600, "1h"), (3900, "1h 5m") })
            Check(Glance.Duration(seconds) == text, text);
    }
}

internal static partial class ProfileFixtures
{
    // The same rules through a live session, its database and a restart.
    private static Task BirdSessions() => WithDatabase(async path =>
    {
        var clock = new MemoryClock();
        var api = new MemoryApi(clock) { Runs = [new(1, "main", "success", Updated: clock.Seconds - 900)] };
        var settings = ProfileStore.InMemory();
        settings.Save(settings.Load(Original)! with { Watched = ["oahu"] });
        MonitorSession Open()
        {
            var opened = new MonitorSession(settings, key => new UsageStore(path, key), source: api, timeProvider: clock);
            opened.SetLive(true);
            return opened;
        }
        async Task Refresh(MonitorSession s, int after = 30) { clock.Advance(after); s.Refresh(true); await QuietSession(s); }
        var session = Open();
        Check(session.Bird.Current is { Mood: Mood.Offline, Label: "QueueCanary. Connecting to GitHub" }, "Never all quiet before the first reading");
        await QuietSession(session);
        Check(session.Bird.Current.Mood == Mood.Quiet && session.Summary.Current.Empty == "Nothing needs you", "All quiet");

        api.Runs = [.. api.Runs, new(2, "topic", null, Pull: 5)];
        await Refresh(session);
        Check(session.Bird.Current.Mood == Mood.Working && session.Attention.Items.Single(r => r.Section == "Running") is { Subtitle: "OAHU #5", Url: "https://github.com/AdamEssenmacher/oahu/pull/5" }, "Working");
        api.Finish(2, "failure");
        await Refresh(session, 5);
        Check(session.Bird.Current.Mood == Mood.Quiet && session.Attention.Items.Any(r => r.Section == "Failed"), "The row turns first");
        await Refresh(session);
        Check(session.Bird.Current is { Mood: Mood.Failed, Text: "OAHU failed" }, "Then the bird");
        session.Stop();
        session = Open();
        await QuietSession(session);
        Check(session.Bird.Current.Mood == Mood.Failed, "A restart keeps an unopened failure red");

        api.WatchedFailure = "GitHub timed out";
        await Refresh(session);
        Check(session.Bird.Current is { Mood: Mood.Offline, Label: "QueueCanary. Can't reach GitHub: OAHU · GitHub timed out" } &&
            session.Summary.Current.Macs == "Unknown" && session.Attention.Items.Any(r => r.Section == "Failed"), $"Unreachable: {session.Bird.Current}");
        api.WatchedFailure = null;
        await Refresh(session);
        Check(session.Bird.Current.Mood == Mood.Failed, "Reconnected");

        string key = session.Attention.Items.Single(r => r.Section == "Failed").Key;
        session.OpenChange(key);
        Check(session.Bird.Current.Mood == Mood.Quiet && session.Destination.Current.Repository == "@change/" + key &&
            session.Attention.Items.Any(r => r.Key == key && r.Section == "Failed"), "Opening it clears the bird, not the row");
        await QuietSession(session);
        session.Stop();
        session = Open();
        await QuietSession(session);
        Check(session.Bird.Current.Mood == Mood.Quiet && session.Attention.Items.Any(r => r.Key == key), "A restart remembers");

        api.Runs = api.Runs.Select(r => r.Id == 2 ? r with { Attempt = 2, Conclusion = null } : r).ToArray();
        await Refresh(session);
        Check(session.Bird.Current.Mood == Mood.Working && session.Attention.Items.All(r => r.Section != "Failed"), "Running again");
        api.Finish(2, "failure");
        await Refresh(session, 60);
        await Refresh(session);
        Check(session.Bird.Current.Mood == Mood.Failed, "A second failure is news again");

        // Time moves the bird between readings, even while nothing is on screen.
        api.Runs = [.. api.Runs, new(3, "slow", null)];
        api.Queued.Add(3);
        api.JobCreated = clock.Seconds + 30;
        session.SetWatching(true);
        Check(session.Bird.Current.Mood == Mood.Quiet && session.Attention.Items.Any(r => r.Section == "Failed"), "Opening the popover clears the bird, not the row");
        session.SetWatching(false);
        await Refresh(session);
        Check(session.Bird.Current.Mood == Mood.Working, "A normal wait");
        int reads = api.Lists;
        clock.Advance(100);
        session.Pulse(false);
        Check(session.Bird.Current.Mood == Mood.Working, "Still normal");
        for (int i = 0; i < 5; i++) await Refresh(session, 100);
        clock.Advance(10);
        session.Pulse(false);
        Check(session.Bird.Current is { Mood: Mood.Waiting, Text: "Waiting 10m" }, $"Longer than usual: {session.Bird.Current}");
        api.Queued.Clear();
        await Refresh(session);
        Check(session.Bird.Current.Mood == Mood.Working, "It clears when the job starts");
        session.Suspend();
        session.Resume();
        Check(session.Bird.Current.Mood == Mood.Offline, $"Readings from before sleep are old: {session.Bird.Current}");
        await QuietSession(session);
        Check(session.Bird.Current.Mood == Mood.Working, "Checked again after waking");
        api.LoginFailure = new FeedException("Sign in with gh auth login");
        await Refresh(session);
        Check(session.Bird.Current.Mood == Mood.Offline && session.Bird.Current.Label.Contains("gh auth login") &&
            session.Attention.Items.Count == 0 && session.Summary.Current.Macs == "Unknown", $"Signing out shows nothing of the account: {session.Bird.Current}");
        session.Stop();
        session.SetLive(false);
        Check(session.Bird.Current.Mood == Mood.Working && session.Attention.Items.All(r => r.Url == ""), "The demo starts over and links nowhere");
        session.Advance(); session.Advance();
        Check(session.Bird.Current.Mood == Mood.Failed, "Its failure is news");
        session.SeeChange(session.Attention.Items.Single(r => r.Section == "Failed").Key);
        Check(session.Bird.Current.Mood == Mood.Working, "And clears like a real one");
        session.Restart();
        session.SetWatching(true);
        session.Advance(); session.Advance();
        Check(session.Sample.Current.Second == 30 && session.Bird.Current.Mood == Mood.Working, "A failure that arrives while the popover is open is seen");
        session.SetWatching(false);
        session.Advance();
        Check(session.Bird.Current.Mood == Mood.Working, "And stays seen once it closes");
        session.Restart();
        session.Advance(); session.Advance();
        Check(session.Bird.Current.Mood == Mood.Failed, "With the popover closed, the next failure is news");
        await SavedWaits();
        await UnreadableHistory();
        await RateLimits();
        await OpenedChanges();
        Console.WriteLine("PASS the bird through a session: failures, opening, reruns, restarts, lost connections and long waits");
    });

    // What is usual comes from saved waits, and clearing history forgets it.
    private static Task SavedWaits() => WithDatabase(async path =>
    {
        var clock = new MemoryClock();
        var api = new MemoryApi(clock) { Runs = [new(1, "slow", null)], Queued = { 1 }, JobCreated = clock.Seconds };
        var settings = ProfileStore.InMemory();
        var profile = settings.Load(Original)! with { Watched = ["oahu"] };
        settings.Save(profile);
        new UsageStore(path, profile.HistoryKey).Append(new(clock.Seconds, "earlier", [],
            Enumerable.Range(0, PastWork.EnoughWaits).Select(i => new RunnerWait(Original.Login, 9000 + i, "OAHU", RunnerWait.Mac, clock.Seconds - 3600, 10)).ToArray()));
        var session = new MonitorSession(settings, key => new UsageStore(path, key), source: api, timeProvider: clock);
        session.SetLive(true);
        await QuietSession(session);
        for (int i = 0; i < 4; i++) { clock.Advance(90); session.Refresh(true); await QuietSession(session); }
        Check(session.Bird.Current is { Mood: Mood.Waiting, Text: "Waiting 6m" }, $"Saved waits set the limit: {session.Bird.Current}");
        session.ClearHistory();
        await QuietSession(session);
        clock.Advance(5);
        session.Refresh(true);
        await QuietSession(session);
        Check(session.Bird.Current.Mood == Mood.Working, "Cleared waits no longer do");
        session.Stop();
    });

    // A rate limit is named for as long as it is why nothing is current, whatever the issue line adds to it.
    private static async Task RateLimits()
    {
        const string slow = "GitHub asked QueueCanary to slow down";
        var clock = new MemoryClock();
        var api = new MemoryApi(clock) { Runs = [new(1, "main", "success", Updated: clock.Seconds - 900)] };
        var settings = ProfileStore.InMemory();
        settings.Save(settings.Load(Original)! with { Watched = ["oahu", "AdamE.Firestore.Peerless"] });
        var session = new MonitorSession(settings, source: api, timeProvider: clock);
        session.SetLive(true);
        await QuietSession(session);
        async Task Refresh(int after) { clock.Advance(after); session.Refresh(true); await QuietSession(session); }
        bool Slow() => session.Bird.Current is { Mood: Mood.Offline, Label: "QueueCanary. " + slow } && session.Summary.Current.Note == slow;
        string Seen() => $"{session.Bird.Current.Label} ({session.Connection.Current.Issue})";

        api.WatchedFailure = api.OtherFailure = "Rate limited";
        await Refresh(30);
        Check(session.Connection.Current.Issue.Contains(" · Rate limited") && Slow(), $"Every repository was rate limited: {Seen()}");
        session.Suspend();
        session.Resume();
        Check(Slow(), $"Waking during the pause: {Seen()}");
        await Refresh(30);
        Check(session.Connection.Current.Issue == "Rate limited" && Slow(), $"Refreshing during the pause reads nothing: {Seen()}");
        // Another failure takes the message over, and the pause takes it back as soon as the login check works.
        api.LoginFailure = new FeedException("GitHub timed out");
        await Refresh(30);
        api.LoginFailure = null;
        await Refresh(30);
        Check(session.Connection.Current.Issue == "Rate limited" && Slow(), $"The pause is still why nothing is read after a failure of another kind: {Seen()}");
        // One repository was told to slow down, so GitHub was reached, and the pause it asked for holds back every read.
        api.OtherFailure = "GitHub timed out";
        await Refresh(301);
        (bool named, string first) = (Slow(), Seen());
        await Refresh(30);
        Check(named && Slow(), $"A rate limit among other failures is named, and refreshing during its pause changes nothing: {first}, then {Seen()}");
        clock.Advance(600);
        session.Suspend();
        session.Resume();
        Check(session.Bird.Current.Label == "QueueCanary. Connecting to GitHub", $"Waking after the pause ended blames nothing until GitHub answers: {Seen()}");
        await QuietSession(session);
        api.OtherFailure = null;
        await Refresh(301);
        Check(session.Bird.Current.Mood == Mood.Quiet && session.Summary.Current.Note == "Couldn't check OAHU", $"One repository answered: {Seen()}");
        session.Suspend();
        session.Resume();
        Check(Slow(), $"Nothing is current after waking, and the only failed read was rate limited: {Seen()}");
        // The repository that was limited leaves the watchlist, and the pause stays.
        session.ToggleProject("GoogleApisForiOSComponents");
        session.ToggleProject("oahu");
        session.ToggleProject("AdamE.Firestore.Peerless");
        Check(session.Projects.Items.Count(p => p.Watched) == 1 && Slow(), $"The pause outlasts the repository that caused it: {Seen()}");
        api.WatchedFailure = null;
        await Refresh(301);
        Check(session.Bird.Current.Mood == Mood.Quiet && session.Summary.Current.Note != slow, $"Reading again: {Seen()}");
        api.LoginFailure = new FeedException("Rate limited");
        await Refresh(30);
        Check(Slow(), $"The login check was rate limited: {Seen()}");
        api.LoginFailure = null;
        clock.Advance(600);
        session.SetLive(true);
        Check(session.Bird.Current.Label == "QueueCanary. Connecting to GitHub", $"Starting over forgets the rate limit: {Seen()}");
        await QuietSession(session);
        api.LoginFailure = new FeedException("GitHub timed out");
        await Refresh(600);
        Check(session.Bird.Current.Label == "QueueCanary. Can't reach GitHub: GitHub timed out", $"A later failure replaces it: {Seen()}");
        session.Stop();
    }

    // The window shows one change's jobs, and the session says which change that is.
    private static async Task OpenedChanges()
    {
        var clock = new MemoryClock();
        var api = new MemoryApi(clock) { Runs = [new(1, "topic", "success", Updated: clock.Seconds - 900), new(2, "main", null)] };
        var settings = ProfileStore.InMemory();
        settings.Save(settings.Load(Original)! with { Watched = ["oahu"] });
        var session = new MonitorSession(settings, source: api, timeProvider: clock);
        session.SetLive(true);
        await QuietSession(session);
        async Task Refresh() { clock.Advance(30); session.Refresh(true); await QuietSession(session); }
        int Listed() => session.Jobs.Items.Count(j => j.ChangeKey == session.OpenedChange.Current);

        string pushed = session.Changes.Items.Single(c => c.Branch == "main").Key;
        session.OpenChange(pushed);
        var route = session.Destination.Current;
        Check(pushed.Contains("/push/main/") && session.OpenedChange.Current == pushed && Listed() == 1, $"A push is open: {pushed}");
        // GitHub names the pull request on a push's run once its branch has one, and the run joins that change.
        api.Runs = api.Runs.Select(r => r.Id == 2 ? r with { Pull = 5 } : r).ToArray();
        await Refresh();
        Check(session.Changes.Items.All(c => c.Key != pushed) && session.OpenedChange.Current.Contains("/pull/") && Listed() == 1,
            $"The window keeps a push's jobs when its branch gains a pull request: {session.OpenedChange.Current}");
        Check(session.Destination.Current == route, "Following a change isn't going somewhere else");
        api.Finish(2, "success");
        await Refresh();
        Check(session.OpenedChange.Current.Contains("/pull/") && Listed() == 1, "It stays open once it finishes");

        // A window that opens later shows what the session says, so the session must know when a change is left.
        string key = session.OpenedChange.Current;
        session.CloseChange();
        Check(session.OpenedChange.Current == "", "A change the user left in the window isn't reopened");
        session.OpenChange(key);
        session.Navigate("@find");
        Check(session.OpenedChange.Current == key, "Find searches the open change");
        session.Navigate("oahu");
        Check(session.OpenedChange.Current == "", "Going anywhere else leaves it");
        session.OpenChange("AdamEssenmacher/oahu/run/404");
        Check(session.OpenedChange.Current == "" && session.Destination.Current.Repository == "", "A change that has just gone opens all jobs");
        session.OpenChange(key);
        session.Stop();
        session.SetLive(false);
        Check(session.OpenedChange.Current == "" && session.Destination.Current.Repository == "", "Nor does the demo reopen a change from GitHub");
        // The demo's nightly run starts at 15s and is gone when the demo starts over.
        session.Advance();
        string nightly = session.Changes.Items.Single(c => c.Repository == Replay.Other.Id).Key;
        session.OpenChange(nightly);
        Check(session.OpenedChange.Current == nightly && session.Destination.Current.Repository == "@change/" + nightly, "The nightly run is open");
        session.Advance();
        Check(session.OpenedChange.Current == nightly, "It stays open while it exists");
        session.Restart();
        Check(session.Changes.Items.All(c => c.Key != nightly) && session.OpenedChange.Current == "" && session.Destination.Current.Repository == "",
            $"A change that no longer exists isn't reopened: {session.OpenedChange.Current}");
    }

    // A database that can't be read must not silence the bird.
    private static Task UnreadableHistory() => WithDatabase(async path =>
    {
        foreach (bool stored in new[] { true, false })
        {
            var clock = new MemoryClock();
            var api = new MemoryApi(clock) { Runs = [new(1, "old", "failure", Updated: clock.Seconds - 900), new(2, "topic", null)] };
            var settings = ProfileStore.InMemory();
            var profile = settings.Load(Original)! with { Watched = ["oahu"] };
            settings.Save(profile);
            var broken = new FlakyStore(new UsageStore(path, profile.HistoryKey)) { FailLoads = int.MaxValue };
            var session = new MonitorSession(settings, stored ? _ => broken : null, source: api, timeProvider: clock);
            session.SetLive(true);
            await QuietSession(session);
            Check(session.Bird.Current.Mood == Mood.Working && session.Attention.Items.Any(r => r.Section == "Failed"),
                $"A failure from before this session is listed but isn't news: {session.Bird.Current}");
            clock.Advance(10);
            api.Finish(2, "failure");
            foreach (int wait in new[] { 5, 30 })
            {
                clock.Advance(wait);
                session.Refresh(true);
                await QuietSession(session);
            }
            Check(session.Bird.Current.Mood == Mood.Failed, $"A failure this session watched is news, stored {stored}: {session.Bird.Current}");
            session.SetWatching(true);
            Check(session.Bird.Current.Mood == Mood.Quiet, "And opening the popover still clears it");
            session.Stop();
        }
    });
}
