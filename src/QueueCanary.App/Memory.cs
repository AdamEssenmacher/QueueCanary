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
        alerts.Clear();
        unsaved.Clear();
        deleted.Clear();
        rechecked.Clear();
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
        clearedAt = Math.Max(clearedAt, saved.ClearedAt);
        recalling = false;
        recalled = true;
        Remember();
        Publish(false);
    }

    private void Remember()
    {
        foreach (long id in samples.Where(s => s.Fresh).SelectMany(s => s.Deleted))
        {
            deleted.Add(id);
            memory.Remove(id);
        }
        foreach (long id in samples.Where(s => s.Fresh && s.Observed > 0).SelectMany(s => s.Rechecked)) rechecked[id] = Now;
        if (!recalled) { Recall(); return; }
        int oldest = Now - HistoryAnalysis.Retention;
        foreach (long id in memory.Where(m => m.Value.Run.Finished < oldest).Select(m => m.Key).ToArray()) memory.Remove(id);
        foreach (var key in alerts.Where(a => a.Value.At < oldest).Select(a => a.Key).ToArray()) alerts.Remove(key);
        foreach (var source in samples.Where(s => s.Fresh))
        {
            var jobs = source.Jobs.Where(j => j.Status == JobStatus.Completed && j.JobId > 0).ToLookup(j => (j.RunId, j.Attempt));
            foreach (var run in source.Runs.Where(r => !r.Active && r.Finished >= oldest && r.Finished > clearedAt))
            {
                var old = memory.GetValueOrDefault(run.Id);
                if (old?.Run.Attempt > run.Attempt) continue;
                var loaded = jobs[(run.Id, run.Attempt)].OrderBy(j => j.JobId).ToArray();
                if (loaded.Length == 0 && old?.Run.Attempt == run.Attempt) loaded = old.Jobs;
                var latest = Numbered(run);
                if (old != null && old.Run == latest && old.Jobs.SequenceEqual(loaded)) continue;
                memory[run.Id] = new(source.Project, latest, loaded);
                unsaved.Add(run.Id);
            }
        }
    }

    // GitHub drops the number once a pull request closes. Keep the one already known.
    private Workflow Numbered(Workflow run) =>
        run.Origin.PullRequest == 0 && memory.TryGetValue(run.Id, out var old) && old.Run.Origin.PullRequest > 0
            ? run with { Origin = run.Origin with { PullRequest = old.Run.Origin.PullRequest } } : run;

    private SavedRun[] TakeUnsaved()
    {
        var batch = unsaved.Where(memory.ContainsKey).Select(id => memory[id]).ToArray();
        unsaved.Clear();
        return batch;
    }

    private void PutBack(HistoryBatch? batch, int version)
    {
        if (batch != null && version == memoryVersion) unsaved.UnionWith(batch.Finished.Select(f => f.Run.Id));
    }

    private IEnumerable<SavedRun> Shown(Repository project) => memory.Values.Where(m =>
        m.Run.Finished >= Now - ShownSeconds && m.Project.Owner == project.Owner &&
        m.Project.Id.Equals(project.Id, StringComparison.OrdinalIgnoreCase));

    // A saved failure may since have been rerun or deleted, and GitHub's recent runs may never mention it again.
    private ProjectSample WithRechecks(ProjectSample source) => source with {
        Recheck = Shown(source.Project).Select(m => m.Run).Where(r => r.Unsuccessful &&
            Now - rechecked.GetValueOrDefault(r.Id) >= RecheckSeconds).ToArray()
    };

    /// Add the last day's finished work to a live sample. The live sample always wins.
    private ProjectSample WithMemory(ProjectSample source)
    {
        var live = source.Runs.GroupBy(r => r.Id).ToDictionary(g => g.Key, g => g.Max(r => r.Attempt));
        var loaded = source.Jobs.Select(j => j.RunId).ToHashSet();
        var known = Shown(source.Project).ToArray();
        return source with {
            Runs = [.. source.Runs.Select(Numbered), .. known.Where(m => !live.ContainsKey(m.Run.Id)).Select(m => m.Run)],
            Jobs = [.. source.Jobs, .. known.Where(m => !loaded.Contains(m.Run.Id) &&
                    (!live.TryGetValue(m.Run.Id, out int attempt) || attempt == m.Run.Attempt))
                .SelectMany(m => m.Jobs).Select(j => j with { Project = source.Project })]
        };
    }

    public Alert? AlertFor(AlertKind kind, long id, int attempt = 1) => alerts.GetValueOrDefault((kind, id, attempt));

    /// Record that the user saw an alert or was notified, so a restart does not repeat it.
    public async void MarkAlert(AlertKind kind, long id, int attempt = 1, bool seen = false, bool notified = false)
    {
        if (storage is not { } store) return;
        var old = AlertFor(kind, id, attempt);
        var alert = new Alert(kind, id, attempt, old?.At ?? Now, seen || old?.Seen == true, notified || old?.Notified == true);
        if (alert == old) return;
        alerts[(kind, id, attempt)] = alert;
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
