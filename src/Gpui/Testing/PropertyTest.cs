using System.Collections;
using System.Globalization;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using Gpui.Scheduler;

namespace Gpui.Testing;

/// <summary>
/// A generator of test inputs with shrinking, the port of the subset of proptest's <c>Strategy</c> that GPUI's
/// <c>#[gpui::property_test]</c> tests use. <see cref="NewTree"/> draws a value and returns the tree of its
/// simpler variants that the runner walks after a failure.
/// </summary>
public abstract class Strategy<T>
{
    public abstract ValueTree<T> NewTree(Random rng);

    /// <summary>Maps generated values, keeping their shrinking (proptest's <c>prop_map</c>).</summary>
    public Strategy<TResult> Map<TResult>(Func<T, TResult> map) => new MapStrategy<T, TResult>(this, map);

    /// <summary>Generates without shrinking (proptest's <c>no_shrink</c>).</summary>
    public Strategy<T> NoShrink() => new NoShrinkStrategy<T>(this);
}

/// <summary>
/// A generated value and the search over its simplifications (proptest's <c>ValueTree</c>): <see cref="Simplify"/>
/// moves to a simpler value, <see cref="Complicate"/> backs off towards the last failing one after a simpler
/// value passed. Both return false when there is nothing left to try.
/// </summary>
public abstract class ValueTree<T>
{
    public abstract T Current { get; }

    public abstract bool Simplify();

    public abstract bool Complicate();
}

/// <summary>An index into a collection whose size isn't known when it is generated (proptest's <c>sample::Index</c>).</summary>
public readonly record struct SampleIndex(ulong Raw)
{
    /// <summary>The index scaled to <paramref name="size"/> (must be positive).</summary>
    public int Index(int size)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(size);
        return (int)((UInt128)Raw * (ulong)size >> 64);
    }

    public override string ToString() => $"Index({Raw})";
}

/// <summary>Strategies (proptest's <c>any</c>, ranges, <c>Just</c>, <c>sample::select</c>, <c>collection::vec</c>, tuples).</summary>
public static class Strategy
{
    /// <summary>Integers in <c>[start, end)</c>, shrinking towards zero (or the bound nearest zero).</summary>
    public static Strategy<T> Range<T>(T start, T end) where T : IBinaryInteger<T>
    {
        if (start >= end)
        {
            throw new ArgumentException($"Empty range {start}..{end}.");
        }
        return new IntegerStrategy<T>(long.CreateChecked(start), long.CreateChecked(end) - 1);
    }

    /// <summary>Integers in <c>[start, end]</c>.</summary>
    public static Strategy<T> RangeInclusive<T>(T start, T end) where T : IBinaryInteger<T>
    {
        if (start > end)
        {
            throw new ArgumentException($"Empty range {start}..={end}.");
        }
        return new IntegerStrategy<T>(long.CreateChecked(start), long.CreateChecked(end));
    }

    /// <summary>Any <see cref="bool"/>, shrinking to false.</summary>
    public static Strategy<bool> Bool { get; } = new IntegerStrategy<int>(0, 1).Map(v => v != 0);

    /// <summary>Any <see cref="ulong"/>, shrinking towards zero.</summary>
    public static Strategy<ulong> UInt64 { get; } = new UInt64Strategy();

    /// <summary>A <see cref="SampleIndex"/>, shrinking towards the first element.</summary>
    public static Strategy<SampleIndex> Index { get; } = new UInt64Strategy().Map(raw => new SampleIndex(raw));

    /// <summary>Always <paramref name="value"/> (proptest's <c>Just</c>).</summary>
    public static Strategy<T> Just<T>(T value) => new JustStrategy<T>(value);

    /// <summary>One of <paramref name="values"/>, shrinking towards the first (proptest's <c>sample::select</c>).</summary>
    public static Strategy<T> Select<T>(params T[] values)
    {
        if (values.Length == 0)
        {
            throw new ArgumentException("Nothing to select from.", nameof(values));
        }
        T[] copy = [.. values];
        return Range(0, copy.Length).Map(i => copy[i]);
    }

