using QueueCanary.App;
using QueueCanary.Core;

/// The All jobs table's rules, and the four selection checks that the Mac smoke test ran in Swift.
[ReplayFixture]
internal static class JobTableFixtures
{
    private const string Owner = "fixture-owner";
    private const int Now = 1000;
    private static readonly Repository A = new("a", Owner, "Alpha"), B = new("b", Owner, "Beta"),
        C = new("c", Owner, "Gamma", false), Tools = new("tools", "other", "Tools", false);
    private static readonly Change Login = new($"{Owner}/a/pull/{Owner}/a:topic-branch", A, "Fix the login page", "topic-branch", 7,
        true, ChangeStatus.Running, true, 1, 2, [10, 11]);
    private static readonly Change Docs = new($"{Owner}/b/push/main/abc", B, "Ship the docs", "main", 0, true, ChangeStatus.Waiting, true, 0, 0, [20]);

    // Seconds shown at 1000: q2 950, q1 900, w1 800, r1 700, p1 600, x1 500, o1 470 (stale, read at 820), c1 200.
    private static readonly TableJob[] Jobs =
    [
        Row("r1", A, "Unit tests", JobStatus.Running, Runner.Linux, "ubuntu-latest", 300, Login, branch: "topic-branch"),
        Row("q1", A, "Build app", JobStatus.Queued, Runner.Mac, "macos-latest", 100, Login, branch: "topic-branch"),
        Row("q2", A, "Build docs", JobStatus.Queued, Runner.Mac, "macos-latest", 50),
        Row("w1", B, "Deploy site", JobStatus.Waiting, Runner.Linux, "ubuntu-latest", 200, Docs, "Release"),
        Row("p1", B, "Lint", JobStatus.Pending, Runner.SelfHosted, "self-hosted, linux", 400),
        Row("c1", B, "Package", JobStatus.Completed, Runner.Windows, "windows-latest", 50, end: 250, result: "success"),
        Row("o1", C, "Nightly", JobStatus.Requested, Runner.SelfHostedMac, "self-hosted, macOS", 350) with { Stale = true, Observed = 820 },
        Row("x1", Tools, "Sync", JobStatus.Other, Runner.Unknown, "", 500, result: "weird")
    ];

    /// Result is the conclusion of a finished job and GitHub's own status word otherwise.
    private static TableJob Row(string id, Repository project, string name, JobStatus status, Runner runner, string labels, int since,
        Change? change = null, string workflow = "CI", string branch = "main", int? end = null, string result = "") =>
        new(new Job(id, project, name, workflow, branch, 1, 1, runner, labels, status, since, end,
            Conclusion: end == null ? "" : result, RawStatus: end == null ? result : ""), change, project.Watched, false, 0);

    private static void Check(bool condition, string description)
    {
        if (!condition) throw new InvalidOperationException(description);
    }

    private static void Same(string actual, string expected, string description) =>
        Check(actual == expected, $"{description}: expected \"{expected}\", got \"{actual}\"");

    private static TableResult Build(TableQuery query, TableJob[]? jobs = null, Workflow[]? waiting = null) =>
        JobTable.Build(query, jobs ?? Jobs, waiting ?? [], Now);

    private static string Keys(TableResult result) => string.Join(" ", result.Rows.Select(r => r.Job.Id));

    private static string Facets(TableFacet[] facets) =>
        string.Join(", ", facets.Select(f => $"{f.Key}={f.Title}:{f.Count}{(f.Chosen ? "*" : "")}{(f.Note.Length > 0 ? $" ({f.Note})" : "")}"));

    private static TableQuery Picked(params string[] keys) => keys.Aggregate(JobTable.Start, JobTable.Pick);

    public static void Run()
    {
        Selection();
        Filters();
        Sorting();
        Picking();
        Resolving();
        Describing();
        WaitingRuns();
        Demo();
        Console.WriteLine("PASS job table");
    }

