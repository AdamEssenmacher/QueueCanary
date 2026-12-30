using Microsoft.Data.Sqlite;
using QueueCanary.Core;

namespace QueueCanary.App;

public sealed record CapacitySample(string Owner, bool Complete, int Macs, int Hosted, int MacQueued,
    int Queued, int MacLimit, int HostedLimit);
public sealed record WatchedSample(string Owner, string Project, int Observed, Job[] Jobs);
public sealed record HistoryBatch(int At, string Session, CapacitySample[] Owners, WatchedSample[]? Watched)
{
    public SavedRun[] Finished { get; init; } = [];
    /// Runs deleted on GitHub.
    public long[] Deleted { get; init; } = [];
}
public sealed record HistoryData(Observation[] Observations, ObservedWait[] Waits);

public interface IUsageStore
{
    void Append(HistoryBatch batch);
    HistoryData Read(string owner, bool mac, int from, int to);
    void Clear(int at);
    SavedActivity Load(int now);
    void Mark(Alert alert);
}

/// Local SQLite, partitioned by the authenticated profile and workflow owner.
/// Usage keeps aggregate counts, watched project names, numeric job IDs and timing.
/// Saved changes also keep titles, branches, commits, accounts and job names. Never logs or credentials.
public sealed partial class UsageStore(string path, string account) : IUsageStore
{
    static UsageStore() => SQLitePCL.raw.SetProvider(new SQLitePCL.SQLite3Provider_sqlite3());

