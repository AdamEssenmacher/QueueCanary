using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using QueueCanary.App;
using QueueCanary.Core;
using QueueCanary.GitHub;

internal static partial class ProfileFixtures
{
    private const int Day = 86400;

    private static async Task WithDatabase(Func<string, Task> test)
    {
        var path = Path.Combine(Path.GetTempPath(), $"queuecanary-memory-{Guid.NewGuid():N}.sqlite3");
        try { await test(path); }
        finally { File.Delete(path); }
    }

    private static SavedRun Finished(long id, int at, string title = "Private title", int attempt = 1, int jobs = 2)
    {
        var project = Replay.Oahu with { Name = Replay.Oahu.Id };
        var run = new Workflow(id, attempt, 12, "CI", "topic", "completed", "failure")
        {
            WorkflowId = 5, Created = at - 60, Finished = at,
            Origin = new("pull_request", title, "abc", "someone/oahu", "someone", 7)
        };
        return new(project, run, Enumerable.Range(1, jobs).Select(n => new Job(Job.Key(project, id, attempt, id * 10 + n), project,
            $"Job {n}", "CI", "topic", 12, attempt, n == 1 ? Runner.Mac : Runner.SelfHostedMac, "xcode-27", JobStatus.Completed,
            at - 50, at, id, Job.Link(project, id, id * 10 + n), "failure", "completed", id * 10 + n, at - 50)).ToArray());
    }

    private static HistoryBatch Batch(int at, params SavedRun[] runs) => new(at, "s", [], null) { Finished = runs };

    private static bool Same(SavedRun a, SavedRun b) =>
        a.Project == b.Project && a.Run == b.Run && a.Jobs.OrderBy(j => j.JobId).SequenceEqual(b.Jobs.OrderBy(j => j.JobId));