    private static void Filters()
    {
        Check(JobTable.Start == new TableQuery(StatusFilter.Live, RepositoryScope.All, "", RunnerFilter.All, "", "", JobColumn.Attention, false), "Start");
        Same(Keys(Build(JobTable.Start)), "q2 q1 w1 p1 o1 r1 x1", "Live leaves finished jobs out");
        Same(Keys(Build(Picked("status/all"))), "q2 q1 w1 p1 o1 r1 x1 c1", "All keeps them");
        foreach (var status in Enum.GetValues<JobStatus>())
            Same(Keys(Build(Picked($"status/{status.ToString().ToLowerInvariant()}"))),
                string.Join(" ", Build(Picked("status/all")).Rows.Where(r => r.Job.Status == status).Select(r => r.Job.Id)), $"Status {status}");
        Same(Keys(Build(Picked("status/queued"))), "q2 q1", "Queued");
        Same(Keys(Build(Picked("status/completed"))), "c1", "Completed");
        Same(Keys(Build(Picked($"repository/{Owner}/B"))), "w1 p1", "One repository, ignoring case");
        Same(Keys(Build(Picked("repository/@others"))), "o1 x1", "Every repository that is not watched");
        Same(Keys(Build(Picked("runner/mac"))), "q2 q1 o1", "Macs, hosted or not");
        Same(Keys(Build(Picked("runner/hosted"))), "q2 q1 w1 r1", "GitHub-hosted");
        Same(Keys(Build(Picked("runner/selfhosted"))), "p1 o1", "Self-hosted");
        Same(Keys(Build(JobTable.Start with { Change = Login.Id })), "q1 r1", "One change");
        Same(Keys(Build(Picked("status/all", $"repository/{Owner}/b", "runner/hosted"))), "w1 c1", "Status, repository and runner together");
        Same(Keys(Build(Picked("repository/@others", "runner/mac", "status/requested"))), "o1", "Scope, runner and status together");
        Same(Keys(Build(Picked("status/running") with { Change = Login.Id, Text = "unit" })), "r1", "Status, change and text together");
        Same(Keys(Build(Picked("runner/selfhosted", $"repository/{Owner}/a"))), "", "Filters that share no job");
        Same(Keys(Build(JobTable.Start, [Jobs[0], Jobs[0], Jobs[1]])), "q1 r1", "A job read twice is one row");

        (string Text, string Expected, string Field)[] searches =
        [
            ("LINT", "p1", "job name, ignoring case"), ("release", "w1", "workflow name"), ("login page", "q1 r1", "change title, two words"),
            ("topic-branch", "q1 r1", "branch"), ("gamma", "o1", "repository name"), ("other/tools", "x1", "repository key"),
            ("ubuntu", "w1 r1", "runner labels"), ("alpha unit", "r1", "two words in two fields"), ("  build   docs ", "q2", "spare spaces"),
            ("alpha nope", "", "a word that nothing has"), ("", "q2 q1 w1 p1 o1 r1 x1", "no text")
        ];
        foreach (var (text, expected, field) in searches)
            Same(Keys(Build(JobTable.Start with { Text = text })), expected, $"Search by {field}");
    }

    private static void Sorting()
    {
        (string Column, string Expected)[] orders =
        [
            // Queued, Waiting, Pending, Requested, Running, Other, Completed; the longer wait first.
            ("attention", "q2 q1 w1 p1 o1 r1 x1 c1"),
            // Held by a concurrency group, Passed, Queued, Queued, Requested, Running, Waiting for approval, Weird.
            ("status", "p1 c1 q1 q2 o1 r1 w1 x1"),
            ("job", "q1 q2 w1 p1 o1 c1 x1 r1"),
            // No change, by key; then Fix the login page; then Ship the docs.
            ("change", "c1 o1 p1 q2 x1 q1 r1 w1"),
            ("repository", "q1 q2 r1 c1 p1 w1 o1 x1"),
            // Linux, Linux, macOS, macOS, Self-hosted · linux, Self-hosted · macOS, Unknown, Windows.
            ("runner", "r1 w1 q1 q2 p1 o1 x1 c1"),
            // The stale repository's clock stopped at 820, so o1 shows 470 seconds and not 650.
            ("time", "c1 o1 x1 p1 r1 w1 q1 q2")
        ];
        Check(orders.Length == Enum.GetValues<JobColumn>().Length, "An order for every column");
        var shuffled = Jobs.Skip(3).Reverse().Concat(Jobs.Take(3)).ToArray();
        Check(shuffled.Distinct().Count() == Jobs.Length && !shuffled.SequenceEqual(Jobs), "The copy holds the same jobs in another order");
        foreach (var (column, expected) in orders)
        {
            var up = Picked("status/all") with { Column = Enum.Parse<JobColumn>(column, true) };
            var down = JobTable.Pick(up, $"column/{column}");
            Check(down == up with { Descending = true } && JobTable.Pick(down, $"column/{column}") == up, $"Column {column} flips");
            Same(Keys(Build(up)), expected, $"Column {column} ascending");
            Same(Keys(Build(down)), string.Join(" ", expected.Split(' ').Reverse()), $"Column {column} descending is the mirror");
            Same(Keys(Build(up, shuffled)), expected, $"Column {column} ascending from a shuffled copy");
            Same(Keys(Build(down, shuffled)), Keys(Build(down)), $"Column {column} descending from a shuffled copy");
        }
        // The Status and Runner columns sort by the words a row shows, which are those of Words.Status and Words.Runner.
        TableJob[] worded =
        [
            Row("u1", A, "Odd", JobStatus.Other, Runner.Unknown, "arm-runner", 0),
            Row("f1", A, "Broken", JobStatus.Completed, Runner.Linux, "ubuntu-latest", 0, end: 10, result: "startup_failure"),
            Row("t1", A, "Slow", JobStatus.Completed, Runner.SelfHosted, "self-hosted, zeta", 0, end: 10, result: "timed_out"),
            Row("r2", A, "Going", JobStatus.Running, Runner.SelfHosted, "tango", 0),
            Row("w2", A, "Held", JobStatus.Waiting, Runner.Unknown, "", 0)
        ];
        // Running, Startup failure, Timed out, Unknown, Waiting for approval.
        Same(Keys(Build(Picked("status/all", "column/status"), worded)), "r2 f1 t1 u1 w2", "The Status column sorts by the status words");
        // arm-runner, Linux, Self-hosted · tango, Self-hosted · zeta, Unknown.
        Same(Keys(Build(Picked("status/all", "column/runner"), worded)), "u1 f1 r2 t1 w2", "The Runner column sorts by the runner words");
        Check(worded.Select(r => Words.Status(r.Job.Status, r.Job.Conclusion + r.Job.RawStatus)).SequenceEqual(["Unknown", "Startup failure", "Timed out", "Running", "Waiting for approval"])
            && worded.Select(r => Words.Runner(r.Job.Runner, r.Job.Labels.Split(", ", StringSplitOptions.RemoveEmptyEntries)))
                .SequenceEqual(["arm-runner", "Linux", "Self-hosted · zeta", "Self-hosted · tango", "Unknown"]), "Those words");
        // No time is less than none: a start after now ties with a start now, and the key decides.
        TableJob[] early = [Row("n2", A, "Ahead", JobStatus.Queued, Runner.Linux, "", Now + 100), Row("n1", A, "Due", JobStatus.Queued, Runner.Linux, "", Now)];
        Same(Keys(Build(Picked("column/time"), early)), "n1 n2", "A start after now counts as no time");
        // A stale repository that was never read has no time to stop at, so its clock runs: 900 seconds, not 0.
        TableJob[] unread = [Row("s1", A, "Old", JobStatus.Queued, Runner.Linux, "", 100) with { Stale = true }, Row("s2", A, "New", JobStatus.Queued, Runner.Linux, "", 500)];
        Same(Keys(Build(Picked("column/time"), unread)), "s2 s1", "A stale repository never read keeps its clock");
    }

