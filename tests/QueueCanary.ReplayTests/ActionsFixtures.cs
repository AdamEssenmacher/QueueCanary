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
        Console.WriteLine("PASS Actions pagination, classification, attempt links, workflow waits, failed pages and final reconciliation");
    }

    private sealed class Clock : TimeProvider
    {
        public int Second = 1_790_000_000;
        public override DateTimeOffset GetUtcNow() => DateTimeOffset.FromUnixTimeSeconds(Second);
    }

    private sealed class FixtureApi : IGitHubApi
    {
        public bool Finished, Truncate, WrongAccount;

        public Task<JsonElement> GetAsync(string path, CancellationToken cancellation)
        {
            static Task<JsonElement> Json(object o) => Task.FromResult(JsonSerializer.SerializeToElement(o));
            object Run(long id) => new { id, run_number = 99, run_attempt = 4, name = "CI", head_branch = "main",
                status = Finished ? "completed" : "queued" };
            if (path == "user") return Json(new { login = WrongAccount ? "another" : Replay.Owner });
            if (path.Contains("/jobs?"))
            {
                bool second = path.EndsWith("page=2");
                if (path.Contains("/42/")) return Json(new { total_count = 0, jobs = Array.Empty<int>() });
                if (Truncate && second) return Json(new { total_count = 101, jobs = Array.Empty<int>() });
                var jobs = Enumerable.Range(second ? 101 : 1, second ? 1 : 100).Select(i => new
                {
                    id = 80_000_000_000L + i, name = $"Job {i}",
                    status = Finished || i is > 3 and < 101 ? "completed" : i == 101 ? "queued" : "in_progress",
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
