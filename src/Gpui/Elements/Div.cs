namespace Gpui;

/// <summary>Cross-frame state for an interactive div.</summary>
internal sealed class InteractiveState
{
    public bool Hovered;
    public bool Pressed;
    // Whether the group this div's group hover style names was hovered at the last mouse move (GPUI's
    // ElementHoverState.group): the style falls back to it where that group isn't being painted around it.
    public bool GroupHovered;
    public Point<Pixels> ScrollOffset;
    public Size<Pixels> ContentSize;
    public Point<Pixels>? DragStart;
    // The press a click is waiting to complete; kept across frames (GPUI's pending_mouse_down).
    public MouseDownEvent? PendingClick;
    // The focus generation at which Enter/Space went down on the focused element (GPUI's pending_keyboard_down).
    public ulong? PendingKeyboardDown;
    public bool TooltipPending;
    public int TooltipGeneration;
    public bool TooltipHidePending;
    public int TooltipHideGeneration;
    // A long press showed the tooltip: it stays until the touch ends (Rust's long_press_tooltip_active).
    public bool LongPressTooltipActive;
}

/// <summary>
/// The workhorse container: a styled flexbox/block box with children, mouse and keyboard
/// handlers, hover/active styles, focus and scrolling. Create with <see cref="Elements.Div"/>.
/// </summary>
public partial class Div : Element, IStyled
{
    private readonly List<Element> _children = [];
    private readonly List<LayoutId> _childLayouts = [];
    private ElementId? _id;
    private StyleRefinement? _hoverStyle;
    private StyleRefinement? _activeStyle;
    private StyleRefinement? _focusStyle;
    private StyleRefinement? _inFocusStyle;
    private StyleRefinement? _focusVisibleStyle;
    private List<Action<ClickEvent, Window, App>>? _clickListeners;
    private List<Action<ClickEvent, Window, App>>? _auxClickListeners;
    private List<(MouseButton Button, Action<MouseDownEvent, Window, App> Handler)>? _mouseDownListeners;
    private List<(MouseButton Button, Action<MouseUpEvent, Window, App> Handler)>? _mouseUpListeners;
    private List<Action<MouseMoveEvent, Window, App>>? _mouseMoveListeners;
    private List<Action<ScrollWheelEvent, Window, App>>? _scrollListeners;
    private List<Action<KeyDownEvent, Window, App>>? _keyDownListeners;
    private List<Action<KeyUpEvent, Window, App>>? _keyUpListeners;
    private List<Action<Window, App>>? _actionRegistrations;
    private Action<bool, Window, App>? _hoverListener;
    private FocusHandle? _focusHandle;
    private KeyContext? _keyContext;
    private bool _occlude;
    // Listeners added by the less common registration helpers (Div.Listeners.cs), run during paint.
    private List<Action<Hitbox, Window>>? _extraMouseRegistrations;
    private List<Action<Window>>? _extraKeyRegistrations;
    private IImageCacheProvider? _imageCacheProvider;
    private IImageCache? _imageCache;

    private Style _style;
    private Hitbox? _hitbox;
    private InteractiveState? _state;

    public StyleRefinement Style { get; } = new();

    public override ElementId? Id => _id;

    private SourceLocation? _sourceLocation;

    /// <summary>Where <c>Div()</c> was called (Rust's <c>#[track_caller]</c> location), for the inspector.</summary>
    public override SourceLocation? SourceLocation => _sourceLocation;

    /// <summary>Records where this div was built (set by <see cref="Elements.Div(string, int)"/>).</summary>
    public Div WithSourceLocation(SourceLocation? location)
    {
        _sourceLocation = location;
        return this;
    }

    /// <summary>
    /// Makes images in this div's subtree load through the cache <paramref name="provider"/> gives,
    /// unless they name their own (GPUI's <c>Div::image_cache</c>).
    /// </summary>
    public Div ImageCache(IImageCacheProvider provider)
    {
        _imageCacheProvider = provider;
        return this;
    }

    /// <summary>Makes images in this div's subtree load through <paramref name="cache"/>.</summary>
    public Div ImageCache<TCache>(Entity<TCache> cache) where TCache : class, IImageCache =>
        ImageCache(new EntityImageCacheProvider<TCache>(cache));

    private ScrollHandle? _scrollHandle;
    private ScrollAnchor? _scrollAnchor;

    /// <summary>Shares this div's scroll offset with <paramref name="handle"/> (GPUI's <c>track_scroll</c>). The div needs an id.</summary>
    public Div TrackScroll(ScrollHandle handle)
    {
        _scrollHandle = handle;
        return this;
    }

    /// <summary>Makes this div the element <paramref name="anchor"/> scrolls its ancestor to (GPUI's <c>anchor_scroll</c>).</summary>
    public Div AnchorScroll(ScrollAnchor? anchor)
    {
        _scrollAnchor = anchor;
        return this;
    }

    // The children's bounds handed to a tracked scroll handle, reused across frames.
    [ThreadStatic]
    private static List<Bounds<Pixels>>? t_childBounds;

    protected override void Reset()
    {
        base.Reset();
        _sourceLocation = null;
        _scrollHandle = null;
        _scrollAnchor = null;
        _children.Clear();
        _childLayouts.Clear();
        _id = null;
        _imageCacheProvider = null;
        _imageCache = null;
        _hoverStyle = null;
        _activeStyle = null;
        _focusStyle = null;
        _inFocusStyle = null;
        _focusVisibleStyle = null;
        _clickListeners = null;
        _auxClickListeners = null;
        _blockMouseExceptScroll = false;
        _prepaintOrder = null;
        _mouseDownListeners = null;
        _mouseUpListeners = null;
        _mouseMoveListeners = null;
        _scrollListeners = null;
        _keyDownListeners = null;
        _keyUpListeners = null;
        _extraMouseRegistrations = null;
        _extraKeyRegistrations = null;
        _actionRegistrations = null;
        _hoverListener = null;
        _focusHandle = null;
        _keyContext = null;
        _occlude = false;
        // _style is rebuilt in full by RequestLayout (ComputeStyle); zeroing the large struct here was measurable.
        _hitbox = null;
        _state = null;
        ResetInteractions();
        ResetOutsideListeners();
        ResetAccessibility();
        Style.Reset();
    }