    private static void Picking()
    {
        var change = JobTable.Start with { Change = Login.Id, Text = "x" };
        foreach (var status in Enum.GetValues<StatusFilter>())
            Check(JobTable.Pick(change, $"status/{status.ToString().ToLowerInvariant()}") == change with { Status = status, Change = "" },
                $"Pick status {status} and leave the change");
        Check(JobTable.Pick(change, $"repository/{Owner}/a") == change with { Scope = RepositoryScope.One, Repository = $"{Owner}/a", Change = "" },
            "Pick a repository");
        Check(JobTable.Pick(change, "repository/*") == change with { Change = "" }
            && JobTable.Pick(change, "repository/@others") == change with { Scope = RepositoryScope.Others, Change = "" },
            "All repositories and the others leave the change too");
        var one = Picked($"repository/{Owner}/a");
        Check(JobTable.Pick(one, "repository/@others") == JobTable.Start with { Scope = RepositoryScope.Others }, "Pick the others");
        Check(JobTable.Pick(one, "repository/*") == JobTable.Start, "Pick all repositories");
        string[] runners = ["all", "mac", "hosted", "selfhosted"];
        foreach (var runner in Enum.GetValues<RunnerFilter>())
            Check(JobTable.Pick(change, $"runner/{runners[(int)runner]}") == change with { Runner = runner }, $"Pick runner {runner} and keep the change");
        foreach (var column in Enum.GetValues<JobColumn>())
        {
            string key = $"column/{column.ToString().ToLowerInvariant()}";
            // From Attention, descending: the same column flips back, and another starts ascending.
            var picked = JobTable.Pick(change with { Descending = true }, key);
            Check(picked == change with { Column = column }, $"Pick column {column}");
            Check(JobTable.Pick(picked, key) == picked with { Descending = true } && JobTable.Pick(JobTable.Pick(picked, key), key) == picked,
                $"Column {column} flips each time");
        }
        foreach (string unknown in new[] { "", "status", "status/", "status/Queued", "status/2", "runner/linux", "column/", "column/time/up",
            "repository/", "repository/@other", "repository/bare", "repository/a/", "repository/a/b/c", "@status/queued", "jobs/queued" })
            Check(JobTable.Pick(change, unknown) == change, $"Unknown key \"{unknown}\" changes nothing");

        // Every key the table offers is one Pick takes, and a facet's count is what picking it shows.
        // Picking one leaves a change, so with a change open a facet counts the jobs of every change and none is chosen.
        foreach (var start in new[] { JobTable.Start, Picked("status/queued", "runner/mac"), Picked($"repository/{Owner}/b") with { Text = "i" },
            JobTable.Start with { Change = Login.Id }, Picked("status/queued", $"repository/{Owner}/b") with { Change = Docs.Id },
            Picked("repository/@others") with { Change = Login.Id }, Picked($"repository/{Owner}/zzz") with { Change = Login.Id } })
        {
            var offered = Build(start);
            Check(offered.Statuses.Concat(offered.Repositories).Count(f => f.Chosen) == (start.Change.Length > 0 ? 0 : 2), "Chosen facets");
            foreach (var facet in offered.Statuses.Concat(offered.Repositories))
            {
                var next = Build(JobTable.Pick(start, facet.Key));
                var same = next.Statuses.Concat(next.Repositories).Single(f => f.Key == facet.Key);
                Check(same.Chosen && same.Count == facet.Count && next.Rows.Length == facet.Count, $"Facet {facet.Key} shows its count");
            }
            for (int i = 0; i < offered.Runners.Length; i++)
                Check(JobTable.Pick(start, offered.Runners[i].Key) == start with { Runner = (RunnerFilter)i }, $"Choice {offered.Runners[i].Key} is taken");
            for (int i = 1; i < offered.Columns.Length; i++)
                Check(JobTable.Pick(start, offered.Columns[i].Key) == start with { Column = (JobColumn)i }, $"Choice {offered.Columns[i].Key} is taken");
            Check(JobTable.Pick(start, offered.Columns[0].Key) == start with { Descending = true }, "The current column is offered too");
        }
    }

