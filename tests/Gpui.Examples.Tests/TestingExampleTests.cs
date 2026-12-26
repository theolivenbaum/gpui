// Port of the tests in crates/gpui/examples/testing.rs: a walkthrough of GPUI's testing infrastructure.
// `GpuiTest.Run` stands in for the `#[gpui::test]` macro (contexts, seeds, iterations, async bodies, teardown).
using Gpui.Examples.Testing;

namespace Gpui.Examples.Tests;

public class TestingExampleTests
{
    /// <summary>
    /// Here's a basic GPUI test. Just run it through <c>GpuiTest.Run</c> and take a TestAppContext as an argument!
    /// Note that synchronous side effects run immediately after your "Update*" calls complete.
    /// </summary>
    [Fact]
    public void BasicTesting() => GpuiTest.Run(cx =>
    {
        Entity<Counter> counter = cx.New<Counter>(ccx => new Counter(ccx));

        counter.Update(cx, (counter, _) => counter.Count = 42);

        int updated = counter.ReadWith(cx, (counter, _) => counter.Count);
        Assert.Equal(42, updated);

        // Emit an event - the subscriber will run immediately after the update finishes
        counter.Update(cx, (_, ccx) => ccx.Emit(new CounterEvent()));

        int countAfterUpdate = counter.ReadWith(cx, (counter, _) => counter.Count);
        Assert.True(countAfterUpdate == 999, "Side effects should run after update completes");
    });

    /// <summary>
    /// Tests which involve the window require you to construct a VisualTestContext. Just like synchronous side
    /// effects, the window will be drawn after every "Update*" call, so you can test render-dependent behavior.
    /// </summary>
    [Fact]
    public void CounterInWindow() => GpuiTest.Run(async cx =>
    {
        WindowHandle<Counter> window = await cx.Update(app => app.OpenWindow(new WindowOptions(), (_, wcx) => wcx.New<Counter>(ccx => new Counter(ccx))));

        var vcx = VisualTestContext.FromWindow(window, cx);
        Entity<Counter> counter = window.RootView(vcx.App);

        // Action dispatch depends on the element tree to resolve which action handler to call, and this works
        // exactly as you'd expect in a test.
        FocusHandle focusHandle = counter.ReadWith(vcx, (counter, _) => counter.FocusHandle);
        vcx.Update((window, app) => focusHandle.DispatchAction(new Increment(), window, app));

        int countAfter = counter.ReadWith(vcx, (counter, _) => counter.Count);
        Assert.True(countAfter == 1, "Action dispatched via focus handle should increment");
    });

    /// <summary>
    /// GPUI tests can also be async, simply pass an async lambda. Note that the test executor is single thread,
    /// so async side effects (including background tasks) won't run until you explicitly yield control.
    /// </summary>
    [Fact]
    public void AsyncOperations() => GpuiTest.Run(async cx =>
    {
        Entity<Counter> counter = cx.New<Counter>(ccx => new Counter(ccx));

        // Tasks can be awaited directly
        await counter.Update(cx, (counter, ccx) => counter.Load(ccx));

        int count = counter.ReadWith(cx, (counter, _) => counter.Count);
        Assert.True(count == 100, "Load task should have set count to 100");

        // But side effects don't run until you yield control
        counter.Update(cx, (counter, ccx) => counter.Reload(ccx));

        count = counter.ReadWith(cx, (counter, _) => counter.Count);
        Assert.True(count == 100, "Detached reload task shouldn't have run yet");

        // This runs all pending tasks
        cx.RunUntilParked();

        count = counter.ReadWith(cx, (counter, _) => counter.Count);
        Assert.True(count == 150, "Reload task should have run after parking");
    });

    /// <summary>
    /// Note that the test executor fails if you await a task that waits on something outside GPUI's control,
    /// like reading a file or network IO. You should mock external systems where possible, as this feature can
    /// be used to detect potential deadlocks in your async code. However, if you want to disable this check use
    /// <c>AllowParking()</c>.
    /// </summary>
    [Fact]
    public void AllowParking() => GpuiTest.Run(async cx =>
    {
        // Allow the thread to park
        cx.Executor.AllowParking();

        // Simulate an external system (like a file system) on a thread-pool thread
        var channel = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        _ = Task.Run(async () =>
        {
            await Task.Delay(5);
            channel.SetResult(42);
        });

        // Without AllowParking(), this await would fail because GPUI's scheduler runs out of tasks while
        // waiting for the external thread.
        int result = await channel.Task;
        Assert.Equal(42, result);
    });

