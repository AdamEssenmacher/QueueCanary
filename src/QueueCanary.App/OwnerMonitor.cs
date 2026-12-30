using AdamE.Oahu;
using QueueCanary.Core;
using QueueCanary.GitHub;

namespace QueueCanary.App;

public sealed record OwnerStats(string Owner, int Checked, int Total, int Oldest, int Macs, int MacLimit,
    int Hosted, int HostedLimit, int Queued, int MacQueued, string Issue);
public sealed record Coverage(OwnerStats Personal, OwnerStats Contributor, bool IncludePublic, bool Scanning,
    int BlockedUntil, int Remaining, int Reset);

public sealed partial class MonitorSession
{
    private readonly OwnerDiscovery discovery;
    private readonly StateSource<Coverage> coverage;
    public IOahuState<Coverage> Coverage => coverage;
    private ReferenceLimits limits;
    private readonly Action<ReferenceLimits>? persist;
    private readonly Dictionary<string, string> issues = [];
    private readonly Dictionary<string, ProjectSample[]> background = [];
    private CancellationTokenSource? scan;
    private ApiBudget? budget;
    private int nextScan;
    private int retryScan;

    public MonitorSession(ReferenceLimits? initial = null, Action<ReferenceLimits>? save = null, IUsageStore? store = null,
        string[]? watchlist = null, Action<string[]>? saveWatchlist = null, bool stress = false, IGitHubApi? source = null)
    {
        api = new(source ?? new GitHubCli());
        feed = new(api, TimeProvider.System);
        discovery = new(api, TimeProvider.System);
        this.stress = stress;
        this.saveWatchlist = saveWatchlist;
        if (watchlist != null && enabled.Overlaps(watchlist)) enabled.IntersectWith(watchlist);
        limits = initial is { Valid: true } ? initial : new();
        persist = save;
        storage = store;
        coverage = new(BuildCoverage([]));
        sample = new(Frame(0, 0, true));
    }

    public void Configure(ReferenceLimits value)
    {
        if (!connection.Current.Live) return;
        if (!value.Valid || value == limits) return;
        bool scopeChanged = value.IncludePublic != limits.IncludePublic;
        limits = value;
        persist?.Invoke(value);
        bool continueScan = scan != null || nextScan == 0;
        if (scopeChanged)
        {
            CancelScan();
            background.Remove(Replay.Plugin.Owner);
            issues.Remove(Replay.Plugin.Owner);
            if (value.IncludePublic || continueScan) nextScan = 0;
        }
        Publish(false);
        Record(false, Now);
        if (scopeChanged && (value.IncludePublic || continueScan)) ScanOwners();
    }

    private void CancelScan()
    {
        scan?.Cancel();
        scan = null;
    }

    private void ResetCoverage()
    {
        CancelScan();
        background.Clear();
        issues.Clear();
        nextScan = 0;
        coverage.Set(BuildCoverage([]));
    }

    // Separate cancellation and scheduling let the watched feed publish mid-scan.
    public void ScanOwners()
    {
        if (suspended || !connection.Current.Live || scan != null || Now < retryScan || connection.Current.Updated == 0) return;
        scan = new CancellationTokenSource();
        nextScan = 0;
        Publish(false);
        _ = Discover(scan);
    }

