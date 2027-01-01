namespace Gpui;

public enum ScrollStrategy : byte
{
    Top,
    Center,
    Bottom,
    Nearest,
}

public enum ListSizingBehavior : byte
{
    /// <summary>Size to fit all items.</summary>
    Infer,
    /// <summary>Size from the element's own style (usually filling its parent).</summary>
    Auto,
}

/// <summary>Shared scroll state for a <see cref="UniformList"/>; keep it in your view.</summary>
public sealed class UniformListScrollHandle
{
    /// <summary>
    /// The list's scroll state as a plain <see cref="ScrollHandle"/> (Rust's <c>base_handle</c>): after each prepaint it
    /// has the list's bounds, offset and maximum offset, and answers <see cref="ScrollHandle.BoundsForItem"/>,
    /// <see cref="ScrollHandle.LogicalScrollTop"/>/<see cref="ScrollHandle.LogicalScrollBottom"/> for every row, rendered
    /// or not. Its <see cref="ScrollHandle.ScrollToItem"/>/<see cref="ScrollHandle.ScrollToTopOfItem"/> apply at the
    /// next prepaint.
    /// </summary>
    public ScrollHandle BaseHandle { get; } = new();

    /// <summary>How far the list is scrolled down; kept in <see cref="BaseHandle"/>'s offset.</summary>
    internal Pixels ScrollTop
    {
        get => -BaseHandle.Offset.Y;
        set => BaseHandle.Update(new Point<Pixels>(BaseHandle.Offset.X, -value));
    }
    internal Pixels ItemHeight;
    internal Pixels ViewportHeight;
    internal int ItemCount;
    private (int Index, ScrollStrategy Strategy)? _deferredScroll;

    /// <summary>Scrolls so the item is visible, applied at the next prepaint.</summary>
    public void ScrollToItem(int index, ScrollStrategy strategy = ScrollStrategy.Nearest) => _deferredScroll = (index, strategy);

    public void ScrollToBottom() => _deferredScroll = (int.MaxValue, ScrollStrategy.Bottom);

    /// <summary>The pending scroll target, else the topmost visible row (Rust's <c>logical_scroll_top_index</c>).</summary>
    public int LogicalScrollTopIndex => _deferredScroll?.Index ?? BaseHandle.LogicalScrollTop.Item;

    public bool IsScrollable => ItemHeight * ItemCount > ViewportHeight;

    /// <summary>Whether the list is scrolled to its end, or null when it can't scroll (Rust's <c>is_scrolled_to_end</c>).</summary>
    public bool? IsScrolledToEnd => BaseHandle.IsScrolledToEnd;

    public Pixels ScrollOffset => ScrollTop;

    /// <summary>The list's bounds from the last frame (Rust's <c>base_handle.bounds()</c>).</summary>
    public Bounds<Pixels> Bounds { get; internal set; }

    /// <summary>The scroll offset as a point with a negative <c>Y</c> (Rust's <c>base_handle.offset()</c>).</summary>
    public Point<Pixels> Offset => new(Pixels.Zero, -ScrollTop);

    /// <summary>The height of all items (Rust's <c>last_item_size.contents.height</c>).</summary>
    public Pixels ContentHeight => ItemHeight * ItemCount;

    /// <summary>Scrolls to <paramref name="offset"/> (negative <c>Y</c> scrolls down), clamped at the next prepaint.</summary>
    public void SetOffset(Point<Pixels> offset) => ScrollTop = -offset.Y;

    internal void ApplyDeferredScroll()
    {
        if (_deferredScroll is not { } request || ItemHeight.Value <= 0)
        {
            return;
        }
        _deferredScroll = null;
        int index = Math.Clamp(request.Index, 0, Math.Max(0, ItemCount - 1));
        Pixels itemTop = ItemHeight * index;
        Pixels itemBottom = itemTop + ItemHeight;
        ScrollTop = request.Strategy switch
        {
            ScrollStrategy.Top => itemTop,
            ScrollStrategy.Center => itemTop - ((ViewportHeight - ItemHeight) / 2f),
            ScrollStrategy.Bottom => itemBottom - ViewportHeight,
            ScrollStrategy.Nearest => itemTop < ScrollTop ? itemTop : itemBottom > ScrollTop + ViewportHeight ? itemBottom - ViewportHeight : ScrollTop,
        };
        Clamp();
    }

    internal void Clamp()
    {
        Pixels max = Pixels.Max(Pixels.Zero, (ItemHeight * ItemCount) - ViewportHeight);
        ScrollTop = Pixels.Min(Pixels.Max(ScrollTop, Pixels.Zero), max);
    }
}

