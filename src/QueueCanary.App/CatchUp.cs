using QueueCanary.Core;
using QueueCanary.GitHub;

namespace QueueCanary.App;

/// Finds runs that finished while nobody was watching: before launch, during sleep or in a burst
/// longer than the recent page. Runs after a watched refresh and never delays one.
public sealed partial class MonitorSession
{
    private const int CatchUpSeconds = 3600, CatchUpSoonSeconds = 600, MissedFailuresPerPass = 5;
    private readonly Dictionary<string, int> caughtUp = [];
    // The earliest time to list a repository again, whether or not the last try worked.
    private readonly Dictionary<string, int> catchUpAfter = [];
    // Repositories the current pass has not finished listing.
    private string[] listing = [];
    // When to ask for a failed attempt's jobs again. Never, once GitHub has answered: some have none.
    private readonly Dictionary<(long, int), int> askJobsAt = [];
    // When each watched repository started counting. Earlier failures are old news.
    private readonly Dictionary<string, int> baselines = [];
    // When each repository was first read while the saved times were still loading.
    private readonly Dictionary<string, int> firstReads = [];
    private readonly Dictionary<long, RunnerWait> unsavedWaits = [];
    private readonly HashSet<long> measured = [];
    // Waits from the last seven days, which say what is usual.
    private readonly Dictionary<long, RunnerWait> recentWaits = [];
    private CancellationTokenSource? catching;
    private int resumedAt;
    public Task PendingCatchUp { get; private set; } = Task.CompletedTask;

    private static string BaselineKey(Repository p) => $"{p.Owner}/{p.Id}".ToLowerInvariant();

    private void StopCatchUp()
    {
        catching?.Cancel();
        catching = null;
        // Stopping is not a failure, so list these again at the next chance.
        foreach (string key in listing) catchUpAfter.Remove(key);
        listing = [];
    }

    private void CatchUp()
    {
        if (!recalled || catching != null || suspended || profile == null || CatchUpPaused) return;
        var due = samples.Where(s => s.Fresh && CatchUpDue(BaselineKey(s.Project))).Select(s => s.Project).ToArray();
        if (due.Length == 0 && MissedFailures().Length == 0) return;
        catching = new CancellationTokenSource();
        PendingCatchUp = CatchUp(catching, profile.Account, due);
    }

    // It spends the same request budget as watched refreshes, so it waits for either pause.
    // A pass already running stops as well. Its own limits end it without this.
    private Action<int> StopsCatchUp(Action<int> pause) => until => { pause(until); StopCatchUp(); };
    private bool CatchUpPaused => Now < Math.Max(polling.WatchedUntil, polling.DiscoveryUntil);

    private bool CatchUpDue(string key) => Now >= catchUpAfter.GetValueOrDefault(key) &&
        (!caughtUp.TryGetValue(key, out int last) || resumedAt > last || Now - last >= CatchUpSeconds);

    private SavedRun[] MissedFailures()
    {
        var watched = samples.Where(s => s.Fresh).Select(s => BaselineKey(s.Project)).ToHashSet();
        return memory.Values.Where(m => m.Run.Failed && m.Jobs.Length == 0 && watched.Contains(BaselineKey(m.Project)) &&
                askJobsAt.GetValueOrDefault((m.Run.Id, m.Run.Attempt)) <= Now)
            .OrderByDescending(m => m.Run.Finished).Take(MissedFailuresPerPass).ToArray();
    }

    private async Task CatchUp(CancellationTokenSource operation, GitHubAccount account, Repository[] due)
    {
        var token = operation.Token;
        listing = due.Select(BaselineKey).ToArray();
        foreach (string key in listing) catchUpAfter[key] = Now + CatchUpSoonSeconds;
        try
        {
            await CheckBudget(account, polling.PauseDiscovery, token);
            if (due.Length > 0)
            {
                int began = Now, from = began - HistoryAnalysis.Retention;
                var lists = await ReadVerified(account, () => ReadEach(due, (p, t) => feed.FinishedSinceAsync(p, from, t), token),
                    polling.PauseDiscovery, token);
                listing = [];
                foreach (var (project, runs) in due.Zip(lists))
                {
                    if (runs == null) continue;
                    caughtUp[BaselineKey(project)] = Now;
                    foreach (var run in runs.Where(r => r.Finished > 0 && !deleted.Contains(r.Id)))
                    {
                        Keep(new(project, run, []));
                        // The list just confirmed it, so watched refreshes need not reread it yet.
                        if (run.Unsuccessful) rechecked[run.Id] = Math.Max(began, rechecked.GetValueOrDefault(run.Id));
                    }
                }
                SaveCaughtUp();
            }
            var failures = MissedFailures();
            if (failures.Length == 0 || CatchUpPaused) return;
            var loaded = await ReadVerified(account, () => ReadEach(failures, (f, t) => feed.JobsAsync(f.Project, f.Run, t), token),
                polling.PauseDiscovery, token);
            foreach (var (failure, jobs) in failures.Zip(loaded))
            {
                askJobsAt[(failure.Run.Id, failure.Run.Attempt)] = jobs == null ? Now + CatchUpSoonSeconds : int.MaxValue;
                // A watched refresh may have found the run deleted meanwhile.
                if (jobs == null || deleted.Contains(failure.Run.Id)) continue;
                Keep(failure with { Jobs = Savable(jobs) });
            }
            SaveCaughtUp();
        }
        catch (Exception) when (token.IsCancellationRequested) { }
        // React to account trouble as the background scan does. Unverified results were not kept.
        catch (AccountChangedException) { SetLive(true); }
        catch (Exception error) when (error is AccountReadException or FeedException { SignInRequired: true })
        {
            // Unlike an interrupted list, this one still waits ten minutes.
            listing = [];
            HandleFailure(error);
        }
        // Not an outage. The list is tried again later.
        catch (FeedException) { }
        finally
        {
            if (catching == operation) (catching, listing) = (null, []);
            operation.Dispose();
        }
    }

