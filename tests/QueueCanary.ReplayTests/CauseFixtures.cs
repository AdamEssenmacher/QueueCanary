using System.Globalization;
using QueueCanary.Core;
using static System.FormattableString;

/// Why a change waits, docs/end-state.md section 2.3.2: a case for each row of the table, and which row wins.
/// Each case runs under three cultures, as the cases of WordsFixtures do, because Reason and Hint are shown as they are.
[ReplayFixture]
internal static class CauseFixtures
{
    private const int Now = 1_000_000;
    private const string Me = "me", Linux = "linux, self-hosted";
    private const string Approve = "Approve it on GitHub.", Restart = "Cancel it and start it again on GitHub.", NotInLine = "GitHub hasn't put this in line for a runner yet.",
        Unchecked = "This repository couldn't be checked, so this may have changed.", MacsFull = "1 job needs a Mac. Busy #1093 is using all 5.",
        LooksFree = "1 job needs a Mac. One looks free, so QueueCanary can't tell what's in the way.";
    private static readonly Repository Home = new("home", Me, "Home"), Busy = new("busy", Me, "Busy");
    private static readonly Workflow Theirs = Run(50, actor: "someone", pull: 1093);
    private static long next;

    private static void Check(bool condition, string description)
    {
        if (!condition) throw new InvalidOperationException(description);
    }

    private static Workflow Run(long id, string status = "in_progress", string result = "", int started = 300, int attempt = 1, string actor = Me, int pull = 7, string name = "CI") =>
        new(id, attempt, (int)id, name, "topic", result.Length > 0 ? "completed" : status, result)
        {
            Origin = new("pull_request", Invariant($"Title {id}"), "c1", "home", actor, pull),
            Created = started == 0 ? 0 : Now - started, Finished = result.Length > 0 ? Now - 60 : 0
        };

    private static Job Task(long run, JobStatus status, int seconds = 60, Runner runner = Runner.Mac, string labels = "macos-15", Repository? project = null) =>
        new(Invariant($"{++next}"), project ?? Home, "Tests", "CI", "topic", (int)run, 1, runner, labels, status, Now - seconds, RunId: run,
            StartedAt: status == JobStatus.Queued ? null : Now - seconds) { QueuedAt = status == JobStatus.Queued ? Now - seconds : null };

    private static Job Own(long run, JobStatus status, int seconds = 60, Repository? project = null) =>
        Task(run, status, seconds, Runner.SelfHosted, status == JobStatus.Queued ? "self-hosted, linux" : "Linux, self-hosted", project);

    /// Running jobs of someone else's pull request in another repository of the same owner.
    private static Job[] Use(int count, Runner runner = Runner.Mac, string labels = "macos-15") =>
        Enumerable.Range(0, count).Select(_ => Task(50, JobStatus.Running, 60, runner, labels, Busy)).ToArray();

    private static GlanceSource[] Sources(Workflow[] runs, Job[] jobs, Job[]? busy = null, bool fresh = true, bool watched = true, int age = 5)
    {
        var home = Home with { Watched = watched };
        return [new(home, runs, Change.Group(home, runs, jobs, Me), jobs, fresh, Now - 5),
            new(Busy, [Theirs], Change.Group(Busy, [Theirs], busy ?? [], Me), busy ?? [], true, Now - age)];
    }

    /// The cause of the one change in Home. Set and seen are pool limits and remembered sizes, by pool key.
    private static Cause Why(Workflow[] runs, Job[] jobs, Job[]? busy = null, RunnerPool? limits = null, (string, int)[]? set = null, (string, int)[]? seen = null,
        Incident? incident = null, Approval[]? approvals = null, bool push = false, bool fresh = true, bool watched = true, int age = 5, int now = Now, int offset = 0)
    {
        var sources = Sources(runs, jobs, busy, fresh, watched, age);
        var change = sources[0].Changes.Single();
        var pools = Pools.Build(sources, new(new(5, 20), set ?? []), seen ?? [], [Me], now);
        return Causes.Of(new(change, jobs, change.Deciding, sources, [limits ?? new(Me, 5, 20, true)], pools, PastWork.None,
            incident ?? new(false, "", "", 0), approvals ?? [], push) { Offset = offset }, now);
    }