/// <summary>
/// A vertically scrolling list whose items all have the height of the first item. Only the
/// visible items are rendered, so it handles millions of rows.
/// </summary>
/// <summary>Port-only: the width a <see cref="UniformList"/> measures its row height at.</summary>
public enum UniformListItemMeasure : byte
{
    /// <summary>The item's max-content width (Rust GPUI): wrapping content is measured unwrapped.</summary>
    MaxContent,
    /// <summary>
    /// The list's own width inside its padding and border, as rows are laid out: rows of wrapping content (cards in
    /// a flex-wrap row, wrapped text) get the height they wrap to.
    /// </summary>
    ListWidth,
}

public sealed class UniformList : Element, IStyled
{
    private readonly ElementId _id;
    private readonly int _itemCount;
    private readonly Func<Range, Window, App, IEnumerable<IIntoElement>> _renderItems;
    private UniformListScrollHandle? _handle;
    private ListSizingBehavior _sizing = ListSizingBehavior.Auto;
    private readonly List<(Element Element, int Index)> _items = [];
    private Hitbox? _hitbox;
    private UniformListScrollHandle? _state;
    private int _itemToMeasure;
    private UniformListItemMeasure _measure;

    public UniformList(ElementId id, int itemCount, Func<Range, Window, App, IEnumerable<IIntoElement>> renderItems)
    {
        _id = id;
        _itemCount = itemCount;
        _renderItems = renderItems;
        Style.OverflowY = Overflow.Scroll;
    }

    public StyleRefinement Style { get; } = new();

    public override ElementId? Id => _id;

    public UniformList TrackScroll(UniformListScrollHandle handle)
    {
        _handle = handle;
        return this;
    }

    /// <summary>Measures the row height (and inferred width) from item <paramref name="itemIndex"/> instead of item 0 (Rust's <c>with_width_from_item</c>).</summary>
    public UniformList WithWidthFromItem(int? itemIndex)
    {
        _itemToMeasure = Math.Max(itemIndex ?? 0, 0);
        return this;
    }

    /// <summary>
    /// Port-only: the width the measured item is laid out at to find the row height. The default,
    /// <see cref="UniformListItemMeasure.MaxContent"/>, is Rust GPUI's.
    /// </summary>
    public UniformList MeasureItemAt(UniformListItemMeasure measure)
    {
        _measure = measure;
        return this;
    }

    public UniformList WithSizingBehavior(ListSizingBehavior behavior)
    {
        _sizing = behavior;
        return this;
    }

    protected override LayoutId RequestLayout(GlobalElementId? id, Window window, App cx)
    {
        _state = _handle ?? window.ElementState<UniformListScrollHandle>(id!.Value);
        _state.ItemCount = _itemCount;
        Style style = Gpui.Style.Default;
        style.Refine(Style);
        if (_sizing == ListSizingBehavior.Infer && _itemCount > 0)
        {
            // Measure before requesting our node: the layout tree can't grow while it computes.
            Size<Pixels> item = MeasureItem(null, new SizeOf<AvailableSpace>(AvailableSpace.MaxContent, AvailableSpace.MinContent), window, cx);
            style.Size = new SizeOf<Length>(
                style.Size.Width.Kind == LengthKind.Auto ? item.Width : style.Size.Width,
                style.Size.Height.Kind == LengthKind.Auto ? item.Height * _itemCount : style.Size.Height);
        }
        return window.RequestLayout(style, []);
    }

    private Size<Pixels> MeasureItem(Pixels? width, SizeOf<AvailableSpace> availableSpace, Window window, App cx)
    {
        if (_itemCount == 0)
        {
            return default;
        }
        int index = Math.Min(_itemToMeasure, _itemCount - 1);
        Element probe = _renderItems(new Range(index, index + 1), window, cx).First().IntoElement();
        AvailableSpace w = width is { } definite ? AvailableSpace.Definite(definite) : availableSpace.Width;
        return probe.LayoutAsRoot(new SizeOf<AvailableSpace>(w, AvailableSpace.MinContent), window, cx);
    }

