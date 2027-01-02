namespace QueueCanary.App;

[OahuContract]
public interface IGlance
{
    IOahuState<Bird> Bird { get; }
    IOahuState<AppStatus> Status { get; }
    IOahuState<Advisory> Advisory { get; }
    IOahuState<Demo> Demo { get; }
    IOahuKeyedList<GlanceItem> Items { get; }
    IOahuState<GlanceFoot> Foot { get; }
    void Shown(bool visible);
    void See(string key);
    void OpenChange(string key);
    void Show(Place place);
    void Ask(string offer);
    void Ring(string key);
    void Silence(string key);
    void Refresh();
    void Play(DemoControl control);
}

public sealed record GlanceItem(string Key, GlanceSection Section, string Header, string Title, string Subtitle, string Time,
    string Problem, string Reason, string Hint, CauseKind Cause, string Url, ChangeStatus Status, bool Mine,
    Glyph Glyph, Tone Tone, BellState Bell, OahuList<ActionOffer> Offers) : IOahuKeyed;
public sealed record GlanceFoot(string Folded, string Empty, OahuList<Meter> Meters);
