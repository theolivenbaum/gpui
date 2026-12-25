using System.Collections.Concurrent;

namespace Gpui.Scheduler.Tests;

/// <summary>
/// Dedicated executors (gpui_scheduler's <c>spawn_dedicated</c>, <c>DedicatedBuilder</c>, <c>DedicatedExecutor</c>):
/// ports of the test-scheduler tests in <c>tests.rs</c> and the real-thread tests in gpui's <c>platform_scheduler.rs</c>.
/// </summary>
public class DedicatedExecutorTests
{
    private static readonly TimeSpan s_wait = TimeSpan.FromSeconds(10);

    // ---- Test dispatcher: dedicated work is a fresh session on the deterministic loop. --------------------------

    [Fact]
    public async Task SpawnDedicatedRoundTripsOnTheTestLoop()
    {
        // test_spawn_dedicated_basic_round_trip
        var dispatcher = new TestDispatcher(0);
        int testThread = Environment.CurrentManagedThreadId;
        int ranOn = -1;
        Task<int> task = new BackgroundExecutor(dispatcher).SpawnDedicated(_ =>
        {
            ranOn = Environment.CurrentManagedThreadId;
            return Task.FromResult(42);
        });
        dispatcher.RunUntilParked();
        Assert.Equal(42, await task);
        Assert.Equal(testThread, ranOn);
    }

    [Fact]
    public async Task DedicatedBuilderRunsNamedWorkOnTheTestLoop()
    {
        // test_dedicated_builder_runs_named_work_on_the_test_loop
        var dispatcher = new TestDispatcher(0);
        Task<int> task = new BackgroundExecutor(dispatcher).Dedicated().Name("named-dedicated").Spawn(_ => Task.FromResult(42));
        dispatcher.RunUntilParked();
        Assert.Equal(42, await task);
    }

    [Fact]
    public async Task TheDedicatedExecutorSpawnsOntoItsOwnSession()
    {
        // test_spawn_dedicated_inner_spawn_local
        var dispatcher = new TestDispatcher(0);
        ForegroundExecutor? inner = null;
        Task<int> task = new BackgroundExecutor(dispatcher).SpawnDedicated(async executor =>
        {
            inner = executor;
            int value = 0;
            await executor.Spawn(() =>
            {
                value = 99;
                return Task.CompletedTask;
            });
            return value;
        });
        dispatcher.RunUntilParked();
        Assert.Equal(99, await task);
        Assert.NotEqual(SessionId.Default, inner!.Session);
    }

    [Fact]
    public void DetachedChildRunsAfterTheRootCompletes()
    {
        // test_spawn_dedicated_detached_child_runs_after_root_completes
        var dispatcher = new TestDispatcher(0);
        bool childRan = false;
        Task task = new BackgroundExecutor(dispatcher).SpawnDedicated(executor =>
        {
            _ = executor.Spawn(() =>
            {
                childRan = true;
                return Task.CompletedTask;
            });
            return Task.CompletedTask;
        });
        dispatcher.RunUntilParked();
        Assert.True(task.IsCompletedSuccessfully);
        Assert.True(childRan);
    }

    [Fact]
    public void DedicatedSessionsInterleaveDeterministically()
    {
        // test_spawn_dedicated_determinism_under_many
        List<string> Run()
        {
            var outcomes = new List<string>();
            for (ulong seed = 0; seed < 20; seed++)
            {
                using var runtime = new TestRuntime(seed);
                TestDispatcher dispatcher = runtime.Scheduler;
                var background = new BackgroundExecutor(dispatcher);
                var trace = new List<int>();
                var tasks = new List<Task<int>>();
                for (int id = 0; id < 4; id++)
                {
                    int captured = id;
                    tasks.Add(background.SpawnDedicated(async executor =>
                    {
                        for (int step = 0; step < 3; step++)
                        {
                            trace.Add((captured * 100) + step);
                            await executor.Spawn(() => Task.CompletedTask);
                        }
                        return captured;
                    }));
                }
                dispatcher.RunUntilParked();
                Assert.Equal([0, 1, 2, 3], tasks.Select(t => t.Result));
                outcomes.Add(string.Join(",", trace));
                runtime.Finish();
            }
            return outcomes;
        }

        List<string> first = Run();
        Assert.Equal(first, Run());
        Assert.Contains(first, trace =>
        {
            int[] steps = [.. trace.Split(',').Select(int.Parse)];
            return steps.Zip(steps.Skip(1)).Any(pair => pair.First / 100 != pair.Second / 100);
        });
    }

    [Fact]
    public async Task DedicatedExecutorSpawnsOnTheTestLoop()
    {
        // test_dedicated_executor_spawn
        var dispatcher = new TestDispatcher(0);
        using DedicatedExecutor dedicated = new BackgroundExecutor(dispatcher).DedicatedExecutor();
        Task<int> task = dedicated.Spawn(() => Task.FromResult(42));
        dispatcher.RunUntilParked();
        Assert.Equal(42, await task);
    }

