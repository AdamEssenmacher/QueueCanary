using System.Text.Json;
using QueueCanary.App;
using QueueCanary.Core;
using QueueCanary.GitHub;

internal static partial class ProfileFixtures
{
    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static readonly GitHubAccount Original = new(8496021, "AdamEssenmacher");
    private static readonly GitHubAccount Other = new(400, "fixture-owner");

    public static async Task Run()
    {
        const string watchKey = "QueueCanary.Watched.v1";
        const string limitsKey = "QueueCanary.Limits.AdamEssenmacher.v1";
        var settings = new Dictionary<string, string> {
            [watchKey] = "oahu,Plugin.Firebase",
            [limitsKey] = "8,30,3,12,1"
        };
        var profiles = new ProfileStore(key => settings.GetValueOrDefault(key), (key, value) => settings[key] = value);
        Check(profiles.Load(Other with { Login = Original.Login }) == null, "Recycled login cannot inherit settings");
        var legacy = profiles.Load(Original)!;
        Check(legacy.HistoryKey == Original.Login && legacy.Projects.Length == 4 &&
            legacy.Watched.SequenceEqual(["oahu", "Plugin.Firebase"]) &&
            legacy.Limits == new ReferenceLimits(8, 30, 3, 12, true), "Preserve original settings and history key");
        var api = new Api();
        var original = new History();
        var other = new History();
        var session = new MonitorSession(profiles, key => key switch {
            "AdamEssenmacher" => original, "github.com/400" => other,
            _ => throw new InvalidOperationException("Unexpected partition")
        }, source: api);

        Check(api.Calls == 0 && session.Projects.Items.Count(p => p.Watched) == 4, "Offline start");
        session.SetLive(true);
        await Settled(session);
        Check(session.Sample.Current is { MacLimit: 8, HostedLimit: 30 } &&
            session.Coverage.Current.IncludePublic && session.Projects.Items.Count(p => p.Watched) == 2,
            "Live upgrade restores references, discovery and watchlist");
        await session.PendingHistory;
        session.Configure(new(9, 30, 3, 12, true));
        Check(settings[limitsKey] == "8,30,3,12,1" && settings[watchKey] == "oahu,Plugin.Firebase",
            "Keep v1 defaults for rollback");

        // Hold a read so the clear is queued behind it until another account is active.
        original.Gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            session.SelectHistory(new("TobiasBuchholz", true, 24));
            session.ClearHistory();
            api.Account = Other;
            session.Refresh(true);
            await Settled(session);
            Check(session.Sample.Current is { Owner: "fixture-owner", MacLimit: 5, HostedLimit: 20 } &&
                session.Coverage.Current.Contributor.Owner == "" && !session.Coverage.Current.IncludePublic &&
                session.Projects.Items.All(p => p.Owner == Other.Login) &&
                session.Projects.Items.Where(p => p.Watched).Select(p => p.Key).Order()
                    .SequenceEqual(["a", "b", "c", "d"]), "Seed only the new account’s first four owned repositories");
        }
        finally { original.Gate.SetResult(); }
        await session.PendingHistory;
        Check(original.Clears == 1 && other.Clears == 0 && other.Owners.SetEquals([Other.Login]) &&
            !original.Owners.Contains(Other.Login) && session.Report.Current.Filter.Owner == Other.Login,
            "Delayed clears, writes and reports remain with their originating profile");
        session.Configure(new(2, 9));
        session.ToggleProject("b");
        await Settled(session);
        api.Account = Original;
        session.Refresh(true);
        await Settled(session);
        Check(session.Sample.Current.MacLimit == 9 && session.Coverage.Current.IncludePublic &&
            session.Projects.Items.Count(p => p.Watched) == 2, "Restore original profile on return");

