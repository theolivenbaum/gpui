using Gpui.Scheduler;

namespace Gpui.Scheduler.Tests;

/// <summary>Port of GPUI's <c>allow_parking</c>/<c>forbid_parking</c> (gpui_scheduler's <c>TestScheduler::park</c>).</summary>
public class ParkingTests
{
    [Fact]
    public void ParkingForbiddenByDefaultFailsWithTheSeed()
    {
        var dispatcher = new TestDispatcher(42);
        var fg = new ForegroundExecutor(dispatcher);
        var never = new TaskCompletionSource();
        Task task = fg.Spawn(async () => await never.Task);
        var error = Assert.Throws<InvalidOperationException>(() => dispatcher.RunUntil(task));
        Assert.Contains("Parking forbidden", error.Message);
        Assert.Contains("SEED=42", error.Message);
    }

    [Fact]
    public void AllowParkingWaitsForWorkFromAnotherThread()
    {
        var dispatcher = new TestDispatcher(0);
        var fg = new ForegroundExecutor(dispatcher);
        var bg = new BackgroundExecutor(dispatcher);
        bg.AllowParking();
        Assert.True(dispatcher.ParkingAllowed);

        // An outside system: completes on a thread-pool thread, outside the dispatcher.
        var external = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        int resumedOn = 0;
        Task<int> task = fg.Spawn(async () =>
        {
            int value = await external.Task;
            resumedOn = Environment.CurrentManagedThreadId;
            return value;
        });
        dispatcher.RunUntilParked();
        _ = Task.Run(() => external.SetResult(42), TestContext.Current.CancellationToken);

        Assert.Equal(42, dispatcher.RunUntil(task));
        // The continuation was posted back to the dispatcher and ran on the test thread.
        Assert.Equal(Environment.CurrentManagedThreadId, resumedOn);
    }

    [Fact]
    public void ParkingAdvancesTheClockAndFiresDueTimers()
    {
        var dispatcher = new TestDispatcher(0);
        var fg = new ForegroundExecutor(dispatcher);
        dispatcher.AllowParking();
        // While parked the clock moves with real time, so a short timer fires without anything else to do.
        Task task = fg.Spawn(async () => await fg.Timer(TimeSpan.FromMilliseconds(1)));
        dispatcher.RunUntil(task);
        Assert.True(dispatcher.Now >= TimeSpan.FromMilliseconds(1));
    }

    [Fact]
    public void ForbidParkingRestoresTheFailure()
    {
        var dispatcher = new TestDispatcher(0);
        var bg = new BackgroundExecutor(dispatcher);
        bg.AllowParking();
        bg.ForbidParking();
        Assert.False(dispatcher.ParkingAllowed);
        var never = new TaskCompletionSource();
        Assert.Throws<InvalidOperationException>(() => dispatcher.RunUntil(never.Task));
    }

    [Fact]
    public void ParkingTimesOut()
    {
        var dispatcher = new TestDispatcher(0);
        dispatcher.AllowParking();
        TimeSpan previous = TestDispatcher.ParkingTimeout;
        var never = new TaskCompletionSource();
        try
        {
            TestDispatcher.ParkingTimeout = TimeSpan.FromMilliseconds(200);
            Assert.Throws<TimeoutException>(() => dispatcher.RunUntil(never.Task));
        }
        finally
        {
            TestDispatcher.ParkingTimeout = previous;
        }
    }

    [Fact]
    public void ExecutorsOfRealDispatchersRefuseTestOnlyMethods()
    {
        var bg = new BackgroundExecutor(new MainThreadDispatcherStub());
        Assert.Throws<InvalidOperationException>(bg.AllowParking);
    }

    [Fact]
    public void DisposingTheRuntimeDropsQueuedWork()
    {
        var runtime = new TestRuntime(0);
        TestDispatcher dispatcher = runtime.Scheduler;
        var fg = new ForegroundExecutor(dispatcher);
        bool ran = false;
        _ = fg.Spawn(async () =>
        {
            await fg.Timer(TimeSpan.FromSeconds(1));
            ran = true;
        });
        runtime.Dispose();
        Assert.False(dispatcher.HasPendingWork);
        dispatcher.RunTimersToCompletion();
        Assert.False(ran);
    }

    private sealed class MainThreadDispatcherStub : IDispatcher
    {
        public bool IsMainThread => true;

        public bool IsTest => false;

        public TimeSpan Now => TimeSpan.Zero;

        public void Dispatch(Runnable runnable, Priority priority)
        {
        }

        public void DispatchOnMainThread(Runnable runnable, Priority priority)
        {
        }

        public void DispatchAfter(TimeSpan delay, Runnable runnable)
        {
        }
    }
}
