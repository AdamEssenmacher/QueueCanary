using QueueCanary.Core;

/// Random mixes of runs and jobs. Whatever GitHub reports, the user's work stays visible
/// and the bird agrees with the rows.
internal static class GlanceRandom
{
    private const int Now = 1_000_000, Cases = 250_000;
    private const string Me = "me";
    private static readonly Repository Home = new("home", Me, "Home");
    private static readonly string[] Names = ["CI", "Lint", "Deploy"], Events = ["push", "pull_request", "schedule", "workflow_dispatch"],
        Branches = ["main", "topic"], Commits = ["a", "b"], Actors = [Me, "other"], Unfinished = ["in_progress", "queued", "waiting", "pending", "requested"],
        Results = ["success", "failure", "cancelled", "skipped", "timed_out", "action_required", "neutral", "startup_failure", "stale"];

    public static void Run()
    {
        for (int seed = 0; seed < Cases; seed++) One(seed);
        Console.WriteLine($"PASS {Cases:N0} random mixes of runs keep the user's active and failed changes visible and the bird in step with the rows");
    }

    private static void One(int seed)
    {
        var random = new Random(seed);
        T Pick<T>(params T[] options) => options[random.Next(options.Length)];
        var runs = new List<Workflow>();
        var jobs = new List<Job>();
        for (int id = 1, count = random.Next(1, 6); id <= count; id++)
        {
            bool done = random.Next(2) == 0;
            string status = done ? "completed" : Pick(Unfinished), trigger = Pick(Events), branch = Pick(Branches);
            // Some runs ended about a day ago, where failures expire.
            int ended = random.Next(12) == 0 ? random.Next(Glance.Day - 600, Glance.Day + 600) : random.Next(40, 1500);
            var run = new Workflow(id, random.Next(1, 3), id, Pick(Names), branch, status, done ? Pick(Results) : "")
            {
                Origin = new(trigger, $"Title {id}", Pick(Commits), "home", Pick(Actors), trigger == "pull_request" ? 7 : 0),
                Created = Now - 200_000 + id, Finished = done ? Now - ended : 0
            };
            runs.Add(run);
            for (int n = random.Next(0, 4); n > 0; n--)
            {
                var state = done ? JobStatus.Completed : status switch
                {
                    "in_progress" => Pick(JobStatus.Running, JobStatus.Queued, JobStatus.Completed, JobStatus.Waiting, JobStatus.Pending),
                    "queued" => Pick(JobStatus.Queued, JobStatus.Completed),
                    "waiting" => Pick(JobStatus.Waiting, JobStatus.Completed),
                    "pending" => Pick(JobStatus.Pending, JobStatus.Completed),
                    _ => JobStatus.Requested
                };
                int since = Now - random.Next(10, 1500), number = jobs.Count + 1;
                jobs.Add(new($"{number}", Home, $"Job {n}", run.Name, branch, id, run.Attempt, Pick(Runner.Mac, Runner.Linux, Runner.SelfHosted), "label",
                    state, since, state == JobStatus.Completed ? Now - 5 : null, id, $"https://github.com/job/{number}",
                    state == JobStatus.Completed ? Pick("success", "failure", "skipped", "cancelled") : "", JobId: number,
                    StartedAt: state == JobStatus.Queued ? null : since) { QueuedAt = state == JobStatus.Queued ? since : null });
            }
        }
        bool fresh = random.Next(8) != 0;
        var pool = new RunnerPool(Me, random.Next(0, 3), random.Next(0, 4), random.Next(2) == 0);
        var changes = Change.Group(Home, runs, jobs, Me);
        var seen = Glance.Build(new([new(Home, runs.ToArray(), changes, jobs.ToArray(), fresh, Now)], [pool], PastWork.None)
            { Today = Now - 40000, Unseen = _ => true }, Now);

        void Check(bool ok, string rule)
        {
            if (ok) return;
            string all = string.Join("\n  ", runs.Select(r => $"run {r.Id}.{r.Attempt} {r.Name} {r.Origin.Event} {r.Branch}@{r.Origin.Commit} by {r.Origin.Actor}: {r.Status} {r.Conclusion}" +
                $" [{string.Join(", ", jobs.Where(j => j.RunId == r.Id).Select(j => $"{j.Status} {j.Conclusion}".Trim()))}]"));
            string shown = string.Join("\n  ", seen.Rows.Select(r => $"{r.Section}: {r.Id} · {r.Subtitle} · {r.Problem} · {r.Reason}"));
            throw new InvalidOperationException($"Random case {seed}: {rule}\n  {all}\n  bird {seen.Bird.Mood}\n  {shown}");
        }

        Check(seen.Rows.Select(r => r.Id).Distinct().Count() == seen.Rows.Length, "each change has one row");
        var rows = seen.Rows.ToDictionary(r => r.Id);
        bool news = false;
        foreach (var change in changes.Where(c => c.Mine))
        {
            var row = rows.GetValueOrDefault(change.Id);
            bool active = change.Deciding.Any(r => r.Active);
            Check(!active || row is { Section: not GlanceSection.Folded }, "work that hasn't finished is listed");
            bool approval = change.Deciding.Any(r => r.Conclusion == "action_required") && change.Deciding.Max(r => r.Finished) >= Now - Glance.Day;
            Check(!approval || row is { Section: not GlanceSection.Folded }, "a change that needs approval is listed for a day");
            // A failure may leave once a day has passed, a later run of the same workflow on that branch passed,
            // or a later change of the user's shows the same workflow failing.
            bool old = change.Deciding.Max(r => r.Finished) < Now - Glance.Day;
            bool replaced = change.Deciding.Where(r => r.Failed).All(failed => runs.Any(r => r.Id > failed.Id && !change.Runs.Contains(r.Id) &&
                r.Name == failed.Name && r.Branch == failed.Branch && (r is { Active: false, Conclusion: "success" } ||
                    r.Failed && changes.Any(c => c.Mine && c.Deciding.Contains(r) && rows.ContainsKey(c.Id)))));
            Check(change.Status != ChangeStatus.Failed || row != null || old || replaced, "a failure stays until it is fixed, replaced or a day old");
            if (row == null) continue;
            Check(row.Section != GlanceSection.Waiting || !fresh || row.Reason.Length > 0, "a waiting change says why");
            Check(row.Section != GlanceSection.Failed || row.Failures.Length > 0 && row.Subtitle.Split(" · ")[^1] is var what &&
                (what.EndsWith(" failed") || what.EndsWith(" timed out") || what.EndsWith(" couldn't start")), "a failed change names what failed");
            Check(row.Section != GlanceSection.Running || !change.Finished, "a finished change isn't running");
            Check(!row.Time.StartsWith('-'), "times aren't negative");
            news |= row.Section == GlanceSection.Failed &&
                !changes.Any(c => c.Mine && c.Line.Length > 0 && c.Line == change.Line && c.Runs[0] > change.Runs[0]);
        }
        var mine = seen.Rows.Where(r => r.Mine).Select(r => r.Section).ToHashSet();
        Check(seen.Bird.Mood == Mood.Failed == news, "the bird is red exactly when an unopened failure has no later push by the user");
        Check(seen.Bird.Mood != Mood.Waiting || mine.Contains(GlanceSection.Waiting), "an orange bird has a waiting change");
        Check(seen.Bird.Mood != Mood.Working || mine.Contains(GlanceSection.Waiting) || mine.Contains(GlanceSection.Running), "a blue dot has unfinished work");
        Check(seen.Bird.Mood != Mood.Quiet || !mine.Contains(GlanceSection.Running), "a plain bird means nothing of the user's is running");
    }
}