    private static void SavedStore() => WithDatabase(path =>
    {
        var store = new UsageStore(path, "me");
        // Start from the database an earlier version leaves behind.
        using (var db = new SqliteConnection($"Data Source={path};Pooling=False"))
        {
            db.Open();
            using var old = db.CreateCommand();
            old.CommandText = """
                CREATE TABLE samples (account TEXT, owner TEXT, at INTEGER, session TEXT, complete INTEGER,
                  macs INTEGER, hosted INTEGER, mac_queue INTEGER, queue INTEGER, mac_limit INTEGER, hosted_limit INTEGER,
                  PRIMARY KEY(account, owner, at));
                CREATE TABLE pending (account TEXT, owner TEXT, job INTEGER, session TEXT, first_seen INTEGER,
                  last_seen INTEGER, valid INTEGER, PRIMARY KEY(account, owner, job));
                CREATE TABLE waits (account TEXT, owner TEXT, job INTEGER, project TEXT, mac INTEGER, started INTEGER,
                  seconds INTEGER, PRIMARY KEY(account, owner, job));
                INSERT INTO samples VALUES ('me','me',1000,'old',1,3,4,1,2,5,20);
                INSERT INTO waits VALUES ('me','me',9,'OAHU',1,1000,42);
                """;
            old.ExecuteNonQuery();
        }
        Check(store.Load(2000) is { Runs.Length: 0, Alerts.Length: 0, ClearedAt: 0 }, "Nothing saved before the upgrade");
        Check(store.Read("me", true, 0, 2000) is { Observations.Length: 1, Waits.Length: 1 }, "The upgrade keeps earlier history");

        SavedRun one = Finished(1, 2000), two = Finished(2, 2100, "Another title", jobs: 0);
        store.Append(Batch(2100, one, two));
        var other = new UsageStore(path, "other");
        other.Append(Batch(2100, Finished(1, 2000, "Other account")));
        var loaded = new UsageStore(path, "me").Load(2200).Runs.OrderBy(r => r.Run.Id).ToArray();
        Check(loaded.Length == 2 && Same(loaded[0], one) && Same(loaded[1], two), "Reopening restores every field");
        Check(other.Load(2200).Runs.Single().Run.Origin.Title == "Other account", "Accounts stay separate");

        var rerun = Finished(1, 2300, attempt: 2, jobs: 1);
        store.Append(Batch(2300, rerun));
        Check(Same(store.Load(2300).Runs.Single(r => r.Run.Id == 1), rerun), "A rerun replaces the earlier attempt and its jobs");

        store.Mark(new(AlertKind.Failure, 1, 2, 2300, Seen: true));
        store.Mark(new(AlertKind.Failure, 1, 2, 2400, Notified: true));
        store.Mark(new(AlertKind.LongWait, 1, 1, 2300, Notified: true));
        Check(store.Load(2400).Alerts.OrderBy(a => a.Kind).SequenceEqual([new(AlertKind.Failure, 1, 2, 2300, true, true),
            new(AlertKind.LongWait, 1, 1, 2300, false, true)]), "Alerts accumulate per attempt and kind");
        Check(other.Load(2400).Alerts.Length == 0, "Alerts belong to one account");

        // Titles must leave the file itself, not only the tables.
        Check(Contains(path, "Private title") && Contains(path, "Other account"), "Titles are stored");
        store.Clear(2500);
        Check(store.Load(2500) is { Runs.Length: 0, Alerts.Length: 0, ClearedAt: 2500 }, "Clear everything and remember when");
        Check(!Contains(path, "Private title") && !Contains(path, "Another title"), "Cleared titles are overwritten");
        Check(other.Load(2500).Runs.Length == 1, "Clearing one account keeps another");

        int edge = 2000 + HistoryAnalysis.Retention;
        Check(other.Load(edge).Runs.Length == 1, "Keep seven full days");
        store.Append(Batch(edge + 1));
        Check(other.Load(edge).Runs.Length == 0 && !Contains(path, "Other account"), "Any profile's write expires old titles");
        store.Append(Batch(3000, Finished(3, 3000, "Expires at launch")));
        store.Mark(new(AlertKind.Failure, 3, 1, 3000, Seen: true));
        Check(other.Load(3001 + HistoryAnalysis.Retention).Runs.Length == 0 && !Contains(path, "Expires at launch") &&
            store.Load(3001).Alerts.Length == 0, "Opening the app expires old titles and alerts too");
        using (var db = new SqliteConnection($"Data Source={path};Pooling=False"))
        {
            db.Open();
            using var count = db.CreateCommand();
            count.CommandText = "SELECT COUNT(*) FROM saved_jobs";
            Check((long)count.ExecuteScalar()! == 0, "No orphaned jobs");
        }
        // SQLite can leave copies behind when it moves records between pages, even with secure_delete.
        // These two histories each kept an expired title before the store compacted its file.
        foreach (int seed in new[] { 4, 42 })
        {
            var file = $"{path}-{seed}";
            try { Strays(file, new Random(seed)); }
            finally { File.Delete(file); }
        }
        // Block the rewrite after records expire. Deleting them still works, and a later write finishes the job.
        void Sql(string text)
        {
            using var db = new SqliteConnection($"Data Source={path};Pooling=False");
            db.Open();
            using var cmd = db.CreateCommand();
            cmd.CommandText = text;
            cmd.ExecuteNonQuery();
        }
        store.Append(Batch(20000, Finished(4, 20000)));
        Sql("CREATE TRIGGER block BEFORE DELETE ON rewrite_due BEGIN SELECT RAISE(ABORT, 'full'); END;");
        int late = 20001 + HistoryAnalysis.Retention;
        store.Append(Batch(late));
        Check(store.Load(late).Runs.Length == 0, "A failed rewrite does not block expiry or loading");
        // Leave a stray copy in a free page, as an interrupted rewrite could.
        Sql("DROP TRIGGER block; PRAGMA secure_delete=OFF; CREATE TABLE stray(t); INSERT INTO stray VALUES ('Left behind'); DROP TABLE stray;");
        Check(Contains(path, "Left behind"), "The stray copy exists");
        store.Append(Batch(late + 1));
        Check(!Contains(path, "Left behind"), "The next write finishes a postponed rewrite");
        Console.WriteLine("PASS saved changes round trip, upgrade, account isolation, alerts, clearing and expiry");
        return Task.CompletedTask;
    }).GetAwaiter().GetResult();

