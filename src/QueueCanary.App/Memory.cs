using QueueCanary.Core;
using QueueCanary.GitHub;

namespace QueueCanary.App;

/// Finished runs from the last seven days, restored from disk when a profile becomes active.
/// Display only. Capacity and queue waits never read from here.
public sealed partial class MonitorSession
{
    private const int ShownSeconds = 86400;
    private const int RecheckSeconds = 600;
    private readonly Dictionary<long, SavedRun> memory = [];
    // Work that finished before the saved runs loaded.
    private readonly Dictionary<long, SavedRun> early = [];
    private readonly Dictionary<(AlertKind, long, int), Alert> alerts = [];
    // Runs to include in the next write. A failed write puts them back.
    private readonly HashSet<long> unsaved = [];
    // Runs deleted on GitHub this session. Every write removes them, so a failed one needs no retry.
    private readonly HashSet<long> deleted = [];
    private readonly Dictionary<long, int> rechecked = [];
    private int memoryVersion;
    private bool recalled, recalling;

    private void ForgetAll()
    {
        memoryVersion++;
        memory.Clear();
        early.Clear();
        firstReads.Clear();
        alerts.Clear();
        unsaved.Clear();
        deleted.Clear();
        rechecked.Clear();
        StopCatchUp();
        caughtUp.Clear();
        catchUpAfter.Clear();
        askJobsAt.Clear();
        unsavedWaits.Clear();
        measured.Clear();
        recentWaits.Clear();
        recalled = recalling = false;
    }

    // Nothing is saved until this finishes. A fresh read can know less than the saved run,
    // for example after GitHub stops reporting a pull request number.
    private async void Recall()
    {
        var store = storage;
        if (store == null || recalled || recalling) return;
        recalling = true;
        int version = memoryVersion, now = Now;
        string key = HistoryKey;
        var next = storageWork.ContinueWith(_ =>
        {
            RetryClear(store, key);
            return store.Load(now);
        }, TaskScheduler.Default);
        storageWork = next;
        SavedActivity saved;
        try { saved = await next; }
        catch (Exception)
        {
            // The usage report already shows storage errors. The next refresh tries again.
            if (version == memoryVersion) recalling = false;
            return;
        }
        if (version != memoryVersion) return;
        foreach (var run in saved.Runs.Where(r => !deleted.Contains(r.Run.Id))) memory[run.Run.Id] = run;
        foreach (var alert in saved.Alerts)
        {
            var id = (alert.Kind, alert.Id, alert.Attempt);
            var marked = alerts.GetValueOrDefault(id);
            alerts[id] = alert with { Seen = alert.Seen || marked?.Seen == true, Notified = alert.Notified || marked?.Notified == true };
        }
        foreach (var baseline in saved.Baselines) baselines.TryAdd(baseline.Repository, baseline.At);
        clearedAt = Math.Max(clearedAt, saved.ClearedAt);
        foreach (long id in unsavedWaits.Values.Where(w => w.Started <= clearedAt).Select(w => w.JobId).ToArray()) unsavedWaits.Remove(id);
        foreach (var wait in saved.Waits) recentWaits.TryAdd(wait.JobId, wait);
        foreach (long id in recentWaits.Values.Where(w => w.Started <= clearedAt).Select(w => w.JobId).ToArray()) recentWaits.Remove(id);
        recalling = false;
        recalled = true;
        foreach (var run in early.Values) Keep(run);
        early.Clear();
        Remember();
        Publish(false);
        // Save what arrived during the load now.
        if (unsaved.Count > 0 || unsavedWaits.Count > 0) SaveFinished(TakeWaits());
        else if (!saved.Baselines.ToHashSet().SetEquals(SavedBaselines())) SaveBaselines();
        CatchUp();
    }

    private void Remember()
    {
        foreach (long id in samples.Where(s => s.Fresh).SelectMany(s => s.Deleted))
        {
            deleted.Add(id);
            memory.Remove(id);
            early.Remove(id);
        }
        foreach (long id in samples.Where(s => s.Fresh && s.Observed > 0).SelectMany(s => s.Rechecked)) rechecked[id] = Now;
        // A run can leave the sample before a slow load finishes, so collect it now and save it later.
        foreach (var run in samples.Where(s => s.Fresh).SelectMany(FinishedIn))
            if (recalled) Keep(run);
            else Merge(early, run);
        foreach (var job in samples.Where(s => s.Fresh).SelectMany(s => s.Jobs)) Measure(job);
        if (!recalled)
        {
            foreach (var source in samples.Where(s => s.Fresh)) firstReads.TryAdd(BaselineKey(source.Project), Now);
            Recall();
            return;
        }
        SetBaselines();
        int oldest = Now - HistoryAnalysis.Retention;
        foreach (long id in memory.Where(m => m.Value.Run.Finished < oldest).Select(m => m.Key).ToArray()) memory.Remove(id);
        foreach (long id in recentWaits.Where(w => w.Value.Started < oldest).Select(w => w.Key).ToArray()) recentWaits.Remove(id);
        foreach (var key in alerts.Where(a => a.Value.At < oldest).Select(a => a.Key).ToArray()) alerts.Remove(key);
    }

