namespace QueueCanary.App;

[OahuContract]
public interface IDiagnostics
{
    IOahuState<OahuList<Fact>> Health { get; }
    IOahuState<OahuList<Blindspot>> Blindspots { get; }
    IOahuState<OahuList<Fact>> Meanings { get; }
    IOahuState<DiagnosticReport> Report { get; }
    void Compose(bool names);
}

public sealed record Blindspot(string Key, string Title, string Detail, bool Now);
public sealed record DiagnosticReport(bool Names, string Body);
