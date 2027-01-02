using System.Net;
using System.Text.Json;
using QueueCanary.App;
using QueueCanary.Core;
using QueueCanary.GitHub;

internal static partial class ProfileFixtures
{
    /// Answers as GitHub would, and keeps what was asked.
    private sealed class Wire(Func<HttpRequestMessage, HttpResponseMessage> answer) : HttpMessageHandler
    {
        public readonly List<HttpRequestMessage> Asked = [];
        public TaskCompletionSource? Hold;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            lock (Asked) Asked.Add(request);
            if (Hold is { } held) await held.Task.WaitAsync(token);
            return answer(request);
        }
    }

    private static HttpResponseMessage Reply(HttpStatusCode status, string body = "{}", string tag = "", params (string Name, string Value)[] headers)
    {
        var response = new HttpResponseMessage(status) { Content = new StringContent(body) };
        if (tag.Length > 0) response.Headers.TryAddWithoutValidation("ETag", tag);
        foreach (var (name, value) in headers) response.Headers.TryAddWithoutValidation(name, value);
        return response;
    }

    // Phones and browsers have no GitHub CLI, so the app reads GitHub itself with a token it holds.
    private static async Task GitHubOverHttp()
    {
        static string? Header(HttpRequestMessage r, string name) => r.Headers.TryGetValues(name, out var v) ? string.Join(",", v) : null;
        static async Task<FeedException?> Fails(Task<JsonElement> read)
        {
            try { await read; return null; }
            catch (FeedException e) { return e; }
        }

        string? token = "first";
        string tag = "\"v1\"", body = """{"login":"adam"}""";
        var status = HttpStatusCode.OK;
        var wire = new Wire(r => Header(r, "If-None-Match") == tag ? Reply(HttpStatusCode.NotModified) : Reply(status, body, tag));
        var api = new GitHubHttp(new HttpClient(wire), () => token, TimeSpan.FromMilliseconds(150));

        var user = await api.GetAsync("/user", default);
        var sent = wire.Asked.Single();
        Check(user.GetProperty("login").GetString() == "adam" && sent.Method == HttpMethod.Get &&
            sent.RequestUri!.AbsoluteUri == "https://api.github.com/user" && sent.Headers.Authorization is { Scheme: "Bearer", Parameter: "first" } &&
            Header(sent, "Accept") == "application/vnd.github+json" && Header(sent, "X-GitHub-Api-Version") == "2022-11-28" &&
            Header(sent, "If-None-Match") == null, "A read is one authorized GET to GitHub");
        var again = await api.GetAsync("user", default);
        Check(wire.Asked.Count == 2 && Header(wire.Asked[1], "If-None-Match") == tag && again.GetProperty("login").GetString() == "adam",
            "An unchanged answer is served from memory, which GitHub doesn't count");
        (tag, body) = ("\"v2\"", """{"login":"eve"}""");
        Check((await api.GetAsync("user", default)).GetProperty("login").GetString() == "eve" &&
            (await api.GetAsync("user", default)).GetProperty("login").GetString() == "eve" && Header(wire.Asked[^1], "If-None-Match") == "\"v2\"",
            "A changed answer replaces the remembered one");
        Check((await api.GetAsync("repos/a/b/actions/runs?per_page=10", default)).ValueKind == JsonValueKind.Object &&
            wire.Asked[^1].RequestUri!.PathAndQuery == "/repos/a/b/actions/runs?per_page=10", "The query reaches GitHub intact");

        // Another account must not be shown what the last one was sent.
        token = "second";
        await api.GetAsync("user", default);
        Check(Header(wire.Asked[^1], "If-None-Match") == null && wire.Asked[^1].Headers.Authorization!.Parameter == "second", "A new token starts from nothing");
        await api.GetAsync("repos/a/b/actions/runs?per_page=10", default);
        Check(Header(wire.Asked[^1], "If-None-Match") == null, "Including for what only the last account read");

        int before = wire.Asked.Count;
        foreach (string elsewhere in new[] { "https://example.com/user", "//example.com/user", "http://api.github.com/user" })
            Check(await Fails(api.GetAsync(elsewhere, default)) is { Message: "GitHub unavailable" } || elsewhere.StartsWith("//"), $"The token goes only to GitHub: {elsewhere}");
        Check(wire.Asked.Skip(before).All(r => r.RequestUri is { Scheme: "https", Host: "api.github.com" }), "Nothing was sent anywhere else");

        token = null;
        before = wire.Asked.Count;
        Check(await Fails(api.GetAsync("user", default)) is { SignInRequired: true, Message: "Sign in to GitHub" } && wire.Asked.Count == before, "Without a token nothing is sent");
        token = "";
        Check(await Fails(api.GetAsync("user", default)) is { SignInRequired: true } && wire.Asked.Count == before, "Nor with an empty one");

        token = "third";
        (string Name, string Value)[] extra = [];
        var failing = new Wire(_ => Reply(status, "{\"message\":\"secret detail\"}", "", extra));
        var broken = new GitHubHttp(new HttpClient(failing), () => token, TimeSpan.FromMilliseconds(150));
        foreach (var (code, headers, message, signIn, missing) in new (HttpStatusCode, (string, string)[], string, bool, bool)[]
        {
            (HttpStatusCode.Unauthorized, [], "Sign in to GitHub", true, false),
            (HttpStatusCode.Unauthorized, [("X-RateLimit-Remaining", "0")], "Sign in to GitHub", true, false),
            (HttpStatusCode.TooManyRequests, [], "Rate limited", false, false),
            (HttpStatusCode.Forbidden, [("X-RateLimit-Remaining", "0")], "Rate limited", false, false),
            (HttpStatusCode.Forbidden, [("Retry-After", "60")], "Rate limited", false, false),
            (HttpStatusCode.Forbidden, [("X-RateLimit-Remaining", "4000")], "Access unavailable", false, false),
            (HttpStatusCode.NotFound, [], "Access unavailable", false, true),
            (HttpStatusCode.InternalServerError, [], "GitHub unavailable", false, false),
            (HttpStatusCode.NotModified, [], "GitHub unavailable", false, false)
        })
        {
            (status, extra) = (code, headers);
            var error = await Fails(broken.GetAsync("user", default));
            Check(error is { } e && e.Message == message && e.SignInRequired == signIn && e.NotFound == missing, $"{(int)code} reads as \"{message}\": {error?.Message}");
        }
        status = HttpStatusCode.OK;
        var garbled = new GitHubHttp(new HttpClient(new Wire(_ => Reply(HttpStatusCode.OK, "<html>"))), () => token);
        Check(await Fails(garbled.GetAsync("user", default)) is { Message: "GitHub unavailable" }, "An answer that isn't JSON");
        var offline = new GitHubHttp(new HttpClient(new Wire(_ => throw new HttpRequestException("no route to api.github.com"))), () => token);
        Check(await Fails(offline.GetAsync("user", default)) is { Message: "GitHub unavailable" }, "No connection, without the address");

        failing.Hold = new();
        Check(await Fails(broken.GetAsync("user", default)) is { Message: "GitHub timed out" }, "A read that never answers");
        using var stop = new CancellationTokenSource();
        var pending = broken.GetAsync("user", stop.Token);
        stop.Cancel();
        try { await pending; Check(false, "A cancelled read must not return"); }
        catch (OperationCanceledException) { }
        failing.Hold = null;

        // Old answers leave, least recently used first.
        var many = new Wire(r => Reply(HttpStatusCode.OK, "{}", $"\"{r.RequestUri!.AbsolutePath}\""));
        var bounded = new GitHubHttp(new HttpClient(many), () => token);
        for (int i = 0; i <= GitHubHttp.Kept; i++)
        {
            await bounded.GetAsync($"repos/a/{i}", default);
            if (i == 1) await bounded.GetAsync("repos/a/0", default);
        }
        await bounded.GetAsync("repos/a/0", default);
        Check(Header(many.Asked[^1], "If-None-Match") == "\"/repos/a/0\"", "An older answer that was read again is kept");
        await bounded.GetAsync("repos/a/1", default);
        Check(Header(many.Asked[^1], "If-None-Match") == null, "The answer unused longest is forgotten");
    }

    // A whole session on that client: the same readings as through the GitHub CLI, and a sign-out it can name.
    private static async Task SessionOverHttp()
    {
        var clock = new MemoryClock();
        var github = new MemoryApi(clock) { Runs = [new(1, "main", "success", Updated: clock.Seconds - 900), new(2, "topic", null, Pull: 5)] };
        string? token = "held";
        var wire = new Wire(request =>
        {
            if (request.Headers.Authorization?.Parameter != "held") return Reply(HttpStatusCode.Unauthorized);
            try { return Reply(HttpStatusCode.OK, github.GetAsync(request.RequestUri!.PathAndQuery.TrimStart('/'), default).GetAwaiter().GetResult().GetRawText()); }
            catch (FeedException e) { return Reply(e.NotFound ? HttpStatusCode.NotFound : HttpStatusCode.Forbidden); }
        });
        var settings = ProfileStore.InMemory();
        settings.Save(settings.Load(Original)! with { Watched = ["oahu"] });
        var session = new MonitorSession(settings, null, source: new GitHubHttp(new HttpClient(wire), () => token), timeProvider: clock);
        session.SetLive(true);
        await QuietSession(session);
        Check(session.Connection.Current is { Live: true, Issue: "" } && session.Sample.Current.Owner == Original.Login, $"Signed in over HTTP: {session.Connection.Current}");
        Check(session.Bird.Current.Mood == Mood.Working && session.Attention.Items.Single(r => r.Section == "Running").Subtitle == "OAHU #5", "The same glance as through the CLI");

        token = "revoked";
        clock.Advance(30);
        session.Refresh(true);
        await QuietSession(session);
        Check(session.Connection.Current.Issue == "Sign in to GitHub", $"A revoked token asks for sign-in, without naming the CLI: {session.Connection.Current.Issue}");
        session.Stop();
        Console.WriteLine("PASS GitHub over HTTP: one authorized GET, unchanged answers from memory, errors without detail, and a session on it");
    }
}