    private static void Expect(Cause got, CauseKind kind, string reason, string hint = "", bool counts = false, bool advisable = false) =>
        Check(got == new Cause(kind, reason, hint, counts, advisable), $"Expected {kind}: {reason} [{hint}] counts {counts}, advisable {advisable}\nGot {got}");

    public static void Run()
    {
        var before = CultureInfo.CurrentCulture;
        try
        {
            foreach (string culture in new[] { "", "tr-TR", "ar-SA" })
            {
                CultureInfo.CurrentCulture = new CultureInfo(culture);
                Rows();
                Precedence();
                Approvals();
                Stuck();
                SelfHosted();
                Counting();
                InTheGlance();
            }
        }
        finally { CultureInfo.CurrentCulture = before; }
        Console.WriteLine("PASS causes");
    }

    // One case for each row of the table, in its order.
    private static void Rows()
    {
        Job wait = Task(1, JobStatus.Queued), old = Task(1, JobStatus.Queued, 200);
        Incident problem = new(true, "Degraded performance", "https://www.githubstatus.com", Now - 100);

        foreach (var nothing in new[] { Why([Run(1)], [Task(1, JobStatus.Running)]), Why([Run(1)], []), Why([Run(1, result: "success")], []),
            Why([Run(1)], [Task(1, JobStatus.Running)], fresh: false) })
            Expect(nothing, CauseKind.Nothing, "");
        Expect(Why([Run(1, result: "action_required")], [], push: true), CauseKind.You, "Needs your approval to run.", Approve);
        Expect(Why([Run(1, "waiting")], [Task(1, JobStatus.Waiting)], approvals: [new("me/home/1", "production", true, 0)]),
            CauseKind.You, "Needs your review to deploy to production.", Approve);
        // 1,000,600 seconds is 13:56 UTC, and the viewer's clock is an hour ahead.
        Expect(Why([Run(1, "waiting")], [Task(1, JobStatus.Waiting)], approvals: [new("me/home/1", "staging", false, Now + 600)], offset: 3600),
            CauseKind.Timer, "Held by a wait timer on staging until 14:56.");
        Expect(Why([Run(1, "waiting")], [Task(1, JobStatus.Waiting)]), CauseKind.Person, "Needs approval.");
        Expect(Why([Run(1, "waiting")], []), CauseKind.Person, "Needs approval.");
        Expect(Why([Run(1)], [Task(1, JobStatus.Pending)]), CauseKind.Concurrency, "Waiting for an earlier run.");
        Expect(Why([Run(1, "pending")], []), CauseKind.Concurrency, "Waiting for an earlier run.");
        Expect(Why([Run(1, "queued", started: 700)], []), CauseKind.Stuck, "No jobs were created after 11m.", Restart);
        Expect(Why([Run(1)], [wait], Use(4)), CauseKind.Starting, "1 job needs a Mac. One looks free, so it should start soon.");
        Expect(Why([Run(1)], [Task(1, JobStatus.Queued, 119)], Use(4)), CauseKind.Starting, "1 job needs a Mac. One looks free, so it should start soon.");
        Expect(Why([Run(1)], [Task(1, JobStatus.Queued, 120)], Use(4)), CauseKind.Unknown, LooksFree, counts: true);
        Expect(Why([Run(1)], [wait], Use(5)), CauseKind.MacLimit, MacsFull, counts: true, advisable: true);
        Expect(Why([Run(1)], [wait, old, Task(1, JobStatus.Running)], Use(4)), CauseKind.MacLimit,
            "2 jobs need a Mac. All 5 are busy: 4 in Busy #1093 and 1 in this change.", counts: true, advisable: true);
        Expect(Why([Run(1)], [wait], Use(5), age: 600), CauseKind.MacLimit, "1 job needs a Mac. Busy #1093 is probably using all 5.", counts: true, advisable: true);
        Expect(Why([Run(1)], [Task(1, JobStatus.Queued, 60, Runner.Linux, "ubuntu-latest")], Use(20, Runner.Linux, "ubuntu-latest")), CauseKind.HostedLimit,
            "1 job needs a hosted runner. Busy #1093 is using all 20 hosted runners.", counts: true, advisable: true);
        // A Mac job can be held by the limit on all hosted runners.
        Expect(Why([Run(1)], [wait], Use(20, Runner.Linux, "ubuntu-latest")), CauseKind.HostedLimit,
            "1 job needs a Mac. Busy #1093 is using all 20 hosted runners.", counts: true, advisable: true);
        Expect(Why([Run(1)], [Own(1, JobStatus.Queued)], [.. Use(2, Runner.SelfHosted, "Linux, self-hosted")], set: [($"me|{Linux}", 2)]), CauseKind.PoolBusy,
            $"1 job needs a self-hosted runner. All 2 {Linux} runners are busy: 2 in Busy #1093.", counts: true, advisable: true);
        Expect(Why([Run(1)], [old], Use(4), incident: problem), CauseKind.Incident, "GitHub reports a problem with Actions.", "Waits may be longer than usual.");
        Expect(Why([Run(1)], [old], Use(4)), CauseKind.Unknown, LooksFree, counts: true);
        Expect(Why([Run(1)], [wait], Use(9), new(Me, 0, 0, true)), CauseKind.Unknown,
            "1 job needs a Mac. QueueCanary doesn't know me's limits, so it can't tell what's in the way.", counts: true);
        Expect(Why([Run(1)], [wait], Use(3), new(Me, 5, 20, false)), CauseKind.Unknown,
            "1 job needs a Mac. At least 3 of 5 are busy. QueueCanary can't tell about the rest until every repository is checked.", counts: true);
        Expect(Why([Run(1)], [Task(1, JobStatus.Requested)]), CauseKind.Unknown, NotInLine);
        Expect(Why([Run(1, "queued")], []), CauseKind.Unknown, NotInLine);
        // GitHub may report a status QueueCanary has no sentence for.
        Expect(Why([Run(1, "deferred")], []), CauseKind.Unknown, "Can't tell what it is waiting for.");
    }

