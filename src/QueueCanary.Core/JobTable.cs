namespace QueueCanary.Core;

// The All jobs table: which jobs it shows, in what order, and the words around it. These types cross no contract.

/// Live is every status but Completed. All includes finished jobs.
public enum StatusFilter { Live, All, Queued, Running, Waiting, Pending, Requested, Other, Completed }
public enum RepositoryScope { All, One, Others }
public enum RunnerFilter { All, Mac, Hosted, SelfHosted }
public enum JobColumn { Attention, Status, Job, Change, Repository, Runner, Time }

/// A job with what the table must know about its repository. Observed is when the repository was last read.
public sealed record TableJob(Job Job, Change? Change, bool Watched, bool Stale, int Observed);
/// Repository is a repository key (owner/name) and matters when Scope is One. Change is a change key, or "" for every change.
public sealed record TableQuery(StatusFilter Status, RepositoryScope Scope, string Repository, RunnerFilter Runner, string Change,
    string Text, JobColumn Column, bool Descending);
/// Count is what picking the facet would show. Picking one leaves a change's jobs, so while a change is open no facet is Chosen.
public sealed record TableFacet(string Key, string Title, int Count, bool Chosen, string Note);
public sealed record TableResult(TableQuery Query, TableJob[] Rows, string Title, string Counts, string Note, string Empty,
    bool CanReset, TableFacet[] Statuses, TableFacet[] Repositories, (string Key, string Title)[] Runners, (string Key, string Title)[] Columns);

public static class JobTable
{
    public static TableQuery Start { get; } =
        new(StatusFilter.Live, RepositoryScope.All, "", RunnerFilter.All, "", "", JobColumn.Attention, false);

    // In the order of RunnerFilter and JobColumn, so an index is a member.
    private static readonly (string Key, string Title)[] RunnerChoices =
        [("runner/all", "Any runner"), ("runner/mac", "Macs"), ("runner/hosted", "GitHub-hosted"), ("runner/selfhosted", "Self-hosted")];
    private static readonly (string Key, string Title)[] ColumnChoices =
        [("column/attention", "Needs attention"), ("column/status", "Status"), ("column/job", "Job"), ("column/change", "Change"),
            ("column/repository", "Repository"), ("column/runner", "Runner"), ("column/time", "Time")];
    private static readonly JobStatus[] Attention = [JobStatus.Queued, JobStatus.Waiting, JobStatus.Pending, JobStatus.Requested,
        JobStatus.Running, JobStatus.Other, JobStatus.Completed];
    private static readonly (JobStatus Status, string Word)[] CountWords = [(JobStatus.Running, "running"), (JobStatus.Queued, "queued"),
        (JobStatus.Pending, "pending"), (JobStatus.Waiting, "waiting"), (JobStatus.Requested, "requested"), (JobStatus.Other, "other"),
        (JobStatus.Completed, "finished")];
    private const StringComparison Loose = StringComparison.OrdinalIgnoreCase;

    /// Reads a saved place: "", "@other", "@status/{word}", "@change/{key}", a bare repository name or owner/name.
    /// Repositories are the keys known now, and the result carries their casing. Anything else gives Start.
    /// A bare name opens the first key that ends in it, so the caller lists watched repositories first.
    public static TableQuery Resolve(string saved, string[] repositories)
    {
        if (saved == "@other") return Start with { Scope = RepositoryScope.Others };
        if (saved.StartsWith("@status/", StringComparison.Ordinal))
            return Named<StatusFilter>(saved[8..].ToLowerInvariant()) is { } status ? Start with { Status = status } : Start;
        if (saved.StartsWith("@change/", StringComparison.Ordinal) && saved.Length > 8) return Start with { Change = saved[8..] };
        if (saved.Length == 0 || saved[0] == '@') return Start;
        bool whole = saved.Contains('/');
        string? found = repositories.FirstOrDefault(key => string.Equals(whole ? key : key[(key.IndexOf('/') + 1)..], saved, Loose));
        return found == null ? Start : Start with { Scope = RepositoryScope.One, Repository = found };
    }