    private SqliteConnection Open()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var db = new SqliteConnection(new SqliteConnectionStringBuilder {
            DataSource = path, Pooling = false, DefaultTimeout = 3
        }.ConnectionString);
        try
        {
            db.Open();
            using var schema = db.CreateCommand();
            // Overwrite deleted text instead of leaving it in free pages.
            schema.CommandText = ChangeTables + """

                PRAGMA secure_delete=ON;
                CREATE TABLE IF NOT EXISTS samples (
                  account TEXT, owner TEXT, at INTEGER, session TEXT, complete INTEGER,
                  macs INTEGER, hosted INTEGER, mac_queue INTEGER, queue INTEGER, mac_limit INTEGER, hosted_limit INTEGER,
                  PRIMARY KEY(account, owner, at));
                CREATE TABLE IF NOT EXISTS pending (
                  account TEXT, owner TEXT, job INTEGER, session TEXT, first_seen INTEGER, last_seen INTEGER,
                  valid INTEGER, PRIMARY KEY(account, owner, job));
                CREATE TABLE IF NOT EXISTS waits (
                  account TEXT, owner TEXT, job INTEGER, project TEXT, mac INTEGER, started INTEGER, seconds INTEGER,
                  PRIMARY KEY(account, owner, job));
                CREATE INDEX IF NOT EXISTS waits_by_time ON waits(account, owner, started);
                """;
            schema.ExecuteNonQuery();
            return db;
        }
        catch { db.Dispose(); throw; }
    }

    public void Append(HistoryBatch batch)
    {
        using var db = Open();
        using var tx = db.BeginTransaction();
        bool Write(string sql, params (string Key, object Value)[] parameters)
        {
            using var cmd = db.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = sql;
            cmd.Parameters.AddWithValue("$account", account);
            foreach (var (name, value) in parameters) cmd.Parameters.AddWithValue("$" + name, value);
            return cmd.ExecuteNonQuery() > 0;
        }

        foreach (var owner in batch.Owners)
            Write("""
                INSERT OR REPLACE INTO samples VALUES
                ($account,$owner,$at,$session,$complete,$macs,$hosted,$macQueue,$queue,$macLimit,$hostedLimit)
                """, ("owner", owner.Owner), ("at", batch.At), ("session", batch.Session),
                ("complete", owner.Complete), ("macs", owner.Macs), ("hosted", owner.Hosted),
                ("macQueue", owner.MacQueued), ("queue", owner.Queued), ("macLimit", owner.MacLimit),
                ("hostedLimit", owner.HostedLimit));

        if (batch.Watched != null)
        {
            var pending = new Dictionary<(string, long), (string Session, int First, int Last, bool Valid)>();
            using (var query = db.CreateCommand())
            {
                query.Transaction = tx;
                query.CommandText = "SELECT owner,job,session,first_seen,last_seen,valid FROM pending WHERE account=$account";
                query.Parameters.AddWithValue("$account", account);
                using var reader = query.ExecuteReader();
                while (reader.Read())
                    pending[(reader.GetString(0), reader.GetInt64(1))] =
                        (reader.GetString(2), reader.GetInt32(3), reader.GetInt32(4), reader.GetBoolean(5));
            }

            foreach (var repo in batch.Watched)
            foreach (var job in repo.Jobs.Where(j => j.JobId > 0 && j.Hosted))
            {
                bool tracked = pending.Remove((repo.Owner, job.JobId), out var old);
                bool continuous = tracked && old.Valid && old.Session == batch.Session &&
                    repo.Observed - old.Last is >= 0 and <= HistoryAnalysis.MaxGap;
                if (job.Status == JobStatus.Queued)
                {
                    Write("""
                        INSERT OR REPLACE INTO pending VALUES
                        ($account,$owner,$job,$session,$first,$last,$valid)
                        """, ("owner", repo.Owner), ("job", job.JobId), ("session", batch.Session),
                        ("first", tracked ? old.First : job.Since), ("last", repo.Observed), ("valid", !tracked || continuous));
                    continue;
                }
                if (!tracked) continue;
                if (continuous && job.Status is JobStatus.Running or JobStatus.Completed &&
                    job.Conclusion is not ("cancelled" or "skipped" or "action_required") &&
                    job.StartedAt is int started && started >= old.First && started <= repo.Observed)
                {
                    Write("""
                        INSERT OR IGNORE INTO waits VALUES
                        ($account,$owner,$job,$project,$mac,$started,$duration)
                        """, ("owner", repo.Owner), ("job", job.JobId), ("project", repo.Project),
                        ("mac", job.Runner == Runner.Mac), ("started", started), ("duration", started - old.First));
                }
                Write("DELETE FROM pending WHERE account=$account AND owner=$owner AND job=$job",
                    ("owner", repo.Owner), ("job", job.JobId));
            }
            // Disappearances, disabled watches and failed pages invalidate a wait.
            foreach (var (key, value) in pending.Where(p => p.Value.Valid))
                Write("UPDATE pending SET valid=0 WHERE account=$account AND owner=$owner AND job=$job",
                    ("owner", key.Item1), ("job", key.Item2));
        }

        // The seven-day retention promise also covers profiles that stop polling.
        foreach (var run in batch.Finished) Save(Write, run);
        bool erased = false;
        foreach (long run in batch.Deleted)
            erased |= Write("""
                DELETE FROM saved_runs WHERE account=$account AND run=$run;
                DELETE FROM saved_jobs WHERE account=$account AND run=$run;
                """, ("run", run));
        int cutoff = batch.At - HistoryAnalysis.Retention;
        bool text = SavedExpired(db, tx, cutoff);
        Write(text ? ExpireAll + ExpireSaved : ExpireAll, ("cutoff", cutoff));
        tx.Commit();
        if (text || erased) Compact(db);
    }

    public HistoryData Read(string owner, bool mac, int from, int to)
    {
        using var db = Open();
        var observations = new List<Observation>();
        var waits = new List<ObservedWait>();
        using var cmd = db.CreateCommand();
        cmd.CommandText = """
            SELECT at,session,complete,macs,hosted,mac_queue,queue,mac_limit,hosted_limit
            FROM samples WHERE account=$account AND owner=$owner AND at BETWEEN $start AND $end ORDER BY at;
            SELECT project,seconds FROM waits WHERE account=$account AND owner=$owner
              AND started BETWEEN $from AND $end AND ($mac=0 OR mac=1);
            """;
        cmd.Parameters.AddWithValue("$account", account);
        cmd.Parameters.AddWithValue("$owner", owner);
        cmd.Parameters.AddWithValue("$start", from - HistoryAnalysis.MaxGap);
        cmd.Parameters.AddWithValue("$from", from);
        cmd.Parameters.AddWithValue("$end", to);
        cmd.Parameters.AddWithValue("$mac", mac);
        using var r = cmd.ExecuteReader();
        while (r.Read()) observations.Add(new(r.GetInt32(0), r.GetString(1), r.GetBoolean(2),
            r.GetInt32(mac ? 3 : 4), r.GetInt32(mac ? 5 : 6), r.GetInt32(mac ? 7 : 8)));
        r.NextResult();
        while (r.Read()) waits.Add(new(r.GetString(0), r.GetInt32(1)));
        return new(observations.ToArray(), waits.ToArray());
    }

    public void Clear(int at)
    {
        using var db = Open();
        using var tx = db.BeginTransaction();
        using var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            DELETE FROM samples WHERE account=$account;
            DELETE FROM waits WHERE account=$account;
            DELETE FROM pending WHERE account=$account;
            DELETE FROM saved_runs WHERE account=$account;
            DELETE FROM saved_jobs WHERE account=$account;
            DELETE FROM alerts WHERE account=$account;
            INSERT OR REPLACE INTO cleared VALUES ($account,$at);
            """;
        cmd.Parameters.AddWithValue("$at", at);
        cmd.Parameters.AddWithValue("$account", account);
        cmd.ExecuteNonQuery();
        tx.Commit();
        Compact(db);
    }
}
