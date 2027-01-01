namespace Gpui;

/// <summary>Port-only: the focused text input's bounds as registered with <see cref="Window.HandleInput"/>.</summary>
internal interface IFocusedInputElementBounds
{
    Bounds<Pixels> ElementBounds { get; }
}

// Port-only, opt-in (Window.KeepFocusedInputVisible): scrolls the focused text input out from under the soft keyboard, as
// Chrome on Android does. Rust GPUI only redraws when the insets or the visual viewport change (window.rs's
// on_insets_changed/on_visual_viewport_changed) and leaves the rest to apps.
//
// While a keyboard covers part of the window (an IME inset, or a visual viewport smaller than the content), scrollable
// divs, uniform lists and lists record themselves during paint as a tree of scroll containers, with the paint transform
// they were painted under, and HandleInput records which one the focused input is in (and its own transform). After a frame, when the keyboard opened or moved, focus moved to another input, or input moved the caret, the
// input (its element when it fits, else its caret) is scrolled into Window.FullyVisibleBounds less a margin through the
// recorded containers, innermost first, each by as little as needed. Nothing else scrolls it, so a user scroll that
// leaves the field under the keyboard stays, and closing the keyboard scrolls nothing back.
public sealed partial class Window
{
    /// <summary>
    /// A recorded scroll container: a scrollable div (<see cref="State"/> and its tracked <see cref="Handle"/>), a
    /// <see cref="UniformList"/> (<see cref="Uniform"/>) or a <see cref="List"/> (<see cref="List"/>, which scrolls by item
    /// and offset into it). <see cref="Transform"/> is the logical paint transform its bounds were painted under.
    /// </summary>
    private readonly record struct RevealScrollContainer(
        InteractiveState? State, ScrollHandle? Handle, UniformListScrollHandle? Uniform, ListState? List, TransformationMatrix Transform,
        Bounds<Pixels> Bounds, Point<Pixels> MaxScroll, bool ScrollX, bool ScrollY, int Parent)
    {
        /// <summary>The scroll offset, negative as content scrolls toward its end (as <see cref="ScrollHandle.Offset"/>).</summary>
        public Point<Pixels> Offset =>
            State is { } state ? state.ScrollOffset
            : Uniform is { } uniform ? new Point<Pixels>(Pixels.Zero, -uniform.ScrollTop)
            : List is { } list ? new Point<Pixels>(Pixels.Zero, new Pixels(-list.ClampedScrollTop()))
            : default;

        public void ScrollTo(Point<Pixels> offset)
        {
            if (State is { } state)
            {
                state.ScrollOffset = offset;
                Handle?.Update(offset);
            }
            else if (Uniform is { } uniform)
            {
                uniform.ScrollTop = -offset.Y;
                uniform.Clamp();
            }
            else if (List is { } list)
            {
                // Kept as an item and an offset into it, like a wheel scroll.
                list.ScrollBy(new Pixels(Offset.Y.Value - offset.Y.Value));
            }
        }
    }

    private enum RevealTarget : byte
    {
        None,
        /// <summary>The keyboard opened or moved, or focus moved: the whole field when it fits, else its caret.</summary>
        Element,
        /// <summary>Input moved the caret: the caret.</summary>
        Caret,
    }

    private bool _keepFocusedInputVisible;
    // Decided at the start of each frame: the feature is on and something covers part of the window.
    private bool _revealTracking;
    private readonly List<RevealScrollContainer> _revealContainers = [];
    private int _revealCurrent = -1;
    // The container the focused input registered in this frame (-1: none), and whether it registered in this frame at all
    // (a cached view replays its handler without painting).
    private int _revealInputContainer = -1;
    private bool _revealInputPainted;
    private Bounds<Pixels>? _revealInputElement;
    private TransformationMatrix _revealInputTransform;
    // What the last check saw.
    private Bounds<Pixels> _revealVisible;
    private FocusId? _revealFocus;
    private Range? _revealSelection;
    // Input since the last frame that may have moved the caret (keys, taps, IME edits, app notifications).
    private bool _revealInputActivity;
    // A reveal that needs every view painted again to know the input's scroll containers.
    private RevealTarget _revealPending;
    private Action? _revealFocusedInput;

