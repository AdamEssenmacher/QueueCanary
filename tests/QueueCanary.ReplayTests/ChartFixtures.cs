using System.Globalization;
using QueueCanary.Core;

/// The usage screen's charts: the time axis, the trend, the three metrics, busy hours, shares and waits.
/// Each case runs under three cultures, as the cases of WordsFixtures do, because these texts are shown as they are.
[ReplayFixture]
internal static class ChartFixtures
{
    // Monday 1 January 2024, 00:00 UTC.
    private const int Monday = 1704067200, Hour = 3600, Day = 86400;

    private static void Check(bool condition, string description)
    {
        if (!condition) throw new InvalidOperationException(description);
    }

    private static string Texts((int At, string Text)[] ticks) => string.Join(" ", ticks.Select(t => t.Text));

    private static Observation[] Every(int seconds, int from, int to, Func<int, int> running, string session = "a") =>
        [.. Enumerable.Range(0, (to - from) / seconds + 1).Select(i => new Observation(from + i * seconds, session, true, running(i), i % 3, 5))];

    public static void Run()
    {
        var before = CultureInfo.CurrentCulture;
        try
        {
            foreach (string culture in new[] { "", "tr-TR", "ar-SA" })
            {
                CultureInfo.CurrentCulture = new CultureInfo(culture);
                Axis();
                Trend();
                Metrics();
                Busy();
                Shares();
                Waits();
                Numbers();
            }
        }
        finally { CultureInfo.CurrentCulture = before; }
        Console.WriteLine("PASS charts");
    }

    /// No reading holds a negative count. One is used here because a minus sign is where a machine's language shows in a number.
    private static void Numbers()
    {
        string name = CultureInfo.CurrentCulture.Name;
        string point = Charts.Trend([new(Monday, "a", true, -1, -2, 5)], Monday, Monday + Hour, 0, 5, 80).Runs[0][0].Text;
        Check(point == "00:00 · -1 running · -2 queued", $"A read-out is written the same under every culture ({name}): {point}");
        var metrics = Charts.Metrics(new(600, 600, 60, -3, 60, -4, 10, []), "Macs");
        Check(metrics[1].Figure == "-3" && metrics[2].Figure == "-4", $"A figure is written the same under every culture ({name}): {metrics[1].Figure}, {metrics[2].Figure}");
    }

