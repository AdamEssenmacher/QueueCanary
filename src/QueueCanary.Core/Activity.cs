namespace QueueCanary.Core;

public enum JobStatus { Queued, Running, Waiting, Pending, Requested, Other, Completed }
public enum Runner { Mac, Linux, Windows, SelfHosted, SelfHostedMac, Unknown }

public sealed record Repository(string Id, string Owner, string Name, bool Watched = true)
{
    public string ShortName => Name == "GoogleApisForiOSComponents" ? "Google APIs" : Name;
}

/// Times are in seconds relative to the session's epoch.
/// StartedAt is when a runner started the job, or null if none did.
public sealed record Job(string Id, Repository Project, string Name, string Workflow, string Branch,
    int Run, int Attempt, Runner Runner, string Labels, JobStatus Status, int Since, int? End = null,
    long RunId = 0, string Url = "", string Conclusion = "", string RawStatus = "",
    long JobId = 0, int? StartedAt = null)
{
    /// When the job began waiting for a runner. Null while it is held for another reason, or if unknown.
    public int? QueuedAt { get; init; }
    public bool Hosted => Runner is Runner.Mac or Runner.Linux or Runner.Windows;
    public static string Key(Repository p, long run, int attempt, long job) => $"{p.Owner}/{p.Id}/{run}/{attempt}/{job}";
    public static string Link(Repository p, long run, long job) =>
        $"https://github.com/{p.Owner}/{p.Id}/actions/runs/{run}/job/{job}";
}

public sealed record Usage(int Hosted, int Macs, int Queued, int MacQueued)
{
    public static Usage ForOwner(IEnumerable<Job> jobs, string owner)
    {
        int active = 0, macs = 0, waiting = 0, macWaiting = 0;
        foreach (var job in jobs.Where(j => j.Project.Owner == owner && j.Hosted).DistinctBy(j => j.Id))
        {
            if (job.Status == JobStatus.Running)
            {
                active++;
                if (job.Runner == Runner.Mac) macs++;
            }
            if (job.Status == JobStatus.Queued)
            {
                waiting++;
                if (job.Runner == Runner.Mac) macWaiting++;
            }
        }
        return new(active, macs, waiting, macWaiting);
    }
}
