using Gpui.Scheduler;

namespace Gpui.Scheduler.Tests;

public class SchedulerTests
{
    [Fact]
    public void ForegroundSpawnResumesOnForegroundAfterBackgroundAwait()
    {
        var dispatcher = new TestDispatcher(7);
        var fg = new ForegroundExecutor(dispatcher);
        var bg = new BackgroundExecutor(dispatcher);
        var log = new List<string>();

        Task task = fg.Spawn(async () =>
        {
            log.Add("start");
            int value = await bg.Run(() => 21 * 2);
            Assert.IsType<DispatcherSynchronizationContext>(SynchronizationContext.Current);
            log.Add($"got {value}");
        });

        Assert.Empty(log); // Spawn never runs work synchronously.
        dispatcher.RunUntil(task);
        Assert.Equal(["start", "got 42"], log);
    }

    [Fact]
    public void TimersUseVirtualClock()
    {
        var dispatcher = new TestDispatcher(1);
        var fg = new ForegroundExecutor(dispatcher);
        bool fired = false;

        fg.Spawn(async () =>
        {
            await fg.Timer(TimeSpan.FromSeconds(10));
            fired = true;
        });

        dispatcher.AdvanceClock(TimeSpan.FromSeconds(9));
        Assert.False(fired);
        dispatcher.AdvanceClock(TimeSpan.FromSeconds(1));
        Assert.True(fired);
        Assert.Equal(TimeSpan.FromSeconds(10), dispatcher.Now);
    }

    [Fact]
    public void TimersFireInDeadlineOrder()
    {
        var dispatcher = new TestDispatcher(3);
        var fg = new ForegroundExecutor(dispatcher);
        var order = new List<int>();
        foreach (int ms in new[] { 30, 10, 20 })
        {
            fg.Spawn(async () =>
            {
                await fg.Timer(TimeSpan.FromMilliseconds(ms));
                order.Add(ms);
            });
        }
        dispatcher.RunTimersToCompletion();
        Assert.Equal([10, 20, 30], order);
    }

    [Fact]
    public void RunUntilThrowsWhenParked()
    {
        var dispatcher = new TestDispatcher(0);
        var fg = new ForegroundExecutor(dispatcher);
        var never = new TaskCompletionSource();
        Task task = fg.Spawn(() => never.Task);
        Assert.Throws<InvalidOperationException>(() => dispatcher.RunUntil(task));
    }

    [Fact]
    public void SameSeedGivesSameInterleaving()
    {
        static List<int> Run(ulong seed)
        {
            var dispatcher = new TestDispatcher(seed);
            var bg = new BackgroundExecutor(dispatcher);
            var order = new List<int>();
            for (int i = 0; i < 20; i++)
            {
                int n = i;
                bg.Run(() => { order.Add(n); return n; });
            }
            dispatcher.RunUntilParked();
            return order;
        }

        Assert.Equal(Run(42), Run(42));
        Assert.NotEqual(Run(42), Run(43));
    }

    [Fact]
    public async Task MainThreadDispatcherRunsBackgroundWorkOnThreadPool()
    {
        var dispatcher = new MainThreadDispatcher();
        var bg = new BackgroundExecutor(dispatcher);
        int threadId = await bg.Run(() => Environment.CurrentManagedThreadId);
        Assert.True(threadId > 0);
    }
}
