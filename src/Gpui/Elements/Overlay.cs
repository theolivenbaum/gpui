namespace Gpui;

public enum AnchoredFitMode : byte
{
    /// <summary>Flip to the other side of the anchor, then snap, so the child stays in the window.</summary>
    SwitchAnchor,
    /// <summary>Slide the child into the window without changing its anchor.</summary>
    SnapToWindow,
}

public enum AnchoredPositionMode : byte
{
    /// <summary>The position is in window coordinates.</summary>
    Window,
    /// <summary>The position is relative to where the element was laid out.</summary>
    Local,
}

/// <summary>
/// Positions its children at a point (by default the layout position) with a chosen corner,
/// keeping them inside the window. The building block for popovers and context menus.
/// </summary>
public sealed class Anchored : Element
{
    private readonly List<Element> _children = [];
    private Anchor _anchor = Anchor.TopLeft;
    private Point<Pixels>? _position;
    private Point<Pixels> _offset;
    private AnchoredFitMode _fitMode = AnchoredFitMode.SwitchAnchor;
    private AnchoredPositionMode _positionMode = AnchoredPositionMode.Window;
    private Edges<Pixels> _margin;
    private readonly List<LayoutId> _childLayouts = [];
    private Point<Pixels> _childOffset;

    public Anchored WithAnchor(Anchor anchor)
    {
        _anchor = anchor;
        return this;
    }

    public Anchored Position(Point<Pixels> position)
    {
        _position = position;
        return this;
    }

    public Anchored Offset(Point<Pixels> offset)
    {
        _offset = offset;
        return this;
    }

    public Anchored PositionMode(AnchoredPositionMode mode)
    {
        _positionMode = mode;
        return this;
    }

    public Anchored SnapToWindow()
    {
        _fitMode = AnchoredFitMode.SnapToWindow;
        return this;
    }

    public Anchored SnapToWindowWithMargin(Edges<Pixels> margin)
    {
        _fitMode = AnchoredFitMode.SnapToWindow;
        _margin = margin;
        return this;
    }

    public Anchored Child(IIntoElement child)
    {
        _children.Add(child.IntoElement());
        return this;
    }

