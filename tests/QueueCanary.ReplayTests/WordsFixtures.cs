using System.Globalization;
using QueueCanary.Core;

/// The shared wording and status looks, at fixed times. Each case runs under three cultures,
/// because a rule that read the machine's language or calendar would say something else on another machine.
[ReplayFixture]
internal static class WordsFixtures
{
    private const int Hour = 3600, Day = 86400;

    private static void Check(bool condition, string description)
    {
        if (!condition) throw new InvalidOperationException(description);
    }

    private static void Same(string got, string expected, string what) =>
        Check(got == expected, $"{what} gives \"{got}\", expected \"{expected}\" ({CultureInfo.CurrentCulture.Name})");

    private static int At(int year, int month, int day, int hour, int minute) =>
        (int)new DateTimeOffset(year, month, day, hour, minute, 0, TimeSpan.Zero).ToUnixTimeSeconds();

    public static void Run()
    {
        var before = CultureInfo.CurrentCulture;
        try
        {
            // Turkish upper-cases "i" to a dotted capital, and Saudi Arabia's default calendar is not Gregorian.
            foreach (string culture in new[] { "", "tr-TR", "ar-SA" })
            {
                CultureInfo.CurrentCulture = new CultureInfo(culture);
                Times();
                Days();
                Statuses();
                Readouts();
                Appearances();
            }
        }
        finally { CultureInfo.CurrentCulture = before; }
        Console.WriteLine("PASS words");
    }

    private static void Times()
    {
        foreach (var (seconds, text) in new[] { (0, "<1m"), (59, "<1m"), (60, "1m"), (480, "8m"), (3599, "59m"), (3600, "1h"), (3660, "1h 1m"),
            (3900, "1h 5m"), (86399, "23h 59m"), (86400, "1d"), (90000, "1d 1h"), (2 * Day + 3 * Hour + 59 * 60, "2d 3h"), (-5, "<1m"), (int.MinValue, "<1m") })
        {
            Same(Words.Span(seconds), text, $"Span({seconds})");
            Same(Glance.Duration(seconds), text, $"Glance.Duration({seconds})");
        }

        Same(Words.Elapsed(100, 580), "8m", "Elapsed");
        Same(Words.Elapsed(580, 100), "<1m", "Elapsed from a start that is still ahead");
        Same(Words.Elapsed(int.MinValue, int.MaxValue), Words.Span(int.MaxValue), "Elapsed over the whole range");

        foreach (var (n, text) in new[] { (0, "0 jobs"), (1, "1 job"), (2, "2 jobs") }) Same(Words.Count(n, "job"), text, $"Count({n})");
        foreach (var (noun, text) in new[] { ("repository", "2 repositories"), ("branch", "2 branches"), ("day", "2 days"), ("Mac", "2 Macs"),
            ("status", "2 statuses"), ("box", "2 boxes"), ("push", "2 pushes"), ("check", "2 checks") })
            Same(Words.Count(2, noun), text, $"Count of {noun}");
        Same(Words.Count(1, "repository"), "1 repository", "Count of one repository");
    }

