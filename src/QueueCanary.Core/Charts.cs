using static System.FormattableString;

namespace QueueCanary.Core;

/// A time axis. Each tick has its label: a clock time, or a weekday when ticks are a day or more apart.
public sealed record Axis(int From, int To, (int At, string Text)[] Ticks);
public sealed record TrendPoint(int At, int Running, int Queued, string Text);
/// Runs are unbroken stretches of readings. A gap lies between two runs and is never drawn across.
public sealed record TrendShape(Axis Axis, int Top, int Limit, TrendPoint[][] Runs, string Caption);

/// Shapes every chart of the usage screen, so no front end buckets, picks ticks or formats a figure.
/// Readings come in time order, as HistoryAnalysis.Analyze takes them. `offset` is local time's distance from UTC in seconds.
/// Every number is written as Words writes it, whatever the machine's language.
public static class Charts
{
    private const int Hour = 3600, Day = 86400;
    private static readonly int[] Steps = [300, 900, Hour, 3 * Hour, 6 * Hour, Day];
    private static readonly string[] Names = ["Mon", "Tue", "Wed", "Thu", "Fri", "Sat", "Sun"];

    public static string[] Days => [.. Names];

    /// Picks the shortest step that gives at most `most` ticks, each on a round local time.
    /// When even one a day is too many, ticks are every second, third, … local midnight.
    /// A step that has no round time in the range is not taken while a shorter one has: the shorter step's
    /// ticks are thinned instead (14:15 and 14:45 for 14:05 to 14:55 with room for two).
    public static Axis Time(int from, int to, int offset, int most)
    {
        most = Math.Max(1, most);
        (long First, long Step, long Count) finer = default;
        for (int i = 0; ; i++)
        {
            long step = i < Steps.Length ? Steps[i] : (long)Day * (i - Steps.Length + 2);
            long first = from + Mod(-((long)from + offset), step);
            long count = first > to ? 0 : (to - first) / step + 1;
            if (count > most) { finer = (first, step, count); continue; }
            if (count == 0 && finer.Count > 0)
            {
                long every = (finer.Count + most - 1) / most;
                (first, step, count) = (finer.First, finer.Step * every, (finer.Count + every - 1) / every);
            }
            var ticks = new (int At, string Text)[count];
            for (int n = 0; n < count; n++)
            {
                int at = (int)(first + n * step);
                ticks[n] = (at, step < Day ? Words.Clock(at, offset) : Names[Weekday(at, offset)]);
            }
            return new(from, to, ticks);
        }
    }

    /// Running and queued over time. The axis starts at the first reading in the period, not at `from`.
    public static TrendShape Trend(Observation[] readings, int from, int to, int offset, int limit, int columns)
    {
        var runs = new List<List<Observation>>();
        Observation? previous = null;
        foreach (var reading in readings.Where(r => r.At >= from && r.At <= to))
        {
            // An incomplete reading is not drawn and ends the run, as it does in HistoryAnalysis.
            if (!reading.Complete) { previous = null; continue; }
            if (!Joined(previous, reading)) runs.Add([]);
            runs[^1].Add(reading);
            previous = reading;
        }
        int count = runs.Sum(r => r.Count), highest = runs.SelectMany(r => r).Select(r => Math.Max(r.Running, r.Queued)).DefaultIfEmpty().Max();
        int start = count == 0 ? from : Math.Max(from, Math.Min(runs[0][0].At, to - 60));
        int most = Math.Min(240, Math.Clamp(columns, 20, 400));
        if (count > most)
        {
            // One point for each bucket of the axis, whichever run it is in: the reading with the highest value, running or queued,
            // so the value that sets Top is always drawn. Then the most running, then the longest queue, then the earliest.
            var kept = new Dictionary<long, (int Run, Observation Reading)>();
            for (int run = 0; run < runs.Count; run++)
                foreach (var reading in runs[run])
                {
                    long bucket = ((long)reading.At - start) * most / ((long)to - start + 1);
                    if (!kept.TryGetValue(bucket, out var held) || Rank(reading).CompareTo(Rank(held.Reading)) > 0)
                        kept[bucket] = (run, reading);
                }
            runs = [.. kept.Values.GroupBy(k => k.Run).OrderBy(g => g.Key).Select(g => g.Select(k => k.Reading).OrderBy(r => r.At).ToList())];
        }
        string caption = count == 0 ? "No readings in this period." : Words.Count(count, "reading") + (runs.Count > 1 ? " · gaps were not observed" : "");
        return new(Time(start, to, offset, Math.Clamp(columns / 10, 2, 12)), Math.Max(5, (Math.Max(limit, highest) + 4) / 5 * 5), limit,
            [.. runs.Select(run => run.Select(r => new TrendPoint(r.At, r.Running, r.Queued,
                Invariant($"{Words.Clock(r.At, offset)} · {r.Running} running · {r.Queued} queued"))).ToArray())], caption);
    }

