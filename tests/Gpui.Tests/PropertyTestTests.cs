using Gpui.Scheduler;

namespace Gpui.Tests;

/// <summary>
/// The port of <c>#[gpui::property_test]</c> (proptest strategies, shrinking, the injected scheduler seed) and the
/// Rust property tests of GPUI's test support (<c>app/test_context.rs</c>, <c>executor.rs</c>, <c>interactivity.rs</c>).
/// </summary>
public class PropertyTestTests
{
    private static bool SeedPinned => Environment.GetEnvironmentVariable("SEED") is not null;

    [Fact]
    public void IntegersShrinkToTheBoundaryOfTheFailure()
    {
        var error = Assert.Throws<PropertyTestFailedException>(() =>
            PropertyTestRunner.Run(Strategy.Range(0, 1000), x => Assert.True(x < 500)));
        Assert.Equal("500", error.MinimalInput);
        Assert.Contains("minimal failing input: 500", error.Message);
    }

    [Fact]
    public void NegativeIntegersShrinkTowardsZero()
    {
        var error = Assert.Throws<PropertyTestFailedException>(() =>
            PropertyTestRunner.Run(Strategy.RangeInclusive(-1000, -1), x => Assert.True(x > -300)));
        Assert.Equal("-300", error.MinimalInput);
    }

    [Fact]
    public void ListsShrinkByRemovingThenShrinkingElements()
    {
        IReadOnlyList<int>? minimal = null;
        var error = Assert.Throws<PropertyTestFailedException>(() =>
            PropertyTestRunner.Run(Strategy.Vec(Strategy.Range(0, 50), 1, 20), values =>
            {
                minimal = values;
                Assert.True(values.Sum() < 100);
            }));
        // The last run failed with the reported input, and it is locally minimal: dropping any element passes.
        var reported = error.MinimalInput.Trim('[', ']').Split(", ").Select(int.Parse).ToList();
        Assert.True(reported.Sum() >= 100);
        for (int i = 0; i < reported.Count; i++)
        {
            Assert.True(reported.Where((_, j) => j != i).Sum() < 100, $"removing element {i} of {error.MinimalInput} still fails");
        }
        Assert.NotNull(minimal);
    }

    [Fact]
    public void TuplesShrinkEachComponent()
    {
        var error = Assert.Throws<PropertyTestFailedException>(() =>
            PropertyTestRunner.Run(Strategy.Tuple(Strategy.Range(0, 100), Strategy.Bool, Strategy.Select("a", "b", "c")), v =>
                Assert.False(v.Item1 >= 10 && v.Item2)));
        Assert.Equal("(10, True, \"a\")", error.MinimalInput);
    }

    [Fact]
    public void GenerationIsReproducible()
    {
        static List<string> Generate()
        {
            var seen = new List<string>();
            PropertyTestRunner.Run(Strategy.Tuple(Strategy.Range(0, 1_000_000), Strategy.Index, Strategy.Vec(Strategy.Bool, 0, 5)),
                v => seen.Add(PropertyTestRunner.Format(v)), new PropertyTestConfig { Cases = 20 });
            return seen;
        }
        List<string> first = Generate();
        Assert.Equal(20, first.Count);
        Assert.Equal(first, Generate());
        Assert.True(first.Distinct().Count() > 1);
    }

    [Fact]
    public void SampleIndexScalesToTheCollection()
    {
        Assert.Equal(0, new SampleIndex(0).Index(7));
        Assert.Equal(6, new SampleIndex(ulong.MaxValue).Index(7));
        Assert.Equal(3, new SampleIndex(ulong.MaxValue / 2 + 1).Index(7));
    }

    [Fact]
    public void EachCaseGetsAFreshDispatcherSeededWithTheInjectedSeed()
    {
        var seeds = new List<ulong>();
        GpuiTest.Property(Strategy.Range(0, 10), (TestAppContext cx, int _) => seeds.Add(cx.Dispatcher.Seed),
            new PropertyTestConfig { Cases = 8 });
        Assert.Equal(8, seeds.Count);
        if (!SeedPinned)
        {
            Assert.True(seeds.Distinct().Count() > 1, "the scheduler seed is generated per case");
        }
    }

    [Fact]
    public void FailuresShrinkTheInputButKeepTheSchedulerSeed()
    {
        var seedsOfFailures = new HashSet<ulong>();
        var error = Assert.Throws<PropertyTestFailedException>(() =>
            GpuiTest.Property(Strategy.Range(0, 1000), (TestAppContext cx, int x) =>
            {
                if (x >= 250)
                {
                    seedsOfFailures.Add(cx.Dispatcher.Seed);
                    throw new InvalidOperationException("too big");
                }
            }));
        Assert.EndsWith(", 250)", error.MinimalInput);
        Assert.Single(seedsOfFailures);
        Assert.Equal(seedsOfFailures.Single(), error.SchedulerSeed);
        Assert.Equal("too big", error.InnerException!.Message);
    }