    /// <summary>
    /// Lists of <paramref name="element"/> with a length in <c>[minLength, maxLength)</c> (proptest's
    /// <c>collection::vec</c>), shrinking by removing elements, then by shrinking each element.
    /// </summary>
    public static Strategy<IReadOnlyList<T>> Vec<T>(Strategy<T> element, int minLength, int maxLength)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(minLength);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(maxLength, minLength);
        return new VecStrategy<T>(element, minLength, maxLength);
    }

    public static Strategy<(T1, T2)> Tuple<T1, T2>(Strategy<T1> a, Strategy<T2> b) =>
        new TupleStrategy([Erase(a), Erase(b)]).Map(v => ((T1)v[0]!, (T2)v[1]!));

    public static Strategy<(T1, T2, T3)> Tuple<T1, T2, T3>(Strategy<T1> a, Strategy<T2> b, Strategy<T3> c) =>
        new TupleStrategy([Erase(a), Erase(b), Erase(c)]).Map(v => ((T1)v[0]!, (T2)v[1]!, (T3)v[2]!));

    public static Strategy<(T1, T2, T3, T4)> Tuple<T1, T2, T3, T4>(Strategy<T1> a, Strategy<T2> b, Strategy<T3> c, Strategy<T4> d) =>
        new TupleStrategy([Erase(a), Erase(b), Erase(c), Erase(d)]).Map(v => ((T1)v[0]!, (T2)v[1]!, (T3)v[2]!, (T4)v[3]!));

    public static Strategy<(T1, T2, T3, T4, T5)> Tuple<T1, T2, T3, T4, T5>(Strategy<T1> a, Strategy<T2> b, Strategy<T3> c, Strategy<T4> d, Strategy<T5> e) =>
        new TupleStrategy([Erase(a), Erase(b), Erase(c), Erase(d), Erase(e)]).Map(v => ((T1)v[0]!, (T2)v[1]!, (T3)v[2]!, (T4)v[3]!, (T5)v[4]!));

    private static Strategy<object?> Erase<T>(Strategy<T> strategy) => strategy.Map(v => (object?)v);

    /// <summary>
    /// The scheduler seed strategy injected into every property test (gpui's <c>seed_strategy</c>): <c>SEED</c> if
    /// set, else any <see cref="ulong"/>, without shrinking (all scheduler seeds are equally simple).
    /// </summary>
    public static Strategy<ulong> SchedulerSeed() =>
        Environment.GetEnvironmentVariable("SEED") is { } seed
            ? Just(ulong.Parse(seed, NumberStyles.Integer, CultureInfo.InvariantCulture))
            : UInt64.NoShrink();
}

/// <summary>Configuration of a property test (proptest's <c>Config</c>).</summary>
public sealed record PropertyTestConfig
{
    /// <summary>Number of passing cases required (proptest's default: 256).</summary>
    public int Cases { get; init; } = 256;

    /// <summary>Upper bound on test runs spent shrinking a failure (proptest's <c>max_shrink_iters</c>).</summary>
    public int MaxShrinkIterations { get; init; } = 1024;
}

/// <summary>Thrown when a property test fails: carries the minimal failing input found by shrinking.</summary>
public sealed class PropertyTestFailedException(string message, string minimalInput, ulong schedulerSeed, Exception failure)
    : Exception(message, failure)
{
    public string MinimalInput { get; } = minimalInput;

    public ulong SchedulerSeed { get; } = schedulerSeed;
}