    private static void Axis()
    {
        // Each period at the tick counts that 20, 54, 80 and 120 or more columns allow.
        (int Hours, int Most, int Step, string Texts)[] cases =
        [
            (1, 13, 300, "14:00 14:05 14:10 14:15 14:20 14:25 14:30 14:35 14:40 14:45 14:50 14:55 15:00"),
            (1, 12, 900, "14:00 14:15 14:30 14:45 15:00"), (1, 5, 900, "14:00 14:15 14:30 14:45 15:00"), (1, 2, Hour, "14:00 15:00"),
            (24, 12, 3 * Hour, "15:00 18:00 21:00 00:00 03:00 06:00 09:00 12:00"), (24, 8, 3 * Hour, "15:00 18:00 21:00 00:00 03:00 06:00 09:00 12:00"),
            (24, 5, 6 * Hour, "18:00 00:00 06:00 12:00"), (24, 2, Day, "Tue"),
            (168, 12, Day, "Tue Wed Thu Fri Sat Sun Mon"), (168, 8, Day, "Tue Wed Thu Fri Sat Sun Mon"),
            (168, 5, 2 * Day, "Tue Thu Sat Mon"), (168, 2, 3 * Day, "Wed Sat")
        ];
        foreach (var (hours, most, step, texts) in cases)
        {
            int from = Monday + 14 * Hour, to = from + hours * Hour;
            var axis = Charts.Time(from, to, 0, most);
            string name = $"{hours} h with at most {most} ticks";
            Check(axis.From == from && axis.To == to && Texts(axis.Ticks) == texts, $"{name}: {Texts(axis.Ticks)}");
            Check(axis.Ticks.All(t => t.At >= from && t.At <= to && t.At % step == 0) &&
                axis.Ticks.Zip(axis.Ticks.Skip(1)).All(p => p.Second.At - p.First.At == step), $"{name}: ticks are {step} s apart on round times");
        }
        // Ticks are round in local time. India is 5 h 30 m ahead, Newfoundland 3 h 30 m behind, and midnight moves with them.
        var india = Charts.Time(Monday, Monday + Hour, 19800, 5);
        Check(Texts(india.Ticks) == "05:30 05:45 06:00 06:15 06:30" && india.Ticks[0].At == Monday, $"A half-hour offset: {Texts(india.Ticks)}");
        var hourly = Charts.Time(Monday + 600, Monday + 3 * Hour, 19800, 3);
        Check(Texts(hourly.Ticks) == "06:00 07:00 08:00" && hourly.Ticks[0].At == Monday + 1800, $"Hours are local hours: {Texts(hourly.Ticks)}");
        var west = Charts.Time(Monday - Hour, Monday + 2 * Day, -12600, 3);
        Check(Texts(west.Ticks) == "Mon Tue" && west.Ticks[0].At == Monday + 12600, $"A day starts at local midnight: {Texts(west.Ticks)}");
        Check(Charts.Time(-7200, 0, -1800, 3).Ticks is [(-5400, "22:00"), (-1800, "23:00")], "Times before zero, as early in the demo");
        Check(Charts.Time(Monday + 1, Monday + 2, 0, 5).Ticks.Length == 0 && Charts.Time(Monday, Monday - 1, 0, 5).Ticks.Length == 0 &&
            Charts.Time(Monday, Monday + Day, 0, 0).Ticks.Length == 1, "No round time in range, an empty range, and no room");
        // A step with no round time in the range is passed over: the shorter step is thinned, so the axis is never bare.
        Check(Texts(Charts.Time(Monday + 300, Monday + 3300, 0, 2).Ticks) == "00:15 00:45" && Texts(Charts.Time(Monday + 300, Monday + 3300, 0, 1).Ticks) == "00:15" &&
            Texts(Charts.Time(Monday + 1800, Monday + 23 * Hour, 0, 2).Ticks) == "06:00 18:00", "Every second tick of the shorter step when the longer one has none");
        var random = new Random(11);
        for (int i = 0; i < 2000; i++)
        {
            int from = Monday + random.Next(8 * Day), to = from + random.Next(1, random.Next(2) == 0 ? 3 * Hour : 9 * Day), offset = random.Next(-24, 29) * 1800, most = random.Next(0, 14);
            var ticks = Charts.Time(from, to, offset, most).Ticks;
            bool round = from + ((-(from + offset) % 300) + 300) % 300 <= to;
            Check(ticks.Length <= Math.Max(1, most) && (ticks.Length > 0) == round && ticks.All(t => t.At >= from && t.At <= to && (t.At + offset) % 300 == 0) &&
                ticks.Zip(ticks.Skip(1)).Select(p => p.Second.At - p.First.At).Distinct().Count() <= 1 && ticks.Zip(ticks.Skip(1)).All(p => p.First.At < p.Second.At),
                $"Ticks from {from} to {to} at offset {offset} with at most {most}: {Texts(ticks)}");
        }
        Check(Charts.Days.SequenceEqual(["Mon", "Tue", "Wed", "Thu", "Fri", "Sat", "Sun"]) && !ReferenceEquals(Charts.Days, Charts.Days), "Seven days, Monday first");
    }

