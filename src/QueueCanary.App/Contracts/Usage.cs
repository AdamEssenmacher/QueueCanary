namespace QueueCanary.App;

[OahuContract]
public interface IUsage
{
    IOahuState<UsageView> View { get; }
    IOahuState<UsageReport> Report { get; }
    IOahuKeyedList<PoolItem> Pools { get; }
    IOahuState<Advice> Advice { get; }
    void ChooseOwner(string key);
    void ChoosePool(string key);
    void ChoosePeriod(string key);
    void Fit(int columns);
    void Correct(PoolLimit limit);
}

/// Owner, Pool and Period are the chosen keys of Owners, Pools and Periods.
public sealed record UsageView(string Owner, string Pool, string Period, OahuList<Choice> Owners, OahuList<Choice> Pools,
    OahuList<Choice> Periods, bool Loading, string Problem, string Note, string Kept);
public sealed record UsageMetric(string Title, string Figure, string Note, Tone Tone);
public sealed record TrendSample(int At, int Running, int Queued, string Text);
public sealed record TrendRun(OahuList<TrendSample> Points);
public sealed record Trend(int From, int To, int Top, int Limit, OahuList<Tick> Ticks, OahuList<TrendRun> Runs, string Caption);
public sealed record WaitLine(string Title, int Count, string Median, string Slow, string Longest);
public sealed record HourCell(int Day, int Hour, int Level, string Text);
public sealed record ShareLine(string Title, string Figure, int Permille);
public sealed record UsageReport(int AsOf, string Verdict, OahuList<UsageMetric> Metrics, Trend Chart,
    OahuList<WaitLine> Waits, string WaitNote, OahuList<string> Days, OahuList<HourCell> Hours, OahuList<ShareLine> Shares);
public sealed record PoolItem(string Key, string Header, string Title, string Detail, Meter Meter, string Queued, int Limit,
    bool Adjustable, string Usual, string Holders) : IOahuKeyed;
public sealed record PoolLimit(string Key, int Limit);
public sealed record Finding(string Key, string Title, string Evidence, string Fix, string FixTitle, string Scope);
public sealed record Advice(bool Shown, bool Ready, string Empty, OahuList<Finding> Findings);
