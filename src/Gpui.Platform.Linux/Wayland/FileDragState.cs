namespace Gpui.Platform.Linux.Wayland;

/// <summary>
/// An incoming file drag over one of our windows (Rust's <c>DragState</c>): where the pointer is, and, once the file list
/// was read, the offer, the window and the paths. Each <c>wl_data_device.enter</c> starts a background read of the file
/// list; the read's generation tells a completion apart from one superseded by a newer enter, a leave or a drop.
/// The pointer position is kept up to date while the list is read, so <see cref="FileDropPhase.Entered"/> and the
/// drop report where the pointer is, not where it entered.
/// </summary>
/// <typeparam name="TWindow">The window type (a <see cref="WaylandWindow"/>; tests use stand-ins).</typeparam>
internal sealed class FileDragState<TWindow> where TWindow : class
{
    private ulong _generation;

    /// <summary>The offer of the drag, once its file list was read; 0 otherwise.</summary>
    public nint Offer { get; private set; }

    /// <summary>The window the drag is over, once its file list was read.</summary>
    public TWindow? Window { get; private set; }

    /// <summary>The latest pointer position over the drag's surface.</summary>
    public Point<Pixels> Position { get; private set; }

    public IReadOnlyList<string> Paths { get; private set; } = [];

    /// <summary>A new drag entered at <paramref name="position"/>: supersedes any earlier read and returns the new one's generation.</summary>
    public ulong BeginUriRead(Point<Pixels> position)
    {
        Position = position;
        return ++_generation;
    }

    /// <summary>Supersedes the read in flight, if any (a leave, a drop, or the window going away).</summary>
    public void InvalidateUriRead() => _generation++;

    public bool IsUriReadCurrent(ulong generation) => generation == _generation;

    /// <summary>
    /// <c>wl_data_device.motion</c>: remembers the position even while the file list is still loading, and returns the
    /// <see cref="FileDropPhase.Pending"/> event once a window holds the drag.
    /// </summary>
    public (TWindow Window, FileDropEvent Event)? HandleMotion(Point<Pixels> position)
    {
        Position = position;
        return Window is { } window ? (window, new FileDropEvent(position, Paths, FileDropPhase.Pending)) : null;
    }

    /// <summary>The current read's file list arrived: the drag now belongs to <paramref name="window"/>.</summary>
    public FileDropEvent CompleteUriRead(nint offer, TWindow window, IReadOnlyList<string> paths)
    {
        Offer = offer;
        Window = window;
        Paths = paths;
        return new FileDropEvent(Position, paths, FileDropPhase.Entered);
    }

    /// <summary>
    /// Ends the drag with <paramref name="phase"/> (<see cref="FileDropPhase.Exited"/> on leave,
    /// <see cref="FileDropPhase.Submit"/> on drop): supersedes the read in flight, and returns the offer to finish and the
    /// event to report if a window held the drag.
    /// </summary>
    public (TWindow Window, nint Offer, FileDropEvent Event)? End(FileDropPhase phase)
    {
        InvalidateUriRead();
        if (Window is not { } window || Offer == 0)
        {
            return null;
        }
        var ended = (window, Offer, new FileDropEvent(Position, Paths, phase));
        Reset();
        return ended;
    }

    /// <summary>Forgets the drag's offer, window and paths (the caller destroys the offer).</summary>
    public void Reset()
    {
        Offer = 0;
        Window = null;
        Paths = [];
    }
}
