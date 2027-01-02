namespace QueueCanary.Core;

/// Where a workflow run came from. GitHub drops PullRequest once the pull request
/// closes, so it labels a change but never identifies one.
public sealed record Origin(string Event = "", string Title = "", string Commit = "", string Source = "",
    string Actor = "", int PullRequest = 0);

public sealed record Workflow(long Id, int Attempt, int Number, string Name, string Branch, string Status,
    string Conclusion = "")
{
    public Origin Origin { get; init; } = new();
    public bool Active => Status != "completed";
    /// Finished without success, so a rerun could still change the result.
    public bool Unsuccessful => !Active && Conclusion is not ("success" or "neutral" or "skipped");
    public static readonly string[] Failures = ["failure", "timed_out", "startup_failure"];
    public bool Failed => !Active && Change.Failure(Conclusion);
    /// The workflow file behind this run. Zero when unknown.
    public long WorkflowId { get; init; }
    /// Unix seconds. Finished is zero while the run is active or when GitHub's time is unknown.
    public int Created { get; init; }
    public int Finished { get; init; }
}

/// Ordered by how much attention a change needs.
public enum ChangeStatus { Failed, Queued, Waiting, Running, Cancelled, Passed, Skipped }

/// A pull request or push with its workflow runs. Display only: capacity counts jobs, never changes.
public sealed record Change(string Id, Repository Project, string Title, string Branch, int PullRequest,
    bool Mine, ChangeStatus Status, bool Active, int Running, int Queued, long[] Runs)
{
    public string Name => PullRequest > 0 ? $"#{PullRequest}" : Branch;
    /// The newest commit's runs that decide the result. Older commits never delay or change it.
    public Workflow[] Deciding { get; init; } = [];
    /// The branch this came from, unless it was started by hand or on a schedule.
    public string Line { get; init; } = "";
    /// Nothing that decides the result is still queued or running. A run held for approval doesn't delay it.
    public bool Finished { get; init; } = true;

    /// Sort runs into changes, keeping only the latest attempt of each run.
    public static IEnumerable<IGrouping<string, Workflow>> Sort(IEnumerable<Workflow> runs)
    {
        var latest = runs.GroupBy(r => r.Id).Select(g => g.MaxBy(r => r.Attempt)!).ToArray();
        var pulls = latest.Where(r => IsPull(r) || IsPush(r) && r.Origin.PullRequest > 0)
            .Select(Head).ToHashSet();
        return latest.GroupBy(run => run.Origin.Event switch
        {
            "pull_request" or "pull_request_target" or "push" when pulls.Contains(Head(run)) => $"pull/{Head(run)}",
            "push" => $"push/{run.Branch}/{run.Origin.Commit}",
            _ => $"run/{run.Id}"
        });
    }

    /// Group one repository's runs. Jobs may be missing for finished runs.
    public static Change[] Group(Repository project, IEnumerable<Workflow> runs, IEnumerable<Job> jobs, string login)
    {
        var byRun = jobs.ToLookup(j => (j.RunId, j.Attempt));

        return Sort(runs)
            .Select(group =>
            {
                // Run IDs increase. A rerun of an old commit must not make that commit current again.
                var ordered = group.OrderByDescending(r => r.Id).ToArray();
                var newest = ordered[0];
                var current = ordered.Where(r => r.Origin.Commit == newest.Origin.Commit).ToArray();
                var all = ordered.SelectMany(r => byRun[(r.Id, r.Attempt)]).ToArray();
                // Whoever started a commit's work owns it, and someone else can trigger more later. A pull request
                // stays the user's once they have started any commit in it, so nobody's push takes it away.
                // GitHub attributes a schedule to whoever last edited it.
                bool mine = ordered.GroupBy(r => r.Origin.Commit).Select(commit => commit.Last()).Any(first =>
                    first.Origin.Event != "schedule" && string.Equals(first.Origin.Actor, login, StringComparison.OrdinalIgnoreCase));
                var deciding = Decide(current);
                // A push title is its commit message. Prefer the pull request's own title.
                var named = ordered.FirstOrDefault(IsPull) ?? newest;
                return new Change($"{project.Owner}/{project.Id}/{group.Key}", project,
                    named.Origin.Title.Length > 0 ? named.Origin.Title : named.Name, newest.Branch,
                    ordered.Select(r => r.Origin.PullRequest).FirstOrDefault(n => n > 0),
                    mine, Outcome(deciding, byRun), ordered.Any(r => r.Active),
                    all.Count(j => j.Status == JobStatus.Running), all.Count(j => j.Status == JobStatus.Queued),
                    ordered.Select(r => r.Id).ToArray())
                {
                    Deciding = deciding,
                    Finished = deciding.All(r => !r.Active || r.Status == "waiting" && !byRun[(r.Id, r.Attempt)]
                        .Any(j => j.Status is not (JobStatus.Waiting or JobStatus.Completed))),
                    Line = IsPull(newest) || IsPush(newest) ? Head(newest) : ""
                };
            })
            .OrderBy(c => c.Status).ThenByDescending(c => c.Runs[0]).ToArray();
    }

    // The same workflow can run again on a commit, for example after reopening a pull request.
    // Its latest run decides, unless that run was skipped and an earlier one was not.
    // Push and pull request runs both count, unless the later one replaced a cancelled one.
    private static Workflow[] Decide(Workflow[] newestFirst) =>
        newestFirst.GroupBy(r => (r.WorkflowId, r.Name, r.Origin.Event))
            .Select(g => g.FirstOrDefault(r => r.Active || r.Conclusion != "skipped") ?? g.First())
            .Where(r => r.Conclusion != "cancelled" || !newestFirst.Any(later => later.Id > r.Id &&
                (later.WorkflowId, later.Name) == (r.WorkflowId, r.Name) && later.Conclusion != "skipped")).ToArray();

    // Both report the pull request's own branch and commit.
    private static bool IsPull(Workflow run) => run.Origin.Event is "pull_request" or "pull_request_target";
    private static bool IsPush(Workflow run) => run.Origin.Event == "push";

    // The source repository keeps equal branch names in different forks apart.
    // A deleted fork has no source, so fall back to its author.
    internal static string Head(Workflow run) =>
        $"{(run.Origin.Source.Length > 0 ? run.Origin.Source : "@" + run.Origin.Actor)}:{run.Branch}";

    private static ChangeStatus Outcome(Workflow[] runs, ILookup<(long, int), Job> jobs)
    {
        // A finished run's own result decides. Its jobs may include tolerated failures.
        if (runs.Any(r => r.Active ? jobs[(r.Id, r.Attempt)].Any(j => Failure(j.Conclusion)) : Failure(r.Conclusion)))
            return ChangeStatus.Failed;
        var active = runs.Where(r => r.Active).ToArray();
        if (active.Length > 0)
        {
            var open = active.SelectMany(r => jobs[(r.Id, r.Attempt)]).Where(j => j.Status != JobStatus.Completed).ToArray();
            if (open.Any(j => j.Status == JobStatus.Running)) return ChangeStatus.Running;
            if (open.Any(j => j.Status == JobStatus.Queued)) return ChangeStatus.Queued;
            if (open.Length > 0) return ChangeStatus.Waiting;
            // GitHub has not created the next jobs yet.
            return active.Any(r => r.Status == "in_progress") ? ChangeStatus.Running
                : active.Any(r => r.Status == "queued") ? ChangeStatus.Queued : ChangeStatus.Waiting;
        }
        if (runs.Any(r => r.Conclusion == "action_required")) return ChangeStatus.Waiting;
        if (runs.Any(r => r.Conclusion is "cancelled" or "stale")) return ChangeStatus.Cancelled;
        return runs.All(r => r.Conclusion == "skipped") ? ChangeStatus.Skipped : ChangeStatus.Passed;
    }

    internal static bool Failure(string conclusion) => Workflow.Failures.Contains(conclusion);
}
