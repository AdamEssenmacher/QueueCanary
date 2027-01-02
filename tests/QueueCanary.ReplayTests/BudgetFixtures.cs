using System.Globalization;
using QueueCanary.Core;

/// The request budget of docs/end-state.md, section 2.3.12: how often checks can run inside GitHub's hourly allowance.
/// Each case runs under three cultures, as the cases of WordsFixtures do, because the text is shown as it is.
[ReplayFixture]
internal static class BudgetFixtures
{
    private static void Check(bool condition, string description)
    {
        if (!condition) throw new InvalidOperationException(description);
    }

    // Allowance unknown, as before the first reading.
    private static BudgetPlan Plan(int watched, int owners = 1) => RequestBudget.For(watched, owners, -1, 0, 1000);

    public static void Run()
    {
        var before = CultureInfo.CurrentCulture;
        try
        {
            foreach (string culture in new[] { "", "tr-TR", "ar-SA" })
            {
                CultureInfo.CurrentCulture = new CultureInfo(culture);
                Cases();
            }
        }
        finally { CultureInfo.CurrentCulture = before; }
        Console.WriteLine("PASS request budget");
    }

    private static void Cases()
    {
        Check(RequestBudget.Hourly == 5000 && RequestBudget.PerCheck == 4 && RequestBudget.Background == 300, "The three budget constants");

        // One owner leaves (5000 - 300) * 60% = 2820 requests an hour for checks. A repository costs 480 an hour at 30 s.
        (int Watched, int Interval, int PerHour, bool Fits)[] cases =
        [
            (1, 30, 780, true), (4, 30, 2220, true), (10, 60, 2700, true), (25, 300, 1500, true), (60, 300, 3180, false),
            // The last count that fits each interval, and the first that does not.
            (5, 30, 2700, true), (6, 60, 1740, true), (11, 60, 2940, true), (12, 120, 1740, true),
            (23, 120, 3060, true), (24, 300, 1452, true), (58, 300, 3084, true), (59, 300, 3132, false),
        ];
        foreach (var (watched, interval, perHour, fits) in cases)
        {
            var plan = Plan(watched);
            Check(plan.Interval == interval && plan.PerHour == perHour && plan.Fits == fits,
                $"{watched} repositories: every {interval} s, {perHour} an hour, fits {fits}; got {plan.Interval}, {plan.PerHour}, {plan.Fits}");
        }

        Check(Plan(1).Text == "Watching 1 repository uses about 780 of GitHub's 5,000 requests an hour. Checks run every 30 seconds.", $"Text for one: {Plan(1).Text}");
        Check(Plan(10).Text == "Watching 10 repositories uses about 2,700 of GitHub's 5,000 requests an hour. Checks run every minute.", $"Text for ten: {Plan(10).Text}");
        Check(Plan(12).Text.EndsWith("Checks run every 2 minutes."), $"Text for twelve: {Plan(12).Text}");
        Check(Plan(25).Text == "Watching 25 repositories uses about 1,500 of GitHub's 5,000 requests an hour. Checks run every 5 minutes.", $"Text for 25: {Plan(25).Text}");
        Check(Plan(60).Text == "Watching 60 repositories uses about 3,180 of GitHub's 5,000 requests an hour. Checks run every 5 minutes. "
            + "That is too many to check every five minutes; watch fewer.", $"Text for sixty: {Plan(60).Text}");
        Check(Plan(0).Text.StartsWith("Watching 0 repositories uses about 300 of") && Plan(0).Interval == 30 && Plan(0).Fits, "Nothing watched still costs the background reads");
        Check(Plan(-3) == Plan(0), "A negative count is read as none");

        // Each owner's unwatched repositories cost Background, which leaves less for checks.
        Check(Plan(5, 2) is { Interval: 30, PerHour: 3000, Fits: true } && Plan(6, 2).Interval == 60, "Two owners leave 2640 an hour for checks");
        Check(Plan(1, 0).PerHour == 480 && Plan(1, -1) == Plan(1, 0), "No owner, no background reads");
        Check(Plan(55, 2) is { Interval: 300, Fits: true } && Plan(56, 2) is { Interval: 300, Fits: false }, "Two owners: 55 fit and 56 do not");
        Check(Plan(1, 40) is { Fits: false, Interval: 300 }, "Background reads alone can use the whole allowance");

        // Little left before the reset: the slowest interval, as the live pulse does today.
        var low = RequestBudget.For(4, 1, 900, 2200, 1000);
        Check(low is { Interval: 300, PerHour: 492, Fits: true }, $"Under a fifth of the allowance left slows checks: {low}");
        Check(low.Text == "Watching 4 repositories uses about 492 of GitHub's 5,000 requests an hour. Checks run every 5 minutes. "
            + "Little of this hour's allowance is left, so checks are slower until it resets.", $"Text when little is left: {low.Text}");
        Check(RequestBudget.For(4, 1, 0, 2200, 1000).Interval == 300, "Nothing left slows checks");
        Check(RequestBudget.For(4, 1, 999, 1001, 1000).Interval == 300 && RequestBudget.For(4, 1, 1000, 2200, 1000) == Plan(4), "The reserve is a fifth of the allowance");
        Check(RequestBudget.For(4, 1, 900, 1000, 1000) == Plan(4) && RequestBudget.For(4, 1, 900, 0, 1000) == Plan(4), "A reading from before the reset says nothing");
        Check(RequestBudget.For(10, 1, 900, 2200, 1000) is { Interval: 300, PerHour: 780 }, "Little left overrides the interval that would fit");
        var both = RequestBudget.For(60, 1, 900, 2200, 1000);
        Check(!both.Fits && both.Text.EndsWith("watch fewer.") && !both.Text.Contains("Little"), "Too many to watch is said before a low allowance");

        // Over every count: one of four intervals, never faster with more to watch, and the stated cost is the cost.
        for (int owners = 0; owners <= 3; owners++)
        {
            int room = (RequestBudget.Hourly - RequestBudget.Background * owners) * 6 / 10, last = 30;
            for (int watched = 0; watched <= 400; watched++)
            {
                var plan = Plan(watched, owners);
                int checks = watched * RequestBudget.PerCheck * (3600 / plan.Interval);
                Check(plan.Interval is 30 or 60 or 120 or 300 && plan.Interval >= last, $"{watched} repositories, {owners} owners: interval {plan.Interval} after {last}");
                Check(plan.PerHour == checks + RequestBudget.Background * owners, $"{watched} repositories, {owners} owners: {plan.PerHour} an hour");
                Check(plan.Fits == (checks <= room) && (plan.Fits || plan.Interval == 300), $"{watched} repositories, {owners} owners: fits {plan.Fits} with {checks} of {room}");
                Check(plan.Interval == 30 || watched * RequestBudget.PerCheck * (3600 / Faster(plan.Interval)) > room,
                    $"{watched} repositories, {owners} owners: {plan.Interval} s is the shortest interval that fits");
                Check(plan.Text.Contains("watch fewer") != plan.Fits, $"{watched} repositories, {owners} owners: the text says when they do not fit");
                last = plan.Interval;
            }
        }
        Check(Plan(int.MaxValue, int.MaxValue) is { PerHour: int.MaxValue, Fits: false, Interval: 300 }, "Absurd counts do not overflow");
    }

    private static int Faster(int interval) => interval switch { 300 => 120, 120 => 60, _ => 30 };
}
