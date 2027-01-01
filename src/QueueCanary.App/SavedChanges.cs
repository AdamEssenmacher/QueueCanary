using Microsoft.Data.Sqlite;
using QueueCanary.Core;

namespace QueueCanary.App;

/// A finished run with any finished jobs the app loaded for it. Changes are rebuilt from these.
public sealed record SavedRun(Repository Project, Workflow Run, Job[] Jobs);

public enum AlertKind { Failure, LongWait }

/// What the user has seen or been told about. A failure belongs to one attempt of a run, a wait to one job.
public sealed record Alert(AlertKind Kind, long Id, int Attempt, int At, bool Seen = false, bool Notified = false);

/// When a watched repository, by lowercase owner/name, started counting failures.
public sealed record Baseline(string Repository, int At);

public sealed record SavedActivity(SavedRun[] Runs, Alert[] Alerts, int ClearedAt)
{
    public Baseline[] Baselines { get; init; } = [];
    public RunnerWait[] Waits { get; init; } = [];
    public static SavedActivity Empty { get; } = new([], [], 0);
}

public sealed partial class UsageStore
{
    private const string ChangeTables = """
        CREATE TABLE IF NOT EXISTS saved_runs (
          account TEXT, owner TEXT, repo TEXT, run INTEGER, attempt INTEGER, number INTEGER, workflow INTEGER,
          name TEXT, branch TEXT, conclusion TEXT, event TEXT, title TEXT, commit_id TEXT, source TEXT, actor TEXT,
          pull INTEGER, created INTEGER, finished INTEGER, PRIMARY KEY(account, run));
        CREATE TABLE IF NOT EXISTS saved_jobs (
          account TEXT, run INTEGER, job INTEGER, name TEXT, runner TEXT, labels TEXT, conclusion TEXT,
          since INTEGER, started INTEGER, ended INTEGER, run_finished INTEGER, PRIMARY KEY(account, run, job));
        CREATE TABLE IF NOT EXISTS alerts (
          account TEXT, kind TEXT, id INTEGER, attempt INTEGER, at INTEGER, seen INTEGER, notified INTEGER,
          PRIMARY KEY(account, kind, id, attempt));
        CREATE TABLE IF NOT EXISTS cleared (account TEXT PRIMARY KEY, at INTEGER);
        CREATE TABLE IF NOT EXISTS runner_waits (
          account TEXT, owner TEXT, job INTEGER, project TEXT, kind TEXT, started INTEGER, seconds INTEGER,
          PRIMARY KEY(account, owner, job));
        CREATE TABLE IF NOT EXISTS baselines (account TEXT, repo TEXT, at INTEGER, PRIMARY KEY(account, repo));
        CREATE TABLE IF NOT EXISTS rewrite_due (due INTEGER);
        """;

    private const string ExpireAll = """
        DELETE FROM samples WHERE at < $cutoff;
        DELETE FROM waits WHERE started < $cutoff;
        DELETE FROM runner_waits WHERE started < $cutoff;
        DELETE FROM pending WHERE last_seen < $cutoff;
        DELETE FROM alerts WHERE at < $cutoff;
        """;

    // Erasing text fully means rewriting the file. Once anything is too old, take the next
    // hour's records with it, so that happens at most hourly.
    private const string ExpireSaved = """
        DELETE FROM saved_runs WHERE finished < $cutoff + 3600;
        DELETE FROM saved_jobs WHERE run_finished < $cutoff + 3600;
        """;

    private const string NoteRewrite = "INSERT INTO rewrite_due SELECT 1 WHERE NOT EXISTS(SELECT 1 FROM rewrite_due);";

    private static bool Exists(SqliteConnection db, SqliteTransaction? tx, string query, int cutoff = 0)
    {
        using var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = $"SELECT EXISTS({query})";
        cmd.Parameters.AddWithValue("$cutoff", cutoff);
        return (long)cmd.ExecuteScalar()! != 0;
    }

    private static string Expiry(SqliteConnection db, SqliteTransaction tx, int cutoff) =>
        Exists(db, tx, "SELECT 1 FROM saved_runs WHERE finished < $cutoff", cutoff) ? ExpireAll + ExpireSaved + NoteRewrite : ExpireAll;

    // secure_delete can miss copies that SQLite leaves when it moves records between pages.
    private static void Compact(SqliteConnection db)
    {
        using var cmd = db.CreateCommand();
        cmd.CommandText = "PRAGMA temp_store=MEMORY; VACUUM; DELETE FROM rewrite_due;";
        cmd.ExecuteNonQuery();
    }

    // The records are already gone, so a full or busy disk only postpones this to the next use.
    private static void CompactIfDue(SqliteConnection db)
    {
        try { if (Exists(db, null, "SELECT 1 FROM rewrite_due")) Compact(db); }
        catch (SqliteException) { }
    }

    private delegate void Writer(string sql, params (string Key, object Value)[] parameters);

