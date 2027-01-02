using System.Text;
using System.Text.RegularExpressions;
using static System.FormattableString;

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
/// Every number is written with the invariant culture, as Words writes its own, so no text depends on the machine's language.
public static class DiagnosticRules
{
    // Each part is cut to a length, so the report stays small enough to paste whatever a caller hands in.
    private const int Entries = 20, EntryLength = 200, FieldLength = 80;
    private const string Removed = "[token removed]";
    // GitHub's token forms: the prefixed ones (36 characters after ghp_, gho_, ghu_, ghs_ or ghr_), fine-grained ones (82 after
    // github_pat_), and the 40 hexadecimal characters of older tokens. A commit hash has that last form and is removed with them.
    // A prefix with less after it is removed as well, with the word on the next line when a line break follows, because a token
    // wrapped by a line break would otherwise print as two halves. A short start must begin a word, so "laughs_loudly" stays;
    // 20 characters or more after a prefix are removed anywhere.
    private static readonly Regex Token = new(@"gh[pousr]_[A-Za-z0-9]{36,}|(?<![0-9A-Za-z])gh[pousr]_[A-Za-z0-9]*(?:\r?\n[A-Za-z0-9]+)?|gh[pousr]_[A-Za-z0-9]{20,}"
        + @"|github_pat_(?:[A-Za-z0-9_]{82,}|[A-Za-z0-9_]*(?:\r?\n[A-Za-z0-9_]+)?)|(?<![0-9A-Za-z])[0-9A-Fa-f]{40}(?![0-9A-Za-z])",
        RegexOptions.CultureInvariant);

    /// Seven facts: the six counters of the session, then whether history can be saved.
    public static (string Title, string Detail)[] Health(SessionFacts facts, string store, int now) =>
    [
        ("Last complete watchlist check", facts.LastSuccess <= 0 ? "None yet"
            : (long)now - facts.LastSuccess < 60 ? "Just now" : $"{Words.Elapsed(facts.LastSuccess, now)} ago"),
        ("GitHub requests", Invariant($"{facts.Requests} · {facts.Failures} failed")),
        ("Watchlist refreshes", Invariant($"{facts.Refreshes}")),
        ("Incomplete checks or gaps", Invariant($"{facts.Gaps}")),
        ("Queued → finished between checks", Invariant($"{facts.SkippedStarts}")),
        ("Queued → no longer visible", Invariant($"{facts.Disappeared}")),
        // A reason that ends its own sentence, or was cut short, gets no second full stop.
        ("History", Line(store) is not { Length: > 0 } reason ? "Saved on this device"
            : $"Can't be saved: {(reason[^1] is '?' or '!' or '…' ? reason : reason.TrimEnd('.') + ".")} Alerts may repeat after a restart."),
    ];

    /// One line of text: a control character, and anything else that would start a new line, becomes a space.
    private static string Line(string text) =>
        string.Concat(text.Select(c => char.IsControl(c) || c is '\u2028' or '\u2029' ? ' ' : c)).Trim();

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
            // They also go while a line break is still a line break, so a wrapped token is seen.
            text = Line(Token.Replace(text, Removed));
            if (named) text = Replace(text, names, length);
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
        if (facts.Started > 0) lines.Add($"Running for: {Words.Elapsed(facts.Started, now)}");
        lines.Add("");
        lines.AddRange(Health(facts, Safe(input.Store, EntryLength, true), now).Select(fact => $"{fact.Title}: {fact.Detail}"));
        if (facts.RateLimitedUntil > now)
            lines.Add($"GitHub asked QueueCanary to slow down: for another {Words.Elapsed(now, facts.RateLimitedUntil)}");
        lines.Add("");
        lines.Add(Invariant($"Watched repositories: {input.Watched}"));
        lines.Add(Invariant($"Owners: {input.Owners}"));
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
            known.TryGetValue(name, out var placeholder) ? placeholder : known[name] = Invariant($"{word}-{known.Count + 1}");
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
    /// It stops once it has more than the characters that will be kept, so a long note costs no more than a short one.
    private static string Replace(string text, (string Name, string Placeholder)[] names, int most)
    {
        if (names.Length == 0) return text;
        var result = new StringBuilder();
        for (int at = 0; at < text.Length && result.Length <= most;)
        {
            var (name, placeholder) = !Edge(text, at - 1) ? default
                : names.FirstOrDefault(n => string.Compare(text, at, n.Name, 0, n.Name.Length, StringComparison.OrdinalIgnoreCase) == 0
                    && at + n.Name.Length <= text.Length && Edge(text, at + n.Name.Length));
            if (name is null) { result.Append(text[at++]); continue; }
            result.Append(placeholder);
            at += name.Length;
        }
        return result.ToString();
    }

    private static bool Edge(string text, int at) => at < 0 || at >= text.Length || !char.IsLetterOrDigit(text[at]);
}
