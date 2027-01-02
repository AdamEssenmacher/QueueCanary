using System.Text.Json;
using QueueCanary.App;
using QueueCanary.Core;
using QueueCanary.GitHub;

internal static class ChangeFixtures
{
    private const string Me = Replay.Owner;
    private const string Home = "AdamEssenmacher/oahu";

    public static async Task Run()
    {
        Grouping();
        Status();
        Table();
        await Feed();
        Console.WriteLine("PASS change grouping, ownership, superseded commits, reruns, repeated workflows and closed pull requests");
    }

    private static void Assert(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException(message);
    }

    private static Workflow Item(long id, string trigger, string commit = "a", string branch = "topic",
        string status = "completed", string conclusion = "success", string source = Home, string actor = Me,
        int number = 0, int attempt = 1, string title = "Title", string workflow = "CI") =>
        new(id, attempt, (int)id, workflow, branch, status, conclusion)
        {
            Origin = new(trigger, title, commit, source, actor, number)
        };

    private static Job Task(long run, JobStatus status, string conclusion = "", int attempt = 1) =>
        new($"{run}/{attempt}/{status}/{conclusion}", Replay.Oahu, "Job", "CI", "topic", 1, attempt, Runner.Mac,
            "xcode-27", status, 0, RunId: run, Conclusion: conclusion);

    private static Change[] Group(Workflow[] runs, params Job[] jobs) => Change.Group(Replay.Oahu, runs, jobs, Me);

    private static void Grouping()
    {
        var push = Group([Item(1, "push"), Item(2, "push")]);
        Assert(push.Length == 1 && push[0].Runs.Length == 2, "Workflows from one push form one change");
        Assert(Group([Item(1, "push"), Item(2, "push", "b")]).Length == 2, "Pushes without a pull request stay separate");
        Assert(Group([Item(1, "push", branch: "main"), Item(2, "push", branch: "release")]).Length == 2, "Branches stay separate");

        var before = Group([Item(1, "pull_request", number: 7)]).Single();
        var after = Group([Item(1, "pull_request", number: 7), Item(2, "pull_request", "b", number: 7)]).Single();
        Assert(before.Id == after.Id && after.Name == "#7", "A new push updates the same change");
        var closed = Group([Item(2, "pull_request", "b")]).Single();
        Assert(closed.Id == before.Id && closed.Name == "topic", "Closing a pull request keeps its identity");
        var mixed = Group([Item(1, "pull_request", title: "PR title", number: 7), Item(2, "push", title: "Commit message")]).Single();
        Assert(mixed.Title == "PR title", "A branch push joins its pull request and keeps the title");

        var forks = Group([Item(1, "pull_request", source: "one/oahu"), Item(2, "pull_request", source: "two/oahu"),
            Item(3, "pull_request", source: "", actor: "gone"), Item(4, "pull_request", source: "", actor: "other")]);
        Assert(forks.Length == 4, "Equal branch names in forks stay separate");
        var alone = Group([Item(1, "push"), Item(2, "schedule"), Item(3, "workflow_dispatch"), Item(4, "workflow_dispatch")]);
        Assert(alone.Length == 4, "Scheduled and manual runs stand alone");

        Assert(Group([Item(1, "push")]).Single().Mine, "My push is mine");
        Assert(!Group([Item(1, "schedule")]).Single().Mine, "A schedule attributed to me is not mine");
        Assert(!Group([Item(1, "pull_request", actor: "dependabot[bot]", attempt: 2)]).Single().Mine, "A Dependabot change is not mine");
        Assert(Group([Item(1, "pull_request", title: "")]).Single().Title == "CI", "Fall back to the workflow name");
    }

