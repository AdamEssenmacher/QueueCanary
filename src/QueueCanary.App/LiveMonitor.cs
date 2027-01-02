using AdamE.Oahu;
using QueueCanary.Core;
using QueueCanary.GitHub;

namespace QueueCanary.App;

public sealed record WorkflowRow(string Project, string Name, string Status, string Url);
public sealed record Connection(bool Live, bool Refreshing, int Updated, string Issue,
    bool PersonalAvailable, int NextRetry, OahuList<WorkflowRow> Waiting);

public sealed partial class MonitorSession
{
    private readonly StateSource<Connection> connection = new(new(false, false, 0, "", true, 0, default));
    public IOahuState<Connection> Connection => connection;
    private readonly ActionsFeed feed;
    private readonly ProfileStore profiles;
    private readonly Func<string, IUsageStore>? historyFor;

    private const int RateLimitSeconds = 300;

    // Keep deadlines across account switches for the lifetime of this session.
    private sealed class AccountPolling(TimeProvider clock)
    {
        public ApiBudget? Budget;
        private int watchedUntil, discoveryUntil;
        public int WatchedUntil => watchedUntil > Seconds(clock) ? watchedUntil : 0;
        public int DiscoveryUntil => discoveryUntil > Seconds(clock) ? discoveryUntil : 0;

        public void PauseWatched(int until) => watchedUntil = Math.Max(watchedUntil, until);
        public void PauseDiscovery(int until) => discoveryUntil = Math.Max(discoveryUntil, until);
    }

    private readonly Dictionary<long, AccountPolling> accounts = [];
    private AccountPolling polling;
    private MonitoringProfile? profile;
    private string Login => profile?.Account.Login ?? "";
    private string Contributor => profile?.Contributor ?? "";
    private ReferenceLimits Limits => profile?.Limits ?? new();
    private ProjectSample[] samples = [];
    private CancellationTokenSource? request;
    private int lastAttempt;
    private long? lastAccountId;
    private int failures;
    // Hide background readings while the login is unverified, without discarding them.
    private string identityIssue = "";
    // Whether a rate limit is behind the current issue: GitHub answered a read by asking to slow down,
    // and the pause that follows holds back every read, whatever else failed beside it. The issue's text
    // can't say: it also names repositories, and it outlives the readings it was made from.
    private bool rateLimited;
    private readonly TimeProvider clock;
    private static int Seconds(TimeProvider clock) => checked((int)clock.GetUtcNow().ToUnixTimeSeconds());
    private int Now => Seconds(clock);

    public void Stop()
    {
        CancelScan();
        StopCatchUp();
        request?.Cancel();
        request = null;
    }

    public void SetLive(bool live)
    {
        Stop();
        ResetProfile();
        failures = lastAttempt = 0;
        if (!live)
        {
            ShowReplay();
            return;
        }

        history.Set(default);
        connection.Set(new(true, false, 0, "", false, 0, default));
        Publish(false);
        Refresh();
    }

    private void ResetProfile()
    {
        profile = null;
        polling = new(clock);
        storage = null;
        samples = [];
        identityIssue = "";
        rateLimited = false;
        clearedAt = 0;
        ForgetAll();
        baselines.Clear();
        StartHistorySegment();
        requestNumber++;
        filter = DefaultFilter;
        report.Set(EmptyReport(filter));
        Navigate("");
        ResetCoverage();
    }

    private async Task Activate(GitHubAccount account, CancellationToken token)
    {
        ResetProfile();
        connection.Set(new(true, true, 0, "", false, 0, default));
        Publish(false);
        if (!accounts.TryGetValue(account.Id, out var state))
        {
            state = new(clock);
            accounts.Add(account.Id, state);
        }
        polling = state;
        // An unsuccessful seed leaves no active profile. Keep its backoff until
        // the same account succeeds or a different verified account takes over.
        if (lastAccountId != account.Id) failures = 0;
        lastAccountId = account.Id;
        var next = profiles.Load(account);
        if (next == null)
        {
            if (Now < polling.WatchedUntil) return;
            var inventory = await ReadVerified(account, () => discovery.ListAsync(account.Login, account.Login, [], token),
                polling.PauseWatched, token);
            next = ProfileStore.Seed(account, inventory);
            profiles.Save(next);
        }
        profile = next;
        failures = 0;
        storage = historyFor?.Invoke(next.HistoryKey);
        filter = new(account.Login, true, 1);
        report.Set(EmptyReport(filter));
        RebuildWatchlist(next);
        Recall();
        Publish(false);
        UpdateHistory();
    }