    protected override void Prepaint(GlobalElementId? id, Bounds<Pixels> bounds, Window window, App cx)
    {
        UniformListScrollHandle state = _state!;
        state.Bounds = bounds;
        _hitbox = window.InsertHitbox(bounds, HitboxBehavior.Normal);
        _items.Clear();
        if (_itemCount == 0)
        {
            return;
        }
        // Items are laid out inside the padding and border, like Rust's `padded_bounds`.
        Style style = Gpui.Style.Default;
        style.Refine(Style);
        Pixels rem = window.RemSize;
        Edges<Pixels> padding = window.LayoutPadding(LayoutId);
        Bounds<Pixels> padded = Bounds<Pixels>.FromCorners(
            bounds.Origin + new Point<Pixels>(style.BorderWidths.Left.ToPixels(rem) + padding.Left, style.BorderWidths.Top.ToPixels(rem) + padding.Top),
            bounds.BottomRight - new Point<Pixels>(style.BorderWidths.Right.ToPixels(rem) + padding.Right, style.BorderWidths.Bottom.ToPixels(rem) + padding.Bottom));
        // The measured item's height defines every row: at max-content width (Rust), or port-only at the rows' width.
        Pixels? measureWidth = _measure switch
        {
            UniformListItemMeasure.MaxContent => null,
            UniformListItemMeasure.ListWidth => padded.Size.Width,
        };
        Size<Pixels> item = MeasureItem(measureWidth, new SizeOf<AvailableSpace>(AvailableSpace.MaxContent, AvailableSpace.MinContent), window, cx);
        state.ItemHeight = Pixels.Max(item.Height, new Pixels(1));
        state.ViewportHeight = padded.Size.Height;
        state.ApplyDeferredScroll();
        state.Clamp();
        // The base handle describes every row without listing them (Rust's set_uniform_children), then applies its
        // own scroll requests like a tracked div's handle.
        ScrollHandle baseHandle = state.BaseHandle;
        baseHandle.SetUniformChildren(new UniformChildBounds(new Bounds<Pixels>(padded.Origin, new Size<Pixels>(padded.Size.Width, state.ItemHeight)),
            _itemCount, padding.Top, padded.Size.Height));
        baseHandle.Bounds = bounds;
        baseHandle.Overflow = new PointOf<Overflow>(style.Overflow.X, style.Overflow.Y);
        baseHandle.ScrollToActiveItem();
        state.Clamp();
        baseHandle.MaxOffset = new Size<Pixels>(Pixels.Zero, Pixels.Max(Pixels.Zero, (state.ItemHeight * _itemCount) - state.ViewportHeight));
        baseHandle.Update(new Point<Pixels>(Pixels.Zero, -state.ScrollTop));

        int first = Math.Max(0, (int)MathF.Floor((state.ScrollTop - padding.Top) / state.ItemHeight));
        int last = Math.Min(_itemCount, (int)MathF.Ceiling((state.ScrollTop + padded.Size.Height) / state.ItemHeight));
        if (last <= first)
        {
            return;
        }
        bool pushed = window.PushContentMask(new ContentMask<Pixels>(bounds));
        try
        {
            int index = first;
            foreach (IIntoElement into in _renderItems(new Range(first, last), window, cx))
            {
                Element element = into.IntoElement();
                var origin = new Point<Pixels>(padded.Origin.X, padded.Origin.Y + (state.ItemHeight * index) - state.ScrollTop);
                element.LayoutAsRoot(new SizeOf<AvailableSpace>(AvailableSpace.Definite(padded.Size.Width), AvailableSpace.Definite(state.ItemHeight)), window, cx);
                element.PrepaintAt(origin, window, cx);
                _items.Add((element, index));
                index++;
            }
        }
        finally
        {
            if (pushed)
            {
                window.PopContentMask();
            }
        }
    }

    protected override void Paint(GlobalElementId? id, Bounds<Pixels> bounds, Window window, App cx)
    {
        // Port-only Window.KeepFocusedInputVisible: a focused input in a row knows this list scrolls it.
        bool pushedReveal = window.TracksRevealScrollContainers;
        int revealParent = pushedReveal ? window.PushRevealScrollContainer(_state!, bounds) : -1;
        bool pushed = window.PushContentMask(new ContentMask<Pixels>(bounds));
        try
        {
            foreach ((Element element, _) in _items)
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
            UniformListScrollHandle state = _state!;
            window.OnMouseEvent<ScrollWheelEvent>((e, phase, w, app) =>
            {
                if (phase != DispatchPhase.Bubble || !hitbox.ShouldHandleScroll(w))
                {
                    return;
                }
                Pixels before = state.ScrollTop;
                state.ScrollTop -= e.Delta.PixelDelta(state.ItemHeight).Y;
                state.Clamp();
                if (state.ScrollTop != before)
                {
                    w.Refresh();
                    w.StopPropagation();
                }
            });
        }
    }
}