    private static void Status()
    {
        void Expect(ChangeStatus status, string message, Workflow[] runs, params Job[] jobs) =>
            Assert(Group(runs, jobs).Single().Status == status, message);
        Workflow Open(long id, string commit = "a", string status = "in_progress", int attempt = 1) =>
            Item(id, "pull_request", commit, status: status, conclusion: "", attempt: attempt);

        Expect(ChangeStatus.Passed, "A cancelled older commit is not the result",
            [Item(1, "pull_request", conclusion: "cancelled"), Item(2, "pull_request", "b")]);
        Expect(ChangeStatus.Passed, "A failed older commit is not the result",
            [Item(1, "pull_request", conclusion: "failure"), Item(2, "pull_request", "b")]);
        Expect(ChangeStatus.Passed, "A rerun replaces the failed attempt",
            [Item(1, "push", conclusion: "failure"), Item(1, "push", attempt: 2)]);
        Expect(ChangeStatus.Failed, "One failed workflow fails the change", [Item(1, "push", conclusion: "failure"), Item(2, "push", workflow: "Lint")]);
        Expect(ChangeStatus.Failed, "A failed job shows before its run finishes",
            [Open(1)], Task(1, JobStatus.Completed, "failure"), Task(1, JobStatus.Running));
        Expect(ChangeStatus.Passed, "A tolerated job failure follows the run result",
            [Item(1, "push")], Task(1, JobStatus.Completed, "failure"));
        Expect(ChangeStatus.Running, "Running work outranks queued work", [Open(1)], Task(1, JobStatus.Running), Task(1, JobStatus.Queued));
        Expect(ChangeStatus.Queued, "Only queued work left", [Open(1)], Task(1, JobStatus.Completed, "success"), Task(1, JobStatus.Queued));
        Expect(ChangeStatus.Waiting, "Approval wait is not a runner queue", [Open(1, status: "waiting")], Task(1, JobStatus.Waiting));
        Expect(ChangeStatus.Queued, "A run without jobs still counts", [Open(1, status: "queued")]);
        Expect(ChangeStatus.Skipped, "Skipped", [Item(1, "push", conclusion: "skipped")]);
        Expect(ChangeStatus.Cancelled, "Cancelled", [Item(1, "push", conclusion: "cancelled")]);

        var older = Group([Open(1), Item(2, "pull_request", "b")], Task(1, JobStatus.Running)).Single();
        Assert(older is { Status: ChangeStatus.Passed, Active: true, Running: 1 }, "An older run still holds a runner");
    }

    // Every event and result GitHub reports, in each combination that can share a commit.
    private static void Table()
    {
        (string Event, bool Pull)[] events = [("pull_request", true), ("pull_request_target", true), ("push", true),
            ("schedule", false), ("workflow_dispatch", false), ("workflow_run", false), ("check_run", false),
            ("issue_comment", false), ("dynamic", false), ("merge_group", false)];
        foreach (var (trigger, pull) in events)
        {
            var groups = Group([Item(1, "pull_request", number: 7), Item(2, trigger, workflow: "Other", number: pull ? 0 : 7)]);
            Assert(groups.Length == (pull ? 1 : 2), $"{trigger} joins its pull request: {pull}");
            Assert(groups.Single(c => c.Runs.Contains(2)).Mine == (trigger != "schedule"), $"Ownership of {trigger}");
        }
        Assert(Group([Item(1, "pull_request_target", title: "PR title"), Item(2, "push", title: "Commit message")]).Single().Title
            == "PR title", "A target workflow supplies the pull request title");

        (string Result, ChangeStatus Status)[] results = [("success", ChangeStatus.Passed), ("neutral", ChangeStatus.Passed),
            ("skipped", ChangeStatus.Skipped), ("failure", ChangeStatus.Failed), ("timed_out", ChangeStatus.Failed),
            ("startup_failure", ChangeStatus.Failed), ("cancelled", ChangeStatus.Cancelled), ("stale", ChangeStatus.Cancelled),
            ("action_required", ChangeStatus.Waiting)];
        // Worst first. A skipped workflow never hides another workflow's result.
        ChangeStatus[] severity = [ChangeStatus.Failed, ChangeStatus.Waiting, ChangeStatus.Cancelled, ChangeStatus.Passed, ChangeStatus.Skipped];
        foreach (string trigger in new[] { "pull_request", "pull_request_target", "push" })
        foreach (var first in results)
        {
            Assert(Group([Item(1, trigger, conclusion: first.Result)]).Single().Status == first.Status, $"{trigger} {first.Result}");
            foreach (var second in results)
            {
                string pair = $"{trigger} {first.Result} then {second.Result}";
                Workflow older = Item(1, trigger, conclusion: first.Result), repeat = Item(2, trigger, conclusion: second.Result);
                var expected = second.Status == ChangeStatus.Skipped ? first.Status : second.Status;
                Assert(Group([older, repeat]).Single().Status == expected, $"The latest real run of a workflow decides: {pair}");
                Assert(Group([repeat, older]).Single().Status == expected, $"Order does not matter: {pair}");

                var other = repeat with { Name = "Lint" };
                var worst = severity.First(x => x == first.Status || x == second.Status);
                Assert(Group([older, other]).Single().Status == worst, $"Different workflows both count: {pair}");
            }
            var again = Group([Item(1, trigger, conclusion: first.Result), Item(2, trigger, status: "in_progress", conclusion: "")]).Single();
            Assert(again is { Status: ChangeStatus.Running, Active: true }, $"A repeat in progress replaces {trigger} {first.Result}");
        }

        // One workflow can run for both the push and its pull request. A later run replaces a cancelled one.
        foreach (var first in results)
        foreach (var second in results)
        {
            var expected = first.Result == "cancelled" && second.Result != "skipped" ? second.Status
                : severity.First(x => x == first.Status || x == second.Status);
            foreach (var (one, two) in new[] { ("push", "pull_request"), ("pull_request", "push") })
                Assert(Group([Item(1, one, conclusion: first.Result), Item(2, two, conclusion: second.Result)]).Single().Status
                    == expected, $"{one} {first.Result} then {two} {second.Result}");
        }
        Assert(Group([Item(1, "push", conclusion: "cancelled"), Item(2, "pull_request", workflow: "Lint")]).Single().Status
            == ChangeStatus.Cancelled, "Another workflow does not replace a cancelled one");

        // The person who started the commit's work owns it, not whoever triggered something later.
        Assert(Group([Item(1, "pull_request"), Item(2, "pull_request", actor: "helper", workflow: "Label")]).Single().Mine,
            "A later trigger by someone else keeps my change mine");
        Assert(!Group([Item(1, "pull_request", actor: "helper"), Item(2, "pull_request", workflow: "Label")]).Single().Mine,
            "Labelling someone else's change does not make it mine");
        Assert(Group([Item(1, "pull_request", actor: "helper"), Item(2, "pull_request", "b")]).Single().Mine,
            "Pushing to someone else's pull request makes it mine");
        Assert(Group([Item(1, "pull_request"), Item(2, "pull_request", "b", actor: "helper")]).Single().Mine,
            "Someone else's push keeps my pull request mine");
        Assert(!Group([Item(1, "pull_request", actor: "helper"), Item(2, "pull_request", "b", actor: "helper"), Item(3, "pull_request", "b", workflow: "Label")])
            .Single().Mine, "Labelling a newer commit of theirs still does not");
    }