    /// Time at or above the limit, full periods and the peak. `plural` names what is counted: "Macs", "runners".
    /// The first metric warns from a tenth of the rated time, where a busy hour reaches level 2.
    public static (string Title, string Figure, string Note, Tone Tone)[] Metrics(CapacityHistory history, string plural)
    {
        bool rated = history.RatedSeconds > 0, any = history.Samples > 0;
        const string few = "Not enough readings yet";
        // Watched time with no rated time means no limit was set for those readings.
        string missing = history.Seconds > 0 ? "No limit set" : few;
        return
        [
            ("Time at or above limit", rated ? Percent(history.FullSeconds, history.RatedSeconds) : "—",
                !rated ? missing : $"{(history.FullSeconds > 0 ? Words.Span(history.FullSeconds) : "None")} of {Words.Span(history.RatedSeconds)}",
                !rated ? Tone.Muted : (long)history.FullSeconds * 10 >= history.RatedSeconds ? Tone.Warning : Tone.Plain),
            ("Full periods", rated ? Invariant($"{history.Episodes}") : "—",
                !rated ? missing : history.Episodes > 0 ? $"Longest {Words.Span(history.Longest)}" : "Never full",
                rated ? Tone.Plain : Tone.Muted),
            ("Peak", any ? Invariant($"{history.Peak}") : "—", any ? $"{plural} at once" : few, any ? Tone.Plain : Tone.Muted)
        ];
    }

    /// One cell for each local weekday and hour, Monday 00:00 first. The share is of the time a limit was known,
    /// so an hour watched without a limit is not observed.
    public static (int Day, int Hour, int Level, string Text)[] Busy(Observation[] readings, int from, int to, int offset)
    {
        long[] rated = new long[7 * 24], full = new long[7 * 24];
        Observation? previous = null;
        foreach (var reading in readings)
        {
            if (!reading.Complete) { previous = null; continue; }
            if (previous is { Limit: > 0 } && Joined(previous, reading))
            {
                // The earlier reading holds until this one, as in HistoryAnalysis. Cut the stretch at each local hour.
                long at = Math.Max(from, previous.At), end = Math.Min(to, reading.At);
                while (at < end)
                {
                    long next = Math.Min(end, at + Hour - Mod(at + offset, Hour));
                    int cell = Weekday(at, offset) * 24 + (int)(Mod(at + offset, Day) / Hour);
                    rated[cell] += next - at;
                    if (previous.Running >= previous.Limit) full[cell] += next - at;
                    at = next;
                }
            }
            previous = reading;
        }
        return [.. Enumerable.Range(0, 7 * 24).Select(cell =>
        {
            string hour = Invariant($"{Names[cell / 24]} {cell % 24:00}:00");
            long busy = full[cell] * 10, all = rated[cell];
            return all == 0 ? (cell / 24, cell % 24, -1, $"{hour} · not observed")
                : (cell / 24, cell % 24, busy == 0 ? 0 : busy < all ? 1 : busy < all * 3 ? 2 : busy < all * 6 ? 3 : 4,
                    $"{hour} · full {Percent(full[cell], all)} of the time");
        })];
    }

