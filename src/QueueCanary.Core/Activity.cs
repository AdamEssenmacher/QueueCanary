namespace QueueCanary.Core;

public enum JobStatus { Queued, Running, Completed }
public enum Runner { Mac, Linux, SelfHostedMac, Unknown }

public sealed record Repository(string Id, string Owner, string Name, bool Watched = true);

/// Times are in seconds relative to the session's epoch.
public sealed record Job(string Id, Repository Project, string Name, string Workflow, string Branch,
    int Run, int Attempt, Runner Runner, string Labels, JobStatus Status, int Since, int? End = null)
{
    public bool Hosted => Runner is Runner.Mac or Runner.Linux;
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
