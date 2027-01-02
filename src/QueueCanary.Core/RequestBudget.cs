using System.Globalization;
using static System.FormattableString;

namespace QueueCanary.Core;

/// What watching costs. PerHour is requests an hour at Interval, background reads included. Interval is seconds between checks
/// while the app is on screen. Fits is false when even a check every five minutes asks for more than the share kept for checks.
public sealed record BudgetPlan(int PerHour, int Interval, string Text, bool Fits);

/// How often the watched repositories can be checked inside GitHub's hourly request allowance.
public static class RequestBudget
{
    /// Hourly is GitHub's allowance for one account. PerCheck is what one check of one watched repository costs.
    /// Background is what one owner's unwatched repositories cost in an hour.
    public const int Hourly = 5000, PerCheck = 4, Background = 300;

    // Checks may use this share of what Background leaves. The rest is for opening the app elsewhere and for reads started by hand.
    private const int SharePercent = 60;
    private static readonly int[] Intervals = [30, 60, 120, 300];

    /// The plan for `watched` repositories of `owners` owners. `remaining` is what GitHub says is left until `reset`;
    /// a negative number means it is not known.
    public static BudgetPlan For(int watched, int owners, int remaining, int reset, int now)
    {
        watched = Math.Max(watched, 0);
        long background = (long)Background * Math.Max(owners, 0);
        long room = Math.Max(Hourly - background, 0) * SharePercent / 100;
        long Cost(int interval) => (long)watched * PerCheck * (3600 / interval);

        int slowest = Intervals[^1];
        bool fits = Cost(slowest) <= room;
        int interval = Intervals.FirstOrDefault(i => Cost(i) <= room, slowest);
        // The same reserve as ApiBudget.Low: under a fifth of the allowance, checks slow down until GitHub resets it.
        bool low = remaining >= 0 && reset > now && remaining < Math.Max(100, Hourly / 5);
        if (low) interval = slowest;

        int perHour = (int)Math.Min(Cost(interval) + background, int.MaxValue);
        string text = $"Watching {Words.Count(watched, "repository")} uses about {Number(perHour)} of GitHub's "
            + $"{Number(Hourly)} requests an hour. Checks run every {Every(interval)}.";
        if (!fits) text += " That is too many to check every five minutes; watch fewer.";
        else if (low) text += " Little of this hour's allowance is left, so checks are slower until it resets.";
        return new(perHour, interval, text, fits);
    }

    private static string Number(int value) => value.ToString("N0", CultureInfo.InvariantCulture);

    private static string Every(int seconds) => seconds < 60 ? Invariant($"{seconds} seconds") : seconds == 60 ? "minute" : Invariant($"{seconds / 60} minutes");
}