    private static void Strays(string file, Random random)
    {
        const int Step = 1200;
        var history = new UsageStore(file, "me");
        long id = 1000;
        for (int at = Step; at <= 120 * Step; at += Step)
            history.Append(Batch(at, Enumerable.Range(0, random.Next(1, 4)).Select(_ =>
            {
                id += random.Next(1, 50);
                string mark = $"Stray{at:D7}";
                var run = new Workflow(id, 1, 1, "CI", "b", "completed", "failure")
                    { Finished = at, Origin = new("push", mark + new string('x', random.Next(5, 60)), "abc", "a/b", "me", 0) };
                return new SavedRun(Replay.Oahu, run, Enumerable.Range(0, random.Next(0, 20)).Select(n => new Job("", Replay.Oahu,
                    mark + "job" + new string('y', random.Next(1, 40)), "CI", "b", 1, 1, Runner.Mac, "xcode-27", JobStatus.Completed,
                    at, at, id, "", "failure", "completed", id * 100 + n, at)).ToArray());
            }).ToArray()));
        // Expire half of it gradually, as the app does.
        int cutoff = 0;
        for (int step = 1; step <= 60; step += 3) history.Append(Batch((cutoff = step * Step + 1) + HistoryAnalysis.Retention));
        int oldest = history.Load(cutoff + HistoryAnalysis.Retention).Runs.Min(r => r.Run.Finished);
        Check(oldest > cutoff && oldest <= cutoff + 3600 + Step, "Expire at most an hour early");
        for (int at = Step; at < oldest; at += Step)
            Check(!Contains(file, $"Stray{at:D7}"), "No expired text survives anywhere in the file");
        Check(Contains(file, $"Stray{oldest:D7}"), "Later text remains");
    }

    private static bool Contains(string path, string text) =>
        File.ReadAllBytes(path).AsSpan().IndexOf(Encoding.UTF8.GetBytes(text)) >= 0;

