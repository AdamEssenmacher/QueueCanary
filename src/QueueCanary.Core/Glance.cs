namespace QueueCanary.Core;

// The order is not saved anywhere. Nothing reports NeedsYou yet.
public enum Mood { Quiet, Working, Waiting, NeedsYou, Failed, Offline }

/// The menu bar icon. Text sits beside it, and Label is for VoiceOver and the tooltip.
/// Count is what a badge shows. Stale means the last good reading is old, so the bird is drawn hollow.
public sealed record Bird(Mood Mood, string Text, string Label, int Count = 0, bool Stale = false);

// Rows sort by section, so NeedsYou comes first. No row is put there yet.
public enum GlanceSection { NeedsYou, Waiting, Failed, Running, Folded }

/// One change in the popover. Text is ready to show, so every platform says the same thing.
public sealed record GlanceRow(string Id, GlanceSection Section, string Title, string Subtitle, string Time,
    string Problem, string Reason, string Hint, string Url, ChangeStatus Status, bool Mine)
{
    /// Runs whose failure this row reports, with their attempts.
    public (long Run, int Attempt)[] Failures { get; init; } = [];
}

/// What one repository last reported. Jobs can include finished ones from memory.
public sealed record GlanceSource(Repository Project, Workflow[] Runs, Change[] Changes, Job[] Jobs, bool Fresh, int Observed);

/// An owner's concurrent job limits. Zero means unknown. Complete means every repository was checked.
public sealed record RunnerPool(string Owner, int Macs, int Hosted, bool Complete);

/// Everything the popover and bird depend on except the time.
public sealed record GlanceInput(GlanceSource[] Sources, RunnerPool[] Pools, PastWork Past)
{
    /// What to say while GitHub can't be reached. Empty when it can.
    public string Offline { get; init; } = "";
    /// When today began.
    public int Today { get; init; } = int.MinValue;
    /// Whether rows can link to GitHub. The demo's runs don't exist there.
    public bool Links { get; init; } = true;
    public Func<long, bool> Unseen { get; init; } = _ => false;
}

/// The popover's rows, its folded line and the bird, worked out from one set of readings.
public sealed record Glance(Bird Bird, GlanceRow[] Rows, string Folded)
{
    public const int Day = 86400;
    // Long enough for GitHub to start a follow-up workflow.
    private const int Settle = 30;
    // GitHub usually hands a free runner out within seconds.
    private const int SoonSeconds = 120;

    public static Glance Build(GlanceInput input, int now) => new Builder(input, now).Build();

    public static string Duration(int seconds) => seconds < 60 ? "<1m" : seconds < 3600 ? $"{seconds / 60}m"
        : seconds % 3600 < 60 ? $"{seconds / 3600}h" : $"{seconds / 3600}h {seconds % 3600 / 60}m";

    private static string Count(int n, string noun) => $"{n} {noun}{(n == 1 ? "" : "s")}";

    public static string Place(Change change) => change.PullRequest > 0 ? $"{change.Project.ShortName} #{change.PullRequest}"
        : $"{change.Project.ShortName} · {change.Branch}";

    private sealed class Builder(GlanceInput input, int now)
    {
        private readonly Dictionary<(Repository, long), Change> owners = input.Sources.SelectMany(s => s.Changes)
            .SelectMany(c => c.Runs.Select(run => (Key: (c.Project, run), Change: c))).ToDictionary(x => x.Key, x => x.Change);
        // Changes that hold a runner one of the user's jobs is waiting for.
        private readonly HashSet<string> holders = [];

        public Glance Build()
        {
            var mine = new List<(GlanceRow Row, int Order)>();
            var others = new List<(GlanceSource Source, Change Change)>();
            int? longest = null;
            bool working = false;
            var failed = new List<Change>();
            foreach (var source in input.Sources)
            foreach (var change in source.Changes)
            {
                if (!change.Mine) { others.Add((source, change)); continue; }
                if (Describe(source, change, out int order, out int? wait) is not { } row) continue;
                mine.Add((row, order));
                working |= !change.Finished;
                if (wait is int seconds && !(longest >= seconds)) longest = seconds;
                if (IsNews(source, change, row)) failed.Add(change);
            }

            // Everyone else's work is folded away unless it is what the user is waiting for.
            foreach (var (source, change) in others)
            {
                var (section, at) = holders.Contains(change.Id) ? (GlanceSection.Running, StartOf(source, change))
                    : (GlanceSection.Folded, change.Active ? StartOf(source, change) : EndOf(change));
                if (!change.Active && at < input.Today) continue;
                string time = section == GlanceSection.Running ? Left(source, change) : change.Active ? "" : $"{Duration(now - at)} ago";
                mine.Add((new(change.Id, section, change.Title, Join(Place(change), change.Active || change.Status == ChangeStatus.Passed ? "" : Word(change.Status)),
                    time, "", "", "", Link(change), change.Status, false), at));
            }
            var rows = mine.OrderBy(x => x.Row.Section)
                .ThenBy(x => x.Row.Section is GlanceSection.Waiting ? x.Order : -(long)x.Order)
                .ThenBy(x => x.Row.Id, StringComparer.Ordinal).Select(x => x.Row).ToArray();
            return new(Mood(failed, longest, working), rows, Fold(rows));
        }