    private static void Resolving()
    {
        string[] known = [$"{Owner}/a", $"{Owner}/b", "other/tools"];
        Check(JobTable.Resolve("", known) == JobTable.Start, "Empty route");
        Check(JobTable.Resolve("@other", known) == JobTable.Start with { Scope = RepositoryScope.Others }, "@other");
        foreach (var status in Enum.GetValues<JobStatus>())
            Check(JobTable.Resolve($"@status/{status}", known) == Picked($"status/{status.ToString().ToLowerInvariant()}"), $"@status/{status}");
        Check(JobTable.Resolve("@status/Nope", known) == JobTable.Start && JobTable.Resolve("@status/", known) == JobTable.Start, "Unknown status");
        Check(JobTable.Resolve($"@change/{Login.Id}", known) == JobTable.Start with { Change = Login.Id }, "@change/{key}");
        foreach (string other in new[] { "@change/", "@find", "@history", "@settings", "@diagnostics", "@", "gone", "nobody/a", "a/b/c" })
            Check(JobTable.Resolve(other, known) == JobTable.Start, $"\"{other}\" gives Start");
        var b = JobTable.Start with { Scope = RepositoryScope.One, Repository = $"{Owner}/b" };
        Check(JobTable.Resolve("b", known) == b && JobTable.Resolve("B", known) == b, "A bare name");
        Check(JobTable.Resolve($"{Owner}/b", known) == b && JobTable.Resolve("FIXTURE-OWNER/B", known) == b, "owner/name, in the known casing");
        Check(JobTable.Resolve("tools", known).Repository == "other/tools", "A bare name under another owner");
        Check(JobTable.Resolve("a", ["them/a", $"{Owner}/a"]).Repository == "them/a" && JobTable.Resolve("A", [$"{Owner}/a", "them/a"]).Repository == $"{Owner}/a",
            "A bare name opens the first key with that name, so the caller lists watched repositories first");
        Check(JobTable.Resolve("a", []) == JobTable.Start, "Nothing known");
    }

