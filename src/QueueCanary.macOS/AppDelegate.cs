using AdamE.Oahu;
using AppKit;
using CoreGraphics;
using Foundation;
using QueueCanary.App;

namespace QueueCanary.Mac;

[Register("AppDelegate")]
public sealed partial class AppDelegate : NSApplicationDelegate
{
    private readonly MonitorSession session;

    public AppDelegate()
    {
        if (Testing)
        {
            session = new(stress: true);
            return;
        }
        if (NSProcessInfo.ProcessInfo.Arguments.Contains("--live-smoke"))
        {
            var temporary = Path.Combine(Path.GetTempPath(), $"QueueCanary-test-{Guid.NewGuid():N}.sqlite3");
            session = new(historyFor: key => new UsageStore(temporary, key));
            return;
        }
        var defaults = NSUserDefaults.StandardUserDefaults;
        var profiles = new ProfileStore(defaults.StringForKey, (key, value) => defaults.SetString(value, key));
        var path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Library",
            "Application Support", "QueueCanary", "history.sqlite3");
        session = new(profiles, key => new UsageStore(path, key));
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
    private IDisposable? statusSubscription, commandSubscription;
    private NSObject[] anchorObservers = [];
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
        button.ImagePosition = NSCellImagePosition.ImageLeading;
        button.Activated += TogglePopover;
        samples = Testing ? new CountedState(session.Sample) : session.Sample;
        statusSubscription = session.Bird.Subscribe(new BirdItem(button));
        commandSubscription = session.Connection.Subscribe(new LiveCommands(liveCommands));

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

    private sealed class LiveCommands(NSMenuItem[] items) : IObserver<Connection>
    {
        public void OnNext(Connection state)
        {
            foreach (var item in items)
                if (item.Hidden == state.Live) item.Hidden = !state.Live;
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
            // The content sets the size, so a quiet popover stays small.
            ContentViewController = popupScreen.ViewController
        };
        closeObserver = NSNotificationCenter.DefaultCenter.AddObserver(
            NSPopover.DidCloseNotification, PopoverClosed, popover);
        popover.Show(button.Bounds, button, NSRectEdge.MinYEdge);
        // The bird changes width with its text, and marking failures as seen clears "Peerless failed".
        // The menu bar then moves the item, so point the popover at it again.
        anchorObservers = new[] { NSWindow.DidResizeNotification, NSWindow.DidMoveNotification }.Select(name =>
            NSNotificationCenter.DefaultCenter.AddObserver(name, _ => AnchorPopover(), button.Window)).ToArray();
        session.SetWatching(true);
    }

    private void AnchorPopover()
    {
        if (popover is { Shown: true } open) open.Show(status.Button!.Bounds, status.Button, NSRectEdge.MinYEdge);
    }

    private void PopoverClosed(NSNotification notification)
    {
        foreach (var observer in anchorObservers) observer.Dispose();
        anchorObservers = [];
        closeObserver?.Dispose();
        closeObserver = null;
        var closed = popover;
        var content = popupScreen;
        popover = null;
        popupScreen = null;
        session.SetWatching(false);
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
        commandSubscription?.Dispose();
        popover?.Close();
        dashboard?.Close();
        popupScreen?.Dispose();
        dashboardScreen?.Dispose();
        dashboardObserver?.Dispose();
        NSStatusBar.SystemStatusBar.RemoveStatusItem(status);
    }
}
