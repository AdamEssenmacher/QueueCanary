namespace QueueCanary.App;

[OahuContract]
public interface ISetup
{
    IOahuState<SetupView> View { get; }
    IOahuKeyedList<RepositoryPick> Repositories { get; }
    void UseCli();
    void UseToken(string token);
    void Pick(string key);
    void ChoosePlan(LimitsDraft draft);
    void ChooseAlerts(AlertChoices choices);
    void Start();
    void TryDemo();
    void Retry();
}

public sealed record SetupView(SetupStep Step, bool CliOffered, bool CliReady, string CliCommand, string TokenHelp,
    string TokenUrl, bool TokenKept, string Login, bool Busy, string Problem, LimitsDraft Limits, string LimitsProblem,
    AlertChoices Alerts, NoticePermission Permission, string AlertNote, string Cost, bool CanStart);
public sealed record RepositoryPick(string Key, string Header, string Title, bool Picked, bool Yours, string Detail) : IOahuKeyed;
