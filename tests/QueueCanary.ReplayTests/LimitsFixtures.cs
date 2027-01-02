using QueueCanary.Core;

/// The limits form: what a field may hold, how the plan and the numbers stay in step, and the second owner's fields.
[ReplayFixture]
internal static class LimitsFixtures
{
    private const string Numbers = "Enter whole numbers from 1 to 100,000.", Order = "Macs can't exceed the total.";

    private static void Check(bool condition, string description)
    {
        if (!condition) throw new InvalidOperationException(description);
    }

    private static LimitsInput Form(string macs, string hosted, string otherMacs = "", string otherHosted = "", Plan plan = Plan.Other) =>
        new(plan, macs, hosted, otherMacs, otherHosted, false);

    public static void Run()
    {
        // Blank, zero, negative, decimal, 100001, spaces, digits that are not ASCII, and other ways to write a number.
        string[] refused = ["", "0", "000", "-1", "+5", "1.5", "1,000", "1e3", "100001", "99999999999999999999", "   ", "1 0", "٣", "３", "5x"];
        foreach (string text in refused)
        {
            foreach (var form in new[] { Form(text, "20"), Form("5", text) })
            {
                var bad = LimitsRules.Check(form, false);
                Check(bad is { Limits: null, Problem: Numbers }, $"A personal field holding '{text}' is refused");
            }
            if (text.Trim().Length == 0) continue;
            foreach (var form in new[] { Form("5", "20", text, "9"), Form("5", "20", "3", text) })
                Check(LimitsRules.Check(form, true) is { Limits: null, Problem: "Enter whole numbers from 1 to 100,000 for {owner}." },
                    $"A second-owner field holding '{text}' is refused");
        }
        Check(LimitsRules.Owner == "{owner}", "The second owner's name has one placeholder");

        var edges = LimitsRules.Check(Form("1", "100000"), false);
        Check(edges is { Problem: "", Limits: { Macs: 1, Hosted: 100000, Valid: true } }, "1 and 100,000 are the ends of the range");
        var padded = LimitsRules.Check(Form(" 5 ", "\t020\n", " 3", "9 "), true);
        Check(padded is { Problem: "", Limits: { Macs: 5, Hosted: 20, ContributorMacs: 3, ContributorHosted: 9 } } &&
            padded.Normal == Form("5", "020", "3", "9"), "Fields are trimmed, and only trimmed, before they are read");

        Check(LimitsRules.Check(Form("21", "20"), false) is { Limits: null, Problem: Order }, "Macs above the total");
        Check(LimitsRules.Check(Form("20", "20"), false).Limits is { Macs: 20, Hosted: 20 }, "Macs may equal the total");
        Check(LimitsRules.Check(Form("x", "20", "9", "3"), true).Problem == Numbers &&
            LimitsRules.Check(Form("21", "20", "x", "3"), true).Problem == Order, "The first problem that applies is the one shown");

        // Plan presets. Choosing Free or Pro overwrites the two personal fields and nothing else.
        Check(LimitsRules.For(Plan.Free) == (5, 20) && LimitsRules.For(Plan.Pro) == (5, 40) && LimitsRules.For(Plan.Other) == (0, 0), "Plan presets");
        var custom = new LimitsInput(Plan.Other, "8", "30", "2", "", true);
        foreach (var plan in new[] { Plan.Free, Plan.Pro })
        {
            var (macs, hosted) = LimitsRules.For(plan);
            var chosen = LimitsRules.Choose(custom, plan);
            Check(chosen == custom with { Plan = plan, Macs = $"{macs}", Hosted = $"{hosted}" }, $"Choosing {plan} overwrites the personal fields");
            var kept = LimitsRules.Check(chosen, true);
            Check(kept.Normal == chosen && kept.Limits == new ReferenceLimits(macs, hosted, 2, 0, true), $"{plan} is kept while its numbers stand");
        }
        Check(LimitsRules.Choose(LimitsRules.Choose(custom, Plan.Pro), Plan.Other) == custom with { Macs = "5", Hosted = "40" },
            "Choosing Other leaves the fields as they are");

        // Editing either personal field switches the plan to Other, valid or not. The second owner's fields do not.
        Check(LimitsRules.Check(Form("8", "20", plan: Plan.Free), false) is { Normal.Plan: Plan.Other, Limits: { Macs: 8, Hosted: 20 } },
            "Editing Macs under Free gives Other");
        Check(LimitsRules.Check(Form("5", "41", plan: Plan.Pro), false) is { Normal.Plan: Plan.Other, Limits.Hosted: 41 },
            "Editing the total under Pro gives Other");
        Check(LimitsRules.Check(Form("5", "20", plan: Plan.Pro), false).Normal.Plan == Plan.Other, "Free's numbers are not Pro");
        Check(LimitsRules.Check(Form("", "20", plan: Plan.Free), false) is { Normal.Plan: Plan.Other, Problem: Numbers },
            "An edit that is not valid yet still leaves the plan");
        Check(LimitsRules.Check(Form(" 05", "20 ", "3", "9", Plan.Free), true).Normal.Plan == Plan.Free,
            "The plan follows the numbers, not how they are typed, and not the second owner");

        // Saved limits to a form and back.
        ReferenceLimits[] saved = [new(), new(5, 40), new(8, 30), new(1, 1, 100000, 100000), new(5, 20, 3, 0), new(5, 20, 0, 9, true),
            new(12, 100000, 4, 4, true)];
        foreach (var limits in saved)
            foreach (var plan in Enum.GetValues<Plan>())
            {
                var form = LimitsRules.From(limits, plan);
                Check(limits.Valid && form.Plan == ((limits.Macs, limits.Hosted) == LimitsRules.For(plan) ? plan : Plan.Other),
                    $"A saved plan stays only while the saved numbers match it: {limits} as {plan}");
                var back = LimitsRules.Check(form, true);
                Check(back.Problem == "" && back.Limits == limits && back.Normal == form, $"Round trip of {limits} as {plan}");
                Check(LimitsRules.Check(form, false).Limits == limits, $"Saved limits of a second owner that is not shown are kept: {limits}");
            }
        Check(LimitsRules.From(new(5, 20, 0, 9), Plan.Free) == new LimitsInput(Plan.Free, "5", "20", "", "9", false), "An unknown limit is a blank field");

        // The second owner: blank means not known, and one field may be blank.
        Check(LimitsRules.Check(Form("5", "20"), true).Limits == new ReferenceLimits(), "Both blank");
        Check(LimitsRules.Check(Form("5", "20", "3"), true).Limits == new ReferenceLimits(5, 20, 3), "Only Macs filled");
        Check(LimitsRules.Check(Form("5", "20", " ", "9"), true).Limits == new ReferenceLimits(5, 20, 0, 9), "Only the total filled");
        Check(LimitsRules.Check(Form("5", "20", "9", "9"), true).Limits == new ReferenceLimits(5, 20, 9, 9), "Both filled");
        Check(LimitsRules.Check(Form("5", "20", "10", "9"), true) is { Limits: null, Problem: "Macs can't exceed the total for {owner}." },
            "The second owner's Macs above its total");
        // With no second owner on screen, its fields cannot be fixed, so they raise nothing and a bad pair is dropped.
        foreach (var hidden in new[] { Form("5", "20", "10", "9"), Form("5", "20", "x", "9"), Form("5", "20", "3", "0") })
            Check(LimitsRules.Check(hidden, false) is { Problem: "" } quiet && quiet.Limits == new ReferenceLimits(), $"Hidden fields raise no problem: {hidden}");

        Check(LimitsRules.Check(custom, true).Limits is { IncludePublic: true, Valid: true }, "The public switch is carried");
        Console.WriteLine("PASS limits form");
    }
}