    internal override void ReturnToPool()
    {
        // Subclasses aren't pooled as Div.
        if (GetType() == typeof(Div))
        {
            Reset();
            ElementArena.Pool<Div>.Items.Push(this);
        }
    }

    public Div WithId(ElementId id)
    {
        _id = id;
        return this;
    }

    public Div Child(IIntoElement child)
    {
        _children.Add(child.IntoElement());
        return this;
    }

    public Div Child(string text)
    {
        _children.Add(TextElement.Create(text));
        return this;
    }

    public Div Children(IEnumerable<IIntoElement> children)
    {
        foreach (IIntoElement child in children)
        {
            _children.Add(child.IntoElement());
        }
        return this;
    }

    public Div Children(params ReadOnlySpan<IIntoElement> children)
    {
        foreach (IIntoElement child in children)
        {
            _children.Add(child.IntoElement());
        }
        return this;
    }

    /// <summary>Applies <paramref name="f"/> only if <paramref name="condition"/> holds.</summary>
    public Div When(bool condition, Func<Div, Div> f) => condition ? f(this) : this;

    public Div Hover(Action<StyleRefinement> refine)
    {
        refine(_hoverStyle ??= new StyleRefinement());
        return this;
    }

    /// <summary>Style while the mouse is pressed on this element. Requires an id.</summary>
    public Div Active(Action<StyleRefinement> refine)
    {
        refine(_activeStyle ??= new StyleRefinement());
        return this;
    }

    public Div Focus(Action<StyleRefinement> refine)
    {
        refine(_focusStyle ??= new StyleRefinement());
        return this;
    }

    /// <summary>Style while this element or a descendant is focused. Requires <see cref="TrackFocus"/>.</summary>
    public Div InFocus(Action<StyleRefinement> refine)
    {
        refine(_inFocusStyle ??= new StyleRefinement());
        return this;
    }

    /// <summary>Style while focused through the keyboard (like CSS <c>:focus-visible</c>). Requires <see cref="TrackFocus"/>.</summary>
    public Div FocusVisible(Action<StyleRefinement> refine)
    {
        refine(_focusVisibleStyle ??= new StyleRefinement());
        return this;
    }

    public Div OnClick(Action<ClickEvent, Window, App> handler)
    {
        (_clickListeners ??= []).Add(handler);
        return this;
    }

    public Div OnMouseDown(MouseButton button, Action<MouseDownEvent, Window, App> handler)
    {
        (_mouseDownListeners ??= []).Add((button, handler));
        return this;
    }

    public Div OnMouseUp(MouseButton button, Action<MouseUpEvent, Window, App> handler)
    {
        (_mouseUpListeners ??= []).Add((button, handler));
        return this;
    }

    public Div OnMouseMove(Action<MouseMoveEvent, Window, App> handler)
    {
        (_mouseMoveListeners ??= []).Add(handler);
        return this;
    }

    public Div OnScrollWheel(Action<ScrollWheelEvent, Window, App> handler)
    {
        (_scrollListeners ??= []).Add(handler);
        return this;
    }

    public Div OnHover(Action<bool, Window, App> handler)
    {
        _hoverListener = handler;
        return this;
    }

    public Div OnKeyDown(Action<KeyDownEvent, Window, App> handler)
    {
        (_keyDownListeners ??= []).Add(handler);
        return this;
    }

    public Div OnKeyUp(Action<KeyUpEvent, Window, App> handler)
    {
        (_keyUpListeners ??= []).Add(handler);
        return this;
    }

    /// <summary>
    /// Handles <typeparamref name="TAction"/> in the bubble phase (Rust's <c>on_action</c>). The handler takes the
    /// action unless it calls <c>cx.Propagate()</c>, which passes it on to handlers higher in the tree.
    /// </summary>
    public Div OnAction<TAction>(Action<TAction, Window, App> handler) where TAction : IAction
    {
        (_actionRegistrations ??= []).Add((window, _) => window.OnAction(handler));
        return this;
    }

    /// <summary>
    /// Handles <typeparamref name="TAction"/> in the capture phase, root first, before any bubble handler (Rust's
    /// <c>capture_action</c>). The action goes on unless the handler calls <c>cx.StopPropagation()</c>.
    /// </summary>
    public Div CaptureAction<TAction>(Action<TAction, Window, App> handler) where TAction : IAction
    {
        (_actionRegistrations ??= []).Add((window, _) => window.CaptureAction(handler));
        return this;
    }

    public Div TrackFocus(FocusHandle handle)
    {
        _focusHandle = handle;
        return this;
    }

    public Div KeyContext(KeyContext context)
    {
        _keyContext = context;
        return this;
    }

    /// <summary>Blocks mouse interaction with elements behind this one.</summary>
    public Div Occlude()
    {
        _occlude = true;
        return this;
    }

    private bool _blockMouseExceptScroll;
    private Func<Window, App, IReadOnlyList<int>>? _prepaintOrder;

    /// <summary>
    /// Blocks mouse interaction with elements behind this one, except scrolling (GPUI's <c>block_mouse_except_scroll</c>):
    /// prefer it to <see cref="Occlude"/> so scrollable content behind still scrolls.
    /// </summary>
    public Div BlockMouseExceptScroll()
    {
        _blockMouseExceptScroll = true;
        return this;
    }

    /// <summary>Called for completed right, middle and navigation button clicks (GPUI's <c>on_aux_click</c>). The div needs an id.</summary>
    public Div OnAuxClick(Action<ClickEvent, Window, App> handler)
    {
        (_auxClickListeners ??= []).Add(handler);
        return this;
    }

    /// <summary>
    /// Prepaints the children in the order <paramref name="order"/> returns at prepaint time, each index once (GPUI's
    /// <c>with_dynamic_prepaint_order</c>), e.g. so a child whose prepaint scrolls goes before one that reads the scroll.
    /// </summary>
    public Div WithDynamicPrepaintOrder(Func<Window, App, IReadOnlyList<int>> order)
    {
        _prepaintOrder = order;
        return this;
    }