    /// <summary>
    /// Port-only, off by default (Rust GPUI leaves this to apps): while the soft keyboard (an IME inset) or a smaller
    /// visual viewport covers part of the window, keep the focused text input visible as Chrome on Android does. When the
    /// keyboard opens or moves, when focus moves to another input, and when typing or a tap moves the caret, the nearest
    /// scrollable divs around the input (<see cref="Overflow.Scroll"/>, innermost first) scroll by as little as brings the
    /// input's element (or its caret, when the element is taller than the space left) inside
    /// <see cref="FullyVisibleBounds"/> less <see cref="FocusedInputVisibleMargin"/>. An input that is already visible
    /// doesn't scroll, the user's own scrolling isn't undone, and closing the keyboard scrolls nothing back. On a desktop
    /// (no keyboard inset) it does nothing. It takes effect from the next frame; setting it while rendering is fine.
    /// </summary>
    public bool KeepFocusedInputVisible
    {
        get => _keepFocusedInputVisible;
        set
        {
            if (_keepFocusedInputVisible != value)
            {
                _keepFocusedInputVisible = value;
                _revealVisible = default;
                _revealFocus = null;
                _revealSelection = null;
                _revealPending = RevealTarget.None;
            }
        }
    }

    /// <summary>
    /// Port-only: how far inside <see cref="FullyVisibleBounds"/> <see cref="KeepFocusedInputVisible"/> brings the focused
    /// input (8 px by default).
    /// </summary>
    public Pixels FocusedInputVisibleMargin { get; set; } = new(8);

    /// <summary>Whether scrollable divs record themselves for <see cref="KeepFocusedInputVisible"/> in this frame.</summary>
    internal bool TracksRevealScrollContainers => _revealTracking;

    /// <summary>At the start of a frame: whether to record scroll containers, which only matters while something covers the window.</summary>
    private void BeginRevealFrame()
    {
        _revealContainers.Clear();
        _revealCurrent = -1;
        _revealInputContainer = -1;
        _revealInputPainted = false;
        _revealInputElement = null;
        _revealInputTransform = TransformationMatrix.Unit;
        _revealTracking = _keepFocusedInputVisible && IsPartlyCovered();
    }

    private bool IsPartlyCovered()
    {
        if (!PlatformWindow.Insets.Ime.IsZero())
        {
            return true;
        }
        Bounds<Pixels> visual = VisualViewportBounds;
        Size<Pixels> content = ViewportSize;
        return visual.Origin.X.Value > 0 || visual.Origin.Y.Value > 0
            || visual.Right.Value < content.Width.Value || visual.Bottom.Value < content.Height.Value;
    }

    /// <summary>
    /// Called by a scrollable div's paint while <see cref="TracksRevealScrollContainers"/>: its children are inside it
    /// until <see cref="PopRevealScrollContainer"/> with the returned value.
    /// </summary>
    internal int PushRevealScrollContainer(InteractiveState state, ScrollHandle? handle, Bounds<Pixels> bounds, Point<Pixels> maxScroll, bool scrollX, bool scrollY) =>
        PushRevealScrollContainer(new RevealScrollContainer(state, handle, null, null, LogicalPaintTransform(), bounds, maxScroll, scrollX, scrollY, _revealCurrent));

    /// <summary>Like the div overload, for a <see cref="UniformList"/>'s rows (vertical only).</summary>
    internal int PushRevealScrollContainer(UniformListScrollHandle uniform, Bounds<Pixels> bounds) =>
        PushRevealScrollContainer(new RevealScrollContainer(null, null, uniform, null, LogicalPaintTransform(), bounds,
            new Point<Pixels>(Pixels.Zero, Pixels.Max(Pixels.Zero, (uniform.ItemHeight * uniform.ItemCount) - uniform.ViewportHeight)), false, true, _revealCurrent));

    /// <summary>Like the div overload, for a <see cref="List"/>'s items (vertical only).</summary>
    internal int PushRevealScrollContainer(ListState list, Bounds<Pixels> bounds) =>
        PushRevealScrollContainer(new RevealScrollContainer(null, null, null, list, LogicalPaintTransform(), bounds,
            list.MaxOffsetForScrollbar, false, true, _revealCurrent));

    private int PushRevealScrollContainer(RevealScrollContainer container)
    {
        int parent = _revealCurrent;
        _revealContainers.Add(container);
        _revealCurrent = _revealContainers.Count - 1;
        return parent;
    }

