namespace Gpui.Scheduler.Tests;

/// <summary><see cref="TestRuntime"/> owns the test scheduler and cancels pending work when it ends (upstream d36fde6).</summary>
public class TestRuntimeTests
{
    [Fact]
    public async Task DisposingCancelsParkedTasksAndDropsLateWakes()
    {
        var runtime = new TestRuntime(0);
        var foreground = new ForegroundExecutor(runtime.Scheduler);
        var wake = new TaskCompletionSource();
        bool resumed = false;
        Task parked = foreground.Spawn(async () =>
        {
            await wake.Task;
            resumed = true;
        });
        runtime.Scheduler.RunUntilParked();
        Assert.False(parked.IsCompleted);

        runtime.Dispose();
        Assert.True(runtime.Scheduler.IsShutDown);
        // A wake from another thread after the test: dropped, not run inside the waker's call or on that thread.
        await Task.Run(wake.SetResult, TestContext.Current.CancellationToken);
        Assert.False(resumed);
        // Later spawns are cancelled without running.
        bool ran = false;
        _ = foreground.Spawn(() =>
        {
            ran = true;
            return Task.CompletedTask;
        });
        runtime.Scheduler.RunUntilParked();
        Assert.False(ran);
        Assert.False(resumed);
        Assert.False(runtime.Scheduler.HasPendingTasks);
    }

    [Fact]
    public async Task FinishReportsNonDeterminism()
    {
        var runtime = new TestRuntime(0);
        var foreground = new ForegroundExecutor(runtime.Scheduler);
        // Work queued from a thread the scheduler doesn't control.
        await Task.Factory.StartNew(() => foreground.SynchronizationContext.Post(_ => { }, null), TestContext.Current.CancellationToken, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        Assert.Throws<InvalidOperationException>(runtime.Finish);
        Assert.True(runtime.Scheduler.IsShutDown);
    }
}
