using AdamE.Oahu;
using QueueCanary.Core;

namespace QueueCanary.App;

[OahuContract]
public interface IMonitor
{
    IOahuState<Snapshot> Sample { get; }
    IOahuState<bool> Expanded { get; }
    IOahuState<Destination> Destination { get; }
    IOahuState<string> OpenedChange { get; }
    IOahuState<OahuList<Reading>> History { get; }
    IOahuKeyedList<JobRow> Jobs { get; }
    IOahuKeyedList<ChangeRow> Changes { get; }
    IOahuKeyedList<ProjectRow> Projects { get; }
    IOahuKeyedList<PopoverRow> Attention { get; }
    IOahuState<PopoverSummary> Summary { get; }
    IOahuState<Connection> Connection { get; }
    IOahuState<SessionHealth> Health { get; }
    IOahuState<Coverage> Coverage { get; }
    IOahuState<HistoryReport> Report { get; }
    void SelectHistory(HistoryFilter filter);
    void ClearHistory();
    void Configure(LimitSettings settings);
    void ScanOwners();
    void SetLive(bool live);
    void Refresh();
    void ToggleProject(string id);
    void Advance();
    void TogglePlayback();
    void Restart();
    void OpenDashboard(string repository);
    void OpenChange(string key);
    void SeeChange(string key);
    void Quit();
}

public sealed record LimitSettings(int Macs, int Hosted, int ContributorMacs, int ContributorHosted, bool IncludePublic);
public sealed record Destination(int Sequence, string Repository);
public sealed record Reading(int MinutesAgo, int Hosted, int Macs, int Queued, int MacQueued);
public sealed record Snapshot(int Tick, int Second, bool Playing, string Owner, int MacRunning, int MacLimit,
    int HostedRunning, int HostedLimit, int HostedQueued, int MacQueued, int Waiting, int StaleSeconds);
public sealed record ProjectRow(string Key, string Owner, string Name, bool Watched,
    int Running, int Queued, bool Stale, int Observed = 0, string Error = "", bool Preset = true) : IOahuKeyed;
public sealed record JobRow(string Key, string Repository, string Project, string Name, string Workflow,
    string Branch, int Run, int Attempt, string Status, string Labels, bool Mac, bool SelfHosted,
    int Since, int End, bool Hosted, string Url, string Conclusion, string RawStatus, int Frozen,
    string ChangeKey, string ChangeName, string ChangeTitle) : IOahuKeyed;
public sealed record ChangeRow(string Key, string Repository, string Project, string Name, string Title,
    string Branch, int PullRequest, bool Mine, string Status, bool Active, int Running, int Queued, bool Stale) : IOahuKeyed;

public sealed partial class MonitorSession
{
    private readonly StateSource<Snapshot> sample;
    private readonly KeyedListSource<ProjectRow> projects = new();
    private readonly KeyedListSource<JobRow> jobs = new();
    private readonly KeyedListSource<ChangeRow> changes = new();
    private readonly StateSource<Destination> destination = new(new(0, ""));
    public IOahuState<Destination> Destination => destination;
    public IOahuState<Snapshot> Sample => sample;
    public IOahuKeyedList<ProjectRow> Projects => projects;
    public IOahuKeyedList<JobRow> Jobs => jobs;
    public IOahuKeyedList<ChangeRow> Changes => changes;
    private readonly StateSource<OahuList<Reading>> history = new(Replay.History().ToOahuList());
    public IOahuState<OahuList<Reading>> History => history;


    public void Navigate(string repository) => destination.Set(new(destination.Current.Sequence + 1, repository));
    public void TogglePlayback() => sample.Set(sample.Current with { Playing = !sample.Current.Playing });
    public void Restart() => Seek(0);
    public void Advance() => Seek(Replay.Next(sample.Current.Second));
    public void Pulse(bool visible = true)
    {
        if (connection.Current.Live) { LivePulse(visible); return; }
        if (sample.Current.Playing) Seek((sample.Current.Second + 1) % 60);
    }

    private void ShowReplay()
    {
        connection.Set(new(false, false, 0, "", true, 0, default));
        history.Set(Replay.History().ToOahuList());
        sample.Set(Frame(sample.Current.Tick + 1, 0, true));
    }

