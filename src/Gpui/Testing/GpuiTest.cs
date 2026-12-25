using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using Gpui.Scheduler;

namespace Gpui.Testing;

/// <summary>
/// Runs a test the way Rust's <c>#[gpui::test]</c> macro does: once per seed on a fresh
/// <see cref="TestDispatcher"/>, with one <see cref="TestAppContext"/> per context parameter (all sharing the
/// dispatcher, so their tasks interleave), an optional seeded <see cref="Random"/> (Rust's <c>StdRng</c>),
/// async bodies driven to completion on the foreground executor, and the macro's teardown (run until parked,
/// forbid parking, quit, run until parked, drop pending tasks).
/// </summary>
/// <remarks>
/// <para>Seeds: <c>0..iterations</c> followed by <paramref name="seeds"/> ("explicit seeds"); the <c>ITERATIONS</c>
/// environment variable overrides the iteration count and <c>SEED</c> starts the range at that seed instead
/// (dropping explicit seeds), so a failing seed reported by a multi-run test is rerun with <c>SEED=n ITERATIONS=1</c>.</para>
/// <para>Lambdas with two parameters need explicit parameter types to pick an overload, e.g.
/// <c>GpuiTest.Run((TestAppContext cx, Random rng) =&gt; ...)</c>.</para>
/// </remarks>
public static partial class GpuiTest
{
    public static void Run(Action<TestAppContext> test, int iterations = 1, ulong[]? seeds = null, int maxRetries = 0, [CallerMemberName] string name = "") =>
        RunTest(iterations, seeds ?? [], maxRetries, (dispatcher, _) => WithContexts(dispatcher, name, 1, false, cxs =>
        {
            test(cxs[0]);
            return null;
        }));

    public static void Run(Func<TestAppContext, Task> test, int iterations = 1, ulong[]? seeds = null, int maxRetries = 0, [CallerMemberName] string name = "") =>
        RunTest(iterations, seeds ?? [], maxRetries, (dispatcher, _) => WithContexts(dispatcher, name, 1, true, cxs => test(cxs[0])));

    public static void Run(Action<TestAppContext, Random> test, int iterations = 1, ulong[]? seeds = null, int maxRetries = 0, [CallerMemberName] string name = "") =>
        RunTest(iterations, seeds ?? [], maxRetries, (dispatcher, seed) => WithContexts(dispatcher, name, 1, false, cxs =>
        {
            test(cxs[0], SeededRandom(seed));
            return null;
        }));

    public static void Run(Func<TestAppContext, Random, Task> test, int iterations = 1, ulong[]? seeds = null, int maxRetries = 0, [CallerMemberName] string name = "") =>
        RunTest(iterations, seeds ?? [], maxRetries, (dispatcher, seed) => WithContexts(dispatcher, name, 1, true, cxs => test(cxs[0], SeededRandom(seed))));

    public static void Run(Action<TestAppContext, TestAppContext> test, int iterations = 1, ulong[]? seeds = null, int maxRetries = 0, [CallerMemberName] string name = "") =>
        RunTest(iterations, seeds ?? [], maxRetries, (dispatcher, _) => WithContexts(dispatcher, name, 2, false, cxs =>
        {
            test(cxs[0], cxs[1]);
            return null;
        }));

    public static void Run(Func<TestAppContext, TestAppContext, Task> test, int iterations = 1, ulong[]? seeds = null, int maxRetries = 0, [CallerMemberName] string name = "") =>
        RunTest(iterations, seeds ?? [], maxRetries, (dispatcher, _) => WithContexts(dispatcher, name, 2, true, cxs => test(cxs[0], cxs[1])));

    public static void Run(Action<TestAppContext, TestAppContext, Random> test, int iterations = 1, ulong[]? seeds = null, int maxRetries = 0, [CallerMemberName] string name = "") =>
        RunTest(iterations, seeds ?? [], maxRetries, (dispatcher, seed) => WithContexts(dispatcher, name, 2, false, cxs =>
        {
            test(cxs[0], cxs[1], SeededRandom(seed));
            return null;
        }));

    public static void Run(Func<TestAppContext, TestAppContext, Random, Task> test, int iterations = 1, ulong[]? seeds = null, int maxRetries = 0, [CallerMemberName] string name = "") =>
        RunTest(iterations, seeds ?? [], maxRetries, (dispatcher, seed) => WithContexts(dispatcher, name, 2, true, cxs => test(cxs[0], cxs[1], SeededRandom(seed))));