        private Bird Mood(List<Change> failed, int? longest, bool working)
        {
            if (input.Offline.Length > 0)
                return new(Core.Mood.Offline, "", $"QueueCanary. {input.Offline}");
            if (failed.Count == 1)
                return new(Core.Mood.Failed, $"{Trim(failed[0].Project.ShortName)} failed",
                    $"QueueCanary. {failed[0].Project.ShortName} failed: {failed[0].Title}");
            if (failed.Count > 1) return new(Core.Mood.Failed, $"{failed.Count} failed", $"QueueCanary. {failed.Count} changes failed");
            if (longest is int wait)
                return new(Core.Mood.Waiting, $"Waiting {Duration(wait)}",
                    $"QueueCanary. A job has waited {Duration(wait)} for a runner, longer than usual");
            return working ? new(Core.Mood.Working, "", "QueueCanary. Your changes are running")
                : new(Core.Mood.Quiet, "", "QueueCanary. Nothing needs you");
        }

        // The menu bar has little room.
        private static string Trim(string name) => name.Length <= 20 ? name : name[..19] + "…";

        private static string Join(params string[] parts) => string.Join(" · ", parts.Where(p => p.Length > 0));

        private static string Word(ChangeStatus status) => status switch
        {
            ChangeStatus.Waiting => "needs approval",
            _ => status.ToString().ToLowerInvariant()
        };

        private static string Fold(GlanceRow[] rows)
        {
            var folded = rows.Where(r => r.Section == GlanceSection.Folded).ToArray();
            int Mine(ChangeStatus status) => folded.Count(r => r.Mine && r.Status == status);
            int passed = Mine(ChangeStatus.Passed), cancelled = Mine(ChangeStatus.Cancelled), others = folded.Count(r => !r.Mine);
            return Join(passed > 0 ? $"{passed} passed today" : "", cancelled > 0 ? $"{cancelled} cancelled" : "",
                others > 0 ? $"{others} from others" : "");
        }

