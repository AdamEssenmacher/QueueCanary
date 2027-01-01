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