    /// Time used by repository, most first. At most six lines: with more than six repositories the sixth line is "Others".
    /// Permille always adds up to 1000.
    public static (string Title, string Figure, int Permille)[] Shares((string Repository, int Seconds)[] used)
    {
        var lines = used.Where(u => u.Seconds > 0).GroupBy(u => u.Repository, StringComparer.Ordinal)
            .Select(g => (Title: g.Key, Seconds: g.Sum(u => (long)u.Seconds)))
            .OrderByDescending(l => l.Seconds).ThenBy(l => l.Title, StringComparer.Ordinal).ToList();
        if (lines.Count > 6) lines = [.. lines.Take(5), ("Others", lines.Skip(5).Sum(l => l.Seconds))];
        long total = lines.Sum(l => l.Seconds);
        int[] parts = [.. lines.Select(l => (int)(l.Seconds * 1000 / total))];
        // Rounding down leaves a few over. They go to the lines that lost most.
        foreach (int i in Enumerable.Range(0, lines.Count).OrderByDescending(i => lines[i].Seconds * 1000 % total).Take(1000 - parts.Sum()))
            parts[i]++;
        return [.. lines.Select((l, i) => (l.Title, Words.Span((int)Math.Min(int.MaxValue, l.Seconds)), parts[i]))];
    }

    /// Waits for a runner by repository, most waits first. Slow is the wait that 9 in 10 were no longer than.
    /// A repository is an owner and a name. The title is the name, and "owner/name" where two owners share the name.
    public static (string Title, int Count, string Median, string Slow, string Longest)[] Waits(RunnerWait[] waits)
    {
        var shared = waits.GroupBy(w => w.Project, StringComparer.Ordinal).Where(g => g.Select(w => w.Owner).Distinct(StringComparer.Ordinal).Count() > 1)
            .Select(g => g.Key).ToHashSet(StringComparer.Ordinal);
        return [.. waits.GroupBy(w => (w.Owner, w.Project))
            .Select(g => (Title: shared.Contains(g.Key.Project) ? $"{g.Key.Owner}/{g.Key.Project}" : g.Key.Project, Sorted: g.Select(w => w.Seconds).Order().ToArray()))
            .OrderByDescending(g => g.Sorted.Length).ThenBy(g => g.Title, StringComparer.Ordinal)
            .Select(g =>
            {
                int n = g.Sorted.Length;
                return (g.Title, n, Words.Span((int)(((long)g.Sorted[(n - 1) / 2] + g.Sorted[n / 2] + 1) / 2)),
                    n < 3 ? "–" : Words.Span(g.Sorted[(9 * n + 9) / 10 - 1]), Words.Span(g.Sorted[^1]));
            })];
    }

    private static (int Highest, int Running, int Queued) Rank(Observation reading) =>
        (Math.Max(reading.Running, reading.Queued), reading.Running, reading.Queued);

    /// Same session, later, and no further apart than a missed check allows.
    private static bool Joined(Observation? earlier, Observation later) =>
        earlier != null && later.Session == earlier.Session && later.At - earlier.At is > 0 and <= HistoryAnalysis.MaxGap;

    /// Rounded down, so "9%" is under 10% as the busy levels are. A share too small to show is not called zero.
    private static string Percent(long part, long whole) => part <= 0 ? "0%" : part * 100 / whole == 0 ? "<1%" : Invariant($"{part * 100 / whole}%");

    private static long Mod(long value, long by) => (value % by + by) % by;

    /// 0 is Monday. Day 0 of Unix time was a Thursday.
    private static int Weekday(long at, int offset) => (int)Mod((at + offset - Mod(at + offset, Day)) / Day + 3, 7);
}
