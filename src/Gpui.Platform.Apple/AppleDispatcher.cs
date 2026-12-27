using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Gpui.Scheduler;

namespace Gpui.Platform.Apple;

/// <summary>
/// The dispatcher for platforms whose main run loop belongs to the OS (Rust's <c>AppleDispatcher</c>): UIKit's
/// <c>UIApplicationMain</c> never returns, so GPUI can't drain its main-thread queue from a loop of its own, as the
/// macOS backend does. Work queued for the main thread schedules one drain on GCD's main queue; a drain runs for at
/// most <see cref="DrainBudget"/> and schedules another if work is left, so input and frames interleave with it.
/// Background work and timers are <see cref="MainThreadDispatcher"/>'s. Construct it on the main thread.
/// </summary>
public sealed partial class AppleDispatcher : MainThreadDispatcher
{
    /// <summary>How long one drain of the main-thread queue may run before yielding to the run loop.</summary>
    public static readonly TimeSpan DrainBudget = TimeSpan.FromMilliseconds(8);

    private readonly Action<Action> _postToMainQueue;
    private readonly TimeSpan _budget;
    private readonly Action _drain;
    private int _drainScheduled;

    /// <summary>Drains on GCD's main queue.</summary>
    [SupportedOSPlatform("macos")]
    [SupportedOSPlatform("ios")]
    public AppleDispatcher()
        : this(Gcd.PostToMainQueue, DrainBudget)
    {
    }

    /// <summary>
    /// For tests: drains wherever <paramref name="postToMainQueue"/> runs the action it is given, each drain running
    /// for at most <paramref name="budget"/> (a zero budget runs one item per drain).
    /// </summary>
    public AppleDispatcher(Action<Action> postToMainQueue, TimeSpan budget)
    {
        _postToMainQueue = postToMainQueue;
        _budget = budget;
        _drain = Drain;
        Wake += ScheduleDrain;
    }

    private void ScheduleDrain()
    {
        // One drain at a time: later wakes before it runs are covered by it.
        if (Interlocked.Exchange(ref _drainScheduled, 1) == 0)
        {
            _postToMainQueue(_drain);
        }
    }

    private void Drain()
    {
        Volatile.Write(ref _drainScheduled, 0);
        DrainMainThreadQueue(_budget);
        if (HasMainThreadWork)
        {
            ScheduleDrain();
        }
    }

    [SupportedOSPlatform("macos")]
    [SupportedOSPlatform("ios")]
    private static unsafe partial class Gcd
    {
        private const string LibSystem = "/usr/lib/libSystem.B.dylib";

        [LibraryImport(LibSystem)] private static partial void dispatch_async_f(nint queue, nint context, delegate* unmanaged<nint, void> work);

        /// <summary><c>dispatch_get_main_queue()</c> is a macro for <c>&amp;_dispatch_main_q</c>.</summary>
        private static readonly nint s_mainQueue = NativeLibrary.GetExport(NativeLibrary.Load(LibSystem), "_dispatch_main_q");

        public static void PostToMainQueue(Action action)
        {
            // SAFETY: the handle keeps the action alive until Run frees it; GCD calls Run exactly once.
            nint context = GCHandle.ToIntPtr(GCHandle.Alloc(action));
            dispatch_async_f(s_mainQueue, context, &Run);
        }

        [UnmanagedCallersOnly]
        private static void Run(nint context)
        {
            GCHandle handle = GCHandle.FromIntPtr(context);
            var action = (Action)handle.Target!;
            handle.Free();
            action();
        }
    }
}