    private static void Precedence()
    {
        Job late = Task(1, JobStatus.Queued, 700);
        Incident problem = new(true, "", "", Now - 100);
        Approval mine = new("me/home/2", "production", true, 0), timed = new("me/home/2", "production", false, Now + 60);

        // Every line stays, in the glance's order, and the kind is the first row that applies. A hold never counts as a wait for a runner.
        Expect(Why([Run(1), Run(2, "waiting", name: "Deploy")], [late, Task(2, JobStatus.Waiting)], Use(5)), CauseKind.Person, $"{MacsFull}\nNeeds approval.");
        Expect(Why([Run(1), Run(2, "waiting", name: "Deploy")], [late, Task(2, JobStatus.Waiting)], Use(5), approvals: [mine]), CauseKind.You,
            $"{MacsFull}\nNeeds your review to deploy to production.", Approve);
        Expect(Why([Run(1, result: "action_required"), Run(2, "waiting", name: "Deploy")], [Task(2, JobStatus.Waiting)], approvals: [timed]),
            CauseKind.Timer, "Held by a wait timer on production until 13:47.");
        Expect(Why([Run(1, result: "action_required"), Run(2, "waiting", name: "Deploy")], [Task(2, JobStatus.Waiting)], approvals: [timed], push: true),
            CauseKind.You, "Needs your approval to run.", Approve);
        Expect(Why([Run(1), Run(2, "waiting", name: "Deploy")], [Task(1, JobStatus.Pending), Task(2, JobStatus.Waiting)]), CauseKind.Person,
            "Needs approval.\nWaiting for an earlier run.");
        Expect(Why([Run(1)], [late, Task(1, JobStatus.Pending)], Use(5)), CauseKind.Concurrency, $"{MacsFull}\nWaiting for an earlier run.");
        Expect(Why([Run(1, "pending"), Run(2, "queued", started: 900, name: "Deploy")], []), CauseKind.Concurrency,
            "Waiting for an earlier run.\nNo jobs were created after 15m.");
        Expect(Why([Run(1), Run(2, "queued", started: 900, name: "Deploy")], [late], Use(5)), CauseKind.Stuck, $"{MacsFull}\nNo jobs were created after 15m.", Restart);
        Expect(Why([Run(1)], [late], Use(5), incident: problem), CauseKind.MacLimit, MacsFull, counts: true, advisable: true);
        Expect(Why([Run(1)], [late], Use(4), incident: problem), CauseKind.Incident, "GitHub reports a problem with Actions.", "Waits may be longer than usual.");
        Expect(Why([Run(1)], [Task(1, JobStatus.Requested)], incident: problem), CauseKind.Unknown, NotInLine);

        // The oldest queued job gives the kind. Each kind of runner still has its line, the oldest first.
        Job linux = Task(1, JobStatus.Queued, 60, Runner.Linux, "ubuntu-latest"), waiting = Task(1, JobStatus.Queued, 200, Runner.Linux, "ubuntu-latest");
        Expect(Why([Run(1)], [linux, late], Use(5)), CauseKind.MacLimit, $"{MacsFull}\n1 job needs a hosted runner. One looks free, so it should start soon.",
            counts: true, advisable: true);
        Expect(Why([Run(1)], [Task(1, JobStatus.Queued), waiting], Use(5)), CauseKind.Unknown,
            $"1 job needs a hosted runner. One looks free, so QueueCanary can't tell what's in the way.\n{MacsFull}", counts: true);
        // An incident stands in once for the lines that could not say what is in the way, and leaves the others.
        Expect(Why([Run(1)], [late, waiting, Own(1, JobStatus.Queued), Task(1, JobStatus.Queued, 60, Runner.SelfHosted, "self-hosted, gpu")], Use(5), incident: problem),
            CauseKind.MacLimit, $"{MacsFull}\n1 job needs a hosted runner. One looks free, so QueueCanary can't tell what's in the way.\n" +
            "1 job needs a self-hosted runner. QueueCanary can't tell whether one is online.\n1 job needs a self-hosted runner. QueueCanary can't tell whether one is online.",
            counts: true, advisable: true);
        Expect(Why([Run(1)], [waiting, Own(1, JobStatus.Queued), Task(1, JobStatus.Queued, 30)], Use(5), incident: problem), CauseKind.Incident,
            $"GitHub reports a problem with Actions.\n{MacsFull}", "Waits may be longer than usual.");
    }