    private static void Trend()
    {
        int from = Monday + 14 * Hour, to = from + Day;
        // A reading a minute for a day, one of them a peak, and a second session after a ten-minute gap near the end.
        // The day has one midnight, four six-hour marks and eight three-hour marks: the most that 2, 5, and 8 or 12 ticks allow.
        // At 240 points a bucket is six minutes, so the gap leaves one bucket empty.
        var day = Every(60, from, to - 2 * Hour, i => i == 777 ? 9 : 1 + i % 2).Concat(Every(60, to - 2 * Hour + 600, to, i => 2, "b")).ToArray();
        foreach (var (columns, points, ticks) in new[] { (20, 20, 1), (54, 54, 4), (80, 80, 8), (400, 239, 8), (5, 20, 1), (1000, 239, 8) })
        {
            var shape = Charts.Trend(day, from, to, 0, 5, columns);
            var all = shape.Runs.SelectMany(r => r).ToArray();
            Check(all.Length == points, $"{columns} columns keep {points} points: {all.Length}");
            Check(shape.Axis.Ticks.Length == ticks, $"{columns} columns have {ticks} ticks: {shape.Axis.Ticks.Length}");
            Check(all.Count(p => p is { Running: 9 } && p.At == from + 777 * 60) == 1, $"Thinning to {columns} columns keeps the peak where it was");
            Check(shape.Runs.Length == 2 && shape.Runs[0][^1].At <= to - 2 * Hour && shape.Runs[1][0].At >= to - 2 * Hour + 600 &&
                all.Zip(all.Skip(1)).All(p => p.First.At < p.Second.At), $"Thinning to {columns} columns joins nothing across the gap");
            Check(shape is { Top: 10, Limit: 5, Caption: "1432 readings · gaps were not observed" } && shape.Axis.From == from && shape.Axis.To == to,
                $"Top, limit, caption and axis at {columns} columns: {shape.Top}, {shape.Caption}");
            Check(all.All(p => p.Running >= 2 || p.At == to - 2 * Hour), $"Each bucket keeps its busiest reading at {columns} columns");
        }

        // With no gap every bucket has a reading, so the cap of 240 points is met exactly.
        foreach (var (columns, points) in new[] { (239, 239), (240, 240), (241, 240), (400, 240) })
            Check(Charts.Trend(Every(60, from, to, i => 1), from, to, 0, 5, columns).Runs is [var run] && run.Length == points, $"{columns} columns keep {points} points of a day with no gap");

        // Ticks: a tenth of the columns, at least 2 and at most 12. Each window has one tick too many for the next lower count.
        string Ticks(int minutes, int columns, int start = 0) =>
            Texts(Charts.Trend(Every(60, from + start, from + minutes * 60, i => 1), from, from + minutes * 60, 0, 5, columns).Axis.Ticks);
        const string quarters = "14:00 14:15 14:30 14:45 15:00", fives = "14:00 14:05 14:10 14:15 14:20 14:25 14:30 14:35";
        foreach (var (minutes, columns, ticks) in new[] { (60, 5, "14:00 15:00"), (60, 20, "14:00 15:00"), (60, 49, "14:00 15:00"), (60, 54, quarters),
            (25, 54, "14:00 14:15"), (35, 80, fives), (40, 80, "14:00 14:15 14:30"), (55, 119, "14:00 14:15 14:30 14:45"),
            (55, 120, fives + " 14:40 14:45 14:50 14:55"), (60, 120, quarters), (60, 400, quarters) })
            Check(Ticks(minutes, columns) == ticks, $"Ticks for {minutes} minutes at {columns} columns: {Ticks(minutes, columns)}");
        Check(Ticks(55, 20, 300) == "14:15 14:45" && Ticks(55, 29, 300) == "14:15 14:45" && Ticks(55, 30, 300) == "14:15 14:30 14:45",
            "Readings from 14:05 to 14:55 have ticks at any width: " + Ticks(55, 20, 300));

        // Thinning keeps the highest value of each bucket, running or queued, so what sets Top is drawn. Then the most running, then the longest queue.
        Observation[] Flat(int running, int queued, params (int Minute, int Running, int Queued)[] odd) => [.. Enumerable.Range(0, 24 * 60 + 1).Select(i =>
            odd.Where(o => o.Minute == i).Select(o => new Observation(from + i * 60, "a", true, o.Running, o.Queued, 5))
                .DefaultIfEmpty(new(from + i * 60, "a", true, running, queued, 5)).First())];
        bool Kept(Observation[] readings, int minute, int top) => Charts.Trend(readings, from, to, 0, 5, 80) is { Runs: [{ Length: 80 } points] } shape &&
            shape.Top == top && points.Any(p => p.At == from + minute * 60);
        Check(Kept(Flat(5, 0, (700, 4, 40)), 700, 40), "A long queue beside busier readings is kept");
        Check(Kept(Flat(5, 0, (700, 5, 3)), 700, 5), "Of readings as busy, the longer queue is kept");
        Check(Kept(Flat(2, 5, (700, 5, 0)), 700, 5), "Of equal values, the running one is kept");

        // What splits a run: more than MaxGap seconds, another session, an incomplete reading, a repeated time.
        Observation At(int at, string session = "a", bool complete = true) => new(Monday + at, session, complete, 4, 2, 5);
        int[] Lengths(params Observation[] readings) => [.. Charts.Trend(readings, Monday, Monday + Hour, 0, 5, 80).Runs.Select(r => r.Length)];
        Check(Lengths(At(0), At(HistoryAnalysis.MaxGap), At(2 * HistoryAnalysis.MaxGap + 1)).SequenceEqual([2, 1]), "A gap longer than MaxGap splits runs");
        Check(Lengths(At(0), At(60, "b"), At(120, "b")).SequenceEqual([1, 2]), "A new session splits runs");
        Check(Lengths(At(0), At(60, complete: false), At(120)).SequenceEqual([1, 1]), "An incomplete reading is left out and splits runs");
        Check(Lengths(At(0), At(0), At(60)).SequenceEqual([1, 2]), "A repeated time splits runs, as in HistoryAnalysis");

        // The chart starts at the first reading in the period. Readings outside it are left out.
        var late = Charts.Trend([At(-60), At(0), At(2400), At(2460), At(Hour + 60)], Monday + 1, Monday + Hour, 0, 20, 80);
        Check(late.Axis.From == Monday + 2400 && late.Axis.To == Monday + Hour && late.Runs is [[{ Text: "00:40 · 4 running · 2 queued" }, _]] &&
            late is { Top: 20, Limit: 20, Caption: "2 readings" }, "Fit to the first reading; the limit sets the top when it is higher");
        Check(Charts.Trend([At(2400)], Monday, Monday + Hour, 19800, 0, 80).Runs[0][0].Text == "06:10 · 4 running · 2 queued", "The read-out is in local time");
        Check(Charts.Trend([At(Hour - 5)], Monday, Monday + Hour, 0, 0, 80) is { Caption: "1 reading", Top: 5 } last && last.Axis.From == Monday + Hour - 60,
            "A single reading at the end still has a minute of width");
        var nothing = Charts.Trend([At(60, complete: false)], Monday, Monday + Hour, 0, 0, 80);
        Check(nothing is { Runs.Length: 0, Top: 5, Limit: 0, Caption: "No readings in this period." } && nothing.Axis.From == Monday, "No readings");
        foreach (var (limit, running, top) in new[] { (5, 4, 5), (5, 5, 5), (5, 6, 10), (0, 11, 15), (20, 3, 20), (0, 0, 5) })
            Check(Charts.Trend([new(Monday, "a", true, running, 0, 5)], Monday, Monday + Hour, 0, limit, 80).Top == top, $"Top for limit {limit} and {running} running");
        Check(Charts.Trend([new(Monday, "a", true, 1, 7, 5)], Monday, Monday + Hour, 0, 5, 80).Top == 10, "A queue above the limit raises the top");
    }

