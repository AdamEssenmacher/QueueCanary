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

        async Task Settled()
        {
            for (int i = 0; i < 500; i++)
            {
                await Task.Delay(10);
                if (!session.Connection.Current.Refreshing && !session.Coverage.Current.Scanning) return;
            }
            throw new TimeoutException("Profile did not settle");
        }

        Check(api.Calls == 0 && session.Projects.Items.Count(p => p.Watched) == 4, "Offline start");
        session.SetLive(true);
        await Settled();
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
            await Settled();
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
        await Settled();
        api.Account = Original;
        session.Refresh(true);
        await Settled();
        Check(session.Sample.Current.MacLimit == 9 && session.Coverage.Current.IncludePublic &&
            session.Projects.Items.Count(p => p.Watched) == 2, "Restore original profile on return");

        api.SwitchDuringRead = true;
        session.Refresh(true);
        await Settled();
        Check(session.Connection.Current.Issue.Contains("account changed") && session.Projects.Items.Count == 0 &&
            session.Jobs.Items.Count == 0 && session.Report.Current.Filter.Owner == "", "Discard mid-fetch account change");
        api.Repositories = ["0", "a", "b", "c", "d"];
        session.Refresh(true);
        await Settled();
        Check(session.Sample.Current.MacLimit == 2 &&
            session.Projects.Items.Where(p => p.Watched).Select(p => p.Key).Order().SequenceEqual(["a", "c", "d"]),
            "A new repository cannot silently change an existing watchlist");
        api.SwitchDuringDiscovery = true;
        session.ScanOwners();
        await Settled();
        Check(session.Sample.Current.Owner == Original.Login && session.Sample.Current.MacLimit == 9 &&
            session.Projects.Items.All(p => p.Owner != Other.Login), "Discard discovery on account switch");
        api.Account = new(500, "empty");
        api.Repositories = [];
        session.Refresh(true);
        await Settled();
        Check(session.Connection.Current.Issue.Contains("No owned repositories") && session.Projects.Items.Count == 0,
            "Empty inventory never falls back to replay");
        api.SignedOut = true;
        session.Refresh(true);
        await Settled();
        Check(session.Connection.Current.Issue.Contains("gh auth login") && session.Sample.Current.Owner == "",
            "Signed-out state is actionable");
        session.SetLive(false);
        var calls = api.Calls;
        session.Pulse();
        Check(api.Calls == calls && session.Projects.Items.Count(p => p.Watched) == 4 &&
            session.Jobs.Items.All(j => j.Url == ""), "Return to the offline demo");
        await session.PendingHistory;
        Console.WriteLine("PASS profile migration, account switching, delayed history, stable selection and empty inventory");
    }

    private sealed class History : IUsageStore
    {
        public TaskCompletionSource? Gate;
        public int Clears;
        public readonly HashSet<string> Owners = [];
        public void Append(HistoryBatch batch) => Owners.UnionWith(batch.Owners.Select(o => o.Owner));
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
        public int Calls;

        public Task<JsonElement> GetAsync(string path, CancellationToken token)
        {
            Interlocked.Increment(ref Calls);
            token.ThrowIfCancellationRequested();
            static Task<JsonElement> Json(object value) => Task.FromResult(JsonSerializer.SerializeToElement(value));
            if (SignedOut) throw new FeedException("Sign in with gh auth login");
            if (path == "user") return Json(new { login = Account.Login, id = Account.Id });
            if (path == "rate_limit")
                return Json(new { resources = new { core = new { remaining = 4000, limit = 5000, reset = 0 } } });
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
