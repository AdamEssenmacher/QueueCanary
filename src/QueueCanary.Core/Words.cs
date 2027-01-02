using static System.FormattableString;

namespace QueueCanary.Core;

/// Every duration, count, clock time and status word the app shows, composed once and in English.
/// Nothing here reads a clock, a culture or a time zone. The caller passes the time and the offset from UTC in seconds.
public static class Words
{
    private const int PerHour = 3600, PerDay = 86400;
    private static readonly string[] Weekdays = ["Sun", "Mon", "Tue", "Wed", "Thu", "Fri", "Sat"];
    private static readonly string[] Months = ["Jan", "Feb", "Mar", "Apr", "May", "Jun", "Jul", "Aug", "Sep", "Oct", "Nov", "Dec"];

    /// A length of time to the minute: "<1m", "8m", "1h", "1h 5m", "1d", "2d 3h". A day or more drops its minutes.
    /// A negative length counts as none.
    public static string Span(int seconds) => seconds < 60 ? "<1m"
        : seconds < PerHour ? Invariant($"{seconds / 60}m")
        : seconds < PerDay ? Pair(seconds / PerHour, "h", seconds % PerHour / 60, "m")
        : Pair(seconds / PerDay, "d", seconds % PerDay / PerHour, "h");

    private static string Pair(int whole, string unit, int rest, string part) =>
        rest == 0 ? Invariant($"{whole}{unit}") : Invariant($"{whole}{unit} {rest}{part}");

    /// The time from since to now. A start that is still ahead counts as now.
    public static string Elapsed(int since, int now) => Span((int)Math.Clamp((long)now - since, 0, int.MaxValue));

    /// "1 job", "2 jobs", "0 jobs". The noun is singular: "repository" gives "2 repositories" and "branch" gives "2 branches".
    public static string Count(int n, string noun) => Invariant($"{n} {(n == 1 ? noun : Plural(noun))}");

    private static string Plural(string noun) =>
        noun.Length > 1 && noun[^1] == 'y' && !"aeiou".Contains(noun[^2]) ? noun[..^1] + "ies"
        : noun.EndsWith('s') || noun.EndsWith('x') || noun.EndsWith("ch", StringComparison.Ordinal) || noun.EndsWith("sh", StringComparison.Ordinal) ? noun + "es"
        : noun + "s";

    /// The time of day on a 24-hour clock, with two digits each: "14:05", "00:30".
    public static string Clock(int at, int offset)
    {
        int minutes = (int)(Floor((long)at + offset, PerDay).Left / 60);
        return Invariant($"{minutes / 600}{minutes / 60 % 10}:{minutes % 60 / 10}{minutes % 10}");
    }

    /// The day something happened, as seen from now: "today", "yesterday", the weekday for two to six days back ("Mon"),
    /// and the date for anything older or still ahead ("12 Dec").
    public static string Day(int at, int now, int offset)
    {
        long day = Floor((long)at + offset, PerDay).Whole, back = Floor((long)now + offset, PerDay).Whole - day;
        if (back == 0) return "today";
        if (back == 1) return "yesterday";
        // 1 January 1970 was a Thursday.
        if (back is >= 2 and <= 6) return Weekdays[Floor(day + 4, 7).Left];
        var date = DateTime.UnixEpoch.AddDays(day);
        return Invariant($"{date.Day} {Months[date.Month - 1]}");
    }

    /// Division that rounds down, so a time before the epoch still lands in the right day.
    private static (long Whole, long Left) Floor(long value, int size)
    {
        long rest = (value % size + size) % size;
        return ((value - rest) / size, rest);
    }

    /// What a job is doing, or how it ended. Result is the job's conclusion, or GitHub's own status word for a status
    /// QueueCanary doesn't know. A word that has no entry here is shown as GitHub wrote it, as words: "Startup failure".
    public static string Status(JobStatus status, string result) => status switch
    {
        JobStatus.Queued => "Queued",
        JobStatus.Running => "Running",
        JobStatus.Waiting => "Waiting for approval",
        JobStatus.Pending => "Held by a concurrency group",
        JobStatus.Requested => "Requested",
        JobStatus.Completed => result switch
        {
            "success" => "Passed",
            "failure" => "Failed",
            "cancelled" => "Cancelled",
            "skipped" => "Skipped",
            "timed_out" => "Timed out",
            "" => "Finished",
            _ => Readable(result)
        },
        _ => result.Length == 0 ? "Unknown" : Readable(result)
    };

    private static string Readable(string word)
    {
        string spaced = word.Replace('_', ' ').Trim();
        return spaced.Length == 0 ? "Unknown" : char.ToUpperInvariant(spaced[0]) + spaced[1..];
    }

    /// The kind of runner a job asked for. A self-hosted runner is told apart by its other labels: "Self-hosted · linux, x64".
    /// A runner QueueCanary cannot place is named by its labels alone ("ubuntu-26.04"), and is "Unknown" only without any.
    public static string Runner(Runner runner, string[] labels)
    {
        string named = string.Join(", ", labels.Select(l => l.Trim()).Where(l => l.Length > 0 && !l.Equals("self-hosted", StringComparison.OrdinalIgnoreCase)));
        return runner switch
        {
            Core.Runner.Mac => "macOS",
            Core.Runner.Linux => "Linux",
            Core.Runner.Windows => "Windows",
            Core.Runner.SelfHosted or Core.Runner.SelfHostedMac => named.Length == 0 ? "Self-hosted" : $"Self-hosted · {named}",
            _ => named.Length == 0 ? "Unknown" : named
        };
    }

    /// How old the readings are. Updated is when the last good reading was taken, or 0 for never. Retry is when the next
    /// attempt is due after a failed one. The demo and a check that is running now say nothing about a next try.
    public static string Freshness(bool demo, bool playing, bool refreshing, int updated, int retry, int now)
    {
        if (demo) return playing ? "Demo" : "Demo paused";
        if (refreshing) return "Checking…";
        string text = updated == 0 ? "Not checked yet" : (long)now - updated < 60 ? "Updated just now" : $"Updated {Elapsed(updated, now)} ago";
        return retry > now ? $"{text} · next try in {Elapsed(now, retry)}" : text;
    }

    /// One capacity read-out. Plural names what is counted: "4 of 5 Macs". Known is false when the count itself is unknown,
    /// and a limit of zero means the limit is.
    public static (string Text, Tone Tone) Meter(int used, int limit, bool known, string plural) =>
        !known ? ("Unknown", Tone.Muted)
        : limit <= 0 ? (Invariant($"{used} running"), Tone.Plain)
        : used >= limit ? ("Full", Tone.Warning)
        : (Invariant($"{used} of {limit} {plural}"), Tone.Plain);

    /// How many of an owner's repositories were read: "5 repositories checked", "3 of 5 repositories checked".
    public static string Coverage(int read, int total) => read <= 0 ? "No repositories checked yet"
        : read < total ? Invariant($"{read} of {total} repositories checked")
        : $"{Count(read, "repository")} checked";
}