    private static void Describing()
    {
        var start = Build(JobTable.Start);
        Same(Facets(start.Statuses), "status/live=All jobs:7*, status/queued=Queued:2, status/running=Running:1, status/waiting=Waiting:1, "
            + "status/pending=Pending:1, status/requested=Requested:1, status/other=Other:1, status/completed=Finished:1", "Status facets");
        Same(Facets(start.Repositories), $"repository/*=All repositories:7*, repository/{Owner}/a=Alpha:3, repository/{Owner}/b=Beta:2, "
            + "repository/@others=Other repositories:2", "Repository facets");
        Same(string.Join(", ", start.Runners), "(runner/all, Any runner), (runner/mac, Macs), (runner/hosted, GitHub-hosted), (runner/selfhosted, Self-hosted)", "Runner choices");
        Same(string.Join(", ", start.Columns), "(column/attention, Needs attention), (column/status, Status), (column/job, Job), (column/change, Change), "
            + "(column/repository, Repository), (column/runner, Runner), (column/time, Time)", "Column choices");
        Check(start is { Title: "All jobs", Counts: "1 running · 2 queued · 1 pending · 1 waiting · 1 requested · 1 other", Note: "", Empty: "", CanReset: false }
            && start.Query == JobTable.Start, "The table with no filter");

        // A facet counts under the other filters and not under its own.
        var queued = Build(Picked("status/queued"));
        Same(Facets(queued.Statuses), "status/live=All jobs:7, status/queued=Queued:2*, status/running=Running:1, status/waiting=Waiting:1, "
            + "status/pending=Pending:1, status/requested=Requested:1, status/other=Other:1, status/completed=Finished:1", "Status facets with a status chosen");
        Same(Facets(queued.Repositories), $"repository/*=All repositories:2*, repository/{Owner}/a=Alpha:2, repository/{Owner}/b=Beta:0, "
            + "repository/@others=Other repositories:0", "Repository facets with a status chosen");
        Check(queued is { Title: "Queued jobs", Counts: "2 queued", CanReset: true }, "A status in the title");
        var beta = Build(Picked($"repository/{Owner}/b", "status/all"));
        Same(Facets(beta.Statuses), "status/live=All jobs:2, status/queued=Queued:0, status/running=Running:0, status/waiting=Waiting:1, "
            + "status/pending=Pending:1, status/requested=Requested:0, status/other=Other:0, status/completed=Finished:1", "Status facets in one repository");
        Same(Facets(beta.Repositories), $"repository/*=All repositories:8, repository/{Owner}/a=Alpha:3, repository/{Owner}/b=Beta:3*, "
            + "repository/@others=Other repositories:2", "Repository facets in one repository");
        Check(beta is { Title: "Beta", Counts: "1 pending · 1 waiting · 1 finished", Note: "" }, "A repository in the title");

        // The chosen repository is listed even when it is not watched, and a stale one says when it was last seen.
        var gamma = Build(JobTable.Resolve($"{Owner}/C", [$"{Owner}/c"]));
        Same(Facets(gamma.Repositories), $"repository/*=All repositories:7, repository/{Owner}/a=Alpha:3, repository/{Owner}/b=Beta:2, "
            + $"repository/{Owner}/c=Gamma:1* (Last seen 3m ago), repository/@others=Other repositories:2", "An unwatched repository, chosen");
        Check(gamma is { Title: "Gamma", Note: "Last seen 3m ago", Counts: "1 requested" }, "A stale repository's note");
        // Only a stale repository says when it was last seen, and only when it was read at all.
        foreach (var known in new[] { Jobs[6] with { Stale = false }, Jobs[6] with { Observed = 0 } })
            Check(Build(gamma.Query, [known]) is { Note: "", Rows.Length: 1 } seen && seen.Repositories.All(f => f.Note.Length == 0),
                $"No \"Last seen\" when stale is {known.Stale} and the reading was at {known.Observed}");
        var shout = Build(JobTable.Start with { Scope = RepositoryScope.One, Repository = "FIXTURE-OWNER/B" });
        Same(Facets(shout.Repositories), $"repository/*=All repositories:7, repository/{Owner}/a=Alpha:3, repository/{Owner}/b=Beta:2*, "
            + "repository/@others=Other repositories:2", "The chosen repository is found ignoring case");
        Same(shout.Title, "Beta", "Its title too");
        var gone = Build(Picked($"repository/{Owner}/zzz"));
        Check(gone.Repositories.Single(f => f.Chosen) == new TableFacet($"repository/{Owner}/zzz", "zzz", 0, true, "")
            && gone is { Title: "zzz", Counts: "No jobs", Empty: "No jobs match.", CanReset: true, Note: "" }, "A repository with no jobs left stays chosen");
        var finished = Build(Picked("status/completed"), Jobs.Where(j => j.Job.Id != "c1").ToArray());
        Check(finished.Statuses[^1] == new TableFacet("status/completed", "Finished", 0, true, "") && finished.Statuses.Length == 8
            && finished is { Title: "Finished jobs", Empty: "No jobs match." }, "A chosen status with no jobs stays listed");
        Same(Facets(Build(JobTable.Start, Jobs[..3]).Statuses), "status/live=All jobs:3*, status/queued=Queued:2, status/running=Running:1",
            "A status with no rows is not offered");

        Check(Build(Picked("repository/@others")).Title == "Other repositories", "Others in the title");
        Check(Build(Picked("status/all")) is { Title: "All jobs", CanReset: true }, "All jobs with finished ones");
        Check(Build(JobTable.Start with { Change = Login.Id }) is { Title: "Fix the login page", Counts: "1 running · 1 queued", CanReset: true },
            "A change in the title");
        Check(Build(JobTable.Start with { Change = "gone" }) is { Title: "Change", Empty: "No jobs match." }, "A change with no jobs loaded");
        // A change comes before a repository, a repository or the others before a status.
        Same(Build(Picked($"repository/{Owner}/b") with { Change = Login.Id }).Title, "Fix the login page", "Title of a change with a repository");
        Same(Build(Picked($"repository/{Owner}/b", "status/waiting")).Title, "Beta", "Title of a repository with a status");
        Same(Build(Picked("repository/@others", "status/requested")).Title, "Other repositories", "Title of the others with a status");
        // With a change open the facets are those of no change, and none is chosen.
        var open = Build(JobTable.Start with { Change = Login.Id });
        Same(Facets(open.Statuses), Facets(start.Statuses).Replace(":7*", ":7"), "Status facets with a change open");
        Same(Facets(open.Repositories), Facets(start.Repositories).Replace(":7*", ":7"), "Repository facets with a change open");

        var nothing = Build(JobTable.Start, []);
        Check(nothing is { Empty: "Nothing is running or waiting.", Counts: "No jobs", CanReset: false, Title: "All jobs" }
            && Facets(nothing.Statuses) == "status/live=All jobs:0*" && Facets(nothing.Repositories) == "repository/*=All repositories:0*", "Nothing to show");
        Check(Build(Picked("column/time", "column/time"), []) is { Empty: "Nothing is running or waiting.", CanReset: false }, "Sorting is not a filter");
        foreach (var filter in new[] { Picked("status/all"), Picked("runner/mac"), Picked("repository/@others"), JobTable.Start with { Text = "zzz" } })
            Check(Build(filter, []) is { Empty: "No jobs match.", CanReset: true }, "Each filter can be reset");
        Check(Build(JobTable.Start with { Text = "zzz" }) is { Empty: "No jobs match.", Counts: "No jobs" }, "Nothing matches");
        Check(Build(JobTable.Start with { Text = "   " }, []) is { Empty: "Nothing is running or waiting.", CanReset: false }, "Spaces alone are no search");
    }

