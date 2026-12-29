using System.Text.Json;
using QueueCanary.App;
using QueueCanary.Core;
using QueueCanary.GitHub;

internal static class OwnerFixtures
{
    public static async Task Run()
    {
        static void Check(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }

        var api = new Api();
        var discovery = new OwnerDiscovery(api, TimeProvider.System);
        var watched = Replay.Projects.Where(p => p.Watched);
        var personal = await discovery.ListAsync(Replay.Owner, Replay.Owner, watched, default);
        Check(personal.Length == 100 && personal.All(r => !r.Watched), "Both pages, no overlap with watchlist");
        Check(personal.Any(r => r.Id == "private-project"), "Private owned repository");
        var external = await discovery.ListAsync(Replay.Owner, Replay.Plugin.Owner, watched, default);
        Check(external.Single().Id == "public-project", "Public contributor scope only");
        var initial = ProjectSample.Empty(personal[0]);
        var active = (await discovery.ReadBatchAsync([initial], default)).Single();
        Check(active.Fresh && active.Jobs.Length == 2, "Active jobs only in background");
        var data = new[] { active, new ProjectSample(Replay.Oahu, 10, Replay.At(0).Where(j => j.Project == Replay.Oahu).ToArray(), [], []),
            new ProjectSample(Replay.Plugin, 10, Replay.At(45).Where(j => j.Project == Replay.Plugin).ToArray(), [], []) };
        var owner = MonitorSession.Summarize(Replay.Owner, data, 2, 5);
        Check(owner is { Checked: 2, Total: 2, Macs: 4, Hosted: 7, MacLimit: 2, HostedLimit: 5 },
            "Other Mac contributes once, self-hosted and external excluded, overages visible");
        var other = MonitorSession.Summarize(Replay.Plugin.Owner, data, 0, 0);
        Check(other is { Macs: 1, MacLimit: 0, HostedLimit: 0 }, "Unknown contributor references");
        api.Fail = true;
        data[0] = (await discovery.ReadBatchAsync([active], default)).Single();
        var partial = MonitorSession.Summarize(Replay.Owner, data, 8, 20);
        Check(data[0].Jobs == active.Jobs && partial is { Checked: 1, Total: 2, Macs: 3 },
            "Failure retains rows, marks partial and excludes stale usage");
        Check((await discovery.BudgetAsync(default)).Low, "Reserve API budget");
        Check(new ReferenceLimits(8, 20, 6).Valid && !new ReferenceLimits(21, 20).Valid &&
            !new ReferenceLimits(0, 20).Valid && !new ReferenceLimits(8, 20, 5, 4).Valid,
            "Reference limit validation");
        Check(new MonitorSession(new(8, 30)).Coverage.Current.Personal is { MacLimit: 8, HostedLimit: 30 },
            "Reload custom settings");
        Console.WriteLine("PASS owner pagination, private scope, unwatched Mac, partial results, quota and limits");
    }

    private sealed class Api : IGitHubApi
    {
        public bool Fail;
        public Task<JsonElement> GetAsync(string path, CancellationToken cancellation)
        {
            static Task<JsonElement> Json(object item) => Task.FromResult(JsonSerializer.SerializeToElement(item));
            static object Repo(string owner, string name, bool restricted = false) =>
                new { owner = new { login = owner }, name, @private = restricted };
            if (path == "user") return Json(new { login = Replay.Owner });
            if (path == "rate_limit") return Json(new { resources = new { core = new { remaining = 99, limit = 5000, reset = 100 } } });
            if (path.StartsWith("user/repos?"))
            {
                if (path.EndsWith("page=2")) return Json(new[] { Repo(Replay.Owner, "private-project", true) });
                return Json(Enumerable.Range(0, 100).Select(i => Repo(Replay.Owner, i == 0 ? "OAHU" : $"repo-{i}")));
            }
            if (path.StartsWith("users/"))
                return Json(new[] { Repo(Replay.Plugin.Owner, "public-project"), Repo(Replay.Plugin.Owner, "hidden", true),
                    Repo(Replay.Plugin.Owner, "Plugin.Firebase"), Repo("unrelated", "fork") });
            if (Fail) throw new FeedException("Access unavailable");
            if (path.Contains("/jobs?"))
                return Json(new { total_count = 3, jobs = new[] {
                    new { id = 1, status = "in_progress", labels = new[] { "xcode-27" } },
                    new { id = 2, status = "in_progress", labels = new[] { "self-hosted", "macOS" } },
                    new { id = 3, status = "completed", labels = new[] { "ubuntu-latest" } } } });
            if (path.Contains("status=in_progress"))
                return Json(new { total_count = 1, workflow_runs = new[] {
                    new { id = 701, run_attempt = 1, run_number = 4, status = "in_progress" } } });
            if (path.Contains("status=queued")) return Json(new { total_count = 0, workflow_runs = Array.Empty<object>() });
            throw new InvalidOperationException(path);
        }
    }
}
