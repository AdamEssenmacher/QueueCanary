using AdamE.Oahu;
using QueueCanary.App;
using QueueCanary.Core;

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
        Check(((CountedState)samples).Active == count, $"expected {count} subscriptions");
    }

    private static bool InventoryReady(Coverage coverage, int watched)
    {
        var owner = coverage.Personal;
        return !coverage.Scanning && owner.Issue.Length == 0 && owner.Total > 0 && owner.Checked >= watched;
    }

    private static void CheckInventory(Coverage fixture)
    {
        var owner = fixture.Personal with { Checked = 4, Total = 4, Issue = "" };
        bool Ready(OwnerStats personal, bool scanning = false) =>
            InventoryReady(fixture with { Personal = personal, Scanning = scanning }, 4);

        Check(Ready(owner), "All four repositories watched");
        Check(Ready(owner with { Total = 5 }), "Inventory succeeded with partial background coverage");
        Check(!Ready(owner with { Issue = "Discovery unavailable" }), "Watches alone cannot prove discovery succeeded");
        Check(!Ready(owner, scanning: true), "Inventory still scanning");
        Check(!Ready(owner with { Checked = 3 }), "Missing watched coverage");
    }

    private async Task ExerciseLive()
    {
        try
        {
            for (int i = 0; i < 600 && session.Connection.Current.Refreshing; i++) await Task.Delay(100);
            var state = session.Connection.Current;
            Check(state.Live && !state.Refreshing && state.Updated > 0 && state.Issue == "", "Live refresh " + state.Issue);
            Check(session.History.Current.Count == 0, "No simulated history");
            var watched = session.Projects.Items.Where(p => p.Watched).ToArray();
            Check(watched.Length > 0 && watched.All(p => p.Observed > 0), "All watched repositories");
            Check(session.Jobs.Items.All(j => j.Url.StartsWith("https://github.com/")), "Live links");
            await WaitFor(() => session.Sample.Current.MacLimit == 8 && session.Summary.Current.Macs is "Full" or [.., '8']);
            Check(session.Sample.Current.HostedLimit == 20, "macOS override preserves hosted limit");
            Console.WriteLine("PASS native settings and status item");
            for (int i = 0; i < 1450 && session.Coverage.Current.Scanning; i++) await Task.Delay(100);
            var coverage = session.Coverage.Current;
            var owner = coverage.Personal;
            Console.WriteLine($"Owner coverage {owner.Checked}/{owner.Total}, {owner.Issue}");
            foreach (var issue in session.Projects.Items.Where(p => p.Error != "").GroupBy(p => p.Error))
                Console.WriteLine($"Incomplete coverage: {issue.Count()} {issue.Key}");
            Check(InventoryReady(coverage, watched.Count(p => p.Owner == owner.Owner)), "Owner discovery " + owner.Issue);
            var contributor = coverage.Contributor;
            Check(contributor.Total == watched.Count(p => p.Owner == contributor.Owner), "Contributor remains partial");
            Check(session.Projects.Items.Select(p => p.Key).Distinct().Count() == session.Projects.Items.Count, "Unique project keys");
            await Task.Delay(700);
            status.Button!.PerformClick(this);
            await Task.Delay(900);
            Check(popover?.Shown == true, "Live popover visible");
            foreach (var project in session.Projects.Items.Where(p => p.Watched))
                Console.WriteLine($"{project.Name} {project.Running} running, {project.Queued} queued");
            Console.WriteLine($"Bird {session.Bird.Current.Mood} · {session.Attention.Items.Count} changes · {session.Jobs.Items.Count} jobs");
            Check(session.Bird.Current.Mood != Mood.Offline && session.Attention.Items.All(r => r.Url.StartsWith("https://github.com/")), "Live popover rows");
            popover!.Close();
            session.Refresh();
            for (int i = 0; i < 600 && session.Connection.Current.Refreshing; i++) await Task.Delay(100);
            Check(session.Connection.Current.Updated > state.Updated && session.Connection.Current.Issue == "",
                "Second live refresh " + session.Connection.Current.Issue);
            Check(session.Jobs.Items.Select(j => j.Key).Distinct().Count() == session.Jobs.Items.Count, "Unique keys");
            Check(session.Sample.Current.MacLimit == 8, "Mac limit survived refresh");
            await WaitFor(() => session.Report.Current.AsOf >= session.Connection.Current.Updated);
            bool complete = owner.Checked == owner.Total && owner.Issue.Length == 0;
            Check(session.Report.Current.Error.Length == 0 && (session.Report.Current.Samples > 0) == complete,
                "SQLite report " + session.Report.Current.Error);
            if (contributor.Owner.Length > 0)
            {
                session.SelectHistory(new(contributor.Owner, false, 24));
                await WaitFor(() => session.Report.Current.Filter.Owner == contributor.Owner);
                Check(session.Report.Current.Filter is { Mac: false, Hours: 24 }, "Contributor history filter");
                Check(session.Report.Current.Error == "" && session.Report.Current.Samples > 0, "Contributor has saved samples");
            }
            session.SelectHistory(new(owner.Owner, true, 168));
            await WaitFor(() => session.Report.Current.Filter.Hours == 168);
            Check((session.Report.Current.Samples > 0) == complete, "Seven-day capacity view reflects coverage");
            session.ClearHistory();
            await WaitFor(() => session.Report.Current.Samples == 0);
            Check(session.Report.Current.Error == "", "Isolated history cleared");
            Console.WriteLine("PASS live refresh, SQLite report, owner filters and clear");
            var health = session.Health.Current;
            Console.WriteLine($"Live session: {health.Requests} requests, {health.Failures} failures, {health.Refreshes} refreshes, {health.SkippedStarts} missed starts, {health.Disappeared} disappeared");
            dashboard!.Close();
            await Task.Delay(800);
            using var process = System.Diagnostics.Process.GetCurrentProcess();
            var cpu = process.TotalProcessorTime;
            int tick = session.Sample.Current.Tick;
            StartTimer();
            await Task.Delay(3500);
            timer!.Invalidate();
            Check(session.Sample.Current.Tick == tick, "No hidden clock updates");
            Console.WriteLine($"Hidden for 3.5s: {(process.TotalProcessorTime - cpu).TotalMilliseconds:F1} ms CPU, no UI ticks");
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

    private async Task CheckBird(Mood mood, string text)
    {
        // Observers hear about a change on a later turn of the main loop.
        await Task.Delay(30);
        var button = status.Button!;
        Check(session.Bird.Current.Mood == mood && button.Title.Trim() == text && button.Image != null &&
            button.ToolTip == session.Bird.Current.Label && button.AccessibilityLabel == session.Bird.Current.Label, $"Bird {mood} {text}: {session.Bird.Current}, title \"{button.Title}\", tip {button.ToolTip}, label {button.AccessibilityLabel}, image {button.Image != null}");
    }

    /// What is drawn between two points across the image. Shape is how opaque each pixel is. Color is the middle red,
    /// green and blue of the pixels that are more than half opaque. With no such pixel it is far from every real color.
    private static (byte[] Shape, int[] Color) Paint(AppKit.NSImage image, int from, int to)
    {
        using var bitmap = new AppKit.NSBitmapImageRep(image.AsTiff() ?? throw new InvalidOperationException("The bird has no pixels"));
        int scale = (int)(bitmap.PixelsWide / image.Size.Width);
        var shape = new List<byte>();
        var solid = new List<AppKit.NSColor>();
        for (int y = 0; y < bitmap.PixelsHigh; y++)
        for (int x = from * scale; x < Math.Min(to * scale, (int)bitmap.PixelsWide); x++)
        {
            var color = bitmap.ColorAt(x, y);
            shape.Add((byte)Math.Round((color?.AlphaComponent ?? 0) * 255));
            if (shape[^1] > 127)
                solid.Add(color!.UsingColorSpace(AppKit.NSColorSpace.SRGBColorSpace) ?? throw new InvalidOperationException("A pixel has no red, green and blue"));
        }
        int Middle(Func<AppKit.NSColor, double> part) =>
            solid.Count == 0 ? -255 : (int)Math.Round(solid.Select(part).Order().ElementAt(solid.Count / 2) * 255);
        return ([.. shape], [Middle(c => c.RedComponent), Middle(c => c.GreenComponent), Middle(c => c.BlueComponent)]);
    }

    /// Nothing reports NeedsYou or a stale reading yet, so these states are drawn straight onto the status item.
    private void CheckNewBirdStates()
    {
        var button = status.Button!;
        var item = new BirdItem(button);
        (byte[] Body, byte[] Badge, int[] Color, int[] BadgeColor, string Title, bool Template) Draw(Bird bird)
        {
            item.OnNext(bird);
            var image = button.Image ?? throw new InvalidOperationException($"No image for {bird}");
            Check(button.ToolTip == bird.Label && button.AccessibilityLabel == bird.Label, $"Label of {bird}");
            var (body, badge) = (Paint(image, 0, BirdItem.Body), Paint(image, BirdItem.Body, (int)image.Size.Width));
            // The bird's color is read where nothing else is drawn. A hollow bird has fewer solid pixels than the dot that overlaps it.
            return (body.Shape, badge.Shape, Paint(image, 0, BirdItem.Clear).Color, badge.Color, button.Title.Trim(), image.Template);
        }
        static int Ink(byte[] paint) => paint.Count(alpha => alpha > 127);
        // The largest difference in red, green or blue, out of 255. Orange and red are about 90 apart in green.
        static int Apart(int[] one, int[] other) => one.Zip(other, (a, b) => Math.Abs(a - b)).Max();
        const int close = 12, far = 40;
        static string Rgb(int[] color) => string.Join(' ', color);

        const string label = "QueueCanary. 1 change needs your approval";
        var waiting = Draw(new(Mood.Waiting, "Waiting 8m", "QueueCanary. A job has waited"));
        var failed = Draw(new(Mood.Failed, "Peerless failed", "QueueCanary. A change failed"));
        var offline = Draw(new(Mood.Offline, "", "QueueCanary. Can't reach GitHub"));
        var needs = Draw(new(Mood.NeedsYou, "1 needs you", label, 1));
        Check(needs is { Title: "1 needs you", Template: false }, $"NeedsYou title \"{needs.Title}\", template {needs.Template}");
        // An approval is a warning, not a failure: Waiting's color on the bird and on the badge, and never Failed's.
        Check(Apart(needs.Color, waiting.Color) <= close && Apart(needs.BadgeColor, waiting.Color) <= close,
            $"NeedsYou has Waiting's color: bird {Rgb(needs.Color)}, badge {Rgb(needs.BadgeColor)}, Waiting {Rgb(waiting.Color)}");
        Check(Apart(needs.Color, failed.Color) >= far && Apart(needs.BadgeColor, failed.BadgeColor) >= far,
            $"NeedsYou does not have Failed's color: bird {Rgb(needs.Color)}, badge {Rgb(needs.BadgeColor)}, Failed {Rgb(failed.Color)}");
        Check(Ink(needs.Badge) > 0, "NeedsYou has a badge");
        foreach (var (mood, badge) in new[] { (Mood.Waiting, waiting.Badge), (Mood.Failed, failed.Badge), (Mood.Offline, offline.Badge) })
            Check(Ink(badge) > 0 && !needs.Badge.SequenceEqual(badge), $"NeedsYou's badge is not {mood}'s");
        Check(needs.Body.SequenceEqual(waiting.Body), "NeedsYou keeps the filled bird");
        Check(Draw(new(Mood.NeedsYou, "", label, 3)).Title == "3", "Without text, NeedsYou shows its count");
        Check(Draw(new(Mood.NeedsYou, "", label)).Title == "" && Draw(new(Mood.Failed, "", label, 3)).Title == "",
            "No count means no number, and only NeedsYou falls back to it");

        foreach (var mood in Enum.GetValues<Mood>())
        {
            var bird = new Bird(mood, mood is Mood.Quiet or Mood.Working or Mood.Offline ? "" : "Some text", $"QueueCanary. {mood}", 2);
            var (fresh, stale) = (Draw(bird), Draw(bird with { Stale = true }));
            Check(Ink(stale.Body) > 0 && Ink(stale.Body) < Ink(fresh.Body), $"A stale {mood} bird is hollow: {Ink(stale.Body)} against {Ink(fresh.Body)}");
            Check(stale.Badge.SequenceEqual(fresh.Badge) && stale.Title == fresh.Title && stale.Template == fresh.Template,
                $"A stale {mood} bird keeps its badge and text, and follows the menu bar only if the fresh one does");
            Check(Apart(stale.Color, fresh.Color) <= close && Apart(stale.BadgeColor, fresh.BadgeColor) <= close,
                $"A stale {mood} bird keeps its color: bird {Rgb(stale.Color)} against {Rgb(fresh.Color)}, badge {Rgb(stale.BadgeColor)} against {Rgb(fresh.BadgeColor)}");
        }
    }

    private async Task ExerciseHost()
    {
        try
        {
            await Task.Delay(250);
            CheckScreens(0);
            CheckInventory(session.Coverage.Current);
            var app = AppKit.NSApplication.SharedApplication;
            Check(app.ActivationPolicy == AppKit.NSApplicationActivationPolicy.Regular &&
                app.MainMenu?.Count >= 5, "Foreground app with menu bar");
            using var process = System.Diagnostics.Process.GetCurrentProcess();
            // The first popover calls OpenDashboard from Swift, then the dashboard calls Advance.
            status.Button!.PerformClick(this);
            await WaitFor(() => dashboard?.IsVisible == true && popover == null && samples.Current.Tick == 1);
            CheckScreens(1);
            await CheckBird(Mood.Waiting, "Waiting 8m");
            await Task.Delay(100);
            session.Navigate("");
            await Task.Delay(420);
            for (int i = 0; i < 50; i++)
            {
                if (i == 0 || i == 25)
                    app.Appearance = AppKit.NSAppearance.GetAppearance(new Foundation.NSString(i == 0 ? "NSAppearanceNameAqua" : "NSAppearanceNameDarkAqua"))
                        ?? throw new InvalidOperationException("Missing system appearance");
                TogglePopover(null, EventArgs.Empty);
                await Task.Delay(i == 0 ? 500 : 60);
                CheckScreens(2);
                Check(session.Jobs.Items.Count == 100, "100-job replay");
                if (i is 4 or 24 or 49)
                {
                    process.Refresh();
                    Console.WriteLine($"Cycle {i + 1}: {process.WorkingSet64 / 1048576} MiB resident");
                }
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
            // Reopen without forcing GC. Swift checks the weak references to the
            // previous dashboard and all closed popovers when it renders tick 52.
            await Task.Delay(500);
            process.Refresh();
            Console.WriteLine($"After close: {process.WorkingSet64 / 1048576} MiB resident");
            session.Advance();
            Check(ApplicationShouldHandleReopen(app, false), "Dock reopen");
            Console.WriteLine("PASS regular activation, menu bar and dashboard reopen");
            await Task.Delay(400);
            CheckScreens(1);
            Check(session.Sample.Current.Tick == 52, "dashboard reopened");
            // Swift then picks "All jobs" in the sidebar and checks that the change's filter goes.
            session.OpenChange(session.Attention.Items[0].Key);
            Check(session.OpenedChange.Current != "", "The window opens on a change");
            // Swift's pick arrives when the main thread gets to it, so wait for it instead of a fixed time.
            await WaitFor(() => session.OpenedChange.Current == "", "Picking All jobs in the window leaves the change");
            await Task.Delay(350);
            // Closed and reopened from the Dock, the window must not return to it. Swift says where it opens.
            dashboard!.Close();
            await Task.Delay(100);
            CheckScreens(0);
            session.Restart();
            Check(ApplicationShouldHandleReopen(app, false), "Dock reopen after leaving a change");
            await Task.Delay(400);
            CheckScreens(1);
            // The fixture's push gains a pull request at 45s. Swift checks that the window still lists its jobs.
            string pushed = session.Changes.Items.Single(c => c.Branch == "local").Key;
            session.OpenChange(pushed);
            // Swift has to show the pushed change before its key moves, or it has nothing to follow.
            await Task.Delay(500);
            for (int i = 0; i < 3; i++)
            {
                session.Advance();
                await Task.Delay(40);
            }
            string followed = session.OpenedChange.Current;
            Check(session.Sample.Current.Second == 45 && followed != pushed && session.Changes.Items.All(c => c.Key != pushed) &&
                session.Jobs.Items.Count(j => j.ChangeKey == followed) == 83, $"The open change follows its runs: {followed}");
            await Task.Delay(750);
            dashboard!.Close();
            await Task.Delay(100);
            CheckScreens(0);
            session.Restart();
            await CheckBird(Mood.Working, "");
            foreach (var (mood, text) in new[] { (Mood.Waiting, "Waiting 8m"), (Mood.Failed, "Peerless failed"), (Mood.Failed, "Peerless failed"),
                (Mood.Offline, ""), (Mood.Failed, "Peerless failed") })
            {
                session.Advance();
                await CheckBird(mood, text);
            }
            // Opening the popover is enough to see the failure.
            TogglePopover(null, EventArgs.Empty);
            await Task.Delay(100);
            await CheckBird(Mood.Waiting, "Waiting 8m");
            Check(session.Attention.Items.Any(r => r.Section == "Failed"), "Seen failure stays listed");
            // Clearing the text narrowed the item. The popover must end up where a fresh one opens.
            double PopoverOffset() => popover!.ContentViewController!.View.Window!.Frame.GetMidX() - status.Button!.Window!.Frame.GetMidX();
            await Task.Delay(300);
            double moved = PopoverOffset();
            popover!.Close();
            await Task.Delay(100);
            CheckScreens(0);
            TogglePopover(null, EventArgs.Empty);
            await Task.Delay(300);
            Check(Math.Abs(moved - PopoverOffset()) <= 2, $"Popover follows the bird: {moved} against {PopoverOffset()}");
            popover!.Close();
            await Task.Delay(100);
            CheckScreens(0);
            await CheckBird(Mood.Waiting, "Waiting 8m");
            CheckNewBirdStates();
            new BirdItem(status.Button!).OnNext(new(Mood.Quiet, "", "QueueCanary. Nothing needs you"));
            Check(status.Button!.Image is { Template: true }, "Quiet bird follows the menu bar");
            Console.WriteLine("PASS bird states");
            statusSubscription!.Dispose();
            commandSubscription!.Dispose();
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

    private static async Task WaitFor(Func<bool> ready, string failure = "The Swift popover did not open the dashboard and advance the sample.")
    {
        for (var retry = 0; retry < 100; retry++)
        {
            if (ready()) return;
            await Task.Delay(50);
        }
        throw new TimeoutException(failure);
    }

    private static void Check(bool value, string message)
    {
        if (!value) throw new InvalidOperationException(message);
    }
}