    // Replacing a run replaces its jobs too, so a rerun never mixes attempts.
    private static void Save(Writer write, SavedRun saved)
    {
        var run = saved.Run;
        write("""
            INSERT OR REPLACE INTO saved_runs VALUES ($account,$owner,$repo,$run,$attempt,$number,$workflow,
              $name,$branch,$conclusion,$event,$title,$commit,$source,$actor,$pull,$created,$finished);
            DELETE FROM saved_jobs WHERE account=$account AND run=$run;
            """, ("owner", saved.Project.Owner), ("repo", saved.Project.Id), ("run", run.Id), ("attempt", run.Attempt),
            ("number", run.Number), ("workflow", run.WorkflowId), ("name", run.Name), ("branch", run.Branch),
            ("conclusion", run.Conclusion), ("event", run.Origin.Event), ("title", run.Origin.Title),
            ("commit", run.Origin.Commit), ("source", run.Origin.Source), ("actor", run.Origin.Actor),
            ("pull", run.Origin.PullRequest), ("created", run.Created), ("finished", run.Finished));
        foreach (var job in saved.Jobs)
            write("""
                INSERT INTO saved_jobs VALUES
                ($account,$run,$job,$name,$runner,$labels,$conclusion,$since,$started,$ended,$finished)
                """, ("run", run.Id), ("job", job.JobId), ("name", job.Name), ("runner", job.Runner.ToString()),
                ("labels", job.Labels), ("conclusion", job.Conclusion), ("since", job.Since),
                ("started", job.StartedAt ?? (object)DBNull.Value), ("ended", job.End ?? (object)DBNull.Value),
                ("finished", run.Finished));
    }

    public SavedActivity Load(int now)
    {
        using var db = Open();
        using (var tx = db.BeginTransaction())
        using (var expire = db.CreateCommand())
        {
            int cutoff = now - HistoryAnalysis.Retention;
            expire.Transaction = tx;
            expire.CommandText = Expiry(db, tx, cutoff);
            expire.Parameters.AddWithValue("$cutoff", cutoff);
            expire.ExecuteNonQuery();
            tx.Commit();
        }
        CompactIfDue(db);
        using var cmd = db.CreateCommand();
        cmd.CommandText = """
            SELECT run,job,name,runner,labels,conclusion,since,started,ended FROM saved_jobs WHERE account=$account;
            SELECT owner,repo,run,attempt,number,workflow,name,branch,conclusion,event,title,commit_id,source,actor,
              pull,created,finished FROM saved_runs WHERE account=$account;
            SELECT kind,id,attempt,at,seen,notified FROM alerts WHERE account=$account;
            SELECT at FROM cleared WHERE account=$account;
            SELECT repo,at FROM baselines WHERE account=$account;
            SELECT owner,job,project,kind,started,seconds FROM runner_waits WHERE account=$account;
            """;
        cmd.Parameters.AddWithValue("$account", account);
        using var r = cmd.ExecuteReader();
        var rows = new List<(long Run, Job Job)>();
        while (r.Read())
            rows.Add((r.GetInt64(0), new("", new("", "", ""), r.GetString(2), "", "", 0, 0,
                Enum.TryParse<Runner>(r.GetString(3), out var runner) ? runner : Runner.Unknown, r.GetString(4),
                JobStatus.Completed, r.GetInt32(6), r.IsDBNull(8) ? null : r.GetInt32(8), r.GetInt64(0), "",
                r.GetString(5), "completed", r.GetInt64(1), r.IsDBNull(7) ? null : r.GetInt32(7))));
        var jobs = rows.ToLookup(x => x.Run, x => x.Job);
        r.NextResult();
        var runs = new List<SavedRun>();
        while (r.Read())
        {
            var project = new Repository(r.GetString(1), r.GetString(0), r.GetString(1));
            var run = new Workflow(r.GetInt64(2), r.GetInt32(3), r.GetInt32(4), r.GetString(6), r.GetString(7),
                "completed", r.GetString(8))
            {
                WorkflowId = r.GetInt64(5), Created = r.GetInt32(15), Finished = r.GetInt32(16),
                Origin = new(r.GetString(9), r.GetString(10), r.GetString(11), r.GetString(12), r.GetString(13), r.GetInt32(14))
            };
            runs.Add(new(project, run, jobs[run.Id].Select(j => j with {
                Id = Job.Key(project, run.Id, run.Attempt, j.JobId), Project = project, Workflow = run.Name,
                Branch = run.Branch, Run = run.Number, Attempt = run.Attempt, Url = Job.Link(project, run.Id, j.JobId)
            }).ToArray()));
        }
        r.NextResult();
        var alerts = new List<Alert>();
        while (r.Read())
            if (Enum.TryParse<AlertKind>(r.GetString(0), out var kind))
                alerts.Add(new(kind, r.GetInt64(1), r.GetInt32(2), r.GetInt32(3), r.GetBoolean(4), r.GetBoolean(5)));
        r.NextResult();
        int cleared = r.Read() ? r.GetInt32(0) : 0;
        r.NextResult();
        var baselines = new List<Baseline>();
        while (r.Read()) baselines.Add(new(r.GetString(0), r.GetInt32(1)));
        r.NextResult();
        var waits = new List<RunnerWait>();
        while (r.Read()) waits.Add(new(r.GetString(0), r.GetInt64(1), r.GetString(2), r.GetString(3), r.GetInt32(4), r.GetInt32(5)));
        return new(runs.ToArray(), alerts.ToArray(), cleared) { Baselines = baselines.ToArray(), Waits = waits.ToArray() };
    }

    // Seen and notified only ever turn on.
    public void Mark(Alert alert)
    {
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = """
            INSERT INTO alerts VALUES ($account,$kind,$id,$attempt,$at,$seen,$notified)
            ON CONFLICT(account,kind,id,attempt) DO UPDATE SET
              seen=max(seen,excluded.seen), notified=max(notified,excluded.notified);
            """;
        foreach (var (key, value) in new (string, object)[] { ("$account", account), ("$kind", alert.Kind.ToString()),
            ("$id", alert.Id), ("$attempt", alert.Attempt), ("$at", alert.At), ("$seen", alert.Seen), ("$notified", alert.Notified) })
            cmd.Parameters.AddWithValue(key, value);
        cmd.ExecuteNonQuery();
    }
}