    private static void Metrics()
    {
        string Show(CapacityHistory history) => string.Join(" | ", Charts.Metrics(history, "Macs").Select(m => $"{m.Title}: {m.Figure}, {m.Note}, {m.Tone}"));
        void Same(CapacityHistory history, string expected, string name) => Check(Show(history) == expected, $"{name}: {Show(history)}");
        Same(new(6000, 6000, 1080, 2, 720, 6, 100, []),
            "Time at or above limit: 18%, 18m of " + Words.Span(6000) + ", Warning | Full periods: 2, Longest 12m, Plain | Peak: 6, Macs at once, Plain", "Rated and full");
        Same(new(6000, 6000, 59, 1, 59, 5, 100, []),
            "Time at or above limit: <1%, <1m of " + Words.Span(6000) + ", Plain | Full periods: 1, Longest <1m, Plain | Peak: 5, Macs at once, Plain", "A share too small to round");
        Same(new(600, 600, 0, 0, 0, 3, 10, []), "Time at or above limit: 0%, None of 10m, Plain | Full periods: 0, Never full, Plain | Peak: 3, Macs at once, Plain", "Never full");
        Same(new(600, 0, 0, 0, 0, 3, 10, []), "Time at or above limit: —, No limit set, Muted | Full periods: —, No limit set, Muted | Peak: 3, Macs at once, Plain", "No limit");
        Same(new(0, 0, 0, 0, 0, 2, 1, []),
            "Time at or above limit: —, Not enough readings yet, Muted | Full periods: —, Not enough readings yet, Muted | Peak: 2, Macs at once, Plain", "One reading");
        Same(new(0, 0, 0, 0, 0, 0, 0, []),
            "Time at or above limit: —, Not enough readings yet, Muted | Full periods: —, Not enough readings yet, Muted | Peak: —, Not enough readings yet, Muted", "Nothing");
        Check(Charts.Metrics(new(600, 600, 599, 1, 599, 5, 10, []), "runners") is [{ Figure: "99%" }, _, { Note: "runners at once" }], "Shares round down; the noun is the caller's");
        Check(Charts.Metrics(new(6000, 6000, 599, 1, 599, 5, 100, []), "Macs")[0] is { Figure: "9%", Tone: Tone.Plain } &&
            Charts.Metrics(new(6000, 6000, 600, 1, 600, 5, 100, []), "Macs")[0] is { Figure: "10%", Tone: Tone.Warning }, "The share warns from a tenth");
    }

