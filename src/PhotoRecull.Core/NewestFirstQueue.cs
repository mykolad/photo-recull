namespace PhotoRecull.Core;

/// <summary>
/// Work that's only wanted while something is on screen: it's dropped when enough newer work
/// is waiting, unless <see cref="NewestFirstQueue.MoveToFront"/> says it's wanted again.
/// </summary>
public sealed class DroppableWork
{
    internal LinkedListNode<NewestFirstQueue.Waiting>? Place { get; set; }
}

/// <summary>
/// Runs a few pieces of work at once, off the calling thread, the newest first: while
/// scrolling, the photos just scrolled to matter more than the ones already scrolled past.
/// Past a number waiting, the oldest of those that can be dropped are.
/// </summary>
public sealed class NewestFirstQueue(int atOnce, int maxDroppableWaiting)
{
    internal sealed record Waiting(TaskCompletionSource Turn, DroppableWork? Droppable);

    private readonly Lock _lock = new();
    private readonly LinkedList<Waiting> _newestFirst = [];
    private int _running;

    /// <summary>Throws <see cref="OperationCanceledException"/> for work that was dropped.</summary>
    public async Task<T> RunAsync<T>(Func<Task<T>> work, DroppableWork? droppable = null)
    {
        await WaitForTurnAsync(droppable);
        try
        {
            return await Task.Run(work);
        }
        finally
        {
            PassTurnOn();
        }
    }

    /// <summary>It's wanted again, such as for a tile scrolled back to: next, if it still waits.</summary>
    public void MoveToFront(DroppableWork work)
    {
        lock (_lock)
        {
            if (work.Place is not { } place)
                return;
            _newestFirst.Remove(place);
            _newestFirst.AddFirst(place);
        }
    }

    private Task WaitForTurnAsync(DroppableWork? droppable)
    {
        var waiting = new Waiting(new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously), droppable);
        Waiting? dropped = null;
        lock (_lock)
        {
            if (_running < atOnce)
            {
                _running++;
                return Task.CompletedTask;
            }
            var place = _newestFirst.AddFirst(waiting);
            if (droppable is not null)
            {
                droppable.Place = place;
                if (_newestFirst.Count(w => w.Droppable is not null) > maxDroppableWaiting)
                {
                    dropped = _newestFirst.Last(w => w.Droppable is not null);
                    Remove(dropped.Droppable!.Place!);
                }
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
                Remove(_newestFirst.First!);
        }
        next?.Turn.TrySetResult();
    }

    private void Remove(LinkedListNode<Waiting> place)
    {
        _newestFirst.Remove(place);
        place.Value.Droppable?.Place = null;
    }
}