/// <summary>The proptest runner behind <see cref="GpuiTest.Property{T}(Strategy{T}, Action{TestAppContext, T}, PropertyTestConfig?, string)"/>.</summary>
public static class PropertyTestRunner
{
    /// <summary>
    /// Runs <paramref name="test"/> for <see cref="PropertyTestConfig.Cases"/> generated inputs; on a failure, shrinks
    /// the input (proptest's <c>TestRunner::run</c> + <c>shrink</c>) and throws a <see cref="PropertyTestFailedException"/>
    /// naming the minimal failing input. Case generation is seeded from <c>SEED</c> (default 0), as gpui's
    /// <c>apply_seed_to_proptest_config</c> does, so runs are reproducible.
    /// </summary>
    public static void Run<T>(Strategy<T> strategy, Action<T> test, PropertyTestConfig? config = null)
    {
        config ??= new PropertyTestConfig();
        ulong rngSeed = Environment.GetEnvironmentVariable("SEED") is { } seed
            ? ulong.Parse(seed, NumberStyles.Integer, CultureInfo.InvariantCulture)
            : 0;
        Random rng = GpuiTest.SeededRandom(rngSeed);
        for (int i = 0; i < config.Cases; i++)
        {
            ValueTree<T> tree = strategy.NewTree(rng);
            if (Check(test, tree.Current) is not { } failure)
            {
                continue;
            }
            T minimal = tree.Current;
            int iterations = 0;
            if (tree.Simplify())
            {
                while (iterations++ < config.MaxShrinkIterations)
                {
                    if (Check(test, tree.Current) is { } simplerFailure)
                    {
                        failure = simplerFailure;
                        minimal = tree.Current;
                        if (!tree.Simplify())
                        {
                            break;
                        }
                    }
                    else if (!tree.Complicate())
                    {
                        break;
                    }
                }
            }
            string input = Format(minimal);
            throw new PropertyTestFailedException(
                $"Property test failed after {i + 1} cases: {failure.Message}\nminimal failing input: {input}",
                input,
                minimal is ITuple { Length: > 0 } tuple && tuple[0] is ulong s ? s : 0,
                failure);
        }
    }

    private static Exception? Check<T>(Action<T> test, T value)
    {
        try
        {
            test(value);
            return null;
        }
        catch (Exception error)
        {
            return error;
        }
    }

    /// <summary>Formats an input for failure reports (lists and tuples element by element).</summary>
    public static string Format(object? value) => value switch
    {
        null => "null",
        string s => $"\"{s}\"",
        ITuple tuple => "(" + string.Join(", ", Enumerable.Range(0, tuple.Length).Select(i => Format(tuple[i]))) + ")",
        IEnumerable list => "[" + string.Join(", ", list.Cast<object?>().Select(Format)) + "]",
        IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture),
        _ => value.ToString() ?? "",
    };
}

public static partial class GpuiTest
{
    /// <summary>
    /// A property test (Rust's <c>#[gpui::property_test]</c>): for each generated input, a fresh
    /// <see cref="TestDispatcher"/> seeded from the injected scheduler seed (<see cref="Strategy.SchedulerSeed"/>),
    /// a <see cref="TestAppContext"/> and the usual teardown and <see cref="TestDispatcher.EndTest"/>; failures shrink
    /// the input (not the scheduler seed) and report the minimal one. Use <c>SEED=n</c> to pin both the case
    /// generator and the scheduler seed.
    /// </summary>
    public static void Property<T>(Strategy<T> strategy, Action<TestAppContext, T> test, PropertyTestConfig? config = null, [CallerMemberName] string name = "") =>
        PropertyTestRunner.Run(Strategy.Tuple(Strategy.SchedulerSeed(), strategy), input =>
            RunOnce(input.Item1, dispatcher => WithContexts(dispatcher, name, 1, false, cxs =>
            {
                test(cxs[0], input.Item2);
                return null;
            })), config);

    /// <inheritdoc cref="Property{T}(Strategy{T}, Action{TestAppContext, T}, PropertyTestConfig?, string)"/>
    public static void Property<T>(Strategy<T> strategy, Func<TestAppContext, T, Task> test, PropertyTestConfig? config = null, [CallerMemberName] string name = "") =>
        PropertyTestRunner.Run(Strategy.Tuple(Strategy.SchedulerSeed(), strategy), input =>
            RunOnce(input.Item1, dispatcher => WithContexts(dispatcher, name, 1, true, cxs => test(cxs[0], input.Item2))), config);

    /// <summary>A property test with two apps on one dispatcher (collaboration tests).</summary>
    public static void Property<T>(Strategy<T> strategy, Action<TestAppContext, TestAppContext, T> test, PropertyTestConfig? config = null, [CallerMemberName] string name = "") =>
        PropertyTestRunner.Run(Strategy.Tuple(Strategy.SchedulerSeed(), strategy), input =>
            RunOnce(input.Item1, dispatcher => WithContexts(dispatcher, name, 2, false, cxs =>
            {
                test(cxs[0], cxs[1], input.Item2);
                return null;
            })), config);