    /// <summary>The paint transform in logical window coordinates (the stack's is in device pixels).</summary>
    private TransformationMatrix LogicalPaintTransform()
    {
        if (!HasPaintTransform)
        {
            return TransformationMatrix.Unit;
        }
        TransformationMatrix device = PaintTransform;
        float scale = ScaleFactor;
        return device with { Tx = device.Tx / scale, Ty = device.Ty / scale };
    }

    internal void PopRevealScrollContainer(int parent) => _revealCurrent = parent;

    /// <summary>From <see cref="HandleInput"/> for the focused element.</summary>
    private void RecordRevealInput(IInputHandler handler)
    {
        _revealInputPainted = true;
        _revealInputContainer = _revealCurrent;
        _revealInputElement = handler is IFocusedInputElementBounds element ? element.ElementBounds : null;
        _revealInputTransform = LogicalPaintTransform();
    }

    /// <summary>Input that may move the caret: checked after the next frame.</summary>
    internal void NoteTextInputActivity()
    {
        if (_keepFocusedInputVisible)
        {
            _revealInputActivity = true;
        }
    }

    /// <summary>After each frame (outside drawing, so the scroll it applies redraws).</summary>
    private void RevealFocusedInputAfterFrame()
    {
        if (!_keepFocusedInputVisible)
        {
            return;
        }
        _app.Updating(_revealFocusedInput ??= RevealFocusedInput);
    }

    private void RevealFocusedInput()
    {
        bool activity = _revealInputActivity;
        _revealInputActivity = false;
        Bounds<Pixels> visible = FullyVisibleBounds;
        FocusId? focus = _focusedTextInput;
        if (!_revealTracking)
        {
            // Nothing covers the window (or it just stopped): remember what was seen, scroll nothing (Chrome doesn't
            // scroll back when the keyboard closes).
            (_revealVisible, _revealFocus, _revealSelection, _revealPending) = (visible, focus, null, RevealTarget.None);
            return;
        }
        RevealTarget target = _revealPending;
        bool retried = target != RevealTarget.None;
        _revealPending = RevealTarget.None;
        if (visible != _revealVisible || focus != _revealFocus)
        {
            target = RevealTarget.Element;
        }
        _revealVisible = visible;
        _revealFocus = focus;
        IInputHandler? handler = focus.HasValue ? _renderedFrame.InputHandler : null;
        if (handler is null)
        {
            _revealSelection = null;
            return;
        }
        if (target == RevealTarget.None && !activity)
        {
            return;
        }
        Utf16Selection? selection = handler.SelectedTextRange(false, this, _app);
        Range? range = selection?.Range;
        if (target == RevealTarget.None)
        {
            if (Nullable.Equals(range, _revealSelection))
            {
                return;
            }
            target = RevealTarget.Caret;
        }
        _revealSelection = range;

        float margin = Math.Max(FocusedInputVisibleMargin.Value, 0);
        Bounds<Pixels> area = Deflate(visible, margin);
        Bounds<Pixels>? caret = null;
        if (selection is { } s)
        {
            int active = s.Reversed ? s.Range.Start.Value : s.Range.End.Value;
            caret = handler.BoundsForRange(new Range(active, active), this, _app) is { } untransformed ? Transformed(_revealInputTransform, untransformed) : null;
        }
        Bounds<Pixels>? painted = _revealInputElement is { } layout ? Transformed(_revealInputTransform, layout) : null;
        Bounds<Pixels>? goal = target == RevealTarget.Element && painted is { } element
            && (element.Size.Height.Value <= area.Size.Height.Value || caret is null)
            ? element
            : caret ?? painted;
        if (goal is not { } rect || Inside(rect, area))
        {
            return;
        }
        if (!_revealInputPainted)
        {
            // The handler came from a cached view, whose containers weren't recorded: paint everything once more.
            if (!retried)
            {
                _revealPending = target;
                Refresh();
            }
            return;
        }
        bool scrolled = false;
        for (int i = _revealInputContainer; i >= 0; i = _revealContainers[i].Parent)
        {
            RevealScrollContainer container = _revealContainers[i];
            TransformationMatrix m = container.Transform;
            // Everything is compared where it was painted. A scroll moves the content along the container's own axes,
            // scaled by its transform; a rotated container can't scroll along the window's axes, so it is left alone.
            if (MathF.Abs(m.M01) > 1e-6f || MathF.Abs(m.M10) > 1e-6f || MathF.Abs(m.M00) < 1e-6f || MathF.Abs(m.M11) < 1e-6f)
            {
                continue;
            }
            Bounds<Pixels> containerBounds = Transformed(m, container.Bounds);
            Bounds<Pixels> region = containerBounds.Intersect(area);
            if (region.Size.Width.Value <= 0 || region.Size.Height.Value <= 0)
            {
                // Entirely covered: bring the input inside the container, and let its ancestors bring the container up.
                region = containerBounds;
            }
            Point<Pixels> offset = container.Offset;
            float x = offset.X.Value, y = offset.Y.Value;
            if (container.ScrollY)
            {
                float dy = Needed(rect.Top.Value, rect.Bottom.Value, region.Top.Value, region.Bottom.Value) / m.M11;
                y = Math.Clamp(y - dy, -container.MaxScroll.Y.Value, 0);
            }
            if (container.ScrollX)
            {
                float dx = Needed(rect.Left.Value, rect.Right.Value, region.Left.Value, region.Right.Value) / m.M00;
                x = Math.Clamp(x - dx, -container.MaxScroll.X.Value, 0);
            }
            float movedX = x - offset.X.Value, movedY = y - offset.Y.Value;
            if (movedX == 0 && movedY == 0)
            {
                continue;
            }
            container.ScrollTo(new Point<Pixels>(x, y));
            rect = new Bounds<Pixels>(new Point<Pixels>(rect.Origin.X.Value + (movedX * m.M00), rect.Origin.Y.Value + (movedY * m.M11)), rect.Size);
            scrolled = true;
            if (Inside(rect, area))
            {
                break;
            }
        }
        if (scrolled)
        {
            Refresh();
        }
    }