    private static void Approvals()
    {
        Workflow[] fork = [Run(1, result: "action_required")], held = [Run(1, "waiting")];
        Job[] review = [Task(1, JobStatus.Waiting)];
        // The viewer's own pull request from a fork, in a repository they can't push to, waits for someone else.
        Expect(Why(fork, [], push: false), CauseKind.Person, "Needs approval.");
        Expect(Why(fork, [], push: true), CauseKind.You, "Needs your approval to run.", Approve);
        Expect(Why(held, review, push: true), CauseKind.Person, "Needs approval.");

        // A wait timer, one second before it ends and when it ends.
        foreach (bool mine in new[] { false, true })
        {
            Approval[] timer = [new("me/home/1", "staging", mine, Now + 1)];
            Expect(Why(held, review, approvals: timer), CauseKind.Timer, "Held by a wait timer on staging until 13:46.");
            if (mine) Expect(Why(held, review, approvals: timer, now: Now + 1), CauseKind.You, "Needs your review to deploy to staging.", Approve);
            else Expect(Why(held, review, approvals: timer, now: Now + 1), CauseKind.Person, "Needs approval.");
        }
        // The timer that ends first is named, on the viewer's clock, also across midnight.
        Expect(Why(held, review, approvals: [new("me/home/1", "b", false, Now + 7200), new("ME/Home/1", "a", true, Now + 3600)], offset: -50400),
            CauseKind.Timer, "Held by a wait timer on a until 00:46.");
        // One hold without a running timer keeps the run from being only timed.
        Expect(Why(held, review, approvals: [new("me/home/1", "a", false, Now + 60), new("me/home/1", "b", false, 0)]), CauseKind.Person, "Needs approval.");
        Expect(Why(held, review, approvals: [new("me/home/1", "c", true, 0), new("me/home/1", "b", false, Now + 60), new("me/home/1", "a", true, 0)]),
            CauseKind.You, "Needs your review to deploy to a.", Approve);
        // A hold on another run, or on a run of the same number elsewhere, says nothing about this one.
        Expect(Why(held, review, approvals: [new("me/home/2", "a", true, 0), new("me/busy/1", "a", true, 0), new("home/1", "a", true, 0)]), CauseKind.Person, "Needs approval.");
        // A run that is held before it has jobs is found by its own key.
        Expect(Why(held, [], approvals: [new("me/home/1", "production", true, 0)]), CauseKind.You, "Needs your review to deploy to production.", Approve);
    }

