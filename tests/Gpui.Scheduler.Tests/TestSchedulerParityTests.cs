using System.Collections.Concurrent;

namespace Gpui.Scheduler.Tests;

/// <summary>Ports of gpui_scheduler's <c>tests.rs</c> (the test scheduler's ordering, blocking, determinism checks and pending traces).</summary>
public class TestSchedulerParityTests
{
    /// <summary>Rust's <c>TestScheduler::many</c>: runs <paramref name="test"/> with seeds 0..iterations.</summary>
    private static void Many(int iterations, Action<TestDispatcher> test)
    {
        for (ulong seed = 0; seed < (ulong)iterations; seed++)
        {
            using var runtime = new TestRuntime(seed);
            test(runtime.Scheduler);
            runtime.Scheduler.RunUntilParked();
            runtime.Finish();
        }
    }

    [Fact]
    public void ForegroundOrderingIsKeptPerSessionAndSessionsInterleave()
    {
        // test_foreground_ordering
        var traces = new HashSet<string>();
        Many(100, dispatcher =>
        {
            var trace = new List<(int Session, int Task)>();
            for (int session = 0; session < 2; session++)
            {
                var foreground = new ForegroundExecutor(dispatcher);
                for (int task = 0; task < 10; task++)
                {
                    int s = session, t = task;
                    foreground.Spawn(() =>
                    {
                        trace.Add((s, t));
                        return Task.CompletedTask;
                    });
                }
            }
            dispatcher.RunUntilParked();
            Assert.Equal(Enumerable.Range(0, 10), trace.Where(e => e.Session == 0).Select(e => e.Task));
            Assert.Equal(Enumerable.Range(0, 10), trace.Where(e => e.Session == 1).Select(e => e.Task));
            traces.Add(string.Join(",", trace));
        });
        Assert.True(traces.Count > 1, "Expected at least two traces");
    }

    [Fact]
    public async Task ZeroDurationTimersAreReadyWithoutScheduling()
    {
        var dispatcher = new TestDispatcher(0);
        ValueTask background = new BackgroundExecutor(dispatcher).Timer(TimeSpan.Zero);
        ValueTask foreground = new ForegroundExecutor(dispatcher).Timer(TimeSpan.Zero);
        Assert.True(background.IsCompleted);
        Assert.True(foreground.IsCompleted);
        Assert.False(dispatcher.HasPendingTasks);
        await background;
        await foreground;
    }

    [Fact]
    public void TimerCompletesAtExpirationWithoutABackgroundTask()
    {
        // gpui executor.rs: timer_completes_at_expiration_without_a_background_task
        var dispatcher = new TestDispatcher(0);
        var executor = new BackgroundExecutor(dispatcher);
        ValueTask timer = executor.Timer(TimeSpan.FromSeconds(1));
        Assert.Equal((0, 0), dispatcher.PendingTaskCounts);
        Assert.False(timer.IsCompleted);
        Assert.True(dispatcher.AdvanceClockToNextTimer());
        Assert.True(dispatcher.Tick());
        Assert.True(timer.IsCompleted);
        Assert.False(dispatcher.HasPendingTasks);
    }

    [Fact]
    public void SendFromBackgroundToForeground()
    {
        var dispatcher = new TestDispatcher(0);
        var foreground = new ForegroundExecutor(dispatcher);
        var background = new BackgroundExecutor(dispatcher);
        var channel = new TaskCompletionSource<int>();
        background.Spawn(() =>
        {
            channel.SetResult(42);
            return Task.CompletedTask;
        });
        Task<int> task = foreground.Spawn(async () => await channel.Task);
        Assert.Equal(42, dispatcher.RunUntil(task));
    }

    private static List<string> CaptureExecutionOrder(ulong seed, bool randomize)
    {
        var dispatcher = new TestDispatcher(seed) { Randomize = randomize };
        var foreground = new ForegroundExecutor(dispatcher);
        var background = new BackgroundExecutor(dispatcher);
        var order = new List<string>();
        for (int i = 0; i < 3; i++)
        {
            int n = i;
            foreground.Spawn(() =>
            {
                order.Add($"fg-{n}");
                return Task.CompletedTask;
            });
        }
        for (int i = 0; i < 3; i++)
        {
            int n = i;
            background.Spawn(() =>
            {
                order.Add($"bg-{n}");
                return Task.CompletedTask;
            });
        }
        dispatcher.RunUntilParked();
        return order;
    }

