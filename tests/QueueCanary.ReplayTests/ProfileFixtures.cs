using System.Text.Json;
using QueueCanary.App;
using QueueCanary.Core;
using QueueCanary.GitHub;

internal static class ProfileFixtures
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
        await DiscoveryFailures();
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

    private static async Task DiscoveryFailures()
    {
        var api = new Api();
        var profiles = ProfileStore.InMemory();
        profiles.Save(profiles.Load(Original)! with { Limits = new(IncludePublic: true) });
        var history = new History();
        var session = new MonitorSession(profiles, _ => history, source: api);
        session.SetLive(true);
        await Settled(session);
        await session.PendingHistory;
        Check(session.Connection.Current.Updated > 0 && history.Writes > 0, "Start with a verified snapshot");
        int writes = history.Writes;
        api.SignOutAfterInventory = true;
        session.ScanOwners();
        await Settled(session);
        await session.PendingHistory;
        Check(session.Connection.Current.Issue.Contains("gh auth login") && session.Projects.Items.Count == 0 &&
            session.Report.Current.AsOf == 0 && session.Report.Current.Filter.Owner == "" && history.Writes == writes,
            "Signing out during discovery clears the profile and suppresses the scan’s final write");

        foreach (bool limitedUser in new[] { false, true })
        {
            api = new Api { LimitBatch = true, LimitUserAfterBatch = limitedUser };
            session = new MonitorSession(profiles, source: api);
            session.SetLive(true);
            await Settled(session);
            int until = session.Coverage.Current.BlockedUntil;
            Check(until > DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 270 && api.Inventories == 1 &&
                api.ContributorInventories == 0 && !session.Coverage.Current.Scanning,
                "A limited batch stops discovery before the next owner");
            if (limitedUser)
            {
                Check(session.Connection.Current.Issue == "Rate limited" &&
                    session.Projects.Items.Any(p => p.Watched && p.Stale), "Limited verification preserves stale rows");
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
        }
        Console.WriteLine("PASS discovery sign-out, batch and identity rate limits, watchlist cooldown and account budget");
    }

    private sealed class History : IUsageStore
    {
        public TaskCompletionSource? Gate;
        public int Clears, Writes;
        public readonly HashSet<string> Owners = [];
        public void Append(HistoryBatch batch)
        {
            Writes++;
            Owners.UnionWith(batch.Owners.Select(o => o.Owner));
        }
        public void Clear() => Clears++;
        public HistoryData Read(string owner, bool mac, int from, int to)
        {
            Gate?.Task.Wait(TimeSpan.FromSeconds(10));
            return new([], []);
        }
    }

    private sealed class Api : IGitHubApi
    {
        public GitHubAccount Account = Original;
        public string[] Repositories = ["e", "a", "b", "c", "d"];
        public bool SwitchDuringRead, SwitchDuringDiscovery, SignedOut;
        public int Calls, Inventories, ContributorInventories;
        public bool SignOutAfterInventory, LimitBatch, LimitUserAfterBatch;
        private bool limited;

        public Task<JsonElement> GetAsync(string path, CancellationToken token)
        {
            Interlocked.Increment(ref Calls);
            token.ThrowIfCancellationRequested();
            static Task<JsonElement> Json(object value) => Task.FromResult(JsonSerializer.SerializeToElement(value));
            if (SignedOut) throw new FeedException("Sign in with gh auth login");
            if (path == "user" && limited && LimitUserAfterBatch) throw new FeedException("Rate limited");
            if (path == "user") return Json(new { login = Account.Login, id = Account.Id });
            if (path == "rate_limit")
                return Json(new { resources = new { core = new { remaining = 4000, limit = 5000, reset = 0 } } });
            if (path.StartsWith("users/")) ContributorInventories++;
            if (path.StartsWith("user/repos"))
            {
                Inventories++;
                if (SignOutAfterInventory) SignedOut = true;
                if (LimitBatch) return Json(new[] { new { name = "limited", owner = new { login = Account.Login } } });
            }
            if (path.Contains("/limited/actions/"))
            {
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
            return Json(new { total_count = 0, workflow_runs = Array.Empty<object>() });
        }
    }
}