    private static Task SavedSessions() => WithDatabase(async path =>
    {
        var clock = new MemoryClock();
        var api = new MemoryApi(clock);
        var settings = ProfileStore.InMemory();
        MonitorSession Launch(Func<string, IUsageStore>? stores = null) =>
            new(settings, stores ?? (key => new UsageStore(path, key)), source: api, timeProvider: clock);
        async Task<MonitorSession> Open(Func<string, IUsageStore>? stores = null)
        {
            var opened = Launch(stores);
            opened.SetLive(true);
            await Quiet(opened);
            return opened;
        }
        static string[] Completed(MonitorSession s) =>
            s.Jobs.Items.Where(j => j.Status == "Completed").Select(j => j.Name).Order().ToArray();
        static ChangeRow? Topic(MonitorSession s) => s.Changes.Items.SingleOrDefault(c => c.Branch == "topic");

        // A pull request fails while the app watches, then the app quits.
        api.Runs = [new(1, "topic", null, Pull: 7), new(2, "main", null)];
        var first = await Open();
        Check(Completed(first).Length == 0 && Topic(first)!.Active, "Active work is not remembered as finished");
        clock.Advance(60);
        api.Finish(1, "failure");
        await Refresh(first);
        Check(Topic(first) is { Status: "Failed", Name: "#7", Mine: true }, "The change failed");
        first.MarkAlert(AlertKind.Failure, 1, seen: true);
        await Quiet(first);
        var usage = first.Coverage.Current.Personal;
        first.Stop();

        // Newer runs push it off GitHub's recent page and the pull request closes before the restart.
        api.Hidden.Add(1);
        api.Runs = api.Runs.Select(r => r with { Pull = 0 }).ToArray();
        clock.Advance(600);
        var second = await Open();
        Check(Topic(second) is { Status: "Failed", Name: "#7", Title: "Title 1", Mine: true }, "A restart keeps today's failure");
        Check(Completed(second).SequenceEqual(["Job 1"]) && second.Jobs.Items.Single(j => j.Name == "Job 1").ChangeKey == Topic(second)!.Key,
            "Restored jobs link to their change");
        Check(second.AlertFor(AlertKind.Failure, 1) is { Seen: true, Notified: false }, "A restart keeps seen alerts");
        Check(second.Coverage.Current.Personal with { Oldest = 0 } == usage with { Oldest = 0 } && usage.Macs == 1,
            "Remembered work never changes capacity");

        // GitHub reports the run again without its number, before and after the saved copy is known.
        api.Hidden.Clear();
        await Refresh(second);
        Check(Topic(second)!.Name == "#7", "A fresh read keeps the saved number");
        second.Stop();
        var third = await Open();
        Check(Topic(third)!.Name == "#7" && Completed(third).Contains("Job 1"), "The first read after a restart cannot erase saved details");

        third.Stop();

        // GitHub can answer before a slow disk does. Its poorer copy must not replace the saved one.
        var slow = new FlakyStore(new UsageStore(path, Original.Login)) { LoadGate = new() };
        third = Launch(_ => slow);
        third.SetLive(true);
        await Settled(third);
        Check(third.Connection.Current.Updated > 0, "Live data does not wait for the disk");
        slow.LoadGate.Set();
        await Quiet(third);
        await Refresh(third);
        Check(new UsageStore(path, Original.Login).Load(clock.Seconds).Runs.Single(x => x.Run.Id == 1)
            is { Run.Origin.PullRequest: 7, Jobs.Length: 1 }, "A slow load keeps the richer saved run");

        // A rerun hides the old attempt's jobs and replaces them when it finishes.
        api.Runs = api.Runs.Select(r => r.Id == 1 ? r with { Attempt = 2, Conclusion = null } : r).ToArray();
        clock.Advance(60);
        api.WithoutJobs = true;
        await Refresh(third);
        Check(Completed(third).Length == 0, "A rerun without jobs yet still hides the replaced attempt");
        api.WithoutJobs = false;
        await Refresh(third);
        Check(Topic(third)!.Active && Completed(third).Length == 0, "A rerun hides the replaced attempt");
        clock.Advance(60);
        api.Finish(1, "success");
        await Refresh(third);
        third.Stop();
        api.Hidden.Add(1);
        var fourth = await Open();
        Check(Topic(fourth) is { Status: "Passed" } && fourth.Jobs.Items.Single(j => j.Name == "Job 1").Attempt == 2, "Restore the rerun");

        // Another account sees none of it.
        api.Account = Other;
        await Refresh(fourth);
        Check(fourth.Jobs.Items.All(j => j.Repository != "oahu") && Topic(fourth) == null, "Switching accounts hides saved changes");
        api.Account = Original;
        await Refresh(fourth);
        Check(Topic(fourth) is { Status: "Passed" }, "Switching back restores them");

        // Shown for a day, kept for seven.
        clock.Advance(Day);
        await Refresh(fourth);
        Check(Topic(fourth) != null, "Show a full day");
        clock.Advance(1);
        await Refresh(fourth);
        Check(Topic(fourth) == null, "Older changes leave the list after a day");
        fourth.Stop();
        Check(new UsageStore(path, Original.Login).Load(clock.Seconds).Runs.Any(r => r.Run.Id == 1), "They stay saved for seven days");

        // Clearing survives a restart, even while GitHub still lists the runs.
        api.Finish(2, "success");
        clock.Advance(60);
        var fifth = await Open();
        Check(Completed(fifth).Contains("Job 2"), "Newly finished work appears");
        fifth.ClearHistory();
        await Quiet(fifth);
        await Refresh(fifth);
        fifth.Stop();
        fifth = await Open();
        await Refresh(fifth);
        fifth.Stop();
        api.Hidden.Add(2);
        var sixth = await Open();
        Check(sixth.Changes.Items.Count == 0 && new UsageStore(path, Original.Login).Load(clock.Seconds).Runs.Length == 0,
            "Cleared changes do not come back");
        sixth.Stop();

        // Disk trouble delays saving without losing work.
        var flaky = new FlakyStore(new UsageStore(path, Original.Login)) { FailLoads = 1 };
        api.Runs = [new(3, "topic", null)];
        var seventh = await Open(_ => flaky);
        clock.Advance(60);
        api.Finish(3, "failure");
        flaky.FailAppends = true;
        await Refresh(seventh);
        await Refresh(seventh);
        Check(Topic(seventh) is { Status: "Failed" } && flaky.Load(clock.Seconds).Runs.Length == 0, "Keep showing work that could not be saved");
        flaky.FailAppends = false;
        api.Hidden.Add(3);
        await Refresh(seventh);
        Check(flaky.Load(clock.Seconds).Runs.Single() is { Run.Id: 3, Jobs.Length: 1 }, "Save it once the disk recovers");

        // A run deleted on GitHub leaves the change, the database and later sessions.
        api.Runs = [.. api.Runs, new(4, "topic", null, Sha: "same"), new(5, "topic", null, Sha: "same", Flow: 2)];
        await Refresh(seventh);
        clock.Advance(60);
        api.Finish(4, "failure");
        await Refresh(seventh);
        api.Finish(5, "success");
        clock.Advance(121);
        await Refresh(seventh);
        Check(Topic(seventh) is { Status: "Failed" } && flaky.Load(clock.Seconds).Runs.Any(r => r.Run.Id == 4), "The failure is saved");
        api.Hidden.Add(4);
        api.Deleted.Add(4);
        flaky.FailAppends = true;
        clock.Advance(121);
        await Refresh(seventh);
        Check(Topic(seventh) is { Status: "Passed" } && Completed(seventh).SequenceEqual(["Job 3", "Job 5"]), "A deleted run stops deciding the result");
        flaky.FailAppends = false;
        clock.Advance(121);
        await Refresh(seventh);
        Check(flaky.Load(clock.Seconds).Runs.All(r => r.Run.Id != 4), "A deleted run leaves the database once it can be written");

        // The only run of a change leaves GitHub's list. Later it is rerun and then deleted.
        api.Hidden.Add(5);
        api.Runs = [.. api.Runs, new(6, "topic2", null), new(7, "main", null)];
        await Refresh(seventh);
        clock.Advance(60);
        api.Finish(6, "failure");
        await Refresh(seventh);
        api.Hidden.Add(6);
        ChangeRow? Only() => seventh.Changes.Items.SingleOrDefault(c => c.Branch == "topic2");
        clock.Advance(121);
        await Refresh(seventh);
        Check(Only() is { Status: "Failed" }, "Keep a failure GitHub still confirms");
        int reads = api.Reads(6);
        clock.Advance(121);
        await Refresh(seventh);
        Check(api.Reads(6) == reads, "Do not recheck the same failure every time");
        api.Forbidden.Add(6);
        clock.Advance(600);
        await Refresh(seventh);
        await Refresh(seventh);
        Check(api.Reads(6) == reads + 1, "A forbidden recheck waits its turn too");
        Check(Only() is { Status: "Failed" } && flaky.Load(clock.Seconds).Runs.Any(r => r.Run.Id == 6),
            "A forbidden recheck deletes nothing");
        api.Forbidden.Clear();
        api.Runs = api.Runs.Select(r => r.Id == 6 ? r with { Attempt = 2, Conclusion = "success", Updated = clock.Seconds } : r).ToArray();
        clock.Advance(600);
        await Refresh(seventh);
        Check(Only() is { Status: "Passed" }, "A rerun nobody watched replaces the failure");
        clock.Advance(121);
        await Refresh(seventh);
        Check(Only() is { Status: "Passed" }, "And it stays replaced");
        api.Runs = [new(8, "topic3", null), .. api.Runs];
        await Refresh(seventh);
        clock.Advance(60);
        api.Finish(8, "failure");
        await Refresh(seventh);
        seventh.Stop();
        api.Hidden.Add(8);
        api.Deleted.Add(8);
        clock.Advance(600);
        seventh = await Open(_ => flaky);
        await Refresh(seventh);
        Check(seventh.Changes.Items.All(c => c.Branch != "topic3") && flaky.Load(clock.Seconds).Runs.All(r => r.Run.Id != 8),
            "A failure deleted while the app was closed disappears after launch");

        // A job finishes and leaves GitHub's list while saved history is still loading.
        seventh.Stop();
        api.Runs = [.. api.Runs, new(9, "topic4", null)];
        flaky.LoadGate = new();
        seventh = Launch(_ => flaky);
        seventh.SetLive(true);
        await Settled(seventh);
        clock.Advance(60);
        api.Finish(9, "failure");
        seventh.Refresh(true);
        await Settled(seventh);
        Check(Completed(seventh).Contains("Job 9"), "See it finish");
        api.Hidden.Add(9);
        api.Runs = [.. api.Runs, new(10, "main", "success", Updated: clock.Seconds)];
        clock.Advance(30);
        seventh.Refresh(true);
        await Settled(seventh);
        flaky.LoadGate.Set();
        await Quiet(seventh);
        flaky.LoadGate = null;
        Check(Completed(seventh).Contains("Job 9") && flaky.Load(clock.Seconds).Runs.Any(r => r.Run.Id == 9 && r.Jobs.Length == 1),
            "Finished work is saved as soon as a slow load ends");
        Check(seventh.Report.Current.Error == "", "Saving it reports no error");

        // A clear the disk refuses stays visible and is retried, even across an account switch.
        flaky.FailClears = true;
        seventh.ClearHistory();
        await Quiet(seventh);
        await Refresh(seventh);
        Check(seventh.Report.Current.Error.StartsWith("Could not clear history") && Contains(path, "Title 6"),
            "A later refresh does not hide a failed clear");
        api.Account = Other;
        await Refresh(seventh);
        api.Account = Original;
        api.Runs = [];
        flaky.FailClears = false;
        await Refresh(seventh);
        Check(seventh.Changes.Items.Count == 0 && seventh.Report.Current.Error == "" && !Contains(path, "Title 6") && flaky.Load(clock.Seconds) is { Runs.Length: 0, ClearedAt: > 0 },
            "The clear finishes before anything is restored");

        seventh.SetLive(false);
        Check(seventh.Changes.Items.Any(c => c.Name == "#1093") && seventh.Changes.Items.All(c => c.Title != "Title 3"), "The demo never shows saved changes");
        Console.WriteLine("PASS restarts, reruns, closed pull requests, account switches, clearing, deleted runs and disk errors keep the right changes");

        async Task Refresh(MonitorSession s) { s.Refresh(true); await Quiet(s); }
        static Task Quiet(MonitorSession s) => QuietSession(s);
    });

