using QueueCanary.App;

internal static partial class ProfileFixtures
{
    private static async Task PausedWatchlist()
    {
        var api = new Api { Account = Other, Running = ["e"] };
        var history = new History();
        var session = new MonitorSession(historyFor: _ => history, source: api);
        session.SetLive(true);
        await Settled(session);
        api.LimitedProject = "a";
        session.Refresh(true);
        await Settled(session);
        await session.PendingHistory;
        var live = session.Jobs.Items.Single();
        var retry = session.Connection.Current.NextRetry;
        int calls = api.Calls;
        Check(session.Coverage.Current.Personal is { Checked: 4, Total: 5, Macs: 1 } &&
            live.Repository == "fixture-owner/e" && retry > session.Sample.Current.Second,
            "One watched repository is limited and a background Mac is running");

        session.ToggleProject("a");
        await Settled(session);
        var owner = session.Coverage.Current.Personal;
        Check(owner is { Checked: 4, Total: 5, Macs: 1 } && owner.Issue.Length > 0 &&
            session.Jobs.Items.Single() == live && session.Connection.Current.NextRetry == retry && api.Calls == calls,
            $"Removing a during cooldown must preserve e and partial coverage, got {owner.Checked}/{owner.Total}, " +
            $"{owner.Macs} Macs, {api.Calls - calls} calls");
        session.Configure(new(6, 20));
        await session.PendingHistory;
        Check(!history.Batches.Last().Owners.Single().Complete, "Pending inventory must break history");
        Console.WriteLine("PASS paused watchlist retains the background Mac and incomplete inventory");
    }

    private static async Task SameNameAcrossOwners()
    {
        var profiles = ProfileStore.InMemory();
        var profile = profiles.Load(Original)!;
        profiles.Save(profile with { Limits = new(IncludePublic: true) });
        // Both owners have a repository named oahu. Only the personal one is a preset.
        var api = new Api { PublicRepositories = ["oahu"], Running = ["oahu"] };
        var session = new MonitorSession(profiles, source: api);
        session.SetLive(true);
        await Settled(session);
        var contributor = session.Coverage.Current.Contributor;
        var external = session.Jobs.Items.Single(j => j.Repository == $"{profile.Contributor}/oahu");
        Check(contributor.Macs == 1 && session.Coverage.Current.Personal.Macs == 1, "Owner-specific Mac usage");

        api.LimitedProject = "GoogleApisForiOSComponents";
        session.Refresh(true);
        await Settled(session);
        // The refresh reread one of the contributor's repositories, which can move the oldest sample.
        contributor = session.Coverage.Current.Contributor;
        int calls = api.Calls;
        foreach (bool watched in new[] { false, true })
        {
            session.ToggleProject("oahu");
            await Settled(session);
            Check(session.Projects.Items.Single(p => p.Key == "oahu").Watched == watched &&
                session.Coverage.Current.Contributor == contributor && session.Jobs.Items.Contains(external) &&
                api.Calls == calls, "A paused edit must preserve the other owner’s identically named repository");
        }
        session.Configure(new(IncludePublic: false));
        Check(!session.Jobs.Items.Contains(external), "Disabling public discovery removes out-of-scope data");
        Console.WriteLine("PASS same-name watchlist edits preserve only in-scope owner coverage");
    }

    private static async Task ChangeOwnership()
    {
        // One author's work in both accounts. Only the signed-in login decides whose it is.
        var api = new Api { Running = ["oahu", "a"], Actor = Other.Login };
        var session = new MonitorSession(ProfileStore.InMemory(), source: api);
        session.SetLive(true);
        await Settled(session);
        Check(session.Changes.Items.Single() is { Repository: "oahu", Mine: false, Title: "Fixture change" },
            "Another author's push is not mine");

        api.Account = Other;
        session.Refresh(true);
        await Settled(session);
        var change = session.Changes.Items.Single();
        Check(change is { Repository: "a", Mine: true, Running: 1 }, "Changes follow the signed-in account");
        Check(session.Jobs.Items.Single().ChangeKey == change.Key, "The job links to the new account's change");

        api.IdentityFailure = "GitHub timed out";
        session.Refresh(true);
        await Settled(session);
        Check(session.Changes.Items.Single() is { Mine: true, Stale: true },
            "A temporary login failure keeps changes and marks them stale");

        api.SignedOut = true;
        session.Refresh(true);
        await Settled(session);
        Check(session.Changes.Items.Count == 0, "Signing out clears changes");
        session.SetLive(false);
        Check(session.Changes.Items.Any(c => c.Name == "#1093" && c.Mine), "The demo restores its own changes");
        Console.WriteLine("PASS change ownership follows the signed-in account");
    }

