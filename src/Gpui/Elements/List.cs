namespace Gpui;

public enum ListAlignment : byte
{
    /// <summary>Items start at the top, like most lists.</summary>
    Top,
    /// <summary>Items stick to the bottom, like a chat log; new items keep the view at the end.</summary>
    Bottom,
}

/// <summary>A scroll position: an item index plus pixels scrolled into it.</summary>
public readonly record struct ListOffset(int ItemIndex, Pixels OffsetInItem);

/// <summary>
/// Prefix sums over item heights (a Fenwick tree): O(log n) height updates, offset of an item,
/// and item at an offset. Plays the role of GPUI's SumTree of item summaries.
/// </summary>
internal sealed class HeightIndex
{
    private float[] _tree = [0];
    private float[] _heights = [];

    public int Count { get; private set; }

    public void Reset(int count, float estimate)
    {
        Count = count;
        _heights = new float[count];
        _tree = new float[count + 1];
        Array.Fill(_heights, estimate);
        // Linear-time build.
        for (int i = 1; i <= count; i++)
        {
            _tree[i] += estimate;
            int parent = i + (i & -i);
            if (parent <= count)
            {
                _tree[parent] += _tree[i];
            }
        }
    }

    public float Height(int index) => _heights[index];

    public void Set(int index, float height)
    {
        float delta = height - _heights[index];
        if (delta == 0)
        {
            return;
        }
        _heights[index] = height;
        for (int i = index + 1; i <= Count; i += i & -i)
        {
            _tree[i] += delta;
        }
    }

    /// <summary>Sum of heights of items before <paramref name="index"/>.</summary>
    public float OffsetOf(int index)
    {
        float sum = 0;
        for (int i = index; i > 0; i -= i & -i)
        {
            sum += _tree[i];
        }
        return sum;
    }

    public float Total => OffsetOf(Count);

    /// <summary>The item containing <paramref name="offset"/> and the offset within it.</summary>
    public (int Index, float Within) ItemAt(float offset)
    {
        int position = 0;
        float remaining = offset;
        for (int step = HighestPowerOfTwo(Count); step > 0; step >>= 1)
        {
            int next = position + step;
            if (next <= Count && _tree[next] <= remaining)
            {
                position = next;
                remaining -= _tree[next];
            }
        }
        return position >= Count ? (Math.Max(0, Count - 1), Count > 0 ? _heights[Count - 1] : 0) : (position, remaining);
    }

    private static int HighestPowerOfTwo(int n) => n <= 0 ? 0 : 1 << (31 - System.Numerics.BitOperations.LeadingZeroCount((uint)n));
}

/// <summary>
/// State for a <see cref="List"/>: item count, measured heights and scroll position. Keep it in
/// your view and call <see cref="Splice"/> or <see cref="Reset"/> when items change.
/// </summary>
public sealed class ListState
{
    private readonly HeightIndex _heights = new();
    private bool[] _measured = [];
    // The scroll position is logical, an item and an offset into it (Rust's `logical_scroll_top`),
    // so it stays on the same item while estimated heights are replaced by measured ones.
    // Null means the start (or the end for bottom alignment); an index past the last item, the end.
    private ListOffset? _logicalScrollTop;
    private bool _followTail;
    private float _paddingVertical;
    private float _estimate = 24;

    public ListState(int itemCount, ListAlignment alignment = ListAlignment.Top, Pixels? overdraw = null)
    {
        Alignment = alignment;
        Overdraw = overdraw ?? new Pixels(100);
        Reset(itemCount);
        _followTail = alignment == ListAlignment.Bottom;
    }

    public ListAlignment Alignment { get; }

    public Pixels Overdraw { get; }

    public int ItemCount => _heights.Count;

    internal Pixels ViewportHeight;

    internal Bounds<Pixels> LastBounds;

    /// <summary>Replaces all items, forgetting measured heights.</summary>
    public void Reset(int itemCount)
    {
        _heights.Reset(itemCount, _estimate);
        _measured = new bool[itemCount];
        _logicalScrollTop = Alignment == ListAlignment.Bottom ? new ListOffset(itemCount, Pixels.Zero) : null;
    }

