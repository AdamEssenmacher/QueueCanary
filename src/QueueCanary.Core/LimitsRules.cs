using System.Globalization;

namespace QueueCanary.Core;

/// The limits form as typed. Every field is text, so one rule validates it for every front end.
/// Macs and Hosted are the viewer's own limits. OtherMacs and OtherHosted are the second owner's, and may be blank.
public sealed record LimitsInput(Plan Plan, string Macs, string Hosted, string OtherMacs, string OtherHosted, bool IncludePublic);

/// Limits is null exactly when Problem is not empty. Normal is the input with its fields trimmed and a plan that agrees with them.
public sealed record LimitsCheck(ReferenceLimits? Limits, string Problem, LimitsInput Normal);

public static class LimitsRules
{
    /// Stands for the second owner's name in a problem. Core does not know the name; the view model puts it in.
    public const string Owner = "{owner}";
    private const int Most = 100000;
    private const string Numbers = "Enter whole numbers from 1 to 100,000", Order = "Macs can't exceed the total";

    /// The limits a plan comes with. Other has none.
    public static (int Macs, int Hosted) For(Plan plan) => plan switch
    {
        Plan.Free => (5, 20),
        Plan.Pro => (5, 40),
        _ => (0, 0)
    };

    /// The form after the user picks a plan: Free and Pro overwrite the two personal fields, Other leaves them.
    /// One draft cannot say whether the plan or a field was changed last, so the caller says it by calling this
    /// when the plan differs from the draft before. Check then keeps the plan.
    public static LimitsInput Choose(LimitsInput input, Plan plan) => plan == Plan.Other ? input with { Plan = plan }
        : input with { Plan = plan, Macs = Text(For(plan).Macs), Hosted = Text(For(plan).Hosted) };

    /// The form for saved limits. A saved plan that the numbers no longer match becomes Other.
    public static LimitsInput From(ReferenceLimits limits, Plan plan) => new(
        (limits.Macs, limits.Hosted) == For(plan) ? plan : Plan.Other, Text(limits.Macs), Text(limits.Hosted),
        limits.ContributorMacs > 0 ? Text(limits.ContributorMacs) : "", limits.ContributorHosted > 0 ? Text(limits.ContributorHosted) : "",
        limits.IncludePublic);

    /// Validates a draft. `other` says a second owner is shown. Without one, its two fields raise no problem,
    /// and a pair that is not valid counts as blank.
    public static LimitsCheck Check(LimitsInput input, bool other)
    {
        var normal = input with { Macs = input.Macs.Trim(), Hosted = input.Hosted.Trim(),
            OtherMacs = input.OtherMacs.Trim(), OtherHosted = input.OtherHosted.Trim() };
        int macs = Number(normal.Macs), hosted = Number(normal.Hosted);
        // The numbers are what is saved. A plan they do not match was edited away from, whether or not the edit is valid.
        if ((macs, hosted) != For(normal.Plan)) normal = normal with { Plan = Plan.Other };

        int otherMacs = Number(normal.OtherMacs), otherHosted = Number(normal.OtherHosted);
        // Blank is 0: that limit is not known. One known limit without the other is allowed.
        bool read = otherMacs >= 0 && otherHosted >= 0, pair = read && (otherHosted == 0 || otherMacs <= otherHosted);
        string problem = macs <= 0 || hosted <= 0 ? $"{Numbers}." : macs > hosted ? $"{Order}."
            : !other || pair ? "" : read ? $"{Order} for {Owner}." : $"{Numbers} for {Owner}.";
        if (problem.Length > 0) return new(null, problem, normal);

        var limits = pair ? new ReferenceLimits(macs, hosted, otherMacs, otherHosted, normal.IncludePublic)
            : new ReferenceLimits(macs, hosted, IncludePublic: normal.IncludePublic);
        return limits.Valid ? new(limits, "", normal) : new(null, $"{Numbers}.", normal);
    }

    /// 0 for a blank field, -1 for anything but ASCII digits that make 1 to 100,000.
    private static int Number(string text)
    {
        int value = 0;
        foreach (char c in text)
        {
            if (c is < '0' or > '9') return -1;
            value = value * 10 + (c - '0');
            if (value > Most) return -1;
        }
        return text.Length == 0 ? 0 : value == 0 ? -1 : value;
    }

    private static string Text(int value) => value.ToString(CultureInfo.InvariantCulture);
}