    private static void WaitingRuns()
    {
        Workflow Run(long id, string status, string source, int created) => new(id, 2, 40, "Nightly docs", "main", status)
            { Created = created, Origin = new("workflow_dispatch", "Nightly docs", "abc", source, "someone") };
        // Build places a bare run only by the change that lists it. A run's source is no guide: for a fork's pull request it is the fork.
        Workflow[] bare = [Run(11, "in_progress", "fork/a", 990), Run(50, "queued", "contributor/a", 10), Run(51, "queued", $"{Owner}/a", 10),
            Run(52, "queued", "them/u", 10), Run(53, "queued", "", 10)];
        var placed = Build(JobTable.Start, waiting: bare);
        Same(Keys(placed), $"q2 q1 w1 p1 o1 r1 {Owner}/a/11 x1", "Only the run that a change lists is placed");
        Same(Facets(placed.Repositories), $"repository/*=All repositories:8*, repository/{Owner}/a=Alpha:4, repository/{Owner}/b=Beta:2, "
            + "repository/@others=Other repositories:2", "A run's source adds no repository");
        Check(Build(JobTable.Start, [], bare) is { Rows.Length: 0, Empty: "Nothing is running or waiting." }, "No job, so no change places a run");

        // The caller knows each run's repository and makes the row: watched, new, unwatched and stale, and one Build also places.
        Repository fresh = new("new", Owner, "New"), theirs = new("u", "them", "U", false);
        TableJob[] made = [JobTable.Row(Run(77, "queued", "contributor/a", 300), A, null, true, false, 0), JobTable.Row(Run(90, "requested", "", 10), fresh, null, true, false, 0),
            JobTable.Row(Run(91, "pending", "them/u", 20), theirs, null, false, true, 820), JobTable.Row(bare[0], A, Login, true, false, 0)];
        var all = Build(JobTable.Start, [.. Jobs, .. made], bare);
        Same(Keys(all), $"q2 q1 {Owner}/a/77 w1 them/u/91 p1 {Owner}/new/90 o1 r1 {Owner}/a/11 x1", "Runs with no jobs are rows among the jobs");
        var runs = all.Rows.Where(JobTable.IsWorkflow).ToArray();
        Check(runs.Length == 4 && all.Rows.Count(r => !JobTable.IsWorkflow(r)) == 7 && made.All(JobTable.IsWorkflow), "Only those rows are workflow rows");
        Check(runs[0] is { Watched: true, Stale: false, Change: null, Job: { Name: "Nightly docs", Workflow: "Nightly docs", Status: JobStatus.Queued, Since: 300,
            RunId: 77, Run: 40, Attempt: 2, Runner: Runner.Unknown, Labels: "", Branch: "main" } } && runs[0].Job.Project == A, "A run's row is in the repository given");
        Check(runs[1] is { Watched: false, Stale: true, Observed: 820, Job: { Status: JobStatus.Pending, RawStatus: "pending" } } && runs[1].Job.Project == theirs,
            "A pending run is held by a concurrency group, and its row says what is known of its repository");
        Check(runs[2].Job.Project == fresh && runs[2].Job.Status == JobStatus.Requested, "A run in a repository with no jobs");
        Check(runs[3].Change == Login && runs[3].Job.Project == A && runs[3].Job.Status == JobStatus.Running, "A run given both ways is one row");
        Same(all.Counts, "1 running · 2 queued · 1 pending · 1 waiting · 1 requested · 1 other", "Counts leave workflow rows out");
        Check(all.Statuses.Single(f => f.Key == "status/queued").Count == 3 && all.Repositories.Single(f => f.Title == "Alpha").Count == 5
            && all.Repositories.Single(f => f.Key == $"repository/{Owner}/new").Count == 1 && all.Repositories[^1] is { Key: "repository/@others", Count: 3 },
            "Facets count them, as picking one shows them");
        Same(Keys(Build(Picked("repository/@others"), [.. Jobs, .. made])), "them/u/91 o1 x1", "An unwatched repository's run is among the others");
        Same(Keys(Build(JobTable.Start with { Change = Login.Id }, waiting: bare)), $"q1 r1 {Owner}/a/11", "A change's run with no jobs");
        Same(Keys(Build(Picked("runner/hosted"), [.. Jobs, .. made])), "q2 q1 w1 r1", "A run has no runner yet");
        Same(Keys(Build(JobTable.Start with { Text = "nightly docs" }, [.. Jobs, .. made])), $"{Owner}/a/77 them/u/91 {Owner}/new/90 {Owner}/a/11", "Search finds a run by name");
        var nightly = new Change($"{Owner}/c/push/main/def", C, "Nightly", "main", 0, true, ChangeStatus.Waiting, true, 0, 0, [95]);
        var stale = Build(JobTable.Start, [Jobs[6] with { Change = nightly }], [Run(95, "pending", "fork/c", 400)]).Rows.Single(JobTable.IsWorkflow);
        Check(stale is { Watched: false, Stale: true, Observed: 820, Job.Status: JobStatus.Pending } && stale.Change == nightly && stale.Job.Project == C,
            "A run placed by its change shares what is known of that repository");
        Check(Build(JobTable.Start, [JobTable.Row(Run(96, "odd", "", 0), A, null, true, false, 0)]) is { Counts: "No jobs", Empty: "", Rows: [{ Job.Status: JobStatus.Other }] },
            "Only a run: a row, and no jobs to count");
    }