    [Fact]
    public void PropertyTestRunsShutdown()
    {
        // test_context.rs: property_test_runs_shutdown (cleanup runs before app shutdown).
        bool shutDown = false;
        GpuiTest.Property(cx =>
        {
            bool cleanupRan = false;
            cx.App.OnQuit(_ => cleanupRan = true);
            cx.App.OnQuit(_ =>
            {
                Assert.True(cleanupRan, "test cleanup must run before app shutdown");
                shutDown = true;
            });
        }, new PropertyTestConfig { Cases = 1 });
        Assert.True(shutDown);
    }

    private static void RetainEntityInPendingTask(TestAppContext cx, BackgroundExecutor executor)
    {
        Entity<object> entity = cx.New(() => new object());
        ValueTask timer = executor.Timer(TimeSpan.FromSeconds(60));
        executor.Spawn(async () =>
        {
            await timer;
            GC.KeepAlive(entity);
        });
    }

    [Fact]
    public void SyncPropertyTestDrainsTasks()
    {
        // executor.rs: sync_property_test_drains_tasks_before_checking_leaks
        TestDispatcher? dispatcher = null;
        GpuiTest.Property(Strategy.Just(0), (TestAppContext cx, TestAppContext other, int _) =>
        {
            dispatcher = cx.Dispatcher;
            RetainEntityInPendingTask(cx, cx.Executor);
            RetainEntityInPendingTask(other, cx.Executor);
            Assert.True(dispatcher.HasPendingTimers);
        }, new PropertyTestConfig { Cases = 1 });
        Assert.False(dispatcher!.HasPendingTasks);
    }

    [Fact]
    public void AsyncPropertyTestDrainsTasks()
    {
        // executor.rs: async_property_test_drains_tasks_before_checking_leaks
        TestDispatcher? dispatcher = null;
        GpuiTest.Property(async cx =>
        {
            dispatcher = cx.Dispatcher;
            RetainEntityInPendingTask(cx, cx.Executor);
            Assert.Equal(42, await cx.Executor.Spawn(() => Task.FromResult(42)));
        }, new PropertyTestConfig { Cases = 1 });
        Assert.False(dispatcher!.HasPendingTasks);
    }

    [Fact]
    public void PropertyTestsReportNondeterminism()
    {
        var error = Assert.Throws<PropertyTestFailedException>(() =>
            GpuiTest.Property(cx =>
            {
                SynchronizationContext context = cx.ForegroundExecutor.SynchronizationContext;
                Task.Factory.StartNew(() => context.Post(_ => { }, null), CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default).Wait();
            }, new PropertyTestConfig { Cases = 1 }));
        Assert.Contains("Your test is not deterministic", error.InnerException!.Message);
    }

    [Fact]
    public void ScrollHandleTracksVariableRowsAcrossLayouts()
    {
        // interactivity.rs: scroll_handle_tracks_variable_rows_across_layouts
        GpuiTest.Property(
            Strategy.Tuple(
                Strategy.Vec(Strategy.Range<ushort>(0, 50), 1, 20),
                Strategy.Range<ushort>(10, 120),
                Strategy.Range<ushort>(0, 20),
                Strategy.Range<ushort>(0, 5),
                Strategy.Range<ushort>(0, 500)),
            (TestAppContext cx, (IReadOnlyList<ushort> Heights, ushort Viewport, ushort Gap, ushort Padding, ushort Offset) input) =>
            {
                var heights = input.Heights.Select(h => (float)h).ToArray();
                float gap = input.Gap, padding = input.Padding;
                float height = input.Viewport;
                var origin = new Point<Pixels>(0, 0);
                var handle = new ScrollHandle();
                var window = cx.OpenWindow((_, app) => app.New(() => new ColumnView(() =>
                    Div().Relative().Size(Px(400)).Child(
                        Div().Absolute().Left(origin.X).Top(origin.Y).W(Px(100)).H(Px(height)).Child(
                            Div().WithId("rows").SizeFull().Flex().FlexCol().Gap(Px(gap)).Py(Px(padding))
                                .OverflowYScroll().TrackScroll(handle)
                                .Children(heights.Select(h => (IIntoElement)Div().FlexNone().H(Px(h)).WFull())))))));
                float content = heights.Sum() + gap * (heights.Length - 1) + padding * 2;
                float distance = input.Offset;
                handle.SetOffset(new Point<Pixels>(0, -distance));
                foreach (float viewport in new[] { input.Viewport, input.Viewport * 2f, input.Viewport })
                {
                    height = viewport;
                    window.Refresh();
                    float max = MathF.Max(content - viewport, 0);
                    distance = MathF.Min(distance, max);
                    Assert.Equal(max, handle.MaxOffset.Height.Value, 3);
                    Assert.Equal(-distance, handle.Offset.Y.Value, 3);
                    origin = new Point<Pixels>(7, 31);
                }
            },
            new PropertyTestConfig { Cases = 64 });
    }

    private sealed class ColumnView(Func<IIntoElement> render) : IRender<ColumnView>
    {
        public IIntoElement Render(Window window, Context<ColumnView> cx) => render();
    }
}