    private bool IsInteractive =>
        _clickListeners is not null || _auxClickListeners is not null || _blockMouseExceptScroll || _mouseDownListeners is not null || _mouseUpListeners is not null || _mouseMoveListeners is not null
        || _scrollListeners is not null || _hoverStyle is not null || _activeStyle is not null || _hoverListener is not null
        || _focusHandle is not null || _occlude || Style.MouseCursor is not null || HasExtendedInteractivity
        || _extraMouseRegistrations is not null
        || HasOutsideListeners;

    /// <summary>
    /// Lets subclasses (<see cref="Img"/>, <see cref="Svg"/>) adjust the computed style before layout,
    /// e.g. to size to intrinsic content, and add replacement children.
    /// </summary>
    protected virtual void RefineLayoutStyle(GlobalElementId? id, ref Style style, Window window, App cx)
    {
    }

    /// <summary>Lets subclasses paint content between the background and the children.</summary>
    protected virtual void PaintContent(Bounds<Pixels> bounds, in Style style, Window window, App cx)
    {
    }

    private bool IsScrollable => Style.OverflowX == Overflow.Scroll || Style.OverflowY == Overflow.Scroll;

    protected override LayoutId RequestLayout(GlobalElementId? id, Window window, App cx)
    {
        EnsureTabIndexFocusHandle(id, window);
        ApplyInspectorStyle(window);
        _state = id is { } gid && (IsInteractive || IsScrollable || _groupHoverStyle is not null) ? window.ElementState<InteractiveState>(gid) : null;
        ComputeStyle(window, ref _style, StylePhase.Layout);
        RefineLayoutStyle(id, ref _style, window, cx);
        IsStickyPositioned = _style.Position == Position.Sticky;

        _childLayouts.Clear();
        bool pushedText = window.PushTextStyle(_style.Text);
        // Provided once per frame, during layout (GPUI provides it in each phase).
        _imageCache = _imageCacheProvider?.Provide(window, cx);
        bool pushedCache = window.PushImageCache(_imageCache);
        try
        {
            _hasStickyChildren = false;
            foreach (Element child in _children)
            {
                _childLayouts.Add(child.RequestLayoutInternal(window, cx));
                _hasStickyChildren |= child.IsSticky;
            }
        }
        finally
        {
            if (pushedCache)
            {
                window.PopImageCache();
            }
            if (pushedText)
            {
                window.PopTextStyle();
            }
        }
        return window.RequestLayout(_style, System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_childLayouts));
    }

    // Writes into the element's style field: Style is a large struct, and copying it out was a visible share of
    // a frame of many divs.
    private void ComputeStyle(Window window, ref Style style, StylePhase phase)
    {
        style = Gpui.Style.Default;
        style.Refine(Style);
        if (_focusHandle is not null)
        {
            if (_inFocusStyle is not null && _focusHandle.ContainsFocused(window))
            {
                style.Refine(_inFocusStyle);
            }
            if (_focusStyle is not null && _focusHandle.IsFocused(window))
            {
                style.Refine(_focusStyle);
            }
            if (_focusVisibleStyle is not null && _focusHandle.IsFocused(window) && window.LastInputWasKeyboard)
            {
                style.Refine(_focusVisibleStyle);
            }
        }
        if (_groupHoverStyle is { } groupHover && !window.App.HasActiveDrag && IsGroupHovered(groupHover.Group, window, phase))
        {
            style.Refine(groupHover.Style);
        }
        // The hover state is what the last paint's hit test saw; a key press since suppresses it until the pointer
        // moves, as `Hitbox.IsHovered` does (upstream #948: layout-time styles such as the text color too).
        if (_hoverStyle is not null && _state is { Hovered: true } && !window.LastInputWasKeyboard)
        {
            style.Refine(_hoverStyle);
        }
        if (_activeStyle is not null && _state is { Pressed: true })
        {
            style.Refine(_activeStyle);
        }
    }

    /// <summary>
    /// Whether the group a group hover style names is hovered (part of GPUI's <c>compute_style_internal</c>):
    /// while painting, the innermost such group around this div; otherwise, or with no such group (a group
    /// styling itself), what this div's mouse listener last saw, kept in its element state.
    /// </summary>
    private bool IsGroupHovered(string group, Window window, StylePhase phase) => phase switch
    {
        StylePhase.Paint when window.StyleFromGroup(group) is { } hitbox => hitbox.IsHovered(window),
        StylePhase.Paint or StylePhase.Layout => _state is { GroupHovered: true } && !window.LastInputWasKeyboard,
    };

    private enum StylePhase
    {
        /// <summary>Request layout and prepaint: no groups are being painted.</summary>
        Layout,
        /// <summary>Paint: groups painted around this div are known.</summary>
        Paint,
    }

    protected override void Prepaint(GlobalElementId? id, Bounds<Pixels> bounds, Window window, App cx)
    {
        UpdateInspectorBounds(bounds, window);
        // GPUI's `should_insert_hitbox`: interactive and scrolling divs, divs with a group hover style, and every div
        // while the inspector picks (so it can be picked).
        bool ownHoverMatters = IsInteractive || IsScrollable || window.IsInspectorPicking;
        _hitbox = ownHoverMatters || _groupHoverStyle is not null
            ? window.InsertHitbox(bounds, _occlude ? HitboxBehavior.BlockMouse : _blockMouseExceptScroll ? HitboxBehavior.BlockMouseExceptScroll : HitboxBehavior.Normal,
                // A group hover style follows the group's hitbox, not this one: entering or leaving it redraws nothing.
                ownHoverMatters ? HitboxHoverRedraw.Owner : HitboxHoverRedraw.None, id)
            : null;
        if (_hitbox is { } inserted)
        {
            window.InsertInspectorHitbox(inserted.Id, InspectorId);
        }

        ContentMask<Pixels>? mask = _style.OverflowMask(bounds, window.RemSize);
        _scrollAnchor?.Update(bounds.Origin, window);
        bool scrollToBottom = false;
        if (_scrollHandle is { } scrollHandle)
        {
            // Rust's Div::prepaint hands the handle its children's bounds (before this div's scroll).
            List<Bounds<Pixels>> children = t_childBounds ??= [];
            children.Clear();
            foreach (LayoutId child in _childLayouts)
            {
                children.Add(window.LayoutBounds(child));
            }
            scrollHandle.SetChildren(children);
            if (_state is not null && IsScrollable)
            {
                // Scrolling to an item needs this frame's bounds and overflow (Rust's clamp_scroll_position).
                scrollHandle.Overflow = new PointOf<Overflow>(_style.Overflow.X, _style.Overflow.Y);
                scrollHandle.Bounds = bounds;
                scrollToBottom = scrollHandle.TakeScrollToBottom();
                scrollHandle.ScrollToActiveItem();
            }
        }
        if (_state is not null && _scrollHandle is { } handle)
        {
            _state.ScrollOffset = handle.Offset;
        }
        Point<Pixels> scroll = _state?.ScrollOffset ?? default;
        if (_state is not null && IsScrollable)
        {
            _state.ContentSize = ScrollContentSize(bounds, window);
            // Clamp in case content shrank.
            Point<Pixels> max = MaxScroll(bounds);
            scroll = scroll.Clamp(new Point<Pixels>(-max.X, -max.Y), default);
            if (scrollToBottom)
            {
                scroll = new Point<Pixels>(scroll.X, -max.Y);
            }
            _state.ScrollOffset = scroll;
            if (_scrollHandle is { } tracked)
            {
                tracked.Update(scroll);
                tracked.Bounds = bounds;
                tracked.MaxOffset = new Size<Pixels>(max.X, max.Y);
            }
        }
        // Port-only sticky positioning: children see the nearest scrollport (this div's padding box when it scrolls)
        // and their containing block (this div's content box; none inside a scroll container's own content).
        Bounds<Pixels>? savedScrollport = window.StickyScrollport, savedContainingBlock = window.StickyContainingBlock;
        if (IsScrollable)
        {
            window.StickyScrollport = PaddingBox(bounds, window);
        }
        window.StickyContainingBlock = _hasStickyChildren && !IsScrollable ? ContentBox(bounds, window) : null;
        bool pushedMask = window.PushContentMask(mask);
        bool pushedOffset = window.PushElementOffset(scroll);
        // Children see this div's text style during prepaint too (custom elements shape text there).
        bool pushedText = window.PushTextStyle(_style.Text);
        // Cached views inside compare the groups around them with the ones they were painted in.
        bool pushedGroup = _group is not null && _hitbox is not null;
        if (pushedGroup)
        {
            window.PushPrepaintGroup(_group!, _hitbox!.Value);
        }
        bool pushedCache = window.PushImageCache(_imageCache);
        try
        {
            if (_prepaintOrder is { } order)
            {
                // Rust's with_dynamic_prepaint_order: children prepaint in the order the function gives.
                foreach (int index in order(window, cx))
                {
                    if (index >= 0 && index < _children.Count)
                    {
                        _children[index].PrepaintInternal(window, cx);
                    }
                }
            }
            else if (_hasStickyChildren)
            {
                // Port-only: sticky children are positioned, so they go after their in-flow siblings (CSS paint
                // order), and their hitboxes are on top of the content scrolling under them.
                PrepaintChildren(window, cx, sticky: false);
                PrepaintChildren(window, cx, sticky: true);
            }
            else
            {
                foreach (Element child in _children)
                {
                    child.PrepaintInternal(window, cx);
                }
            }
        }
        finally
        {
            window.StickyScrollport = savedScrollport;
            window.StickyContainingBlock = savedContainingBlock;
            if (pushedCache)
            {
                window.PopImageCache();
            }
            if (pushedGroup)
            {
                window.PopPrepaintGroup();
            }
            if (pushedText)
            {
                window.PopTextStyle();
            }
            if (pushedOffset)
            {
                window.PopElementOffset();
            }
            if (pushedMask)
            {
                window.PopContentMask();
            }
        }
    }

    private bool _hasStickyChildren;

    private void PrepaintChildren(Window window, App cx, bool sticky)
    {
        foreach (Element child in _children)
        {
            if (child.IsSticky == sticky)
            {
                child.PrepaintInternal(window, cx);
            }
        }
    }

    private void PaintChildren(Window window, App cx, bool sticky)
    {
        foreach (Element child in _children)
        {
            if (child.IsSticky == sticky)
            {
                child.PaintInternal(window, cx);
            }
        }
    }

    private Bounds<Pixels> PaddingBox(Bounds<Pixels> bounds, Window window)
    {
        Pixels rem = window.RemSize;
        Edges<AbsoluteLength> border = _style.BorderWidths;
        return Bounds<Pixels>.FromCorners(
            new Point<Pixels>(bounds.Origin.X + border.Left.ToPixels(rem), bounds.Origin.Y + border.Top.ToPixels(rem)),
            new Point<Pixels>(bounds.BottomRight.X - border.Right.ToPixels(rem), bounds.BottomRight.Y - border.Bottom.ToPixels(rem)));
    }

    private Bounds<Pixels> ContentBox(Bounds<Pixels> bounds, Window window)
    {
        Bounds<Pixels> box = PaddingBox(bounds, window);
        Edges<Pixels> padding = window.LayoutPadding(LayoutId);
        return Bounds<Pixels>.FromCorners(
            new Point<Pixels>(box.Origin.X + padding.Left, box.Origin.Y + padding.Top),
            new Point<Pixels>(box.BottomRight.X - padding.Right, box.BottomRight.Y - padding.Bottom));
    }

    /// <summary>
    /// Port-only CSS <c>position: sticky</c>: the offset that keeps this div's border box inside the nearest scrollport
    /// shrunk by its insets (top/left win over bottom/right), without leaving its containing block.
    /// </summary>
    private protected override Point<Pixels> StickyOffset(Bounds<Pixels> bounds, Window window)
    {
        if (window.StickyScrollport is not { } port)
        {
            return default;
        }
        Bounds<Pixels>? block = window.StickyContainingBlock;
        float dx = StickyAxis(bounds.Origin.X.Value, bounds.BottomRight.X.Value, port.Origin.X.Value, port.BottomRight.X.Value,
            port.Size.Width, _style.Inset.Left, _style.Inset.Right, block?.Origin.X.Value, block?.BottomRight.X.Value, window.RemSize);
        float dy = StickyAxis(bounds.Origin.Y.Value, bounds.BottomRight.Y.Value, port.Origin.Y.Value, port.BottomRight.Y.Value,
            port.Size.Height, _style.Inset.Top, _style.Inset.Bottom, block?.Origin.Y.Value, block?.BottomRight.Y.Value, window.RemSize);
        return new Point<Pixels>(dx, dy);
    }

    private static float StickyAxis(float start, float end, float portStart, float portEnd, Pixels portSize,
        Length startInset, Length endInset, float? blockStart, float? blockEnd, Pixels rem)
    {
        float delta = 0;
        if (endInset.Kind == LengthKind.Definite)
        {
            float limit = portEnd - endInset.Definite.ToPixels(portSize, rem).Value;
            if (end > limit)
            {
                delta = limit - end;
                if (blockStart is { } min)
                {
                    delta = MathF.Max(delta, MathF.Min(0, min - start));
                }
            }
        }
        if (startInset.Kind == LengthKind.Definite)
        {
            float limit = portStart + startInset.Definite.ToPixels(portSize, rem).Value;
            if (start + delta < limit)
            {
                delta = limit - start;
                if (blockEnd is { } max)
                {
                    delta = MathF.Min(delta, MathF.Max(0, max - end));
                }
            }
        }
        return delta;
    }

    /// <summary>
    /// What a scrollable div scrolls over, as in Rust's <c>Div::prepaint</c>: the union of its children's layout
    /// bounds (zero-sized children included, unlike Taffy's content size), plus its padding; its own size when it
    /// has no children.
    /// </summary>
    private Size<Pixels> ScrollContentSize(Bounds<Pixels> bounds, Window window)
    {
        if (_childLayouts.Count == 0)
        {
            return bounds.Size;
        }
        Size<Pixels> children = ChildrenSize(bounds, window);
        Edges<Pixels> padding = window.LayoutPadding(LayoutId);
        return new Size<Pixels>(children.Width + padding.Left + padding.Right, children.Height + padding.Top + padding.Bottom);
    }

    /// <summary>
    /// For the inspector's selected element: replaces the base style with the inspector's (edited) copy, or records
    /// a copy for it to edit (GPUI's <c>Interactivity::request_layout</c>).
    /// </summary>
    private void ApplyInspectorStyle(Window window)
    {
        if (InspectorId is null)
        {
            return;
        }
        window.WithInspectorState(InspectorId, (ref DivInspectorState? state, Window _) =>
        {
            if (state is not null)
            {
                Style.Reset();
                Style.Refine(state.BaseStyle);
            }
            else
            {
                var copy = new StyleRefinement();
                copy.Refine(Style);
                state = new DivInspectorState { BaseStyle = copy };
            }
            return true;
        });
    }

    /// <summary>Reports bounds and children's size to the inspector state of the selected element (GPUI's <c>Interactivity::prepaint</c>).</summary>
    private void UpdateInspectorBounds(Bounds<Pixels> bounds, Window window)
    {
        if (InspectorId is not null)
        {
            // Separate, so the closure over `bounds` is only allocated for the inspected element.
            UpdateInspectorBoundsCore(bounds, window);
        }
    }

    private void UpdateInspectorBoundsCore(Bounds<Pixels> bounds, Window window)
    {
        window.WithInspectorState(InspectorId, (ref DivInspectorState? state, Window w) =>
        {
            if (state is not null)
            {
                state.Bounds = bounds;
                state.ContentSize = ChildrenSize(bounds, w);
            }
            return true;
        });
    }

    /// <summary>The union of the children's layout bounds, or the div's own size without children (Rust's <c>content_size</c>).</summary>
    private Size<Pixels> ChildrenSize(Bounds<Pixels> bounds, Window window)
    {
        if (_childLayouts.Count == 0)
        {
            return bounds.Size;
        }
        float minX = float.MaxValue, minY = float.MaxValue, maxX = 0, maxY = 0;
        foreach (LayoutId child in _childLayouts)
        {
            Bounds<Pixels> childBounds = window.LayoutBounds(child);
            minX = MathF.Min(minX, childBounds.Origin.X.Value);
            minY = MathF.Min(minY, childBounds.Origin.Y.Value);
            maxX = MathF.Max(maxX, childBounds.Origin.X.Value + childBounds.Size.Width.Value);
            maxY = MathF.Max(maxY, childBounds.Origin.Y.Value + childBounds.Size.Height.Value);
        }
        return new Size<Pixels>(maxX - minX, maxY - minY);
    }

    private Point<Pixels> MaxScroll(Bounds<Pixels> bounds)
    {
        Size<Pixels> content = _state?.ContentSize ?? default;
        // Rounded to hundredths like Rust's `scroll_extent`, so layout float noise doesn't make a div scrollable.
        return new Point<Pixels>(
            Pixels.Max(MathF.Round((content.Width - bounds.Size.Width).Value * 100) / 100, 0),
            Pixels.Max(MathF.Round((content.Height - bounds.Size.Height).Value * 100) / 100, 0));
    }

    protected override void Paint(GlobalElementId? id, Bounds<Pixels> bounds, Window window, App cx)
    {
        if (HasPaintTimeStyles)
        {
            // Group hover/active and drag-over depend on this frame's hit test, like GPUI's paint-time style,
            // which is computed before a hidden element is skipped.
            ComputeStyle(window, ref _style, StylePhase.Paint);
            RefinePaintTimeStyle(ref _style, window, cx);
        }
        if (_style.Display == Display.None || _style.Visibility == Visibility.Hidden)
        {
            return;
        }
        bool pushedNode = _focusHandle is not null || _keyContext is not null || _keyDownListeners is not null || _keyUpListeners is not null || _actionRegistrations is not null || _extraKeyRegistrations is not null;
        if (pushedNode)
        {
            window.PushDispatchNode(_keyContext, _focusHandle);
            RegisterKeyListeners(window, cx);
            RegisterKeyboardClick(bounds, window);
        }
        if (_tabGroup)
        {
            window.BeginTabGroup(_tabIndex ?? 0);
        }
        if (_focusHandle is not null)
        {
            window.InsertTabStop(_focusHandle);
        }
        bool pushedGroup = _group is not null && _hitbox is not null;
        if (pushedGroup)
        {
            window.PushGroupHitbox(_group!, _hitbox!.Value);
        }
        if (_groupHoverStyle is { } groupHover && _state is { } groupState && window.GroupHitbox(groupHover.Group) is { } groupHitbox)
        {
            RegisterGroupHoverListener(groupState, groupHitbox, window);
        }
        bool pushedOpacity = window.PushElementOpacity(_style.Opacity);
        bool pushedTransform = false;
        bool pushedEffect = false;
        try
        {
            if (_hitbox is { } hitbox)
            {
                RegisterMouseListeners(hitbox, bounds, window);
                RegisterExtendedMouseListeners(hitbox, window);
                if (_extraMouseRegistrations is { } extra)
                {
                    foreach (Action<Hitbox, Window> register in extra)
                    {
                        register(hitbox, window);
                    }
                }
                RegisterOutsideListeners(hitbox, window);
                if (_style.MouseCursor is { } cursor)
                {
                    window.SetCursorStyle(cursor, hitbox);
                }
            }
            // Port-only: CSS-like transforms paint the element and its subtree transformed (hitboxes stay put).
            pushedTransform = _style.Transform is { IsIdentity: false } transform && window.PushPaintTransform(transform.ToMatrix(bounds));
            if (_style.BackdropFilter is { } backdrop)
            {
                // Port-only CSS backdrop-filter: under everything the element paints, read from its parent's drawing.
                window.PaintBackdropFilter(bounds, Radii(bounds, window), backdrop);
            }
            // Port-only CSS filter: the element (shadows, background, children, border) drawn offscreen and filtered.
            if (_style.Filter is not null || _style.MaskLayers is { Length: > 0 })
            {
                window.PushEffectLayer(_style.Filter);
                pushedEffect = true;
            }
            PaintBackground(bounds, window, out Corners<Pixels> radii);
            ContentMask<Pixels>? mask = _style.OverflowMask(bounds, window.RemSize);
            bool pushedMask = window.PushContentMask(mask);
            bool pushedText = window.PushTextStyle(_style.Text);
            bool pushedCache = window.PushImageCache(_imageCache);
            // Port-only Window.KeepFocusedInputVisible: a focused input painted inside knows this div scrolls it.
            bool pushedReveal = window.TracksRevealScrollContainers && _state is not null && IsScrollable;
            int revealParent = pushedReveal
                ? window.PushRevealScrollContainer(_state!, _scrollHandle, bounds, MaxScroll(bounds), _style.Overflow.X == Overflow.Scroll, _style.Overflow.Y == Overflow.Scroll)
                : -1;
            try
            {
                PaintContent(bounds, _style, window, cx);
                if (_hasStickyChildren)
                {
                    PaintChildren(window, cx, sticky: false);
                    PaintChildren(window, cx, sticky: true);
                }
                else
                {
                    foreach (Element child in _children)
                    {
                        child.PaintInternal(window, cx);
                    }
                }
            }
            finally
            {
                if (pushedReveal)
                {
                    window.PopRevealScrollContainer(revealParent);
                }
                if (pushedCache)
                {
                    window.PopImageCache();
                }
                if (pushedText)
                {
                    window.PopTextStyle();
                }
                if (pushedMask)
                {
                    window.PopContentMask();
                }
            }
            PaintBorder(bounds, radii, window);
            if (_style.MaskLayers is { Length: > 0 } maskLayers)
            {
                // Port-only CSS mask-image: the layers' alpha masks everything the element painted.
                window.BeginEffectMask();
                window.PaintBackgroundLayers(maskLayers, bounds, BorderWidthsInPixels(window.RemSize), window.LayoutPadding(LayoutId), radii, cx);
                window.EndEffectMask();
            }
        }
        finally
        {
            if (pushedEffect)
            {
                window.PopEffect();
            }
            if (pushedTransform)
            {
                window.PopPaintTransform();
            }
            if (pushedOpacity)
            {
                window.PopElementOpacity();
            }
            if (pushedGroup)
            {
                window.PopGroupHitbox(_group!);
            }
            if (_tabGroup)
            {
                window.EndTabGroup();
            }
        }
        if (pushedNode)
        {
            window.PopDispatchNode();
        }
    }

    /// <summary>Shadows and background: the part of Rust's <c>Style::paint</c> before the children.</summary>
    private void PaintBackground(Bounds<Pixels> bounds, Window window, out Corners<Pixels> radii)
    {
        ref Style style = ref _style;
        // Rust's Style::paint: debug_below turns outlines on for this subtree (DebugBelow global, cleared after the border).
        if (style.DebugBelow)
        {
            window.App.DebugBelow = true;
        }
        if (style.Debug || window.App.DebugBelow)
        {
            window.PaintQuad(PaintQuad.Outline(bounds, Hsla.Red));
        }
        Pixels rem = window.RemSize;
        radii = Radii(bounds, window);
        if (style.BoxShadow is { Length: > 0 } shadows)
        {
            window.PaintDropShadows(bounds, radii, shadows);
        }
        if (style.Background is { IsTransparent: false } background)
        {
            window.PaintQuad(new PaintQuad(bounds, radii, background, default, default, style.BorderStyle));
        }
        if (style.BackgroundLayers is { Length: > 0 } layers)
        {
            // Port-only CSS background layers, between the color and inset shadows as CSS paints them.
            window.PaintBackgroundLayers(layers, bounds, BorderWidthsInPixels(rem), window.LayoutPadding(LayoutId), radii, window.App);
        }
        if (style.BoxShadow is { Length: > 0 } inset)
        {
            window.PaintInsetShadows(bounds, radii, inset);
        }
    }

    private Corners<Pixels> Radii(Bounds<Pixels> bounds, Window window)
    {
        Pixels rem = window.RemSize;
        Corners<AbsoluteLength> r = _style.CornerRadii;
        return new Corners<Pixels>(r.TopLeft.ToPixels(rem), r.TopRight.ToPixels(rem), r.BottomRight.ToPixels(rem), r.BottomLeft.ToPixels(rem))
            .ClampRadiiForQuadSize(bounds.Size);
    }

    private Edges<Pixels> BorderWidthsInPixels(Pixels rem)
    {
        Edges<AbsoluteLength> w = _style.BorderWidths;
        return new Edges<Pixels>(w.Top.ToPixels(rem), w.Right.ToPixels(rem), w.Bottom.ToPixels(rem), w.Left.ToPixels(rem));
    }

    /// <summary>The border: the part of Rust's <c>Style::paint</c> after the children.</summary>
    private void PaintBorder(Bounds<Pixels> bounds, Corners<Pixels> radii, Window window)
    {
        ref Style style = ref _style;
        if (style.BorderImage is { } borderImage && window.PaintBorderImage(borderImage, bounds, BorderWidthsInPixels(window.RemSize), window.App))
        {
            // Port-only: a loaded border image replaces the border.
        }
        else if (style.IsBorderVisible)
        {
            Pixels rem = window.RemSize;
            Edges<AbsoluteLength> w = style.BorderWidths;
            var widths = new Edges<Pixels>(w.Top.ToPixels(rem), w.Right.ToPixels(rem), w.Bottom.ToPixels(rem), w.Left.ToPixels(rem));
            Hsla color = style.BorderColor ?? default;
            window.PaintQuad(new PaintQuad(bounds, radii, color with { A = 0 }, widths, color, style.BorderStyle) { BorderColors = style.BorderSideColors });
        }
        if (style.DebugBelow)
        {
            window.App.DebugBelow = false;
        }
    }

    /// <summary>Keeps <see cref="InteractiveState.GroupHovered"/> up to date (GPUI's group hover listener in <c>paint_mouse_listeners</c>).</summary>
    private static void RegisterGroupHoverListener(InteractiveState state, Hitbox groupHitbox, Window window)
    {
        EntityId? currentView = window.CurrentView;
        window.OnMouseEvent<MouseMoveEvent>((_, phase, w, cx) =>
        {
            bool hovered = groupHitbox.IsHovered(w);
            if (phase != DispatchPhase.Capture || hovered == state.GroupHovered)
            {
                return;
            }
            state.GroupHovered = hovered;
            if (currentView is { } view)
            {
                cx.Notify(view);
            }
            else
            {
                w.Refresh();
            }
        });
    }

    private void RegisterMouseListeners(Hitbox hitbox, Bounds<Pixels> bounds, Window window)
    {
        InteractiveState? state = _state;
        bool hasHoverStyle = _hoverStyle is not null;
        Action<bool, Window, App>? hoverListener = _hoverListener;
        if (state is not null || hoverListener is not null)
        {
            // Like GPUI, a hover change notifies the view that painted this div, so cached views redraw.
            EntityId? currentView = window.CurrentView;
            bool wasHovered = state?.Hovered ?? hitbox.IsHovered(window);
            if (state is not null)
            {
                state.Hovered = hitbox.IsHovered(window);
                wasHovered = state.Hovered;
            }
            window.OnMouseEvent<MouseMoveEvent>((e, phase, w, cx) =>
            {
                if (phase != DispatchPhase.Capture)
                {
                    return;
                }
                bool hovered = hitbox.IsHovered(w);
                if (hovered == wasHovered)
                {
                    return;
                }
                wasHovered = hovered;
                if (state is not null)
                {
                    state.Hovered = hovered;
                }
                hoverListener?.Invoke(hovered, w, cx);
                if (hasHoverStyle)
                {
                    if (currentView is { } view)
                    {
                        cx.Notify(view);
                    }
                    else
                    {
                        w.Refresh();
                    }
                }
            });
        }

        if (_focusHandle is { } focusHandle)
        {
            // Registered before the element's own mouse-down listeners, as in GPUI, so it runs after them in
            // the bubble phase: a listener that stops propagation or prevents the default keeps the focus.
            window.OnMouseEvent<MouseDownEvent>((e, phase, w, _) =>
            {
                if (phase == DispatchPhase.Bubble && hitbox.IsHovered(w) && !w.DefaultPrevented)
                {
                    w.Focus(focusHandle);
                    // A focusable ancestor must not take the focus back (GPUI prevents the default).
                    w.PreventDefault();
                }
            });
        }

        if (_mouseDownListeners is { } downs)
        {
            window.OnMouseEvent<MouseDownEvent>((e, phase, w, cx) =>
            {
                if (phase == DispatchPhase.Bubble && hitbox.IsHovered(w))
                {
                    foreach (var (button, handler) in downs)
                    {
                        if (button == e.Button)
                        {
                            handler(e, w, cx);
                        }
                    }
                }
            });
        }
        if (_mouseUpListeners is { } ups)
        {
            window.OnMouseEvent<MouseUpEvent>((e, phase, w, cx) =>
            {
                if (phase == DispatchPhase.Bubble && hitbox.IsHovered(w))
                {
                    foreach (var (button, handler) in ups)
                    {
                        if (button == e.Button)
                        {
                            handler(e, w, cx);
                        }
                    }
                }
            });
        }
        if (_mouseMoveListeners is { } moves)
        {
            window.OnMouseEvent<MouseMoveEvent>((e, phase, w, cx) =>
            {
                if (phase == DispatchPhase.Bubble && hitbox.IsHovered(w))
                {
                    foreach (var handler in moves)
                    {
                        handler(e, w, cx);
                    }
                }
            });
        }

        List<Action<ClickEvent, Window, App>>? clicks = _clickListeners;
        List<Action<ClickEvent, Window, App>>? auxClicks = _auxClickListeners;
        bool hasClicks = clicks is not null || auxClicks is not null;
        bool hasActiveStyle = _activeStyle is not null;
        if (hasClicks || hasActiveStyle)
        {
            // Without an id there's no cross-frame state, so a frame drawn mid-press loses the click (as in GPUI).
            MouseDownEvent? localPending = null;
            window.OnMouseEvent<MouseDownEvent>((e, phase, w, cx) =>
            {
                // Non-primary buttons only start clicks for aux-click listeners (Rust's has_aux_click_listeners).
                if (phase != DispatchPhase.Bubble || (e.Button != MouseButton.Left && auxClicks is null) || !hitbox.IsHovered(w))
                {
                    return;
                }
                bool primary = e.Button == MouseButton.Left;
                if (state is not null)
                {
                    state.PendingClick = e;
                    if (hasClicks)
                    {
                        // GPUI redraws when a clickable element with an id is pressed and released (its
                        // `window.refresh()` doesn't re-render cached views, so this is an invalidation here).
                        w.Invalidate();
                    }
                }
                else
                {
                    localPending = e;
                }
                if (primary && state is not null && hasActiveStyle)
                {
                    state.Pressed = true;
                    w.Refresh();
                }
            });
            MouseDownEvent? capturedDown = null;
            window.OnMouseEvent<MouseUpEvent>((e, phase, w, cx) =>
            {
                if (phase == DispatchPhase.Capture)
                {
                    // Like GPUI, the pending press is taken in the capture phase, so it is cleared even when a
                    // listener stops propagation, and the click fires in the bubble phase (innermost first).
                    if (state is { Pressed: true })
                    {
                        state.Pressed = false;
                        w.Refresh();
                    }
                    MouseDownEvent? pendingDown = state is not null ? state.PendingClick : localPending;
                    if (state is not null)
                    {
                        if (state.PendingClick is not null && hasClicks)
                        {
                            w.Invalidate();
                        }
                        state.PendingClick = null;
                    }
                    localPending = null;
                    capturedDown = pendingDown is not null && hitbox.IsHovered(w) ? pendingDown : null;
                    return;
                }
                MouseDownEvent? captured = capturedDown;
                capturedDown = null;
                if (captured is { } down && !cx.HasActiveDrag)
                {
                    // The left button clicks; right, middle and navigation buttons aux-click (Rust's MouseUp bubble).
                    List<Action<ClickEvent, Window, App>>? listeners = down.Button == MouseButton.Left ? clicks : auxClicks;
                    if (listeners is not null)
                    {
                        var click = new ClickEvent(down, e);
                        foreach (var handler in listeners)
                        {
                            handler(click, w, cx);
                        }
                    }
                }
            });
        }

        List<Action<ScrollWheelEvent, Window, App>>? scrolls = _scrollListeners;
        bool scrollable = IsScrollable && state is not null;
        ScrollHandle? trackedScroll = _scrollHandle;
        if (scrolls is not null || scrollable)
        {
            bool scrollX = Style.OverflowX == Overflow.Scroll;
            bool scrollY = Style.OverflowY == Overflow.Scroll;
            window.OnMouseEvent<ScrollWheelEvent>((e, phase, w, cx) =>
            {
                if (phase != DispatchPhase.Bubble || !hitbox.ShouldHandleScroll(w))
                {
                    return;
                }
                if (scrolls is not null)
                {
                    foreach (var handler in scrolls)
                    {
                        handler(e, w, cx);
                    }
                }
                if (scrollable)
                {
                    Point<Pixels> delta = e.Delta.PixelDelta(w.TextStyle().LineHeightInPixels(w.RemSize));
                    Point<Pixels> max = MaxScroll(bounds);
                    Point<Pixels> old = state!.ScrollOffset;
                    var next = new Point<Pixels>(
                        scrollX ? Pixels.Min(Pixels.Max(old.X + delta.X, -max.X), 0) : old.X,
                        scrollY ? Pixels.Min(Pixels.Max(old.Y + delta.Y, -max.Y), 0) : old.Y);
                    if (next != old)
                    {
                        state.ScrollOffset = next;
                        trackedScroll?.Update(next);
                        w.Refresh();
                        w.StopPropagation();
                    }
                }
            });
        }
    }

    private void RegisterKeyListeners(Window window, App cx)
    {
        if (_extraKeyRegistrations is { } extra)
        {
            foreach (Action<Window> register in extra)
            {
                register(window);
            }
        }
        if (_keyDownListeners is { } downs)
        {
            window.OnKeyEvent<KeyDownEvent>((e, phase, w, app) =>
            {
                if (phase == DispatchPhase.Bubble)
                {
                    foreach (var handler in downs)
                    {
                        handler(e, w, app);
                    }
                }
            });
        }
        if (_keyUpListeners is { } ups)
        {
            window.OnKeyEvent<KeyUpEvent>((e, phase, w, app) =>
            {
                if (phase == DispatchPhase.Bubble)
                {
                    foreach (var handler in ups)
                    {
                        handler(e, w, app);
                    }
                }
            });
        }
        if (_actionRegistrations is { } actions)
        {
            foreach (var register in actions)
            {
                register(window, cx);
            }
        }
    }
}