    private static void Stuck()
    {
        Expect(Why([Run(1, "queued", started: Causes.StuckAfter)], []), CauseKind.Stuck, "No jobs were created after 10m.", Restart);
        Expect(Why([Run(1, "queued", started: Causes.StuckAfter - 1)], []), CauseKind.Unknown, NotInLine);
        Expect(Why([Run(1, "requested", started: 90000)], []), CauseKind.Stuck, "No jobs were created after 1d 1h.", Restart);
        // A re-run keeps the time of its first attempt, and a time GitHub didn't give says nothing.
        Expect(Why([Run(1, "queued", started: 90000, attempt: 2)], []), CauseKind.Unknown, NotInLine);
        Expect(Why([Run(1, "queued", started: 0)], []), CauseKind.Unknown, NotInLine);
        // A run with a job has jobs, whatever the job is doing.
        Expect(Why([Run(1, "queued", started: 900)], [Task(1, JobStatus.Requested)]), CauseKind.Unknown, NotInLine);
        Expect(Why([Run(1, "queued", started: 900)], [Task(1, JobStatus.Completed)]), CauseKind.Unknown, NotInLine);
        // The oldest stuck run gives the time, and a run that is not stuck yet keeps its own line.
        Expect(Why([Run(1, "queued", started: 700), Run(2, "queued", started: 1300, name: "Deploy"), Run(3, "requested", started: 30, name: "Lint")], []),
            CauseKind.Stuck, $"No jobs were created after 21m.\n{NotInLine}", Restart);
        // It never counts, even beside a job that has waited long for a runner.
        Check(!Why([Run(1), Run(2, "queued", started: 700, name: "Deploy")], [Task(1, JobStatus.Queued, 700)], Use(5)).Counts, "A stuck run never counts as a wait for a runner");
    }

    private static void SelfHosted()
    {
        Job[] one = [Own(1, JobStatus.Queued)];
        string key = $"me|{Linux}", using2 = "1 job needs a self-hosted runner. Busy #1093 is using 2. QueueCanary can't tell how many there are.";
        Job[] Two() => Use(2, Runner.SelfHosted, "Linux, self-hosted");

        // A limit the user set, in any spelling of the labels: at it, over it, and under it.
        Expect(Why([Run(1)], one, Two(), set: [("me|self-hosted, LINUX", 2)]), CauseKind.PoolBusy,
            $"1 job needs a self-hosted runner. All 2 {Linux} runners are busy: 2 in Busy #1093.", counts: true, advisable: true);
        Expect(Why([Run(1)], [.. one, Own(1, JobStatus.Running)], Two(), set: [(key, 2)]), CauseKind.PoolBusy,
            $"1 job needs a self-hosted runner. All 2 {Linux} runners are busy: 2 in Busy #1093 and 1 in this change.", counts: true, advisable: true);
        Expect(Why([Run(1)], one, Two(), set: [(key, 3)]), CauseKind.Unknown, using2, counts: true);
        // Only the most ever seen: a pool may grow, so it is never called full.
        Expect(Why([Run(1)], one, Two(), seen: [(key, 2)]), CauseKind.Unknown, using2, counts: true);
        // Neither a limit nor a size.
        Expect(Why([Run(1)], one, Two()), CauseKind.Unknown, using2, counts: true);
        Expect(Why([Run(1)], one), CauseKind.Unknown, "1 job needs a self-hosted runner. QueueCanary can't tell whether one is online.", counts: true);
        // A limit on other labels, and a reading too old to say what runs now, fill nothing.
        Expect(Why([Run(1)], one, Two(), set: [("me|gpu, self-hosted", 1)]), CauseKind.Unknown, using2, counts: true);
        Expect(Why([Run(1)], one, Two(), set: [(key, 2)], age: 600), CauseKind.Unknown, using2, counts: true);
        // A full pool is held by the jobs that run now, not by those a reading of minutes ago still lists.
        Expect(Why([Run(1)], [.. one, Own(1, JobStatus.Running), Own(1, JobStatus.Running)], Two(), set: [(key, 2)], age: 600), CauseKind.PoolBusy,
            $"1 job needs a self-hosted runner. All 2 {Linux} runners are busy: 2 in this change.", counts: true, advisable: true);
        // The limits of GitHub's own runners say nothing about the user's.
        Expect(Why([Run(1)], one, Use(5)), CauseKind.Unknown, "1 job needs a self-hosted runner. QueueCanary can't tell whether one is online.", counts: true);
    }

