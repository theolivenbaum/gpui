namespace Gpui.Tests;

public class EntityTests
{
    private sealed class Counter : IEventEmitter<int>
    {
        public int Count;
    }

    [Fact]
    public void NewReadUpdate()
    {
        var cx = new TestAppContext(0);
        Entity<Counter> counter = cx.New(() => new Counter());
        cx.Update(app => counter.Update(app, (c, _) => c.Count += 2));
        Assert.Equal(2, cx.Update(app => counter.Read(app).Count));
    }

    [Fact]
    public void ObserversRunAfterNotifyOncePerCycle()
    {
        var cx = new TestAppContext(0);
        Entity<Counter> counter = cx.New(() => new Counter());
        int observed = 0;
        cx.Update(app => app.Observe(counter, (_, _) => observed++).Detach());
        cx.Update(app => counter.Update(app, (c, ccx) =>
        {
            c.Count++;
            ccx.Notify();
            ccx.Notify();
            Assert.Equal(0, observed); // Effects flush after the outermost update.
        }));
        Assert.Equal(1, observed);
    }

    [Fact]
    public void SubscribersReceiveEmittedEvents()
    {
        var cx = new TestAppContext(0);
        Entity<Counter> counter = cx.New(() => new Counter());
        var received = new List<int>();
        Subscription subscription = cx.Update(app => app.Subscribe<Counter, int>(counter, (_, e, _) => received.Add(e)));
        cx.Update(app => counter.Update(app, (_, ccx) => ccx.Emit(7)));
        subscription.Dispose();
        cx.Update(app => counter.Update(app, (_, ccx) => ccx.Emit(8)));
        Assert.Equal([7], received);
    }

    [Fact]
    public void ReentrantUpdateOfSameEntityThrows()
    {
        var cx = new TestAppContext(0);
        Entity<Counter> counter = cx.New(() => new Counter());
        Assert.Throws<InvalidOperationException>(() =>
            cx.Update(app => counter.Update(app, (_, ccx) => counter.Update(ccx, (_, _) => { }))));
    }

    [Fact]
    public void EntityIsReleasedWhenUnreachable()
    {
        var cx = new TestAppContext(0);
        bool released = false;
        WeakEntity<Counter> weak = CreateAndDrop(cx, () => released = true);
        cx.App.CollectReleasedEntities();
        Assert.True(released);
        Assert.False(weak.TryUpgrade(out _));
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static WeakEntity<Counter> CreateAndDrop(TestAppContext cx, Action onRelease)
    {
        Entity<Counter> counter = cx.New<Counter>(ccx =>
        {
            ccx.OnRelease((_, _) => onRelease());
            return new Counter();
        });
        return counter.Downgrade(cx.App);
    }

    [Fact]
    public void SpawnedTasksResumeOnForegroundAndSeeVirtualTime()
    {
        var cx = new TestAppContext(0);
        Entity<Counter> counter = cx.New(() => new Counter());
        Task task = cx.Update(app => counter.Update(app, (_, ccx) => ccx.Spawn(async (self, acx) =>
        {
            await acx.Timer(TimeSpan.FromSeconds(1));
            acx.Update(self, (c, _) => c.Count = 42);
        })));
        cx.AdvanceClock(TimeSpan.FromMilliseconds(999));
        Assert.Equal(0, cx.Update(app => counter.Read(app).Count));
        cx.AdvanceClock(TimeSpan.FromMilliseconds(1));
        cx.RunUntil(task);
        Assert.Equal(42, cx.Update(app => counter.Read(app).Count));
    }

    private sealed class Settings : IGlobal
    {
        public int Value;
    }

    [Fact]
    public void GlobalsAndGlobalObservers()
    {
        var cx = new TestAppContext(0);
        int notified = 0;
        cx.Update(app =>
        {
            app.SetGlobal(new Settings { Value = 1 });
            app.ObserveGlobal<Settings>(_ => notified++).Detach();
        });
        cx.Update(app => app.UpdateGlobal<Settings>((s, _) => s.Value = 5));
        Assert.Equal(5, cx.Update(app => app.Global<Settings>().Value));
        Assert.Equal(1, notified);
    }
}
