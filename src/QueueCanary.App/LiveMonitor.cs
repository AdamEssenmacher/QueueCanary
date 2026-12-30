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
    private readonly HashSet<string> enabled = Replay.Projects.Where(p => p.Watched).Select(p => p.Id).ToHashSet();
    private ProjectSample[] samples = [];
    private CancellationTokenSource? request;
    private int lastAttempt;
    private int failures;
    private static int Now => checked((int)DateTimeOffset.UtcNow.ToUnixTimeSeconds());

    public void Stop()
    {
        CancelScan();
        request?.Cancel();
        request = null;
    }

    public void SetLive(bool live)
    {
        Stop();
        BreakHistory();
        report.Set(EmptyReport(filter));
        Navigate("");
        failures = 0;
        lastAttempt = 0;
        samples = [];
        ResetCoverage();
        if (!live)
        {
            connection.Set(new(false, false, 0, "", true, 0, default));
            history.Set(Replay.History().ToOahuList());
            sample.Set(Frame(sample.Current.Tick + 1, 0, true));
            return;
        }

        history.Set(default);
        samples = Replay.Projects.Where(p => p.Watched && enabled.Contains(p.Id)).Select(ProjectSample.Empty).ToArray();
        connection.Set(new(true, false, 0, "", false, 0, default));
        Publish(false);
        UpdateHistory();
        Refresh();
    }

    public void ToggleProject(string id)
    {
        if (!connection.Current.Live || !Replay.Projects.Any(p => p.Id == id && p.Watched)) return;
        if (enabled.Contains(id))
        {
            if (enabled.Count == 1) return;
            enabled.Remove(id);
        }
        else enabled.Add(id);
        saveWatchlist?.Invoke(enabled.Order().ToArray());
        SetLive(true);
    }

    public void Refresh(bool manual = false)
    {
        if (suspended || !connection.Current.Live || request != null || Now < rateLimitedUntil ||
            (!manual && Now < connection.Current.NextRetry)) return;
        request = new CancellationTokenSource();
        connection.Set(connection.Current with { Refreshing = true });
        _ = Fetch(request);
    }

    private async Task Fetch(CancellationTokenSource operation)
    {
        var prior = samples;
        try
        {
            // The owning AppKit synchronization context receives the completed snapshot.
            var result = await Task.Run(() => feed.RefreshAsync(Replay.Owner, prior, operation.Token));
            if (request != operation) return;
            if (result.Any(s => s.Error.StartsWith("Switch gh", StringComparison.Ordinal)))
                ResetCoverage();
            MeasureRefresh(prior, result);
            samples = result;
            Publish(true);
            Record(true, Now);
            if (Now >= nextScan && samples.Any(s => s.Fresh)) ScanOwners();
        }
        catch (OperationCanceledException) when (operation.IsCancellationRequested) { }
        finally
        {
            if (request == operation) request = null;
            operation.Dispose();
        }
    }

    private void LivePulse(bool visible)
    {
        int now = Now;
        if (suspended) return;
        if (visible) sample.Set(sample.Current with { Second = now, Tick = sample.Current.Tick + 1 });
        bool low = budget is { Low: true } && budget.Reset > now;
        int interval = failures > 0 ? 0 : low ? 300 : visible ? 30 : 120;
        if (now - lastAttempt >= interval) Refresh();
    }

    private void Publish(bool finished)
    {
        int now = Now;
        var others = background.Values.SelectMany(s => s)
            .Select(s => s.Fresh && now - s.Observed > 900 ? s with { Error = "Stale" } : s).ToArray();
        var all = samples.Concat(others).ToArray();
        var context = BuildCoverage(all);
        var usage = context.Personal;
        var rows = all.SelectMany(s => s.Jobs).OrderBy(j => j.Status)
            .ThenBy(j => j.Status == JobStatus.Completed ? -j.End : j.Since).ToArray();
        var errors = samples.Where(s => !s.Fresh).ToArray();
        var issue = !finished ? connection.Current.Issue : errors.Length == 0 ? "" :
            $"{string.Join(", ", errors.Select(s => s.Project.Name))} · {errors[0].Error}";
        var waits = samples.SelectMany(s => s.Waiting.Select(w =>
            new WorkflowRow(s.Project.Name, w.Run.Name, w.Run.Status, w.Url))).ToOahuList();
        int retry = connection.Current.NextRetry;
        if (finished)
        {
            lastAttempt = now;
            failures = errors.Length == 0 ? 0 : Math.Min(failures + 1, 5);
            rateLimitedUntil = errors.Any(s => s.Error == "Rate limited") ? now + 300 : 0;
            retry = failures == 0 ? 0 : Math.Max(now + (15 << failures), rateLimitedUntil);
        }
        int updated = samples.Where(s => s.Fresh).Select(s => s.Observed).DefaultIfEmpty().Min();

        var byProject = all.ToDictionary(s => s.Project);
        jobs.Reconcile(rows.Select(j => ToRow(j, byProject[j.Project])));
        projects.Reconcile(Replay.Projects.Where(p => p.Watched).Concat(others.Select(s => s.Project)).Select(p =>
        {
            var source = byProject.GetValueOrDefault(p);
            return new ProjectRow(Key(p), p.Owner, p.Name, p.Watched && source != null,
                source?.Jobs.Count(j => j.Status == JobStatus.Running) ?? 0,
                source?.Jobs.Count(j => j.Status == JobStatus.Queued) ?? 0,
                source is { Fresh: false, Observed: > 0 }, source?.Observed ?? 0, source?.Error ?? "", p.Watched);
        }));
        coverage.Set(context);
        health.Set(health.Current with { Requests = api.Requests, Failures = api.Failures, RateLimitedUntil = rateLimitedUntil });
        connection.Set(new(true, !finished && request != null && connection.Current.Refreshing,
            updated, issue, usage.Checked > 0, retry, waits));
        sample.Set(new(sample.Current.Tick + 1, now, false, Replay.Owner, usage.Macs, limits.Macs, usage.Hosted,
            limits.Hosted, usage.Queued, usage.MacQueued, rows.Count(j => j.Project.Watched && j.Status == JobStatus.Queued), 0));
    }

    private static string Key(Repository p) => p.Watched ? p.Id : $"{p.Owner}/{p.Id}";

    private static JobRow ToRow(Job job, ProjectSample? source = null) =>
        new(job.Id, source == null ? job.Project.Id : Key(job.Project), job.Project.Name, job.Name, job.Workflow, job.Branch,
            job.Run, job.Attempt, job.Status.ToString(), job.Labels, job.Runner is Runner.Mac or Runner.SelfHostedMac,
            job.Runner is Runner.SelfHostedMac or Runner.SelfHosted, job.Since, job.End ?? -1,
            job.Hosted, job.Url, job.Conclusion, job.RawStatus, source is { Fresh: false } ? source.Observed : 0);
}