/// <summary>Element constructors. Use with <c>using static Gpui.Elements;</c>.</summary>
public static partial class Elements
{
    /// <summary>A div, recording where it was built for the inspector (GPUI's <c>#[track_caller] div()</c>).</summary>
    public static Div Div([System.Runtime.CompilerServices.CallerFilePath] string file = "", [System.Runtime.CompilerServices.CallerLineNumber] int line = 0) =>
        ElementArena.Rent<Div>().WithSourceLocation(new SourceLocation(file, line));

    public static TextElement Text(string text) => TextElement.Create(text);

    /// <summary>Text with an id, so it's exposed to assistive technology as a label.</summary>
    public static TextElement Text(ElementId id, string text) => TextElement.Create(text).WithId(id);

    /// <summary>
    /// Text exposed to assistive technology as a label, with an id from its call site (GPUI's
    /// <c>text!</c> macro). Texts created on the same line need parents with distinct ids.
    /// </summary>
    public static TextElement AccessibleText(string text, [System.Runtime.CompilerServices.CallerFilePath] string file = "", [System.Runtime.CompilerServices.CallerLineNumber] int line = 0) =>
        TextElement.Create(text).WithId(ElementId.Named(file, (ulong)line));

    public static Canvas Canvas(Action<Bounds<Pixels>, Window, App> paint) => new(paint);

    public static Empty Empty() => new();

    public static UniformList UniformList(ElementId id, int itemCount, Func<Range, Window, App, IEnumerable<IIntoElement>> renderItems) =>
        new(id, itemCount, renderItems);

    public static List List(ListState state, Func<int, Window, App, IIntoElement> renderItem) => new(state, renderItem);

    public static Anchored Anchored() => new();

    public static Deferred Deferred(IIntoElement child) => new(child);
}