    private static void Busy()
    {
        // A reading a minute from `start` local time, one hour for each number given: the Macs are full for that many minutes of the hour.
        Observation[] Hours(int start, int offset, params int[] full) => [.. full.SelectMany((minutes, hour) => Enumerable.Range(0, 60)
            .Select(i => new Observation(start - offset + hour * Hour + i * 60, "a", true, i < minutes ? 5 : 2, 0, 5)))];
        foreach (int offset in new[] { 0, 19800, -12600 })
        {
            int start = Monday + 14 * Hour;
            // Six hours from Monday 14:00 local. One more reading closes the last hour, so each hour is watched for all of its 60 minutes.
            var cells = Charts.Busy([.. Hours(start, offset, 0, 3, 15, 33, 36, 60), new(start - offset + 6 * Hour, "a", true, 0, 0, 5)],
                start - offset, start - offset + 7 * Hour, offset);
            // The level is a number of this fixture's own making, so it is written the same way under every culture.
            string Cell(int hour) => FormattableString.Invariant($"{cells[hour].Level} {cells[hour].Text}");
            Check(cells.Length == 168 && cells.Select((c, i) => c.Day * 24 + c.Hour == i).All(same => same), "One cell an hour, Monday 00:00 first");
            string[] expected = ["0 Mon 14:00 · full 0% of the time", "1 Mon 15:00 · full 5% of the time", "2 Mon 16:00 · full 25% of the time",
                "3 Mon 17:00 · full 55% of the time", "4 Mon 18:00 · full 60% of the time", "4 Mon 19:00 · full 100% of the time"];
            for (int i = 0; i < expected.Length; i++)
                Check(Cell(14 + i) == expected[i], $"Busy level and text at offset {offset}: {Cell(14 + i)}");
            Check(Cell(13) == "-1 Mon 13:00 · not observed" && Cell(20) == "-1 Mon 20:00 · not observed" && Cell(167) == "-1 Sun 23:00 · not observed" &&
                cells.Count(c => c.Level >= 0) == 6, $"Hours that were not watched at offset {offset}");
        }
        // Thresholds: under 10%, 30% and 60% of an hour. A reading holds for the 60 s until the next.
        foreach (var (minutes, level, text) in new[] { (5, 1, "8%"), (6, 2, "10%"), (17, 2, "28%"), (18, 3, "30%"), (35, 3, "58%"), (36, 4, "60%") })
        {
            var cell = Charts.Busy([.. Hours(Monday, 0, minutes), new(Monday + Hour, "a", true, 0, 0, 5)], Monday, Monday + Hour, 0)[0];
            Check(cell.Level == level && cell.Text == $"Mon 00:00 · full {text} of the time", $"{minutes} full minutes in 60: {cell.Level} {cell.Text}");
        }
        var week = Charts.Busy([new(Monday + Day - 30, "a", true, 5, 0, 5), new(Monday + Day + 90, "a", true, 1, 0, 5),
            new(Monday + Day + 400, "a", true, 5, 0, 5), new(Monday + Day + 460, "b", true, 5, 0, 5),
            new(Monday + 2 * Day, "a", true, 5, 0, 0), new(Monday + 2 * Day + 60, "a", true, 5, 0, 0)], Monday, Monday + 7 * Day, 0);
        Check(week[23] is { Level: 4, Text: "Mon 23:00 · full 100% of the time" } && week[24] is { Level: 4, Text: "Tue 00:00 · full 100% of the time" },
            "A stretch across midnight is cut at the hour and counts in both days");
        Check(week[48].Level == -1 && week.Count(c => c.Level >= 0) == 2, "A gap, a new session and time with no limit are not observed");
        // The weekday is local too: Monday 22:00 UTC is Tuesday 03:30 in India and Monday 02:00 UTC is Sunday 22:30 in Newfoundland.
        Observation[] Two(int at, int limit = 5, int next = 5) => [new(at, "a", true, 5, 0, limit), new(at + 60, "a", true, 5, 0, next)];
        Check(Charts.Busy(Two(Monday + 22 * Hour), Monday, Monday + Day, 19800).Single(c => c.Level >= 0) is { Day: 1, Hour: 3, Text: "Tue 03:00 · full 100% of the time" } &&
            Charts.Busy(Two(Monday + 2 * Hour), Monday, Monday + Day, -12600).Single(c => c.Level >= 0).Text == "Sun 22:00 · full 100% of the time", "The day is the local day");
        // The limit and the count are the earlier reading's, which holds until the later one.
        Check(Charts.Busy(Two(Monday, 5, 0), Monday, Monday + Day, 0)[0].Level == 4 && Charts.Busy(Two(Monday, 5, 10), Monday, Monday + Day, 0)[0].Level == 4 &&
            Charts.Busy(Two(Monday, 0, 5), Monday, Monday + Day, 0)[0].Level == -1, "A stretch has the limit of the reading that starts it");
        Observation[] three = [new(Monday, "a", true, 5, 0, 5), new(Monday + 100, "a", true, 1, 0, 5), new(Monday + 200, "a", true, 1, 0, 5)];
        Check(Charts.Busy(three, Monday, Monday + 150, 0)[0].Text == "Mon 00:00 · full 66% of the time", "The end of the period clips a stretch");
        Observation[] broken = [three[0], new(Monday + 60, "a", false, 5, 0, 5), new(Monday + 120, "a", true, 1, 0, 5), new(Monday + 180, "a", true, 1, 0, 5)];
        Check(Charts.Busy(broken, Monday, Monday + Day, 0)[0].Text == "Mon 00:00 · full 0% of the time", "An incomplete reading ends the stretch before it");
        var folded = Charts.Busy([new(Monday, "a", true, 5, 0, 5), new(Monday + 60, "a", true, 5, 0, 5),
            new(Monday + 7 * Day, "a", true, 1, 0, 5), new(Monday + 7 * Day + 100, "a", true, 1, 0, 5)], Monday + 30, Monday + 8 * Day, 0);
        Check(folded[0] is { Level: 2, Text: "Mon 00:00 · full 23% of the time" }, "The same hour of two weeks is one cell, and the period clips it: " + folded[0].Text);
    }

