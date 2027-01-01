using System.Text.Json;
using QueueCanary.App;
using QueueCanary.Core;
using QueueCanary.GitHub;

internal static partial class ProfileFixtures
{
    private static async Task QueueTimes()
    {
        var clock = new MemoryClock();
        var api = new OneJobApi();
        var feed = new ActionsFeed(api, clock);
        int start = clock.Seconds;
        async Task<Job> Read(ProjectSample prior, string status, int? started = null)
        {
            (api.Status, api.Started) = (status, started);
            last = await feed.Fetch(prior, CancellationToken.None);
            return last.Jobs.Single();
        }

        api.Created = start - 400;
        var job = await Read(ProjectSample.Empty(Replay.Oahu), "queued");
        Check(job.Since == start - 400 && job.QueuedAt == start - 400, "The first check already knows how long a job has queued");
        clock.Advance(3600);
        job = await Read(last!, "queued");
        Check(job.Since == start - 400, "Slow checks and sleep do not restart the clock");
        job = await Read(last!, "in_progress", start + 3000);
        Check(job.Since == start + 3000 && RunnerWait.From(job) is { Kind: RunnerWait.Mac, Seconds: 3400 }, "Measure the whole wait");
        job = await Read(last!, "completed", start + 3000);
        Check(RunnerWait.From(job)!.Seconds == 3400, "A finished job keeps its wait");

        // An approval holds this one for an hour. Only the time after release is a wait for a runner.
        start = clock.Seconds;
        api.Created = start;
        job = await Read(ProjectSample.Empty(Replay.Oahu), "waiting");
        Check(job.QueuedAt == null && job.Since == start, "A held job is not waiting for a runner");
        clock.Advance(3600);
        job = await Read(last!, "queued");
        Check(job.Since == start + 3600, "Its wait starts once it is released");
        clock.Advance(60);
        job = await Read(last!, "in_progress", start + 3630);
        Check(RunnerWait.From(job)!.Seconds == 30, "Leave the approval out of its wait");
        await Read(ProjectSample.Empty(Replay.Oahu), "pending");
        job = await Read(last!, "in_progress", start + 3630);
        Check(RunnerWait.From(job) == null, "Record nothing when the release was missed");

        // GitHub's times would call a job that sat ten hours awaiting approval a ten-hour wait.
        api.Created = clock.Seconds - 36000;
        job = await Read(ProjectSample.Empty(Replay.Oahu), "in_progress", clock.Seconds - 60);
        Check(RunnerWait.From(job) == null, "Record nothing for a job first seen running after a break");
        await Read(ProjectSample.Empty(Replay.Oahu) with { Started = clock.Seconds - 38, Observed = clock.Seconds - 30, Error = "" }, "in_progress", clock.Seconds - 60);
        Check(RunnerWait.From(last!.Jobs.Single()) == null, "Nor for one the last check should have seen");
        api.Created = clock.Seconds - 34;
        await Read(ProjectSample.Empty(Replay.Oahu) with { Started = clock.Seconds - 38, Observed = clock.Seconds - 30, Error = "" }, "in_progress", clock.Seconds - 25);
        Check(RunnerWait.From(last!.Jobs.Single())!.Seconds == 9, "A job created during the last check may have missed its lists");
        int began = clock.Seconds;
        api.OnRead = () => clock.Advance(1);
        await Read(ProjectSample.Empty(Replay.Oahu), "queued");
        api.OnRead = null;
        Check(last!.Started == began && last.Observed > began, "Remember when a check began");
        api.Created = clock.Seconds - 20;
        await Read(ProjectSample.Empty(Replay.Oahu) with { Started = clock.Seconds - 38, Observed = clock.Seconds - 30, Error = "" }, "in_progress", clock.Seconds - 15);
        Check(RunnerWait.From(last!.Jobs.Single())!.Seconds == 5, "A quick start between two checks counts");

        // GitHub also gives a start time to jobs that never got a runner.
        foreach (int? none in new int?[] { 0, null })
            foreach (string result in new[] { "failure", "cancelled", "skipped" })
            {
                api.Created = clock.Seconds;
                await Read(ProjectSample.Empty(Replay.Oahu), "queued");
                (api.Runner, api.Result) = (none, result);
                job = await Read(last!, "completed", api.Created);
                Check(RunnerWait.From(job) == null && job.Since == api.Created, "A job that never got a runner has no wait");
                api.Runner = 7;
            }
        await Read(ProjectSample.Empty(Replay.Oahu), "queued");
        api.Result = "cancelled";
        job = await Read(last!, "completed", api.Created + 20);
        Check(RunnerWait.From(job)!.Seconds == 20, "Cancelling a job after it started keeps its wait");
        Console.WriteLine("PASS queue times from GitHub, across slow checks, sleep and approvals");
    }