    private static async Task Feed()
    {
        var api = new RunsApi();
        var feed = new ActionsFeed(api, TimeProvider.System);
        async Task<ProjectSample> Read(ProjectSample prior)
        {
            var result = (await feed.RefreshAsync(Me, [prior], CancellationToken.None)).Single();
            Assert(result.Fresh, result.Error);
            return result;
        }
        Change[] Changes(ProjectSample s) => Change.Group(s.Project, s.Runs, s.Jobs, Me);

        var first = await Read(ProjectSample.Empty(Replay.Oahu));
        var open = Changes(first).Single();
        Assert(open is { Name: "#7", Title: "Ship it", Mine: true, Status: ChangeStatus.Failed, Active: true },
            "Read titles, numbers and a finished sibling without loading its jobs");
        Assert(first.Jobs.All(j => open.Runs.Contains(j.RunId)), "Every job links to a change");
        Assert(open.Runs.Length == 3 && first.Jobs.All(j => j.RunId != 1), "Only the newest finished run loads jobs");
        int requests = api.Requests;

        api.Closed = true;
        api.Crowded = true;
        var second = await Read(first);
        var kept = Changes(second).Single(c => c.Id == open.Id);
        Assert(kept.Name == "#7", "Remember the number after the pull request closes");
        Assert(kept.Status == ChangeStatus.Failed, "Keep a failed sibling after it leaves the recent page");
        Assert(requests == 9, $"Account, five statuses, recent runs and two job lists, saw {requests}");
        await Retention();
    }

