namespace QueueCanary.Core;

/// How long one job queued before a runner picked it up. Kind keeps pools apart that don't share runners.
public sealed record RunnerWait(string Owner, long JobId, string Project, string Kind, int Started, int Seconds)
{
    public const string Mac = "macOS", Hosted = "Hosted";

    public static string KindOf(Job job) => job.Runner switch
    {
        Runner.Mac => Mac,
        Runner.Linux or Runner.Windows => Hosted,
        // Jobs that ask for the same labels compete for the same self-hosted or custom runners.
        _ => LabelKind(job.Labels)
    };

    /// Labels in lower case, sorted and joined, so that their order, spacing and case do not split a pool.
    public static string LabelKind(string labels) =>
        string.Join(", ", labels.ToLowerInvariant().Split(',', StringSplitOptions.TrimEntries).Order(StringComparer.Ordinal));

    /// Null unless a runner really took the job after it queued. How the job ended doesn't matter.
    /// Rerunning failed jobs carries the passed ones over with their old start time, which is before the new job was created.
    public static RunnerWait? From(Job job) =>
        job.JobId > 0 && job.Labels.Length > 0 && job.Status is JobStatus.Running or JobStatus.Completed &&
        job.StartedAt is int started && job.QueuedAt is int queued && started >= queued
            ? new(job.Project.Owner, job.JobId, job.Project.Name, KindOf(job), started, started - queued) : null;
}