    private async Task Discover(CancellationTokenSource operation)
    {
        var token = operation.Token;
        var watched = samples.Select(s => s.Project).ToArray();
        string[] owners = limits.IncludePublic ? [Replay.Owner, Replay.Plugin.Owner] : [Replay.Owner];
        try
        {
            foreach (var owner in owners)
            {
                try
                {
                    await CheckBudget(token);
                    var inventory = await Task.Run(() => discovery.ListAsync(Replay.Owner, owner, watched, token), token);
                    token.ThrowIfCancellationRequested();
                    var prior = background.GetValueOrDefault(owner, []).ToDictionary(p => p.Project.Id,
                        StringComparer.OrdinalIgnoreCase);
                    var current = inventory.Select(p => prior.TryGetValue(p.Id, out var old) && p == old.Project
                        ? old : ProjectSample.Empty(p)).ToArray();
                    background[owner] = current;
                    issues.Remove(owner);
                    Publish(false);
                    // Process active repositories first. Only publish complete repository reads.
                    var order = Enumerable.Range(0, current.Length).OrderByDescending(i => current[i].Jobs.Length)
                        .ThenBy(i => current[i].Observed).ToArray();
                    int processed = 0;
                    foreach (var indices in order.Chunk(8))
                    {
                        if (processed > 0) await CheckBudget(token);
                        var batch = indices.Select(i => current[i]).ToArray();
                        var result = await Task.Run(() => discovery.ReadBatchAsync(batch, token), token);
                        token.ThrowIfCancellationRequested();
                        // Retry a transient failure once without repeating the whole inventory.
                        if (!result.Any(s => s.Error == "Rate limited"))
                        {
                            var retry = Enumerable.Range(0, result.Length).Where(i =>
                                result[i].Error is "GitHub timed out" or "GitHub unavailable" or "Run changing · retrying").ToArray();
                            if (retry.Length > 0 && retry.Length <= 2)
                            {
                                await Task.Delay(1500, token);
                                var failed = retry.Select(i => batch[i]).ToArray();
                                var retried = await Task.Run(() => discovery.ReadBatchAsync(failed, token), token);
                                token.ThrowIfCancellationRequested();
                                for (int i = 0; i < retry.Length; i++) result[retry[i]] = retried[i];
                            }
                        }
                        for (int i = 0; i < indices.Length; i++) current[indices[i]] = result[i];
                        processed += result.Length;
                        Publish(false);
                        if (result.Any(p => p.Error == "Rate limited"))
                        {
                            retryScan = Now + 300;
                            throw new FeedException("Rate limited");
                        }
                    }
                }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    token.ThrowIfCancellationRequested();
                    issues[owner] = e is FeedException ? e.Message : "Discovery unavailable";
                    if (background.TryGetValue(owner, out var previous))
                        background[owner] = previous.Select(s => s with { Error = issues[owner] }).ToArray();
                    if (retryScan > Now)
                    {
                        foreach (var pending in owners.SkipWhile(o => o != owner).Skip(1))
                        {
                            issues[pending] = issues[owner];
                            if (background.TryGetValue(pending, out var skipped))
                                background[pending] = skipped.Select(s => s with { Error = issues[owner] }).ToArray();
                        }
                        break;
                    }
                }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        finally
        {
            if (scan == operation)
            {
                scan = null;
                nextScan = Math.Max(Now + 600, retryScan);
                Publish(false);
                Record(false, Now);
            }
            operation.Dispose();
        }
    }

    private async Task CheckBudget(CancellationToken token)
    {
        var current = await Task.Run(() => discovery.BudgetAsync(token), token);
        token.ThrowIfCancellationRequested();
        budget = current;
        if (!current.Low) return;
        retryScan = Math.Max(Now + 60, current.Reset);
        throw new FeedException("API budget low");
    }

    public static OwnerStats Summarize(string owner, IEnumerable<ProjectSample> items, int macs, int hosted,
        string issue = "")
    {
        var sources = items.Where(s => s.Project.Owner == owner).ToArray();
        var fresh = sources.Where(s => s.Fresh && s.Observed > 0).ToArray();
        var usage = Usage.ForOwner(fresh.SelectMany(s => s.Jobs), owner);
        return new(owner, fresh.Length, sources.Length, fresh.Select(s => s.Observed).DefaultIfEmpty().Min(),
            usage.Macs, macs, usage.Hosted, hosted, usage.Queued, usage.MacQueued, issue);
    }

    private Coverage BuildCoverage(ProjectSample[] sources) => new(
        Summarize(Replay.Owner, sources, limits.Macs, limits.Hosted, issues.GetValueOrDefault(Replay.Owner, "")),
        Summarize(Replay.Plugin.Owner, sources, limits.ContributorMacs, limits.ContributorHosted,
            issues.GetValueOrDefault(Replay.Plugin.Owner, "")),
        limits.IncludePublic, scan != null, retryScan, budget?.Remaining ?? -1, budget?.Reset ?? 0);
}
