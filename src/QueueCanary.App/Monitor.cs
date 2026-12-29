using AdamE.Oahu;

namespace QueueCanary.App;

[OahuContract]
public interface IMonitor
{
    IOahuState<Snapshot> Sample { get; }
    IOahuState<bool> Expanded { get; }
    void Advance();
    void OpenDashboard();
    void Quit();
}

public sealed record Snapshot(int Tick, int MacRunning, int MacLimit, int OtherRunning, int HostedLimit, int Waiting);

/// A single deterministic source for the status item and every screen. No GitHub traffic.
public sealed class DemoSession
{
    private readonly StateSource<Snapshot> _sample = new(Frame(0));
    public IOahuState<Snapshot> Sample => _sample;

    public void Advance() => _sample.Set(Frame(_sample.Current.Tick + 1));

    private static Snapshot Frame(int tick)
    {
        var (mac, other, waiting) = (tick % 6) switch
        {
            0 => (4, 3, 6),
            1 => (5, 3, 6),
            2 => (5, 3, 5),
            3 => (5, 2, 3),
            4 => (4, 1, 0),
            _ => (2, 1, 0)
        };
        return new(tick, mac, 5, other, 20, waiting);
    }
}

public sealed class MonitorViewModel(
    IOahuState<Snapshot> sample, bool expanded, Action advance, Action show, Action quit) : IMonitor
{
    public IOahuState<Snapshot> Sample => sample;
    public IOahuState<bool> Expanded { get; } = new StateSource<bool>(expanded);
    public void Advance() => advance();
    public void OpenDashboard() => show();
    public void Quit() => quit();
}