    private static async Task LoginRecovery()
    {
        foreach (int outage in new[] { 30, 870, 871 })
        {
            var clock = new SessionClock();
            var api = new Api { Account = Other, Running = ["e", "b"] };
            var history = new History();
            var session = new MonitorSession(historyFor: _ => history, source: api, timeProvider: clock);
            session.SetLive(true);
            await Settled(session);
            await session.PendingHistory;
            int inventories = api.Inventories;
            string segment = history.Batches.Last().Session;

            clock.Second += 30;
            api.IdentityFailure = "GitHub timed out";
            session.Pulse();
            await Settled(session);
            Check(session.Coverage.Current.Personal is { Checked: 0, Total: 5, Macs: 0 } &&
                session.Jobs.Items.Count == 2 && session.Jobs.Items.All(j => j.Frozen > 0),
                "An unverified login hides every reading from the estimate");

            // Read the first recovered batch. A longer outage also makes the next scan due.
            clock.Second += outage;
            int writes = history.Batches.Count;
            session.Refresh(true);
            await Settled(session);
            await session.PendingHistory;
            var recovered = history.Batches.Skip(writes).First(b => b.Watched != null);
            bool fresh = outage + 30 <= 900;
            var owner = recovered.Owners.Single();
            Check(owner.Complete == fresh && owner.Macs == (fresh ? 2 : 1) && recovered.Session != segment,
                $"After {outage}s expected {(fresh ? "retained" : "expired")} background readings, got {owner}");
            if (outage == 30) Check(api.Inventories == inventories, "A brief timeout must not trigger a scan");
        }
        Console.WriteLine("PASS login recovery restores recent background readings and expires old ones");
    }

    private sealed class SessionClock : TimeProvider
    {
        public int Second = 1_800_000_000;
        public override DateTimeOffset GetUtcNow() => DateTimeOffset.FromUnixTimeSeconds(Second);
    }

    private enum Condition { Healthy, LoginLimited, WatchedLimited, DiscoveryLimited, IdentityUnavailable }
    private enum Transition { Automatic, Manual, Add, Remove, Switch, Wake, Scan }

    private static async Task TransitionMatrix()
    {
        int count = 0;
        List<Exception> failures = [];
        foreach (var state in Enum.GetValues<Condition>())
        foreach (var action in Enum.GetValues<Transition>())
        {
            try { await new Scenario(state, action).Run(); }
            catch (Exception error) { failures.Add(new InvalidOperationException($"{state} / {action}: {error.Message}", error)); }
            count++;
        }
        if (failures.Count > 0) throw new AggregateException(failures);
        Console.WriteLine($"PASS {count} monitoring transitions, including account isolation, coverage and retry boundaries");
    }

    // Each cell starts with its own profile, polling budgets, clock and stores.
    private sealed class Scenario
    {
        private readonly Condition state;
        private readonly Transition action;
        private readonly SessionClock clock = new();
        private readonly Api api = new() { Account = Other, Running = ["e", "b"] };
        private readonly History history = new(), otherHistory = new();
        private readonly MonitorSession session;

        public Scenario(Condition state, Transition action)
        {
            this.state = state;
            this.action = action;
            session = new MonitorSession(historyFor: key => key switch {
                "github.com/400" => history, "github.com/501" => otherHistory,
                _ => throw new InvalidOperationException($"Unexpected history partition {key}")
            }, source: api, timeProvider: clock);
        }

        private async Task Finish()
        {
            await Settled(session);
            await session.PendingHistory;
        }

        public async Task Run()
        {
            await Prepare();
            int retry = session.Connection.Current.NextRetry;
            int watchedUntil = session.Health.Current.RateLimitedUntil;
            int discoveryUntil = session.Coverage.Current.BlockedUntil;
            int calls = api.Calls, inventories = api.Inventories, writes = history.Writes;
            string segment = history.Batches.Last().Session;
            clock.Second++;
            await Act();
            if (action == Transition.Switch)
            {
                await CheckSwitch(writes, watchedUntil, discoveryUntil);
                return;
            }

            Check(session.Health.Current.RateLimitedUntil == watchedUntil &&
                session.Coverage.Current.BlockedUntil == discoveryUntil, "Account deadlines changed");
            CheckReads(calls, inventories, writes, retry);
            CheckCoverage(writes, segment);
            await CheckRecovery();
        }

