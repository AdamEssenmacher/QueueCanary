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
        await Feed();
        Console.WriteLine("PASS change grouping, ownership, superseded commits, reruns and closed pull requests");
    }

    private static void Assert(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException(message);
    }

    private static Workflow Item(long id, string trigger, string commit = "a", string branch = "topic",
        string status = "completed", string conclusion = "success", string source = Home, string actor = Me,
        int number = 0, int attempt = 1, string title = "Title") =>
        new(id, attempt, (int)id, "CI", branch, status, conclusion)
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
        Expect(ChangeStatus.Failed, "One failed workflow fails the change", [Item(1, "push", conclusion: "failure"), Item(2, "push")]);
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
    }

    private sealed class RunsApi : IGitHubApi
    {
        public bool Closed, Crowded;
        public int Requests;

        public Task<JsonElement> GetAsync(string path, CancellationToken cancellation)
        {
            Requests++;
            static Task<JsonElement> Json(object o) => System.Threading.Tasks.Task.FromResult(JsonSerializer.SerializeToElement(o));
            object Run(long id, string status, string? conclusion, string branch = "topic") => new
            {
                id, run_number = 1, run_attempt = 1, name = "CI", head_branch = branch, status, conclusion,
                @event = "pull_request", display_title = "Ship it", head_sha = branch, actor = new { login = Me },
                head_repository = new { full_name = Home },
                pull_requests = Closed ? [] : new[]
                {
                    new { number = 9, head = new { @ref = "elsewhere" } }, new { number = 7, head = new { @ref = "topic" } }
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
