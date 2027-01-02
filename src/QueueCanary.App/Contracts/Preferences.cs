namespace QueueCanary.App;

[OahuContract]
public interface IPreferences
{
    IOahuState<Account> Account { get; }
    IOahuKeyedList<RepositoryItem> Repositories { get; }
    IOahuState<Budget> Budget { get; }
    IOahuState<CoverageView> Coverage { get; }
    IOahuState<LimitsForm> Limits { get; }
    IOahuState<AlertView> Alerts { get; }
    IOahuState<PrivacyView> Privacy { get; }
    void Watch(WatchChange change);
    void WatchBranch(string key);
    void Check(LimitsDraft draft);
    void Save(LimitsDraft draft);
    void ChooseAlerts(AlertChoices choices);
    void HideNames(bool on);
    void ReadStatus(bool on);
    void Allow(bool actions);
    void Scan();
    void Erase();
    void SignOut();
    void Sample(NoticeKind kind);
}

public sealed record Account(string Login, SignInKind Kind, string Reads, string Writes, bool CanSignOut, string Device);
public sealed record RepositoryItem(string Key, string Header, string Title, WatchLevel Level, bool Branch, bool Yours,
    string Detail, string Share, bool CanAct, bool Locked) : IOahuKeyed;
public sealed record WatchChange(string Key, WatchLevel Level);
public sealed record Budget(int Used, int Limit, string Text, string Interval, Tone Tone);
public sealed record OwnerLine(string Owner, string Text, string Issue);
public sealed record CoverageView(OahuList<OwnerLine> Owners, bool Scanning, bool CanScan, string Text);
public sealed record LimitsDraft(Plan Plan, string Macs, string Hosted, string OtherMacs, string OtherHosted, bool IncludePublic);
public sealed record LimitsForm(LimitsDraft Draft, string Owner, string OtherOwner, string Problem, bool CanSave, bool Changed);
public sealed record AlertChoices(bool Failed, bool LongWait, bool NeedsYou);
public sealed record AlertView(bool Shown, AlertChoices Choices, NoticePermission Permission, string Note);
public sealed record PrivacyView(bool HideNames, bool StatusFeed, bool ActionsAllowed, string Kept, string Location,
    OahuList<Fact> Holds, OahuList<Fact> Contacts);
