namespace QueueCanary.App;

[OahuContract]
public interface IChanges
{
    IOahuKeyedList<ChangeItem> Items { get; }
    IOahuState<ChangeDetail> Detail { get; }
    IOahuKeyedList<JobLine> Jobs { get; }
    IOahuState<TimeScale> Scale { get; }
    IOahuKeyedList<Lane> Lanes { get; }
    void Select(string key);
    void Zoom(int minutes);
    void Fit(int columns);
    void Trace(string bar);
    void Ask(string offer);
    void Ring(string key);
    void Silence(string key);
    void See(string key);
}

public sealed record ChangeItem(string Key, string Header, string Title, string Subtitle, string Time,
    ChangeStatus Status, Glyph Glyph, Tone Tone, bool Mine) : IOahuKeyed;
public sealed record FailureCard(bool Shown, string Headline, string Job, string Step, FlakyKind Verdict, string Sentence, string Url);
public sealed record ChangeDetail(string Key, string Title, string Subtitle, string Pushed, ChangeStatus Status,
    string Sentence, string Hint, CauseKind Cause, string Url, FailureCard Failure,
    OahuList<ActionOffer> Offers, BellState Bell, string Empty);
/// Open means one edge moves with TimeScale.Now: the start of a Projected bar, the end of any other. That edge's own value is then ignored.
public sealed record TimeBar(string Key, int From, int To, bool Open, BarKind Kind, int Shade, string Mark, string Text,
    string Change, bool Traced);
public sealed record Lane(string Key, LaneKind Kind, string Title, string Short, OahuList<TimeBar> Bars) : IOahuKeyed;
public sealed record LegendItem(int Shade, string Mark, string Text, string Change);
public sealed record TimeScale(bool Shown, int From, int To, int Now, int Minutes, OahuList<Tick> Ticks,
    OahuList<LegendItem> Legend, string Note);