        private async Task Prepare()
        {
            session.SetLive(true);
            await Finish();
            if (action == Transition.Add)
            {
                // Discovery may return different casing from the stored watchlist.
                api.Repositories = ["a", "B", "c", "d", "e"];
                session.ToggleProject("b");
                await Finish();
                Check(session.Jobs.Items.Any(j => j.Repository == "fixture-owner/B"), "Missing background B");
            }
            Check(session.Coverage.Current.Personal is { Checked: 5, Total: 5, Macs: 2, Issue: "" } &&
                history.Batches.Last().Owners.Single().Complete, "Start from complete verified coverage");

            switch (state)
            {
                case Condition.LoginLimited:
                case Condition.IdentityUnavailable:
                    api.IdentityFailure = state == Condition.LoginLimited ? "Rate limited" : "GitHub unavailable";
                    session.Refresh(true);
                    break;
                case Condition.WatchedLimited:
                    api.LimitedProject = "a";
                    session.Refresh(true);
                    break;
                case Condition.DiscoveryLimited:
                    api.FailedRead = ("rate_limit", "same");
                    session.ScanOwners();
                    break;
            }
            await Finish();
            api.LimitedProject = null;
            int delay = state switch {
                Condition.IdentityUnavailable => 30,
                Condition.LoginLimited or Condition.WatchedLimited => 300,
                _ => 0
            };
            Check(session.Connection.Current.NextRetry == (delay == 0 ? 0 : clock.Second + delay) &&
                session.Health.Current.RateLimitedUntil == (state == Condition.WatchedLimited ? clock.Second + 300 : 0) &&
                session.Coverage.Current.BlockedUntil == (state == Condition.DiscoveryLimited ? clock.Second + 300 : 0),
                "Failure must reach its own retry policy");
            if (state == Condition.DiscoveryLimited)
                Check(session.Coverage.Current.Personal.Issue == "Rate limited", "Expected an owner discovery error");
        }

        private async Task Act()
        {
            switch (action)
            {
                case Transition.Automatic: session.Refresh(); break;
                case Transition.Manual:
                    if (state == Condition.IdentityUnavailable) api.IdentityFailure = "GitHub unavailable";
                    session.Refresh(true);
                    break;
                case Transition.Add: session.ToggleProject("b"); break;
                case Transition.Remove: session.ToggleProject("a"); break;
                case Transition.Switch:
                    api.Account = new(501, "another-owner");
                    api.Repositories = ["new-repo"];
                    session.Refresh(true);
                    break;
                case Transition.Wake:
                    int calls = api.Calls;
                    session.Suspend();
                    session.Refresh(true);
                    session.ScanOwners();
                    Check(api.Calls == calls, "No reads during sleep");
                    session.Resume();
                    break;
                case Transition.Scan: session.ScanOwners(); break;
            }
            await Finish();
        }

        private async Task CheckSwitch(int writes, int watchedUntil, int discoveryUntil)
        {
            Check(session.Sample.Current.Owner == api.Account.Login && session.Connection.Current.Updated > 0 &&
                session.Projects.Items.Single().Key == "new-repo" && session.Jobs.Items.Count == 0 &&
                session.Health.Current.RateLimitedUntil == 0 && session.Coverage.Current.BlockedUntil == 0 &&
                session.Connection.Current.NextRetry == 0 && history.Writes == writes &&
                otherHistory.Owners.SetEquals([api.Account.Login]), "Switch must isolate observations, budgets and writes");
            api.Account = Other;
            api.Repositories = ["a", "b", "c", "d", "e"];
            session.Refresh(true);
            await Finish();
            Check(session.Sample.Current.Owner == Other.Login && session.Health.Current.RateLimitedUntil == watchedUntil &&
                session.Coverage.Current.BlockedUntil == discoveryUntil && (session.Connection.Current.Updated > 0) == (watchedUntil == 0),
                "Returning restores only verified account deadlines");
        }

        private bool Edit => action is Transition.Add or Transition.Remove;
        private bool LoginFailed => state is Condition.LoginLimited or Condition.IdentityUnavailable;
        private bool DiscoveryPaused => state == Condition.DiscoveryLimited;