        api.SwitchDuringRead = true;
        session.Refresh(true);
        await Settled(session);
        Check(session.Connection.Current.Issue.Contains("account changed") && session.Projects.Items.Count == 0 &&
            session.Jobs.Items.Count == 0 && session.Report.Current.Filter.Owner == "", "Discard mid-fetch account change");
        api.Repositories = ["0", "a", "b", "c", "d"];
        session.Refresh(true);
        await Settled(session);
        Check(session.Sample.Current.MacLimit == 2 &&
            session.Projects.Items.Where(p => p.Watched).Select(p => p.Key).Order().SequenceEqual(["a", "c", "d"]),
            "A new repository cannot silently change an existing watchlist");
        api.SwitchDuringDiscovery = true;
        session.ScanOwners();
        await Settled(session);
        Check(session.Sample.Current.Owner == Original.Login && session.Sample.Current.MacLimit == 9 &&
            session.Projects.Items.All(p => p.Owner != Other.Login), "Discard discovery on account switch");
        api.Account = new(500, "empty");
        api.Repositories = [];
        session.Refresh(true);
        await Settled(session);
        Check(session.Connection.Current.Issue.Contains("No owned repositories") && session.Projects.Items.Count == 0,
            "Empty inventory never falls back to replay");
        api.SignedOut = true;
        session.Refresh(true);
        await Settled(session);
        Check(session.Connection.Current.Issue.Contains("gh auth login") && session.Sample.Current.Owner == "",
            "Signed-out state is actionable");
        session.SetLive(false);
        var calls = api.Calls;
        session.Pulse();
        Check(api.Calls == calls && session.Projects.Items.Count(p => p.Watched) == 4 &&
            session.Jobs.Items.All(j => j.Url == ""), "Return to the offline demo");
        await session.PendingHistory;
        await CliFailures();
        await BatchSwitch();
        await BatchTimeout();
        await FailedDiscoveryReads();
        await FirstInventoryCooldown();
        await BudgetSwitch();
        await ActivationBackoff();
        await DiscoveryFailures();
        await DiscoveryLoginRateLimit();
        await LoginRateLimit();
        await WatchedCooldown();
        await PausedWatchlist();
        await SameNameAcrossOwners();
        await ChangeOwnership();
        await TransitionMatrix();
        await LoginRecovery();
        await DiscoverySchedule();
        await PendingClear();
        SavedStore();
        await SavedSessions();
        await QueueTimes();
        await MissedRuns();
        await ListedRuns();
        await LimitedLists();
        await BirdSessions();
        await GitHubOverHttp();
        await SessionOverHttp();
        Console.WriteLine("PASS profile migration, account switching, delayed history, stable selection and empty inventory");
    }

    private static async Task Settled(MonitorSession session)
    {
        for (int i = 0; i < 500; i++)
        {
            await Task.Delay(10);
            if (!session.Connection.Current.Refreshing && !session.Coverage.Current.Scanning) return;
        }
        throw new TimeoutException("Profile did not settle");
    }

    private static async Task CliFailures()
    {
        foreach (string project in new[] { "a", "e" })
        {
            var api = new Api { Account = Other, Running = ["a", "e"] };
            var session = new MonitorSession(source: api);
            session.SetLive(true);
            await Settled(session);
            Check(session.Coverage.Current.Personal.Macs == 2, "Start with one watched and one background Mac");

            api.CliJobError = (project,
                $"Get https://api.github.com/repos/fixture-owner/{project}/actions/runs/12401567/attempts/1/jobs: connection reset");
            await Read();
            Check(session.Sample.Current.Owner == Other.Login && session.Jobs.Items.Count == 2 &&
                session.Projects.Items.Any(p => p.Name == project && p.Stale && p.Error == "GitHub unavailable") &&
                session.Coverage.Current.Personal is { Checked: 4, Total: 5, Macs: 1 },
                $"Digits in a run ID must leave only repository {project} stale, got {session.Connection.Current.Issue}");

            api.CliJobError = (project, "gh: Bad credentials (HTTP 401)");
            await Read();
            Check(session.Connection.Current.Issue == FeedException.SignInMessage && session.Sample.Current.Owner == "" &&
                session.Projects.Items.Count == 0 && session.Jobs.Items.Count == 0,
                $"An HTTP 401 on {project} must clear the active profile");

            async Task Read()
            {
                if (project == "a") session.Refresh(true);
                else session.ScanOwners();
                await Settled(session);
            }
        }

        foreach (var (error, expected) in new[] {
            ("Get https://api.github.com/repos/example/401/actions/runs/429: EOF", "GitHub unavailable"),
            ("dial tcp 192.0.2.1:40304: timeout", "GitHub unavailable"),
            ("Get https://api.github.com/repos/example/tool/actions/runs/404/jobs: EOF", "GitHub unavailable"),
            ("HTTP 4010", "GitHub unavailable"),
            ("To get started with GitHub CLI, please run: gh auth login", FeedException.SignInMessage),
            ("HTTP 401: Bad credentials", FeedException.SignInMessage),
            ("gh: Not Found (HTTP 404) for run 12401567", "Access unavailable"),
            ("gh: Forbidden (HTTP 403)", "Access unavailable"),
            ("gh: API rate limit exceeded (HTTP 403)", "Rate limited"),
            ("gh: Too Many Requests (HTTP 429)", "Rate limited")
        })
        {
            Check(GitHubCli.ClassifyError(error).Message == expected, $"Expected {expected} for {error}");
            Check(GitHubCli.ClassifyError(error).NotFound == error.Contains("(HTTP 404)"), $"Only a missing page counts as deleted, not {error}");
        }
        Console.WriteLine("PASS CLI status markers, login prompts and transport failures in both polling paths");
    }

    private static async Task BatchSwitch()
    {
        foreach (var path in new[] { "oahu", "background" })
        {
            var api = new Api { SwitchOnLimitedProject = path };
            var session = new MonitorSession(source: api);
            session.SetLive(true);
            await Settled(session);
            if (path == "oahu")
            {
                Check(session.Connection.Current.Issue.Contains("account changed"), "Reject the switched watched batch");
                session.Refresh(true);
                await Settled(session);
            }
            Check(session.Sample.Current.Owner == Other.Login && session.Connection.Current.Updated > 0,
                $"Second account connected after switching during {path}");
            int before = api.Inventories;
            api.Account = Original;
            session.Refresh(true);
            await Settled(session);
            Check(session.Sample.Current.Owner == Original.Login && session.Connection.Current.Issue == "" &&
                session.Connection.Current.Updated > 0 && session.Health.Current.RateLimitedUntil == 0 &&
                session.Coverage.Current.BlockedUntil == 0 && api.Inventories > before,
                $"Discard the switched {path} batch’s cooldown before returning to the original account");
        }
        Console.WriteLine("PASS discarded watched and discovery batches cannot charge the previous account");
    }

    private static async Task BatchTimeout()
    {
        foreach (bool watched in new[] { false, true })
        {
            var api = new Api();
            var session = new MonitorSession(source: api);
            session.SetLive(true);
            await Settled(session);
            api.TimeoutAfterLimit = true;
            api.LimitOahu = watched;
            api.LimitBatch = !watched;
            if (watched) session.Refresh(true);
            else session.ScanOwners();
            await Settled(session);
            Check(session.Connection.Current.Issue == "GitHub timed out" &&
                session.Sample.Current.Owner == Original.Login && !session.Connection.Current.PersonalAvailable,
                "A timed-out recheck retains only stale data for the same profile");

            api.LimitOahu = api.LimitBatch = false;
            int calls = api.Calls;
            int minimum = session.Sample.Current.Second + 270;
            if (watched)
            {
                int until = session.Health.Current.RateLimitedUntil;
                Check(until > minimum && session.Connection.Current.NextRetry >= until,
                    "A watched rate limit survives the identity timeout");
                session.Refresh(true);
                await Settled(session);
                Check(api.Calls == calls + 1 && session.Health.Current.RateLimitedUntil == until,
                    "Manual refresh can only check identity while watched reads are paused");
            }
            else
            {
                int until = session.Coverage.Current.BlockedUntil;
                Check(until > minimum && session.Health.Current.RateLimitedUntil == 0,
                    "A discovery rate limit survives the identity timeout without pausing watched reads");
                session.Refresh(true);
                await Settled(session);
                Check(session.Connection.Current.PersonalAvailable && api.Calls > calls + 1,
                    "Watched reads recover independently");
                int inventories = api.Inventories;
                session.ScanOwners();
                await Settled(session);
                Check(api.Inventories == inventories && session.Coverage.Current.BlockedUntil == until,
                    "Check now cannot bypass the retained discovery pause");
            }
        }
        Console.WriteLine("PASS watched and discovery rate limits survive temporary identity failures");
    }

    private static async Task FailedDiscoveryReads()
    {
        foreach (string endpoint in new[] { "user/repos", "rate_limit", "users/" })
        foreach (string outcome in new[] { "switch", "timeout", "same" })
        {
            var api = new Api();
            var profiles = ProfileStore.InMemory();
            profiles.Save(profiles.Load(Original)! with { Limits = new(IncludePublic: true) });
            var history = new History();
            var session = new MonitorSession(profiles, key => key == Original.Login ? history : new History(), source: api);
            session.SetLive(true);
            await Settled(session);
            await session.PendingHistory;
            int writes = history.Writes;
            api.FailedRead = (endpoint, outcome);
            session.ScanOwners();
            await Settled(session);
            await session.PendingHistory;
            Check(api.FailedRead == null, $"Reached the requested {endpoint} failure");
            if (outcome == "switch")
            {
                Check(session.Sample.Current.Owner == Other.Login && history.Writes == writes,
                    $"Discard the previous profile’s scan on a switch during failed {endpoint}");
                api.Account = Original;
                session.Refresh(true);
                await Settled(session);
                int before = api.Inventories;
                session.ScanOwners();
                await Settled(session);
                Check(session.Sample.Current.Owner == Original.Login && session.Coverage.Current.BlockedUntil == 0 &&
                    api.Inventories > before, $"No inherited pause on return after failed {endpoint}");
            }
            else
            {
                Check(session.Sample.Current.Owner == Original.Login &&
                    session.Coverage.Current.BlockedUntil > session.Sample.Current.Second + 270 &&
                    session.Health.Current.RateLimitedUntil == 0, $"Keep only the discovery pause for {endpoint} ({outcome})");
                if (outcome == "timeout")
                    Check(session.Connection.Current.Issue == "GitHub timed out" && history.Writes == writes,
                        $"Do not write unverified {endpoint} history");
                else
                    Check(session.Connection.Current.Issue == "" && history.Writes == writes + 1,
                        $"Verified {endpoint} failure records the coverage gap");
            }
        }

        var seed = new Api { Account = Other, FailedRead = ("user/repos", "switch") };
        var firstLaunch = new MonitorSession(source: seed);
        firstLaunch.SetLive(true);
        await Settled(firstLaunch);
        Check(firstLaunch.Connection.Current.Issue.Contains("account changed"), "Reject a switched initial inventory");
        seed.Account = Other;
        firstLaunch.Refresh(true);
        await Settled(firstLaunch);
        Check(firstLaunch.Sample.Current.Owner == Other.Login && firstLaunch.Connection.Current.Updated > 0,
            "A failed first inventory must not pause the previous login");
        Console.WriteLine("PASS failed inventory and budget reads verify identity, cooldowns and history");
    }

    private static async Task FirstInventoryCooldown()
    {
        foreach (string outcome in new[] { "same", "timeout" })
        {
            var api = new Api { Account = Other, FailedRead = ("user/repos", outcome) };
            var profiles = ProfileStore.InMemory();
            var session = new MonitorSession(profiles, source: api);
            session.SetLive(true);
            await Settled(session);
            Check(api.FailedRead == null && api.IdentityFailure == null && profiles.Load(Other) == null,
                "Do not seed a profile from the failed inventory");
            string issue = outcome == "timeout" ? "GitHub timed out" : "Rate limited";
            int until = session.Connection.Current.NextRetry;
            int delay = until - session.Sample.Current.Second;
            Check(session.Connection.Current.Issue == issue && Math.Abs(delay - 300) <= 1,
                $"Expected a five-minute first inventory pause ({outcome}), got {delay}s");
            api.IdentityFailure = "GitHub unavailable";
            session.Refresh(true);
            await Settled(session);
            Check(session.Connection.Current.Issue == "GitHub unavailable" &&
                session.Connection.Current.NextRetry == until && session.Health.Current.RateLimitedUntil == until,
                "A second identity failure cannot shorten the inventory pause");
            int before = api.Calls;
            session.Refresh();
            await Settled(session);
            Check(api.Calls == before, "Automatic refresh respects the first inventory pause");
            session.Refresh(true);
            await Settled(session);
            Check(api.Calls == before + 1 && session.Health.Current.RateLimitedUntil == until &&
                session.Connection.Current.NextRetry == until && session.Projects.Items.Count == 0 &&
                profiles.Load(Other) == null, "Manual refresh checks only identity during the first inventory pause");
        }

        var cancelled = new Api { Account = Other, FailedRead = ("user/repos", "timeout") };
        var firstLaunch = new MonitorSession(source: cancelled);
        cancelled.BeforeIdentityFailure = () => firstLaunch.SetLive(false);
        firstLaunch.SetLive(true);
        await Settled(firstLaunch);
        Check(!firstLaunch.Connection.Current.Live, "Cancelled during the identity recheck");
        firstLaunch.SetLive(true);
        await Settled(firstLaunch);
        Check(firstLaunch.Sample.Current.Owner == Other.Login && firstLaunch.Connection.Current.Updated > 0,
            "A cancelled activation must not pause the next login");
        Console.WriteLine("PASS first inventory cooldown survives a verification timeout but not cancellation");
    }

    private static async Task BudgetSwitch()
    {
        // Nine background repositories force a second budget check between batches.
        foreach (int switchAt in new[] { 1, 2 })
        {
            var api = new Api { SwitchAtBudget = switchAt };
            var session = new MonitorSession(source: api);
            session.SetLive(true);
            await Settled(session);
            Check(session.Sample.Current.Owner == Other.Login && session.Coverage.Current.Remaining == 50 &&
                session.Coverage.Current.BlockedUntil > session.Sample.Current.Second + 1700,
                $"Switch during budget check {switchAt} assigns the low budget only to its verified account");
            api.Account = Original;
            session.Refresh(true);
            await Settled(session);
            Check(session.Sample.Current.Owner == Original.Login && session.Coverage.Current.BlockedUntil == 0 &&
                session.Coverage.Current.Remaining == 4000 && session.Coverage.Current.Personal.Checked == 12,
                "The original account returns without inheriting another account’s discovery pause");
        }
        Console.WriteLine("PASS identity checks before caching initial and mid-scan budgets");
    }

    private static async Task ActivationBackoff()
    {
        var api = new Api { Account = Other, Repositories = [] };
        var session = new MonitorSession(source: api);
        session.SetLive(true);
        await CheckDelay(30);
        session.Refresh(true);
        await CheckDelay(60);
        session.Refresh(true);
        await CheckDelay(120);
        api.Account = new(501, "second-empty-account");
        session.Refresh(true);
        await CheckDelay(30);
        api.Repositories = ["ready"];
        session.Refresh(true);
        await Settled(session);
        Check(session.Connection.Current is { Issue: "", NextRetry: 0, PersonalAvailable: true },
            "Successful activation clears backoff");
        Console.WriteLine("PASS increasing activation delays and reset on account change or recovery");

        async Task CheckDelay(int expected)
        {
            await Settled(session);
            int delay = session.Connection.Current.NextRetry - session.Sample.Current.Second;
            Check(session.Connection.Current.Issue.Contains("No owned repositories") &&
                Math.Abs(delay - expected) <= 1, $"Expected {expected}s after empty inventory, got {delay}s");
        }
    }

    private static async Task DiscoveryFailures()
    {
        var profiles = ProfileStore.InMemory();
        profiles.Save(profiles.Load(Original)! with { Limits = new(IncludePublic: true) });
        foreach (var endpoint in new[] { "rate_limit", "user/repos", "users/", "after inventory", "repos/" })
        {
            var history = new History();
            var api = new Api();
            var monitor = new MonitorSession(profiles, _ => history, source: api);
            monitor.SetLive(true);
            await Settled(monitor);
            await monitor.PendingHistory;
            Check(monitor.Connection.Current.Updated > 0 && history.Writes > 0, "Start with a verified snapshot");
            int writes = history.Writes;
            api.SignOutAt = endpoint;
            if (endpoint == "repos/") monitor.Refresh(true);
            else monitor.ScanOwners();
            await Settled(monitor);
            await monitor.PendingHistory;
            Check(monitor.Connection.Current.Issue.Contains("gh auth login") && monitor.Projects.Items.Count == 0 &&
                !monitor.Connection.Current.PersonalAvailable && monitor.Report.Current.AsOf == 0 &&
                monitor.Report.Current.Filter.Owner == "" && history.Writes == writes,
                $"Sign-out at {endpoint} clears the profile and suppresses the scan’s final write");
        }

        foreach (bool limitedUser in new[] { false, true })
        {
            var api = new Api { LimitBatch = true, LimitUserAfterBatch = limitedUser };
            var session = new MonitorSession(profiles, source: api);
            session.SetLive(true);
            await Settled(session);
            int until = session.Coverage.Current.BlockedUntil;
            Check(until > DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 270 && api.Inventories == 1 &&
                api.ContributorInventories == 0 && !session.Coverage.Current.Scanning,
                "A limited batch stops discovery before the next owner");
            if (limitedUser)
            {
                Check(session.Connection.Current.Issue == "Rate limited" && session.Health.Current.RateLimitedUntil == 0 &&
                    session.Projects.Items.Any(p => p.Watched && p.Stale),
                    "Limited verification preserves stale rows and only the discovery batch’s pause");
                continue;
            }

            api.LimitBatch = false;
            session.ToggleProject("oahu");
            await Settled(session);
            session.ScanOwners();
            Check(session.Coverage.Current.BlockedUntil == until && session.Coverage.Current.Remaining == 4000 &&
                api.Inventories == 1 && session.Projects.Items.Count(p => p.Watched) == 3,
                "A watchlist change cannot bypass the same account’s scan cooldown");
            api.Account = Other;
            session.Refresh(true);
            await Settled(session);
            Check(session.Coverage.Current.BlockedUntil == 0 && session.Sample.Current.Owner == Other.Login &&
                api.Inventories > 1, "A different account gets its own budget");
            int inventories = api.Inventories;
            api.Account = Original;
            session.Refresh(true);
            await Settled(session);
            session.ScanOwners();
            Check(session.Coverage.Current.BlockedUntil == until && api.Inventories == inventories,
                "Returning to a limited account restores its discovery pause");
        }
        Console.WriteLine("PASS discovery sign-out, batch and identity rate limits, watchlist cooldown and account budget");
    }

    private static async Task DiscoveryLoginRateLimit()
    {
        var api = new Api();
        var session = new MonitorSession(source: api);
        session.SetLive(true);
        await Settled(session);
        api.Account = Other;
        api.IdentityFailure = "Rate limited";
        int calls = api.Calls;
        session.ScanOwners();
        await Settled(session);
        Check(api.Calls == calls + 2 && session.Connection.Current.Issue == "Rate limited" &&
            session.Connection.Current.NextRetry > session.Sample.Current.Second + 270,
            "The budget read succeeded but its identity recheck was limited");
        int retry = session.Connection.Current.NextRetry;
        api.IdentityFailure = "GitHub timed out";
        session.Refresh(true);
        await Settled(session);
        Check(session.Connection.Current.Issue == "GitHub timed out" && session.Connection.Current.NextRetry == retry &&
            session.Health.Current.RateLimitedUntil == 0 && session.Coverage.Current.BlockedUntil == 0,
            "An unknown login keeps its retry time without charging watched or discovery reads");
        api.Account = Original;
        calls = api.Calls;
        session.ToggleProject("Plugin.Firebase");
        await Settled(session);
        Check(api.Calls == calls && session.Connection.Current.NextRetry == retry &&
            session.Projects.Items.Count(p => p.Watched) == 3,
            $"Watchlist edits must respect the login pause, made {api.Calls - calls} calls");
        session.Refresh(true);
        await Settled(session);
        int inventories = api.Inventories;
        session.ScanOwners();
        await Settled(session);
        Check(session.Connection.Current.Updated > 0 && api.Inventories > inventories,
            "The verified account can poll and scan again");
        Console.WriteLine("PASS a limited identity recheck leaves both account budgets intact");
    }

    private static async Task LoginRateLimit()
    {
        foreach (bool paused in new[] { false, true })
        {
            var api = new Api { LimitOahu = paused };
            var session = new MonitorSession(source: api);
            session.SetLive(true);
            await Settled(session);
            int until = session.Health.Current.RateLimitedUntil;
            Check(session.Connection.Current.Updated > 0 && (until > 0) == paused,
                "Start with the expected account budget");

            api.LimitOahu = false;
            api.Account = Other;
            api.IdentityFailure = "Rate limited";
            int calls = api.Calls;
            session.Refresh(true);
            await Settled(session);
            int retry = session.Connection.Current.NextRetry;
            Check(api.Calls == calls + 1 && session.Connection.Current.Issue == "Rate limited" &&
                retry > session.Sample.Current.Second + 270 && !session.Connection.Current.PersonalAvailable,
                "An unknown login delays automatic refresh and leaves only stale data");
            session.Refresh();
            await Settled(session);
            Check(api.Calls == calls + 1, "Automatic refresh respects the login retry time");

            api.Account = Original;
            calls = api.Calls;
            session.Suspend();
            session.Resume();
            await Settled(session);
            Check(api.Calls == calls && session.Connection.Current.NextRetry == retry &&
                session.Connection.Current is { Issue: "Rate limited", Refreshing: false, PersonalAvailable: false } &&
                session.Projects.Items.Any(p => p.Watched && p.Stale),
                $"Wake must retain the login pause and stale rows, made {api.Calls - calls} calls");
            session.Refresh(true);
            await Settled(session);
            int reads = api.Calls - calls;
            if (paused)
                Check(reads == 1 && session.Connection.Current.NextRetry == until,
                    "Rechecking a paused login restores its verified deadline");
            else
                Check(reads > 1 && session.Connection.Current is { Updated: > 0, NextRetry: 0, Issue: "" },
                    $"A healthy login should resume repository reads immediately, call count was {reads}");
            Check(session.Sample.Current.Owner == Original.Login && session.Health.Current.RateLimitedUntil == until,
                "An unverified login cannot change the previous account’s cooldown");
        }
        Console.WriteLine("PASS login pauses survive wake and manual refresh respects the verified account budget");
    }

    private static async Task WatchedCooldown()
    {
        var api = new Api();
        var session = new MonitorSession(source: api);
        session.SetLive(true);
        await Settled(session);
        api.LimitOahu = true;
        session.Refresh(true);
        await Settled(session);
        var until = session.Health.Current.RateLimitedUntil;
        Check(until > DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 270, "Watched pause starts");
        int calls = api.Calls;
        session.Navigate("Plugin.Firebase");
        var lastRoute = session.Destination.Current;
        session.ToggleProject("Plugin.Firebase");
        await Settled(session);
        Check(session.Sample.Current.Owner == Original.Login && session.Projects.Items.Count(p => p.Watched) == 3 &&
            session.Projects.Items.Any(p => p.Observed > 0) && session.Connection.Current.Issue.Contains("Rate limited") &&
            api.Calls == calls, "Edit a limited watchlist in place without reading GitHub");
        Check(session.Destination.Current == lastRoute, "Edits must not replay a stale popover route over the sidebar");
        session.Refresh();
        Check(api.Calls == calls, "Automatic refresh obeys the watched pause");
        session.Refresh(true);
        await Settled(session);
        Check(api.Calls == calls + 1 && session.Health.Current.RateLimitedUntil == until,
            "Manual refresh checks only identity when the same account is paused");

        api.LimitOahu = false;
        api.Account = Other;
        session.Refresh(true);
        await Settled(session);
        Check(session.Sample.Current.Owner == Other.Login && session.Connection.Current.Updated > 0 &&
            session.Health.Current.RateLimitedUntil == 0, "An account switch bypasses only the previous account’s pause");
        api.Account = Original;
        calls = api.Calls;
        session.Refresh(true);
        await Settled(session);
        Check(session.Health.Current.RateLimitedUntil == until && session.Connection.Current.NextRetry >= until &&
            session.Sample.Current.Owner == Original.Login && session.Projects.Items.Count(p => p.Watched) == 3 &&
            session.Connection.Current.Issue.Contains("Rate limited") && api.Calls == calls + 1,
            "Returning to the paused account loads its settings without polling repositories");
        Console.WriteLine("PASS watchlist edits and identity-only refresh during per-account cooldowns");
    }

    private static async Task DiscoverySchedule()
    {
        var api = new Api { TimeoutAfterInventory = true };
        var session = new MonitorSession(source: api);
        session.SetLive(true);
        await Settled(session);
        Check(session.Connection.Current.Issue == "GitHub timed out" && api.Inventories == 1,
            "Identity timed out after discovery");
        session.Refresh(true);
        await Settled(session);
        Check(session.Connection.Current.Issue == "" && api.Inventories == 1,
            "Watched recovery does not immediately repeat a failed owner scan");

        api = new Api { LimitOahu = true, TimeoutAfterInventory = true };
        session = new MonitorSession(source: api);
        session.SetLive(true);
        await Settled(session);
        Check(session.Connection.Current.Issue == "GitHub timed out" &&
            session.Health.Current.RateLimitedUntil > DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 270 &&
            session.Connection.Current.NextRetry >= session.Health.Current.RateLimitedUntil,
            "Scan timeout cannot shorten a watched rate limit");
        Console.WriteLine("PASS scan backoff and overlapping watched rate limits");
    }

    private static async Task PendingClear()
    {
        var api = new Api();
        var history = new History { HasSample = true };
        var session = new MonitorSession(historyFor: _ => history, source: api);
        session.SetLive(true);
        await Settled(session);
        await session.PendingHistory;
        await WaitForSamples(1);
        history.Gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            session.ClearHistory();
            await history.ClearStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
            api.IdentityFailure = "Rate limited";
            session.Refresh(true);
            await Settled(session);
            Check(session.Sample.Current.Owner == Original.Login && session.Connection.Current.Issue == "Rate limited",
                "A temporary identity failure keeps the current account");
        }
        finally { history.Gate.SetResult(); }
        await session.PendingHistory;
        await WaitForSamples(0);
        Check(history.Clears == 1, "The held clear ran once");
        Console.WriteLine("PASS pending clear report survives a temporary identity failure");

        async Task WaitForSamples(int expected)
        {
            for (int i = 0; i < 200; i++)
            {
                var report = session.Report.Current;
                if (report.AsOf > 0 && report.Filter.Owner == Original.Login && report.Samples == expected) return;
                await Task.Delay(10);
            }
            throw new TimeoutException($"Expected {expected} samples in the active report");
        }
    }

    private sealed class History : IUsageStore
    {
        public TaskCompletionSource? Gate;
        public int Clears, Writes;
        public readonly List<HistoryBatch> Batches = [];
        public bool HasSample;
        public readonly TaskCompletionSource ClearStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly HashSet<string> Owners = [];
        public void Append(HistoryBatch batch)
        {
            Batches.Add(batch);
            Writes++;
            Owners.UnionWith(batch.Owners.Select(o => o.Owner));
        }
        public SavedActivity Load(int now) => SavedActivity.Empty;
        public void Mark(Alert alert) { }
        public void Save(Baseline[] baselines) { }
        public void Save(Baseline baseline) { }
        public void Clear(int at)
        {
            Clears++;
            HasSample = false;
            ClearStarted.TrySetResult();
        }
        public HistoryData Read(string owner, bool mac, int from, int to)
        {
            Gate?.Task.Wait(TimeSpan.FromSeconds(10));
            return new(HasSample ? [new(to, "one", true, 1, 0, 5)] : [], []);
        }
    }

    private sealed class Api : IGitHubApi
    {
        public GitHubAccount Account = Original;
        public string[] Repositories = ["e", "a", "b", "c", "d"];
        public string[] Running = [], PublicRepositories = [];
        public string Actor = Original.Login;
        public string? LimitedProject;
        public (string Project, string Error)? CliJobError;
        public bool SwitchDuringRead, SwitchDuringDiscovery, SignedOut;
        public int Calls, Inventories, ContributorInventories, SwitchAtBudget;
        public (string Endpoint, string Outcome)? FailedRead;
        public Action? BeforeIdentityFailure;
        private int budgetChecks;
        public bool LimitBatch, LimitUserAfterBatch, LimitOahu, TimeoutAfterInventory, TimeoutAfterLimit;
        public string? SignOutAt, IdentityFailure, SwitchOnLimitedProject;
        private bool limited;

        public Task<JsonElement> GetAsync(string path, CancellationToken token)
        {
            Interlocked.Increment(ref Calls);
            token.ThrowIfCancellationRequested();
            static Task<JsonElement> Json(object value) => Task.FromResult(JsonSerializer.SerializeToElement(value));
            if (path == "user" && IdentityFailure is string issue)
            {
                IdentityFailure = null;
                BeforeIdentityFailure?.Invoke();
                throw new FeedException(issue);
            }
            if (SwitchOnLimitedProject is string project && path.Contains($"/{project}/actions/"))
            {
                SwitchOnLimitedProject = null;
                Account = Other;
                throw new FeedException("Rate limited");
            }
            if (SignedOut || (SignOutAt != null && path.StartsWith(SignOutAt)))
                throw new FeedException("Sign in with gh auth login");
            if (path == "user" && limited && LimitUserAfterBatch) throw new FeedException("Rate limited");
            if (path == "user") return Json(new { login = Account.Login, id = Account.Id });
            if (FailedRead is { } failure && path.StartsWith(failure.Endpoint, StringComparison.Ordinal))
            {
                FailedRead = null;
                if (failure.Outcome == "switch") Account = Account == Original ? Other : Original;
                if (failure.Outcome == "timeout") IdentityFailure = "GitHub timed out";
                throw new FeedException("Rate limited");
            }
            if (path == "rate_limit")
            {
                if (++budgetChecks == SwitchAtBudget) Account = Other;
                bool low = SwitchAtBudget != 0 && Account == Other;
                int reset = low ? checked((int)DateTimeOffset.UtcNow.ToUnixTimeSeconds()) + 1800 : 0;
                return Json(new { resources = new { core = new { remaining = low ? 50 : 4000, limit = 5000, reset } } });
            }
            if (path.StartsWith("users/"))
            {
                ContributorInventories++;
                string owner = path.Split('/')[1];
                return Json(PublicRepositories.Select(name => new { name, owner = new { login = owner }, @private = false }));
            }
            if (path.StartsWith("user/repos"))
            {
                Inventories++;
                if (SwitchOnLimitedProject == "background" && Account == Original)
                    return Json(new[] { new { name = "background", owner = new { login = Original.Login } } });
                if (SwitchAtBudget != 0 && Account == Original)
                    return Json(Enumerable.Range(1, 9).Select(i =>
                        new { name = $"background-{i}", owner = new { login = Original.Login } }));
                if (SignOutAt == "after inventory") SignedOut = true;
                if (TimeoutAfterInventory) IdentityFailure = "GitHub timed out";
                if (LimitBatch) return Json(new[] { new { name = "limited", owner = new { login = Account.Login } } });
            }
            if (path.Contains("/limited/actions/") || (LimitOahu && path.Contains("/oahu/actions/")) ||
                (LimitedProject != null && path.Contains($"/{LimitedProject}/actions/")))
            {
                if (TimeoutAfterLimit) IdentityFailure = "GitHub timed out";
                limited = true;
                throw new FeedException("Rate limited");
            }
            if (path.StartsWith("user/repos") && SwitchDuringDiscovery)
            {
                SwitchDuringDiscovery = false;
                Account = Original;
                return Json(new[] { new { name = "late", owner = new { login = Other.Login } } });
            }
            if (path.StartsWith("user/repos") && Account != Original)
                return Json(Repositories.Select(name => new { name, owner = new { login = Account.Login } }));
            if (path.StartsWith("user")) return Json(Array.Empty<object>());
            if (SwitchDuringRead)
            {
                SwitchDuringRead = false;
                Account = Other;
            }
            if (Running.Any(name => path.Contains($"/{name}/actions/", StringComparison.OrdinalIgnoreCase)))
            {
                if (path.Contains("/jobs?") && CliJobError is { } failureForJob &&
                    path.Contains($"/{failureForJob.Project}/actions/"))
                    throw GitHubCli.ClassifyError(failureForJob.Error);
                if (path.Contains("/jobs?"))
                    return Json(new { total_count = 1, jobs = new[] {
                        new { id = 8, status = "in_progress", labels = new[] { "macos-latest" } } } });
                if (path.Contains("status=in_progress"))
                    return Json(new { total_count = 1, workflow_runs = new[] {
                        new { id = 7, run_attempt = 1, run_number = 6, status = "in_progress", @event = "push",
                            head_branch = "main", head_sha = "abc", display_title = "Fixture change",
                            actor = new { login = Actor } } } });
            }
            return Json(new { total_count = 0, workflow_runs = Array.Empty<object>() });
        }
    }
}
