using System.Globalization;
using QueueCanary.Core;

namespace QueueCanary.GitHub;

public sealed partial class ActionsFeed
{
    // An approval or a rerun can finish a run long after it was created. GitHub ends every run within 35 days
    // and allows reruns for 30.
    private const int LongestRun = 35 * 86400;

    /// Runs that finished since a time: all those created since then, and failures among older ones.
    /// GitHub can only search by creation time, and returns at most 1,000 runs per search. A single
    /// longer search would spend those on newer runs in a busy repository.
    public async Task<Workflow[]> FinishedSinceAsync(Repository project, int from, CancellationToken token)
    {
        static string Time(int at) =>
            DateTimeOffset.FromUnixTimeSeconds(at).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
        var runs = new List<Workflow>(await Search(project, "completed", $"%3E%3D{Time(from)}", token));
        foreach (string conclusion in Workflow.Failures)
            runs.AddRange(await Search(project, conclusion, $"{Time(from - LongestRun)}..{Time(from)}", token));
        return runs.Where(r => r.Finished >= from).DistinctBy(r => r.Id).ToArray();
    }

    private async Task<IEnumerable<Workflow>> Search(Repository project, string status, string created, CancellationToken token)
    {
        var result = new Dictionary<long, Workflow>();
        for (int page = 1; page <= 10; page++)
        {
            var json = await api.GetAsync(
                $"repos/{project.Owner}/{project.Id}/actions/runs?status={status}&created={created}&per_page=100&page={page}", token);
            var items = json.GetProperty("workflow_runs");
            // A run that finishes meanwhile shifts the pages, so the same one can appear twice.
            foreach (var run in items.EnumerateArray().Select(ReadRun).Where(r => !r.Active)) result.TryAdd(run.Id, run);
            if (items.GetArrayLength() < 100) break;
        }
        return result.Values;
    }

    public async Task<Job[]> JobsAsync(Repository project, Workflow run, CancellationToken token)
    {
        var items = await Pages($"repos/{project.Owner}/{project.Id}/actions/runs/{run.Id}/attempts/{run.Attempt}/jobs?", "jobs", token);
        return items.Select(item => ReadJob(project, run, item, Now, null, null)).ToArray();
    }
}
