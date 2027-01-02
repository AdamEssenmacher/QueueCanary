using AdamE.Oahu;
using QueueCanary.Core;
using QueueCanary.GitHub;
using System.Text.Json;

namespace QueueCanary.App;

public sealed record SessionHealth(int Started, int Requests, int Failures, int Refreshes, int SkippedStarts,
    int Disappeared, int Gaps, int LastSuccess, int RateLimitedUntil);

/// Count CLI calls without keeping request paths, job titles or CLI output.
internal sealed class CountedApi(IGitHubApi inner) : IGitHubApi
{
    public int Requests, Failures;
    public async Task<JsonElement> GetAsync(string path, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        Interlocked.Increment(ref Requests);
        try { return await inner.GetAsync(path, token).ConfigureAwait(false); }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            Interlocked.Increment(ref Failures);
            throw;
        }
    }
}

public sealed partial class MonitorSession
{
    private readonly CountedApi api;
    private readonly StateSource<SessionHealth> health;
    public IOahuState<SessionHealth> Health => health;
    private readonly bool stress;
    private bool suspended;

    private void MeasureRefresh(ProjectSample[] prior, ProjectSample[] result)
    {
        var h = health.Current;
        int skipped = 0, missing = 0;
        bool gap = false;
        foreach (var (before, after) in prior.Zip(result))
        {
            if (!after.Fresh) { gap = true; continue; }
            if (!before.Fresh) continue;
            if (after.Observed - before.Observed > HistoryAnalysis.MaxGap) { gap = true; continue; }
            var latest = after.Jobs.ToDictionary(j => j.Id);
            foreach (var queued in before.Jobs.Where(j => j.Status == JobStatus.Queued))
            {
                if (!latest.TryGetValue(queued.Id, out var next)) missing++;
                else if (next.Status == JobStatus.Completed && next.Conclusion is not ("cancelled" or "skipped")) skipped++;
            }
        }
        health.Set(h with {
            Refreshes = h.Refreshes + 1, SkippedStarts = h.SkippedStarts + skipped,
            Disappeared = h.Disappeared + missing, Gaps = h.Gaps + (gap ? 1 : 0),
            LastSuccess = result.All(s => s.Fresh) ? Now : h.LastSuccess
        });
    }

    public void Suspend()
    {
        suspended = true;
        Stop();
        StartHistorySegment();
    }

    private void MarkWatchedStale(string issue)
    {
        samples = samples.Select(s => s with { Error = issue }).ToArray();
        health.Set(health.Current with { Gaps = health.Current.Gaps + 1 });
    }

    public void Resume()
    {
        suspended = false;
        resumedAt = Now;
        if (!connection.Current.Live) return;
        // Keep the last view and its selection, but never bridge the sleep interval.
        nextScan = 0;
        string issue = AutomaticRefreshPaused ? connection.Current.Issue : "Reconnecting";
        if (!AutomaticRefreshPaused) rateLimited = false;
        MarkWatchedStale(issue);
        foreach (var key in background.Keys.ToArray())
            background[key] = background[key].Select(s => s with { Error = issue }).ToArray();
        connection.Set(connection.Current with { Issue = issue, Refreshing = false });
        Publish(false);
        Refresh();
    }
}