    private static void Counting()
    {
        Job late = Task(1, JobStatus.Queued, 700);
        // Only a queued job in a repository that is watched and was just read counts.
        Expect(Why([Run(1)], [late], Use(5), watched: false), CauseKind.MacLimit, MacsFull, advisable: true);
        Expect(Why([Run(1)], [late], Use(4), watched: false), CauseKind.Unknown, LooksFree);
        Expect(Why([Run(1)], [late], Use(5), fresh: false), CauseKind.Unknown, Unchecked);
        // What held a change at its last reading is kept, but not explained.
        Expect(Why([Run(1, result: "action_required")], [], push: true, fresh: false), CauseKind.You, Unchecked);
        Expect(Why([Run(1, "waiting")], [Task(1, JobStatus.Waiting), late], Use(5), fresh: false), CauseKind.Person, Unchecked);
        Expect(Why([Run(1, "pending")], [], fresh: false), CauseKind.Concurrency, Unchecked);
        Expect(Why([Run(1, "queued", started: 900)], [], fresh: false), CauseKind.Unknown, Unchecked);

        // During an incident a job counts only when it was queued before the incident began.
        foreach (var (since, counts) in new[] { (Now - 699, true), (Now - 700, false), (Now - 701, false) })
            Expect(Why([Run(1)], [late], Use(5), incident: new(true, "", "", since)), CauseKind.MacLimit, MacsFull, counts: counts, advisable: true);
        Expect(Why([Run(1)], [late], Use(5), incident: new(false, "", "", Now - 900)), CauseKind.MacLimit, MacsFull, counts: true, advisable: true);
        // The input's jobs may hold other runs' jobs, and the same job twice.
        Expect(Why([Run(1)], [late, late, Task(9, JobStatus.Waiting), Task(1, JobStatus.Pending, project: Busy)], Use(5)), CauseKind.MacLimit, MacsFull, counts: true, advisable: true);
    }