    protected override LayoutId RequestLayout(GlobalElementId? id, Window window, App cx)
    {
        _childLayouts.Clear();
        foreach (Element child in _children)
        {
            _childLayouts.Add(child.RequestLayoutInternal(window, cx));
        }
        // An absolutely positioned, zero-size node: it doesn't affect the parent's layout.
        Style style = Style.Default with { Position = Gpui.Position.Absolute, Display = Display.Flex };
        return window.RequestLayout(style, System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_childLayouts));
    }

    protected override void Prepaint(GlobalElementId? id, Bounds<Pixels> bounds, Window window, App cx)
    {
        if (_children.Count == 0)
        {
            return;
        }
        // The children's union, relative to our layout origin.
        Bounds<Pixels>? union = null;
        foreach (LayoutId child in _childLayouts)
        {
            Bounds<Pixels> b = window.LayoutBounds(child);
            union = union is { } u ? u.Union(b) : b;
        }
        Size<Pixels> size = union!.Value.Size;
        Point<Pixels> anchorPoint = _positionMode switch
        {
            AnchoredPositionMode.Window => _position ?? bounds.Origin,
            AnchoredPositionMode.Local => bounds.Origin + (_position ?? default),
        } + _offset;

        Bounds<Pixels> desired = BoundsFor(anchorPoint, _anchor, size);
        var limits = new Bounds<Pixels>(default, window.ViewportSize);
        limits = new Bounds<Pixels>(limits.Origin + new Point<Pixels>(_margin.Left, _margin.Top),
            limits.Size - new Size<Pixels>(_margin.Left + _margin.Right, _margin.Top + _margin.Bottom));

        if (_fitMode == AnchoredFitMode.SwitchAnchor)
        {
            Anchor anchor = _anchor;
            if (desired.Left < limits.Left || desired.Right > limits.Right)
            {
                anchor = FlipHorizontal(anchor);
                Bounds<Pixels> flipped = BoundsFor(anchorPoint, anchor, size);
                if (flipped.Left >= limits.Left && flipped.Right <= limits.Right)
                {
                    desired = flipped;
                }
            }
            if (desired.Top < limits.Top || desired.Bottom > limits.Bottom)
            {
                Bounds<Pixels> flipped = BoundsFor(anchorPoint, FlipVertical(anchor), size);
                if (flipped.Top >= limits.Top && flipped.Bottom <= limits.Bottom)
                {
                    desired = flipped;
                }
            }
        }
        // Snap anything still outside the window back in.
        Pixels dx = desired.Right > limits.Right ? limits.Right - desired.Right : Pixels.Zero;
        Pixels dy = desired.Bottom > limits.Bottom ? limits.Bottom - desired.Bottom : Pixels.Zero;
        desired = desired.Offset(new Point<Pixels>(dx, dy));
        if (desired.Left < limits.Left)
        {
            desired = desired.Offset(new Point<Pixels>(limits.Left - desired.Left, 0));
        }
        if (desired.Top < limits.Top)
        {
            desired = desired.Offset(new Point<Pixels>(0, limits.Top - desired.Top));
        }

        _childOffset = desired.Origin - union.Value.Origin;
        bool pushed = window.PushElementOffset(_childOffset);
        try
        {
            foreach (Element child in _children)
            {
                child.PrepaintInternal(window, cx);
            }
        }
        finally
        {
            if (pushed)
            {
                window.PopElementOffset();
            }
        }
    }

    private static Bounds<Pixels> BoundsFor(Point<Pixels> point, Anchor anchor, Size<Pixels> size)
    {
        Pixels x = anchor switch
        {
            Anchor.TopLeft or Anchor.LeftCenter or Anchor.BottomLeft => point.X,
            Anchor.TopCenter or Anchor.Center or Anchor.BottomCenter => point.X - (size.Width / 2f),
            Anchor.TopRight or Anchor.RightCenter or Anchor.BottomRight => point.X - size.Width,
        };
        Pixels y = anchor switch
        {
            Anchor.TopLeft or Anchor.TopCenter or Anchor.TopRight => point.Y,
            Anchor.LeftCenter or Anchor.Center or Anchor.RightCenter => point.Y - (size.Height / 2f),
            Anchor.BottomLeft or Anchor.BottomCenter or Anchor.BottomRight => point.Y - size.Height,
        };
        return new Bounds<Pixels>(new Point<Pixels>(x, y), size);
    }

    private static Anchor FlipHorizontal(Anchor a) => a switch
    {
        Anchor.TopLeft => Anchor.TopRight,
        Anchor.TopRight => Anchor.TopLeft,
        Anchor.LeftCenter => Anchor.RightCenter,
        Anchor.RightCenter => Anchor.LeftCenter,
        Anchor.BottomLeft => Anchor.BottomRight,
        Anchor.BottomRight => Anchor.BottomLeft,
        Anchor.TopCenter or Anchor.Center or Anchor.BottomCenter => a,
    };

    private static Anchor FlipVertical(Anchor a) => a switch
    {
        Anchor.TopLeft => Anchor.BottomLeft,
        Anchor.BottomLeft => Anchor.TopLeft,
        Anchor.TopCenter => Anchor.BottomCenter,
        Anchor.BottomCenter => Anchor.TopCenter,
        Anchor.TopRight => Anchor.BottomRight,
        Anchor.BottomRight => Anchor.TopRight,
        Anchor.LeftCenter or Anchor.Center or Anchor.RightCenter => a,
    };

    protected override void Paint(GlobalElementId? id, Bounds<Pixels> bounds, Window window, App cx)
    {
        foreach (Element child in _children)
        {
            child.PaintInternal(window, cx);
        }
    }
}

/// <summary>
/// Draws its child after the rest of the window (above it, unclipped), ordered by priority.
/// Use for popovers, menus and tooltips.
/// </summary>
public sealed class Deferred(IIntoElement child) : Element
{
    private readonly Element _child = child.IntoElement();
    private int _priority;
    private int _drawIndex = -1;

    public Deferred WithPriority(int priority)
    {
        _priority = priority;
        return this;
    }

    protected override LayoutId RequestLayout(GlobalElementId? id, Window window, App cx) =>
        _child.RequestLayoutInternal(window, cx);

    protected override void Prepaint(GlobalElementId? id, Bounds<Pixels> bounds, Window window, App cx) =>
        _drawIndex = window.DeferDrawCore(_child, _priority);

    // The child paints later; here the dispatch path to it is known (GPUI keeps the deferring node as its parent).
    protected override void Paint(GlobalElementId? id, Bounds<Pixels> bounds, Window window, App cx) =>
        window.SetDeferredDispatchParent(_drawIndex);
}