    private static IEnumerable<SavedRun> FinishedIn(ProjectSample source)
    {
        var jobs = source.Jobs.Where(j => j.Status == JobStatus.Completed && j.JobId > 0).ToLookup(j => (j.RunId, j.Attempt));
        return source.Runs.Where(r => !r.Active && r.Finished > 0).Select(r =>
            new SavedRun(source.Project, r, Savable(jobs[(r.Id, r.Attempt)])));
    }

    // Waits are saved on their own, so a restored job compares equal to a fresh one.
    private static Job[] Savable(IEnumerable<Job> jobs) =>
        jobs.OrderBy(j => j.JobId).Select(j => j with { QueuedAt = null }).ToArray();

    private void Keep(SavedRun run)
    {
        if (run.Run.Finished < Now - HistoryAnalysis.Retention || run.Run.Finished <= clearedAt) return;
        if (Merge(memory, run)) unsaved.Add(run.Run.Id);
    }

    /// Add what a fresh read knows without losing what an earlier one knew. False if nothing changed.
    private static bool Merge(Dictionary<long, SavedRun> known, SavedRun fresh)
    {
        var old = known.GetValueOrDefault(fresh.Run.Id);
        if (old?.Run.Attempt > fresh.Run.Attempt) return false;
        if (fresh.Jobs.Length == 0 && old?.Run.Attempt == fresh.Run.Attempt) fresh = fresh with { Jobs = old.Jobs };
        fresh = fresh with { Run = Numbered(fresh.Run, old) };
        if (old != null && old.Run == fresh.Run && old.Jobs.SequenceEqual(fresh.Jobs)) return false;
        known[fresh.Run.Id] = fresh;
        return true;
    }

    // GitHub drops the number once a pull request closes. Keep the one already known.
    private static Workflow Numbered(Workflow run, SavedRun? old) =>
        run.Origin.PullRequest == 0 && old?.Run.Origin.PullRequest is > 0 and int number
            ? run with { Origin = run.Origin with { PullRequest = number } } : run;

    private SavedRun[] TakeUnsaved()
    {
        var batch = unsaved.Where(memory.ContainsKey).Select(id => memory[id]).ToArray();
        unsaved.Clear();
        return batch;
    }

    private void PutBack(HistoryBatch? batch, int version)
    {
        if (batch == null || version != memoryVersion) return;
        unsaved.UnionWith(batch.Finished.Select(f => f.Run.Id));
        foreach (var wait in batch.Waits ?? []) unsavedWaits.TryAdd(wait.JobId, wait);
    }

    private IEnumerable<SavedRun> Shown(Repository project) => memory.Values.Where(m =>
        m.Run.Finished >= Now - ShownSeconds && m.Project.Owner == project.Owner &&
        m.Project.Id.Equals(project.Id, StringComparison.OrdinalIgnoreCase));

    // A saved failure may since have been rerun or deleted, and GitHub's recent runs may never mention it again.
    // After its first hour, a run is reread only if the hourly list did not confirm it.
    private ProjectSample WithRechecks(ProjectSample source) => source with {
        Recheck = Shown(source.Project).Select(m => m.Run).Where(r => r.Unsuccessful &&
            Now - rechecked.GetValueOrDefault(r.Id) >= (Now - r.Finished < CatchUpSeconds ? RecheckSeconds : CatchUpSeconds)).ToArray()
    };

    /// Add the last day's finished work to a live sample. The live sample always wins.
    private ProjectSample WithMemory(ProjectSample source)
    {
        var live = source.Runs.GroupBy(r => r.Id).ToDictionary(g => g.Key, g => g.Max(r => r.Attempt));
        var loaded = source.Jobs.Select(j => j.RunId).ToHashSet();
        var known = Shown(source.Project).ToArray();
        return source with {
            Runs = [.. source.Runs.Select(r => Numbered(r, memory.GetValueOrDefault(r.Id))), .. known.Where(m => !live.ContainsKey(m.Run.Id)).Select(m => m.Run)],
            Jobs = [.. source.Jobs, .. known.Where(m => !loaded.Contains(m.Run.Id) &&
                    (!live.TryGetValue(m.Run.Id, out int attempt) || attempt == m.Run.Attempt))
                .SelectMany(m => m.Jobs).Select(j => j with { Project = source.Project })]
        };
    }

    public Alert? AlertFor(AlertKind kind, long id, int attempt = 1) => alerts.GetValueOrDefault((kind, id, attempt));

    /// Record that the user saw an alert or was notified, so a restart does not repeat it.
    public async void MarkAlert(AlertKind kind, long id, int attempt = 1, bool seen = false, bool notified = false)
    {
        var old = AlertFor(kind, id, attempt);
        var alert = new Alert(kind, id, attempt, old?.At ?? Now, seen || old?.Seen == true, notified || old?.Notified == true);
        if (alert == old) return;
        alerts[(kind, id, attempt)] = alert;
        if (storage is not { } store) return;
        string key = HistoryKey;
        var next = storageWork.ContinueWith(_ =>
        {
            RetryClear(store, key);
            store.Mark(alert);
        }, TaskScheduler.Default);
        storageWork = next;
        // The alert still counts for this session if the disk is unavailable.
        try { await next; } catch (Exception) { }
    }
}
