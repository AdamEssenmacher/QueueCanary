namespace QueueCanary.Core;

// Shared words that a rule produces and a screen draws. Each front end maps Tone and Glyph to its own colors and icons.

public enum Tone { Plain, Muted, Good, Active, Warning, Bad }

public enum Glyph { Blank, Bird, Clock, Cross, Play, Check, Minus, Hourglass, Hand, Slash, Warning,
    Box, Folder, Mac, Server, Terminal, Bell, BellOff, Chart, Gear, Grid, Person }

/// Why a change is waiting. Nothing means it isn't.
public enum CauseKind { Nothing, Starting, MacLimit, HostedLimit, PoolBusy, Concurrency, Person, You, Timer, Incident, Stuck, Unknown }

public enum NoticeKind { Failed, LongWait, NeedsYou, Finished, Branch, Away }

public enum WatchLevel { Watch, Quiet, Off }

public enum Plan { Free, Pro, Other }

public enum ActionKind { Cancel, Rerun }

public enum FlakyKind { Unknown, Flaky, First, Repeating }

public enum LaneKind { Job, Slot }

public enum BarKind { Queued, Held, Running, Passed, Failed, Cancelled, Projected, Unknown }

/// The glyph and tone that go with a status. The words beside them already say the same thing.
public static class Looks
{
    /// A job. Result is its conclusion. Held, requested and unknown jobs share the hourglass, as on the Mac today.
    public static (Glyph Glyph, Tone Tone) Of(JobStatus status, string result) => status switch
    {
        JobStatus.Queued => (Glyph.Clock, Tone.Warning),
        JobStatus.Running => (Glyph.Play, Tone.Active),
        JobStatus.Completed => result switch
        {
            _ when Change.Failure(result) => (Glyph.Cross, Tone.Bad),
            // The demo's finished jobs carry no result.
            "success" or "" => (Glyph.Check, Tone.Good),
            "cancelled" => (Glyph.Slash, Tone.Muted),
            _ => (Glyph.Minus, Tone.Muted)
        },
        _ => (Glyph.Hourglass, Tone.Muted)
    };

    /// A change, wherever it is listed outside the glance.
    public static (Glyph Glyph, Tone Tone) Of(ChangeStatus status) => status switch
    {
        ChangeStatus.Failed => (Glyph.Cross, Tone.Bad),
        ChangeStatus.Queued => (Glyph.Clock, Tone.Warning),
        ChangeStatus.Waiting => (Glyph.Hourglass, Tone.Muted),
        ChangeStatus.Running => (Glyph.Play, Tone.Active),
        ChangeStatus.Passed => (Glyph.Check, Tone.Good),
        ChangeStatus.Cancelled => (Glyph.Slash, Tone.Muted),
        _ => (Glyph.Minus, Tone.Muted)
    };

    /// A row of the glance. The section decides, except for folded rows, which are muted and show how the change stands.
    public static (Glyph Glyph, Tone Tone) Of(GlanceSection section, ChangeStatus status) => section switch
    {
        GlanceSection.NeedsYou => (Glyph.Hand, Tone.Warning),
        GlanceSection.Waiting => (Glyph.Clock, Tone.Warning),
        GlanceSection.Failed => (Glyph.Cross, Tone.Bad),
        GlanceSection.Running => (Glyph.Play, Tone.Active),
        _ => (status switch { ChangeStatus.Passed => Glyph.Check, ChangeStatus.Running => Glyph.Play, _ => Glyph.Minus }, Tone.Muted)
    };
}
