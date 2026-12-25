namespace Gpui.Tests;

/// <summary>
/// The test harness itself: observation streams, window lookup, the app lifecycle and frame delivery (ports of the
/// tests in Rust's <c>app/test_context.rs</c>, <c>app/test_app_context_tests.rs</c> and <c>tests/test_context_ownership.rs</c>).
/// </summary>
public class TestContextTests
{
    private sealed class StreamEmitter : IEventEmitter<uint>;

    // ---- Observation streams (upstream acc8063, #888) ---------------------------------------------------------------

    [Fact]
    public void EntityStreamsUnsubscribeOnDispose() => GpuiTest.Run(cx =>
    {
        Entity<StreamEmitter> entity = cx.New(() => new StreamEmitter());
        cx.Notifications(entity).Dispose();
        cx.Events<StreamEmitter, uint>(entity).Dispose();
        Assert.Equal((0, 0, 0), cx.App.ListenerCounts(entity.EntityId));
    });

    [Fact]
    public void EntityStreamsUnsubscribeWhenConditionIsCancelled() => GpuiTest.Run(cx =>
    {
        Entity<StreamEmitter> entity = cx.New(() => new StreamEmitter());
        using var cancel = new CancellationTokenSource();
        Task condition = cx.Condition(entity, (_, _) => false, cancel.Token);
        cx.RunUntilParked();
        Assert.False(condition.IsCompleted);
        Assert.Equal((1, 0, 1), cx.App.ListenerCounts(entity.EntityId));
        cancel.Cancel();
        cx.RunUntilParked();
        Assert.True(condition.IsCanceled);
        Assert.Equal((0, 0, 0), cx.App.ListenerCounts(entity.EntityId));
    });

    [Fact]
    public void ConditionCompletesWhenThePredicateHolds() => GpuiTest.Run(cx =>
    {
        Entity<Counter> entity = cx.New(() => new Counter());
        Task condition = cx.Condition(entity, (counter, _) => counter.Value == 2);
        cx.RunUntilParked();
        entity.Update(cx, (counter, ecx) =>
        {
            counter.Value = 2;
            ecx.Notify();
        });
        cx.RunUntilParked();
        Assert.Null(condition.Exception);
        Assert.True(condition.IsCompletedSuccessfully);
        Assert.Equal((0, 0, 0), cx.App.ListenerCounts(entity.EntityId));
    });

    [Fact]
    public void EntityStreamsDoNotAccessTheEmitter() => GpuiTest.Run(cx =>
    {
        Entity<StreamEmitter> entity = cx.New(() => new StreamEmitter());
        using Observation<uint> events = cx.Events<StreamEmitter, uint>(entity);
        entity.Update(cx, (_, ecx) => ecx.Emit(1u));
        Assert.True(events.TryRead(out uint first));
        Assert.Equal(1u, first);
        Assert.False(events.TryRead(out _));
    });

    [Fact]
    public void EntityStreamsDrainOnRelease() => GpuiTest.Run(cx =>
    {
        (Observation<ValueTuple> notifications, Observation<uint> events) = SubscribeAndEmit(cx, quit: false);
        cx.App.CollectReleasedEntities();

        Assert.False(events.IsTerminated);
        Assert.True(notifications.TryRead(out _));
        Assert.False(notifications.TryRead(out _));
        Assert.True(notifications.IsTerminated);
        Assert.True(events.TryRead(out uint a));
        Assert.True(events.TryRead(out uint b));
        Assert.Equal((1u, 2u), (a, b));
        Assert.True(events.IsTerminated);
        Assert.False(events.WaitToReadAsync().Result);
    });

    [Fact]
    public void EntityStreamsDrainWhenTheAppQuits()
    {
        var cx = new TestAppContext(0);
        (Observation<ValueTuple> notifications, Observation<uint> events) = SubscribeAndEmit(cx, quit: true);
        Assert.True(notifications.TryRead(out _));
        Assert.True(notifications.IsTerminated);
        Assert.True(events.TryRead(out uint a));
        Assert.Equal(1u, a);
        Assert.True(events.IsTerminated);
    }

    // Keeps the entity out of the caller's frame so the GC can release it.
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static (Observation<ValueTuple>, Observation<uint>) SubscribeAndEmit(TestAppContext cx, bool quit)
    {
        Entity<StreamEmitter> entity = cx.New(() => new StreamEmitter());
        Observation<ValueTuple> notifications = cx.Notifications(entity);
        Observation<uint> events = cx.Events<StreamEmitter, uint>(entity);
        entity.Update(cx, (_, ecx) =>
        {
            ecx.Notify();
            ecx.Emit(1u);
            if (!quit)
            {
                ecx.Emit(2u);
            }
        });
        if (quit)
        {
            cx.Quit();
        }
        return (notifications, events);
    }

    private sealed class Counter
    {
        public int Value;
    }
}
