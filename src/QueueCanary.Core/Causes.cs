using static System.FormattableString;

namespace QueueCanary.Core;

/// What GitHub's status page says about Actions. Since is when the problem began.
public sealed record Incident(bool Active, string Text, string Url, int Since);

/// One hold on a run that waits for an environment. Mine: the viewer may approve it. TimerUntil: 0, or when its wait timer ends.
/// Run is the run's key, "{owner}/{repository}/{run id}".
public sealed record Approval(string Run, string Environment, bool Mine, int TimerUntil);

/// Why a change waits. Kind is the first row of the table at Causes.Of that applies. Reason has one line for each thing
/// the change waits for, in the glance's order: a line for each kind of runner its queued jobs need, the oldest job's
/// first, then approval, an earlier run, and runs GitHub has not started. Hint goes with Kind.
/// Counts: may this wait turn the bird orange and raise a long-wait alert? Advisable: a limit is what is in the way.
public sealed record Cause(CauseKind Kind, string Reason, string Hint, bool Counts, bool Advisable);

/// Runs are the runs that decide the change, and Jobs their jobs; jobs of other runs are passed over. Sources are the
/// readings of every repository, Hosted the limits of GitHub's own runners, Pools what Pools.Build gave. Approvals and
/// CanPush (may the viewer push to the change's repository?) are empty and false until they are read. Past is not read:
/// it fed the free-up time, which is gone.
public sealed record CauseInput(Change Change, Job[] Jobs, Workflow[] Runs, GlanceSource[] Sources, RunnerPool[] Hosted,
    Pool[] Pools, PastWork Past, Incident Incident, Approval[] Approvals, bool CanPush)
{
    /// Seconds to add to UTC for the viewer's clock. Only the end of a wait timer is written as a time of day.
    public int Offset { get; init; }
}

/// What a change is waiting for. The first row that applies gives the kind:
///  1 Nothing      nothing of the change is waiting
///  2 You          a run needs approval to start and the viewer may push; or a held run has a review that is the viewer's
///  3 Timer        every hold on a held run is a wait timer that still runs
///  4 Person       a run needs approval, or a job is held for one, and neither 2 nor 3 applies
///  5 Concurrency  a job or run is pending
///  6 Stuck        a first attempt has been queued or requested for StuckAfter seconds and has no jobs
///  7 to 10        what keeps the oldest queued job from a runner: Starting, MacLimit, HostedLimit, PoolBusy
/// 11 Incident     GitHub reports a problem and none of 7 to 10 explains the oldest queued job
/// 12 Unknown      anything else
/// A repository that couldn't be checked keeps 2 to 5 from its last reading and is Unknown otherwise.
public static class Causes
{
    public const int StuckAfter = 600;
    // GitHub usually hands a free runner out within seconds.
    private const int SoonSeconds = 120;
    internal const string Unchecked = "This repository couldn't be checked, so this may have changed.";
    private const string Problem = "GitHub reports a problem with Actions.";
    // Rows 7 to 10 and what is left, in the table's order. Unknown becomes row 11 or 12.
    private static readonly CauseKind[] Rows = [CauseKind.Starting, CauseKind.MacLimit, CauseKind.HostedLimit, CauseKind.PoolBusy, CauseKind.Unknown];

    public static Cause Of(CauseInput input, int now) => Of(input, now, null, null);