    /// <summary>The check <see cref="AllowParking"/> disables (not in the Rust walkthrough).</summary>
    [Fact]
    public void AwaitingTheOutsideWorldWithoutAllowParkingFails()
    {
        var never = new TaskCompletionSource<int>();
        var error = Assert.Throws<InvalidOperationException>(() => GpuiTest.Run(async _ => await never.Task));
        Assert.Contains("Parking forbidden", error.Message);
    }

    /// <summary>GPUI also provides support for property testing, via the iterations flag.</summary>
    [Fact]
    public void CounterRandomOperations() => GpuiTest.Run(async (TestAppContext cx, Random rng) =>
    {
        WindowHandle<Counter> window = await cx.Update(app => app.OpenWindow(new WindowOptions(), (_, wcx) => wcx.New<Counter>(ccx => new Counter(ccx))));
        var vcx = VisualTestContext.FromWindow(window, cx);

        Entity<Counter> counter = vcx.New<Counter>(ccx => new Counter(ccx));

        // Perform random increments/decrements
        int expected = 0;
        for (int i = 0; i < 100; i++)
        {
            if (rng.Next(2) == 0)
            {
                expected += 1;
                counter.UpdateIn(vcx, (counter, window, ccx) => counter.OnIncrement(new Increment(), window, ccx));
            }
            else
            {
                expected -= 1;
                counter.UpdateIn(vcx, (counter, window, ccx) => counter.OnDecrement(new Decrement(), window, ccx));
            }
        }

        int actual = counter.ReadWith(vcx, (counter, _) => counter.Count);
        Assert.True(actual == expected, "Counter should match expected after random ops");
    }, iterations: 10);

    // Now, all of those tests are good, but GPUI also provides strong support for testing distributed systems.
    // Let's setup a mock network and enhance the counter to send messages over it.

    /// <summary>The state of the mock network.</summary>
    private sealed class MockNetworkState
    {
        public List<int> Ordering { get; } = [];
        public List<int> AToB { get; } = [];
        public List<int> BToA { get; } = [];
    }

    /// <summary>A mock network that delivers messages between two peers.</summary>
    private sealed class MockNetwork
    {
        public MockNetworkState State { get; } = new();

        public NetworkClient AClient() => new(this, IsA: true);

        public NetworkClient BClient() => new(this, IsA: false);
    }

    /// <summary>A client handle for sending/receiving messages over the mock network. See, networking is easy!</summary>
    private sealed record NetworkClient(MockNetwork Network, bool IsA)
    {
        public void Send(int value)
        {
            lock (Network.State)
            {
                Network.State.Ordering.Add(value);
                (IsA ? Network.State.BToA : Network.State.AToB).Add(value);
            }
        }

        public List<int> ReceiveAll()
        {
            lock (Network.State)
            {
                List<int> queue = IsA ? Network.State.AToB : Network.State.BToA;
                List<int> received = [.. queue];
                queue.Clear();
                return received;
            }
        }
    }

    /// <summary>A networked counter that can send/receive over a mock network.</summary>
    private sealed class NetworkedCounter(NetworkClient client)
    {
        public int Count { get; private set; }

        /// <summary>Increment the counter and broadcast the change.</summary>
        public void Increment(int delta, Context<NetworkedCounter> cx)
        {
            Count += delta;
            _ = cx.BackgroundSpawn(() =>
            {
                client.Send(delta);
                return Task.CompletedTask;
            });
        }

        /// <summary>Process incoming increment requests.</summary>
        public void Sync()
        {
            foreach (int delta in client.ReceiveAll())
            {
                Count += delta;
            }
        }
    }

    /// <summary>You can simulate distributed systems with multiple app contexts, simply by adding additional parameters.</summary>
    [Fact]
    public void AppSync() => GpuiTest.Run((TestAppContext cxA, TestAppContext cxB) =>
    {
        var network = new MockNetwork();

        Entity<NetworkedCounter> a = cxA.New(() => new NetworkedCounter(network.AClient()));
        Entity<NetworkedCounter> b = cxB.New(() => new NetworkedCounter(network.BClient()));

        // B increments locally and broadcasts the delta
        b.Update(cxB, (b, ccx) => b.Increment(42, ccx));
        Assert.Equal(42, b.ReadWith(cxB, (b, _) => b.Count)); // B's count is set immediately
        Assert.Equal(0, a.ReadWith(cxA, (a, _) => a.Count)); // A's count is in a side effect

        cxB.RunUntilParked(); // Send the delta from B
        a.Update(cxA, (a, _) => a.Sync()); // Receive the delta at A

        Assert.Equal(42, b.ReadWith(cxB, (b, _) => b.Count)); // Both counts now match
        Assert.Equal(42, a.ReadWith(cxA, (a, _) => a.Count));
    });

