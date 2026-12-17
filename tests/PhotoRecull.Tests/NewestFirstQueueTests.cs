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
        var scrolledPast = queue.RunAsync(Work("scrolled past"), canBeDropped: true);
        Task[] shown = [queue.RunAsync(Work("shown 1"), canBeDropped: true), queue.RunAsync(Work("shown 2"), canBeDropped: true)];

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => scrolledPast);
        _firstMayEnd.SetResult();
        await Task.WhenAll([first, mustRun, .. shown]);

        Assert.Equal(["shown 2", "shown 1", "must run"], _ran);
    }

    [Fact]
    public async Task FailedWork_GivesItsTurnUp()
    {
        var queue = new NewestFirstQueue(atOnce: 1, maxDroppableWaiting: 10);

        await Assert.ThrowsAsync<IOException>(() => queue.RunAsync<string>(() => throw new IOException()));

        Assert.Equal("next", await queue.RunAsync(Work("next")));
    }
}