        /// A row for one of the user's changes, or null if it no longer matters. Wait is set when a job
        /// has been queued for longer than usual.
        private GlanceRow? Describe(GlanceSource source, Change change, out int order, out int? wait)
        {
            (order, wait) = (EndOf(change), null);
            var jobs = JobsOf(source, change);
            var failures = Failures(source, change, jobs, out string problem);
            string done = Done(change, jobs);
            // A failed job in a run that is held for approval isn't a result yet, so that change keeps waiting.
            bool held = change.Status == ChangeStatus.Waiting || change.Status == ChangeStatus.Failed && failures.Length == 0;
            if (change.Finished && !held)
            {
                if (change.Status != ChangeStatus.Failed)
                    return change.Status == ChangeStatus.Skipped || order < input.Today ? null
                        : new(change.Id, GlanceSection.Folded, change.Title, Join(Place(change), change.Status == ChangeStatus.Passed ? "" : Word(change.Status)),
                            $"{Duration(now - order)} ago", "", "", "", Link(change), change.Status, true);
                if (order >= now - Day && !Replaced(source, change))
                    return new(change.Id, GlanceSection.Failed, change.Title, Join(Place(change), problem), $"{Duration(now - order)} ago",
                        "", "", "", FailedLink(change, failures, jobs), change.Status, true) { Failures = failures };
                // An old or replaced failure still shows while another of its runs is held for approval.
                // GitHub reports a run that needs approval before it starts as already completed.
                if (!change.Deciding.Any(r => r.Active || r.Conclusion == "action_required")) return null;
            }

            if (!change.Active && order < now - Day) return null;
            var open = jobs.Where(j => j.Status != JobStatus.Completed).ToArray();
            var queued = open.Where(j => j.Status == JobStatus.Queued).OrderBy(Queued).ToArray();
            var late = queued.Where(j => now - Queued(j) > input.Past.Usual(j)).ToArray();
            // Unwatched repositories are checked too rarely to say that a job is still queued.
            if (late.Length > 0 && source is { Fresh: true, Project.Watched: true }) wait = now - Queued(late[0]);
            bool running = open.Any(j => j.Status == JobStatus.Running) ||
                open.Length == 0 && change.Deciding.Any(r => r.Status == "in_progress");

            var reasons = new List<string>();
            string hint = "";
            if (input.Offline.Length > 0) { }
            else if (!source.Fresh) reasons.Add("This repository couldn't be checked, so this may have changed.");
            else
            {
                foreach (var kind in queued.GroupBy(RunnerWait.KindOf))
                {
                    var (reason, frees) = Explain(change, kind.ToArray());
                    reasons.Add(reason);
                    if (hint.Length == 0) hint = frees;
                }
                reasons.AddRange(Held(change, open));
            }

            var section = running && late.Length == 0 ? GlanceSection.Running : GlanceSection.Waiting;
            order = StartOf(source, change);
            string time = "";
            if (section == GlanceSection.Running) time = queued.Length == 0 ? Left(source, change) : "";
            else
            {
                // With nothing queued, show how long the change has been held. A re-run keeps the time its
                // first attempt was created, so until it has jobs nothing says when this attempt began.
                // Only first attempts that are still held give a time, and with none the wait is unknown.
                int since = queued.Length > 0 ? Queued(queued[0]) : open.Length > 0 ? open.Min(j => j.Since)
                    : change.Finished ? EndOf(change)
                    : change.Deciding.Where(r => r.Active && r.Attempt == 1).Select(r => r.Created).Where(at => at != 0).DefaultIfEmpty().Min();
                // An unknown wait goes after the known ones instead of passing for the longest.
                (order, time) = since == 0 ? (int.MaxValue, "") : (since, Duration(now - since));
            }
            var first = section == GlanceSection.Waiting ? queued.FirstOrDefault() ?? open.FirstOrDefault() : null;
            return new(change.Id, section, change.Title, Join(Place(change), done), time, problem,
                string.Join("\n", reasons), hint, problem.Length > 0 ? FailedLink(change, failures, jobs)
                    : input.Links && first is { Url.Length: > 0 } ? first.Url : Link(change), change.Status, true) { Failures = failures };
        }

        private static int Queued(Job job) => job.QueuedAt ?? job.Since;

        // Only the newest commit's jobs describe the change.
        private static Job[] JobsOf(GlanceSource source, Change change)
        {
            var runs = change.Deciding.Select(r => (r.Id, r.Attempt)).ToHashSet();
            return source.Jobs.Where(j => runs.Contains((j.RunId, j.Attempt))).DistinctBy(j => j.Id).ToArray();
        }

        // GitHub creates dependent jobs late, so a total would overstate progress. Leave the count out
        // when a finished run's jobs were never loaded.
        private static string Done(Change change, Job[] jobs)
        {
            var loaded = jobs.Select(j => j.RunId).ToHashSet();
            int count = jobs.Count(j => j.Status == JobStatus.Completed && j.Conclusion != "skipped");
            return count == 0 || change.Deciding.Any(r => !r.Active && r.Conclusion != "skipped" && !loaded.Contains(r.Id)) ? ""
                : $"{Count(count, "job")} done";
        }

        private (long, int)[] Failures(GlanceSource source, Change change, Job[] jobs, out string problem)
        {
            var bad = jobs.Where(j => Change.Failure(j.Conclusion)).ToLookup(j => j.RunId);
            // A finished run's own result decides, because it may tolerate a failed job.
            var runs = change.Deciding.Where(r => r.Active ? bad.Contains(r.Id) : r.Failed).ToArray();
            var names = runs.SelectMany(r => bad.Contains(r.Id) ? bad[r.Id].Select(j => (j.Name, j.Conclusion)) : [(r.Name, r.Conclusion)]).ToArray();
            problem = names switch
            {
                [] => "",
                [var (name, result)] => name + result switch
                {
                    "timed_out" => " timed out",
                    "startup_failure" => " couldn't start",
                    _ => " failed"
                },
                _ => $"{names[0].Name} and {names.Length - 1} more failed"
            };
            return runs.Where(r => r.Failed).Select(r => (r.Id, r.Attempt)).ToArray();
        }

        private bool IsNews(GlanceSource source, Change change, GlanceRow row) =>
            row.Section == GlanceSection.Failed && source.Observed - EndOf(change) >= Settle &&
            row.Failures.Any(f => input.Unseen(f.Run)) &&
            // Pushing again means the user has moved on. Someone else's push doesn't.
            !source.Changes.Any(c => c.Mine && c.Line.Length > 0 && c.Line == change.Line && c.Runs[0] > change.Runs[0]);