    /// Applies one facet or choice key. A status or repository also leaves a change's jobs. An unknown key changes nothing.
    public static TableQuery Pick(TableQuery query, string key)
    {
        int slash = key.IndexOf('/');
        string word = key[(slash + 1)..];
        switch (slash < 0 ? "" : key[..slash])
        {
            case "status" when Named<StatusFilter>(word) is { } status: return query with { Status = status, Change = "" };
            case "runner" when Named<RunnerFilter>(word) is { } runner: return query with { Runner = runner };
            case "column" when Named<JobColumn>(word) is { } column:
                return query with { Column = column, Descending = column == query.Column && !query.Descending };
            case "repository" when word == "*": return query with { Scope = RepositoryScope.All, Repository = "", Change = "" };
            case "repository" when word == "@others": return query with { Scope = RepositoryScope.Others, Repository = "", Change = "" };
            // A repository key is owner/name, and neither part can hold "@".
            case "repository" when word.Split('/') is [{ Length: > 0 }, { Length: > 0 }] && !word.Contains('@'):
                return query with { Scope = RepositoryScope.One, Repository = word, Change = "" };
            default: return query;
        }
    }

    public static bool Includes(TableQuery query, TableJob job) =>
        (query.Status == StatusFilter.All || (query.Status == StatusFilter.Live ? job.Job.Status != JobStatus.Completed
            : Filter(job.Job.Status) == query.Status))
        && query.Scope switch
        {
            RepositoryScope.One => string.Equals(Key(job.Job.Project), query.Repository, Loose),
            RepositoryScope.Others => !job.Watched,
            _ => true
        }
        && query.Runner switch
        {
            RunnerFilter.Mac => job.Job.Runner is Runner.Mac or Runner.SelfHostedMac,
            RunnerFilter.Hosted => job.Job.Hosted,
            RunnerFilter.SelfHosted => job.Job.Runner is Runner.SelfHosted or Runner.SelfHostedMac,
            _ => true
        }
        && (query.Change.Length == 0 || job.Change?.Id == query.Change)
        && Finds(query.Text, job);

    /// True for the row that Row or Build makes of a workflow run that has no jobs yet. Its key is the run's key.
    public static bool IsWorkflow(TableJob row) => row.Job.Id == $"{Key(row.Job.Project)}/{row.Job.RunId}";

    /// The row of a workflow run that has no jobs yet, in the repository the caller read it from.
    public static TableJob Row(Workflow run, Repository project, Change? change, bool watched, bool stale, int observed)
    {
        var status = run.Status switch
        {
            "queued" => JobStatus.Queued, "in_progress" => JobStatus.Running, "waiting" => JobStatus.Waiting,
            "pending" => JobStatus.Pending, "requested" => JobStatus.Requested, _ => JobStatus.Other
        };
        return new(new Job($"{Key(project)}/{run.Id}", project, run.Name, run.Name, run.Branch, run.Number, run.Attempt, Runner.Unknown, "",
            status, run.Created, RunId: run.Id, RawStatus: run.Status), change, watched, stale, observed);
    }