    private static void Shares()
    {
        string Show((string Repository, int Seconds)[] used) => string.Join(" | ", Charts.Shares(used).Select(s => $"{s.Title} {s.Figure} {s.Permille}"));
        Check(Show([("b", 1200), ("a", 1200), ("c", 1200)]) == "a 20m 334 | b 20m 333 | c 20m 333", "Equal shares add up: " + Show([("b", 1200), ("a", 1200), ("c", 1200)]));
        (string, int)[] eight = [("one", 60), ("two", 600), ("three", 180), ("four", 240), ("five", 300), ("six", 120), ("seven", 60), ("two", 600), ("zero", 0)];
        // 2160 s in all. Rounded down the parts make 997; the three left over go to five (.89), then two and six (.56, earlier lines first).
        Check(Show(eight) == "two 20m 556 | five 5m 139 | four 4m 111 | three 3m 83 | six 2m 56 | Others 2m 55",
            "Five lines and the rest; the same repository twice is one line: " + Show(eight));
        Check(Show(eight[..6]) == "two 10m 400 | five 5m 200 | four 4m 160 | three 3m 120 | six 2m 80 | one 1m 40", "Six repositories need no Others line");
        Check(Show([]) == "" && Show([("a", 0), ("b", -5)]) == "" && Show([("a", 1)]) == "a <1m 1000", "Nothing used, and one repository");
        var random = new Random(7);
        for (int i = 0; i < 200; i++)
        {
            var used = Enumerable.Range(0, random.Next(1, 12)).Select(n => ($"r{n}", random.Next(1, 100000))).ToArray();
            var shares = Charts.Shares(used);
            Check(shares.Sum(s => s.Permille) == 1000 && shares.Length == Math.Min(6, used.Length) && shares.All(s => s.Permille >= 0), "Shares sum to 1000");
            var own = shares.Where(s => s.Title != "Others").ToArray();
            Check(own.Zip(own.Skip(1)).All(p => p.First.Permille >= p.Second.Permille - 1), "Shares are sorted by time");
        }
    }

