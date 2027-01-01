namespace QueueCanary.Core;

/// What recent work says about how long things take. Says nothing when there is too little of it.
public sealed class PastWork
{
    public const int EnoughWaits = 20, EnoughRuns = 5, ShortestLongWait = 300, DefaultLongWait = 600;
    public static PastWork None { get; } = new([], []);

    private readonly Dictionary<(string Owner, string Kind), int> usual;
    private readonly Dictionary<(string Repository, string Workflow, string Name), int> lengths = [];

    public PastWork(IEnumerable<RunnerWait> waits, IEnumerable<(Repository Project, Workflow Run, Job[] Jobs)> finished)
    {
        usual = waits.GroupBy(w => (w.Owner, w.Kind)).Where(g => g.Count() >= EnoughWaits).ToDictionary(g => g.Key, g =>
        {
            var sorted = g.Select(w => w.Seconds).Order().ToArray();
            return Math.Max(ShortestLongWait, sorted[(int)Math.Ceiling(0.9 * sorted.Length) - 1]);
        });
        // A rerun keeps its first creation time, and a failed or cancelled run ends early.
        var runs = finished.Where(f => f.Run is { Attempt: 1, Conclusion: "success", Created: > 0 } run && run.Finished > run.Created);
        var items = runs.Select(f => (Key: Key(f.Project, f.Run), Seconds: f.Run.Finished - f.Run.Created))
            .Concat(finished.SelectMany(f => f.Jobs).Where(j => j is { Conclusion: "success", StartedAt: not null, End: not null } && j.End > j.StartedAt)
                .Select(j => (Key: Key(j), Seconds: j.End!.Value - j.StartedAt!.Value)));
        foreach (var group in items.GroupBy(x => x.Key, x => x.Seconds))
        {
            var sorted = group.Order().ToArray();
            if (sorted.Length >= EnoughRuns) lengths[group.Key] = sorted[sorted.Length / 2];
        }
    }

    private static string Repo(Repository p) => $"{p.Owner}/{p.Id}".ToLowerInvariant();
    private static (string, string, string) Key(Repository p, Workflow run) => (Repo(p), $"{run.WorkflowId}/{run.Name}/{run.Origin.Event}", "");
    private static (string, string, string) Key(Job job) => (Repo(job.Project), job.Workflow, "job " + job.Name);

    /// Longer than this is longer than usual: 9 in 10 recent waits for the same kind of runner were shorter.
    public int Usual(Job job) => usual.GetValueOrDefault((job.Project.Owner, RunnerWait.KindOf(job)), DefaultLongWait);
    /// The middle length of recent successful runs, from creation to finish.
    public int? Run(Repository project, Workflow run) => lengths.TryGetValue(Key(project, run), out int s) ? s : null;
    public int? Job(Job job) => lengths.TryGetValue(Key(job), out int s) ? s : null;
}