    /// Holders collects the changes whose running jobs a reason names. Owners says which change lists a run: the
    /// glance has that for all its rows, and without it the list is made here, once, when a reason names someone.
    internal static Cause Of(CauseInput input, int now, HashSet<string>? holders, Dictionary<(Repository, long), Change>? owners)
    {
        var change = input.Change;
        var who = new Blame(input, holders, owners);
        var deciding = input.Runs.Select(r => (r.Id, r.Attempt)).ToHashSet();
        var jobs = input.Jobs.Where(j => Same(j.Project, change.Project) && deciding.Contains((j.RunId, j.Attempt))).DistinctBy(j => j.Id).ToArray();
        var open = jobs.Where(j => j.Status != JobStatus.Completed).ToArray();
        var queued = open.Where(j => j.Status == JobStatus.Queued).OrderBy(Queued).ToArray();
        var bare = input.Runs.Where(r => r.Active && !open.Any(j => j.RunId == r.Id)).ToArray();
        bool unapproved = input.Runs.Any(r => r.Conclusion == "action_required");
        // GitHub has not created the next jobs of a run in progress, so that run is not waiting.
        if (queued.Length == 0 && !unapproved && open.All(j => j.Status == JobStatus.Running) && bare.All(r => r.Status == "in_progress"))
            return new(CauseKind.Nothing, "", "", false, false);

        // Rows 2 to 4. A run is held when one of its jobs waits for an environment.
        var holds = open.Where(j => j.Status == JobStatus.Waiting).Select(j => j.RunId).Concat(bare.Where(r => r.Status == "waiting").Select(r => r.Id))
            .Distinct().Select(run => input.Approvals.Where(a => a.Run.Equals(Key(change.Project, run), StringComparison.OrdinalIgnoreCase)).ToArray()).ToArray();
        var review = holds.SelectMany(h => h).Where(a => a.Mine && a.TimerUntil <= now).MinBy(a => a.Environment, StringComparer.Ordinal);
        // The timer that ends first is when something next moves.
        var timer = holds.Where(h => h.All(a => a.TimerUntil > now)).SelectMany(h => h)
            .OrderBy(a => a.TimerUntil).ThenBy(a => a.Environment, StringComparer.Ordinal).FirstOrDefault();
        var (approval, ask) = unapproved && input.CanPush ? (CauseKind.You, "Needs your approval to run.")
            : review != null ? (CauseKind.You, $"Needs your review to deploy to {review.Environment}.")
            : timer != null ? (CauseKind.Timer, $"Held by a wait timer on {timer.Environment} until {Words.Clock(timer.TimerUntil, input.Offset)}.")
            : unapproved || holds.Length > 0 ? (CauseKind.Person, "Needs approval.") : (CauseKind.Nothing, "");
        bool pending = open.Any(j => j.Status == JobStatus.Pending) || bare.Any(r => r.Status == "pending");

        var source = input.Sources.FirstOrDefault(s => Same(s.Project, change.Project));
        if (source is not { Fresh: true })
            return new(approval != CauseKind.Nothing ? approval : pending ? CauseKind.Concurrency : CauseKind.Unknown, Unchecked, "", false, false);

        // Row 6. A re-run keeps the time its first attempt was created, so nothing says how long it has had no jobs.
        // An unwatched repository's finished jobs are not kept, so there a run with no jobs may have had some.
        var unplaced = bare.Where(r => r.Status is "queued" or "requested").ToArray();
        var stuck = unplaced.Where(r => source.Project.Watched && r.Attempt == 1 && r.Created != 0 && (long)now - r.Created >= StuckAfter &&
            !jobs.Any(j => j.RunId == r.Id)).OrderBy(r => r.Created).ToArray();

        // Rows 7 to 12, for each kind of runner. The first group holds the oldest job, and its kind is the change's.
        // Jobs of one run are often queued in the same second: of the kinds that have waited equally long, the first
        // row of the table gives the kind, in whatever order the jobs are listed.
        var runners = queued.GroupBy(RunnerWait.KindOf).Select(g => (At: Queued(g.First()), Why: Explain(input, g.ToArray(), now, who)))
            .Select(r => (r.At, r.Why.Kind, r.Why.Line)).ToArray();
        var oldest = runners.Where(r => r.At == runners[0].At).Select(r => r.Kind).DefaultIfEmpty(CauseKind.Unknown).MinBy(k => Array.IndexOf(Rows, k));
        var kind = approval != CauseKind.Nothing ? approval : pending ? CauseKind.Concurrency : stuck.Length > 0 ? CauseKind.Stuck
            : oldest != CauseKind.Unknown ? oldest : input.Incident.Active && runners.Length > 0 ? CauseKind.Incident : CauseKind.Unknown;

        // An incident stands in, once, for every runner line that could not say what is in the way.
        var lines = new List<string>();
        foreach (var runner in runners)
        {
            bool problem = kind == CauseKind.Incident && runner.Kind == CauseKind.Unknown;
            if (!problem || !lines.Contains(Problem)) lines.Add(problem ? Problem : runner.Line);
        }
        if (ask.Length > 0) lines.Add(ask);
        if (pending) lines.Add("Waiting for an earlier run.");
        if (stuck.Length > 0) lines.Add($"No jobs were created after {Words.Elapsed(stuck[0].Created, now)}.");
        if (open.Any(j => j.Status is JobStatus.Requested or JobStatus.Other) || unplaced.Length > stuck.Length)
            lines.Add("GitHub hasn't put this in line for a runner yet.");
        if (lines.Count == 0) lines.Add("Can't tell what it is waiting for.");

        bool limit = kind is CauseKind.MacLimit or CauseKind.HostedLimit or CauseKind.PoolBusy;
        // Unwatched repositories are checked too rarely to say that a job is still queued. During an incident a job
        // that queued after it began may be waiting for GitHub, not for a runner.
        bool counts = (limit || kind == CauseKind.Unknown) && queued.Length > 0 && source.Project.Watched &&
            !(input.Incident.Active && Queued(queued[0]) >= input.Incident.Since);
        string hint = kind switch
        {
            CauseKind.You => "Approve it on GitHub.",
            CauseKind.Stuck => "Cancel it and start it again on GitHub.",
            CauseKind.Incident => "Waits may be longer than usual.",
            _ => ""
        };
        return new(kind, string.Join("\n", lines), hint, counts, limit);
    }

