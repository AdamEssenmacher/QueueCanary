using System.Text.Json;
using QueueCanary.Core;

namespace QueueCanary.GitHub;

public sealed record WaitingRun(Workflow Run, string Url);
public sealed record ProjectSample(Repository Project, int Observed, Job[] Jobs, Workflow[] Active,
    WaitingRun[] Waiting, string Error = "", int CheckedWaits = 0)
{
    public bool Fresh => Error.Length == 0;
    /// When this refresh began. Observed is when it ended, and work can appear in between.
    public int Started { get; init; }
    /// Every run read in this sample, including finished runs whose jobs were not loaded.
    public Workflow[] Runs { get; init; } = [];
    /// The last retained run that was reread, so the next check continues below it.
    public long Reread { get; init; }
    /// Runs this refresh found deleted on GitHub.
    public long[] Deleted { get; init; } = [];
    /// Saved runs to reread even when nothing recent mentions their change.
    public Workflow[] Recheck { get; init; } = [];
    /// Runs that need no further reread for a while.
    public long[] Rechecked { get; init; } = [];
    public static ProjectSample Empty(Repository project) => new(project, 0, [], [], [], "Connecting");
}

public sealed partial class ActionsFeed(IGitHubApi api, TimeProvider clock)
{
    private int Now => checked((int)clock.GetUtcNow().ToUnixTimeSeconds());

    public async Task<ProjectSample[]> RefreshAsync(string owner, ProjectSample[] previous, CancellationToken token)
    {
        try
        {
            var user = await api.GetAsync("user", token);
            if (!string.Equals(Text(user, "login"), owner, StringComparison.OrdinalIgnoreCase))
                throw new FeedException($"Switch gh to {owner}");
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            return previous.Select(p => p with { Error = Failure(e) }).ToArray();
        }

        return await ReadWatchedAsync(previous, token);
    }

    public async Task<ProjectSample[]> ReadWatchedAsync(ProjectSample[] previous, CancellationToken token)
    {
        var results = new ProjectSample[previous.Length];
        await Parallel.ForEachAsync(Enumerable.Range(0, previous.Length),
            new ParallelOptions { MaxDegreeOfParallelism = 3, CancellationToken = token }, async (i, ct) =>
            {
                var prior = previous[i];
                try { results[i] = await Fetch(prior, ct); }
                catch (Exception e) when (e is not (OperationCanceledException or FeedException { SignInRequired: true }))
                {
                    // Commit complete repositories only. An unavailable page never becomes a fresh zero.
                    results[i] = prior with { Error = Failure(e) };
                }
            });
        return results;
    }

    private static string Failure(Exception error) => error is FeedException ? error.Message : "Invalid GitHub response";
    private static string Text(JsonElement item, string name) =>
        item.TryGetProperty(name, out var value) ? value.GetString() ?? "" : "";