    private static async Task QuietSession(MonitorSession s)
    {
        // Loading can publish and save again, so wait until the disk queue stops changing.
        Task last;
        do
        {
            await Settled(s);
            last = s.PendingHistory;
            try { await last; } catch (IOException) { }
            await s.PendingCatchUp;
            await Task.Delay(20);
        } while (last != s.PendingHistory || s.Connection.Current.Refreshing || s.Coverage.Current.Scanning);
    }

    private sealed class MemoryClock : TimeProvider
    {
        private DateTimeOffset now = new(2026, 12, 30, 12, 0, 0, TimeSpan.Zero);
        public int Seconds => (int)now.ToUnixTimeSeconds();
        public void Advance(int seconds) => now = now.AddSeconds(seconds);
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class FlakyStore(IUsageStore inner) : IUsageStore
    {
        public int FailLoads;
        public bool FailAppends, FailClears;
        public ManualResetEventSlim? LoadGate;
        public void Append(HistoryBatch batch) { if (FailAppends) throw new IOException("full"); inner.Append(batch); }
        public HistoryData Read(string owner, bool mac, int from, int to) => inner.Read(owner, mac, from, to);
        public void Clear(int at) { if (FailClears) throw new IOException("locked"); inner.Clear(at); }
        public SavedActivity Load(int now)
        {
            LoadGate?.Wait(TimeSpan.FromSeconds(10));
            return FailLoads-- > 0 ? throw new IOException("busy") : inner.Load(now);
        }
        public void Mark(Alert alert) => inner.Mark(alert);
        public void Save(Baseline[] baselines) => inner.Save(baselines);
        public void Save(Baseline baseline) => inner.Save(baseline);
    }

