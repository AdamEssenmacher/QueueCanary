using QueueCanary.Core;

namespace QueueCanary.App;

public static class Replay
{
    public const string Owner = "AdamEssenmacher";
    public static readonly Repository Oahu = new("oahu", Owner, "OAHU");
    public static readonly Repository Peerless = new("AdamE.Firestore.Peerless", Owner, "Peerless");
    public static readonly Repository Google = new("GoogleApisForiOSComponents", Owner, "GoogleApisForiOSComponents");
    public static readonly Repository Plugin = new("Plugin.Firebase", "TobiasBuchholz", "Plugin.Firebase");
    public static readonly Repository Other = new("sample-tools", Owner, "SampleTools", false);
    public static readonly IReadOnlyList<Repository> Projects = [Oahu, Peerless, Google, Plugin, Other];

    public static int Next(int second) => second switch
    {
        < 15 => 15, < 30 => 30, < 45 => 45, < 50 => 50, < 57 => 57, _ => 0
    };

    public static int StaleSeconds(int second) => second is >= 50 and < 57 ? second - 49 : 0;

    private const int StressRun = 106;

    /// OAHU's two workflows share a pull request. The other projects have one change each.
    /// The smoke test's extra push gains a pull request at 45s, which gives its change another key.
    public static IEnumerable<Workflow> Runs(IEnumerable<Job> jobs, int second = 0) => jobs.GroupBy(j => j.RunId).Select(g =>
    {
        var job = g.First();
        bool done = g.All(j => j.Status == JobStatus.Completed);
        var (trigger, title, number) = job.Project.Id switch
        {
            "oahu" => ("pull_request", "Host SwiftUI screens in AppKit", 1093),
            "Plugin.Firebase" => ("pull_request", "Update the iOS sample", 412),
            "sample-tools" => ("schedule", "Nightly tools", 0),
            "AdamE.Firestore.Peerless" => ("push", "Prepare the mobile preview", job.Run == StressRun && second >= 45 ? 27 : 0),
            _ => ("push", "Refresh Maps and Places bindings", 0)
        };
        return new Workflow(job.RunId, job.Attempt, job.Run, job.Workflow, job.Branch,
            done ? "completed" : "in_progress", !done ? "" : g.Any(j => j.Conclusion == "failure") ? "failure" : "success")
        {
            Created = g.Min(j => j.Since), Finished = done ? g.Max(j => j.End ?? 0) : 0,
            Origin = new(trigger, title, "demo", $"{job.Project.Owner}/{job.Project.Id}", Owner, number)
        };
    });

    /// Recent work that makes the demo's waits and estimates possible.
    internal static readonly PastWork Past = new(
        Enumerable.Range(0, PastWork.EnoughWaits).Select(i => new RunnerWait(Owner, i, "OAHU", RunnerWait.Mac, 0, i < 17 ? 180 : 494)),
        Enumerable.Range(0, PastWork.EnoughRuns).SelectMany(_ => new[] { (Plugin, "CI", "pull_request", 840), (Other, "Release", "schedule", 560) })
            .Select(x => (x.Item1, new Workflow(0, 1, 0, x.Item2, "", "completed", "success")
                { Created = 1, Finished = 1 + x.Item4, Origin = new(x.Item3) }, Array.Empty<Job>()))
        .Concat(Jobs(0, false).Where(j => j.Project == Oahu).SelectMany(job => Enumerable.Range(0, PastWork.EnoughRuns)
            .Select(_ => (Oahu, new Workflow(0, 1, 0, job.Workflow, job.Branch, "completed"),
                new[] { job with { Conclusion = "success", StartedAt = 0, End = job.Runner == Runner.Mac ? 960 : 780 } })))));

    public static IEnumerable<Job> At(int second, bool stress = false) =>
        Jobs(second, stress).Select(j => j with { RunId = j.Run, StartedAt = j.Status == JobStatus.Running ? j.Since : j.StartedAt });

    private static IEnumerable<Job> Jobs(int second, bool stress)
    {
        if (stress)
        {
            // A full table on every frame. Reorder real keyed rows on every event.
            for (var i = 0; i < (second >= 15 ? 83 : 84); i++)
            {
                int slot = (i + second) % 84;
                yield return new($"stress-{i}", Peerless, $"Fixture {i}", "Stress", "local", StressRun, 1,
                    Runner.Linux, "ubuntu-latest", JobStatus.Completed, -900 + slot, -800 + slot);
            }
        }
        // The job ID stays fixed when the runner picks up this matrix entry.
        string[] cases = ["3, unbound", "3, selected", "2, selected",
            "4, selected", "4, unbound", "5, selected", "5, unbound", "6, selected", "6, unbound"];
        for (int i = 0; i < cases.Length; i++)
        {
            bool promoted = i == 3 && second >= 30;
            yield return new($"mac-{i}", Oahu, $"Moves ({cases[i]})", "Mac validation", "macos",
                1824, 1, Runner.Mac, "xcode-27", i < 3 || promoted ? JobStatus.Running : JobStatus.Queued,
                promoted ? 30 : i < 3 ? -650 + i * 42 : -480 + (i - 3) * 34);
        }
        string[] linux = ["Compose", "API 28", "API 36"];
        for (int i = 0; i < linux.Length; i++)
            yield return new($"linux-{i}", Oahu, $"Android · {linux[i]}", "Android CI", "macos", 1825, 1,
                Runner.Linux, "ubuntu-latest", JobStatus.Running, -329 + i * 61);

        yield return new("peer", Peerless, "Mobile preview candidate", "Preview", "main", 321, 2,
            Runner.Mac, "xcode-27", second < 30 ? JobStatus.Running : JobStatus.Completed,
            -296, second < 30 ? null : 30, Conclusion: second < 30 ? "" : "failure", StartedAt: -296);

        foreach (var api in new[] { "Maps", "Places" })
            yield return new(api, Google, $"{api} validation", "Validate bindings", "main", 702, 1,
                Runner.SelfHostedMac, "self-hosted, macOS, ARM64, xcode-27.3", JobStatus.Queued,
                api == "Maps" ? -254 : -221);

        yield return new("plugin", Plugin, "Build iOS", "CI", "PR #412", 950, 1,
            Runner.Mac, "xcode-27", second < 45 ? JobStatus.Queued : JobStatus.Running, second < 45 ? -138 : 45);

        if (second >= 15)
            yield return new("other", Other, "Package tools", "Release", "main", 78, 1,
                Runner.Mac, "macos-latest", JobStatus.Running, 15);
    }

    // A reproducible pre-roll. The live endpoint always comes from the job reducer.
    internal static IEnumerable<Reading> History()
    {
        for (int minutes = 1440; minutes > 0; minutes -= minutes > 60 ? 15 : 1)
        {
            double wave = Math.Sin(minutes * 0.21) + Math.Cos(minutes * 0.49);
            int mac = Math.Clamp((int)Math.Round(3 + wave), 0, 5);
            int linux = (int)Math.Round(4 + 2 * Math.Sin(minutes * 0.29));
            int queued = Math.Max(0, (int)Math.Round(3 + 2 * wave + Math.Cos(minutes * 0.1)));
            yield return new(minutes, mac + linux, mac, queued, Math.Max(0, queued - 1));
        }
    }
}