    // Runs that decide a change must outlive the ten-run page, whichever run finishes last.
    private static async Task Retention()
    {
        var api = new PageApi();
        var feed = new ActionsFeed(api, TimeProvider.System);
        var sample = ProjectSample.Empty(Replay.Oahu);
        async Task<Change> Next(string page, params PageRun[] runs)
        {
            api.Runs = runs;
            api.Page = page.Split(',').Select(long.Parse).ToArray();
            sample = (await feed.RefreshAsync(Me, [sample], CancellationToken.None)).Single();
            Assert(sample.Fresh, sample.Error);
            return Change.Group(sample.Project, sample.Runs, sample.Jobs, Me).Single(c => c.Branch == "topic");
        }

        PageRun failed = new(1, "a", "failure"), passed = new(3, "a", "success", Name: "Lint"), other = new(9, "z", "success", "other");
        Assert((await Next("3,1", failed, passed with { Conclusion = null })).Status == ChangeStatus.Failed, "Failed sibling");
        Assert((await Next("9,3", failed, passed, other)).Status == ChangeStatus.Failed, "The last run finishing keeps the failure");
        Assert((await Next("9,3", failed, passed, other)).Status == ChangeStatus.Failed, "Later refreshes keep the failure");

        sample = ProjectSample.Empty(Replay.Oahu);
        PageRun old = new(1, "a", null), current = new(2, "b", "failure");
        Assert((await Next("2,1", old, current)).Status == ChangeStatus.Failed, "The newest commit decides");
        Assert((await Next("9", old, current, other)) is { Status: ChangeStatus.Failed, Active: true },
            "An older active run keeps the newest commit's result");
        old = old with { Conclusion = "success" };
        Assert((await Next("9,1", old, current, other)) is { Status: ChangeStatus.Failed, Active: false },
            "An older run finishing cannot replace the newest result");

        // A rerun can start and finish between checks without appearing in any list.
        var time = new Clock();
        feed = new ActionsFeed(api, time);
        sample = ProjectSample.Empty(Replay.Oahu);
        await Next("3,1", failed, passed);
        Assert((await Next("9,3", failed, passed, other)).Status == ChangeStatus.Failed, "Retained failure");
        var rerun = failed with { Attempt = 2, Conclusion = "success" };
        api.Reads.Clear();
        Assert((await Next("9,3", rerun, passed, other)).Status == ChangeStatus.Failed && api.Reads.Count == 0,
            "Do not reread before the slower check is due");
        time.Now = time.Now.AddMinutes(2);
        Assert((await Next("9,3", rerun, passed, other)).Status == ChangeStatus.Passed && api.Reads.SequenceEqual([1L]),
            "Find a rerun that passed between checks");
        time.Now = time.Now.AddMinutes(2);
        api.Reads.Clear();
        await Next("9,3", rerun, passed, other);
        Assert(api.Reads.Count == 0, "A passed run is not reread");

        sample = ProjectSample.Empty(Replay.Oahu);
        await Next("3,1", failed, passed);
        time.Now = time.Now.AddMinutes(2);
        Assert((await Next("9,3", passed, other)).Status == ChangeStatus.Passed, "A deleted run no longer decides the result");

        // Approving a held run keeps its attempt number.
        foreach (var (result, expected) in new[] { ("success", ChangeStatus.Passed), ("failure", ChangeStatus.Failed) })
        {
            sample = ProjectSample.Empty(Replay.Oahu);
            var held = failed with { Conclusion = "action_required" };
            await Next("3,1", held, passed);
            Assert((await Next("9,3", held, passed, other)).Status == ChangeStatus.Waiting, "Held for approval");
            time.Now = time.Now.AddMinutes(2);
            Assert((await Next("9,3", held with { Conclusion = result }, passed, other)).Status == expected,
                $"An approved run ends in {result}");
        }

        // An optional reread must not discard a complete refresh.
        sample = ProjectSample.Empty(Replay.Oahu);
        await Next("3,1", failed, passed);
        time.Now = time.Now.AddMinutes(2);
        api.RereadError = "GitHub timed out";
        Assert((await Next("9,3", rerun, passed, other)).Status == ChangeStatus.Failed, "A failed reread keeps the last known result");
        time.Now = time.Now.AddMinutes(2);
        api.RereadError = "";
        Assert((await Next("9,3", rerun, passed, other)).Status == ChangeStatus.Passed, "The next check tries again");

        // A rate limit still has to pause polling.
        sample = ProjectSample.Empty(Replay.Oahu);
        await Next("3,1", failed, passed);
        time.Now = time.Now.AddMinutes(2);
        api.RereadError = "Rate limited";
        api.Page = [9, 3];
        api.Runs = [failed, passed, other];
        var limited = (await feed.RefreshAsync(Me, [sample], CancellationToken.None)).Single();
        Assert(limited.Error == "Rate limited", "Report a rate limit during a reread");
        api.RereadError = "";

        // More unsuccessful runs than one check rereads. Every one gets its turn.
        sample = ProjectSample.Empty(Replay.Oahu);
        var many = Enumerable.Range(1, 12).Select(i => failed with { Id = i, Name = $"W{i}" }).ToArray();
        var last = passed with { Id = 20 };
        await Next(string.Join(",", many.Select(r => r.Id).Append(20)), [.. many, last]);
        api.Reads.Clear();
        for (int check = 1; check <= 3; check++)
        {
            time.Now = time.Now.AddMinutes(2);
            await Next("99,20", [.. many, last, other with { Id = 99 }]);
            Assert(api.Reads.Count == 5 * check, "At most five rereads per check");
        }
        Assert(api.Reads.Distinct().Count() == 12, "Rereads rotate through every retained failure");
        feed = new ActionsFeed(api, TimeProvider.System);

        // Only the newest commit is retained, so a long-lived branch cannot grow without bound.
        for (int id = 10; id < 30; id++) await Next($"{id}", new PageRun(id, $"c{id}", "success"));
        Assert(sample.Runs.Length == 1, $"Superseded finished runs are dropped, kept {sample.Runs.Length}");
    }

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed record PageRun(long Id, string Commit, string? Conclusion, string Branch = "topic", string Name = "CI",
        int Attempt = 1)
    {
        public string Status => Conclusion == null ? "in_progress" : "completed";
    }