    [Fact]
    public void ADisposedDedicatedExecutorCancelsQueuedAndLaterWork()
    {
        // Rust: "Dropping the handle cancels the session: queued and future spawns resolve to cancelled tasks."
        var dispatcher = new TestDispatcher(0);
        DedicatedExecutor dedicated = new BackgroundExecutor(dispatcher).DedicatedExecutor();
        bool ran = false;
        Task queued = dedicated.Spawn(() =>
        {
            ran = true;
            return Task.CompletedTask;
        });
        dedicated.Dispose();
        Task later = dedicated.Spawn(() => Task.CompletedTask);
        dispatcher.RunUntilParked();
        Assert.False(ran);
        Assert.True(queued.IsCanceled);
        Assert.True(later.IsCanceled);
    }

    [Fact]
    public void ThreadPriorityFollowsQueuePriority()
    {
        // `impl From<Priority> for ThreadPriority`
        Assert.Equal(ThreadPriority.UserInteractive, Priority.High.ToThreadPriority());
        Assert.Equal(ThreadPriority.Normal, Priority.Medium.ToThreadPriority());
        Assert.Equal(ThreadPriority.Utility, Priority.Low.ToThreadPriority());
    }

    // ---- Real dispatcher: dedicated work runs on its own OS thread. ---------------------------------------------

    [Fact]
    public void DedicatedExecutorTasksShareOneThread()
    {
        // dedicated_executor_tasks_share_one_thread
        var background = new BackgroundExecutor(new MainThreadDispatcher());
        using DedicatedExecutor dedicated = background.DedicatedExecutor();
        int first = Wait(dedicated.Spawn(() => Task.FromResult(Environment.CurrentManagedThreadId)));
        int second = Wait(dedicated.Spawn(async () =>
        {
            await Task.Yield();
            return Environment.CurrentManagedThreadId;
        }));
        Assert.Equal(first, second);
        Assert.NotEqual(Environment.CurrentManagedThreadId, first);
    }

    [Fact]
    public void SpawnDedicatedRunsOnARealSeparateThread()
    {
        // spawn_dedicated_runs_on_a_real_separate_thread
        var background = new BackgroundExecutor(new MainThreadDispatcher());
        // Repeated: the thread must count the root task before it can run out of work (it once exited at the first
        // await, before the spawning thread counted the task, and the continuation started a new thread).
        for (int i = 0; i < 100; i++)
        {
            Task<(int Before, int After)> task = background.SpawnDedicated(async _ =>
            {
                int before = Environment.CurrentManagedThreadId;
                await Task.Yield();
                await Task.Delay(1);
                return (before, Environment.CurrentManagedThreadId);
            });
            (int before, int after) = Wait(task);
            Assert.Equal(before, after);
            Assert.NotEqual(Environment.CurrentManagedThreadId, before);
        }
    }

    [Fact]
    public void DedicatedBuilderNamesTheThread()
    {
        // dedicated_builder_names_the_thread, dedicated_builder_executor_uses_configured_name_and_priority
        var background = new BackgroundExecutor(new MainThreadDispatcher());
        Assert.Equal("named-dedicated", Wait(background.Dedicated().Name("named-dedicated").Spawn(_ => Task.FromResult(Thread.CurrentThread.Name))));
        using DedicatedExecutor executor = background.Dedicated().Name("named-executor").Priority(Priority.High).Executor();
        Assert.Equal("named-executor", Wait(executor.Spawn(() => Task.FromResult(Thread.CurrentThread.Name))));
        Assert.StartsWith("spawn_dedicated session", Wait(background.SpawnDedicated(_ => Task.FromResult(Thread.CurrentThread.Name))));
    }

    [Fact]
    public void TheDedicatedThreadExitsOnceItsWorkIsDone()
    {
        // spawn_dedicated_thread_tears_down_after_work_completes
        var background = new BackgroundExecutor(new MainThreadDispatcher());
        Thread? thread = null;
        Wait(background.SpawnDedicated(_ =>
        {
            thread = Thread.CurrentThread;
            return Task.CompletedTask;
        }));
        Assert.True(thread!.Join(s_wait), "the dedicated thread kept running after its work completed");
    }

    [Fact]
    public void ADetachedChildKeepsTheDedicatedThreadAlive()
    {
        // spawn_dedicated_detached_child_outlives_root
        var background = new BackgroundExecutor(new MainThreadDispatcher());
        using var gate = new ManualResetEventSlim();
        var childDone = new BlockingCollection<int>();
        int rootThread = Wait(background.SpawnDedicated(executor =>
        {
            _ = executor.Spawn(async () =>
            {
                // Blocking is fine here: the thread belongs to this session alone.
                gate.Wait();
                await Task.Yield();
                childDone.Add(Environment.CurrentManagedThreadId);
            });
            return Task.FromResult(Environment.CurrentManagedThreadId);
        }));
        Assert.False(childDone.TryTake(out _, TimeSpan.FromMilliseconds(50)));
        gate.Set();
        Assert.True(childDone.TryTake(out int childThread, s_wait));
        Assert.Equal(rootThread, childThread);
    }

    private static T Wait<T>(Task<T> task)
    {
        Assert.True(task.Wait(s_wait), "dedicated work did not complete");
        return task.Result;
    }

    private static void Wait(Task task) => Assert.True(task.Wait(s_wait), "dedicated work did not complete");
}
