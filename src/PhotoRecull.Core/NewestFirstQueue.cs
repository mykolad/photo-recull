namespace PhotoRecull.Core;

/// <summary>
/// Runs a few pieces of work at once, off the calling thread, the newest first: while
/// scrolling, the photos just scrolled to matter more than the ones already scrolled past.
/// Past a number waiting, the oldest of those that can be dropped are.
/// </summary>
public sealed class NewestFirstQueue(int atOnce, int maxDroppableWaiting)
{
    private sealed record Waiting(TaskCompletionSource Turn, bool CanBeDropped);

    private readonly Lock _lock = new();
    private readonly LinkedList<Waiting> _newestFirst = [];
    private int _running;

    /// <summary>Throws <see cref="OperationCanceledException"/> for work that was dropped.</summary>
    public async Task<T> RunAsync<T>(Func<Task<T>> work, bool canBeDropped = false)
    {
        await WaitForTurnAsync(canBeDropped);
        try
        {
            return await Task.Run(work);
        }
        finally
        {
            PassTurnOn();
        }
    }

    private Task WaitForTurnAsync(bool canBeDropped)
    {
        var waiting = new Waiting(new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously), canBeDropped);
        Waiting? dropped = null;
        lock (_lock)
        {
            if (_running < atOnce)
            {
                _running++;
                return Task.CompletedTask;
            }
            _newestFirst.AddFirst(waiting);
            if (canBeDropped && _newestFirst.Count(w => w.CanBeDropped) > maxDroppableWaiting)
            {
                dropped = _newestFirst.Last(w => w.CanBeDropped);
                _newestFirst.Remove(dropped);
            }
        }
        dropped?.Turn.TrySetCanceled();
        return waiting.Turn.Task;
    }

    private void PassTurnOn()
    {
        Waiting? next;
        lock (_lock)
        {
            next = _newestFirst.First?.Value;
            if (next is null)
                _running--;
            else
                _newestFirst.RemoveFirst();
        }
        next?.Turn.TrySetResult();
    }
}