    [Fact]
    public void RandomizeOrder()
    {
        var deterministic = new HashSet<string>();
        for (ulong seed = 0; seed < 10; seed++)
        {
            List<string> order = CaptureExecutionOrder(seed, randomize: false);
            Assert.Equal(6, order.Count);
            deterministic.Add(string.Join(",", order));
        }
        Assert.Single(deterministic);

        var randomized = new HashSet<string>();
        for (ulong seed = 0; seed < 20; seed++)
        {
            List<string> order = CaptureExecutionOrder(seed, randomize: true);
            Assert.Equal(6, order.Count);
            randomized.Add(string.Join(",", order));
        }
        Assert.True(randomized.Count > 1, "Randomized mode should produce multiple different orders");
    }

    [Fact]
    public void BlockOnRunsBackgroundWork()
    {
        // test_block
        var dispatcher = new TestDispatcher(0);
        var channel = new TaskCompletionSource<int>();
        new BackgroundExecutor(dispatcher).Spawn(() =>
        {
            channel.SetResult(42);
            return Task.CompletedTask;
        });
        Assert.Equal(42, new ForegroundExecutor(dispatcher).BlockOn(async () => await channel.Task));
    }

    [Fact]
    public void ParkingPanicsWithPendingTraces()
    {
        // test_parking_panics, with capture_pending_traces: the message names where the stuck task was spawned.
        var dispatcher = new TestDispatcher(0) { CapturePendingTraces = true };
        var foreground = new ForegroundExecutor(dispatcher);
        var never = new TaskCompletionSource();
        Task stuck = SpawnStuckTask(foreground, never);
        var error = Assert.Throws<InvalidOperationException>(() => foreground.BlockOn(stuck));
        Assert.Contains("Parking forbidden", error.Message);
        Assert.Contains("Pending traces", error.Message);
        Assert.Contains(nameof(SpawnStuckTask), error.Message);
    }

    private static Task SpawnStuckTask(ForegroundExecutor foreground, TaskCompletionSource never) =>
        foreground.Spawn(async () => await never.Task);

    [Fact]
    public void ParkingFailureSuggestsPendingTracesWhenNotCaptured()
    {
        var dispatcher = new TestDispatcher(0) { CapturePendingTraces = false };
        var foreground = new ForegroundExecutor(dispatcher);
        var never = new TaskCompletionSource();
        var error = Assert.Throws<InvalidOperationException>(() => foreground.BlockOn(foreground.Spawn(async () => await never.Task)));
        Assert.Contains("Re-run with PENDING_TRACES=1 to show pending traces", error.Message);
        Assert.Empty(dispatcher.PendingTraces);
    }

    [Fact]
    public void PendingTracesForgetCompletedTasks()
    {
        var dispatcher = new TestDispatcher(0) { CapturePendingTraces = true };
        var foreground = new ForegroundExecutor(dispatcher);
        var gate = new TaskCompletionSource();
        Task task = foreground.Spawn(async () => await gate.Task);
        dispatcher.RunUntilParked();
        Assert.Single(dispatcher.PendingTraces);
        gate.SetResult();
        dispatcher.RunUntil(task);
        Assert.Empty(dispatcher.PendingTraces);
    }

    [Fact]
    public void BlockWithParking()
    {
        var dispatcher = new TestDispatcher(0);
        dispatcher.AllowParking();
        var channel = new TaskCompletionSource<int>();
        new BackgroundExecutor(dispatcher).Spawn(() =>
        {
            channel.SetResult(42);
            return Task.CompletedTask;
        });
        Assert.Equal(42, new ForegroundExecutor(dispatcher).BlockOn(async () => await channel.Task));
    }

