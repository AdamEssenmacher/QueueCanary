using System.Collections.Concurrent;
using AdamE.Oahu;
using QueueCanary.Core;

namespace QueueCanary.App;

public sealed record HistoryFilter(string Owner, bool Mac, int Hours);
public sealed record TrendPoint(int At, int Segment, int Running, int Queued, int Limit);
public sealed record WaitRow(string Project, int Count, int Median, int P95, int Longest);
public sealed record HistoryReport(HistoryFilter Filter, int AsOf, int Monitored, int Rated, int Full,
    int Episodes, int Longest, int Peak, int Samples, OahuList<TrendPoint> Points,
    WaitRow Waits, OahuList<WaitRow> Projects, string Error);

public sealed partial class MonitorSession
{
    private IUsageStore? storage;
    private static readonly HistoryFilter DefaultFilter = new("", true, 1);
    private HistoryFilter filter = DefaultFilter;
    private readonly StateSource<HistoryReport> report = new(EmptyReport(DefaultFilter));
    public IOahuState<HistoryReport> Report => report;
    private string historySession = "";
    private int requestNumber;
    private int clearedAt;
    private Task storageWork = Task.CompletedTask;
    public Task PendingHistory => storageWork;
    // Clears the disk refused, by history partition. They outlast an account switch
    // and run before anything else touches that partition.
    private readonly ConcurrentDictionary<string, int> failedClears = [];
    private string HistoryKey => profile?.HistoryKey ?? "";

    private void RetryClear(IUsageStore store, string key)
    {
        if (failedClears.TryGetValue(key, out int at)) Clear(store, key, at);
    }

    private void Clear(IUsageStore store, string key, int at)
    {
        failedClears[key] = at;
        store.Clear(at);
        failedClears.TryRemove(key, out _);
    }

    private static HistoryReport EmptyReport(HistoryFilter choice, string error = "") =>
        new(choice, 0, 0, 0, 0, 0, 0, 0, 0, default, new("", 0, 0, 0, 0), default, error);

    // A gap interrupts observations, but a pending report still belongs to this
    // profile until ResetProfile or a newer report request supersedes it.
    private void StartHistorySegment() => historySession = Guid.NewGuid().ToString("N");

    public void SelectHistory(HistoryFilter choice)
    {
        if (profile == null || choice.Owner.Length == 0 || choice.Hours is not (1 or 24 or 168) ||
            (choice.Owner != Login && choice.Owner != Contributor)) return;
        filter = choice;
        UpdateHistory();
    }

    public void ClearHistory()
    {
        if (storage == null) return;
        StartHistorySegment();
        clearedAt = Now;
        ForgetAll();
        // Nothing older remains to load. Runs that finished before now stay out of the new history.
        recalled = true;
        UpdateHistory(clear: true);
        Publish(false);
    }

    private void Record(bool watched, int now)
    {
        if (storage == null || !connection.Current.Live) return;
        var state = coverage.Current;
        CapacitySample SampleFor(OwnerStats s) =>
            new(s.Owner, s.Total > 0 && s.Checked == s.Total && s.Issue.Length == 0,
                s.Macs, s.Hosted, s.MacQueued, s.Queued, s.MacLimit, s.HostedLimit);
        // Incomplete observations are stored as explicit breaks, never as idle time.
        var personal = SampleFor(state.Personal);
        var contributor = SampleFor(state.Contributor);
        WatchedSample[]? readings = watched
            ? samples.Where(s => s.Fresh).Select(s => new WatchedSample(s.Project.Owner, s.Project.Name,
                s.Observed, s.Jobs.Where(j => j.Status != JobStatus.Queued || j.Since >= clearedAt).ToArray())).ToArray()
            : null;
        UpdateHistory(new(now, historySession, Contributor.Length == 0 ? [personal] : [personal, contributor], readings)
            { Finished = TakeUnsaved(), Deleted = deleted.ToArray() });
    }

    private static HistoryReport BuildReport(IUsageStore store, HistoryFilter choice, int now)
    {
        int from = now - choice.Hours * 3600;
        var data = store.Read(choice.Owner, choice.Mac, from, now);
        var stats = HistoryAnalysis.Analyze(data.Observations, from, now);
        static WaitRow Row(string name, IEnumerable<ObservedWait> values)
        {
            var w = HistoryAnalysis.Summarize(name, values);
            return new(w.Project, w.Count, w.Median, w.P95, w.Longest);
        }
        return new(choice, now, stats.Seconds, stats.RatedSeconds, stats.FullSeconds, stats.Episodes,
            stats.Longest, stats.Peak, stats.Samples,
            stats.Points.Select(p => new TrendPoint(p.At, p.Segment, p.Running, p.Queued, p.Limit)).ToOahuList(),
            Row("All watched", data.Waits),
            data.Waits.GroupBy(w => w.Project).Select(g => Row(g.Key, g)).OrderByDescending(r => r.P95).ToOahuList(), "");
    }

    // Serialize disk operations off the owning loop. A later filter, clear or mode
    // change invalidates the pending screen result without discarding its write.
    private async void UpdateHistory(HistoryBatch? batch = null, bool clear = false)
    {
        var store = storage;
        if (store == null) return;
        var choice = filter;
        int sequence = ++requestNumber;
        int now = Now, version = memoryVersion, cleared = clearedAt;
        string key = HistoryKey;
        var next = storageWork.ContinueWith(_ =>
        {
            if (clear) Clear(store, key, cleared);
            else RetryClear(store, key);
            if (batch != null) store.Append(batch);
            return BuildReport(store, choice, now);
        }, TaskScheduler.Default);
        storageWork = next;
        HistoryReport value;
        try { value = await next; }
        catch (Exception)
        {
            PutBack(batch, version);
            value = EmptyReport(choice, failedClears.ContainsKey(key) ? "Could not clear history. QueueCanary will keep trying." : "Local history unavailable. Check storage access.");
        }
        if (sequence == requestNumber && connection.Current.Live) report.Set(value);
    }
}