    internal async Task<ProjectSample> Fetch(ProjectSample prior, CancellationToken token)
    {
        int began = Now;
        var project = prior.Project;
        var path = $"repos/{project.Owner}/{project.Id}/actions/runs";
        var active = new Dictionary<(long, int), Workflow>();
        bool checkWaits = project.Watched && (prior.CheckedWaits == 0 || Now - prior.CheckedWaits >= 120);
        string[] filters = checkWaits ? ["queued", "in_progress", "waiting", "pending", "requested"]
                                      : ["queued", "in_progress"];
        foreach (string status in filters)
        {
            var list = await Pages($"{path}?status={status}&", "workflow_runs", token);
            foreach (var run in list.Select(ReadRun)) active[(run.Id, run.Attempt)] = run;
        }

        // Include the newest completed run even on a quiet repository. Never use a
        // recent-only window to estimate how many jobs are currently active.
        Workflow[] runs = [];
        if (project.Watched)
        {
            var recent = await api.GetAsync($"{path}?per_page=10", token);
            runs = recent.GetProperty("workflow_runs").EnumerateArray().Select(ReadRun).ToArray();
        }
        var completed = runs.FirstOrDefault(r => r.Status == "completed");
        foreach (var run in runs)
        {
            if (run.Status == "completed") active.Remove((run.Id, run.Attempt));
            else active[(run.Id, run.Attempt)] = run;
        }

        // Re-read disappearing attempts once. A newer rerun can have the same run ID.
        var targets = new Dictionary<(long, int), Workflow>(active);
        if (completed != null) targets[(completed.Id, completed.Attempt)] = completed;
        foreach (var run in prior.Active.Where(_ => project.Watched))
        {
            var key = (run.Id, run.Attempt);
            if (targets.ContainsKey(key)) continue;
            var latest = runs.FirstOrDefault(r => (r.Id, r.Attempt) == key)
                ?? ReadRun(await api.GetAsync($"{path}/{run.Id}/attempts/{run.Attempt}", token));
            targets[key] = latest;
            if (latest.Status != "completed") active[key] = latest;
        }

        var known = runs.ToDictionary(r => (r.Id, r.Attempt));
        foreach (var (key, run) in targets) known[key] = run;
        // Remember pull request numbers that GitHub stops reporting.
        var numbers = prior.Runs.Where(r => r.Origin.PullRequest > 0)
            .GroupBy(r => r.Id).ToDictionary(g => g.Key, g => g.First().Origin.PullRequest);
        var current = known.Values.Select(r => r.Origin.PullRequest == 0 && numbers.TryGetValue(r.Id, out int number)
            ? r with { Origin = r.Origin with { PullRequest = number } } : r).ToArray();
        // Newer runs push finished ones off the page. While a change is still visible,
        // keep the finished runs of its newest commit because they decide its result.
        var finished = prior.Runs.Where(r => !r.Active && !known.ContainsKey((r.Id, r.Attempt)));
        var seen = Change.Sort(current.Concat(finished))
            .Where(g => g.Any(r => known.ContainsKey((r.Id, r.Attempt))))
            .SelectMany(g =>
            {
                string newest = g.MaxBy(r => r.Id)!.Origin.Commit;
                return g.Where(r => known.ContainsKey((r.Id, r.Attempt)) || r.Origin.Commit == newest);
            }).ToArray();

        // A rerun can start and finish between checks without appearing in any list. Reread a few
        // retained runs that did not pass, on the same slower schedule as the waiting searches.
        var listed = known.Values.Concat(seen).Select(r => r.Id).ToHashSet();
        // The app spaces out rechecks of saved runs itself.
        var stale = seen.Where(r => checkWaits && !known.ContainsKey((r.Id, r.Attempt)) && r.Unsuccessful)
            .Concat(prior.Recheck.Where(r => !listed.Contains(r.Id)))
            .OrderBy(r => prior.Reread > 0 && r.Id >= prior.Reread).ThenByDescending(r => r.Id).Take(5).ToArray();
        var deleted = new List<long>();
        var rechecked = new List<long>();
        foreach (var run in stale)
        {
            Workflow? latest = null;
            try { latest = ReadRun(await api.GetAsync($"{path}/{run.Id}", token)); }
            // A deleted run no longer decides anything.
            catch (FeedException e) when (e.NotFound) { }
            // A forbidden read will not change soon, so it waits as long as a successful one.
            catch (FeedException e) when (e.Message == "Access unavailable") { rechecked.Add(run.Id); continue; }
            // Everything else in this refresh is complete, so keep the last known result and try again later.
            catch (FeedException e) when (!e.SignInRequired && e.Message != "Rate limited") { continue; }
            rechecked.Add(run.Id);
            // Approving a held run changes its result but not its attempt.
            if (latest != null && (latest.Attempt, latest.Status, latest.Conclusion) == (run.Attempt, run.Status, run.Conclusion))
                continue;
            seen = seen.Where(r => r != run).ToArray();
            if (latest == null)
            {
                deleted.Add(run.Id);
                continue;
            }
            if (latest.Origin.PullRequest == 0)
                latest = latest with { Origin = latest.Origin with { PullRequest = run.Origin.PullRequest } };
            seen = [.. seen, latest];
            if (latest.Active) active[(latest.Id, latest.Attempt)] = targets[(latest.Id, latest.Attempt)] = latest;
        }

        var jobs = new Dictionary<string, Job>();
        var waiting = new List<WaitingRun>();
        var previous = prior.Jobs.ToDictionary(j => j.Id);
        foreach (var (key, run) in targets)
        {
            string address = $"https://github.com/{project.Owner}/{project.Id}/actions/runs/{run.Id}";
            var previousJobs = prior.Jobs.Where(j => j.RunId == run.Id && j.Attempt == run.Attempt).ToArray();
            if (run.Status == "completed" && previousJobs.Length > 0 &&
                previousJobs.All(j => j.Status == JobStatus.Completed) &&
                !prior.Active.Any(a => (a.Id, a.Attempt) == key))
            {
                foreach (var job in previousJobs) jobs[job.Id] = job;
                continue;
            }
            var items = await Pages($"{path}/{run.Id}/attempts/{run.Attempt}/jobs?", "jobs", token);
            int observed = Now;
            if (run.Status != "completed" && items.Count == 0)
                waiting.Add(new(run, $"{address}/attempts/{run.Attempt}"));
            foreach (var item in items)
            {
                string id = Job.Key(project, run.Id, run.Attempt, item.GetProperty("id").GetInt64());
                var job = ReadJob(project, run, item, observed, previous.GetValueOrDefault(id),
                    prior.Fresh && observed - prior.Observed <= HistoryAnalysis.MaxGap ? prior.Started : null);
                if (project.Watched || job.Status != JobStatus.Completed) jobs[id] = job;
            }
        }
        return new(project, Now, jobs.Values.ToArray(), active.Values.ToArray(), waiting.ToArray(),
            CheckedWaits: checkWaits ? Now : prior.CheckedWaits) {
                Started = began, Runs = seen, Reread = stale.Length > 0 ? stale[^1].Id : prior.Reread,
                Deleted = deleted.ToArray(), Rechecked = rechecked.ToArray()
            };
    }