    private static TableJob[] At(int second)
    {
        var jobs = Replay.At(second).ToArray();
        var changes = Replay.Projects.SelectMany(p =>
            Change.Group(p, Replay.Runs(jobs.Where(j => j.Project == p), second), jobs.Where(j => j.Project == p), Replay.Owner)).ToArray();
        return jobs.Select(j => new TableJob(j, changes.Single(c => c.Project == j.Project && c.Runs.Contains(j.RunId)), j.Project.Watched, false, 0)).ToArray();
    }

    // The same jobs as the 60-second replay in Program.cs, which reads the old rows.
    private static void Demo()
    {
        var first = JobTable.Build(JobTable.Start, At(0), [], 0);
        var selected = first.Rows[0];
        Check(selected.Job is { Id: "mac-3", Since: -480, Status: JobStatus.Queued }, "The demo's longest wait is first");
        Check(first is { Title: "All jobs", Counts: "7 running · 9 queued", Empty: "" } && first.Rows.Length == 16, "The demo at 0");
        Same(Facets(first.Repositories), "repository/*=All repositories:16*, repository/AdamEssenmacher/GoogleApisForiOSComponents=Google APIs:2, "
            + "repository/AdamEssenmacher/oahu=OAHU:12, repository/AdamEssenmacher/AdamE.Firestore.Peerless=Peerless:1, "
            + "repository/TobiasBuchholz/Plugin.Firebase=Plugin.Firebase:1", "The demo's repositories at 0");
        Same(Facets(first.Statuses), "status/live=All jobs:16*, status/queued=Queued:9, status/running=Running:7", "The demo's statuses at 0");

        var later = JobTable.Build(JobTable.Start, At(30), [], 30);
        var moved = later.Rows.Single(r => r.Job.Id == selected.Job.Id);
        Check(moved.Job.Status == JobStatus.Running && later.Rows[0].Job.Id == "mac-4" && later.Rows[^1] == moved, "The selected job started and moved down");
        Check(later is { Counts: "8 running · 8 queued" } && later.Rows.Length == 16, "The demo at 30");
        Check(later.Statuses[^1] is { Key: "status/completed", Title: "Finished", Count: 1, Chosen: false }
            && later.Repositories[^1] is { Key: "repository/@others", Count: 1 }, "A finished job and an unwatched repository are offered at 30");
        Same(JobTable.Build(JobTable.Pick(JobTable.Start, "status/all"), At(30), [], 30).Counts, "8 running · 8 queued · 1 finished", "The demo at 30 with finished jobs");

        // What `PASS project route` opens in the Mac smoke test: the saved name "oahu" and its twelve jobs.
        var keys = Replay.Projects.Select(p => $"{p.Owner}/{p.Id}").ToArray();
        var oahu = JobTable.Build(JobTable.Resolve("oahu", keys), At(0), [], 0);
        Check(oahu is { Title: "OAHU", Counts: "6 running · 6 queued" } && oahu.Rows.Length == 12 && oahu.Query.Repository == "AdamEssenmacher/oahu"
            && oahu.Rows.All(r => r.Change?.Title == "Host SwiftUI screens in AppKit"), "The saved route \"oahu\"");
    }