    /// <summary>
    /// Runs <paramref name="test"/> once per seed with a fresh dispatcher, retrying a failing seed up to
    /// <paramref name="maxRetries"/> times; on failure of a multi-seed run it reports the seed to rerun with
    /// (Rust's <c>run_test</c>).
    /// </summary>
    public static void RunTest(int iterations, ulong[] seeds, int maxRetries, Action<TestDispatcher, ulong> test, Action? onFailure = null)
    {
        (IReadOnlyList<ulong> all, bool isMultipleRuns) = CalculateSeeds((ulong)iterations, seeds);
        foreach (ulong seed in all)
        {
            for (int attempt = 0; ; attempt++)
            {
                if (isMultipleRuns)
                {
                    Console.Error.WriteLine($"seed = {seed}");
                }
                try
                {
                    // The runtime owns the scheduler: Finish reports work queued from other threads (Rust's
                    // `finish`), and disposing it, even when the test throws, cancels what is still pending on this
                    // thread (upstream d36fde6).
                    using var runtime = new TestRuntime(seed);
                    test(runtime.Scheduler, seed);
                    runtime.Finish();
                    break;
                }
                catch (Exception error) when (attempt < maxRetries)
                {
                    Console.WriteLine($"attempt {attempt} failed, retrying: {error.Message}");
                }
                catch (Exception error)
                {
                    if (isMultipleRuns)
                    {
                        Console.Error.WriteLine($"failing seed: {seed}");
                        Console.Error.WriteLine($"You can rerun from this seed by setting the environmental variable SEED to {seed}");
                    }
                    error.Data["SEED"] = seed;
                    onFailure?.Invoke();
                    ExceptionDispatchInfo.Capture(error).Throw();
                }
            }
        }
    }

    /// <summary>The seeds a test runs with and whether there is more than one (Rust's <c>calculate_seeds</c>), honoring <c>ITERATIONS</c> and <c>SEED</c>.</summary>
    public static (IReadOnlyList<ulong> Seeds, bool IsMultipleRuns) CalculateSeeds(ulong iterations, ulong[] explicitSeeds)
    {
        if (Environment.GetEnvironmentVariable("ITERATIONS") is { } iterationsVar)
        {
            iterations = ulong.Parse(iterationsVar, NumberStyles.Integer, CultureInfo.InvariantCulture);
        }
        ulong? envSeed = Environment.GetEnvironmentVariable("SEED") is { } seedVar
            ? ulong.Parse(seedVar, NumberStyles.Integer, CultureInfo.InvariantCulture)
            : null;
        List<ulong> seeds = Seeds(iterations, explicitSeeds, envSeed);
        return (seeds, seeds.Count > 1);
    }

    /// <summary>Rust's <c>seeds</c>: <c>SEED..SEED+iterations</c> if set, else the explicit seeds alone for one iteration, else <c>0..iterations</c> then the explicit seeds.</summary>
    internal static List<ulong> Seeds(ulong iterations, ulong[] explicitSeeds, ulong? envSeed)
    {
        (ulong start, ulong end, ulong[] extra) = envSeed switch
        {
            { } seed => (seed, seed + iterations, []),
            null when iterations == 1 && explicitSeeds.Length > 0 => (0UL, 0UL, explicitSeeds),
            null => (0UL, iterations, explicitSeeds),
        };
        var seeds = new List<ulong>();
        for (ulong seed = start; seed < end; seed++)
        {
            seeds.Add(seed);
        }
        seeds.AddRange(extra);
        return seeds;
    }

    /// <summary>A <see cref="Random"/> seeded deterministically from a test seed (Rust's <c>StdRng::seed_from_u64</c>).</summary>
    public static Random SeededRandom(ulong seed)
    {
        // SplitMix64, so neighbouring seeds give unrelated streams and differ from the dispatcher's own RNG.
        ulong z = seed + 0x9E3779B97F4A7C15UL;
        z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
        z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
        z ^= z >> 31;
        return new Random(unchecked((int)z ^ (int)(z >> 32)));
    }

    private static void WithContexts(TestDispatcher dispatcher, string name, int count, bool isAsync, Func<TestAppContext[], Task?> body)
    {
        var contexts = new TestAppContext[count];
        for (int i = 0; i < count; i++)
        {
            contexts[i] = TestAppContext.ForTest(dispatcher, name);
        }
        // A sync body runs directly. An async body runs on the first app's foreground executor and is
        // driven to completion there (Rust's `block_test`): awaits resume on the test thread, in dispatcher order.
        if (isAsync)
        {
            dispatcher.RunUntil(contexts[0].ForegroundExecutor.Spawn(() => body(contexts)!));
        }
        else
        {
            body(contexts);
        }
        foreach (TestAppContext cx in contexts)
        {
            cx.RunUntilParked();
            cx.Executor.ForbidParking();
            cx.Quit();
            cx.RunUntilParked();
        }
        // Pending tasks are cancelled when RunTest's TestRuntime is disposed.
    }
}