    /// Waiting holds active runs that have no jobs yet. Each becomes a row of its own that Counts leaves out.
    /// A run does not say which repository it is in, so only the change of a given job that lists it can place it.
    /// Any other run is left out: the caller, who knows its repository, passes it among the jobs as a Row.
    public static TableResult Build(TableQuery query, TableJob[] jobs, Workflow[] waiting, int now)
    {
        var all = jobs.Concat(waiting.Select(run => Place(run, jobs)).OfType<TableJob>()).DistinctBy(r => r.Job.Id).ToArray();
        var rows = all.Where(r => Includes(query, r)).ToArray();
        Array.Sort(rows, Order(query, now));

        // A facet counts what picking it would show: the other filters apply, its own does not, and Pick leaves the change.
        // So while a change is open the table is not what any facet shows, and none is chosen.
        bool open = query.Change.Length > 0;
        var free = query with { Change = "" };
        var anyStatus = all.Where(r => Includes(free with { Status = StatusFilter.All }, r)).ToArray();
        var statuses = new List<TableFacet>
            { new("status/live", "All jobs", anyStatus.Count(r => r.Job.Status != JobStatus.Completed), !open && query.Status == StatusFilter.Live, "") };
        foreach (var status in Enum.GetValues<JobStatus>())
            if (all.Any(r => r.Job.Status == status) || query.Status == Filter(status))
                statuses.Add(new($"status/{status.ToString().ToLowerInvariant()}", Word(Filter(status)),
                    anyStatus.Count(r => r.Job.Status == status), !open && query.Status == Filter(status), ""));

        var anywhere = all.Where(r => Includes(free with { Scope = RepositoryScope.All }, r)).ToArray();
        bool one = query.Scope == RepositoryScope.One;
        bool Here(TableJob r) => one && string.Equals(Key(r.Job.Project), query.Repository, Loose);
        var places = all.GroupBy(r => Key(r.Job.Project), StringComparer.OrdinalIgnoreCase).Select(g => g.First())
            .OrderBy(r => r.Job.Project.ShortName, StringComparer.OrdinalIgnoreCase).ThenBy(r => Key(r.Job.Project), StringComparer.Ordinal).ToArray();
        var chosen = places.FirstOrDefault(Here);
        string name = chosen?.Job.Project.ShortName ?? query.Repository[(query.Repository.IndexOf('/') + 1)..];
        var repositories = new List<TableFacet>
            { new("repository/*", "All repositories", anywhere.Length, !open && query.Scope == RepositoryScope.All, "") };
        // The query's repository stays listed when it is not watched or has no jobs left.
        repositories.AddRange(places.Where(r => r.Watched || Here(r)).Select(r => new TableFacet($"repository/{Key(r.Job.Project)}",
            r.Job.Project.ShortName, anywhere.Count(x => Key(x.Job.Project).Equals(Key(r.Job.Project), Loose)), !open && Here(r), Seen(r, now))));
        if (one && chosen == null) repositories.Add(new($"repository/{query.Repository}", name, 0, !open, ""));
        if (places.Any(r => !r.Watched) || query.Scope == RepositoryScope.Others)
            repositories.Add(new("repository/@others", "Other repositories", anywhere.Count(r => !r.Watched),
                !open && query.Scope == RepositoryScope.Others, ""));

        string title = open ? all.FirstOrDefault(r => r.Change?.Id == query.Change)?.Change?.Title ?? "Change"
            : one ? name
            : query.Scope == RepositoryScope.Others ? "Other repositories"
            : query.Status is StatusFilter.Live or StatusFilter.All ? "All jobs" : $"{Word(query.Status)} jobs";
        var real = rows.Where(r => !IsWorkflow(r)).ToArray();
        string counts = string.Join(" · ", CountWords.Select(w => (Count: real.Count(r => r.Job.Status == w.Status), w.Word))
            .Where(x => x.Count > 0).Select(x => $"{x.Count} {x.Word}"));
        // The sort is no filter, and neither is a search for spaces alone.
        bool filtered = query with { Text = query.Text.Trim(), Column = Start.Column, Descending = Start.Descending } != Start;
        return new(query, rows, title, counts.Length > 0 ? counts : "No jobs", chosen == null ? "" : Seen(chosen, now),
            rows.Length > 0 ? "" : filtered ? "No jobs match." : "Nothing is running or waiting.", filtered,
            statuses.ToArray(), repositories.ToArray(), RunnerChoices, ColumnChoices);
    }

    private static string Key(Repository project) => $"{project.Owner}/{project.Id}";