    /// <summary>A property test with only contexts (no generated input besides the scheduler seed).</summary>
    public static void Property(Action<TestAppContext> test, PropertyTestConfig? config = null, [CallerMemberName] string name = "") =>
        Property(Strategy.Just(0), (TestAppContext cx, int _) => test(cx), config, name);

    /// <inheritdoc cref="Property(Action{TestAppContext}, PropertyTestConfig?, string)"/>
    public static void Property(Func<TestAppContext, Task> test, PropertyTestConfig? config = null, [CallerMemberName] string name = "") =>
        Property(Strategy.Just(0), (TestAppContext cx, int _) => test(cx), config, name);

    /// <summary>Runs one seeded test with its end-of-test checks (Rust's <c>run_test_once</c>).</summary>
    public static void RunOnce(ulong seed, Action<TestDispatcher> test)
    {
        var runtime = new TestRuntime(seed);
        try
        {
            test(runtime.Scheduler);
            runtime.Finish();
        }
        catch (Exception error)
        {
            error.Data["SEED"] = seed;
            ExceptionDispatchInfo.Capture(error).Throw();
        }
        finally
        {
            runtime.Dispose();
        }
    }
}

internal sealed class IntegerStrategy<T>(long min, long max) : Strategy<T> where T : IBinaryInteger<T>
{
    public override ValueTree<T> NewTree(Random rng)
    {
        long value = max == long.MaxValue ? rng.NextInt64(min, max) : rng.NextInt64(min, max + 1);
        long target = Math.Clamp(0, min, max);
        return new BinarySearchTree<T>(target, value);
    }
}

internal sealed class UInt64Strategy : Strategy<ulong>
{
    public override ValueTree<ulong> NewTree(Random rng) => new UInt64Tree((ulong)rng.NextInt64() ^ ((ulong)rng.NextInt64() << 1));
}

/// <summary>Proptest's integer <c>BinarySearch</c>: bisects between the shrink target and the failing value.</summary>
internal sealed class BinarySearchTree<T>(long target, long value) : ValueTree<T> where T : IBinaryInteger<T>
{
    // Work on the distance from the target, so values below and above it shrink alike.
    private readonly int _sign = value >= target ? 1 : -1;
    private long _lo;
    private long _curr = Math.Abs(value - target);
    private long _hi = Math.Abs(value - target);

    public override T Current => T.CreateChecked(target + _sign * _curr);

    public override bool Simplify()
    {
        if (_hi <= _lo)
        {
            return false;
        }
        _hi = _curr;
        return Reposition();
    }

    public override bool Complicate()
    {
        if (_hi <= _lo)
        {
            return false;
        }
        _lo = _curr + 1;
        return Reposition();
    }

    private bool Reposition()
    {
        long mid = _lo + (_hi - _lo) / 2;
        if (mid == _curr)
        {
            return false;
        }
        _curr = mid;
        return true;
    }
}

internal sealed class UInt64Tree(ulong value) : ValueTree<ulong>
{
    private ulong _lo;
    private ulong _curr = value;
    private ulong _hi = value;

    public override ulong Current => _curr;

    public override bool Simplify()
    {
        if (_hi <= _lo)
        {
            return false;
        }
        _hi = _curr;
        return Reposition();
    }

    public override bool Complicate()
    {
        if (_hi <= _lo)
        {
            return false;
        }
        _lo = _curr + 1;
        return Reposition();
    }

    private bool Reposition()
    {
        ulong mid = _lo + (_hi - _lo) / 2;
        if (mid == _curr)
        {
            return false;
        }
        _curr = mid;
        return true;
    }
}

internal sealed class JustStrategy<T>(T value) : Strategy<T>
{
    public override ValueTree<T> NewTree(Random rng) => new FixedTree<T>(value);
}

internal sealed class FixedTree<T>(T value) : ValueTree<T>
{
    public override T Current => value;

    public override bool Simplify() => false;