    private static ProjectSample? last;

    private sealed class OneJobApi : IGitHubApi
    {
        public string Status = "", Result = "success";
        public int? Runner = 7;
        public int Created;
        public int? Started;
        public Action? OnRead;
        public Task<JsonElement> GetAsync(string path, CancellationToken token)
        {
            OnRead?.Invoke();
            static Task<JsonElement> Json(object value) => Task.FromResult(JsonSerializer.SerializeToElement(value));
            static string? Time(int? at) => at is int t ? DateTimeOffset.FromUnixTimeSeconds(t).ToString("yyyy-MM-ddTHH:mm:ssZ") : null;
            bool done = Status == "completed";
            if (path.Contains("status=") && done) return Json(new { total_count = 0, workflow_runs = Array.Empty<object>() });
            if (!path.Contains("/jobs?"))
                return Json(new { total_count = 1, workflow_runs = new[] { new { id = 1, run_attempt = 1, run_number = 1,
                    status = done ? "completed" : "in_progress", conclusion = done ? "success" : null } } });
            return Json(new { total_count = 1, jobs = new[] { new { id = 5, name = "Job", status = Status, conclusion = done ? Result : null,
                labels = new[] { "xcode-27" }, created_at = Time(Created), started_at = Time(Started), runner_id = Runner } } });
        }
    }

    // Each reread delays a watched refresh, so a run the list just confirmed needs none.
    private static Task ListedRuns() => WithDatabase(async path =>
    {
        var clock = new MemoryClock();
        int start = clock.Seconds;
        var api = new MemoryApi(clock) { Listed = true };
        var settings = ProfileStore.InMemory();
        var session = new MonitorSession(settings, key => new UsageStore(path, key), source: api, timeProvider: clock);
        long[] older = [.. Enumerable.Range(1, 12)], recent = [21, 22, 23];
        api.Runs = [.. older.Select(id => new ApiRun(id, $"b{id}", id % 2 == 0 ? "failure" : "cancelled", Updated: start - 7200)),
            .. recent.Select(id => new ApiRun(id, $"b{id}", "failure", Updated: start - 60)), new(30, "main", null)];
        api.Hidden.UnionWith([.. older, .. recent]);
        int Reads(long[] ids) => ids.Sum(api.Reads);
        async Task Refresh(int after) { clock.Advance(after); session.Refresh(true); await QuietSession(session); }
        string? Status(string branch) => session.Changes.Items.SingleOrDefault(c => c.Branch == branch)?.Status;

        session.SetLive(true);
        await QuietSession(session);
        Check(Status("b2") == "Failed" && Status("b21") == "Failed", "List the missed failures");
        for (int i = 0; i < 6; i++) await Refresh(30);
        Check(Reads(older) + Reads(recent) == 0, "Do not reread what the list just confirmed");
        for (int i = 0; i < 4; i++) await Refresh(150);
        Check(Reads(older) == 0 && recent.All(id => api.Reads(id) == 1), "Recent failures are reread after ten minutes, older ones are not");

        // Reruns nobody watched. The next list finds the one that failed again, and no longer confirms the deleted run.
        api.Runs = api.Runs.Select(r => r.Id == 2 ? r with { Attempt = 2, Conclusion = "success", Updated = clock.Seconds } : r).ToArray();
        api.Deleted.Add(4);
        int lists = api.Lists;
        await Refresh(3601 - (clock.Seconds - start));
        Check(api.Lists > lists && Status("b2") == "Passed", "The hourly list finds a rerun");
        int reads = Reads(older);
        Check(reads <= 5, "At most one round of rereads comes before the hourly list");
        for (int i = 0; i < 4; i++) await Refresh(30);
        Check(Status("b4") == null && Reads(older) - reads <= 1, "Reread only what the list did not confirm");

        // Without a list, they still get their turn.
        api.ListFailure = "GitHub timed out";
        reads = Reads(older);
        await Refresh(3601);
        for (int i = 0; i < 3; i++) await Refresh(30);
        Check(Reads(older) - reads >= 10, "Older failures are reread hourly when the list fails");
        session.Stop();
        Console.WriteLine("PASS listing missed runs spares watched refreshes from rereading them");
    });