    private static int Queued(Job job) => job.QueuedAt ?? job.Since;

    private static bool Same(Repository a, Repository b) => a.Owner == b.Owner && a.Id == b.Id;

    private static string Key(Repository project, long run) => Invariant($"{project.Owner}/{project.Id}/{run}");

    /// What keeps these jobs from starting. They all need the same kind of runner.
    private static (CauseKind Kind, string Line) Explain(CauseInput input, Job[] queued, int now, Blame who)
    {
        var (change, job) = (input.Change, queued[0]);
        bool mac = job.Runner == Runner.Mac;
        string noun = mac ? "Mac" : job.Hosted ? "hosted runner" :
            job.Runner is Runner.SelfHosted or Runner.SelfHostedMac ? "self-hosted runner" : job.Labels.Length > 0 ? $"runner labeled {job.Labels}" : "runner";
        string need = $"{Words.Count(queued.Length, "job")} {(queued.Length == 1 ? "needs" : "need")} a {noun}.";
        string owner = job.Project.Owner;
        var busy = input.Sources.Where(s => s.Fresh && s.Project.Owner == owner)
            .SelectMany(s => s.Jobs.Where(j => j.Status == JobStatus.Running).Select(j => (Job: j, Source: s)))
            .DistinctBy(x => x.Job.Id).ToArray();

        if (!job.Hosted)
        {
            string kind = RunnerWait.KindOf(job);
            var alike = busy.Where(x => RunnerWait.KindOf(x.Job) == kind).ToArray();
            // Only a limit the user set makes a pool full. The most ever seen is not a size: a pool may grow.
            var pool = input.Pools.FirstOrDefault(p => p.Owner == owner && p.Kind == kind) is { Set: true, Limit: > 0 } set ? set : null;
            if (pool != null && pool.Running >= pool.Limit)
            {
                // The pool counted the readings that are current, so the same ones name who holds it.
                var groups = who.Group(alike.Where(x => Pools.Current(x.Source, now)).Select(x => x.Job).ToArray());
                string share = groups.Length > 0 ? Share(change, groups) : string.Join(", ", pool.Holders);
                return (CauseKind.PoolBusy, Invariant($"{need} All {pool.Limit} {pool.Title} runners are busy{(share.Length > 0 ? ": " : "")}{share}."));
            }
            if (alike.Length == 0) return (CauseKind.Unknown, $"{need} QueueCanary can't tell whether one is online.");
            // With a set limit the number of runners is known, so what is said is how many of them are busy. A free
            // one may be offline, so it is never said to start soon.
            if (pool != null)
                return (CauseKind.Unknown, pool.Complete ? $"{need} One looks free, so QueueCanary can't tell what's in the way."
                    : Invariant($"{need} At least {pool.Running} of {pool.Limit} are busy. QueueCanary can't tell about the rest until every repository is checked."));
            return (CauseKind.Unknown, $"{need} {Using(change, who.Group(alike.Select(x => x.Job).ToArray()), alike.Length)}. QueueCanary can't tell how many there are.");
        }

        var hosted = input.Hosted.FirstOrDefault(p => p.Owner == owner) ?? new(owner, 0, 0, false);
        var macs = busy.Where(x => x.Job.Runner == Runner.Mac).ToArray();
        var all = busy.Where(x => x.Job.Hosted).ToArray();
        bool macsFull = mac && hosted.Macs > 0 && macs.Length >= hosted.Macs;
        if (macsFull || hosted.Hosted > 0 && all.Length >= hosted.Hosted)
        {
            var (held, limit) = macsFull ? (macs, hosted.Macs) : (all, hosted.Hosted);
            // Background readings are minutes old, so some of those jobs may have ended.
            string probably = held.Count(x => Pools.Current(x.Source, now)) >= limit ? "" : "probably ";
            var groups = who.Group(held.Select(x => x.Job).ToArray());
            string what = macsFull ? Invariant($"{limit}") : Invariant($"{limit} hosted runners");
            return (macsFull ? CauseKind.MacLimit : CauseKind.HostedLimit, groups.Length == 1
                ? $"{need} {(groups[0].Change == change.Id ? "Its own jobs are" : groups[0].Name + " is")} {probably}using all {what}."
                : $"{need} All {what} are {probably}busy: {Share(change, groups)}.");
        }
        if (hosted.Hosted == 0 || mac && hosted.Macs == 0)
            return (CauseKind.Unknown, $"{need} QueueCanary doesn't know {owner}'s limits, so it can't tell what's in the way.");
        if (!hosted.Complete)
            return (CauseKind.Unknown, Invariant($"{need} At least {(mac ? macs.Length : all.Length)} of {(mac ? hosted.Macs : hosted.Hosted)} are busy. QueueCanary can't tell about the rest until every repository is checked."));
        return (long)now - Queued(job) < SoonSeconds ? (CauseKind.Starting, $"{need} One looks free, so it should start soon.")
            : (CauseKind.Unknown, $"{need} One looks free, so QueueCanary can't tell what's in the way.");
    }