    /// <summary>Replaces items <paramref name="oldRange"/> with <paramref name="count"/> new (unmeasured) items.</summary>
    public void Splice(Range oldRange, int count)
    {
        (int start, int length) = oldRange.GetOffsetAndLength(ItemCount);
        int newCount = ItemCount - length + count;
        var heights = new float[newCount];
        var measured = new bool[newCount];
        for (int i = 0; i < start; i++)
        {
            heights[i] = _heights.Height(i);
            measured[i] = _measured[i];
        }
        for (int i = 0; i < count; i++)
        {
            heights[start + i] = _estimate;
        }
        for (int i = start + length; i < ItemCount; i++)
        {
            heights[i - length + count] = _heights.Height(i);
            measured[i - length + count] = _measured[i];
        }
        _heights.Reset(newCount, 0);
        for (int i = 0; i < newCount; i++)
        {
            _heights.Set(i, heights[i]);
        }
        _measured = measured;
        // Keep the scroll position on the same item, like Rust's splice.
        if (_logicalScrollTop is { } top)
        {
            if (top.ItemIndex >= start && top.ItemIndex < start + length)
            {
                _logicalScrollTop = new ListOffset(start, Pixels.Zero);
            }
            else if (top.ItemIndex >= start + length)
            {
                _logicalScrollTop = top with { ItemIndex = top.ItemIndex - length + count };
            }
        }
    }

    /// <summary>Forgets measured heights so items are re-measured (e.g. after a width change).</summary>
    public void Remeasure() => Array.Clear(_measured);

    public ListOffset LogicalScrollTop
    {
        get
        {
            (int index, float within) = _heights.ItemAt(ClampedScrollTop());
            return new ListOffset(index, new Pixels(within));
        }
    }

    public void ScrollTo(ListOffset offset)
    {
        _logicalScrollTop = offset.ItemIndex >= ItemCount ? new ListOffset(ItemCount, Pixels.Zero) : offset with { ItemIndex = Math.Max(0, offset.ItemIndex) };
        _followTail = false;
    }

    public void ScrollBy(Pixels distance)
    {
        SetPixelScrollTop(ClampedScrollTop() + distance.Value);
        _followTail = Alignment == ListAlignment.Bottom && ClampedScrollTop() >= MaxScroll() - 0.5f;
    }

    public void ScrollToEnd()
    {
        _logicalScrollTop = new ListOffset(ItemCount, Pixels.Zero);
        _followTail = Alignment == ListAlignment.Bottom;
    }

    private void SetPixelScrollTop(float pixels)
    {
        (int index, float within) = _heights.ItemAt(MathF.Max(0, pixels));
        _logicalScrollTop = new ListOffset(index, new Pixels(within));
    }

    private float PixelScrollTop() => _logicalScrollTop switch
    {
        null => 0,
        { } top when top.ItemIndex >= ItemCount => float.MaxValue,
        { } top => _heights.OffsetOf(top.ItemIndex) + top.OffsetInItem.Value,
    };

    public void ScrollToRevealItem(int index)
    {
        float top = _heights.OffsetOf(index);
        float bottom = top + _heights.Height(index);
        float scroll = ClampedScrollTop();
        if (top < scroll)
        {
            SetPixelScrollTop(top);
        }
        else if (bottom > scroll + ViewportHeight.Value - _paddingVertical)
        {
            SetPixelScrollTop(bottom - ViewportHeight.Value + _paddingVertical);
        }
    }

    public bool IsScrolledToEnd => ClampedScrollTop() >= MaxScroll() - 0.5f;

    /// <summary>Whether every item is measured on layout, so scroll extents are exact (see <see cref="MeasureAll"/>).</summary>
    public bool MeasuresAll { get; private set; }

    /// <summary>Measures every item on layout instead of only visible ones (Rust's <c>measure_all</c>).</summary>
    public ListState MeasureAll()
    {
        MeasuresAll = true;
        return this;
    }

    /// <summary>The largest scroll offset; only <c>Y</c> is used (Rust's <c>max_offset_for_scrollbar</c>).</summary>
    public Point<Pixels> MaxOffsetForScrollbar => new(Pixels.Zero, new Pixels(MaxScroll()));

    /// <summary>The scroll offset as a negative <c>Y</c> (Rust's <c>scroll_px_offset_for_scrollbar</c>).</summary>
    public Point<Pixels> ScrollPxOffsetForScrollbar => new(Pixels.Zero, new Pixels(-ClampedScrollTop()));

    /// <summary>The list's bounds from the last frame.</summary>
    public Bounds<Pixels> ViewportBounds => LastBounds;

    /// <summary>The item's bounds from the last frame, if it was laid out.</summary>
    public Bounds<Pixels>? BoundsForItem(int index)
    {
        if (index < 0 || index >= ItemCount || !_measured[index])
        {
            return null;
        }
        float top = LastBounds.Origin.Y.Value + _heights.OffsetOf(index) - ClampedScrollTop();
        return new Bounds<Pixels>(new Point<Pixels>(LastBounds.Origin.X, top), new Size<Pixels>(LastBounds.Size.Width, _heights.Height(index)));
    }

    private float MaxScroll() => MathF.Max(0, _heights.Total + _paddingVertical - ViewportHeight.Value);

    /// <summary>Records the list's vertical padding, which adds to the scrollable height (Rust's <c>last_padding</c>).</summary>
    internal void SetPadding(Edges<Pixels> padding) => _paddingVertical = (padding.Top + padding.Bottom).Value;