    // A limit found by anyone stops a list that is already running.
    private static async Task LimitedLists()
    {
        foreach (string source in new[] { "watched", "background", "own" })
            await WithDatabase(async path =>
            {
                var clock = new MemoryClock();
                var api = new MemoryApi(clock) { Listed = true };
                var settings = ProfileStore.InMemory();
                settings.Save(settings.Load(Original)! with { Watched = ["oahu", "AdamE.Firestore.Peerless"] });
                var session = new MonitorSession(settings, key => new UsageStore(path, key), source: api, timeProvider: clock);
                api.Runs = [new(1, "missed", "failure", Updated: clock.Seconds - 60), new(2, "main", null)];
                api.Hidden.Add(1);
                string[] repositories = source == "own" ? ["/oahu/"] : ["/oahu/", "/AdamE.Firestore.Peerless/"];
                var held = new TaskCompletionSource();
                var asked = new System.Collections.Concurrent.ConcurrentDictionary<string, bool>();
                int searches = 0;
                api.Hold = p =>
                {
                    if (!p.Contains("created=")) return null;
                    Interlocked.Increment(ref searches);
                    if (source == "own" && p.Contains("Peerless")) return Fail();
                    return repositories.FirstOrDefault(p.Contains) is { } r && asked.TryAdd(r, true) ? held.Task : null;
                    // Hit the limit only once the other repository's search is waiting.
                    async Task Fail()
                    {
                        while (asked.IsEmpty) await Task.Delay(5);
                        _ = Task.Delay(100).ContinueWith(_ => held.TrySetResult());
                        throw new FeedException("Rate limited");
                    }
                };
                session.SetLive(true);
                for (int i = 0; i < 1000 && asked.Count < repositories.Length; i++) await Task.Delay(10);
                Check(asked.Count == repositories.Length, "The lists are running");
                if (source != "own")
                {
                    for (int i = 0; i < 1000 && (session.Connection.Current.Refreshing || session.Coverage.Current.Scanning); i++) await Task.Delay(10);
                    int before = searches;
                    if (source == "watched") api.WatchedFailure = "Rate limited"; else api.InventoryFailure = "Rate limited";
                    clock.Advance(30);
                    if (source == "watched") session.Refresh(true); else session.ScanOwners();
                    for (int i = 0; i < 1000 && (session.Connection.Current.Refreshing || session.Coverage.Current.Scanning); i++) await Task.Delay(10);
                    held.SetResult();
                    await QuietSession(session);
                    Check(searches == before, $"A {source} limit stops the lists already running");
                }
                else
                {
                    await QuietSession(session);
                    Check(searches == 2, "One repository's limit stops the other's list");
                }
                Check(session.Changes.Items.All(c => c.Branch != "missed"), "An interrupted list adds nothing");

                (api.Hold, api.WatchedFailure, api.InventoryFailure) = (null, null, null);
                clock.Advance(source == "own" ? 601 : 301);
                session.Refresh(true);
                await QuietSession(session);
                Check(session.Changes.Items.Any(c => c.Branch == "missed"), "List again after the pause");
                session.Stop();
            });
        Console.WriteLine("PASS a rate limit stops missed-run lists that are already running");
    }

