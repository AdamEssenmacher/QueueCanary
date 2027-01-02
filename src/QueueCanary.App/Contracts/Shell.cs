namespace QueueCanary.App;

[OahuContract]
public interface IShell
{
    IOahuState<Bird> Bird { get; }
    IOahuState<AppStatus> Status { get; }
    IOahuState<Route> Route { get; }
    IOahuState<Mounts> Mounts { get; }
    IOahuState<Advisory> Advisory { get; }
    IOahuState<Prompt> Prompt { get; }
    IOahuState<Demo> Demo { get; }
    IOahuEvents<Notice> Notices { get; }
    IOahuEvents<OahuUnit> Forward { get; }
    void Go(Route route);
    void Show(Place place);
    void OpenChange(string key);
    void Back();
    void Refresh();
    void Play(DemoControl control);
    void Confirm(string key);
    void Dismiss();
    void OpenNotice(string link);
    void Shown(bool visible);
    void Focused(bool focused);
    void Quit();
}

/// 0 means the place has not been visited yet: draw nothing for it. Once set, an ID never changes.
public sealed record Mounts(long Glance, long Changes, long Jobs, long Usage, long Preferences, long Diagnostics, long Setup);
public sealed record Prompt(string Key, PromptStep Step, ActionKind Kind, string Title, string Consequence,
    string Caution, string ConfirmTitle, string Outcome);
public sealed record Notice(string Key, NoticeKind Kind, string Title, string Body, string Thread, string Link, int Count);