    internal float ClampedScrollTop()
    {
        if (_followTail)
        {
            return MaxScroll();
        }
        return Math.Clamp(PixelScrollTop(), 0, MaxScroll());
    }

    internal bool IsMeasured(int index) => _measured[index];

    internal float HeightOf(int index) => _heights.Height(index);

    internal float OffsetOf(int index) => _heights.OffsetOf(index);

    internal void RecordHeight(int index, float height)
    {
        _heights.Set(index, height);
        if (!_measured[index])
        {
            _measured[index] = true;
            // Keep the estimate near the average measured height for unmeasured items.
            _estimate += (height - _estimate) / 8f;
        }
    }

    internal (int Index, float Within) ItemAt(float offset) => _heights.ItemAt(offset);

    /// <summary>Scrolls to <paramref name="pixels"/> from the top, clamped to the content (an autoscroll request's offset).</summary>
    internal void SetPixelScrollTopClamped(float pixels) => SetPixelScrollTop(Math.Clamp(pixels, 0, MaxScroll()));

    internal void CommitScrollTop()
    {
        if (!_followTail)
        {
            SetPixelScrollTop(ClampedScrollTop());
        }
    }
}

/// <summary>
/// A virtualized vertical list of variable-height items. Items are rendered on demand and
/// their measured heights cached in <see cref="ListState"/>.
/// </summary>
public sealed class List(ListState state, Func<int, Window, App, IIntoElement> renderItem) : Element, IStyled
{
    private readonly List<Element> _items = [];
    private Hitbox? _hitbox;

    public StyleRefinement Style { get; } = new();

    protected override LayoutId RequestLayout(GlobalElementId? id, Window window, App cx)
    {
        Style style = Gpui.Style.Default;
        style.Refine(Style);
        style.Overflow = new PointOf<Overflow>(Overflow.Visible, Overflow.Scroll);
        return window.RequestLayout(style, []);
    }

    protected override void Prepaint(GlobalElementId? id, Bounds<Pixels> bounds, Window window, App cx)
    {
        _items.Clear();
        _hitbox = window.InsertHitbox(bounds, HitboxBehavior.Normal);
        if (bounds.Size.Width.Value != state.LastBounds.Size.Width.Value)
        {
            state.Remeasure();
        }
        state.LastBounds = bounds;
        state.ViewportHeight = bounds.Size.Height;
        // Items are laid out inside the padding and border (Rust's `element_padding() + border_widths`).
        Style style = Gpui.Style.Default;
        style.Refine(Style);
        Pixels rem = window.RemSize;
        Edges<Pixels> layoutPadding = window.LayoutPadding(LayoutId);
        var padding = new Edges<Pixels>(
            layoutPadding.Top + style.BorderWidths.Top.ToPixels(rem),
            layoutPadding.Right + style.BorderWidths.Right.ToPixels(rem),
            layoutPadding.Bottom + style.BorderWidths.Bottom.ToPixels(rem),
            layoutPadding.Left + style.BorderWidths.Left.ToPixels(rem));
        state.SetPadding(padding);
        if (state.ItemCount == 0)
        {
            return;
        }

        Pixels itemWidth = bounds.Size.Width - padding.Left - padding.Right;
        var available = new SizeOf<AvailableSpace>(AvailableSpace.Definite(itemWidth), AvailableSpace.MinContent);
        if (state.MeasuresAll)
        {
            for (int i = 0; i < state.ItemCount; i++)
            {
                if (!state.IsMeasured(i))
                {
                    state.RecordHeight(i, renderItem(i, window, cx).IntoElement().LayoutAsRoot(available, window, cx).Height.Value);
                }
            }
        }
        float overdraw = state.Overdraw.Value;
        // Measure from the scroll top downward; measuring can change heights (and so the clamped
        // scroll top), so the visible range is computed after the first pass settles.
        for (int pass = 0; pass < 2; pass++)
        {
            float top = MathF.Max(0, state.ClampedScrollTop() - overdraw);
            (int index, _) = state.ItemAt(top);
            float end = state.ClampedScrollTop() + bounds.Size.Height.Value + overdraw;
            bool changed = false;
            for (int i = index; i < state.ItemCount && state.OffsetOf(i) < end; i++)
            {
                if (!state.IsMeasured(i))
                {
                    Element measure = renderItem(i, window, cx).IntoElement();
                    state.RecordHeight(i, measure.LayoutAsRoot(available, window, cx).Height.Value);
                    changed = true;
                }
            }
            if (!changed)
            {
                break;
            }
        }
        state.CommitScrollTop();

        bool pushed = window.PushContentMask(new ContentMask<Pixels>(bounds));
        try
        {
            _prepaint = (bounds, padding, available, window, cx);
            // Avoid honoring autoscroll requests from elements other than our children (Rust's prepaint_items).
            window.TakeAutoscroll();
            if (!window.Transact(_prepaintWithAutoscroll ??= () => PrepaintVisible(autoscroll: true)))
            {
                // A child asked to be scrolled into view: everything it prepainted was rolled back, so prepaint the
                // items again at the new scroll offset, without honoring further requests.
                state.SetPixelScrollTopClamped(_autoscrollTo);
                PrepaintVisible(autoscroll: false);
            }
        }
        finally
        {
            _prepaint = default;
            if (pushed)
            {
                window.PopContentMask();
            }
        }
    }