    // The four checks of `ActivityScope.checkSelection` in Dashboard.swift, with the same cases. A saved place is now
    // resolved against repository keys (owner/name) alone, so what depended on a repository being watched is checked on rows.
    // One case is turned round: in Swift the others were the owner's unwatched repositories only, and 2.3.9 counts every owner's.
    private static void Selection()
    {
        static Repository Project(string id, bool watched, string login = Owner) => new(id, login, id, watched);
        static TableJob In(Repository project, JobStatus status = JobStatus.Running) =>
            Row($"{project.Owner}/{project.Id}/1/1/1", project, "Build", status, Runner.Linux, "ubuntu-latest", 0);
        static string[] Known(params Repository[] projects) => projects.Select(p => $"{p.Owner}/{p.Id}").ToArray();
        static TableQuery One(string key) => JobTable.Start with { Scope = RepositoryScope.One, Repository = key };
        Repository a = Project("a", true), b = Project("b", true);
        string[] watched = Known(a, b);

        // A repository may be named like a status.
        Repository named = Project("Running", true), example = Project("Example", true);
        var byName = JobTable.Resolve("Running", Known(a, b, named));
        var byStatus = JobTable.Resolve("@status/Running", Known(a, b, named));
        Check(byName == One($"{Owner}/Running") && JobTable.Includes(byName, In(named, JobStatus.Queued)) && !JobTable.Includes(byName, In(example)),
            "A repository named Running is not the status");
        Check(byStatus == JobTable.Start with { Status = StatusFilter.Running } && JobTable.Includes(byStatus, In(example))
            && !JobTable.Includes(byStatus, In(named, JobStatus.Queued)), "The status Running is not a repository");
        Console.WriteLine("PASS distinct status routes");

        var promoted = JobTable.Resolve($"{Owner}/b", watched);
        Check(promoted == One($"{Owner}/b") && JobTable.Includes(promoted, In(b)) && !JobTable.Includes(promoted, In(a)), "owner/name opens a watched repository");
        Check(JobTable.Resolve($"{Owner}/B", watched) == promoted && JobTable.Resolve("other/b", watched) == JobTable.Start, "Casing is ignored, the owner is not");
        Check(JobTable.Resolve("b", Known(b)) == promoted && JobTable.Resolve("b", Known(a)) == JobTable.Start, "A bare name opens only a known repository");
        Check(JobTable.Resolve("@status/Running", watched) == byStatus, "A status route needs no repository");
        Console.WriteLine("PASS watchlist selection");

        // A repository that is not watched keeps its place when GitHub changes its casing, and loses it when it is gone.
        Repository renamed = Project("B", false), theirs = Project("B", false, "Other");
        var personal = JobTable.Resolve(JobTable.Resolve($"{Owner}/b", Known(a, Project("b", false))).Repository, Known(a, renamed));
        Check(personal == One($"{Owner}/B") && JobTable.Includes(personal, In(renamed)), "An unwatched repository follows a rename");
        var contributor = JobTable.Resolve(JobTable.Resolve("other/b", Known(a, b, Project("b", false, "other"))).Repository, Known(a, b, theirs));
        Check(contributor == One("Other/B") && JobTable.Includes(contributor, In(theirs)) && !JobTable.Includes(contributor, In(b)),
            "Another owner's repository is not the watched one of the same name");
        var missing = JobTable.Resolve(contributor.Repository, watched);
        Check(missing == JobTable.Start && JobTable.Includes(missing, In(a)), "A repository that is gone gives all jobs");
        Console.WriteLine("PASS background selection");

        var others = JobTable.Resolve("@other", watched);
        Repository c = Project("c", false), external = Project("c", false, "other");
        Check(others == JobTable.Start with { Scope = RepositoryScope.Others } && JobTable.Includes(others, In(c)) && JobTable.Includes(others, In(external))
            && !JobTable.Includes(others, In(b)), "Others are the repositories that are not watched");
        Check(Keys(Build(others, [In(a), In(b), In(c)])) == $"{Owner}/c/1/1/1", "Other jobs are listed");
        // With no unwatched repository the place stays chosen and empty, and one pick leaves it.
        var none = Build(others, [In(a), In(b)]);
        Check(none.Repositories[^1] == new TableFacet("repository/@others", "Other repositories", 0, true, "")
            && none is { Empty: "No jobs match.", CanReset: true, Rows.Length: 0 } && JobTable.Pick(others, "repository/*") == JobTable.Start
            && JobTable.Includes(JobTable.Start, In(b)), "Other jobs with nothing unwatched");
        Console.WriteLine("PASS other jobs selection");
    }
}
