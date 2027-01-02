using QueueCanary.GitHub;
using QueueCanary.App;
using QueueCanary.Core;

static void Check(bool condition, string description)
{
    if (!condition) throw new InvalidOperationException(description);
}

var session = new MonitorSession();
var initial = session.Sample.Current;
var selected = session.Jobs.Items.First();
Check(selected.Since == -480 && selected.Status == "Queued", "Initial longest wait");
Check(session.Projects.Items.Count(p => p.Watched) == 4, "Watchlist");
Check(session.History.Current.First().MinutesAgo == 1440, "Simulated history");
for (int second = 0; second < 60; second++)
{
    var sample = session.Sample.Current;
    var jobs = session.Jobs.Items.ToList();
    Check(sample.Second == second, "Clock");
    Check(jobs.Select(j => j.Key).Distinct().Count() == jobs.Count, "Unique keys");
    Check(sample.HostedRunning == (second < 15 ? 7 : 8), "Personal capacity");
    Check(sample.MacRunning == sample.HostedRunning - 3, "Personal Mac usage");
    Check(sample.HostedQueued == (second < 30 ? 6 : 5), "Self-hosted and contributor queues excluded");
    Check(sample.Waiting == (second < 30 ? 9 : second < 45 ? 8 : 7), "All watched queues");
    Check(jobs.Count(j => j.SelfHosted && j.Mac) == 2, "Self-hosted Mac labels");
    var plugin = session.Projects.Items.Single(p => p.Key == Replay.Plugin.Id);
    Check(plugin.Running == (second < 45 ? 0 : 1), "External owner");
    Check(plugin.Stale == (second is >= 50 and < 57), "Retained data and recovery");
    var oahu = session.Changes.Items.Single(c => c.Repository == Replay.Oahu.Id);
    Check(oahu is { Name: "#1093", Mine: true, Status: "Running" }, "OAHU workflows form one change");
    Check(jobs.Where(j => j.Repository == Replay.Oahu.Id).All(j => j.ChangeKey == oahu.Key), "Jobs link to their change");
    Check(oahu.Running + oahu.Queued == jobs.Count(j => j.ChangeKey == oahu.Key), "Change counts");
    Check(session.Changes.Items.Count == (second < 15 ? 4 : 5), "One change per demo project");
    Check(second < 15 || !session.Changes.Items.Single(c => c.Repository == Replay.Other.Id).Mine, "Schedule is not mine");
    var row = jobs.Single(j => j.Key == selected.Key);
    Check(row.Status == (second < 30 ? "Queued" : "Running"), "Selected job transitions");
    Check((jobs.IndexOf(row) == 0) == (second < 30), "Selected job moves");
    var expectedMood = second < 15 ? Mood.Working : second < 30 ? Mood.Waiting : second is >= 50 and < 57 ? Mood.Offline : Mood.Failed;
    Check(session.Bird.Current.Mood == expectedMood, $"Bird at {second}s");
    Check(session.Bird.Current.Text == expectedMood switch { Mood.Waiting => "Waiting 8m", Mood.Failed => "Peerless failed", _ => "" }, "Bird text");
    var attention = session.Attention.Items.Single(r => r.Key == oahu.Key);
    Check(second is < 15 or >= 50 and < 57 || attention.Reason.Contains("All 5 are busy: "), "Say what holds the Macs");
    var google = session.Jobs.Items.Where(j => j.Project == Replay.Google.Name).ToArray();
    if (second is < 50) Check(session.Attention.Items.Single(r => r.Key == google[0].ChangeKey).Time == $"{(second + 254) / 60}m", $"Times move between events at {second}s");
    session.Pulse();
}
Check(session.Sample.Current with { Tick = 0 } == initial, "Loop");
session.TogglePlayback();
session.Pulse();
Check(session.Sample.Current.Second == 0, "Paused");
foreach (int target in new[] { 15, 30, 45, 50, 57, 0 })
{
    session.Advance();
    Check(session.Sample.Current.Second == target && !session.Sample.Current.Playing, "Step while paused");
}
session.Advance();
session.Restart();
Check(session.Sample.Current.Second == 0, "Restart");
var job = Replay.At(0).First();
var selfHosted = job with { Id = "local", Runner = Runner.SelfHostedMac };
var external = job with { Id = "external", Project = Replay.Plugin };
Check(Usage.ForOwner([job, job, selfHosted, external], Replay.Owner) == new Usage(1, 1, 0, 0),
    "Duplicate, self-hosted and external running jobs do not inflate totals");
Console.WriteLine("PASS 60-second replay, owner isolation, stable keys, stale recovery and playback");

// Sessions belong to one thread, as in the app.
UiThread.Run(ActionsFixtures.Run);
UiThread.Run(ChangeFixtures.Run);
GlanceFixtures.Run();
GlanceRandom.Run();
UiThread.Run(OwnerFixtures.Run);
UiThread.Run(ProfileFixtures.Run);
HistoryFixtures.Run();
// Fixtures added since mark themselves with [ReplayFixture]; see ReplayFixture.cs. They are offline, so they run before any live read.
int marked = typeof(ReplayFixtureAttribute).Assembly.GetTypes().Count(t => t.IsDefined(typeof(ReplayFixtureAttribute), false));
Check(ReplayFixtures.RunAll() == marked && marked >= 2, "Every marked class in the assembly ran");
// Checked here and not in a fixture, so a runner that skipped fixtures or swallowed their failures cannot hide it.
Check(FixtureDiscovery.Passed == 1 && FixtureScan.Runs == 1, "Both sample fixtures ran once, and fixture discovery reached its end");
if (args.Contains("--live"))
{
    var api = new GitHubCli();
    var account = await GitHubAccount.ReadAsync(api, default);
    var profile = ProfileStore.InMemory().Load(account) ?? ProfileStore.Seed(account,
        await new OwnerDiscovery(api, TimeProvider.System).ListAsync(account.Login, account.Login, [], default));
    var feed = new ActionsFeed(api, TimeProvider.System);
    var watchlist = profile.Projects.Select(ProjectSample.Empty).ToArray();
    var result = await feed.RefreshAsync(account.Login, watchlist, default);
    Check(await GitHubAccount.ReadAsync(api, default) == account, "Account unchanged");
    foreach (var project in result)
    {
        Console.WriteLine($"{project.Project.Name} {project.Error} {project.Active.Length} active runs, {project.Jobs.Length} jobs, {project.Waiting.Length} waiting runs");
        var grouped = Change.Group(project.Project, project.Runs, project.Jobs, account.Login);
        Console.WriteLine($"  {project.Runs.Length} runs in {grouped.Length} changes, {grouped.Count(c => c.Mine)} mine");
        Check(project.Jobs.All(j => grouped.Count(c => c.Runs.Contains(j.RunId)) == 1), "Each live job has one change");
        foreach (var liveJob in project.Jobs.Where(j => j.Status != JobStatus.Completed).Take(10))
            Console.WriteLine($"{liveJob.Id} {liveJob.Status} {liveJob.Runner} {liveJob.Labels}");
    }
    Check(result.Length == watchlist.Length && result.All(p => p.Fresh), "All live reads succeeded");
    Check(result.All(p => p.Jobs.All(j => j.Url.StartsWith("https://github.com/"))), "GitHub job links");
    Console.WriteLine("PASS live GitHub CLI reads");
}
Console.WriteLine("PASS QueueCanary replay");
