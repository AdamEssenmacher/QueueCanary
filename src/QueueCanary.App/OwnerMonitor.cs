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
    private readonly Dictionary<string, string> issues = [];
    private readonly Dictionary<string, ProjectSample[]> background = [];
    private CancellationTokenSource? scan;
    private int nextScan;

    public MonitorSession(ProfileStore? profiles = null, Func<string, IUsageStore>? historyFor = null,
        bool stress = false, IGitHubApi? source = null, TimeProvider? timeProvider = null)
    {
        this.profiles = profiles ?? ProfileStore.InMemory();
        this.historyFor = historyFor;
        clock = timeProvider ?? TimeProvider.System;
        polling = new(clock);
        health = new(new(Now, 0, 0, 0, 0, 0, 0, 0, 0));
        api = new(source ?? new GitHubCli());
        feed = new(api, clock);
        discovery = new(api, clock);
        this.stress = stress;
        coverage = new(BuildCoverage([]));
        sample = new(Frame(0, 0, true));
    }

    public void Configure(ReferenceLimits value)
    {
        if (profile == null) return;
        if (!value.Valid || value == Limits) return;
        bool scopeChanged = value.IncludePublic != Limits.IncludePublic;
        profile = profile with { Limits = value };
        profiles.Save(profile);
        bool continueScan = scan != null || nextScan == 0;
        if (scopeChanged)
        {
            CancelScan();
            background.Remove(Contributor);
            issues.Remove(Contributor);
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

    private const string PendingInventory = "Waiting for repository discovery";

    // A watchlist edit changes one repository's source. Only a profile reset
    // invalidates the entire inventory. Keep any more specific scan error.
    private void ReconcileInventory(Repository project, bool watching)
    {
        nextScan = 0;
        if (project.Owner != Login && !Limits.IncludePublic) return;
        issues.TryAdd(project.Owner, PendingInventory);
        var previous = background.GetValueOrDefault(project.Owner, []);
        var remaining = previous.Where(s => !s.Project.Id.Equals(project.Id, StringComparison.OrdinalIgnoreCase));
        // Keep a known owned repository in the denominator until the next inventory.
        // Contributor repositories must first be confirmed public by discovery.
        if (!watching && project.Owner == Login)
        {
            var pending = ProjectSample.Empty(project with { Watched = false });
            remaining = remaining.Append(pending with { Error = PendingInventory });
        }
        background[project.Owner] = remaining.ToArray();
    }

    private string InventoryIssue(string owner)
    {
        if (owner.Length == 0 || (owner != Login && !Limits.IncludePublic)) return "";
        return issues.GetValueOrDefault(owner, background.ContainsKey(owner) ? "" : PendingInventory);
    }

    // Separate cancellation and scheduling let the watched feed publish mid-scan.
    public void ScanOwners()
    {
        if (suspended || profile == null || scan != null || Now < polling.DiscoveryUntil || connection.Current.Updated == 0) return;
        scan = new CancellationTokenSource();
        nextScan = 0;
        Publish(false);
        _ = Discover(scan, profile.Account);
    }

    private async Task Discover(CancellationTokenSource operation, GitHubAccount account)
    {
        var token = operation.Token;
        var watched = samples.Select(s => s.Project).ToArray();
        string[] owners = Limits.IncludePublic && Contributor != "" ? [Login, Contributor] : [Login];
        var pause = StopsCatchUp(polling.PauseDiscovery);
        try
        {
            foreach (var owner in owners)
            {
                try
                {
                    await CheckBudget(account, pause, token);
                    var inventory = await ReadVerified(account,
                        () => discovery.ListAsync(account.Login, owner, watched, token), pause, token);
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
                        if (processed > 0) await CheckBudget(account, pause, token);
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
                        bool limited = result.Any(s => s.Error == "Rate limited");
                        await VerifyIdentity(account, token, limited ? pause : null);
                        for (int i = 0; i < indices.Length; i++) current[indices[i]] = result[i];
                        processed += result.Length;
                        Publish(false);
                        if (limited) throw new FeedException("Rate limited");
                    }
                }
                catch (AccountChangedException)
                {
                    token.ThrowIfCancellationRequested();
                    SetLive(true);
                    return;
                }
                catch (Exception error) when (error is AccountReadException or FeedException { SignInRequired: true })
                {
                    token.ThrowIfCancellationRequested();
                    // HandleFailure cancels this scan and suppresses its final write.
                    // Keep the normal automatic interval if the profile survives.
                    if (error is AccountReadException { Temporary: true })
                        nextScan = Math.Max(Now + 600, polling.DiscoveryUntil);
                    HandleFailure(error);
                    return;
                }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    token.ThrowIfCancellationRequested();
                    issues[owner] = e is FeedException ? e.Message : "Discovery unavailable";
                    if (background.TryGetValue(owner, out var previous))
                        background[owner] = previous.Select(s => s with { Error = issues[owner] }).ToArray();
                    if (polling.DiscoveryUntil > Now)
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
                nextScan = Math.Max(Now + 600, polling.DiscoveryUntil);
                Publish(false);
                Record(false, Now);
            }
            operation.Dispose();
        }
    }

    private async Task CheckBudget(GitHubAccount account, Action<int> pause, CancellationToken token)
    {
        var current = await ReadVerified(account, () => discovery.BudgetAsync(token), pause, token);
        polling.Budget = current;
        if (!current.Low) return;
        pause(Math.Max(Now + 60, current.Reset));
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
        Summarize(Login, sources, Limits.Macs, Limits.Hosted, InventoryIssue(Login)),
        Summarize(Contributor, sources, Limits.ContributorMacs, Limits.ContributorHosted,
            InventoryIssue(Contributor)),
        Limits.IncludePublic, scan != null, profile == null ? 0 : polling.DiscoveryUntil,
        profile == null ? -1 : polling.Budget?.Remaining ?? -1, profile == null ? 0 : polling.Budget?.Reset ?? 0);
}