    private sealed record ApiRun(long Id, string Branch, string? Conclusion, int Attempt = 1, int Pull = 0, int Updated = 0,
        string Sha = "", int Flow = 1, int Created = 0);

    /// One repository with runs that can leave the recent page.
    private sealed class MemoryApi(MemoryClock clock) : IGitHubApi
    {
        public GitHubAccount Account = Original;
        public ApiRun[] Runs = [];
        public readonly HashSet<long> Hidden = [], Queued = [];
        public readonly HashSet<long> Deleted = [], Forbidden = [];
        public bool WithoutJobs;
        /// Whether listing a whole week finds anything. Off by default, so other cases cannot lean on it.
        public bool Listed;
        public int Lists, JobCreated = clock.Seconds - 300;
        public string? InventoryFailure, ListFailure, WatchedFailure, OtherFailure;
        public Action? BeforeList;
        public FeedException? LoginFailure;
        public int JobReads => paths.Count(p => p.Contains("/jobs?"));
        private readonly System.Collections.Concurrent.ConcurrentQueue<string> paths = [];
        public int Reads(long id) => paths.Count(p => p.EndsWith($"/runs/{id}"));
        public void Finish(long id, string conclusion) =>
            Runs = Runs.Select(r => r.Id == id ? r with { Conclusion = conclusion, Updated = clock.Seconds } : r).ToArray();

