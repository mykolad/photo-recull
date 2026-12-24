using PhotoRecull.Core;

namespace PhotoRecull.Tests;

public class NewestFirstQueueTests
{
    private readonly TaskCompletionSource _firstMayEnd = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly List<string> _ran = [];

    private Func<Task<string>> Work(string name) => () =>
    {
        lock (_ran)
            _ran.Add(name);
        return Task.FromResult(name);
    };

    private async Task<string> HoldTheOnlyTurn()
    {
        await _firstMayEnd.Task;
        return "first";
    }

    [Fact]
    public async Task TheNewestWaiting_RunsFirst()
    {
        var queue = new NewestFirstQueue(atOnce: 1, maxDroppableWaiting: 10);
        var first = queue.RunAsync(HoldTheOnlyTurn);
        Task[] waiting = [queue.RunAsync(Work("older")), queue.RunAsync(Work("newer"))];

        _firstMayEnd.SetResult();
        await Task.WhenAll([first, .. waiting]);

        Assert.Equal(["newer", "older"], _ran);
    }

    [Fact]
    public async Task PastTheLimit_TheOldestDroppable_IsDropped_AndTheRestRun()
    {
        var queue = new NewestFirstQueue(atOnce: 1, maxDroppableWaiting: 2);
        var first = queue.RunAsync(HoldTheOnlyTurn);
        var mustRun = queue.RunAsync(Work("must run"));
        var scrolledPast = queue.RunAsync(Work("scrolled past"), new DroppableWork());
        Task[] shown = [queue.RunAsync(Work("shown 1"), new DroppableWork()), queue.RunAsync(Work("shown 2"), new DroppableWork())];

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => scrolledPast);
        _firstMayEnd.SetResult();
        await Task.WhenAll([first, mustRun, .. shown]);

        Assert.Equal(["shown 2", "shown 1", "must run"], _ran);
    }

    [Fact]
    public async Task WorkWantedAgain_RunsNext_AndIsntDroppedAsTheOldest()
    {
        var queue = new NewestFirstQueue(atOnce: 1, maxDroppableWaiting: 2);
        var scrolledBackTo = new DroppableWork();
        var first = queue.RunAsync(HoldTheOnlyTurn);
        var shownAgain = queue.RunAsync(Work("shown again"), scrolledBackTo);
        var scrolledPast = queue.RunAsync(Work("scrolled past"), new DroppableWork());

        queue.MoveToFront(scrolledBackTo);
        var newest = queue.RunAsync(Work("newest"), new DroppableWork());

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => scrolledPast);
        _firstMayEnd.SetResult();
        await Task.WhenAll(first, shownAgain, newest);
        Assert.Equal(["newest", "shown again"], _ran);

        // Once it ran there's nothing to move.
        queue.MoveToFront(scrolledBackTo);
    }

    [Fact]
    public async Task BackgroundWork_WaitsForEverythingElse()
    {
        var queue = new NewestFirstQueue(atOnce: 1, maxDroppableWaiting: 10);
        var first = queue.RunAsync(HoldTheOnlyTurn);
        Task[] waiting =
        [
            queue.RunInBackgroundAsync(Work("background 1")), queue.RunInBackgroundAsync(Work("background 2")),
            queue.RunAsync(Work("shown"), new DroppableWork()),
        ];

        _firstMayEnd.SetResult();
        await Task.WhenAll([first, .. waiting]);

        Assert.Equal(["shown", "background 1", "background 2"], _ran);
    }

    [Fact]
    public async Task CancelledBackgroundWork_StopsWaitingAtOnce_AndTheNextGetsItsTurn()
    {
        var queue = new NewestFirstQueue(atOnce: 1, maxDroppableWaiting: 10);
        using var cancellation = new CancellationTokenSource();
        var first = queue.RunAsync(HoldTheOnlyTurn);
        var cancelled = queue.RunInBackgroundAsync(Work("cancelled"), cancellation.Token);
        var next = queue.RunInBackgroundAsync(Work("next"));

        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cancelled);
        _firstMayEnd.SetResult();
        await Task.WhenAll(first, next);

        Assert.Equal(["next"], _ran);
    }

    [Fact]
    public async Task FailedWork_GivesItsTurnUp()
    {
        var queue = new NewestFirstQueue(atOnce: 1, maxDroppableWaiting: 10);

        await Assert.ThrowsAsync<IOException>(() => queue.RunAsync<string>(() => throw new IOException()));

        Assert.Equal("next", await queue.RunAsync(Work("next")));
    }
}
