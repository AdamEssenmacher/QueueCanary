namespace QueueCanary.App;

[OahuContract]
public interface IJobs
{
    IOahuState<JobView> View { get; }
    IOahuKeyedList<Facet> Statuses { get; }
    IOahuKeyedList<Facet> Repositories { get; }
    IOahuKeyedList<JobLine> Items { get; }
    IOahuState<JobDetail> Detail { get; }
    void Pick(string facet);
    void Search(string text);
    void Select(string key);
    void OpenChange(string key);
    void Reset();
}

public sealed record Facet(string Key, string Title, int Count, bool Chosen, Glyph Glyph, string Note) : IOahuKeyed;
/// Runner and Column are the chosen keys of Runners and Columns.
public sealed record JobView(string Title, string Counts, string Note, string Empty, EmptyAction EmptyAction, string Query,
    OahuList<Choice> Runners, string Runner, OahuList<Choice> Columns, string Column, bool Descending);
public sealed record JobLine(string Key, JobLineKind Kind, JobStatus Status, string StatusText, Glyph Glyph, Tone Tone,
    string Title, string Change, string ChangeKey, string Repository, string Runner, Glyph RunnerGlyph,
    string Time, string Age, string Url) : IOahuKeyed;
public sealed record JobDetail(string Key, string Title, string Line, string Meaning, string Url, string ChangeKey, string ChangeTitle);