    /// <summary>
    /// Multiple apps can run concurrently, and to capture this each test app shares a dispatcher. Whenever you call
    /// <c>RunUntilParked</c>, the dispatcher will randomly pick which app's tasks to run next. This allows you to
    /// test that your distributed code is robust to different execution orderings.
    /// </summary>
    [Fact]
    public void RandomInterleaving()
    {
        int reordered = 0;
        GpuiTest.Run((TestAppContext cxA, TestAppContext cxB, Random rng) =>
        {
            var network = new MockNetwork();

            // Track execution order
            var originalOrder = new List<int>();
            Entity<NetworkedCounter> a = cxA.New(() => new NetworkedCounter(network.AClient()));
            Entity<NetworkedCounter> b = cxB.New(() => new NetworkedCounter(network.BClient()));

            int numOperations = rng.Next(3, 8);

            for (int i = 0; i < numOperations; i++)
            {
                bool which = rng.Next(2) == 0;
                int delta = i;

                originalOrder.Add(i);
                if (which)
                {
                    b.Update(cxB, (b, ccx) => b.Increment(delta, ccx));
                }
                else
                {
                    a.Update(cxA, (a, ccx) => a.Increment(delta, ccx));
                }
            }

            // This will send all of the pending increment messages, from both a and b
            cxA.RunUntilParked();

            a.Update(cxA, (a, _) => a.Sync());
            b.Update(cxB, (b, _) => b.Sync());

            int aCount = a.ReadWith(cxA, (a, _) => a.Count);
            int bCount = b.ReadWith(cxB, (b, _) => b.Count);

            Assert.True(aCount == bCount, "A and B should have the same count");

            // Nicely format the execution order output (shown in the test's output).
            List<int> actual = network.State.Ordering;
            string spawned = string.Join(", ", originalOrder);
            string ran = string.Join(", ", actual);
            string diff = string.Join(", ", originalOrder.Zip(actual, (o, r) => o == r ? " " : "^"));
            TestContext.Current.TestOutputHelper?.WriteLine($"spawned: [{spawned}]");
            TestContext.Current.TestOutputHelper?.WriteLine($"ran:     [{ran}]");
            TestContext.Current.TestOutputHelper?.WriteLine($"         [{diff}]");
            if (!originalOrder.SequenceEqual(actual))
            {
                reordered++;
            }
        }, iterations: 10);

        // Not in the Rust test: across the seeds, the dispatcher really does run the sends out of order.
        if (Environment.GetEnvironmentVariable("SEED") is null && Environment.GetEnvironmentVariable("ITERATIONS") is null)
        {
            Assert.True(reordered > 0, "some seed should interleave the background sends differently");
        }
    }

    /// <summary>The app itself: the counter renders, and the up/down bindings and buttons drive it.</summary>
    [Fact]
    public void CounterWindowRespondsToKeysAndClicks()
    {
        (TestAppContext cx, TestWindowHandle<Counter> window) = ExampleHarness.Open(Counter.Build, 300, 200, Counter.BindKeys);
        ExampleHarness.AssertPainted(window.Scene);
        Entity<Counter> counter = window.RootView;
        Assert.True(counter.Read(cx).FocusHandle.IsFocused(window.Window));

        window.SimulateKeystrokes("up up down up");
        Assert.Equal(2, counter.Read(cx).Count);

        // The four buttons, top-left to bottom-right: − + / Load Reload.
        Point<Pixels>[] buttons = [.. window.Scene.Quads.AsReadOnlySpan().ToArray()
            .Where(q => q.Background.SolidColor == (Hsla)Rgba.FromRgb(0x313244))
            .OrderBy(q => q.Bounds.Origin.Y.Value).ThenBy(q => q.Bounds.Origin.X.Value)
            .Select(q => new Point<Pixels>(Px(q.Bounds.Center.X.Value), Px(q.Bounds.Center.Y.Value)))];
        Assert.Equal(4, buttons.Length);
        window.SimulateClick(buttons[0]);
        Assert.Equal(1, counter.Read(cx).Count);
        window.SimulateClick(buttons[2]);
        Assert.Equal(100, counter.Read(cx).Count);
        window.SimulateClick(buttons[3]);
        Assert.Equal(150, counter.Read(cx).Count);
        window.SimulateClick(buttons[1]);
        Assert.Equal(151, counter.Read(cx).Count);
    }
}