    /// Names who runs jobs, from one list of which change has which run. Without the list every job costs a pass over all changes.
    private sealed class Blame(CauseInput input, HashSet<string>? holders, Dictionary<(Repository, long), Change>? given)
    {
        private Dictionary<(Repository, long), Change>? owners = given;

        // The changes that run these jobs, the one with the most first. A job that no change lists goes by its repository.
        public (string Change, string Name, int Count)[] Group(Job[] jobs)
        {
            if (owners == null)
            {
                owners = [];
                foreach (var listed in input.Sources.SelectMany(s => s.Changes))
                foreach (long run in listed.Runs) owners.TryAdd((listed.Project, run), listed);
            }
            return jobs.GroupBy(j => owners.GetValueOrDefault((j.Project, j.RunId)))
                .Select(g =>
                {
                    if (g.Key != null) holders?.Add(g.Key.Id);
                    return (g.Key?.Id ?? "", g.Key == null ? g.First().Project.ShortName
                        : g.Key.Name.StartsWith('#') ? $"{g.Key.Project.ShortName} {g.Key.Name}" : $"{g.Key.Project.ShortName} ({g.Key.Name})", g.Count());
                })
                .OrderByDescending(g => g.Item3).ThenBy(g => g.Item2, StringComparer.Ordinal).ToArray();
        }
    }

    private static string Share(Change change, (string Change, string Name, int Count)[] groups)
    {
        var parts = groups.Take(groups.Length > 3 ? 2 : 3)
            .Select(g => Invariant($"{g.Count} in {(g.Change == change.Id ? "this change" : g.Name)}")).ToList();
        if (groups.Length > 3) parts.Add(Invariant($"{groups.Skip(2).Sum(g => g.Count)} elsewhere"));
        return parts.Count == 1 ? parts[0] : string.Join(", ", parts[..^1]) + " and " + parts[^1];
    }

    private static string Using(Change change, (string Change, string Name, int Count)[] groups, int count)
    {
        string first = groups[0].Change == change.Id ? "This change" : groups[0].Name;
        return groups.Length == 1 ? Invariant($"{first} is using {count}") : Invariant($"{first} and {groups.Length - 1} more are using {count}");
    }
}