        // Every workflow that failed has finished again since, on the same branch. If it passed, the change is
        // fixed, whoever pushed. If it failed, it must still decide another of the user's changes, less than a day
        // old and not fixed itself, so that the failure is still shown somewhere.
        private bool Replaced(GlanceSource source, Change change) =>
            change.Deciding.Where(r => r.Failed).All(failed => Later(source, failed, change).Any(r => Passed(r) ||
                r.Failed && owners.GetValueOrDefault((change.Project, r.Id)) is { Mine: true } other && other.Deciding.Contains(r) &&
                EndOf(other) >= now - Day && !Later(source, r, other).Any(Passed)));

        // Later runs of the same workflow on the same branch, outside the change itself.
        private static IEnumerable<Workflow> Later(GlanceSource source, Workflow run, Change change) =>
            source.Runs.Where(r => r.Id > run.Id && !change.Runs.Contains(r.Id) &&
                (r.WorkflowId, r.Name) == (run.WorkflowId, run.Name) && Change.Head(r) == Change.Head(run));

        private static bool Passed(Workflow run) => run is { Active: false, Conclusion: "success" };

        private static int EndOf(Change change) => change.Deciding.Select(r => r.Finished).DefaultIfEmpty().Max();

        private static int StartOf(GlanceSource source, Change change) =>
            change.Deciding.Where(r => r.Active).Select(r => r.Created).Where(at => at != 0).DefaultIfEmpty().Min();

        private string Link(Change change)
        {
            if (!input.Links) return "";
            string home = $"https://github.com/{change.Project.Owner}/{change.Project.Id}";
            return change.PullRequest > 0 ? $"{home}/pull/{change.PullRequest}" : $"{home}/actions/runs/{change.Runs[0]}";
        }

        private string FailedLink(Change change, (long Run, int Attempt)[] failures, Job[] jobs) => !input.Links ? "" :
            // A run that passed may have tolerated a failed job.
            jobs.FirstOrDefault(j => Change.Failure(j.Conclusion) && j.Url.Length > 0 &&
                change.Deciding.Any(r => r.Id == j.RunId && (r.Active || r.Failed)))?.Url ??
            (failures.Length > 0 ? $"https://github.com/{change.Project.Owner}/{change.Project.Id}/actions/runs/{failures[0].Run}" : Link(change));

        // Every unfinished run needs an estimate. One unknown run could outlast the rest.
        private string Left(GlanceSource source, Change change)
        {
            int most = 0;
            foreach (var run in change.Deciding.Where(r => r.Active))
            {
                if (run.Attempt > 1 || run.Created == 0 || input.Past.Run(change.Project, run) is not int usual) return "";
                int left = usual - (now - run.Created);
                if (left <= 0) return "";
                most = Math.Max(most, left);
            }
            return most == 0 || !source.Fresh ? "" : $"~{Math.Max(1, (most + 59) / 60)}m left";
        }

        private static IEnumerable<string> Held(Change change, Job[] open)
        {
            int approvals = open.Count(j => j.Status == JobStatus.Waiting), behind = open.Count(j => j.Status == JobStatus.Pending);
            var bare = change.Deciding.Where(r => r.Active && !open.Any(j => j.RunId == r.Id)).ToArray();
            if (approvals > 0 || change.Deciding.Any(r => r.Conclusion == "action_required") || bare.Any(r => r.Status == "waiting"))
                yield return "Needs approval.";
            if (behind > 0 || bare.Any(r => r.Status == "pending")) yield return "Waiting for an earlier run.";
            if (open.Any(j => j.Status is JobStatus.Requested or JobStatus.Other) || bare.Any(r => r.Status is "queued" or "requested"))
                yield return "GitHub hasn't put this in line for a runner yet.";
        }