    private static void Days()
    {
        int night = At(2026, 12, 12, 0, 30);
        Same(Words.Clock(night, -Hour), "23:30", "Clock at a negative offset across midnight");
        Same(Words.Clock(night, 0), "00:30", "Clock in UTC");
        Same(Words.Clock(night, 5 * Hour + 1800), "06:00", "Clock at a half-hour offset");
        Same(Words.Clock(At(2026, 12, 12, 14, 5), 0), "14:05", "Clock in the afternoon");
        Same(Words.Clock(At(2026, 12, 12, 23, 59), 60), "00:00", "Clock at a positive offset across midnight");
        // The demo counts seconds from zero, and its history starts before that.
        Same(Words.Clock(-480, 0), "23:52", "Clock before the epoch");
        Same(Words.Clock(0, 0), "00:00", "Clock at the epoch");

        // 12 December 2026 is a Saturday.
        int now = At(2026, 12, 12, 12, 0);
        Same(Words.Day(At(2026, 12, 12, 0, 0), now, 0), "today", "Day at the start of today");
        Same(Words.Day(now + 60, now, 0), "today", "Day a minute ahead");
        Same(Words.Day(At(2026, 12, 11, 23, 0), now, 0), "yesterday", "Day late yesterday");
        Same(Words.Day(At(2026, 12, 11, 23, 0), now, 2 * Hour), "today", "Day late yesterday, seen two hours east");
        Same(Words.Day(At(2026, 12, 12, 0, 30), now, -Hour), "yesterday", "Day early today, seen one hour west");
        // The offset moves now as well: 23:30 UTC on the 12th is already the 13th one hour east.
        Same(Words.Day(At(2026, 12, 12, 10, 0), At(2026, 12, 12, 23, 30), Hour), "yesterday", "Day this morning, seen late and one hour east");
        Same(Words.Day(At(2026, 12, 12, 10, 0), At(2026, 12, 13, 0, 30), -Hour), "today", "Day yesterday morning, seen early and one hour west");
        Same(Words.Day(At(2026, 12, 10, 12, 0), now, 0), "Thu", "Day two days back");
        Same(Words.Day(At(2026, 12, 7, 10, 0), now, 0), "Mon", "Day five days back");
        Same(Words.Day(At(2026, 12, 6, 10, 0), now, 0), "Sun", "Day six days back");
        Same(Words.Day(At(2026, 12, 5, 10, 0), now, 0), "5 Dec", "Day a week back");
        Same(Words.Day(At(2025, 12, 12, 10, 0), now, 0), "12 Dec", "Day a year back");
        Same(Words.Day(At(2026, 12, 13, 0, 0), now, 0), "13 Dec", "Day tomorrow");
        Same(Words.Day(At(2024, 2, 29, 12, 0), now, 0), "29 Feb", "Day in a leap year");
        Same(Words.Day(0, 0, 0), "today", "Day at the epoch");
        Same(Words.Day(-1, 0, 0), "yesterday", "Day a second before the epoch");
        Same(Words.Day(-3 * Day, 0, 0), "Mon", "Day three days before the epoch, a Thursday");
        Same(Words.Day(-7 * Day, 0, 0), "25 Dec", "Day a week before the epoch");
    }

    private static void Statuses()
    {
        foreach (var (status, result, text) in new[]
        {
            (JobStatus.Queued, "", "Queued"), (JobStatus.Running, "", "Running"), (JobStatus.Waiting, "", "Waiting for approval"),
            (JobStatus.Pending, "", "Held by a concurrency group"), (JobStatus.Requested, "", "Requested"),
            (JobStatus.Completed, "success", "Passed"), (JobStatus.Completed, "failure", "Failed"), (JobStatus.Completed, "cancelled", "Cancelled"),
            (JobStatus.Completed, "skipped", "Skipped"), (JobStatus.Completed, "timed_out", "Timed out"),
            // Anything else is GitHub's own word, made readable.
            (JobStatus.Completed, "neutral", "Neutral"), (JobStatus.Completed, "startup_failure", "Startup failure"),
            (JobStatus.Other, "in_progress", "In progress"), (JobStatus.Other, "_", "Unknown"),
            // The demo's finished jobs carry no result, and a status word must never be empty.
            (JobStatus.Completed, "", "Finished"), (JobStatus.Other, "", "Unknown"),
            // A result only counts once the job has finished.
            (JobStatus.Queued, "failure", "Queued")
        })
            Same(Words.Status(status, result), text, $"Status({status}, \"{result}\")");
        Check(Enum.GetValues<JobStatus>().All(status => Words.Status(status, "").Length > 0), "Every job status has a word");

        foreach (var (runner, labels, text) in new (Runner, string[], string)[]
        {
            (Runner.Mac, ["xcode-27"], "macOS"), (Runner.Linux, ["ubuntu-latest"], "Linux"), (Runner.Windows, ["windows-latest"], "Windows"),
            (Runner.SelfHosted, ["a", "b"], "Self-hosted · a, b"), (Runner.SelfHosted, ["self-hosted", "linux", "x64"], "Self-hosted · linux, x64"),
            (Runner.SelfHostedMac, ["Self-Hosted", " macOS", "ARM64 ", ""], "Self-hosted · macOS, ARM64"),
            (Runner.SelfHosted, ["self-hosted"], "Self-hosted"), (Runner.SelfHosted, [], "Self-hosted"),
            // A hosted image off the short list, a larger runner or a group: the labels are all there is to say.
            (Runner.Unknown, ["ubuntu-26.04"], "ubuntu-26.04"), (Runner.Unknown, ["big-runner", " gpu ", ""], "big-runner, gpu"),
            (Runner.Unknown, [], "Unknown"), (Runner.Unknown, ["", " "], "Unknown")
        })
            Same(Words.Runner(runner, labels), text, $"Runner({runner}, {string.Join("+", labels)})");
    }

