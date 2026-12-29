namespace QueueCanary.Core;

public sealed record Observation(int At, string Session, bool Complete, int Running, int Queued, int Limit);
public sealed record ChartPoint(int At, int Segment, int Running, int Queued, int Limit);
public sealed record CapacityHistory(int Seconds, int RatedSeconds, int FullSeconds, int Episodes,
    int Longest, int Peak, int Samples, ChartPoint[] Points);
public sealed record ObservedWait(string Project, int Seconds);
public sealed record WaitSummary(string Project, int Count, int Median, int P95, int Longest);

public static class HistoryAnalysis
{
    // The normal hidden cadence is 120 s plus request latency. A longer pause is a gap.
    public const int MaxGap = 165;
    public const int Retention = 7 * 86400;

    public static CapacityHistory Analyze(IEnumerable<Observation> records, int from, int to)
    {
        var points = new List<ChartPoint>();
        Observation? previous = null;
        int monitored = 0, rated = 0, full = 0, episodes = 0, longest = 0, streak = 0;
        int segment = 0, peak = 0, samples = 0;
        foreach (var current in records)
        {
            if (current.At > to) break;
            if (!current.Complete) { previous = null; continue; }
            bool continuous = previous != null && current.Session == previous.Session &&
                current.At - previous.At is > 0 and <= MaxGap;
            if (!continuous) { segment++; streak = 0; }
            if (current.At >= from)
            {
                if (continuous && previous != null)
                {
                    // Hold the earlier reading only until the next valid sample.
                    int seconds = current.At - Math.Max(from, previous.At);
                    monitored += seconds;
                    if (previous.Limit > 0) rated += seconds;
                    if (seconds > 0 && previous.Limit > 0 && previous.Running >= previous.Limit)
                    {
                        if (streak == 0) episodes++;
                        full += seconds;
                        streak += seconds;
                        longest = Math.Max(longest, streak);
                    }
                    else streak = 0;
                    if (previous.At < from && seconds > 0)
                    {
                        points.Add(new(from, segment, previous.Running, previous.Queued, previous.Limit));
                        peak = Math.Max(peak, previous.Running);
                    }
                }
                peak = Math.Max(peak, current.Running);
                samples++;
                points.Add(new(current.At, segment, current.Running, current.Queued, current.Limit));
            }
            previous = current;
        }
        return new(monitored, rated, full, episodes, longest, peak, samples, Reduce(points, from, to));
    }

    // Reduce only the drawing data. Keep both ends and running/queued extrema within
    // each bucket. Separate segments never join, even within the same bucket.
    private static ChartPoint[] Reduce(List<ChartPoint> points, int from, int to)
    {
        if (points.Count <= 480) return points.ToArray();
        int width = Math.Max(1, (to - from) / 120);
        return points.GroupBy(p => (p.Segment, Bucket: (p.At - from) / width, p.Limit))
            .SelectMany(g => new[] { g.First(), g.MinBy(p => p.Running)!, g.MaxBy(p => p.Running)!,
                g.MinBy(p => p.Queued)!, g.MaxBy(p => p.Queued)!, g.Last() })
            .Distinct().OrderBy(p => p.At).ToArray();
    }

    public static WaitSummary Summarize(string project, IEnumerable<ObservedWait> waits)
    {
        var sorted = waits.Select(w => w.Seconds).Order().ToArray();
        int n = sorted.Length;
        if (n == 0) return new(project, 0, 0, 0, 0);
        int median = (sorted[(n - 1) / 2] + sorted[n / 2] + 1) / 2;
        return new(project, n, median, sorted[(int)Math.Ceiling(0.95 * n) - 1], sorted[^1]);
    }
}