    private sealed class PageApi : IGitHubApi
    {
        public PageRun[] Runs = [];
        public long[] Page = [];
        public readonly List<long> Reads = [];
        public string RereadError = "";

        public Task<JsonElement> GetAsync(string path, CancellationToken cancellation)
        {
            static Task<JsonElement> Json(object o) => System.Threading.Tasks.Task.FromResult(JsonSerializer.SerializeToElement(o));
            static object Run(PageRun r) => new
            {
                id = r.Id, run_number = 1, run_attempt = r.Attempt, name = r.Name, workflow_id = r.Name.Length, head_branch = r.Branch, status = r.Status,
                conclusion = r.Conclusion, @event = "pull_request", display_title = "Ship it", head_sha = r.Commit,
                actor = new { login = Me }, head_repository = new { full_name = Home }
            };
            if (path == "user") return Json(new { login = Me });
            if (path.Contains("status="))
            {
                var match = Runs.Where(r => path.Contains($"status={r.Status}&")).Select(Run).ToArray();
                return Json(new { total_count = match.Length, workflow_runs = match });
            }
            if (path.EndsWith("runs?per_page=10"))
                return Json(new { workflow_runs = Page.Select(id => Run(Runs.Single(r => r.Id == id))).ToArray() });
            // The run itself, without an attempt, always describes the latest attempt.
            if (long.TryParse(path[(path.LastIndexOf('/') + 1)..], out long id) && path.EndsWith($"/runs/{id}"))
            {
                Reads.Add(id);
                if (RereadError.Length > 0) throw new FeedException(RereadError);
                return Json(Run(Runs.SingleOrDefault(r => r.Id == id) ?? throw new FeedException("Access unavailable") { NotFound = true }));
            }
            var run = Runs.Single(r => path.Contains($"/runs/{r.Id}/"));
            return path.Contains("/jobs?")
                ? Json(new { total_count = 1, jobs = new[] { new { id = run.Id, name = "Build", status = run.Status,
                    conclusion = run.Conclusion, labels = new[] { "xcode-27" }, started_at = "2026-01-01T00:00:00Z" } } })
                : Json(Run(run));
        }
    }

    private sealed class RunsApi : IGitHubApi
    {
        public bool Closed, Crowded;
        public int Requests;

        public Task<JsonElement> GetAsync(string path, CancellationToken cancellation)
        {
            Requests++;
            static Task<JsonElement> Json(object o) => System.Threading.Tasks.Task.FromResult(JsonSerializer.SerializeToElement(o));
            // A pull request opened inside a fork can use this branch as its source.
            static object Pull(int number, string branch, int target) => new
            {
                number, head = new { @ref = branch }, @base = new { repo = new { id = target } }
            };
            object Run(long id, string status, string? conclusion, string branch = "topic") => new
            {
                repository = new { id = 1 },
                id, run_number = 1, run_attempt = 1, name = $"CI {id}", workflow_id = id, head_branch = branch, status, conclusion,
                @event = "pull_request", display_title = "Ship it", head_sha = branch, actor = new { login = Me },
                head_repository = new { full_name = Home },
                pull_requests = Closed ? [] : new[]
                {
                    Pull(9, "elsewhere", 1), Pull(8, "topic", 2), Pull(7, "topic", 1)
                }
            };
            if (path == "user") return Json(new { login = Me });
            if (path.Contains("/jobs?"))
                return Json(new { total_count = 1, jobs = new[] { new { id = 1, name = "Build",
                    status = path.Contains("/2/") ? "completed" : "in_progress", conclusion = path.Contains("/2/") ? "success" : null,
                    labels = new[] { "xcode-27" }, started_at = "2026-01-01T00:00:00Z" } } });
            var active = Run(3, "in_progress", null);
            if (path.Contains("status=in_progress")) return Json(new { total_count = 1, workflow_runs = new[] { active } });
            if (path.Contains("status=")) return Json(new { total_count = 0, workflow_runs = Array.Empty<int>() });
            return Json(new { workflow_runs = Crowded ? [active] : new[] { active, Run(2, "completed", "success"), Run(1, "completed", "failure") } });
        }
    }
}
