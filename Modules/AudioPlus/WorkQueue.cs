using System.Collections.Concurrent;

namespace MultiKeyDashboard.Modules.AudioPlus;

/// <summary>
/// A dedicated MTA thread that runs queued work in order. All Core Audio objects of a service are
/// created and used on its own queue, so they never cross apartments and never block the UI or
/// keyboard threads.
/// </summary>
internal sealed class WorkQueue : IDisposable
{
    private readonly BlockingCollection<Action> _items = new();
    private readonly Thread _thread;

    public WorkQueue(string name)
    {
        _thread = new Thread(Run) { IsBackground = true, Name = name };
        _thread.SetApartmentState(ApartmentState.MTA);
        _thread.Start();
    }

    public void Post(Action action)
    {
        try
        {
            _items.Add(action);
        }
        catch (InvalidOperationException)
        {
            // Shutting down.
        }
    }

    /// <summary>Runs an action and waits for it (bounded), e.g. to restore the mic on exit.</summary>
    public void Invoke(Action action, int timeoutMs)
    {
        if (Thread.CurrentThread == _thread)
        {
            action();
            return;
        }
        using var done = new ManualResetEventSlim();
        Post(() =>
        {
            try { action(); }
            finally { done.Set(); }
        });
        done.Wait(timeoutMs);
    }

    private void Run()
    {
        foreach (var action in _items.GetConsumingEnumerable())
        {
            try
            {
                action();
            }
            catch
            {
                // Never let one failed job stop the queue.
            }
        }
    }

    public void Dispose()
    {
        _items.CompleteAdding();
        _thread.Join(1500);
    }
}