    // The CLI account can change while a request is running. Verify failed reads
    // too, before propagating an error that could pause polling or record a gap.
    private async Task<T> ReadVerified<T>(GitHubAccount account, Func<Task<T>> read,
        Action<int> pause, CancellationToken token)
    {
        T result;
        try { result = await Task.Run(read, token); }
        catch (Exception error) when (error is not (OperationCanceledException or AccountReadException
            or AccountChangedException or FeedException { SignInRequired: true }))
        {
            await VerifyIdentity(account, token, error is FeedException { Message: "Rate limited" } ? pause : null);
            throw;
        }
        await VerifyIdentity(account, token);
        return result;
    }

    private async Task VerifyIdentity(GitHubAccount account, CancellationToken token, Action<int>? pendingPause = null)
    {
        token.ThrowIfCancellationRequested();
        int until = Now + RateLimitSeconds;
        GitHubAccount current;
        try { current = await GitHubAccount.ReadAsync(api, token); }
        catch (AccountReadException error) when (error.Temporary)
        {
            // The callback belongs to the account selected before the read,
            // even when its first inventory has not produced a profile yet.
            token.ThrowIfCancellationRequested();
            pendingPause?.Invoke(until);
            throw;
        }
        token.ThrowIfCancellationRequested();
        if (current != account) throw new AccountChangedException();
        pendingPause?.Invoke(until);
    }

    public void ToggleProject(string id)
    {
        if (profile == null || profile.Projects.FirstOrDefault(p => p.Id == id) is not { } project) return;
        var enabled = profile.Watched.ToHashSet();
        bool watching = enabled.Add(id);
        if (!watching) enabled.Remove(id);
        if (enabled.Count == 0) return;
        // Watching a repository again starts fresh, even if no refresh ran in between.
        if (watching) baselines[BaselineKey(project)] = Now;
        else baselines.Remove(BaselineKey(project));
        firstReads.Remove(BaselineKey(project));
        caughtUp.Remove(BaselineKey(project));
        catchUpAfter.Remove(BaselineKey(project));
        Stop();
        profile = profile with { Watched = enabled.Order().ToArray() };
        profiles.Save(profile);
        StartHistorySegment();
        ReconcileInventory(project, watching);
        RebuildWatchlist(profile);
        SaveBaselines(watching ? new(BaselineKey(project), Now) : null);
        Publish(false);
        Refresh();
    }

    private void RebuildWatchlist(MonitoringProfile current)
    {
        var previous = samples.ToDictionary(s => s.Project);
        samples = current.Projects.Where(p => current.Watched.Contains(p.Id))
            .Select(p => previous.TryGetValue(p, out var sample) ? sample : ProjectSample.Empty(p)).ToArray();
    }

    private bool AutomaticRefreshPaused => Now < Math.Max(polling.WatchedUntil, connection.Current.NextRetry);

    public void Refresh(bool manual = false)
    {
        if (suspended || !connection.Current.Live || request != null || (!manual && AutomaticRefreshPaused)) return;
        request = new CancellationTokenSource();
        connection.Set(connection.Current with { Refreshing = true });
        _ = Fetch(request);
    }