    /// <summary>How far content must move toward the start for [start, end) to fit in [regionStart, regionEnd) (negative: toward the end).</summary>
    private static float Needed(float start, float end, float regionStart, float regionEnd)
    {
        if (end - start > regionEnd - regionStart || start < regionStart)
        {
            return start - regionStart;
        }
        return end > regionEnd ? end - regionEnd : 0;
    }

    /// <summary>The box around <paramref name="bounds"/> mapped by <paramref name="m"/> (logical coordinates).</summary>
    private static Bounds<Pixels> Transformed(TransformationMatrix m, Bounds<Pixels> bounds)
    {
        if (m.IsUnit)
        {
            return bounds;
        }
        (float x0, float y0) = m.Apply(bounds.Left.Value, bounds.Top.Value);
        (float x1, float y1) = m.Apply(bounds.Right.Value, bounds.Top.Value);
        (float x2, float y2) = m.Apply(bounds.Left.Value, bounds.Bottom.Value);
        (float x3, float y3) = m.Apply(bounds.Right.Value, bounds.Bottom.Value);
        float left = MathF.Min(MathF.Min(x0, x1), MathF.Min(x2, x3)), right = MathF.Max(MathF.Max(x0, x1), MathF.Max(x2, x3));
        float top = MathF.Min(MathF.Min(y0, y1), MathF.Min(y2, y3)), bottom = MathF.Max(MathF.Max(y0, y1), MathF.Max(y2, y3));
        return new Bounds<Pixels>(new Point<Pixels>(left, top), new Size<Pixels>(right - left, bottom - top));
    }

    private static bool Inside(Bounds<Pixels> rect, Bounds<Pixels> area) =>
        rect.Top.Value >= area.Top.Value - 0.01f && rect.Bottom.Value <= area.Bottom.Value + 0.01f
        && rect.Left.Value >= area.Left.Value - 0.01f && rect.Right.Value <= area.Right.Value + 0.01f;

    private static Bounds<Pixels> Deflate(Bounds<Pixels> bounds, float margin)
    {
        float w = bounds.Size.Width.Value, h = bounds.Size.Height.Value;
        float mx = Math.Min(margin, w / 2), my = Math.Min(margin, h / 2);
        return new Bounds<Pixels>(
            new Point<Pixels>(bounds.Origin.X.Value + mx, bounds.Origin.Y.Value + my),
            new Size<Pixels>(w - (2 * mx), h - (2 * my)));
    }
}
