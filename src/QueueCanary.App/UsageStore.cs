using Microsoft.Data.Sqlite;
using QueueCanary.Core;

namespace QueueCanary.App;

public sealed record CapacitySample(string Owner, bool Complete, int Macs, int Hosted, int MacQueued,
    int Queued, int MacLimit, int HostedLimit);
/// Waits is null unless watched repositories were read.
public sealed record HistoryBatch(int At, string Session, CapacitySample[] Owners, RunnerWait[]? Waits)
{
    public SavedRun[] Finished { get; init; } = [];
    /// Runs deleted on GitHub.
    public long[] Deleted { get; init; } = [];
    /// Replaces every saved baseline. Null leaves them alone.
    public Baseline[]? Baselines { get; init; }
}
public sealed record HistoryData(Observation[] Observations, ObservedWait[] Waits);

public interface IUsageStore
{
    void Append(HistoryBatch batch);
    HistoryData Read(string owner, bool mac, int from, int to);
    void Clear(int at);
    SavedActivity Load(int now);
    void Mark(Alert alert);
    /// Replaces every saved baseline.
    void Save(Baseline[] baselines);
    /// Saves one baseline and leaves the others alone.
    void Save(Baseline baseline);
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
                -- Earlier versions timed waits themselves. Their rows remain until they expire.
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
        void Write(string sql, params (string Key, object Value)[] parameters)
        {
            using var cmd = db.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = sql;
            cmd.Parameters.AddWithValue("$account", account);
            foreach (var (name, value) in parameters) cmd.Parameters.AddWithValue("$" + name, value);
            cmd.ExecuteNonQuery();
        }

        foreach (var owner in batch.Owners)
            Write("""
                INSERT OR REPLACE INTO samples VALUES
                ($account,$owner,$at,$session,$complete,$macs,$hosted,$macQueue,$queue,$macLimit,$hostedLimit)
                """, ("owner", owner.Owner), ("at", batch.At), ("session", batch.Session),
                ("complete", owner.Complete), ("macs", owner.Macs), ("hosted", owner.Hosted),
                ("macQueue", owner.MacQueued), ("queue", owner.Queued), ("macLimit", owner.MacLimit),
                ("hostedLimit", owner.HostedLimit));

        foreach (var wait in batch.Waits ?? [])
            Write("INSERT OR IGNORE INTO runner_waits VALUES ($account,$owner,$job,$project,$kind,$started,$seconds)",
                ("owner", wait.Owner), ("job", wait.JobId), ("project", wait.Project), ("kind", wait.Kind),
                ("started", wait.Started), ("seconds", wait.Seconds));
        if (batch.Baselines != null) Save(db, tx, batch.Baselines);

        // The seven-day retention promise also covers profiles that stop polling.
        foreach (var run in batch.Finished) Save(Write, run);
        foreach (long run in batch.Deleted)
            Write("""
                INSERT INTO rewrite_due SELECT 1 FROM saved_runs WHERE account=$account AND run=$run;
                DELETE FROM saved_runs WHERE account=$account AND run=$run;
                DELETE FROM saved_jobs WHERE account=$account AND run=$run;
                """, ("run", run));
        int cutoff = batch.At - HistoryAnalysis.Retention;
        Write(Expiry(db, tx, cutoff), ("cutoff", cutoff));
        tx.Commit();
        CompactIfDue(db);
    }

    public void Save(Baseline[] baselines)
    {
        using var db = Open();
        using var tx = db.BeginTransaction();
        Save(db, tx, baselines);
        tx.Commit();
    }

    public void Save(Baseline baseline)
    {
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = "INSERT OR REPLACE INTO baselines VALUES ($account,$repo,$at)";
        cmd.Parameters.AddWithValue("$account", account);
        cmd.Parameters.AddWithValue("$repo", baseline.Repository);
        cmd.Parameters.AddWithValue("$at", baseline.At);
        cmd.ExecuteNonQuery();
    }

    private void Save(SqliteConnection db, SqliteTransaction tx, Baseline[] baselines)
    {
        using var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "DELETE FROM baselines WHERE account=$account";
        cmd.Parameters.AddWithValue("$account", account);
        cmd.ExecuteNonQuery();
        cmd.CommandText = "INSERT INTO baselines VALUES ($account,$repo,$at)";
        var repo = cmd.Parameters.Add("$repo", SqliteType.Text);
        var at = cmd.Parameters.Add("$at", SqliteType.Integer);
        foreach (var baseline in baselines)
        {
            (repo.Value, at.Value) = (baseline.Repository, baseline.At);
            cmd.ExecuteNonQuery();
        }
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
            SELECT project,seconds FROM runner_waits WHERE account=$account AND owner=$owner
              AND started BETWEEN $from AND $end AND (kind=$macKind OR ($mac=0 AND kind=$hostedKind))
            UNION ALL SELECT project,seconds FROM waits old WHERE account=$account AND owner=$owner
              AND started BETWEEN $from AND $end AND ($mac=0 OR mac=1) AND NOT EXISTS
              (SELECT 1 FROM runner_waits WHERE account=$account AND owner=$owner AND job=old.job);
            """;
        cmd.Parameters.AddWithValue("$account", account);
        cmd.Parameters.AddWithValue("$owner", owner);
        cmd.Parameters.AddWithValue("$start", from - HistoryAnalysis.MaxGap);
        cmd.Parameters.AddWithValue("$from", from);
        cmd.Parameters.AddWithValue("$end", to);
        cmd.Parameters.AddWithValue("$mac", mac);
        cmd.Parameters.AddWithValue("$macKind", RunnerWait.Mac);
        cmd.Parameters.AddWithValue("$hostedKind", RunnerWait.Hosted);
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
            DELETE FROM runner_waits WHERE account=$account;
            DELETE FROM pending WHERE account=$account;
            DELETE FROM baselines WHERE account=$account;
            DELETE FROM saved_runs WHERE account=$account;
            DELETE FROM saved_jobs WHERE account=$account;
            DELETE FROM alerts WHERE account=$account;
            INSERT OR REPLACE INTO cleared VALUES ($account,$at);
            """ + NoteRewrite;
        cmd.Parameters.AddWithValue("$at", at);
        cmd.Parameters.AddWithValue("$account", account);
        cmd.ExecuteNonQuery();
        tx.Commit();
        Compact(db);
    }
}