    private static void Readouts()
    {
        const int now = 1_000_000;
        string Fresh(bool demo = false, bool playing = false, bool refreshing = false, int updated = now - 180, int retry = 0) =>
            Words.Freshness(demo, playing, refreshing, updated, retry, now);
        Same(Fresh(demo: true, playing: true), "Demo", "Freshness in the demo");
        Same(Fresh(demo: true), "Demo paused", "Freshness in the paused demo");
        Same(Fresh(demo: true, playing: true, refreshing: true, updated: 0, retry: now + 120), "Demo", "Freshness in the demo, whatever else is set");
        Same(Fresh(refreshing: true), "Checking…", "Freshness while checking");
        Same(Fresh(refreshing: true, retry: now + 120), "Checking…", "Freshness while checking ahead of a planned try");
        Same(Fresh(updated: 0), "Not checked yet", "Freshness before the first reading");
        Same(Fresh(updated: now), "Updated just now", "Freshness at once");
        Same(Fresh(updated: now - 59), "Updated just now", "Freshness after 59 seconds");
        Same(Fresh(updated: now + 30), "Updated just now", "Freshness with a reading from ahead");
        Same(Fresh(updated: now - 60), "Updated 1m ago", "Freshness after a minute");
        Same(Fresh(updated: now - 2 * Hour), "Updated 2h ago", "Freshness after two hours");
        Same(Fresh(retry: now + 120), "Updated 3m ago · next try in 2m", "Freshness with a next try");
        Same(Fresh(updated: 0, retry: now + 20), "Not checked yet · next try in <1m", "Freshness before the first reading, with a next try");
        Same(Fresh(updated: now - 10, retry: now + 90), "Updated just now · next try in 1m", "Freshness at once, with a next try");
        Same(Fresh(retry: now), "Updated 3m ago", "Freshness when the next try is due now");
        Same(Fresh(retry: now - 60), "Updated 3m ago", "Freshness when the next try has passed");

        Check(Words.Meter(3, 5, false, "Macs") == ("Unknown", Tone.Muted), "Meter with an unknown count");
        Check(Words.Meter(3, 0, false, "Macs") == ("Unknown", Tone.Muted), "Meter with an unknown count and an unknown limit");
        Check(Words.Meter(5, 5, false, "Macs") == ("Unknown", Tone.Muted), "Meter with an unknown count that would be full");
        Check(Words.Meter(3, 0, true, "Macs") == ("3 running", Tone.Plain), "Meter with an unknown limit");
        Check(Words.Meter(5, 5, true, "Macs") == ("Full", Tone.Warning), "Meter at its limit");
        Check(Words.Meter(6, 5, true, "Macs") == ("Full", Tone.Warning), "Meter over its limit");
        Check(Words.Meter(4, 5, true, "Macs") == ("4 of 5 Macs", Tone.Plain), "Meter below its limit");
        Check(Words.Meter(0, 20, true, "hosted runners") == ("0 of 20 hosted runners", Tone.Plain), "Meter with nothing running");

        Same(Words.Coverage(5, 5), "5 repositories checked", "Coverage of all");
        Same(Words.Coverage(3, 5), "3 of 5 repositories checked", "Coverage of some");
        Same(Words.Coverage(1, 5), "1 of 5 repositories checked", "Coverage of one of several");
        Same(Words.Coverage(1, 1), "1 repository checked", "Coverage of the only one");
        Same(Words.Coverage(0, 5), "No repositories checked yet", "Coverage of none");
        Same(Words.Coverage(0, 0), "No repositories checked yet", "Coverage with nothing to check");
    }

