using static System.FormattableString;

namespace QueueCanary.Core;

/// The limits pools are held to. Hosted is what Settings holds for GitHub's own runners: Macs and Hosted for the first
/// of the viewer's owners, ContributorMacs and ContributorHosted for the second. Set holds the limits the user gave
/// other pools, by pool key. A limit of zero or less sets none, and a later entry for a key replaces an earlier one.
public sealed record PoolLimits(ReferenceLimits Hosted, (string Key, int Limit)[] Set);

/// One owner's runners of one kind, which jobs compete for. Key is "{owner}|{kind}".
/// Running and Queued count jobs in the repositories that could be read. A limit of zero is unknown.
/// Set means the user gave this limit here. Adjustable means they may. Seen is the most that was ever seen running at
/// once, and is never a limit. Complete is false when a repository of the owner could not be read or was read too
/// long ago, so more may be running. Holders names the changes whose jobs are running, the one with the most first.
public sealed record Pool(string Key, string Owner, string Kind, string Title, int Running, int Queued, int Limit, bool Set, int Seen,
    bool Adjustable, bool Complete, string[] Holders, string Text);

/// Groups running and queued jobs into pools. A job is in the pool of its owner and its kind, and a job on one of
/// GitHub's Macs is in the owner's Hosted pool as well, because that limit covers every GitHub-hosted job.
public static class Pools
{
    /// The kind of runner a job competes for: "macOS", "Hosted", or its labels in lower case, sorted and joined.
    public static string KindOf(Job job) => RunnerWait.KindOf(job);

    /// Remembered holds the Seen of earlier calls by pool key. Owners lists the viewer's owners, and their pools come
    /// first in that order. A pool with no limit and nothing running or queued is left out.
    public static Pool[] Build(GlanceSource[] sources, PoolLimits limits, (string Key, int Seen)[] remembered, string[] owners, int now)
    {
        var changes = new Dictionary<(Repository, long), Change>();
        foreach (var change in sources.SelectMany(s => s.Changes))
        foreach (long run in change.Runs) changes.TryAdd((change.Project, run), change);

        // A repository that couldn't be read says nothing about what runs now.
        var jobs = sources.Where(s => s.Fresh).SelectMany(s => s.Jobs)
            .Where(j => j.Status is JobStatus.Running or JobStatus.Queued).DistinctBy(j => j.Id)
            .SelectMany(j => Kinds(j).Select(kind => (Owner: j.Project.Owner, Kind: kind, Job: j)))
            .ToLookup(x => (x.Owner, x.Kind), x => x.Job);
        var set = new Dictionary<string, int>();
        foreach (var (key, limit) in limits.Set) set[key] = limit;
        var seen = new Dictionary<string, int>();
        foreach (var (key, most) in remembered) seen[key] = Math.Max(most, seen.GetValueOrDefault(key));

        // Pools that have a limit are listed even when nothing uses them.
        var found = jobs.Select(g => g.Key)
            .Concat(owners.Take(2).SelectMany(o => new[] { (o, RunnerWait.Mac), (o, RunnerWait.Hosted) }))
            .Concat(set.Keys.Select(Split))
            .Where(p => p.Item1.Length > 0 && p.Item2.Length > 0).Distinct();
        var complete = new Dictionary<string, bool>();
        var pools = new List<Pool>();
        foreach (var (owner, kind) in found)
        {
            string key = $"{owner}|{kind}";
            int place = Array.IndexOf(owners, owner);
            // Settings holds the limits of GitHub's own runners for two owners. Every other limit is set on the pool.
            bool reference = place is 0 or 1 && kind is RunnerWait.Mac or RunnerWait.Hosted;
            int limit = Math.Max(0, !reference ? set.GetValueOrDefault(key) : (place, kind) switch
            {
                (0, RunnerWait.Mac) => limits.Hosted.Macs,
                (0, _) => limits.Hosted.Hosted,
                (_, RunnerWait.Mac) => limits.Hosted.ContributorMacs,
                _ => limits.Hosted.ContributorHosted
            });
            var running = jobs[(owner, kind)].Where(j => j.Status == JobStatus.Running).ToArray();
            int queued = jobs[(owner, kind)].Count(j => j.Status == JobStatus.Queued);
            if (limit == 0 && running.Length == 0 && queued == 0) continue;
            if (!complete.TryGetValue(owner, out bool whole))
            {
                var read = sources.Where(s => s.Project.Owner == owner).ToArray();
                // An older reading may have changed since, as the glance's "probably" says.
                whole = complete[owner] = read.Length > 0 && read.All(s => s.Fresh && (long)now - s.Observed <= HistoryAnalysis.MaxGap);
            }
            int most = Math.Max(running.Length, seen.GetValueOrDefault(key));
            pools.Add(new(key, owner, kind, kind, running.Length, queued, limit, !reference && limit > 0, most, !reference, whole,
                Holders(running, changes), Text(running.Length, limit, most)));
        }
        return pools.OrderBy(p => Array.IndexOf(owners, p.Owner) is >= 0 and int at ? at : int.MaxValue)
            .ThenBy(p => p.Owner, StringComparer.Ordinal)
            .ThenBy(p => p.Kind == RunnerWait.Mac ? 0 : p.Kind == RunnerWait.Hosted ? 1 : 2)
            .ThenBy(p => p.Title, StringComparer.Ordinal).ToArray();
    }

    // A job with no labels names no runners, so it is in no pool.
    private static string[] Kinds(Job job) => job.Runner == Runner.Mac ? [RunnerWait.Mac, RunnerWait.Hosted]
        : KindOf(job) is { Length: > 0 } kind ? [kind] : [];

    // No owner's name holds the separator, so the first one ends the owner. A key without one names no pool.
    private static (string Owner, string Kind) Split(string key) =>
        key.IndexOf('|') is > 0 and int bar ? (key[..bar], key[(bar + 1)..]) : ("", "");

    private static string Text(int running, int limit, int seen) =>
        limit > 0 ? running >= limit ? "Full" : Invariant($"{running} of {limit} running")
        : running > 0 ? Invariant($"At least {running} running") : Invariant($"Most seen: {seen}");

    // Named as the glance names them: "OAHU #1093", "Peerless (main)". A job that no change lists goes by its repository.
    private static string[] Holders(Job[] running, Dictionary<(Repository, long), Change> changes) => running
        .GroupBy(j => changes.GetValueOrDefault((j.Project, j.RunId)) switch
        {
            { PullRequest: > 0 } pull => $"{pull.Project.ShortName} #{pull.PullRequest}",
            { Branch.Length: > 0 } push => $"{push.Project.ShortName} ({push.Branch})",
            _ => j.Project.ShortName
        })
        .OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.Ordinal).Select(g => g.Key).ToArray();
}