    private void Seek(int second)
    {
        if (connection.Current.Live) return;
        var previous = sample.Current;
        // Reconcile keyed collections only on transitions. Other ticks update elapsed time alone.
        if (Replay.Next(previous.Second) != Replay.Next(second) || second == 0)
            sample.Set(Frame(previous.Tick + 1, second, previous.Playing));
        else
            sample.Set(previous with { Tick = previous.Tick + 1, Second = second,
                StaleSeconds = Replay.StaleSeconds(second) });
        ShowGlance();
    }

    private Snapshot Frame(int tick, int second, bool playing)
    {
        var rows = Replay.At(second, stress).OrderBy(j => j.Status).ThenBy(j => j.Since).ToArray();
        var usage = Usage.ForOwner(rows, Replay.Owner);
        int stale = Replay.StaleSeconds(second);
        var grouped = Replay.Projects.SelectMany(p =>
            Change.Group(p, Replay.Runs(rows.Where(j => j.Project == p), second), rows.Where(j => j.Project == p), Replay.Owner)).ToArray();
        var links = Link(grouped);
        jobs.Reconcile(rows.Select(j => ToRow(j, links.GetValueOrDefault((j.Project, j.RunId)))));
        changes.Reconcile(grouped.OrderBy(c => c.Status).Select(c => ToRow(c, c.Project.Id, stale > 0)));
        projects.Reconcile(Replay.Projects.Select(p => new ProjectRow(p.Id, p.Owner, p.Name, p.Watched,
            rows.Count(j => j.Project == p && j.Status == JobStatus.Running),
            rows.Count(j => j.Project == p && j.Status == JobStatus.Queued), stale > 0)));
        ShowDemo(rows, second);
        return new(tick, second, playing, Replay.Owner, usage.Macs, 5, usage.Hosted, 20, usage.Queued,
            usage.MacQueued, rows.Count(j => j.Project.Watched && j.Status == JobStatus.Queued), stale);
    }
}

public sealed class MonitorViewModel(MonitorSession session, IOahuState<Snapshot> sample, bool expanded,
    Action show, Action quit) : IMonitor
{
    public IOahuState<Snapshot> Sample => sample;
    public IOahuState<bool> Expanded { get; } = new StateSource<bool>(expanded);
    public IOahuState<Destination> Destination => session.Destination;
    public IOahuState<string> OpenedChange => session.OpenedChange;
    public IOahuState<OahuList<Reading>> History => session.History;
    public IOahuKeyedList<JobRow> Jobs => session.Jobs;
    public IOahuKeyedList<ChangeRow> Changes => session.Changes;
    public IOahuKeyedList<ProjectRow> Projects => session.Projects;
    public IOahuKeyedList<PopoverRow> Attention => session.Attention;
    public IOahuState<PopoverSummary> Summary => session.Summary;
    public IOahuState<Connection> Connection => session.Connection;
    public IOahuState<SessionHealth> Health => session.Health;
    public IOahuState<Coverage> Coverage => session.Coverage;
    public IOahuState<HistoryReport> Report => session.Report;
    public void SelectHistory(HistoryFilter filter) => session.SelectHistory(filter);
    public void ClearHistory() => session.ClearHistory();
    public void Configure(LimitSettings settings) =>
        session.Configure(new(settings.Macs, settings.Hosted, settings.ContributorMacs, settings.ContributorHosted, settings.IncludePublic));
    public void ScanOwners() => session.ScanOwners();
    public void SetLive(bool live) => session.SetLive(live);
    public void ToggleProject(string id) => session.ToggleProject(id);
    public void Refresh() => session.Refresh(true);
    public void Advance() => session.Advance();
    public void TogglePlayback() => session.TogglePlayback();
    public void Restart() => session.Restart();
    public void OpenDashboard(string repository)
    {
        session.Navigate(repository);
        show();
    }
    public void OpenChange(string key)
    {
        session.OpenChange(key);
        show();
    }
    public void SeeChange(string key) => session.SeeChange(key);
    public void Quit() => quit();
}