    private static Job ReadJob(Repository project, Workflow run, JsonElement item, int observed, Job? old, int? lastCheck)
    {
        long jobId = item.GetProperty("id").GetInt64();
        string raw = Text(item, "status");
        var status = raw switch
        {
            "in_progress" => JobStatus.Running,
            "queued" => JobStatus.Queued,
            "completed" => JobStatus.Completed,
            "waiting" => JobStatus.Waiting,
            "pending" => JobStatus.Pending,
            "requested" => JobStatus.Requested,
            _ => JobStatus.Other
        };
        if (run.Status == "completed" && status != JobStatus.Completed) throw new FeedException("Run changing · retrying");
        var labels = item.GetProperty("labels").EnumerateArray().Select(x => x.GetString() ?? "").ToArray();
        int? end = status == JobStatus.Completed ? Timestamp(item, "completed_at") ?? observed : null;
        int? started = Timestamp(item, "started_at");
        // GitHub gives a start time even to jobs that never got a runner, usually their creation time.
        bool ran = item.TryGetProperty("runner_id", out var runner) && runner.ValueKind == JsonValueKind.Number && runner.GetInt64() > 0;
        // An approval or another run can hold a job after GitHub creates it, and GitHub doesn't report
        // when it was released. Trust the creation time of a job seen in the queue, or one that started
        // before the next check. Otherwise the job may have been held for hours.
        int? queued = status is not (JobStatus.Queued or JobStatus.Running or JobStatus.Completed) ? null
            : old == null ? Timestamp(item, "created_at") is int created && (status == JobStatus.Queued || created >= lastCheck) ? created : null
            : old.Status is JobStatus.Queued or JobStatus.Running or JobStatus.Completed ? old.QueuedAt
            : status == JobStatus.Queued ? observed : null;
        int since = status is JobStatus.Running or JobStatus.Completed ? started ?? end ?? observed
            : queued ?? (lastCheck != null && old?.Status == status && old.RawStatus == raw ? old.Since : observed);
        return new Job(Job.Key(project, run.Id, run.Attempt, jobId), project, Text(item, "name"), run.Name, run.Branch,
            run.Number, run.Attempt, Classify(labels), string.Join(", ", labels), status, since, end, run.Id,
            Job.Link(project, run.Id, jobId), Text(item, "conclusion"), raw, jobId, ran ? started : null) { QueuedAt = queued };
    }

