using System.Net;
using System.Text.Json;

namespace QueueCanary.GitHub;

/// Reads GitHub over HTTPS with a token the app holds, for platforms that have no GitHub CLI.
/// Only parsed response bodies cross this boundary.
public sealed class GitHubHttp(HttpClient http, Func<string?> token, TimeSpan? limit = null) : IGitHubApi
{
    internal const int Kept = 256;
    private static readonly Uri Root = new("https://api.github.com/");
    private readonly Dictionary<string, Answer> answers = [];
    private readonly Lock gate = new();
    private string answeredFor = "";
    private long uses;

    private sealed record Answer(string Tag, JsonElement Body, long Used);

    public async Task<JsonElement> GetAsync(string path, CancellationToken cancellation)
    {
        if (token() is not { Length: > 0 } secret) throw new FeedException(FeedException.TokenMessage);
        string key = path.TrimStart('/');
        // The token goes nowhere but GitHub, whatever the path says.
        if (!Uri.TryCreate(Root, key, out var address) || address.Scheme != Root.Scheme || address.Host != Root.Host)
            throw new FeedException("GitHub unavailable");
        using var request = new HttpRequestMessage(HttpMethod.Get, address);
        request.Headers.Authorization = new("Bearer", secret);
        request.Headers.TryAddWithoutValidation("Accept", "application/vnd.github+json");
        request.Headers.TryAddWithoutValidation("X-GitHub-Api-Version", "2022-11-28");
        // A browser sends its own and ignores this one.
        request.Headers.TryAddWithoutValidation("User-Agent", "QueueCanary");
        // GitHub doesn't count an unchanged answer against the hourly limit.
        var known = Known(key, secret);
        if (known != null) request.Headers.TryAddWithoutValidation("If-None-Match", known.Tag);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        timeout.CancelAfter(limit ?? TimeSpan.FromSeconds(18));
        try
        {
            using var response = await http.SendAsync(request, timeout.Token).ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.NotModified && known != null)
            {
                Keep(key, secret, known.Tag, known.Body);
                return known.Body;
            }
            if (!response.IsSuccessStatusCode) throw Classify(response);
            var body = JsonElement.Parse(await response.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false));
            if (response.Headers.ETag?.ToString() is { Length: > 0 } tag) Keep(key, secret, tag, body);
            return body;
        }
        catch (OperationCanceledException)
        {
            cancellation.ThrowIfCancellationRequested();
            throw new FeedException("GitHub timed out");
        }
        catch (Exception e) when (e is HttpRequestException or JsonException)
        {
            // Transport errors can include the address. Keep them out of the UI and logs.
            throw new FeedException("GitHub unavailable");
        }
    }

    private Answer? Known(string key, string secret)
    {
        lock (gate) return answeredFor == secret ? answers.GetValueOrDefault(key) : null;
    }

    private void Keep(string key, string secret, string tag, JsonElement body)
    {
        lock (gate)
        {
            // Another account's answers are not this one's.
            if (answeredFor != secret) answers.Clear();
            answeredFor = secret;
            answers[key] = new(tag, body, ++uses);
            if (answers.Count > Kept) answers.Remove(answers.MinBy(a => a.Value.Used).Key);
        }
    }

    private static FeedException Classify(HttpResponseMessage response)
    {
        int status = (int)response.StatusCode;
        bool limited = status == 429 || status == 403 && (response.Headers.Contains("Retry-After") ||
            response.Headers.TryGetValues("X-RateLimit-Remaining", out var left) && left.FirstOrDefault() == "0");
        // Never forward response bodies or headers to the UI or logs.
        return new FeedException(limited ? "Rate limited" : status switch
        {
            401 => FeedException.TokenMessage,
            403 or 404 => "Access unavailable",
            _ => "GitHub unavailable"
        }) { NotFound = status == 404 };
    }
}
