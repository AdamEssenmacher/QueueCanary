using AdamE.Oahu;
using QueueCanary.App;

namespace QueueCanary.Mac;

public sealed partial class AppDelegate
{
    // Count real Subscribe/Dispose pairs without inspecting OAHU internals.
    private sealed class CountedState(IOahuState<Snapshot> source) : IOahuState<Snapshot>
    {
        public int Active { get; private set; }
        public Snapshot Current => source.Current;
        public IDisposable Subscribe(IObserver<Snapshot> observer)
        {
            var subscription = source.Subscribe(observer);
            Active++;
            return new Lease(this, subscription);
        }

        private sealed class Lease(CountedState state, IDisposable subscription) : IDisposable
        {
            private bool disposed;
            public void Dispose()
            {
                if (disposed) return;
                subscription.Dispose();
                state.Active--;
                disposed = true;
            }
        }
    }

    private void CheckScreens(int count)
    {
        Check(OahuScreens.OpenScreens.Count == count, $"expected {count} OAHU screens");
        // The status button observes the same source even when both surfaces are closed.
        Check(((CountedState)samples).Active == count + 1, $"expected {count + 1} subscriptions");
    }

    private async Task ExerciseLive()
    {
        try
        {
            for (int i = 0; i < 600 && session.Connection.Current.Refreshing; i++) await Task.Delay(100);
            var state = session.Connection.Current;
            Check(state.Live && !state.Refreshing && state.Updated > 0 && state.Issue == "", "Live refresh " + state.Issue);
            Check(session.History.Current.Count == 0, "No simulated history");
            Check(session.Projects.Items.Count(p => p.Watched && p.Observed > 0) == 4, "Four live repositories");
            Check(session.Jobs.Items.All(j => j.Url.StartsWith("https://github.com/")), "Live links");
            await WaitFor(() => session.Sample.Current.MacLimit == 8 && status.Button!.Title.EndsWith("/8"));
            Check(session.Sample.Current.HostedLimit == 20, "macOS override preserves hosted limit");
            Console.WriteLine("PASS native settings and status item");
            for (int i = 0; i < 1450 && session.Coverage.Current.Scanning; i++) await Task.Delay(100);
            var owner = session.Coverage.Current.Personal;
            Console.WriteLine($"Owner coverage {owner.Checked}/{owner.Total}, {owner.Issue}");
            Check(!session.Coverage.Current.Scanning && owner.Total > 3 && owner.Checked > 3, "Owner discovery");
            Check(session.Coverage.Current.Contributor.Total == 1, "Contributor remains partial");
            Check(session.Projects.Items.Select(p => p.Key).Distinct().Count() == session.Projects.Items.Count, "Unique project keys");
            await Task.Delay(700);
            status.Button!.PerformClick(this);
            await Task.Delay(900);
            Check(popover?.Shown == true, "Live popover visible");
            foreach (var project in session.Projects.Items.Where(p => p.Watched))
                Console.WriteLine($"{project.Name} {project.Running} running, {project.Queued} queued");
            Console.WriteLine($"Mac status {status.Button.Title} · {session.Jobs.Items.Count} jobs");
            popover!.Close();
            session.Refresh();
            for (int i = 0; i < 600 && session.Connection.Current.Refreshing; i++) await Task.Delay(100);
            Check(session.Connection.Current.Updated > state.Updated && session.Connection.Current.Issue == "",
                "Second live refresh " + session.Connection.Current.Issue);
            Check(session.Jobs.Items.Select(j => j.Key).Distinct().Count() == session.Jobs.Items.Count, "Unique keys");
            Check(session.Sample.Current.MacLimit == 8, "Mac limit survived refresh");
            await WaitFor(() => session.Report.Current.AsOf >= session.Connection.Current.Updated);
            Check(session.Report.Current.Error.Length == 0 && session.Report.Current.Samples > 0,
                "SQLite report " + session.Report.Current.Error);
            session.SelectHistory(new(Replay.Plugin.Owner, false, 24));
            await WaitFor(() => session.Report.Current.Filter.Owner == Replay.Plugin.Owner);
            Check(session.Report.Current.Filter is { Mac: false, Hours: 24 }, "Contributor history filter");
            session.SelectHistory(new(Replay.Owner, true, 168));
            await WaitFor(() => session.Report.Current.Filter.Hours == 168);
            Check(session.Report.Current.Samples > 0, "Seven-day capacity view");
            session.ClearHistory();
            await WaitFor(() => session.Report.Current.Samples == 0);
            Check(session.Report.Current.Error == "", "Isolated history cleared");
            Console.WriteLine("PASS live refresh, SQLite report, owner filters and clear");
            session.SetLive(false);
            await Task.Delay(400);
            Check(!session.Connection.Current.Live && session.Jobs.Items.All(j => j.Url == ""), "Return to demo");
            StartTimer();
            await WaitFor(() => session.Sample.Current.Second >= 2);
            timer!.Invalidate();
            Console.WriteLine("PASS repeated native clock ticks");
            Console.WriteLine("PASS QueueCanary live");
            Environment.Exit(0);
        }
        catch (Exception error)
        {
            Console.Error.WriteLine("FAIL " + error);
            Environment.Exit(1);
        }
    }

    private async Task ExerciseHost()
    {
        try
        {
            await Task.Delay(250);
            CheckScreens(0);
            // The first popover calls OpenDashboard from Swift, then the dashboard calls Advance.
            status.Button!.PerformClick(this);
            await WaitFor(() => dashboard?.IsVisible == true && popover == null && samples.Current.Tick == 1);
            CheckScreens(1);
            Check(status.Button!.Title.Trim() == "5/5", "status item observed the new C# sample");
            await Task.Delay(100);
            session.Navigate("");
            await Task.Delay(420);
            for (int i = 0; i < 50; i++)
            {
                TogglePopover(null, EventArgs.Empty);
                await Task.Delay(i == 0 ? 500 : 60);
                CheckScreens(2);
                Check(popover?.Shown == true, $"popover opened {i}");
                session.Advance();
                await Task.Delay(i == 0 ? 180 : 40);
                popover!.Close();
                await Task.Delay(40);
                CheckScreens(1);
                Check(popover == null, $"popover released {i}");
            }
            dashboard!.Close();
            await Task.Delay(100);
            CheckScreens(0);
            session.Advance();
            ShowDashboard();
            await Task.Delay(400);
            CheckScreens(1);
            Check(session.Sample.Current.Tick == 52, "dashboard reopened");
            dashboard!.Close();
            await Task.Delay(100);
            CheckScreens(0);
            statusSubscription!.Dispose();
            Check(((CountedState)samples).Active == 0, "no remaining observers");
            Console.WriteLine("PASS 50 cycles and subscription teardown");
            Console.WriteLine("PASS QueueCanary host");
            Environment.Exit(0);
        }
        catch (Exception error)
        {
            Console.Error.WriteLine("FAIL " + error);
            Environment.Exit(1);
        }
    }

    private static async Task WaitFor(Func<bool> ready)
    {
        for (var retry = 0; retry < 100; retry++)
        {
            if (ready()) return;
            await Task.Delay(50);
        }
        throw new TimeoutException("The Swift popover did not open the dashboard and advance the sample.");
    }

    private static void Check(bool value, string message)
    {
        if (!value) throw new InvalidOperationException(message);
    }
}
