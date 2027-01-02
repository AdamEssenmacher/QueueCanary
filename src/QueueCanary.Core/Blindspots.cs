namespace QueueCanary.Core;

/// What this device and this sign-in are, for the account of what QueueCanary cannot see.
/// The first six describe the device. Cli: the GitHub CLI can exist here (a desktop or the terminal). Token: signed in with a pasted token.
/// Background: the process keeps checking with nothing on screen. Browser: it runs in a browser tab. Tray: it has an icon outside its window.
/// Notices: false only when the user has turned notifications off for QueueCanary, which the system reports as denied. Not asked yet,
/// granted, and a platform that has none or reports nothing back all pass true; AlertNote then gives the device's own sentence.
/// The rest describe the readings. SelfHosted: a job on a self-hosted runner has been seen. OtherOwners: a repository of another owner is read.
/// Private: a repository is known to be out of reach. Unwatched: how many repositories are not watched. StatusFeed: GitHub's status page is read.
/// Demo: the demo is showing, so nothing is read from GitHub.
public sealed record BlindInput(bool Cli, bool Token, bool Background, bool Browser, bool Tray, bool Notices, bool SelfHosted,
    bool OtherOwners, bool Private, int Unwatched, bool StatusFeed, bool Demo);

/// A plain account of what QueueCanary cannot see. Every device gets the same thirteen entries.
public static class Blindspots
{
    /// The keys, in the order they are listed when none applies now.
    private static readonly string[] Keys = ["closed", "polling", "limits", "orgs", "selfhosted", "unwatched", "logs", "approvals",
        "concurrency", "incident", "private", "notices", "devices"];

    /// All thirteen. Now is true when the entry is about this device or these readings at this moment, and those come first.
    /// An entry that is true of every device at every moment (polling, limits, logs, approvals, concurrency) never has Now.
    /// The demo reads nothing, so it marks only what its readings show, and notifications when they are turned off.
    public static (string Key, string Title, string Detail, bool Now)[] All(BlindInput input) =>
        [.. Keys.Select(key => One(key, input)).OrderBy(entry => entry.Now ? 0 : 1)];

    private static (string Key, string Title, string Detail, bool Now) One(string key, BlindInput input) => key switch
    {
        // In the demo nothing is checked at all, so a device that stops checking hides nothing now.
        "closed" => (key, "While QueueCanary is closed", Closed(input), !input.Background && !input.Demo),
        "polling" => (key, "Between checks",
            "QueueCanary asks GitHub at intervals. What happened between two checks is inferred, and a job that starts and finishes between them can be missed.",
            false),
        "limits" => (key, "Your runner limits",
            "GitHub does not publish how many jobs your account can run at once. The limits shown are the ones you entered.", false),
        "orgs" => (key, "Other owners",
            "For repositories that belong to someone else, the owner's limits and everything else the owner is running are unknown unless you enter the limits.",
            input.OtherOwners),
        "selfhosted" => (key, "Self-hosted runners",
            "GitHub does not say how many self-hosted runners there are. They are counted from the jobs QueueCanary has seen, so the number means \"at least\".",
            input.SelfHosted),
        "unwatched" => (key, "Repositories you don't watch", Unwatched(input.Unwatched), input.Unwatched > 0),
        "logs" => (key, "Why a job failed", "QueueCanary never reads logs. It knows the name of the step that failed and nothing more.", false),
        "approvals" => (key, "Who must approve", "QueueCanary can tell that a run waits for approval, but not always whose approval.", false),
        "concurrency" => (key, "Concurrency groups",
            "QueueCanary sees that a run is held by a concurrency group, but not which run holds it.", false),
        "incident" => (key, "GitHub incidents", input.StatusFeed
            ? "GitHub's status page can lag the problem, so a slow queue may be an incident that is not reported yet."
            : "GitHub's status page is not read, so QueueCanary does not know when GitHub reports a problem with Actions. When it is read, it can still lag the problem.",
            !input.StatusFeed && !input.Demo),
        "private" => (key, "Repositories it can't read",
            $"Repositories your {(input.Token ? "token" : "sign-in")} cannot read are invisible: they show no jobs and count toward nothing.",
            !input.Demo && (input.Token || input.Private)),
        // Marked only when turned off, also in the demo: its alerts are posted on this device like any other.
        "notices" => (key, "Notifications", input.Notices
            ? "Where notifications are turned off for QueueCanary, or the device has none, alerts show only inside the app."
            : "Notifications are turned off for QueueCanary, so alerts show only inside the app.", !input.Notices),
        // What another device does cannot be known from here, so this is never marked.
        _ => (key, "Other devices",
            "QueueCanary on another device or in another browser alerts on its own and draws on the same hourly request allowance. Nothing is shared between them.",
            false),
    };

    private static string Closed(BlindInput input) =>
        input.Browser ? "Nothing is checked while this tab is closed, or once the browser suspends it."
        : input.Background ? input.Tray
            ? "Nothing is checked after you quit QueueCanary. While its icon is showing, it keeps checking with the window closed."
            : "Nothing is checked after you quit QueueCanary. It keeps checking in the background with the window closed."
        : input.Cli ? "Nothing is checked unless QueueCanary is running in a terminal."
        : "Nothing is checked while the app is closed, or once the system suspends it.";

    private static string Unwatched(int count) =>
        (count <= 0 ? "Repositories that are not watched are" : count == 1 ? "1 repository is not watched. It is"
            : $"{Words.Count(count, "repository")} are not watched. They are")
        + $" checked about every ten minutes, so {(count == 1 ? "its" : "their")} jobs can show late.";

    /// One sentence on how alerts reach this device, or "" when nothing limits them: a desktop with notifications on.
    /// The first sentence is only for notifications the user turned off, so it is never shown before the user was asked.
    public static string AlertNote(BlindInput input) =>
        !input.Notices ? "Notifications are off for QueueCanary in system settings."
        : input.Browser ? "Alerts arrive only while this tab is open."
        : input.Background ? ""
        : input.Cli ? "Alerts are a bell in this terminal, and only while it runs."
        : "Alerts arrive only while QueueCanary is open on screen.";
}