    private async Task Fetch(CancellationTokenSource operation)
    {
        var token = operation.Token;
        try
        {
            var account = await GitHubAccount.ReadAsync(api, token);
            token.ThrowIfCancellationRequested();
            if (profile?.Account != account) await Activate(account, token);
            // The same login owns the retained background readings. Their age limit still applies.
            identityIssue = "";
            token.ThrowIfCancellationRequested();
            // Manual refresh may check for a different CLI login during a pause.
            // Only poll repositories if the verified account has budget.
            if (Now < polling.WatchedUntil)
            {
                rateLimited = true;
                connection.Set(connection.Current with {
                    Refreshing = false, Issue = "Rate limited",
                    NextRetry = polling.WatchedUntil
                });
                Publish(false);
                return;
            }
            var prior = samples.Select(WithRechecks).ToArray();
            var result = await Task.Run(() => feed.ReadWatchedAsync(prior, token), token);
            bool limited = result.Any(s => s.Error == "Rate limited");
            await VerifyIdentity(account, token, limited ? StopsCatchUp(polling.PauseWatched) : null);
            MeasureRefresh(prior, result);
            samples = result;
            Remember();
            Publish(true);
            Record(true, Now);
            if (Now >= nextScan && samples.Any(s => s.Fresh)) ScanOwners();
            CatchUp();
        }
        catch (OperationCanceledException) when (operation.IsCancellationRequested) { }
        catch (Exception error)
        {
            if (request == operation) HandleFailure(error);
        }
        finally
        {
            if (request == operation) request = null;
            operation.Dispose();
        }
    }

    private void HandleFailure(Exception error)
    {
        // Invalidate both readers before either can publish or record an unverified batch.
        Stop();
        string issue = error is FeedException or AccountChangedException or AccountReadException
            ? error.Message : "Cannot load GitHub profile";
        int deadline = polling.WatchedUntil;
        // A failed login check cannot identify the account that hit the limit.
        // Only VerifyIdentity applies the pending pause from a repository read.
        bool temporaryLoginFailure = error is AccountReadException { Temporary: true };
        if (temporaryLoginFailure)
        {
            deadline = Math.Max(deadline, connection.Current.NextRetry);
            if (issue == "Rate limited") deadline = Math.Max(deadline, Now + RateLimitSeconds);
        }
        if (!temporaryLoginFailure && issue != "Rate limited") ResetProfile();
        else if (profile != null)
        {
            StartHistorySegment();
            identityIssue = issue;
            MarkWatchedStale(issue);
        }
        rateLimited = issue == "Rate limited";
        lastAttempt = Now;
        failures = Math.Min(failures + 1, 5);
        connection.Set(new(true, false, 0, issue, false, Math.Max(Now + (15 << failures), deadline), default));
        Publish(false);
    }

    private void LivePulse(bool visible)
    {
        int now = Now;
        if (suspended) return;
        ShowGlance();
        if (visible) sample.Set(sample.Current with { Second = now, Tick = sample.Current.Tick + 1 });
        bool low = polling.Budget is { Low: true } budget && budget.Reset > now;
        int interval = failures > 0 ? 0 : low ? 300 : visible ? 30 : 120;
        if (now - lastAttempt >= interval) Refresh();
    }

