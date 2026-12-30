using System.Globalization;
using QueueCanary.Core;

namespace QueueCanary.GitHub;

public sealed partial class ActionsFeed
{
    /// Finished runs created since a time, newest first. GitHub returns at most 1,000, so a very busy
    /// repository may not reach back that far.
    public async Task<Workflow[]> FinishedSinceAsync(Repository project, int from, CancellationToken token)
    {
        string since = DateTimeOffset.FromUnixTimeSeconds(from).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
        var result = new Dictionary<long, Workflow>();
        for (int page = 1; page <= 10; page++)
        {
            var json = await api.GetAsync(
                $"repos/{project.Owner}/{project.Id}/actions/runs?status=completed&created=%3E%3D{since}&per_page=100&page={page}", token);
            var items = json.GetProperty("workflow_runs");
            // A run that finishes meanwhile shifts the pages, so the same one can appear twice.
            foreach (var run in items.EnumerateArray().Select(ReadRun).Where(r => !r.Active)) result.TryAdd(run.Id, run);
            if (items.GetArrayLength() < 100) break;
        }
        return result.Values.ToArray();
    }

    public async Task<Job[]> JobsAsync(Repository project, Workflow run, CancellationToken token)
    {
        var items = await Pages($"repos/{project.Owner}/{project.Id}/actions/runs/{run.Id}/attempts/{run.Attempt}/jobs?", "jobs", token);
        return items.Select(item => ReadJob(project, run, item, Now, null, null)).ToArray();
    }
}
