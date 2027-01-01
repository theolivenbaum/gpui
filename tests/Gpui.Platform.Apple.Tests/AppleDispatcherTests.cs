using Gpui.Scheduler;

namespace Gpui.Platform.Apple.Tests;

/// <summary>The main-queue dispatcher with a fake main queue: one drain per burst of work, yielding between drains.</summary>
public sealed class AppleDispatcherTests
{
    private sealed class FakeMainQueue
    {
        public Queue<Action> Pending { get; } = new();

        public void Post(Action action) => Pending.Enqueue(action);

        public int RunAll()
        {
            int ran = 0;
            while (Pending.TryDequeue(out Action? action))
            {
                action();
                ran++;
            }
            return ran;
        }
    }

    private static Runnable Record(List<int> log, int value) => new(state => log.Add((int)state!), value);

    [Fact]
    public void WorkQueuedBeforeADrainRunsSchedulesOnlyOneDrain()
    {
        var queue = new FakeMainQueue();
        var dispatcher = new AppleDispatcher(queue.Post, AppleDispatcher.DrainBudget);
        var log = new List<int>();
        dispatcher.DispatchOnMainThread(Record(log, 1), Priority.Medium);
        dispatcher.DispatchOnMainThread(Record(log, 2), Priority.Medium);
        dispatcher.DispatchOnMainThread(Record(log, 3), Priority.High);
        Assert.Single(queue.Pending);
        Assert.Empty(log);
        Assert.Equal(1, queue.RunAll());
        Assert.Equal([3, 1, 2], log);
    }

    [Fact]
    public void WorkQueuedByADrainSchedulesTheNextDrainInsteadOfRunningInline()
    {
        var queue = new FakeMainQueue();
        var dispatcher = new AppleDispatcher(queue.Post, AppleDispatcher.DrainBudget);
        var log = new List<int>();
        dispatcher.DispatchOnMainThread(new Runnable(_ =>
        {
            log.Add(1);
            dispatcher.DispatchOnMainThread(Record(log, 2), Priority.Medium);
        }, null), Priority.Medium);
        queue.Pending.Dequeue()();
        // The work queued during the drain may run in the same drain (it is within the budget), but a drain is
        // always scheduled for work left behind.
        Assert.Contains(1, log);
        queue.RunAll();
        Assert.Equal([1, 2], log);
        Assert.Empty(queue.Pending);
        Assert.False(dispatcher.HasMainThreadWork);
    }

    [Fact]
    public void ADrainThatRunsOutOfBudgetSchedulesAnother()
    {
        var queue = new FakeMainQueue();
        // A zero budget is spent by the first item, so each drain runs one and yields to the run loop.
        var dispatcher = new AppleDispatcher(queue.Post, TimeSpan.Zero);
        var log = new List<int>();
        dispatcher.DispatchOnMainThread(Record(log, 1), Priority.Medium);
        dispatcher.DispatchOnMainThread(Record(log, 2), Priority.Medium);
        Assert.Single(queue.Pending);
        queue.Pending.Dequeue()();
        Assert.Equal([1], log);
        Assert.Single(queue.Pending);
        queue.Pending.Dequeue()();
        Assert.Equal([1, 2], log);
        Assert.Empty(queue.Pending);
    }
}
