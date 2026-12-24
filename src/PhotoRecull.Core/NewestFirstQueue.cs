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
/// Past a number waiting, the oldest of those that can be dropped are. Work in the background
/// gets a turn only when nothing else waits.
/// </summary>
public sealed class NewestFirstQueue(int atOnce, int maxDroppableWaiting)
{
    internal sealed record Waiting(TaskCompletionSource Turn, DroppableWork? Droppable);

    private readonly Lock _lock = new();
    private readonly LinkedList<Waiting> _newestFirst = [];
    private readonly Queue<TaskCompletionSource> _background = [];
    private int _running;

    /// <summary>Throws <see cref="OperationCanceledException"/> for work that was dropped.</summary>
    public Task<T> RunAsync<T>(Func<Task<T>> work, DroppableWork? droppable = null) =>
        RunInTurnAsync(WaitForTurnAsync(droppable), work);

    /// <summary>Cancelled, it stops waiting at once; work that has started runs to its end.</summary>
    public Task<T> RunInBackgroundAsync<T>(Func<Task<T>> work, CancellationToken cancellationToken = default) =>
        RunInTurnAsync(WaitForIdleTurnAsync(cancellationToken), work);

    private async Task<T> RunInTurnAsync<T>(Task turn, Func<Task<T>> work)
    {
        await turn;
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

    private async Task WaitForIdleTurnAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var turn = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_lock)
        {
            if (_running < atOnce)
            {
                _running++;
                return;
            }
            _background.Enqueue(turn);
        }
        using var cancelled = cancellationToken.Register(() => turn.TrySetCanceled(cancellationToken));
        await turn.Task;
    }

    private void PassTurnOn()
    {
        TaskCompletionSource? next;
        do
        {
            lock (_lock)
            {
                if (_newestFirst.First is { } newest)
                {
                    next = newest.Value.Turn;
                    Remove(newest);
                }
                else if (!_background.TryDequeue(out next))
                {
                    _running--;
                }
            }
        }
        // Cancelled work doesn't take its turn: the next one waiting does.
        while (next is not null && !next.TrySetResult());
    }

    private void Remove(LinkedListNode<Waiting> place)
    {
        _newestFirst.Remove(place);
        place.Value.Droppable?.Place = null;
    }
}
