using System.Text.Json;
using QueueCanary.App;
using QueueCanary.Core;
using QueueCanary.GitHub;

internal static class ActionsFixtures
{
    public static async Task Run()
    {
        static void Assert(bool ok, string message)
        {
            if (!ok) throw new InvalidOperationException(message);
        }

        var api = new FixtureApi();
        var time = new Clock();
        var feed = new ActionsFeed(api, time);
        async Task<ProjectSample> Read(ProjectSample prior) =>
            (await feed.RefreshAsync(Replay.Owner, [prior], CancellationToken.None)).Single();
        var first = await Read(ProjectSample.Empty(Replay.Oahu));
        Assert(first.Fresh && first.Jobs.Length == 101, "Read both job pages");
        Assert(first.Waiting.Single().Run.Id == 42, "Run without jobs is separate");
        foreach (var state in new[] { JobStatus.Waiting, JobStatus.Pending, JobStatus.Requested, JobStatus.Other })
            Assert(first.Jobs.Count(j => j.Status == state) == 1, $"Separate {state} from queued");
        var queued = first.Jobs.Single(j => j.Status == JobStatus.Queued);
        Assert(queued.Attempt == 4 && queued.Url.EndsWith("/actions/runs/70000000000/job/80000000101"), "64-bit link");
        Assert(queued.Since == time.Second, "Use observation time, not the queued started_at");
        Assert(Usage.ForOwner(first.Jobs, Replay.Owner) == new Usage(1, 1, 1, 1), "Exclude self-hosted and unknown");
        time.Second += 35;
        var next = await Read(first);
        Assert(next.Jobs.Single(j => j.Id == queued.Id).Since == queued.Since, "Continuous queue age");
        api.Truncate = true;
        var failed = await Read(next);
        Assert(!failed.Fresh && failed.Observed == next.Observed && failed.Jobs == next.Jobs, "Retain entire last sample");
        api.Truncate = false;
        time.Second += 35;
        var recovered = await Read(failed);
        Assert(recovered.Jobs.Single(j => j.Id == queued.Id).Since == time.Second, "Reset wait after gap");
        api.Finished = true;
        var done = await Read(recovered);
        Assert(done.Fresh && done.Jobs.All(j => j.Status == JobStatus.Completed), "Final fetch after disappearance");
        api.WrongAccount = true;
        var mismatch = await Read(done);
        Assert(!mismatch.Fresh && mismatch.Error.Contains(Replay.Owner), "Detect gh account change");
        api = new FixtureApi();
        var profiles = ProfileStore.InMemory();
        var account = new GitHubAccount(8496021, Replay.Owner);
        profiles.Save(profiles.Load(account)! with { Watched = [Replay.Oahu.Id, Replay.Google.Id] });
        var session = new MonitorSession(profiles, source: api);
        async Task Settled()
        {
            for (int i = 0; i < 200 && (session.Connection.Current.Refreshing || session.Coverage.Current.Scanning); i++)
                await Task.Delay(10);
            await session.PendingCatchUp;
            Assert(!session.Connection.Current.Refreshing && !session.Coverage.Current.Scanning, "Settled");
        }
        session.SetLive(true);
        await Settled();
        Assert(session.Projects.Items.Count(p => p.Watched) == 2, "Watchlist restored");
        session.ToggleProject(Replay.Google.Id);
        await Settled();
        Assert(profiles.Load(account)!.Watched.SequenceEqual([Replay.Oahu.Id]), "Watchlist saved");
        session.ToggleProject(Replay.Oahu.Id);
        Assert(session.Projects.Items.Count(p => p.Watched) == 1, "Keep last repository");
        session.Navigate(Replay.Oahu.Id);
        var selected = session.Destination.Current;
        session.Suspend();
        api.TimeoutUser = true;
        session.Resume();
        await Settled();
        Assert(session.Connection.Current.Issue == "GitHub timed out" && session.Jobs.Items.Count == 101 &&
            session.Jobs.Items.All(j => j.Frozen > 0) && !session.Connection.Current.PersonalAvailable &&
            session.Destination.Current == selected, "Temporary user lookup failure on wake preserves stale selection");
        api.TimeoutUser = false;
        session.Refresh(true);
        await Settled();
        Assert(session.Connection.Current.Issue == "" && session.Jobs.Items.All(j => j.Frozen == 0),
            "A successful identity check and refresh thaw the snapshot");
        api.TimeoutUser = true;
        session.ToggleProject(Replay.Google.Id);
        await Settled();
        Assert(session.Projects.Items.Count(p => p.Watched) == 2 && session.Jobs.Items.Count == 101 &&
            session.Jobs.Items.All(j => j.Frozen > 0) && session.Destination.Current == selected &&
            session.Connection.Current.Issue == "GitHub timed out", "Watchlist edits retain verified jobs while offline");
        api.TimeoutUser = false;
        session.ToggleProject(Replay.Google.Id);
        await Settled();
        session.Refresh(true);
        await Settled();
        Assert(session.Connection.Current is { Issue: "", NextRetry: 0 }, "Recover before testing a normal wake");
        var h = session.Health.Current;
        var tick = session.Sample.Current.Tick;
        session.Pulse(false);
        Assert(session.Sample.Current.Tick == tick, "No clock updates while hidden");
        session.Suspend();
        session.Refresh(true);
        Assert(!session.Connection.Current.Refreshing, "Sleep halts requests");
        api.Truncate = true;
        session.Resume();
        await Settled();
        Assert(session.Health.Current.Requests > h.Requests && session.Connection.Current.Issue != "" &&
            session.Jobs.Items.Count == 101, "Wake without a pause refreshes and retains stale jobs on failure");
        api.Truncate = false;
        session.Refresh(true);
        await Settled();
        Assert(session.Connection.Current.Issue == "" && session.Health.Current.Gaps > h.Gaps, "Retry after wake");
        api.Finished = true;
        session.Refresh(true);
        await Settled();
        Assert(session.Health.Current.SkippedStarts == 1 && session.Health.Current.Requests > h.Requests, "Track skipped starts");
        session.Stop();
        Console.WriteLine("PASS watchlist persistence, hidden clock, sleep, retry, gaps and session counters");
        Console.WriteLine("PASS Actions pagination, classification, attempt links, workflow waits, failed pages and final reconciliation");
    }