    public override bool Complicate() => false;
}

internal sealed class NoShrinkStrategy<T>(Strategy<T> inner) : Strategy<T>
{
    public override ValueTree<T> NewTree(Random rng) => new FixedTree<T>(inner.NewTree(rng).Current);
}

internal sealed class MapStrategy<T, TResult>(Strategy<T> inner, Func<T, TResult> map) : Strategy<TResult>
{
    public override ValueTree<TResult> NewTree(Random rng) => new MapTree(inner.NewTree(rng), map);

    private sealed class MapTree(ValueTree<T> inner, Func<T, TResult> map) : ValueTree<TResult>
    {
        public override TResult Current => map(inner.Current);

        public override bool Simplify() => inner.Simplify();

        public override bool Complicate() => inner.Complicate();
    }
}

/// <summary>Proptest's <c>TupleValueTree</c>: shrinks the first component as far as it goes, then the next.</summary>
internal sealed class TupleStrategy(Strategy<object?>[] parts) : Strategy<object?[]>
{
    public override ValueTree<object?[]> NewTree(Random rng) => new TupleTree([.. parts.Select(p => p.NewTree(rng))]);

    private sealed class TupleTree(ValueTree<object?>[] trees) : ValueTree<object?[]>
    {
        private int _shrinker;
        private int? _previous;

        public override object?[] Current => [.. trees.Select(t => t.Current)];

        public override bool Simplify()
        {
            while (_shrinker < trees.Length)
            {
                if (trees[_shrinker].Simplify())
                {
                    _previous = _shrinker;
                    return true;
                }
                _shrinker++;
            }
            return false;
        }

        public override bool Complicate()
        {
            if (_previous is { } index)
            {
                if (trees[index].Complicate())
                {
                    return true;
                }
                _previous = null;
            }
            return false;
        }
    }
}

/// <summary>Proptest's <c>VecValueTree</c>: removes elements one at a time, then shrinks the remaining elements.</summary>
internal sealed class VecStrategy<T>(Strategy<T> element, int minLength, int maxLength) : Strategy<IReadOnlyList<T>>
{
    public override ValueTree<IReadOnlyList<T>> NewTree(Random rng)
    {
        int length = rng.Next(minLength, maxLength);
        var elements = new ValueTree<T>[length];
        for (int i = 0; i < length; i++)
        {
            elements[i] = element.NewTree(rng);
        }
        return new VecTree(elements, minLength);
    }

    private sealed class VecTree(ValueTree<T>[] elements, int minLength) : ValueTree<IReadOnlyList<T>>
    {
        private readonly bool[] _included = [.. elements.Select(_ => true)];
        private int _shrinkIndex;
        private bool _shrinkingElements;
        private (bool Deleted, int Index)? _previous;

        public override IReadOnlyList<T> Current
        {
            get
            {
                var current = new List<T>(elements.Length);
                for (int i = 0; i < elements.Length; i++)
                {
                    if (_included[i])
                    {
                        current.Add(elements[i].Current);
                    }
                }
                return current;
            }
        }

        public override bool Simplify()
        {
            if (!_shrinkingElements)
            {
                int count = _included.Count(x => x);
                while (_shrinkIndex < elements.Length)
                {
                    int index = _shrinkIndex++;
                    if (_included[index] && count > minLength)
                    {
                        _included[index] = false;
                        _previous = (true, index);
                        return true;
                    }
                }
                _shrinkingElements = true;
                _shrinkIndex = 0;
            }
            while (_shrinkIndex < elements.Length)
            {
                if (_included[_shrinkIndex] && elements[_shrinkIndex].Simplify())
                {
                    _previous = (false, _shrinkIndex);
                    return true;
                }
                _shrinkIndex++;
            }
            return false;
        }

        public override bool Complicate()
        {
            switch (_previous)
            {
                case (true, int index):
                    // The element was needed for the failure: put it back.
                    _included[index] = true;
                    _previous = null;
                    return true;
                case (false, int index):
                    if (elements[index].Complicate())
                    {
                        return true;
                    }
                    _previous = null;
                    return false;
                default:
                    return false;
            }
        }
    }
}