    // The seven statuses follow Live and All in JobStatus's own order.
    private static StatusFilter Filter(JobStatus status) => (StatusFilter)((int)status + 2);

    private static string Word(StatusFilter status) => status == StatusFilter.Completed ? "Finished" : status.ToString();

    private static T? Named<T>(string word) where T : struct, Enum
    {
        foreach (var value in Enum.GetValues<T>())
            if (value.ToString().ToLowerInvariant() == word) return value;
        return null;
    }

    private static string Seen(TableJob row, int now) =>
        row.Stale && row.Observed > 0 ? $"Last seen {Glance.Duration(Math.Max(0, now - row.Observed))} ago" : "";

    // Every word must be found, each in any field.
    private static bool Finds(string text, TableJob row)
    {
        var project = row.Job.Project;
        string[] fields = [row.Job.Name, row.Job.Workflow, row.Change?.Title ?? "", row.Job.Branch, Key(project), project.Name,
            project.ShortName, row.Job.Labels];
        return text.Split(' ', StringSplitOptions.RemoveEmptyEntries).All(word => fields.Any(field => field.Contains(word, Loose)));
    }

    /// The time a row shows. A stale repository's clock stopped when it was last read.
    private static int Seconds(TableJob row, int now) =>
        Math.Max(0, (row.Job.End ?? (row.Stale && row.Observed > 0 ? row.Observed : now)) - row.Job.Since);

    // Keys are unique, so with the key as the last tie-break every order is total and the reverse is its exact mirror.
    private static Comparison<TableJob> Order(TableQuery query, int now)
    {
        Comparison<TableJob> by = query.Column switch
        {
            JobColumn.Attention => (a, b) => Array.IndexOf(Attention, a.Job.Status).CompareTo(Array.IndexOf(Attention, b.Job.Status)) is var rank
                && rank != 0 ? rank : Seconds(b, now).CompareTo(Seconds(a, now)),
            JobColumn.Time => (a, b) => Seconds(a, now).CompareTo(Seconds(b, now)),
            var column => (a, b) => string.Compare(Text(column, a), Text(column, b), Loose)
        };
        return (a, b) =>
        {
            int order = by(a, b);
            return Math.Sign(order != 0 ? order : string.CompareOrdinal(a.Job.Id, b.Job.Id)) * (query.Descending ? -1 : 1);
        };
    }

    private static string Text(JobColumn column, TableJob row) => column switch
    {
        JobColumn.Status => StatusText(row.Job),
        JobColumn.Job => row.Job.Name,
        JobColumn.Change => row.Change?.Title ?? "",
        JobColumn.Repository => row.Job.Project.ShortName,
        _ => RunnerText(row.Job)
    };

    // The words the Status and Runner columns sort by.
    private static string StatusText(Job job) => job.Status switch
    {
        JobStatus.Waiting => "Waiting for approval",
        JobStatus.Pending => "Held by a concurrency group",
        JobStatus.Completed => job.Conclusion switch
        {
            "success" => "Passed", "failure" => "Failed", "cancelled" => "Cancelled", "skipped" => "Skipped",
            "timed_out" => "Timed out", "" => "Finished", var other => other
        },
        JobStatus.Other => job.RawStatus.Length > 0 ? job.RawStatus : "Other",
        var status => status.ToString()
    };

    private static string RunnerText(Job job) => job.Runner switch
    {
        Runner.Mac => "macOS",
        Runner.Linux => "Linux",
        Runner.Windows => "Windows",
        Runner.Unknown => "Unknown",
        _ => $"Self-hosted · {job.Labels}"
    };

    private static TableJob? Place(Workflow run, TableJob[] jobs) =>
        jobs.FirstOrDefault(j => j.Change?.Runs.Contains(run.Id) == true) is { } listed
            ? Row(run, listed.Job.Project, listed.Change, listed.Watched, listed.Stale, listed.Observed) : null;
}
