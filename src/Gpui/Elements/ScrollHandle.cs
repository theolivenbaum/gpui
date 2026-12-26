namespace Gpui;

/// <summary>
/// The scroll state of a scrollable <see cref="Div"/> shared with code outside it (Rust's <c>ScrollHandle</c>): set the
/// offset or ask to scroll to a child before the div is drawn, read where it scrolled to and where its children are
/// after. Attach with <see cref="Div.TrackScroll"/>.
/// </summary>
public sealed class ScrollHandle
{
    private readonly List<Bounds<Pixels>> _children = [];
    // Set by a uniform list instead of _children (Rust's `ChildBounds::Uniform`): every row is the first row moved down.
    private UniformChildBounds? _uniform;
    private (int Index, bool Top)? _activeItem;
    private bool _scrollToBottom;

    /// <summary>
    /// The distance from the top left of the viewport to the top left of the content: as you scroll down it becomes more
    /// negative. Clamped to the content when the div is next prepainted.
    /// </summary>
    public Point<Pixels> Offset { get; private set; }

    /// <summary>The tracked div's bounds from its last prepaint.</summary>
    public Bounds<Pixels> Bounds { get; internal set; }

    /// <summary>How far the content can scroll (positive), from the last prepaint.</summary>
    public Size<Pixels> MaxOffset { get; internal set; }

    /// <summary>Which axes of the tracked div scroll, from its last prepaint.</summary>
    internal PointOf<Overflow> Overflow { get; set; }

    /// <summary>Sets the offset explicitly (Rust's <c>set_offset</c>).</summary>
    public void SetOffset(Point<Pixels> offset) => Offset = offset;

    internal void Update(Point<Pixels> offset) => Offset = offset;

    /// <summary>The number of children the tracked div had in its last prepaint (Rust's <c>children_count</c>).</summary>
    public int ChildrenCount => _uniform is { } uniform ? uniform.Count : _children.Count;

    /// <summary>A child's bounds from the last prepaint, before scrolling (Rust's <c>bounds_for_item</c>).</summary>
    public Bounds<Pixels>? BoundsForItem(int index)
    {
        if (_uniform is { } uniform)
        {
            return index >= 0 && index < uniform.Count ? uniform.Row(index) : null;
        }
        return index >= 0 && index < _children.Count ? _children[index] : null;
    }

    internal void SetChildren(List<Bounds<Pixels>> children)
    {
        _uniform = null;
        _children.Clear();
        _children.AddRange(children);
    }

    /// <summary>Describes the rows of a uniform list without listing them (Rust's <c>set_uniform_children</c>).</summary>
    internal void SetUniformChildren(UniformChildBounds children)
    {
        _children.Clear();
        _uniform = children;
    }

    /// <summary>Whether the content is scrolled to its end, or null when it can't scroll (Rust's <c>is_scrolled_to_end</c>).</summary>
    public bool? IsScrolledToEnd => MaxOffset.Height.Value > 0 ? -Offset.Y.Value >= MaxOffset.Height.Value : null;

    /// <summary>Scrolls the least amount that shows child <paramref name="index"/> whole, when the div is next prepainted (Rust's <c>scroll_to_item</c>).</summary>
    public void ScrollToItem(int index) => _activeItem = (index, false);

    /// <summary>Scrolls so child <paramref name="index"/> is at the top, when the div is next prepainted (Rust's <c>scroll_to_top_of_item</c>).</summary>
    public void ScrollToTopOfItem(int index) => _activeItem = (index, true);

    /// <summary>Scrolls to the bottom when the div is next prepainted (Rust's <c>scroll_to_bottom</c>).</summary>
    public void ScrollToBottom() => _scrollToBottom = true;

    internal bool TakeScrollToBottom()
    {
        bool value = _scrollToBottom;
        _scrollToBottom = false;
        return value;
    }

    /// <summary>
    /// Applies a pending <see cref="ScrollToItem"/>/<see cref="ScrollToTopOfItem"/> with this frame's bounds and children
    /// (Rust's <c>scroll_to_active_item</c>); a request for a child that doesn't exist yet stays pending.
    /// </summary>
    internal void ScrollToActiveItem()
    {
        if (_activeItem is not { } active)
        {
            return;
        }
        if (BoundsForItem(active.Index) is not { } child)
        {
            return;
        }
        Bounds<Pixels> viewport = Bounds;
        float x = Offset.X.Value, y = Offset.Y.Value;
        if (active.Top)
        {
            y = viewport.Top.Value - child.Top.Value;
        }
        else if (Overflow.Y == Gpui.Overflow.Scroll)
        {
            if (child.Size.Height > viewport.Size.Height || child.Top.Value + y < viewport.Top.Value)
            {
                y = viewport.Top.Value - child.Top.Value;
            }
            else if (child.Bottom.Value + y > viewport.Bottom.Value)
            {
                y = viewport.Bottom.Value - child.Bottom.Value;
            }
        }
        if (Overflow.X == Gpui.Overflow.Scroll)
        {
            if (child.Size.Width > viewport.Size.Width || child.Left.Value + x < viewport.Left.Value)
            {
                x = viewport.Left.Value - child.Left.Value;
            }
            else if (child.Right.Value + x > viewport.Right.Value)
            {
                x = viewport.Right.Value - child.Right.Value;
            }
        }
        Offset = new Point<Pixels>(x, y);
        _activeItem = null;
    }

