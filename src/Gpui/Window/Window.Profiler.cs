namespace Gpui;

/// <summary>
/// Frame profiling (GPUI's <c>profiler</c> feature hooks in <c>window.rs</c>, <c>view.rs</c> and <c>window/dispatch.rs</c>):
/// each draw records its phases, the first invalidation and how many were coalesced; each present, input dispatch,
/// action handler and view phase is reported to the window's <see cref="Profiler"/>.
/// </summary>
public sealed partial class Window
{
    private WindowProfiler? _profiler;
    private TimeSpan? _dirtyAt;
    private ulong _invalidations;

    /// <summary>This window's profiler (GPUI's <c>window_profiler</c>), timing with the app's dispatcher clock.</summary>
    public WindowProfiler Profiler => _profiler ??= new WindowProfiler(Id, () => _app.PlatformCore.Dispatcher.Now);

    /// <summary>Counts an invalidation towards the next frame, remembering when the first one happened (GPUI's <c>DirtyTracker</c>).</summary>
    private void NoteInvalidation()
    {
        _invalidations++;
        _dirtyAt ??= Profiler.Now;
    }

    /// <summary>The first invalidation since the last draw and how many there were; resets both.</summary>
    private (TimeSpan? DirtyAt, ulong Invalidations) TakeInvalidations()
    {
        (TimeSpan? dirtyAt, ulong count) = (_dirtyAt, _invalidations);
        _dirtyAt = null;
        _invalidations = 0;
        return (dirtyAt, count);
    }
}