    private void Publish(bool finished)
    {
        int now = Now;
        var others = background.Values.SelectMany(s => s)
            .Select(s => !s.Fresh ? s : identityIssue.Length > 0 ? s with { Error = identityIssue }
                : now - s.Observed > 900 ? s with { Error = "Stale" } : s).ToArray();
        var all = samples.Concat(others).ToArray();
        var context = BuildCoverage(all);
        var usage = context.Personal;
        // Remembered jobs have all finished, so counts above and below stay live.
        var shown = samples.Select(WithMemory).Concat(others).ToArray();
        var rows = shown.SelectMany(s => s.Jobs).OrderBy(j => j.Status)
            .ThenBy(j => j.Status == JobStatus.Completed ? -j.End : j.Since).ToArray();
        var errors = samples.Where(s => !s.Fresh).ToArray();
        var issue = !finished ? connection.Current.Issue : errors.Length == 0 ? "" :
            $"{string.Join(", ", errors.Select(s => s.Project.Name))} · {errors[0].Error}";
        var waits = samples.SelectMany(s => s.Waiting.Select(w =>
            new WorkflowRow(s.Project.Name, w.Run.Name, w.Run.Status, w.Url))).ToOahuList();
        int retry = connection.Current.NextRetry;
        if (finished)
        {
            rateLimited = errors.Any(s => s.Error == "Rate limited");
            lastAttempt = now;
            failures = errors.Length == 0 ? 0 : Math.Min(failures + 1, 5);
            retry = failures == 0 ? 0 : Math.Max(now + (15 << failures), polling.WatchedUntil);
        }
        int updated = samples.Where(s => s.Fresh).Select(s => s.Observed).DefaultIfEmpty().Min();

        var byProject = all.ToDictionary(s => s.Project);
        var sources = shown.Select(s => new GlanceSource(s.Project, s.Runs, Change.Group(s.Project, s.Runs, s.Jobs, Login),
            s.Jobs, s.Fresh && s.Observed > 0, s.Observed)).ToArray();
        var grouped = sources.SelectMany(s => s.Changes).ToArray();
        var links = Link(grouped);
        jobs.Reconcile(rows.Select(j => ToRow(j, links.GetValueOrDefault((j.Project, j.RunId)), byProject[j.Project])));
        changes.Reconcile(grouped.OrderBy(c => c.Status).Select(c =>
            ToRow(c, Key(c.Project), !byProject[c.Project].Fresh)));
        projects.Reconcile((profile?.Projects ?? []).Concat(others.Select(s => s.Project)).Select(p =>
        {
            var source = byProject.GetValueOrDefault(p);
            return new ProjectRow(Key(p), p.Owner, p.Name, p.Watched && source != null,
                source?.Jobs.Count(j => j.Status == JobStatus.Running) ?? 0,
                source?.Jobs.Count(j => j.Status == JobStatus.Queued) ?? 0,
                source is { Fresh: false, Observed: > 0 }, source?.Observed ?? 0, source?.Error ?? "", p.Watched);
        }));
        coverage.Set(context);
        health.Set(health.Current with { Requests = api.Requests, Failures = api.Failures, RateLimitedUntil = polling.WatchedUntil });
        connection.Set(new(true, !finished && request != null && connection.Current.Refreshing,
            updated, issue, usage.Checked > 0, retry, waits));
        sample.Set(new(sample.Current.Tick + 1, now, false, Login, usage.Macs, Limits.Macs, usage.Hosted,
            Limits.Hosted, usage.Queued, usage.MacQueued, rows.Count(j => j.Project.Watched && j.Status == JobStatus.Queued), 0));
        ShowLive(sources, context);
    }

    private static string Key(Repository p) => p.Watched ? p.Id : $"{p.Owner}/{p.Id}";

    private static Dictionary<(Repository, long), Change> Link(IEnumerable<Change> grouped) =>
        grouped.SelectMany(c => c.Runs.Select(run => (Key: (c.Project, run), Change: c)))
            .ToDictionary(x => x.Key, x => x.Change);

    private static ChangeRow ToRow(Change change, string repository, bool stale) =>
        new(change.Id, repository, change.Project.Name, change.Name, change.Title, change.Branch, change.PullRequest,
            change.Mine, change.Status.ToString(), change.Active, change.Running, change.Queued, stale);

    private static JobRow ToRow(Job job, Change? change, ProjectSample? source = null) =>
        new(job.Id, source == null ? job.Project.Id : Key(job.Project), job.Project.Name, job.Name, job.Workflow, job.Branch,
            job.Run, job.Attempt, job.Status.ToString(), job.Labels, job.Runner is Runner.Mac or Runner.SelfHostedMac,
            job.Runner is Runner.SelfHostedMac or Runner.SelfHosted, job.Since, job.End ?? -1,
            job.Hosted, job.Url, job.Conclusion, job.RawStatus, source is { Fresh: false } ? source.Observed : 0,
            change?.Id ?? "", change?.Name ?? "", change?.Title ?? "");
}