    private static void Appearances()
    {
        foreach (var (status, result, glyph, tone) in new[]
        {
            (JobStatus.Queued, "", Glyph.Clock, Tone.Warning), (JobStatus.Running, "", Glyph.Play, Tone.Active),
            (JobStatus.Waiting, "", Glyph.Hourglass, Tone.Muted), (JobStatus.Pending, "", Glyph.Hourglass, Tone.Muted),
            (JobStatus.Requested, "", Glyph.Hourglass, Tone.Muted), (JobStatus.Other, "in_progress", Glyph.Hourglass, Tone.Muted),
            (JobStatus.Completed, "success", Glyph.Check, Tone.Good), (JobStatus.Completed, "", Glyph.Check, Tone.Good),
            (JobStatus.Completed, "failure", Glyph.Cross, Tone.Bad), (JobStatus.Completed, "timed_out", Glyph.Cross, Tone.Bad),
            (JobStatus.Completed, "startup_failure", Glyph.Cross, Tone.Bad), (JobStatus.Completed, "cancelled", Glyph.Slash, Tone.Muted),
            (JobStatus.Completed, "skipped", Glyph.Minus, Tone.Muted), (JobStatus.Completed, "neutral", Glyph.Minus, Tone.Muted),
            // A result only counts once the job has finished.
            (JobStatus.Running, "failure", Glyph.Play, Tone.Active), (JobStatus.Queued, "failure", Glyph.Clock, Tone.Warning),
            (JobStatus.Waiting, "failure", Glyph.Hourglass, Tone.Muted), (JobStatus.Running, "success", Glyph.Play, Tone.Active)
        })
            Check(Looks.Of(status, result) == (glyph, tone), $"Look of a job that is {status} \"{result}\"");

        foreach (var (status, glyph, tone) in new[]
        {
            (ChangeStatus.Failed, Glyph.Cross, Tone.Bad), (ChangeStatus.Queued, Glyph.Clock, Tone.Warning),
            (ChangeStatus.Waiting, Glyph.Hourglass, Tone.Muted), (ChangeStatus.Running, Glyph.Play, Tone.Active),
            (ChangeStatus.Cancelled, Glyph.Slash, Tone.Muted), (ChangeStatus.Passed, Glyph.Check, Tone.Good),
            (ChangeStatus.Skipped, Glyph.Minus, Tone.Muted)
        })
            Check(Looks.Of(status) == (glyph, tone), $"Look of a change that is {status}");

        // A section that is not folded decides alone, whatever the change's status.
        foreach (var status in Enum.GetValues<ChangeStatus>())
        {
            Check(Looks.Of(GlanceSection.NeedsYou, status) == (Glyph.Hand, Tone.Warning), $"Look of a row that needs you, {status}");
            Check(Looks.Of(GlanceSection.Waiting, status) == (Glyph.Clock, Tone.Warning), $"Look of a waiting row, {status}");
            Check(Looks.Of(GlanceSection.Failed, status) == (Glyph.Cross, Tone.Bad), $"Look of a failed row, {status}");
            Check(Looks.Of(GlanceSection.Running, status) == (Glyph.Play, Tone.Active), $"Look of a running row, {status}");
            var folded = status switch { ChangeStatus.Passed => Glyph.Check, ChangeStatus.Running => Glyph.Play, _ => Glyph.Minus };
            Check(Looks.Of(GlanceSection.Folded, status) == (folded, Tone.Muted), $"Look of a folded row, {status}");
        }
    }
}
