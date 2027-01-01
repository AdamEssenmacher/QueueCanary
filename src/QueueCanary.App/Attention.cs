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
    private GlanceInput? glance;
    private Glance? shownGlance;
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
            Offline = reached ? "" : issue switch
            {
                "" or "Reconnecting" => "Connecting to GitHub",
                "Rate limited" => "GitHub asked QueueCanary to slow down",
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
        ShowGlance();
    }

    private void ShowDemo(Job[] rows, int second)
    {
        if (second == 0) demoSeen.Clear();
        bool offline = Replay.StaleSeconds(second) > 0;
        var sources = Replay.Projects.Select(p =>
        {
            var jobs = rows.Where(j => j.Project == p).ToArray();
            var runs = Replay.Runs(jobs).ToArray();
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
        ShowGlance(second);
    }

    // Times move on between readings, so this runs on every tick. Nothing changes unless the text does.
    private void ShowGlance(int? second = null)
    {
        if (glance == null) return;
        bool live = connection.Current.Live;
        shownGlance = Glance.Build(glance, second ?? (live ? Now : sample.Current.Second));
        attention.Reconcile(shownGlance.Rows.Select(r => new PopoverRow(r.Id, r.Section.ToString(), r.Title, r.Subtitle, r.Time,
            r.Problem, r.Reason, r.Hint, r.Url, r.Status.ToString(), r.Mine)));
        summary.Set(summary.Current with {
            Folded = shownGlance.Folded,
            Empty = shownGlance.Rows.Any(r => r.Section != GlanceSection.Folded) ? ""
                : glance.Offline.Length > 0 ? "No saved changes to show" : "Nothing needs you"
        });
        bird.Set(shownGlance.Bird);
    }

    /// The user looked at a change, so its failure is no longer news.
    public void SeeChange(string key)
    {
        if (shownGlance?.Rows.FirstOrDefault(r => r.Id == key) is not { Failures.Length: > 0 } row) return;
        foreach (var (run, attempt) in row.Failures)
            if (connection.Current.Live) MarkAlert(AlertKind.Failure, run, attempt, seen: true);
            else demoSeen.Add(run);
        ShowGlance();
    }

    public void OpenChange(string key)
    {
        SeeChange(key);
        Navigate("@change/" + key);
    }
}
