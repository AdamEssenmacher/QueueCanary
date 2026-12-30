using AdamE.Oahu;
using AppKit;
using CoreGraphics;
using Foundation;
using QueueCanary.App;
using QueueCanary.Core;

namespace QueueCanary.Mac;

[Register("AppDelegate")]
public sealed partial class AppDelegate : NSApplicationDelegate
{
    private readonly MonitorSession session;
    private const string PreferencesKey = "QueueCanary.Limits.AdamEssenmacher.v1";

    public AppDelegate()
    {
        if (Testing || NSProcessInfo.ProcessInfo.Arguments.Contains("--live-smoke"))
        {
            session = Testing ? new(stress: true) : new(store: new UsageStore(
                Path.Combine(Path.GetTempPath(), $"QueueCanary-test-{Guid.NewGuid():N}.sqlite3"), Replay.Owner));
            return;
        }
        var defaults = NSUserDefaults.StandardUserDefaults;
        const string watchKey = "QueueCanary.Watched.v1";
        var values = defaults.StringForKey(PreferencesKey)?.Split(',');
        ReferenceLimits? saved = null;
        if (values is [var mac, var total, var otherMac, var otherTotal, var scope] &&
            int.TryParse(mac, out var m) && int.TryParse(total, out var t) &&
            int.TryParse(otherMac, out var om) && int.TryParse(otherTotal, out var ot))
            saved = new(m, t, om, ot, scope == "1");
        session = new(saved, value => defaults.SetString(
            $"{value.Macs},{value.Hosted},{value.ContributorMacs},{value.ContributorHosted},{(value.IncludePublic ? 1 : 0)}",
            PreferencesKey), new UsageStore(Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Library",
                "Application Support", "QueueCanary", "history.sqlite3"), Replay.Owner),
            defaults.StringForKey(watchKey)?.Split(','),
            ids => defaults.SetString(string.Join(",", ids), watchKey));
    }
    private NSStatusItem status = null!;
    private NSPopover? popover;
    private NSObject? closeObserver;
    private OahuContainer? popupScreen;
    private NSWindow? dashboard;
    private NSObject? dashboardObserver;
    private OahuContainer? dashboardScreen;
    private NSTimer? timer;
    private NSObject? sleepObserver;
    private NSObject? wakeObserver;
    private IDisposable? statusSubscription;
    private IOahuState<Snapshot> samples = null!;
    private bool Testing => NSProcessInfo.ProcessInfo.Arguments.Contains("--smoke");

    public static void Main()
    {
        NSApplication.Init();
        var app = NSApplication.SharedApplication;
        app.ActivationPolicy = NSApplicationActivationPolicy.Regular;
        using var host = new AppDelegate();
        app.Delegate = host;
        app.Run();
    }

    public override void DidFinishLaunching(NSNotification notification)
    {
        OahuScreens.Initialize(new OahuHostOptions {
            OnFailure = failure => Report(failure.Exception),
            OnFault = Report
        });
        InstallMenu();
        status = NSStatusBar.SystemStatusBar.CreateStatusItem(NSStatusItemLength.Variable);
        var button = status.Button!;
        button.Image = NSImage.GetSystemSymbol("bird.fill", "QueueCanary");
        button.ImagePosition = NSCellImagePosition.ImageLeading;
        button.Activated += TogglePopover;
        samples = Testing ? new CountedState(session.Sample) : session.Sample;
        statusSubscription = samples.Subscribe(new MenuIndicator(button, session, liveCommands));

        if (Testing)
            _ = ExerciseHost();
        else
        {
            if (!NSProcessInfo.ProcessInfo.Arguments.Contains("--demo")) session.SetLive(true);
            ShowDashboard();
            if (NSProcessInfo.ProcessInfo.Arguments.Contains("--live-smoke"))
            {
                _ = ExerciseLive();
                return;
            }
            var workspace = NSWorkspace.SharedWorkspace.NotificationCenter;
            sleepObserver = workspace.AddObserver(NSWorkspace.WillSleepNotification, _ => {
                timer?.Invalidate();
                timer = null;
                session.Suspend();
            });
            wakeObserver = workspace.AddObserver(NSWorkspace.DidWakeNotification, _ => {
                session.Resume();
                StartTimer();
            });
            StartTimer();
        }
    }

    private void StartTimer(int seconds = 1)
    {
        timer?.Invalidate();
        timer = NSTimer.CreateRepeatingScheduledTimer(TimeSpan.FromSeconds(seconds), _ =>
        {
            bool visible = dashboard is { IsVisible: true, IsMiniaturized: false } || popover != null;
            session.Pulse(visible);
            int interval = !visible && session.Connection.Current.Live ? 10 : 1;
            if (interval != seconds) StartTimer(interval);
        });
    }

    private void ResumeClock()
    {
        if (timer == null || !session.Connection.Current.Live) return;
        session.Pulse();
        StartTimer();
    }

    private void Report(Exception error)
    {
        Console.Error.WriteLine(error);
        if (Testing) Environment.Exit(1);
    }

    private sealed class MenuIndicator(NSStatusBarButton button, MonitorSession session, NSMenuItem[] liveCommands) : IObserver<Snapshot>
    {
        public void OnNext(Snapshot sample)
        {
            var state = session.Connection.Current;
            foreach (var item in liveCommands)
                if (item.Hidden == state.Live) item.Hidden = !state.Live;
            var title = state.PersonalAvailable ? $" {sample.MacRunning}/{sample.MacLimit}" : " –";
            if (button.Title != title) button.Title = title;
            if (!state.PersonalAvailable)
            {
                button.ToolTip = state.Issue.Length > 0 ? state.Issue : "QueueCanary · Waiting for GitHub";
                return;
            }
            button.ToolTip = $"QueueCanary · {(state.Live ? "Owner estimate" : "Demo")} · {sample.MacRunning} of {sample.MacLimit} Macs busy · {sample.Waiting} queued";
        }
        public void OnError(Exception error) => Console.Error.WriteLine(error);
        public void OnCompleted() { }
    }

    private OahuContainer Screen(bool expanded) =>
        OahuScreens.CreateContainer<IMonitor>(new MonitorViewModel(session, samples, expanded,
            () => BeginInvokeOnMainThread(ShowDashboard),
            () => BeginInvokeOnMainThread(() => NSApplication.SharedApplication.Terminate(this))));

    private void TogglePopover(object? sender, EventArgs args)
    {
        if (popover != null)
        {
            popover.Close();
            return;
        }

        var button = status.Button!;
        ResumeClock();
        popupScreen = Screen(false);
        popover = new NSPopover
        {
            Behavior = NSPopoverBehavior.Transient,
            Animates = !Testing && !NSWorkspace.SharedWorkspace.AccessibilityDisplayShouldReduceMotion,
            ContentViewController = popupScreen.ViewController,
            ContentSize = new CGSize(404, 518)
        };
        closeObserver = NSNotificationCenter.DefaultCenter.AddObserver(
            NSPopover.DidCloseNotification, PopoverClosed, popover);
        popover.Show(button.Bounds, button, NSRectEdge.MinYEdge);
    }

    private void PopoverClosed(NSNotification notification)
    {
        closeObserver?.Dispose();
        closeObserver = null;
        var closed = popover;
        var content = popupScreen;
        popover = null;
        popupScreen = null;
        // OAHU closes subscriptions but intentionally leaves a usable hosting
        // controller. We never reuse it. Release both native wrappers on close.
        content?.Dispose();
        closed?.Dispose();
        content?.ViewController.Dispose();
    }

    private void ShowDashboard()
    {
        popover?.Close();
        if (dashboard == null)
        {
            dashboardScreen = Screen(true);
            dashboard = NSWindow.GetWindowWithContentViewController(dashboardScreen.ViewController);
            dashboard.Title = "QueueCanary";
            dashboard.StyleMask |= NSWindowStyle.Resizable | NSWindowStyle.Miniaturizable;
            dashboard.ContentMinSize = new CGSize(950, 610);
            var visible = NSScreen.MainScreen!.VisibleFrame;
            dashboard.SetContentSize(new CGSize(Math.Min(1160, visible.Width - 60), Math.Min(774, visible.Height - 75)));
            dashboard.Center();
            if (!Testing && !NSProcessInfo.ProcessInfo.Arguments.Contains("--live-smoke"))
                dashboard.FrameAutosaveName = "QueueCanaryDashboard";
            // Subscribing to the .NET WillClose event installs a window delegate.
            // Observe the notification directly to avoid retaining SwiftUI table views.
            dashboardObserver = NSNotificationCenter.DefaultCenter.AddObserver(
                NSWindow.WillCloseNotification, DashboardClosed, dashboard);
        }

        if (Testing)
            dashboard.OrderFrontRegardless();
        else
        {
            ResumeClock();
            if (dashboard.IsMiniaturized) dashboard.Deminiaturize(this);
            NSApplication.SharedApplication.Activate();
            dashboard.MakeKeyAndOrderFront(this);
        }
    }

    private void DashboardClosed(NSNotification notification)
    {
        dashboardObserver?.Dispose();
        dashboardObserver = null;
        var closed = dashboard;
        var content = dashboardScreen;
        dashboard = null;
        dashboardScreen = null;
        content?.Dispose();
        // AppKit is still closing the window. Release only the captured pair,
        // on the next turn, in case another dashboard opens in the meantime.
        BeginInvokeOnMainThread(() =>
        {
            closed?.Dispose();
            content?.ViewController.Dispose();
        });
    }

    public override void WillTerminate(NSNotification notification)
    {
        timer?.Invalidate();
        sleepObserver?.Dispose();
        wakeObserver?.Dispose();
        session.Stop();
        try { session.PendingHistory.Wait(TimeSpan.FromSeconds(2)); }
        catch (AggregateException) { Console.Error.WriteLine("Could not finish saving local history."); }
        statusSubscription?.Dispose();
        popover?.Close();
        dashboard?.Close();
        popupScreen?.Dispose();
        dashboardScreen?.Dispose();
        dashboardObserver?.Dispose();
        NSStatusBar.SystemStatusBar.RemoveStatusItem(status);
    }
}
