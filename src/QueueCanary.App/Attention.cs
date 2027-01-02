using AdamE.Oahu;
using QueueCanary.Core;

namespace QueueCanary.App;

/// One change in the popover. Every text is ready to show.
public sealed record PopoverRow(string Key, string Section, string Title, string Subtitle, string Time, string Problem,
    string Reason, string Hint, string Url, string Status, bool Mine) : IOahuKeyed;
/// The lines below the rows. Note explains missing readings, and Empty stands in when there are no rows.
public sealed record PopoverSummary(string Folded, string Macs, string Total, string Note, string Empty);

/// What needs the user's attention: the popover's rows and the bird in the menu bar.
public sealed partial class MonitorSession
{
    private readonly KeyedListSource<PopoverRow> attention = new();
    private readonly StateSource<PopoverSummary> summary = new(new("", "", "", "", ""));
    private readonly StateSource<Bird> bird = new(new(Mood.Quiet, "", "QueueCanary"));
    public IOahuKeyedList<PopoverRow> Attention => attention;
    public IOahuState<PopoverSummary> Summary => summary;
    public IOahuState<Bird> Bird => bird;
    private const string ChangeRoute = "@change/";
    private readonly StateSource<string> openedChange = new("");
    /// The key of the change whose jobs the window shows, or empty when it shows anything else. A window
    /// that opens later starts from this. The key is kept current, because a push's runs move to the
    /// pull request's change, under another key, once its branch has a pull request.
    public IOahuState<string> OpenedChange => openedChange;
    // That change as last grouped. Its runs identify it under a new key.
    private Change? opened;
    private GlanceInput? glance;
    private Glance? shownGlance;
    private bool watching;
    // The demo's failure is news again each time it restarts.
    private readonly HashSet<long> demoSeen = [];

    private void ShowLive(GlanceSource[] sources, Coverage context)
    {
        string issue = connection.Current.Issue;
        bool reached = samples.Any(s => s.Fresh);
        if (!reached && issue.Length == 0) issue = samples.FirstOrDefault(s => s.Error != "Connecting")?.Error ?? "";
        var local = TimeZoneInfo.ConvertTime(clock.GetUtcNow(), clock.LocalTimeZone);
        bool complete = context.Personal is { Total: > 0, Issue: "" } p && p.Checked == p.Total;
        glance = new(sources, [new(Login, Limits.Macs, Limits.Hosted, complete),
            new(Contributor, Limits.ContributorMacs, Limits.ContributorHosted, false)],
            new(recentWaits.Values, memory.Values.Select(m => (m.Project, m.Run, m.Jobs)).ToArray()))
        {
            Offline = reached ? "" : rateLimited ? "GitHub asked QueueCanary to slow down" : issue switch
            {
                "" or "Reconnecting" => "Connecting to GitHub",
                _ => $"Can't reach GitHub: {issue}"
            },
            Today = (int)new DateTimeOffset(local.Date, local.Offset).ToUnixTimeSeconds(),
            Unseen = IsUnseenFailure
        };
        var personal = context.Personal;
        string least = complete ? "" : "At least ";
        string failing = string.Join(", ", samples.Where(s => !s.Fresh).Select(s => s.Project.ShortName));
        summary.Set(new("", personal.Checked == 0 ? "Unknown" : personal.MacLimit > 0 && personal.Macs >= personal.MacLimit ? "Full"
                : $"{least}{personal.Macs} of {personal.MacLimit}",
            personal.Checked == 0 ? "" : $"{personal.Hosted} of {personal.HostedLimit} total",
            !reached ? glance.Offline : failing.Length > 0 ? $"Couldn't check {failing}"
                : complete ? "" : context.Scanning ? "Still checking other repositories" : "Some repositories weren't checked", ""));
        FollowChange();
        ShowGlance();
    }