    // The popover's rows carry the cause, and only a cause that counts turns the bird orange.
    private static void InTheGlance()
    {
        Job late = Task(1, JobStatus.Queued, 700), held = Task(2, JobStatus.Waiting);
        Workflow[] both = [Run(1), Run(2, "waiting", name: "Deploy")];
        Glance See(Workflow[] runs, Job[] jobs, Job[] busy, GlanceInput? more = null, string offline = "", bool fresh = true)
        {
            var sources = Sources(runs, jobs, busy, fresh);
            var input = (more ?? new([], [], PastWork.None)) with { Sources = sources, Pools = [new(Me, 5, 20, true)], Today = Now - 40000, Offline = offline };
            return Glance.Build(input with { Runners = Pools.Build(sources, new(new(5, 20), [($"me|{Linux}", 2)]), [], [Me], Now) }, Now);
        }
        GlanceRow Mine(Glance seen) => seen.Rows.Single(r => r.Mine);

        var limit = See([Run(1)], [late], Use(5));
        Check(limit.Bird.Text == "Waiting 11m" && Mine(limit) is { Cause: CauseKind.MacLimit, Reason: MacsFull, Hint: "" }, $"A long wait for a Mac: {limit.Bird} {Mine(limit)}");
        Check(limit.Rows.Single(r => !r.Mine) is { Section: GlanceSection.Running, Subtitle: "Busy #1093", Cause: CauseKind.Nothing }, "Whoever holds the Macs is shown");
        var approval = See(both, [late, held], Use(5));
        Check(approval.Bird.Mood == Mood.Working && Mine(approval) is { Section: GlanceSection.Waiting, Cause: CauseKind.Person, Reason: $"{MacsFull}\nNeeds approval." },
            $"A change that waits for approval is not a long wait for a runner: {approval.Bird} {Mine(approval)}");

        // What Causes reads beyond the readings reaches it through the glance's input.
        var yours = See(both, [held], [], new([], [], PastWork.None) { Approvals = [new("me/home/2", "production", true, 0)] });
        Check(Mine(yours) is { Cause: CauseKind.You, Reason: "Needs your review to deploy to production.", Hint: Approve }, $"A review of the viewer's: {Mine(yours)}");
        var timed = See(both, [held], [], new([], [], PastWork.None) { Approvals = [new("me/home/2", "production", false, Now + 600)], Offset = 3600 });
        Check(Mine(timed) is { Cause: CauseKind.Timer, Reason: "Held by a wait timer on production until 14:56." }, $"A wait timer on the viewer's clock: {Mine(timed)}");
        var fork = See([Run(1, result: "action_required")], [], [], new([], [], PastWork.None) { CanPush = p => p.Id == "home" });
        Check(Mine(fork) is { Cause: CauseKind.You, Reason: "Needs your approval to run.", Hint: Approve } &&
            Mine(See([Run(1, result: "action_required")], [], [], new([], [], PastWork.None) { CanPush = p => p.Id == "busy" })).Cause == CauseKind.Person,
            $"Push permission is asked for the change's own repository: {Mine(fork)}");
        var incident = See([Run(1)], [late], Use(4), new([], [], PastWork.None) { Incident = new(true, "", "", Now - 60) });
        Check(incident.Bird.Mood == Mood.Working && Mine(incident) is { Cause: CauseKind.Incident, Hint: "Waits may be longer than usual." }, $"An incident: {Mine(incident)}");
        var pool = See([Run(1)], [Own(1, JobStatus.Queued, 700)], Use(2, Runner.SelfHosted, "Linux, self-hosted"));
        Check(pool.Bird.Text == "Waiting 11m" && Mine(pool).Cause == CauseKind.PoolBusy && pool.Rows.Any(r => r is { Mine: false, Section: GlanceSection.Running }),
            $"A full pool of the user's own runners, and who holds it: {Mine(pool)}");

        // While GitHub can't be reached the row keeps its kind and says nothing, and a stuck run says what to do.
        var offline = See(both, [late, held], Use(5), new([], [], PastWork.None) { Approvals = [new("me/home/2", "production", true, 0)] }, "Can't reach GitHub");
        Check(Mine(offline) is { Cause: CauseKind.You, Reason: "", Hint: "" } && offline.Rows.All(r => r.Mine || r.Section == GlanceSection.Folded), $"Offline: {Mine(offline)}");
        Check(Mine(See([Run(1, "queued", started: 700)], [], [])) is { Cause: CauseKind.Stuck, Reason: "No jobs were created after 11m.", Hint: Restart }, "A stuck run");
        Check(Mine(See([Run(1)], [Task(1, JobStatus.Running)], [])) is { Cause: CauseKind.Nothing, Reason: "", Hint: "" }, "A running change has no cause");
        // A repository that couldn't be checked says so on every row, waiting or not, and its waits never turn the bird orange.
        Check(Mine(See([Run(1)], [Task(1, JobStatus.Running)], [], fresh: false)) is { Cause: CauseKind.Nothing, Reason: Unchecked }, "A running change in an unchecked repository");
        var stale = See(both, [late, held], Use(5), fresh: false);
        Check(stale.Bird.Mood == Mood.Working && Mine(stale) is { Cause: CauseKind.Person, Reason: Unchecked, Hint: "" } && stale.Rows.All(r => r.Mine || r.Section == GlanceSection.Folded),
            $"A waiting change in an unchecked repository: {Mine(stale)}");
    }
}
