using QueueCanary.Core;

namespace QueueCanary.App;

// Small values that more than one contract carries. "Nothing" is an empty string, zero or a member that says so.

public enum Phase { Demo, SignedOut, Setup, Connecting, Live }
public enum Place { Glance, Changes, Jobs, Usage, Settings, Diagnostics, Setup }
public enum SettingsPane { Repositories, Limits, Alerts, Privacy, Account }
public enum AdvisoryKind { Hidden, Offline, Incident, Away, Slow, Partial, Storage }
public enum PromptStep { Hidden, Permission, Checking, Ready, Sending, Accepted, Refused }
public enum DemoControl { Toggle, Next, Restart, Enter, Leave }
public enum BellState { Hidden, Off, On }
public enum JobLineKind { Job, Workflow }
public enum EmptyAction { Hidden, Reset, Retry }
public enum SignInKind { Nobody, Cli, Token, Demo }
public enum NoticePermission { Unknown, Granted, Denied, Unsupported }
public enum SetupStep { Account, Choose, Starting }

/// Where the main surface is. Change matters for Changes, Repository for Jobs, Pane for Settings; otherwise "" and Repositories.
public sealed record Route(Place Place, string Change, string Repository, SettingsPane Pane);
public sealed record AppStatus(Phase Phase, string Owner, string Freshness, string Issue, bool Refreshing, bool CanRefresh,
    bool CanGoBack, bool CanQuit);
public sealed record Advisory(AdvisoryKind Kind, string Text, string Detail, string Url);
/// Enter and Leave are button titles; "" hides the button.
public sealed record Demo(bool Active, bool Playing, int Second, int Length, string Caption, string Enter, string Leave);
public sealed record Fact(string Title, string Detail);
public sealed record Tick(int At, string Text);
public sealed record Choice(string Key, string Title);
/// Pending is true from when GitHub accepts the request until a later reading shows the run changed.
public sealed record ActionOffer(string Key, ActionKind Kind, string Title, bool Pending);
/// One capacity read-out. Limit 0 means unknown. Known false means the count is unknown. Text always holds the whole read-out.
public sealed record Meter(string Key, string Title, int Used, int Limit, bool Known, string Text, Tone Tone);