    private (Bounds<Pixels> Bounds, Edges<Pixels> Padding, SizeOf<AvailableSpace> Available, Window Window, App Cx) _prepaint;
    private Func<bool>? _prepaintWithAutoscroll;
    private float _autoscrollTo;

    /// <summary>
    /// Prepaints the visible items; with <paramref name="autoscroll"/>, returns false (and the scroll offset to retry at)
    /// as soon as an item requests autoscroll to bounds outside the list (Rust's <c>prepaint_items</c>' <c>Err</c>).
    /// </summary>
    private bool PrepaintVisible(bool autoscroll)
    {
        (Bounds<Pixels> bounds, Edges<Pixels> padding, SizeOf<AvailableSpace> available, Window window, App cx) = _prepaint;
        _items.Clear();
        float overdraw = state.Overdraw.Value;
        float scrollTop = state.ClampedScrollTop();
        float listHeight = state.OffsetOf(state.ItemCount);
        // Bottom alignment: when the content is shorter than the viewport, it sits at the bottom.
        float bottomPad = state.Alignment == ListAlignment.Bottom ? MathF.Max(0, (bounds.Size.Height - padding.Top - padding.Bottom).Value - listHeight) : 0;
        if (bounds.Size.Height <= padding.Top + padding.Bottom)
        {
            return true;
        }
        (int first, _) = state.ItemAt(MathF.Max(0, scrollTop - overdraw));
        float viewportEnd = scrollTop + bounds.Size.Height.Value + overdraw;
        float contentTop = bounds.Origin.Y.Value + padding.Top.Value + bottomPad;
        for (int i = first; i < state.ItemCount && state.OffsetOf(i) < viewportEnd; i++)
        {
            Element element = renderItem(i, window, cx).IntoElement();
            Size<Pixels> size = element.LayoutAsRoot(available, window, cx);
            state.RecordHeight(i, size.Height.Value);
            var origin = new Point<Pixels>(bounds.Origin.X + padding.Left, contentTop + state.OffsetOf(i) - scrollTop);
            element.PrepaintAt(origin, window, cx);
            _items.Add(element);
            if (window.TakeAutoscroll() is { } requested && autoscroll)
            {
                if (requested.Top < bounds.Top)
                {
                    // Bring the requested top to the top of the items area.
                    _autoscrollTo = requested.Top.Value - contentTop + scrollTop;
                    return false;
                }
                if (requested.Bottom > bounds.Bottom)
                {
                    // Bring the requested bottom to the bottom of the items area.
                    float viewport = (bounds.Size.Height - padding.Top - padding.Bottom).Value;
                    _autoscrollTo = requested.Bottom.Value - contentTop + scrollTop - viewport;
                    return false;
                }
            }
        }
        return true;
    }

    protected override void Paint(GlobalElementId? id, Bounds<Pixels> bounds, Window window, App cx)
    {
        // Port-only Window.KeepFocusedInputVisible: a focused input in a row knows this list scrolls it.
        bool pushedReveal = window.TracksRevealScrollContainers;
        int revealParent = pushedReveal ? window.PushRevealScrollContainer(state, bounds) : -1;
        bool pushed = window.PushContentMask(new ContentMask<Pixels>(bounds));
        try
        {
            foreach (Element element in _items)
            {
                element.PaintInternal(window, cx);
            }
        }
        finally
        {
            if (pushed)
            {
                window.PopContentMask();
            }
            if (pushedReveal)
            {
                window.PopRevealScrollContainer(revealParent);
            }
        }
        if (_hitbox is { } hitbox)
        {
            ListState listState = state;
            window.OnMouseEvent<ScrollWheelEvent>((e, phase, w, app) =>
            {
                if (phase != DispatchPhase.Bubble || !hitbox.ShouldHandleScroll(w))
                {
                    return;
                }
                float before = listState.ClampedScrollTop();
                listState.ScrollBy(-e.Delta.PixelDelta(new Pixels(20)).Y);
                if (listState.ClampedScrollTop() != before)
                {
                    w.Refresh();
                    w.StopPropagation();
                }
            });
        }
    }
}