    /// <summary>The first child with height that is scrolled into view (Rust's <c>top_item</c>).</summary>
    public int TopItem => LogicalScrollTop.Item;

    /// <summary>The last child with height that is scrolled into view (Rust's <c>bottom_item</c>).</summary>
    public int BottomItem => LogicalScrollBottom.Item;

    /// <summary>The top visible child and how far its top is from the viewport's top (Rust's <c>logical_scroll_top</c>).</summary>
    public (int Item, Pixels Offset) LogicalScrollTop => LogicalPosition(top: true);

    /// <summary>The bottom visible child and how far its bottom is from the viewport's bottom (Rust's <c>logical_scroll_bottom</c>).</summary>
    public (int Item, Pixels Offset) LogicalScrollBottom => LogicalPosition(top: false);

    private (int Item, Pixels Offset) LogicalPosition(bool top)
    {
        float offset = Offset.Y.Value;
        if (_uniform is { } uniform)
        {
            (int first, int last) = uniform.VisibleRows(offset);
            if (last <= first)
            {
                return (0, Pixels.Zero);
            }
            (int row, int boundary) = top ? (first, first) : (last - 1, last);
            float y = (uniform.First.Size.Height.Value * boundary) + offset;
            float viewportEdge = top ? Bounds.Top.Value : Bounds.Bottom.Value;
            return (row, new Pixels(uniform.First.Top.Value - viewportEdge + y));
        }
        float viewportTop = Bounds.Top.Value - offset;
        float viewportBottom = Bounds.Bottom.Value - offset;
        // Children are in layout order, so the visible ones are a contiguous range.
        int start = 0;
        while (start < _children.Count && _children[start].Bottom.Value <= viewportTop)
        {
            start++;
        }
        int end = start;
        while (end < _children.Count && _children[end].Top.Value < viewportBottom)
        {
            end++;
        }
        int index = -1;
        if (top)
        {
            for (int i = start; i < end && index < 0; i++)
            {
                index = _children[i].Size.Height.Value != 0 ? i : -1;
            }
        }
        else
        {
            for (int i = end - 1; i >= start && index < 0; i--)
            {
                index = _children[i].Size.Height.Value != 0 ? i : -1;
            }
        }
        if (index < 0)
        {
            return (0, Pixels.Zero);
        }
        float edge = top ? _children[index].Top.Value : _children[index].Bottom.Value;
        float viewport = top ? Bounds.Top.Value : Bounds.Bottom.Value;
        return (index, new Pixels(edge + offset - viewport));
    }
}

/// <summary>
/// The rows of a uniform list, all the size of the first (Rust's <c>UniformChildBounds</c>): <paramref name="First"/> in
/// window coordinates before scrolling, <paramref name="Count"/> rows, the list's top padding and viewport height.
/// </summary>
internal readonly record struct UniformChildBounds(Bounds<Pixels> First, int Count, Pixels PaddingTop, Pixels ViewportHeight)
{
    public Bounds<Pixels> Row(int index) =>
        new(new Point<Pixels>(First.Origin.X, new Pixels(First.Origin.Y.Value + (First.Size.Height.Value * index))), First.Size);

    /// <summary>The rows the viewport shows at scroll <paramref name="offset"/> (Rust's <c>visible_rows</c>), end exclusive.</summary>
    public (int Start, int End) VisibleRows(float offset)
    {
        float height = First.Size.Height.Value;
        if (height <= 0)
        {
            return (0, 0);
        }
        float top = -offset;
        int start = (int)Math.Max(0, MathF.Floor((top - PaddingTop.Value) / height));
        int end = (int)Math.Max(0, MathF.Ceiling((top + ViewportHeight.Value) / height));
        return (start, Math.Min(end, Count));
    }
}

/// <summary>
/// An element that can be scrolled to in a scrollable ancestor tracked by a <see cref="ScrollHandle"/>, even when it
/// isn't the ancestor's direct child (Rust's <c>ScrollAnchor</c>). Attach with <see cref="Div.AnchorScroll"/>.
/// </summary>
public sealed class ScrollAnchor(ScrollHandle handle)
{
    private Point<Pixels> _lastOrigin;

    /// <summary>An anchor for the scrollable element tracked by <paramref name="handle"/> (Rust's <c>for_handle</c>).</summary>
    public static ScrollAnchor ForHandle(ScrollHandle handle) => new(handle);

    public ScrollHandle Handle { get; } = handle;

    /// <summary>Scrolls the ancestor so this element's top left is at its viewport's top left, on the next frame (Rust's <c>scroll_to</c>).</summary>
    public void ScrollTo(Window window, App cx) =>
        window.OnNextFrame((_, _) => Handle.SetOffset(Handle.Bounds.Origin - _lastOrigin));

    /// <summary>
    /// Records where the element is relative to the ancestor's content, without the ancestor's scroll (Rust's
    /// <c>update_scroll_anchor</c>).
    /// </summary>
    internal void Update(Point<Pixels> origin, Window window)
    {
        Point<Pixels> offset = window.ElementOffset;
        Point<Pixels> ancestorOffset = offset - Handle.Offset;
        _lastOrigin = origin - window.PixelSnapPoint(offset) + window.PixelSnapPoint(ancestorOffset);
    }
}