        /// Delays a response that GitHub has already produced.
        public Func<string, Task?>? Hold;
        public Task<JsonElement> GetAsync(string path, CancellationToken token)
        {
            var response = Respond(path);
            return Hold?.Invoke(path) is { } held ? After(held, response) : response;
            static async Task<JsonElement> After(Task held, Task<JsonElement> response) { await held; return await response; }
        }

        private Task<JsonElement> Respond(string path)
        {
            paths.Enqueue(path);
            static Task<JsonElement> Json(object value) => Task.FromResult(JsonSerializer.SerializeToElement(value));
            static string Time(int at) => DateTimeOffset.FromUnixTimeSeconds(at).ToString("yyyy-MM-ddTHH:mm:ssZ");
            if (path == "user" && LoginFailure is { } login) throw login;
            if (path == "user") return Json(new { login = Account.Login, id = Account.Id });
            if (path == "rate_limit") return Json(new { resources = new { core = new { remaining = 4000, limit = 5000, reset = 0 } } });
            if (path.StartsWith("user/repos") && InventoryFailure is { } unlisted) throw new FeedException(unlisted);
            if (path.StartsWith("user/repos"))
                return Json(Account == Original ? Array.Empty<object>() : new object[] { new { name = "a", owner = new { login = Account.Login } } });
            if (path.StartsWith("user")) return Json(Array.Empty<object>());
            if (path.Contains("/AdamE.Firestore.Peerless/") && OtherFailure is { } other) throw new FeedException(other);
            if (!path.Contains("/oahu/actions/")) return Json(new { total_count = 0, workflow_runs = Array.Empty<object>() });
            object Run(ApiRun r) => new
            {
                id = r.Id, run_attempt = r.Attempt, run_number = (int)r.Id, workflow_id = r.Flow, name = "CI", head_branch = r.Branch,
                head_sha = r.Sha.Length > 0 ? r.Sha : $"sha{r.Id}", status = r.Conclusion == null ? "in_progress" : "completed", conclusion = r.Conclusion,
                @event = r.Branch == "main" ? "push" : "pull_request", display_title = $"Title {r.Id}",
                actor = new { login = Original.Login }, head_repository = new { full_name = "AdamEssenmacher/oahu" },
                repository = new { id = 1 }, created_at = r.Created == 0 ? "2026-12-30T11:50:00Z" : Time(r.Created), updated_at = Time(r.Updated),
                pull_requests = r.Pull == 0 ? [] : new[] { new { number = r.Pull, head = new { @ref = r.Branch }, @base = new { repo = new { id = 1 } } } }
            };
            if (path.Contains("created="))
            {
                Lists++;
                if (ListFailure is { } failure) throw new FeedException(failure);
                BeforeList?.Invoke();
                var page = int.Parse(path[(path.LastIndexOf('=') + 1)..]);
                // As on GitHub, search by creation time and result, newest first.
                var query = System.Web.HttpUtility.ParseQueryString(path[path.IndexOf('?')..]);
                string created = query["created"]!, status = query["status"]!;
                bool Matches(ApiRun r)
                {
                    string at = r.Created == 0 ? "2026-12-30T11:50:00Z" : Time(r.Created);
                    var ends = created.Split("..");
                    return (status == "completed" || status == r.Conclusion) && (ends.Length == 2
                        ? string.CompareOrdinal(at, ends[0]) >= 0 && string.CompareOrdinal(at, ends[1]) <= 0
                        : string.CompareOrdinal(at, created[2..]) >= 0);
                }
                var all = !Listed ? [] : Runs.Where(r => r.Conclusion != null && Matches(r) && !Deleted.Contains(r.Id)).OrderByDescending(r => r.Id).ToArray();
                return Json(new { total_count = all.Length, workflow_runs = all.Skip((page - 1) * 100).Take(100).Select(Run) });
            }
            if (path.Contains("status="))
            {
                var active = path.Contains("status=in_progress") ? Runs.Where(r => r.Conclusion == null).Select(Run).ToArray() : [];
                return Json(new { total_count = active.Length, workflow_runs = active });
            }
            if (path.EndsWith("runs?per_page=10") && WatchedFailure is { } trouble) throw new FeedException(trouble);
            if (path.EndsWith("runs?per_page=10"))
                return Json(new { workflow_runs = Runs.Where(r => !Hidden.Contains(r.Id)).OrderByDescending(r => r.Id).Select(Run).ToArray() });
            var run = Runs.Single(r => path.Contains($"/runs/{r.Id}/") || path.EndsWith($"/runs/{r.Id}"));
            if (Forbidden.Contains(run.Id)) throw new FeedException("Access unavailable");
            if (Deleted.Contains(run.Id)) throw new FeedException("Access unavailable") { NotFound = true };
            if (!path.Contains("/jobs?")) return Json(Run(run));
            if (WithoutJobs) return Json(new { total_count = 0, jobs = Array.Empty<object>() });
            if (Queued.Contains(run.Id))
                return Json(new { total_count = 1, jobs = new[] { new { id = run.Id * 100 + run.Attempt, name = $"Job {run.Id}", status = "queued",
                    labels = new[] { "xcode-27" }, created_at = Time(JobCreated) } } });
            return Json(new { total_count = 1, jobs = new[] { new { id = run.Id * 100 + run.Attempt, name = $"Job {run.Id}",
                status = run.Conclusion == null ? "in_progress" : "completed", conclusion = run.Conclusion, labels = new[] { "xcode-27" },
                created_at = Time(JobCreated), started_at = Time(JobCreated + 5), completed_at = run.Conclusion == null ? null : Time(run.Updated), runner_id = 7 } } });
        }
    }
}
