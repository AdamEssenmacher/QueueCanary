using AdamE.Oahu;
using QueueCanary.Core;

namespace QueueCanary.App;

[OahuContract]
public interface IMonitor
{
    IOahuState<Snapshot> Sample { get; }
    IOahuState<bool> Expanded { get; }
    IOahuState<Destination> Destination { get; }
    IOahuState<OahuList<Reading>> History { get; }
    IOahuKeyedList<JobRow> Jobs { get; }
    IOahuKeyedList<ProjectRow> Projects { get; }
    void Advance();
    void TogglePlayback();
    void Restart();
    void OpenDashboard(string repository);
    void Quit();
}

public sealed record Destination(int Sequence, string Repository);
public sealed record Reading(int MinutesAgo, int Hosted, int Macs, int Queued, int MacQueued);
public sealed record Snapshot(int Tick, int Second, bool Playing, string Owner, int MacRunning, int MacLimit,
    int HostedRunning, int HostedLimit, int HostedQueued, int MacQueued, int Waiting, int StaleSeconds);
public sealed record ProjectRow(string Key, string Owner, string Name, bool Watched,
    int Running, int Queued, bool Stale) : IOahuKeyed;
public sealed record JobRow(string Key, string Repository, string Project, string Name, string Workflow,
    string Branch, int Run, int Attempt, string Status, string Labels, bool Mac, bool SelfHosted,
    int Since, int End) : IOahuKeyed;

public sealed class DemoSession
{
    private readonly StateSource<Snapshot> sample;
    private readonly KeyedListSource<ProjectRow> projects = new();
    private readonly KeyedListSource<JobRow> jobs = new();
    private readonly StateSource<Destination> destination = new(new(0, ""));
    public IOahuState<Destination> Destination => destination;
    public IOahuState<Snapshot> Sample => sample;
    public IOahuKeyedList<ProjectRow> Projects => projects;
    public IOahuKeyedList<JobRow> Jobs => jobs;
    public IOahuState<OahuList<Reading>> History { get; } =
        new StateSource<OahuList<Reading>>(Replay.History().ToOahuList());

    public DemoSession() => sample = new(Frame(0, 0, true));

    public void Navigate(string repository) => destination.Set(new(destination.Current.Sequence + 1, repository));
    public void TogglePlayback() => sample.Set(sample.Current with { Playing = !sample.Current.Playing });
    public void Restart() => Seek(0);
    public void Advance() => Seek(Replay.Next(sample.Current.Second));
    public void Pulse()
    {
        if (sample.Current.Playing) Seek((sample.Current.Second + 1) % 60);
    }

    private void Seek(int second)
    {
        var previous = sample.Current;
        // Reconcile keyed collections only on transitions. Other ticks update elapsed time alone.
        if (Replay.Next(previous.Second) != Replay.Next(second) || second == 0)
            sample.Set(Frame(previous.Tick + 1, second, previous.Playing));
        else
            sample.Set(previous with { Tick = previous.Tick + 1, Second = second,
                StaleSeconds = Replay.StaleSeconds(second) });
    }

    private Snapshot Frame(int tick, int second, bool playing)
    {
        var rows = Replay.At(second).OrderBy(j => j.Status).ThenBy(j => j.Since).ToArray();
        var usage = Usage.ForOwner(rows, Replay.Owner);
        int stale = Replay.StaleSeconds(second);
        jobs.Reconcile(rows.Select(j => new JobRow(j.Id, j.Project.Id, j.Project.Name, j.Name, j.Workflow,
            j.Branch, j.Run, j.Attempt, j.Status.ToString(), j.Labels, j.Runner is Runner.Mac or Runner.SelfHostedMac,
            j.Runner == Runner.SelfHostedMac, j.Since, j.End ?? -1)));
        projects.Reconcile(Replay.Projects.Select(p => new ProjectRow(p.Id, p.Owner, p.Name, p.Watched,
            rows.Count(j => j.Project == p && j.Status == JobStatus.Running),
            rows.Count(j => j.Project == p && j.Status == JobStatus.Queued), p == Replay.Plugin && stale > 0)));
        return new(tick, second, playing, Replay.Owner, usage.Macs, 5, usage.Hosted, 20, usage.Queued,
            usage.MacQueued, rows.Count(j => j.Project.Watched && j.Status == JobStatus.Queued), stale);
    }
}

public sealed class MonitorViewModel(DemoSession session, IOahuState<Snapshot> sample, bool expanded,
    Action show, Action quit) : IMonitor
{
    public IOahuState<Snapshot> Sample => sample;
    public IOahuState<bool> Expanded { get; } = new StateSource<bool>(expanded);
    public IOahuState<Destination> Destination => session.Destination;
    public IOahuState<OahuList<Reading>> History => session.History;
    public IOahuKeyedList<JobRow> Jobs => session.Jobs;
    public IOahuKeyedList<ProjectRow> Projects => session.Projects;
    public void Advance() => session.Advance();
    public void TogglePlayback() => session.TogglePlayback();
    public void Restart() => session.Restart();
    public void OpenDashboard(string repository)
    {
        session.Navigate(repository);
        show();
    }
    public void Quit() => quit();
}