    [Fact]
    public void BlockWithTimeout()
    {
        // Completes within the timeout.
        {
            var dispatcher = new TestDispatcher(0);
            Assert.True(new ForegroundExecutor(dispatcher).BlockWithTimeout(TimeSpan.FromMilliseconds(100), Task.FromResult(42)));
        }

        // Times out: a zero tick budget makes it deterministic.
        {
            var dispatcher = new TestDispatcher(0);
            dispatcher.SetTimeoutTicks(0, 0);
            Assert.False(new ForegroundExecutor(dispatcher).BlockWithTimeout(TimeSpan.FromMilliseconds(50), new TaskCompletionSource().Task));
        }

        // Makes progress but may still time out, depending on the seed's tick budget and stepping.
        var results = new HashSet<bool>();
        Many(100, dispatcher =>
        {
            Task<int> task = new BackgroundExecutor(dispatcher).Spawn(async () =>
            {
                for (int i = 1; i < 10; i++)
                {
                    await Task.Yield();
                }
                return 42;
            });
            results.Add(new ForegroundExecutor(dispatcher).BlockWithTimeout(TimeSpan.FromMilliseconds(50), task));
        });
        Assert.Equal([false, true], results.Order());

        // A timed-out task isn't cancelled, and time only moves when advanced explicitly.
        {
            var dispatcher = new TestDispatcher(0);
            dispatcher.SetTimeoutTicks(0, 0);
            var background = new BackgroundExecutor(dispatcher);
            Task<int> task = background.Spawn(async () =>
            {
                await background.Timer(TimeSpan.FromMilliseconds(100));
                return 123;
            });
            var foreground = new ForegroundExecutor(dispatcher);
            Assert.False(foreground.BlockWithTimeout(TimeSpan.FromMilliseconds(50), task));
            dispatcher.AdvanceClock(TimeSpan.FromMilliseconds(100));
            dispatcher.RunUntilParked();
            Assert.Equal(123, foreground.BlockOn(task));
        }
    }

