using System.Collections.Concurrent;

/// The app runs a session on AppKit's main thread. Give fixtures one thread too, so
/// continuations cannot interleave in ways the app never allows.
internal sealed class UiThread : SynchronizationContext
{
    private readonly BlockingCollection<(SendOrPostCallback Work, object? State)> queue = [];

    public override void Post(SendOrPostCallback work, object? state) => queue.Add((work, state));

    public static void Run(Func<Task> fixtures)
    {
        var previous = Current;
        var thread = new UiThread();
        SetSynchronizationContext(thread);
        try
        {
            var task = fixtures();
            // Late callbacks from abandoned sessions may still post, so never complete the queue.
            task.ContinueWith(_ => thread.Post(_ => { }, null), TaskScheduler.Default);
            while (!task.IsCompleted)
            {
                var (work, state) = thread.queue.Take();
                work(state);
            }
            task.GetAwaiter().GetResult();
        }
        finally { SetSynchronizationContext(previous); }
    }
}