        private void CheckReads(int calls, int inventories, int writes, int retry)
        {
            bool scan = action == Transition.Scan;
            bool manual = action == Transition.Manual;
            bool blocked = scan ? LoginFailed || DiscoveryPaused : !manual && retry > 0;
            bool identityOnly = manual && (state == Condition.WatchedLimited || state == Condition.IdentityUnavailable);
            int requests = api.Calls - calls;
            if (blocked) Check(requests == 0, $"Expected no requests, got {requests}");
            else if (identityOnly) Check(requests == 1, $"Expected one identity request, got {requests}");
            else Check(requests > 1, "Expected repository reads");
            bool shouldScan = !blocked && !DiscoveryPaused && (scan || Edit || action == Transition.Wake);
            Check(api.Inventories - inventories == (shouldScan ? 1 : 0), "Unexpected inventory reads");
            if (blocked || identityOnly)
                Check(history.Writes == writes && session.Connection.Current.NextRetry >= retry,
                    "No unverified writes or shortened retry");
            else
                Check(history.Writes > writes && session.Connection.Current.NextRetry == (scan ? retry : 0) &&
                    history.Batches.Skip(writes).Any(b => b.Watched != null) == !scan,
                    "Verified reads record history and clear only their own retry");
        }

        private void CheckCoverage(int writes, string segment)
        {
            var owner = session.Coverage.Current.Personal;
            // A verified login restores recent background readings. Discovery errors and sleep need a new scan.
            bool loginRecovered = state == Condition.LoginLimited && action == Transition.Manual;
            bool staleBackground = (LoginFailed && !loginRecovered) || DiscoveryPaused || (state == Condition.WatchedLimited && action == Transition.Wake);
            var job = session.Jobs.Items.Single(j => j.Repository == "fixture-owner/e");
            Check(owner.Total == 5 && (job.Frozen > 0) == staleBackground &&
                owner.Macs == session.Jobs.Items.Count(j => j.Frozen == 0 && j.Mac && j.Status == "Running") &&
                session.Sample.Current.MacRunning == owner.Macs,
                $"Background Mac frozen at {job.Frozen}, {owner.Checked}/{owner.Total} checked, {owner.Macs} Macs");
            Check(session.Sample.Current.Owner == Other.Login && otherHistory.Writes == 0 &&
                session.Projects.Items.Count(p => p.Watched) == (action == Transition.Remove ? 3 : 4) &&
                !session.Projects.Items.Any(p => !p.Preset && p.Key.Equals("fixture-owner/b", StringComparison.OrdinalIgnoreCase)),
                "Watchlist membership, promotion or owner isolation failed");
            if (DiscoveryPaused) Check(owner.Issue == "Rate limited", "Lost discovery error");
            if (Edit && state != Condition.Healthy) Check(owner.Issue.Length > 0, "An edited inventory must stay partial");
            bool complete = !staleBackground && state != Condition.WatchedLimited;
            Check((owner.Checked == 5 && owner.Issue == "") == complete, "Misleading coverage");
            if (history.Writes > writes)
            {
                var latest = history.Batches.Last();
                Check(latest.Owners.Single().Complete == complete, "History disagrees with coverage");
                if (Edit)
                    Check(!history.Batches[writes].Owners.Single().Complete,
                        "A watched refresh before the new inventory must record a gap");
                if (Edit || action == Transition.Wake)
                    Check(latest.Session != segment, "History bridged a watchlist change or sleep");
            }
        }

        private async Task CheckRecovery()
        {
            // Advance without sleeping. A paused reader must resume at its deadline.
            int deadline = Math.Max(session.Connection.Current.NextRetry, session.Coverage.Current.BlockedUntil);
            if (deadline == 0) return;
            clock.Second = deadline - 1;
            int calls = api.Calls, inventories = api.Inventories;
            if (DiscoveryPaused) session.ScanOwners(); else session.Pulse();
            await Finish();
            Check(api.Calls == calls, "Read before deadline");
            clock.Second++;
            if (DiscoveryPaused) session.ScanOwners(); else session.Pulse();
            await Finish();
            Check(api.Calls > calls && session.Connection.Current.NextRetry == 0 &&
                session.Coverage.Current.BlockedUntil == 0 && session.Health.Current.RateLimitedUntil == 0,
                "Reader did not recover at deadline");
            if (LoginFailed && !Edit && action != Transition.Wake)
                Check(api.Inventories == inventories, "Login recovery must not repeat the owner scan");
            Check(session.Coverage.Current.Personal is { Checked: 5, Total: 5, Macs: 2, Issue: "" } &&
                history.Batches.Last().Owners.Single().Complete, "Recovery did not restore full coverage");
        }
    }
}
