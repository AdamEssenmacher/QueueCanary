using System.Text;
using System.Text.RegularExpressions;

namespace QueueCanary.Core;

/// A copy of the session's health counters, so Core can word them. Times are seconds; zero means "not yet".
public sealed record SessionFacts(int Started, int Requests, int Failures, int Refreshes, int SkippedStarts,
    int Disappeared, int Gaps, int LastSuccess, int RateLimitedUntil);

/// What a report to copy is made from. Store is why history can't be saved, or "" when it can.
/// Names holds what HideNames replaces: repositories as "owner/name", and owners or logins on their own.
/// Recent is the session's own notes, oldest first.
public sealed record DiagnosticInput(string Version, string Platform, string Runtime, SessionFacts Facts, string Store, int Watched,
    int Owners, string[] Names, string[] Recent, bool HideNames);

/// The words of the diagnostics screen and the report a user can copy into an issue.
public static class DiagnosticRules
{
    // Each part is cut to a length, so the report stays small enough to paste whatever a caller hands in.
    private const int Entries = 20, EntryLength = 200, FieldLength = 80;
    private const string Removed = "[token removed]";
    // GitHub's token forms: the prefixed ones, fine-grained ones, and the 40 hexadecimal characters of older tokens.
    // A commit hash has that last form and is removed with them; the report loses nothing it needs.
    private static readonly Regex Token = new(@"gh[pousr]_[A-Za-z0-9]{20,}|github_pat_[A-Za-z0-9_]{20,}|(?<![0-9A-Za-z])[0-9A-Fa-f]{40}(?![0-9A-Za-z])",
        RegexOptions.CultureInvariant);

    /// Seven facts: the six counters of the session, then whether history can be saved.
    public static (string Title, string Detail)[] Health(SessionFacts facts, string store, int now) =>
    [
        ("Last complete watchlist check", facts.LastSuccess <= 0 ? "None yet"
            : now - facts.LastSuccess < 60 ? "Just now" : $"{Glance.Duration(now - facts.LastSuccess)} ago"),
        ("GitHub requests", $"{facts.Requests} · {facts.Failures} failed"),
        ("Watchlist refreshes", $"{facts.Refreshes}"),
        ("Incomplete checks or gaps", $"{facts.Gaps}"),
        ("Queued → finished between checks", $"{facts.SkippedStarts}"),
        ("Queued → no longer visible", $"{facts.Disappeared}"),
        ("History", store.Trim().Length == 0 ? "Saved on this device"
            : $"Can't be saved: {store.Trim().TrimEnd('.')}. Alerts may repeat after a restart."),
    ];

    /// What the four statuses that are not "running" or "finished" mean.
    public static (string Title, string Detail)[] Meanings =>
    [
        ("Queued", "In GitHub's queue. The status alone doesn't tell us whether a runner limit was reached."),
        ("Waiting", "Waiting for a deployment protection rule, such as approval or a timer."),
        ("Pending", "Another run or job is using the same concurrency group."),
        ("Requested", "GitHub has created the job and hasn't queued it yet."),
    ];

    /// Plain text to copy: what is running, the health facts, counts and the last 20 notes. It holds no token,
    /// and no repository or owner name when HideNames is set.
    public static string Report(DiagnosticInput input, int now)
    {
        var names = input.HideNames ? Placeholders(input.Names) : [];
        string Safe(string text, int length, bool named = false)
        {
            // Tokens go first: a name inside a token must not be replaced, or the rest of the token would no longer be recognized.
            text = Token.Replace(text, Removed);
            if (named) text = Replace(text, names);
            text = string.Concat(text.Select(c => char.IsControl(c) ? ' ' : c)).Trim();
            if (text.Length <= length) return text;
            // Never end on half of a character that takes two.
            int keep = char.IsHighSurrogate(text[length - 2]) ? length - 2 : length - 1;
            return text[..keep] + "…";
        }
        string Or(string text) => text.Length == 0 ? "unknown" : text;

        var facts = input.Facts;
        var lines = new List<string>
        {
            "QueueCanary diagnostics",
            $"Version: {Or(Safe(input.Version, FieldLength))}",
            $"Platform: {Or(Safe(input.Platform, FieldLength))}",
            $"Runtime: {Or(Safe(input.Runtime, FieldLength))}",
        };
        if (facts.Started > 0) lines.Add($"Running for: {Glance.Duration(Math.Max(now - facts.Started, 0))}");
        lines.Add("");
        lines.AddRange(Health(facts, Safe(input.Store, EntryLength, true), now).Select(fact => $"{fact.Title}: {fact.Detail}"));
        if (facts.RateLimitedUntil > now)
            lines.Add($"GitHub asked QueueCanary to slow down: for another {Glance.Duration(facts.RateLimitedUntil - now)}");
        lines.Add("");
        lines.Add($"Watched repositories: {input.Watched}");
        lines.Add($"Owners: {input.Owners}");
        lines.Add(input.HideNames ? "Names: replaced" : "Names: shown");
        lines.Add("");
        var recent = input.Recent.TakeLast(Entries).Select(entry => Safe(entry, EntryLength, true)).Where(entry => entry.Length > 0).ToArray();
        lines.Add(recent.Length == 0 ? "Recent: nothing" : "Recent:");
        lines.AddRange(recent.Select(entry => $"- {entry}"));
        return string.Join("\n", lines);
    }

    /// What to write for each name: "owner/name" gives owner-1/repo-1, and each half is replaced on its own too.
    /// Longest first, so a name that starts with another name is replaced whole.
    private static (string Name, string Placeholder)[] Placeholders(string[] names)
    {
        var repositories = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var owners = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var pairs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        string Number(Dictionary<string, string> known, string name, string word) =>
            known.TryGetValue(name, out var placeholder) ? placeholder : known[name] = $"{word}-{known.Count + 1}";
        foreach (string name in names.Select(n => n.Trim()).Where(n => n.Length > 0))
        {
            int slash = name.IndexOf('/');
            if (slash <= 0 || slash == name.Length - 1) { Number(owners, name.Trim('/'), "owner"); continue; }
            pairs[name] = $"{Number(owners, name[..slash], "owner")}/{Number(repositories, name[(slash + 1)..], "repo")}";
        }
        // A word that is both an owner and a repository reads as the repository.
        return [.. pairs.Concat(repositories).Concat(owners.Where(owner => !repositories.ContainsKey(owner.Key)))
            .Where(pair => pair.Key.Length > 0).OrderByDescending(pair => pair.Key.Length).Select(pair => (pair.Key, pair.Value))];
    }

    /// One pass, so a placeholder is never itself replaced. A name counts only as a whole word: "ci" inside "circle" stays.
    private static string Replace(string text, (string Name, string Placeholder)[] names)
    {
        if (names.Length == 0) return text;
        var result = new StringBuilder(text.Length);
        for (int at = 0; at < text.Length;)
        {
            var (name, placeholder) = names.FirstOrDefault(n => string.Compare(text, at, n.Name, 0, n.Name.Length, StringComparison.OrdinalIgnoreCase) == 0
                && at + n.Name.Length <= text.Length && Edge(text, at - 1) && Edge(text, at + n.Name.Length));
            if (name is null) { result.Append(text[at++]); continue; }
            result.Append(placeholder);
            at += name.Length;
        }
        return result.ToString();
    }

    private static bool Edge(string text, int at) => at < 0 || at >= text.Length || !char.IsLetterOrDigit(text[at]);
}