    private static void Waits()
    {
        RunnerWait[] Of(string project, params int[] seconds) => [.. seconds.Select((s, i) => new RunnerWait("owner", i, project, RunnerWait.Mac, 0, s))];
        var waits = Charts.Waits([.. Of("Two", 600, 60), .. Of("Ten", 60, 120, 180, 240, 300, 360, 420, 480, 540, 3000), .. Of("One", 45), .. Of("Three", 900, 60, 300),
            .. Of("Also two", 120, 120)]);
        string Show(int i) => $"{waits[i].Title} {waits[i].Count} {waits[i].Median} {waits[i].Slow} {waits[i].Longest}";
        Check(waits.Length == 5 && Show(0) == "Ten 10 5m 9m " + Words.Span(3000), "Median, the 90th percentile and the longest: " + Show(0));
        Check(Show(1) == "Three 3 5m 15m 15m", "Three waits are enough for the 90th percentile: " + Show(1));
        Check(Show(2) == "Also two 2 2m – 2m" && Show(3) == "Two 2 5m – 10m" && Show(4) == "One 1 <1m – <1m",
            $"Fewer than three waits show a dash; most waits first, then by title: {Show(2)} | {Show(3)} | {Show(4)}");
        // A repository is an owner and a name. Two owners' "app" are two rows, told apart by the owner; a name on its own stays bare.
        RunnerWait By(string owner, string project, int seconds) => new(owner, 0, project, RunnerWait.Mac, 0, seconds);
        var same = Charts.Waits([By("one", "app", 60), By("two", "app", 120), By("two", "app", 120), By("two", "site", 60)]);
        Check(same is [("two/app", 2, "2m", "–", "2m"), ("one/app", 1, "1m", "–", "1m"), ("site", 1, "1m", "–", "1m")],
            "Two owners with the same repository name: " + string.Join(" | ", same.Select(w => $"{w.Title} {w.Count}")));
        Check(Charts.Waits([]).Length == 0, "No waits");
    }
}