        /// What keeps these jobs from starting. They all need the same kind of runner.
        private (string Reason, string Hint) Explain(Change change, Job[] queued)
        {
            var job = queued[0];
            bool mac = job.Runner == Runner.Mac;
            string noun = mac ? "Mac" : job.Hosted ? "hosted runner" :
                job.Runner is Runner.SelfHosted or Runner.SelfHostedMac ? "self-hosted runner" : job.Labels.Length > 0 ? $"runner labeled {job.Labels}" : "runner";
            string need = $"{Count(queued.Length, "job")} {(queued.Length == 1 ? "needs" : "need")} a {noun}.";
            string owner = job.Project.Owner;
            var busy = input.Sources.Where(s => s.Fresh && s.Project.Owner == owner)
                .SelectMany(s => s.Jobs.Where(j => j.Status == JobStatus.Running).Select(j => (Job: j, s.Observed)))
                .DistinctBy(x => x.Job.Id).ToArray();

            if (!job.Hosted)
            {
                var alike = busy.Where(x => RunnerWait.KindOf(x.Job) == RunnerWait.KindOf(job)).Select(x => x.Job).ToArray();
                return (alike.Length == 0 ? $"{need} QueueCanary can't tell whether one is online."
                    : $"{need} {Holders(change, alike)}. QueueCanary can't tell how many there are.", "");
            }

            var pool = input.Pools.FirstOrDefault(p => p.Owner == owner) ?? new(owner, 0, 0, false);
            var macs = busy.Where(x => x.Job.Runner == Runner.Mac).ToArray();
            var hosted = busy.Where(x => x.Job.Hosted).ToArray();
            bool macsFull = mac && pool.Macs > 0 && macs.Length >= pool.Macs;
            if (macsFull || pool.Hosted > 0 && hosted.Length >= pool.Hosted)
            {
                var (held, limit) = macsFull ? (macs, pool.Macs) : (hosted, pool.Hosted);
                // Background readings are minutes old, so some of those jobs may have ended.
                bool sure = held.Count(x => now - x.Observed <= HistoryAnalysis.MaxGap) >= limit;
                var using_ = held.Select(x => x.Job).ToArray();
                var groups = Group(using_);
                string what = macsFull ? $"{limit}" : $"{limit} hosted runners";
                string probably = sure ? "" : "probably ";
                string reason = groups.Length == 1
                    ? $"{need} {(groups[0].Change == change.Id ? "Its own jobs are" : groups[0].Name + " is")} {probably}using all {what}."
                    : $"{need} All {what} are {probably}busy: {Share(change, groups)}.";
                return (reason, sure ? Frees(using_) : "");
            }
            if (pool.Hosted == 0 || mac && pool.Macs == 0)
                return ($"{need} QueueCanary doesn't know {owner}'s limits, so it can't tell what's in the way.", "");
            if (!pool.Complete)
                return ($"{need} At least {(mac ? $"{macs.Length} of {pool.Macs}" : $"{hosted.Length} of {pool.Hosted}")} are busy. QueueCanary can't tell about the rest until every repository is checked.", "");
            return (now - Queued(job) < SoonSeconds ? $"{need} One looks free, so it should start soon."
                : $"{need} One looks free, so QueueCanary can't tell what's in the way.", "");
        }

        private (string Change, string Name, int Count)[] Group(Job[] jobs) => jobs
            .GroupBy(j => owners.GetValueOrDefault((j.Project, j.RunId)))
            .Select(g =>
            {
                if (g.Key != null) holders.Add(g.Key.Id);
                return (g.Key?.Id ?? "", g.Key == null ? g.First().Project.ShortName : g.Key.Name.StartsWith('#') ? $"{g.Key.Project.ShortName} {g.Key.Name}" : $"{g.Key.Project.ShortName} ({g.Key.Name})", g.Count());
            })
            .OrderByDescending(g => g.Item3).ThenBy(g => g.Item2, StringComparer.Ordinal).ToArray();

        private static string Share(Change change, (string Change, string Name, int Count)[] groups)
        {
            var parts = groups.Take(groups.Length > 3 ? 2 : 3)
                .Select(g => $"{g.Count} in {(g.Change == change.Id ? "this change" : g.Name)}").ToList();
            if (groups.Length > 3) parts.Add($"{groups.Skip(2).Sum(g => g.Count)} elsewhere");
            return string.Join(", ", parts[..^1]) + " and " + parts[^1];
        }

        private string Holders(Change change, Job[] jobs)
        {
            var groups = Group(jobs);
            string first = groups[0].Change == change.Id ? "This change" : groups[0].Name;
            return groups.Length == 1 ? $"{first} is using {jobs.Length}" : $"{first} and {groups.Length - 1} more are using {jobs.Length}";
        }

        // The soonest known finish. A job past its usual time says nothing.
        private string Frees(Job[] running)
        {
            var left = running.Where(j => j.StartedAt != null).Select(j => input.Past.Job(j) - (now - j.StartedAt)).Where(s => s > 0).ToArray();
            return left.Length == 0 ? "" : $"One usually frees up in about {Math.Max(1, (left.Min()!.Value + 59) / 60)}m.";
        }
    }
}