    private sealed class Clock : TimeProvider
    {
        public int Second = 1_790_000_000;
        public override DateTimeOffset GetUtcNow() => DateTimeOffset.FromUnixTimeSeconds(Second);
    }

    private sealed class FixtureApi : IGitHubApi
    {
        public bool Finished, Truncate, WrongAccount, TimeoutUser;

        public Task<JsonElement> GetAsync(string path, CancellationToken cancellation)
        {
            static Task<JsonElement> Json(object o) => Task.FromResult(JsonSerializer.SerializeToElement(o));
            object Run(long id) => new { id, run_number = 99, run_attempt = 4, name = "CI", head_branch = "main",
                status = Finished ? "completed" : "queued" };
            if (path == "rate_limit")
                return Json(new { resources = new { core = new { remaining = 4000, limit = 5000, reset = 0 } } });
            if (path.StartsWith("user/repos")) return Json(Array.Empty<int>());
            if (path == "user" && TimeoutUser) throw new FeedException("GitHub timed out");
            if (path == "user") return Json(new { id = WrongAccount ? 42 : 8496021, login = WrongAccount ? "another" : Replay.Owner });
            if (path.Contains("/jobs?"))
            {
                bool second = path.EndsWith("page=2");
                if (path.Contains("/42/")) return Json(new { total_count = 0, jobs = Array.Empty<int>() });
                if (Truncate && second) return Json(new { total_count = 101, jobs = Array.Empty<int>() });
                var jobs = Enumerable.Range(second ? 101 : 1, second ? 1 : 100).Select(i => new
                {
                    id = 80_000_000_000L + i, name = $"Job {i}",
                    status = Finished ? "completed" : i switch
                    {
                        <= 3 => "in_progress", 4 => "waiting", 5 => "pending", 6 => "requested",
                        7 => "future_status", 101 => "queued", _ => "completed"
                    },
                    labels = i == 1 ? new[] { "self-hosted", "macOS", "xcode-27" } :
                        i == 2 ? ["macos-large"] : ["xcode-27"],
                    started_at = "2026-01-01T00:00:00Z", completed_at = "2026-01-01T00:01:00Z"
                });
                return Json(new { total_count = 101, jobs });
            }
            if (path.EndsWith("/attempts/4")) return Json(Run(path.Contains("/42/") ? 42 : 70_000_000_000L));
            object[] runs = !Finished && (path.Contains("status=queued") || path.Contains("status=in_progress"))
                ? [Run(70_000_000_000L), Run(42)] : [];
            return Json(new { total_count = runs.Length, workflow_runs = runs });
        }
    }
}