    private static Task MissedRuns() => WithDatabase(async path =>
    {
        var clock = new MemoryClock();
        int start = clock.Seconds;
        var api = new MemoryApi(clock) { Listed = true };
        var settings = ProfileStore.InMemory();
        var watched = settings.Load(Original)!;
        settings.Save(watched with { Watched = ["oahu", "AdamE.Firestore.Peerless"] });
        var store = new FlakyStore(new UsageStore(path, watched.HistoryKey));
        async Task<MonitorSession> Open()
        {
            var opened = new MonitorSession(settings, key => key == watched.HistoryKey ? store : new UsageStore(path, key), source: api, timeProvider: clock);
            opened.SetLive(true);
            await QuietSession(opened);
            return opened;
        }
        async Task Refresh(MonitorSession s) { s.Refresh(true); await QuietSession(s); }
        SavedRun? Saved(long id) => store.Load(clock.Seconds).Runs.SingleOrDefault(r => r.Run.Id == id);
        static ChangeRow? Row(MonitorSession s, string branch) => s.Changes.Items.SingleOrDefault(c => c.Branch == branch);

        // The first launch reads the past week. Nothing in it is news.
        api.Runs = [new(1, "old", "failure", Updated: start - 3 * Day), new(2, "recent", "failure", Updated: start - 3600),
            new(3, "fine", "success", Updated: start - 3600), new(4, "main", null)];
        api.Hidden.UnionWith([1, 2, 3]);
        var session = await Open();
        Check(Saved(1)?.Jobs.Length == 1 && Saved(2)?.Jobs.Length == 1 && Saved(3) is { Jobs.Length: 0 },
            "Save the past week, with jobs for failures only");
        Check(Row(session, "recent") is { Status: "Failed" } && Row(session, "fine") is { Status: "Passed" } && Row(session, "old") == null,
            "Show the last day of it");
        Check(!session.IsUnseenFailure(1) && !session.IsUnseenFailure(2), "Failures from before monitoring began are not news");
        Check(session.Coverage.Current.Personal.Macs == 1, "Missed runs never change capacity");
        Check(store.Read(Original.Login, true, 0, clock.Seconds).Waits.Length == 0, "Missed runs may have been held, so they add no waits");
        int lists = api.Lists, reads = api.JobReads;
        clock.Advance(30);
        await Refresh(session);
        Check(api.Lists == lists && api.JobReads - reads == 1, "List once, and load each failure's jobs once");

        // Work finishes while the app is closed.
        session.Stop();
        clock.Advance(7200);
        api.Runs = [.. api.Runs, new(5, "closed", "failure", Updated: clock.Seconds - 3600), new(6, "closed-ok", "success", Updated: clock.Seconds - 3600)];
        // This one waited eight days for approval. The others are too old to matter.
        api.Runs = [.. api.Runs, new(9, "approved", "timed_out", Updated: clock.Seconds - 3600, Created: clock.Seconds - 8 * Day),
            new(10, "stale", "failure", Updated: clock.Seconds - 8 * Day, Created: clock.Seconds - 9 * Day)];
        api.Hidden.UnionWith([5, 6, 9, 10]);
        session = await Open();
        Check(Row(session, "closed") is { Status: "Failed" } && session.Jobs.Items.Any(j => j.Name == "Job 5") &&
            Row(session, "closed-ok") is { Status: "Passed" }, "Find what finished while the app was closed");
        Check(Row(session, "approved") is { Status: "Failed" } && session.IsUnseenFailure(9) && Saved(9)?.Jobs.Length == 1 && Saved(10) == null,
            "Find a new failure in a run created over a week ago");
        Check(session.IsUnseenFailure(5) && !session.IsUnseenFailure(2) && !session.IsUnseenFailure(6), "Only the new failure is news");
        session.MarkAlert(AlertKind.Failure, 5, seen: true);
        await QuietSession(session);
        Check(!session.IsUnseenFailure(5), "Seeing it settles it");

        // Its rerun fails too, and finishes between hourly checks.
        api.Runs = api.Runs.Select(r => r.Id == 5 ? r with { Attempt = 2, Updated = clock.Seconds + 60 } : r).ToArray();
        lists = api.Lists;
        clock.Advance(3601);
        await Refresh(session);
        Check(api.Lists > lists && Saved(5) is { Run.Attempt: 2, Jobs.Length: 1 } && session.IsUnseenFailure(5), "A rerun that fails again is news again");

        // Waking checks again, unless it only just did.
        lists = api.Lists;
        session.Suspend(); clock.Advance(60); session.Resume();
        await QuietSession(session);
        Check(api.Lists == lists, "A short sleep reuses the last list");
        session.Suspend(); clock.Advance(900);
        api.Runs = [.. api.Runs, new(7, "asleep", "failure", Updated: clock.Seconds - 300)];
        api.Hidden.Add(7);
        session.Resume();
        await QuietSession(session);
        Check(api.Lists > lists && Row(session, "asleep") is { Status: "Failed" } && session.IsUnseenFailure(7), "Find what finished during sleep");

        // A list that fails after waking still waits ten minutes.
        session.Suspend(); clock.Advance(900);
        api.ListFailure = "GitHub timed out";
        lists = api.Lists;
        session.Resume();
        await QuietSession(session);
        int tried = api.Lists;
        for (int i = 0; i < 3; i++) { clock.Advance(30); await Refresh(session); }
        Check(tried > lists && api.Lists == tried, "Do not repeat a failed list on every refresh after waking");
        api.ListFailure = null;
        clock.Advance(600);
        await Refresh(session);
        Check(api.Lists > tried, "Retry it after ten minutes");

        // GitHub deletes a run while its jobs are still loading.
        session.Suspend(); clock.Advance(900);
        api.Runs = [.. api.Runs, new(8, "vanished", "failure", Updated: clock.Seconds - 60)];
        api.Hidden.Add(8);
        var held = new TaskCompletionSource();
        var asked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        api.Hold = p => { if (!p.Contains("/runs/8/") || !p.Contains("/jobs?")) return null; asked.TrySetResult(); return held.Task; };
        session.Resume();
        await asked.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Check(Row(session, "vanished") != null, "It appears before its jobs load");
        api.Deleted.Add(8);
        clock.Advance(601);
        session.Refresh(true);
        await Settled(session);
        Check(Row(session, "vanished") == null, "The ten-minute reread finds it deleted");
        api.Hold = null;
        held.SetResult();
        await QuietSession(session);
        Check(Row(session, "vanished") == null && Saved(8) == null, "Late jobs do not bring it back");

        // Many failures at once load a few at a time, newest first.
        session.Suspend(); clock.Advance(900);
        api.Runs = [.. api.Runs, .. Enumerable.Range(20, 12).Select(n => new ApiRun(n, $"burst{n}", "failure", Updated: clock.Seconds - 100 + n))];
        api.Hidden.UnionWith(Enumerable.Range(20, 12).Select(n => (long)n));
        session.Resume();
        await QuietSession(session);
        int[] Loaded() => Enumerable.Range(20, 12).Where(n => Saved(n)?.Jobs.Length == 1).ToArray();
        Check(Loaded().SequenceEqual([27, 28, 29, 30, 31]) && session.Changes.Items.Count(c => c.Branch.StartsWith("burst")) == 12,
            "Show every missed failure at once and load five of their job lists");
        // GitHub limits the next refresh, so the rest wait for the pause to end.
        api.WatchedFailure = "Rate limited";
        reads = api.JobReads;
        clock.Advance(30);
        await Refresh(session);
        Check(api.JobReads == reads && Loaded().Length == 5, "Ask for nothing during a rate limit");
        api.WatchedFailure = "GitHub timed out";
        clock.Advance(301);
        await Refresh(session);
        Check(api.JobReads == reads, "Nor for a repository that could not be refreshed");
        api.WatchedFailure = null;
        api.OtherFailure = "Rate limited";
        clock.Advance(30);
        await Refresh(session);
        Check(session.Projects.Items.Any(p => p.Key == "oahu" && !p.Stale) && api.JobReads - reads == 1, "The limit covers repositories that did refresh");
        api.OtherFailure = null;
        clock.Advance(271);
        for (int i = 0; i < 2; i++) { clock.Advance(30); await Refresh(session); }
        Check(Loaded().Length == 12, "The rest follow");

        // A workflow that cannot start fails without any jobs.
        session.Suspend(); clock.Advance(900);
        api.Runs = [.. api.Runs, new(35, "broken", "startup_failure", Updated: clock.Seconds - 60)];
        api.Hidden.Add(35);
        api.WithoutJobs = true;
        session.Resume();
        await QuietSession(session);
        reads = api.JobReads;
        clock.Advance(30);
        await Refresh(session);
        Check(Row(session, "broken") is { Status: "Failed" } && api.JobReads - reads == 1, "Do not keep asking for jobs that never existed");
        api.WithoutJobs = false;

        // A repository added again starts fresh.
        session.ToggleProject("oahu");
        await QuietSession(session);
        clock.Advance(600);
        api.Runs = [.. api.Runs, new(40, "unwatched", "failure", Updated: clock.Seconds - 60)];
        api.Hidden.Add(40);
        session.ToggleProject("oahu");
        await QuietSession(session);
        Check(Row(session, "unwatched") is { Status: "Failed" } && !session.IsUnseenFailure(40) && !session.IsUnseenFailure(7),
            "Failures from before a repository was watched are not news");
        // The same when no refresh runs in between, as during a rate limit.
        session.ToggleProject("oahu");
        clock.Advance(600);
        api.Runs = [.. api.Runs, new(47, "paused", "failure", Updated: clock.Seconds - 60)];
        api.Hidden.Add(47);
        session.ToggleProject("oahu");
        await QuietSession(session);
        Check(Row(session, "paused") is { Status: "Failed" } && !session.IsUnseenFailure(47), "Also without a refresh in between");
        session.Stop();
        session = await Open();
        Check(!session.IsUnseenFailure(40), "A restart remembers where each repository starts");

        // Quitting straight after adding it back keeps the new starting time.
        session.ToggleProject("oahu");
        clock.Advance(600);
        api.Runs = [.. api.Runs, new(48, "quit", "failure", Updated: clock.Seconds - 60)];
        api.Hidden.Add(48);
        session.ToggleProject("oahu");
        session.Stop();
        await session.PendingHistory;
        clock.Advance(60);
        session = await Open();
        Check(Row(session, "quit") is { Status: "Failed" } && !session.IsUnseenFailure(48), "Quitting keeps a new starting time");

        // Another edit interrupts the list of a repository that was just added.
        session.ToggleProject("oahu");
        await QuietSession(session);
        api.Runs = [.. api.Runs, new(49, "interrupted", "failure", Updated: clock.Seconds - 60)];
        api.Hidden.Add(49);
        held = new();
        asked = new(TaskCreationOptions.RunContinuationsAsynchronously);
        api.Hold = p => p.Contains("/oahu/") && p.Contains("created=") && asked.TrySetResult() ? held.Task : null;
        session.ToggleProject("oahu");
        await asked.Task.WaitAsync(TimeSpan.FromSeconds(10));
        session.ToggleProject("AdamE.Firestore.Peerless");
        held.SetResult();
        await QuietSession(session);
        api.Hold = null;
        Check(Row(session, "interrupted") is { Status: "Failed" }, "An interrupted list starts again at once");
        session.ToggleProject("AdamE.Firestore.Peerless");
        await QuietSession(session);

        // Trouble loses nothing and is retried in ten minutes.
        clock.Advance(3601);
        api.Runs = [.. api.Runs, new(41, "trouble", "failure", Updated: clock.Seconds - 60)];
        api.Hidden.Add(41);
        api.ListFailure = "GitHub timed out";
        await Refresh(session);
        Check(Row(session, "trouble") == null && Row(session, "unwatched") != null && session.Connection.Current.Issue == "",
            "A failed list changes nothing and is not an outage");
        api.ListFailure = null;
        lists = api.Lists;
        clock.Advance(60);
        await Refresh(session);
        Check(api.Lists == lists, "Do not retry at once");
        store.FailAppends = true;
        clock.Advance(600);
        await Refresh(session);
        clock.Advance(30);
        api.JobCreated = clock.Seconds - 10;
        api.Runs = [.. api.Runs, new(45, "quick", null)];
        await Refresh(session);
        Check(Row(session, "trouble") is { Status: "Failed" } && Saved(41) == null, "Retry later, even while the disk is busy");
        store.FailAppends = false;
        int waits = store.Read(Original.Login, true, 0, clock.Seconds).Waits.Length;
        await Refresh(session);
        Check(Saved(41)?.Jobs.Length == 1 && store.Read(Original.Login, true, 0, clock.Seconds).Waits.Length == waits + 1,
            "Save the run and its wait once the disk recovers");

        // Changing account during a list drops it.
        clock.Advance(3601);
        api.Runs = [.. api.Runs, new(42, "switched", "failure", Updated: clock.Seconds - 60)];
        api.Hidden.Add(42);
        // Finish the background scan first, so only the list can notice.
        session.ScanOwners();
        await QuietSession(session);
        lists = api.Lists;
        api.BeforeList = () => api.Account = Other;
        await Refresh(session);
        Check(api.Lists > lists, "The switch happens during the list");
        Check(session.Sample.Current.Owner == Other.Login, "Follow the account");
        Check(Saved(42) == null && Row(session, "switched") == null, "Another account never receives or saves the list");
        api.BeforeList = null;
        api.Account = Original;
        clock.Advance(600);
        await Refresh(session);
        Check(Saved(42) != null && session.IsUnseenFailure(42), "Returning finds it");

        // Signing out during a list shows at once. A brief login failure keeps the rows but marks them stale.
        foreach (bool brief in new[] { true, false })
        {
            clock.Advance(3601);
            session.ScanOwners();
            await QuietSession(session);
            lists = api.Lists;
            api.BeforeList = () => api.LoginFailure = new(brief ? "GitHub timed out" : "Sign in with gh auth login");
            await Refresh(session);
            Check(api.Lists > lists && session.Connection.Current.Issue.Length > 0 && !session.Connection.Current.Refreshing, "Report a login failure at once");
            Check(session.Projects.Items.Any(p => p.Watched) == brief && session.Projects.Items.All(p => !p.Watched || p.Stale), "Never show unverified rows as current");
            (api.BeforeList, api.LoginFailure) = (null, null);
            lists = api.Lists;
            clock.Advance(60);
            await Refresh(session);
            Check(session.Connection.Current.Issue == "" && api.Lists > lists == !brief, "Recover, and repeat the list at once only after signing in");
        }

        // Cleared history stays cleared, though GitHub still lists every run.
        clock.Advance(30);
        api.JobCreated = clock.Seconds - 10;
        api.Runs = [.. api.Runs, new(46, "running", null)];
        waits = store.Read(Original.Login, true, 0, clock.Seconds).Waits.Length;
        await Refresh(session);
        Check(store.Read(Original.Login, true, 0, clock.Seconds).Waits.Length == waits + 1, "Record a wait before clearing");
        session.ClearHistory();
        session.Stop();
        await session.PendingHistory;
        int cleared = clock.Seconds;
        Check(store.Load(cleared).Baselines is { Length: 2 } kept && kept.All(b => b.At == cleared), "Quitting keeps the time of clearing");
        session = await Open();
        session.ClearHistory();
        await QuietSession(session);
        clock.Advance(60);
        api.Runs = [.. api.Runs, new(43, "after", "failure", Updated: clock.Seconds)];
        api.Hidden.Add(43);
        await Refresh(session);
        Check(store.Load(clock.Seconds).Runs.Single().Run.Id == 43 && session.IsUnseenFailure(43) &&
            store.Read(Original.Login, true, 0, clock.Seconds).Waits.Length == 0, "Only work since the clear returns");
        session.Stop();
        session = await Open();
        Check(store.Load(clock.Seconds).Runs.Single().Run.Id == 43 && session.IsUnseenFailure(43), "Also after a restart");
        session.Stop();
        Check(store.Load(clock.Seconds).Baselines.Length > 0, "Save where each repository starts");
        store.Clear(clock.Seconds);
        Check(store.Load(clock.Seconds).Baselines.Length == 0, "Clearing leaves no repository names");
        // When saved history loads after the first refresh, starting times are saved without waiting for another.
        api.Runs = [];
        store.FailAppends = true;
        session = new MonitorSession(settings, _ => store, source: api, timeProvider: clock);
        using (store.LoadGate = new(false))
        {
            session.SetLive(true);
            await Settled(session);
            Check(session.Connection.Current.Updated > 0, "The refresh finishes first");
            store.LoadGate.Set();
            await QuietSession(session);
        }
        store.LoadGate = null;
        session.Stop();
        Check(store.Load(clock.Seconds).Baselines.Length == 2, "Save the first starting times at once");

        // Clearing before anything has loaded still covers every watched repository.
        store.FailAppends = false;
        store.Clear(clock.Seconds);
        session = new MonitorSession(settings, _ => store, source: api, timeProvider: clock);
        using (store.LoadGate = new(false))
        {
            session.SetLive(true);
            for (int i = 0; i < 500 && session.Projects.Items.Count == 0; i++) await Task.Delay(10);
            session.ClearHistory();
            session.Stop();
            store.LoadGate.Set();
            await session.PendingHistory;
        }
        store.LoadGate = null;
        Check(store.Load(clock.Seconds).Baselines.Length == 2, "Clearing during a slow load saves every starting time");

        // A slow load loses neither the first starting time nor a job that comes and goes meanwhile.
        async Task<MonitorSession> LoadSlowly(int id, Action? beforeLoad = null)
        {
            api.Runs = [];
            session = new MonitorSession(settings, _ => store, source: api, timeProvider: clock);
            using (store.LoadGate = new(false))
            {
                session.SetLive(true);
                await Settled(session);
                async Task Next() { clock.Advance(20); session.Refresh(true); await Settled(session); }
                api.JobCreated = clock.Seconds + 5;
                api.Runs = [new(id, "brief", null)];
                await Next();
                api.Finish(id, "failure");
                await Next();
                api.Hidden.Add(id);
                await Next();
                Check(session.Jobs.Items.Count == 0, "The job left before saved history loaded");
                beforeLoad?.Invoke();
                store.LoadGate.Set();
                await QuietSession(session);
            }
            store.LoadGate = null;
            return session;
        }
        int Waits() => store.Read(Original.Login, true, 0, clock.Seconds).Waits.Length;
        store.Clear(clock.Seconds);
        clock.Advance(60);
        session = await LoadSlowly(50);
        Check(session.IsUnseenFailure(50), "Count from the first refresh, not from when loading ended");
        Check(Waits() == 1, "Save the wait of a job that left during the load");
        session.Stop();
        clock.Advance(60);
        session = await LoadSlowly(51, () => store.Clear(clock.Seconds));
        Check(Waits() == 0, "A clear found while loading also drops waits from before it");
        session.Stop();

        // Quitting during a slow load keeps the starting time of a repository that was just added back.
        store.Save([new("adamessenmacher/oahu", clock.Seconds - 330), new("adamessenmacher/adame.firestore.peerless", clock.Seconds - 330)]);
        session = new MonitorSession(settings, _ => store, source: api, timeProvider: clock);
        using (store.LoadGate = new(false))
        {
            session.SetLive(true);
            for (int i = 0; i < 500 && session.Projects.Items.Count == 0; i++) await Task.Delay(10);
            session.ToggleProject("oahu");
            clock.Advance(20);
            session.ToggleProject("oahu");
            session.Stop();
            // The app blocks its thread here, so nothing that needs the loaded records can run.
            var saving = session.PendingHistory;
            store.LoadGate.Set();
            saving.Wait(TimeSpan.FromSeconds(10));
            var times = store.Load(clock.Seconds).Baselines.ToDictionary(b => b.Repository, b => clock.Seconds - b.At);
            Check(times["adamessenmacher/oahu"] == 0 && times["adamessenmacher/adame.firestore.peerless"] == 350,
                "Quitting during a slow load keeps the new starting time and leaves the other alone");
        }
        store.LoadGate = null;
        await QuietSession(session);
        Console.WriteLine("PASS runs missed while closed, asleep, offline or in a burst, and which failures are news");
    });
}