    private void ShowDemo(Job[] rows, int second)
    {
        if (second == 0) demoSeen.Clear();
        bool offline = Replay.StaleSeconds(second) > 0;
        var sources = Replay.Projects.Select(p =>
        {
            var jobs = rows.Where(j => j.Project == p).ToArray();
            var runs = Replay.Runs(jobs, second).ToArray();
            // Demo failures count at once instead of after the usual pause for follow-up runs.
            return new GlanceSource(p, runs, Change.Group(p, runs, jobs, Replay.Owner), jobs, !offline, second + 60);
        }).ToArray();
        glance = new(sources, [new(Replay.Owner, 5, 20, true)], Replay.Past)
        {
            Offline = offline ? "Can't reach GitHub" : "", Links = false, Unseen = id => !demoSeen.Contains(id)
        };
        var usage = Usage.ForOwner(rows, Replay.Owner);
        summary.Set(offline ? new("", "Unknown", "", glance.Offline, "")
            : new("", usage.Macs >= 5 ? "Full" : $"{usage.Macs} of 5", $"{usage.Hosted} of 20 total", "", ""));
        FollowChange();
        ShowGlance(second);
    }

    // Times move on between readings, so this runs on every tick. Nothing changes unless the text does.
    private void ShowGlance(int? second = null)
    {
        if (glance == null) return;
        int at = second ?? (connection.Current.Live ? Now : sample.Current.Second);
        shownGlance = Glance.Build(glance, at);
        // While the list is on screen, the failures in it count as seen.
        if (watching && See(shownGlance.Rows.SelectMany(r => r.Failures).Where(f => glance.Unseen(f.Run))))
            shownGlance = Glance.Build(glance, at);
        attention.Reconcile(shownGlance.Rows.Select(r => new PopoverRow(r.Id, r.Section.ToString(), r.Title, r.Subtitle, r.Time,
            r.Problem, r.Reason, r.Hint, r.Url, r.Status.ToString(), r.Mine)));
        summary.Set(summary.Current with {
            Folded = shownGlance.Folded,
            Empty = shownGlance.Rows.Any(r => r.Section != GlanceSection.Folded) ? ""
                : glance.Offline.Length > 0 ? "No saved changes to show" : "Nothing needs you"
        });
        bird.Set(shownGlance.Bird);
    }

    /// The host says when the list of changes is on screen. Failures listed there are no longer news,
    /// including ones that arrive while it stays open.
    public void SetWatching(bool on)
    {
        watching = on;
        if (on) ShowGlance();
    }

    /// The user opened a change, so its failure is no longer news.
    public void SeeChange(string key)
    {
        if (shownGlance?.Rows.FirstOrDefault(r => r.Id == key) is { } row && See(row.Failures)) ShowGlance();
    }

    private bool See(IEnumerable<(long Run, int Attempt)> failures)
    {
        bool any = false;
        foreach (var (run, attempt) in failures.ToArray())
        {
            if (connection.Current.Live) MarkAlert(AlertKind.Failure, run, attempt, seen: true);
            else demoSeen.Add(run);
            any = true;
        }
        return any;
    }

    public void OpenChange(string key)
    {
        SeeChange(key);
        Navigate(ChangeRoute + key);
    }

    /// The user picked something else in the window's sidebar, which only the window knows.
    public void CloseChange()
    {
        opened = null;
        openedChange.Set("");
    }

    public void Navigate(string place)
    {
        // Find, Settings and Diagnostics open over what the window shows. Going anywhere else leaves an open change.
        if (place is not ("@find" or "@settings" or "@diagnostics"))
        {
            opened = place.StartsWith(ChangeRoute) ? Grouped().FirstOrDefault(c => c.Id == place[ChangeRoute.Length..]) : null;
            // A change that has just gone has no jobs to show.
            if (opened == null && place.StartsWith(ChangeRoute)) place = "";
            openedChange.Set(opened?.Id ?? "");
        }
        destination.Set(new(destination.Current.Sequence + 1, place));
    }

    private IEnumerable<Change> Grouped() => glance?.Sources.SelectMany(s => s.Changes) ?? [];

    // Runs are grouped again on every reading, and a change's key can change with them.
    private void FollowChange()
    {
        if (opened == null) return;
        var all = Grouped().ToArray();
        var found = all.FirstOrDefault(c => c.Id == opened.Id) ?? all
            .Where(c => (c.Project.Owner, c.Project.Id) == (opened.Project.Owner, opened.Project.Id) && c.Runs.Intersect(opened.Runs).Any())
            // Runs that were split between changes are followed to the newest.
            .MaxBy(c => c.Runs.Intersect(opened.Runs).Max());
        // Nothing is left of it, so the window shows all jobs instead, now or when it next opens.
        if (found == null)
        {
            Navigate("");
            return;
        }
        opened = found;
        openedChange.Set(found.Id);
    }
}