    private async Task<List<JsonElement>> Pages(string prefix, string field, CancellationToken token)
    {
        var result = new List<JsonElement>();
        for (int page = 1; page <= 10; page++)
        {
            var json = await api.GetAsync($"{prefix}per_page=100&page={page}", token);
            int count = json.GetProperty("total_count").GetInt32();
            var values = json.GetProperty(field);
            result.AddRange(values.EnumerateArray());
            if (result.Count == count && count < 1000)
            {
                if (result.Select(x => x.GetProperty("id").GetInt64()).Distinct().Count() != count)
                    throw new FeedException("Page changed · retrying");
                return result;
            }
            if (result.Count > count) break;
            if (values.GetArrayLength() < 100) break;
        }
        throw new FeedException("Incomplete pagination");
    }

    private static int? Timestamp(JsonElement item, string field) =>
        item.TryGetProperty(field, out var value) && value.ValueKind == JsonValueKind.String &&
        value.TryGetDateTimeOffset(out var timestamp) ? checked((int)timestamp.ToUnixTimeSeconds()) : null;

    private static Workflow ReadRun(JsonElement item) => new(item.GetProperty("id").GetInt64(),
        item.GetProperty("run_attempt").GetInt32(), item.GetProperty("run_number").GetInt32(),
        Text(item, "name"), Text(item, "head_branch"), item.GetProperty("status").GetString()!, Text(item, "conclusion"))
    {
        Origin = new(Text(item, "event"), Text(item, "display_title"), Text(item, "head_sha"),
            Nested(item, "head_repository", "full_name"), Nested(item, "actor", "login"), PullRequest(item)),
        WorkflowId = Id(item, "workflow_id"), Created = Timestamp(item, "created_at") ?? 0,
        Finished = Text(item, "status") == "completed" ? Timestamp(item, "updated_at") ?? 0 : 0
    };

    private static string Nested(JsonElement item, string name, string field) =>
        item.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Object ? Text(value, field) : "";

    private static long Id(JsonElement item, params string[] path)
    {
        foreach (string name in path)
            if (item.ValueKind != JsonValueKind.Object || !item.TryGetProperty(name, out item)) return 0;
        return item.ValueKind == JsonValueKind.Number ? item.GetInt64() : 0;
    }

    // One commit can sit on several branches, and GitHub also lists pull requests opened inside forks.
    // Only accept one from this run's branch into this repository.
    private static int PullRequest(JsonElement item) =>
        item.TryGetProperty("pull_requests", out var pulls) && pulls.ValueKind == JsonValueKind.Array
            ? pulls.EnumerateArray().Where(p => Nested(p, "head", "ref") == Text(item, "head_branch") &&
                    Id(p, "base", "repo", "id") is > 0 and var target && target == Id(item, "repository", "id"))
                .Select(p => p.GetProperty("number").GetInt32()).FirstOrDefault() : 0;

    public static Runner Classify(string[] labels)
    {
        var images = labels.Select(x => x.ToLowerInvariant()).ToArray();
        if (images.Contains("self-hosted"))
            return images.Any(x => x.StartsWith("macos") || x.StartsWith("xcode-"))
                ? Runner.SelfHostedMac : Runner.SelfHosted;
        if (images.Length != 1) return Runner.Unknown;
        return images[0] switch
        {
            "xcode-27" or "macos-latest" or "macos-13" or "macos-14" or "macos-15" or "macos-26"
                or "macos-15-intel" or "macos-26-intel" => Runner.Mac,
            "ubuntu-latest" or "ubuntu-22.04" or "ubuntu-24.04" or "ubuntu-24.04-arm"
                or "ubuntu-22.04-arm" => Runner.Linux,
            "windows-latest" or "windows-2022" or "windows-2025" => Runner.Windows,
            _ => Runner.Unknown
        };
    }
}