    [Fact]
    public void BlockWithTimeoutDoesNotDeadlockWithOffThreadScheduling()
    {
        // Regression test for zed-industries/zed#66801: a timed block racing with scheduling from another thread.
        const int SpawnCount = 2_000;
        var dispatcher = new TestDispatcher(0);
        dispatcher.AllowParking();
        dispatcher.SetTimeoutTicks(0, 0);
        var foreground = new ForegroundExecutor(dispatcher);
        var background = new BackgroundExecutor(dispatcher);
        var start = new Barrier(2);
        bool finished = false;
        var spawner = Task.Factory.StartNew(() =>
        {
            start.SignalAndWait(TestContext.Current.CancellationToken);
            for (int i = 0; i < SpawnCount; i++)
            {
                background.Spawn(() => Task.CompletedTask);
            }
            Volatile.Write(ref finished, true);
        }, TestContext.Current.CancellationToken, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        start.SignalAndWait(TestContext.Current.CancellationToken);
        var pending = new TaskCompletionSource().Task;
        while (!Volatile.Read(ref finished))
        {
            Assert.False(foreground.BlockWithTimeout(TimeSpan.Zero, pending));
        }
        // The test stays on the dispatcher's thread, so it waits synchronously.
#pragma warning disable xUnit1031
        Assert.True(spawner.Wait(TimeSpan.FromSeconds(60), TestContext.Current.CancellationToken));
#pragma warning restore xUnit1031
        dispatcher.RunUntilParked();
        Assert.False(dispatcher.HasPendingWork);
    }

    [Fact]
    public void BlockDoesNotProgressSameSessionForeground()
    {
        bool task2MadeProgressOnce = false;
        Many(1000, dispatcher =>
        {
            var foreground1 = new ForegroundExecutor(dispatcher);
            var foreground2 = new ForegroundExecutor(dispatcher);
            Task task1 = foreground1.Spawn(() => Task.CompletedTask);
            Task task2 = foreground2.Spawn(() => Task.CompletedTask);
            foreground1.BlockOn(async () =>
            {
                await dispatcher.YieldRandom();
                Assert.False(task1.IsCompleted);
                task2MadeProgressOnce |= task2.IsCompleted;
            });
            dispatcher.RunUntil(task1);
            dispatcher.RunUntil(task2);
        });
        Assert.True(task2MadeProgressOnce, "Expected task from different foreground executor to make progress (at least once)");
    }

    [Fact]
    public void NondeterministicWakeIsDetected()
    {
        // test_nondeterministic_wake_detection: an outside thread wakes a task (posts its continuation) while
        // parking is forbidden; end_test reports it.
        var dispatcher = new TestDispatcher(0);
        var foreground = new ForegroundExecutor(dispatcher);
        SynchronizationContext? context = null;
        foreground.BlockOn(() =>
        {
            context = SynchronizationContext.Current;
            return Task.CompletedTask;
        });
        Assert.NotNull(context);
        // The test stays on the dispatcher's thread, so it waits synchronously.
#pragma warning disable xUnit1031
        Task.Factory.StartNew(() => context.Post(_ => { }, null), TestContext.Current.CancellationToken, TaskCreationOptions.LongRunning, TaskScheduler.Default)
            .Wait(TestContext.Current.CancellationToken);
#pragma warning restore xUnit1031
#pragma warning disable CS0618 // the obsolete EndTest shim still reports non-determinism
        var error = Assert.Throws<InvalidOperationException>(dispatcher.EndTest);
#pragma warning restore CS0618
        Assert.Contains("Your test is not deterministic", error.Message);
    }

    [Fact]
    public void NondeterminismAfterTheTestEndedThrowsOnTheOffendingThread()
    {
        var dispatcher = new TestDispatcher(0);
#pragma warning disable CS0618 // the obsolete EndTest shim: a finished, still running scheduler rejects outside work
        dispatcher.EndTest();
#pragma warning restore CS0618
        var background = new BackgroundExecutor(dispatcher);
        var error = Assert.ThrowsAny<Exception>(() =>
            Task.Factory.StartNew(() => background.Spawn(() => Task.CompletedTask), TestContext.Current.CancellationToken, TaskCreationOptions.LongRunning, TaskScheduler.Default)
                .Wait(TestContext.Current.CancellationToken));
        Assert.Contains("Your test is not deterministic", error.ToString());
    }

    [Fact]
    public void NondeterministicWakeAllowedWithParking()
    {
        var dispatcher = new TestDispatcher(0);
        dispatcher.AllowParking();
        var foreground = new ForegroundExecutor(dispatcher);
        var external = new TaskCompletionSource();
        Task.Factory.StartNew(external.SetResult, TestContext.Current.CancellationToken, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        foreground.BlockOn(async () => await external.Task);
#pragma warning disable CS0618 // the obsolete EndTest shim
        dispatcher.EndTest();
#pragma warning restore CS0618
    }

    [Fact]
    public void BackgroundPrioritySchedulingFavorsHighPriority()
    {
        int highBeforeLow = 0;
        const int Iterations = 100;
        for (ulong seed = 0; seed < Iterations; seed++)
        {
            var dispatcher = new TestDispatcher(seed);
            var background = new BackgroundExecutor(dispatcher);
            var order = new List<string>();
            for (int i = 0; i < 3; i++)
            {
                int n = i;
                background.Spawn(() =>
                {
                    order.Add($"low-{n}");
                    return Task.CompletedTask;
                }, Priority.Low);
            }
            for (int i = 0; i < 3; i++)
            {
                int n = i;
                background.Spawn(() =>
                {
                    order.Add($"high-{n}");
                    return Task.CompletedTask;
                }, Priority.High);
            }
            dispatcher.RunUntilParked();
            if (order.Take(3).Count(s => s.StartsWith("high", StringComparison.Ordinal)) >= 2)
            {
                highBeforeLow++;
            }
        }
        Assert.True(highBeforeLow > Iterations / 2, $"Expected high priority tasks to run first more often, got {highBeforeLow} of {Iterations}");
    }

    [Fact]
    public void BackgroundWorkIsNotOnTheMainThread()
    {
        var dispatcher = new TestDispatcher(0);
        var background = new BackgroundExecutor(dispatcher);
        var foreground = new ForegroundExecutor(dispatcher);
        Assert.True(dispatcher.IsMainThread);
        Assert.False(dispatcher.RunUntil(background.Run(() => dispatcher.IsMainThread)));
        Assert.True(dispatcher.RunUntil(foreground.Spawn(() => Task.FromResult(dispatcher.IsMainThread))));
        Assert.True(dispatcher.IsMainThread);
    }

    [Fact]
    public void TickBackgroundOnlySkipsForegroundTasks()
    {
        var dispatcher = new TestDispatcher(0);
        bool foregroundRan = false, backgroundRan = false;
        new ForegroundExecutor(dispatcher).Spawn(() =>
        {
            foregroundRan = true;
            return Task.CompletedTask;
        });
        new BackgroundExecutor(dispatcher).Spawn(() =>
        {
            backgroundRan = true;
            return Task.CompletedTask;
        });
        Assert.Equal((1, 1), dispatcher.PendingTaskCounts);
        while (dispatcher.TickBackgroundOnly())
        {
        }
        Assert.True(backgroundRan);
        Assert.False(foregroundRan);
        dispatcher.RunUntilParked();
        Assert.True(foregroundRan);
    }

    [Fact]
    public void SpawnBlockingRunsOnTheTestThreadByDefault()
    {
        // test_background_executor_spawn_blocking
        Many(20, dispatcher =>
        {
            int caller = Environment.CurrentManagedThreadId;
            var channel = new BlockingCollection<int>();
            Task<int> task = new BackgroundExecutor(dispatcher).SpawnBlocking(() =>
            {
                Assert.Equal(caller, Environment.CurrentManagedThreadId);
                Assert.True(channel.TryTake(out int value));
                return value;
            });
            channel.Add(42, TestContext.Current.CancellationToken);
            Assert.Equal(42, dispatcher.RunUntil(task));
        });
    }

    [Fact]
    public void SpawnBlockingCancelledBeforeStartNeverRuns()
    {
        var dispatcher = new TestDispatcher(0);
        using var cancel = new CancellationTokenSource();
        Task<int> task = new BackgroundExecutor(dispatcher).SpawnBlocking<int>(
            () => throw new InvalidOperationException("cancelled work must not start"), cancel.Token);
        cancel.Cancel();
        dispatcher.RunUntilParked();
        Assert.True(task.IsCanceled);
    }

    [Fact]
    public void SpawnBlockingCanWaitForTheTestThread()
    {
        // gpui test_context.rs: spawn_blocking_can_wait_for_test_thread
        var dispatcher = new TestDispatcher(0);
        var foreground = new ForegroundExecutor(dispatcher);
        var executor = new BackgroundExecutor(dispatcher);
        int caller = Environment.CurrentManagedThreadId;
        executor.AllowBlockingThreads();
        Assert.Equal(caller, dispatcher.RunUntil(executor.Run(() => Environment.CurrentManagedThreadId)));
        var started = new TaskCompletionSource<int>();
        var release = new BlockingCollection<int>();
        Task<int> task = executor.SpawnBlocking(() =>
        {
            Assert.False(executor.IsMainThread);
            // Completing a test-thread task from the worker is allowed: blocking workers are known threads.
            started.SetResult(Environment.CurrentManagedThreadId);
            Assert.True(release.TryTake(out int value, TimeSpan.FromSeconds(5)));
            return value;
        }, TestContext.Current.CancellationToken);
        executor.ForbidBlockingThreads();
        Assert.NotEqual(caller, foreground.BlockOn(async () => await started.Task));
        Assert.Equal(caller, dispatcher.RunUntil(executor.SpawnBlocking(() => Environment.CurrentManagedThreadId, TestContext.Current.CancellationToken)));
        release.Add(42, TestContext.Current.CancellationToken);
        Assert.Equal(42, foreground.BlockOn(task));

        executor.AllowParking();
        Assert.Equal(caller, dispatcher.RunUntil(executor.SpawnBlocking(() => Environment.CurrentManagedThreadId, TestContext.Current.CancellationToken)));
        executor.ForbidParking();
#pragma warning disable CS0618 // the obsolete EndTest shim
        dispatcher.EndTest();
#pragma warning restore CS0618
    }

    [Fact]
    public async Task SpawnBlockingUsesASeparateThreadInProduction()
    {
        // platform_scheduler.rs: spawn_blocking_uses_a_separate_pool
        var dispatcher = new MainThreadDispatcher();
        var background = new BackgroundExecutor(dispatcher);
        int caller = Environment.CurrentManagedThreadId;
        (int worker, int result) = await background.SpawnBlocking(() => (Environment.CurrentManagedThreadId, 42), TestContext.Current.CancellationToken);
        Assert.NotEqual(caller, worker);
        Assert.Equal(42, result);
    }
}