    // One unreadable repository or run should not hold back the rest. A rate limit or sign-out stops them all.
    private static async Task<TResult?[]> ReadEach<T, TResult>(T[] items, Func<T, CancellationToken, Task<TResult>> read, CancellationToken token)
        where TResult : class
    {
        var results = new TResult?[items.Length];
        await Parallel.ForEachAsync(Enumerable.Range(0, items.Length),
            new ParallelOptions { MaxDegreeOfParallelism = 2, CancellationToken = token }, async (i, each) =>
            {
                try { results[i] = await read(items[i], each); }
                catch (Exception e) when (e is not (OperationCanceledException or FeedException { SignInRequired: true }
                    or FeedException { Message: "Rate limited" })) { }
            });
        return results;
    }

    private void SaveCaughtUp()
    {
        if (unsaved.Count == 0) return;
        Publish(false);
        SaveFinished();
    }

    // Adds no capacity reading.
    private void SaveFinished(RunnerWait[]? waits = null) => UpdateHistory(Finished(new(Now, historySession, [], waits)));

    private HistoryBatch Finished(HistoryBatch batch) => batch with {
        Finished = TakeUnsaved(), Deleted = deleted.ToArray(),
        Baselines = recalled ? SavedBaselines() : null
    };

    private void SetBaselines()
    {
        var watched = samples.Select(s => BaselineKey(s.Project)).ToHashSet();
        foreach (var key in baselines.Keys.Where(k => !watched.Contains(k)).ToArray()) baselines.Remove(key);
        // A saved time or an explicit reset comes before the first read.
        foreach (var (key, at) in firstReads.Where(f => watched.Contains(f.Key))) baselines.TryAdd(key, at);
        firstReads.Clear();
        foreach (var source in samples.Where(s => s.Fresh)) baselines.TryAdd(BaselineKey(source.Project), Now);
    }

    // Save these when they change. Quitting before the next refresh must not lose them.
    private async void SaveBaselines(Baseline? added = null)
    {
        if (storage is not { } store) return;
        string key = HistoryKey;
        var current = SavedBaselines();
        bool all = recalled;
        if (!all)
        {
            // Loading saves the full set once it knows the earlier ones. Quitting first would lose a new time.
            Recall();
            if (added == null) return;
        }
        var next = storageWork.ContinueWith(_ =>
        {
            RetryClear(store, key);
            if (all) store.Save(current);
            else store.Save(added!);
        }, TaskScheduler.Default);
        storageWork = next;
        // The next write includes them if the disk is unavailable.
        try { await next; } catch (Exception) { }
    }

    private Baseline[] SavedBaselines() => baselines.Select(b => new Baseline(b.Key, b.Value)).ToArray();

    /// A failure that finished after its repository started counting, which the user has not seen.
    /// A rerun that fails again counts again.
    public bool IsUnseenFailure(long id)
    {
        // Saved runs may never load, for example from a damaged database. Until they do, count what this
        // session has watched finish since its first reading.
        var known = memory.GetValueOrDefault(id) ?? (recalled ? null : early.GetValueOrDefault(id));
        if (known is not { Run.Failed: true }) return false;
        string key = BaselineKey(known.Project);
        return (baselines.TryGetValue(key, out int from) || !recalled && firstReads.TryGetValue(key, out from)) &&
            known.Run.Finished > from && AlertFor(AlertKind.Failure, id, known.Run.Attempt) is not { Seen: true };
    }

    private void Measure(Job job)
    {
        if (RunnerWait.From(job) is not { } wait || wait.Started <= clearedAt ||
            wait.Started < Now - HistoryAnalysis.Retention || !measured.Add(wait.JobId)) return;
        recentWaits[wait.JobId] = wait;
        if (storage != null) unsavedWaits[wait.JobId] = wait;
    }

    private RunnerWait[] TakeWaits()
    {
        var waits = unsavedWaits.Values.ToArray();
        unsavedWaits.Clear();
        return waits;
    }
}
