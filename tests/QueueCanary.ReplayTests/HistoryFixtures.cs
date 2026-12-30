using QueueCanary.App;
using QueueCanary.Core;

internal static class HistoryFixtures
{
    public static void Run()
    {
        static void Check(bool valid, string message)
        {
            if (!valid) throw new InvalidOperationException(message);
        }
        // Irregular polling, a changed limit, a failed page, a sleep and a restart.
        Observation[] records =
        [
            new(0, "a", true, 5, 2, 5), new(30, "a", true, 6, 1, 5),
            new(100, "a", true, 6, 0, 8), new(130, "a", true, 8, 0, 8),
            new(150, "a", false, 0, 0, 8), new(180, "a", true, 8, 0, 8),
            new(200, "a", true, 7, 0, 8), new(600, "a", true, 9, 0, 8),
            new(620, "b", true, 8, 0, 8), new(650, "b", true, 8, 0, 8)
        ];
        var usage = HistoryAnalysis.Analyze(records, 10, 700);
        Check(usage is { Seconds: 170, RatedSeconds: 170, FullSeconds: 140, Longest: 90, Episodes: 3, Peak: 9 },
            "Weighted observations, clipped window, no extrapolation or bridging");
        Check(usage.Points.Select(p => p.Segment).Distinct().Count() == 4, "Four chart segments");
        var unknown = HistoryAnalysis.Analyze([new(10, "a", true, 5, 2, 0), new(20, "a", true, 5, 2, 0)], 0, 30);
        Check(unknown is { Seconds: 10, RatedSeconds: 0, Episodes: 0 }, "No invented contributor limit");
        var dense = HistoryAnalysis.Analyze(Enumerable.Range(0, 2000)
            .Select(i => new Observation(i, "x", true, i == 51 ? 10 : 1, 0, 5)), 0, 2000);
        Check(dense.FullSeconds == 1 && dense.Points.Any(p => p.Running == 10) && dense.Points.Length < 500,
            "Chart reduction preserves peaks and exact statistics");
        Check(HistoryAnalysis.Summarize("", Enumerable.Range(1, 100).Select(i => new ObservedWait("", i)))
            is { Median: 51, P95: 95, Longest: 100 }, "Median and nearest-rank 95th percentile");

        var path = Path.Combine(Path.GetTempPath(), $"queuecanary-fixture-{Guid.NewGuid():N}.sqlite3");
        try
        {
            var store = new UsageStore(path, "profile");
            var project = Replay.Oahu;
            Job Queued(int n, Runner runner = Runner.Mac) => new($"id{n}", project, "private name", "private workflow",
                "private branch", 11, 1, runner, "macos-latest", JobStatus.Queued, 1000, JobId: n);
            Job Start(int n) => Queued(n) with { Status = JobStatus.Running, StartedAt = 1035 };
            void Record(int time, string session, params Job[] jobs) =>
                store.Append(new(time, session, [new(project.Owner, true, 5, 9, 2, 3, 5, 20)],
                    [new(project.Owner, project.Name, time, jobs)]));
            Record(1000, "one", Queued(1), Queued(2), Queued(3), Queued(4), Queued(5),
                Queued(6, Runner.SelfHostedMac), Queued(7, Runner.Linux), Queued(8));
            Record(1020, "one", Queued(1), Queued(2), Queued(3), Queued(4), Queued(5),
                Queued(6, Runner.SelfHostedMac), Queued(7, Runner.Linux));
            Record(1040, "one", Start(1), Start(2) with { Status = JobStatus.Completed, Conclusion = "success" },
                Start(3) with { Status = JobStatus.Completed, Conclusion = "cancelled" },
                Queued(4), Queued(5), Start(6) with { Runner = Runner.SelfHostedMac },
                Start(7) with { Runner = Runner.Linux }, Start(8));
            Record(1050, "two", Start(1), Start(4), Start(5));
            var reopened = new UsageStore(path, "profile");
            var data = reopened.Read(project.Owner, true, 0, 2000);
            Check(data.Waits.Length == 2 && data.Waits.All(w => w.Seconds == 35), "Only continuous Mac starts count once");
            Check(data.Observations.Length == 4 && data.Observations[0] is { Limit: 5, Running: 5, Queued: 2 },
                "Reopen real SQLite database");
            Check(reopened.Read(project.Owner, false, 0, 2000).Waits.Length == 3, "All hosted includes Linux");
            Check(reopened.Read(Replay.Plugin.Owner, true, 0, 2000).Observations.Length == 0, "Owner isolation");
            var alternate = new UsageStore(path, "other-profile");
            Check(alternate.Read(project.Owner, true, 0, 2000).Waits.Length == 0, "Account isolation");
            alternate.Clear(0);
            Check(reopened.Read(project.Owner, true, 0, 2000).Waits.Length == 2, "Clearing one account preserves another");
            Record(2000, "three", Queued(9));
            alternate.Append(new(HistoryAnalysis.Retention + 2000, "another",
                [new(project.Owner, true, 1, 2, 0, 0, 5, 20)], null));
            var expired = reopened.Read(project.Owner, true, 0, 2000);
            Check(expired.Observations.Length == 1 && expired.Observations.Single().At == 2000 &&
                expired.Waits.Length == 0, "A write by another profile expires old usage and waits up to the boundary");
            alternate.Append(new(HistoryAnalysis.Retention + 2001, "another", [], null));
            using (var db = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={path};Pooling=False"))
            {
                db.Open();
                using var query = db.CreateCommand();
                query.CommandText = "SELECT COUNT(*) FROM pending WHERE account='profile'";
                Check((long)query.ExecuteScalar()! == 0, "Inactive pending observations expire too");
            }
            Check(reopened.Read(project.Owner, true, 0, 2000).Observations.Length == 0, "Seven-day retention");
            reopened.Clear(0);
            Check(store.Read(project.Owner, true, 0, int.MaxValue).Observations.Length == 0, "Clear history");
            Console.WriteLine("PASS persisted usage, weighted saturation, gaps, wait distribution, privacy and retention");
        }
        finally { File.Delete(path); }
    }
}
