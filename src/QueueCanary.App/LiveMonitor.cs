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
    private readonly ActionsFeed feed = new(new GitHubCli(), TimeProvider.System);
    private readonly HashSet<string> enabled = Replay.Projects.Where(p => p.Watched).Select(p => p.Id).ToHashSet();
    private ProjectSample[] samples = [];
    private CancellationTokenSource? request;
    private int lastAttempt;
    private int failures;
    private static int Now => checked((int)DateTimeOffset.UtcNow.ToUnixTimeSeconds());

    public void Stop()
    {
        request?.Cancel();
        request = null;
    }

    public void SetLive(bool live)
    {
        Stop();
        Navigate("");
        failures = 0;
        lastAttempt = 0;
        samples = [];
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
        SetLive(true);
    }

    public void Refresh()
    {
        if (!connection.Current.Live || request != null || Now < connection.Current.NextRetry) return;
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
            samples = result;
            Publish(true);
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
        sample.Set(sample.Current with { Second = now, Tick = sample.Current.Tick + 1 });
        if (now - lastAttempt >= (visible ? 30 : 120)) Refresh();
    }

    private void Publish(bool finished)
    {
        int now = Now;
        var personal = samples.Where(s => s.Project.Owner == Replay.Owner).ToArray();
        bool available = personal.Length > 0 && personal.All(s => s.Fresh);
        var rows = samples.SelectMany(s => s.Jobs).OrderBy(j => j.Status)
            .ThenBy(j => j.Status == JobStatus.Completed ? -j.End : j.Since).ToArray();
        var usage = Usage.ForOwner(rows, Replay.Owner);
        var errors = samples.Where(s => !s.Fresh).ToArray();
        var issue = !finished || errors.Length == 0 ? "" :
            $"{string.Join(", ", errors.Select(s => s.Project.Name))} · {errors[0].Error}";
        var waits = samples.SelectMany(s => s.Waiting.Select(w =>
            new WorkflowRow(s.Project.Name, w.Run.Name, w.Run.Status, w.Url))).ToOahuList();
        if (finished) lastAttempt = now;
        failures = errors.Length == 0 || !finished ? 0 : Math.Min(failures + 1, 5);
        int retry = failures == 0 ? 0 : now + (errors.Any(s => s.Error == "Rate limited") ? 300 : 15 << failures);
        int updated = samples.Where(s => s.Fresh).Select(s => s.Observed).DefaultIfEmpty().Min();

        jobs.Reconcile(rows.Select(j => ToRow(j, samples.First(s => s.Project == j.Project))));
        projects.Reconcile(Replay.Projects.Where(p => p.Watched).Select(p =>
        {
            var source = samples.FirstOrDefault(s => s.Project == p);
            return new ProjectRow(p.Id, p.Owner, p.Name, source != null,
                rows.Count(j => j.Project == p && j.Status == JobStatus.Running),
                rows.Count(j => j.Project == p && j.Status == JobStatus.Queued),
                source is { Fresh: false, Observed: > 0 }, source?.Observed ?? 0, source?.Error ?? "");
        }));
        connection.Set(new(true, false, updated, issue, available, retry, waits));
        sample.Set(new(sample.Current.Tick + 1, now, false, Replay.Owner, usage.Macs, 5, usage.Hosted, 20,
            usage.Queued, usage.MacQueued, rows.Count(j => j.Status == JobStatus.Queued), 0));
    }

    private static JobRow ToRow(Job job, ProjectSample? source = null) =>
        new(job.Id, job.Project.Id, job.Project.Name, job.Name, job.Workflow, job.Branch,
            job.Run, job.Attempt, job.Status.ToString(), job.Labels, job.Runner is Runner.Mac or Runner.SelfHostedMac,
            job.Runner is Runner.SelfHostedMac or Runner.SelfHosted, job.Since, job.End ?? -1,
            job.Hosted, job.Url, job.Conclusion, job.RawStatus, source is { Fresh: false } ? source.Observed : 0);
}
