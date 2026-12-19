using System.Collections.Concurrent;
using System.Collections.Immutable;
using L = Gpui.Layout;

namespace Gpui;

/// <summary>Identifies a node in the window's layout tree for the current frame.</summary>
public readonly record struct LayoutId(int Value);

public enum AvailableSpaceKind : byte
{
    Definite,
    MinContent,
    MaxContent,
}

/// <summary>Space offered to an element during layout.</summary>
public readonly record struct AvailableSpace(AvailableSpaceKind Kind, Pixels Value)
{
    public static AvailableSpace Definite(Pixels value) => new(AvailableSpaceKind.Definite, value);

    public static AvailableSpace MinContent => new(AvailableSpaceKind.MinContent, default);

    public static AvailableSpace MaxContent => new(AvailableSpaceKind.MaxContent, default);

    public static implicit operator AvailableSpace(Pixels value) => Definite(value);

    internal L.AvailableSpace ToLayout() => Kind switch
    {
        AvailableSpaceKind.Definite => L.AvailableSpace.Definite(Value.Value),
        AvailableSpaceKind.MinContent => L.AvailableSpace.MinContent,
        AvailableSpaceKind.MaxContent => L.AvailableSpace.MaxContent,
    };

    internal static AvailableSpace FromLayout(L.AvailableSpace space) => space.Kind switch
    {
        L.AvailableSpaceKind.Definite => Definite(new Pixels(space.Value)),
        L.AvailableSpaceKind.MinContent => MinContent,
        L.AvailableSpaceKind.MaxContent => MaxContent,
    };
}

/// <summary>Measures leaf content (text, images) during layout.</summary>
public interface IMeasurable
{
    Size<Pixels> Measure(SizeOf<Pixels?> knownDimensions, SizeOf<AvailableSpace> availableSpace, Window window, App cx);
}

/// <summary>
/// Converts element styles to layout styles and runs the layout tree. One per window,
/// cleared every frame and reused without reallocating.
/// </summary>
public sealed class LayoutEngine
{
    private readonly L.LayoutTree _tree = new(256) { UseRounding = false };
    private readonly List<MeasureAdapter> _measureAdapters = [];
    private int _measureAdaptersUsed;
    private Window? _window;
    private App? _app;

    public int NodeCount => _tree.Count;

    /// <summary>
    /// Whether the measure call in progress is the leaf's final layout (Rust's <c>final_layout</c>):
    /// the size it is measured with is the size it gets, so its measurement is the one to paint.
    /// </summary>
    public bool IsFinalMeasure { get; private set; }

    public void Clear()
    {
        _tree.Clear();
        for (int i = 0; i < _measureAdaptersUsed; i++)
        {
            _measureAdapters[i].Target = null;
        }
        _measureAdaptersUsed = 0;
    }

    public LayoutId RequestLayout(in Style style, Pixels remSize, float scaleFactor, ReadOnlySpan<LayoutId> children)
    {
        L.LayoutStyle layoutStyle = ToLayoutStyle(style, new Units(remSize, scaleFactor));
        if (children.IsEmpty)
        {
            return new LayoutId(_tree.NewLeaf(layoutStyle).Index);
        }
        Span<L.NodeId> nodes = children.Length <= 64 ? stackalloc L.NodeId[children.Length] : new L.NodeId[children.Length];
        for (int i = 0; i < children.Length; i++)
        {
            nodes[i] = new L.NodeId(children[i].Value);
        }
        return new LayoutId(_tree.NewWithChildren(layoutStyle, nodes).Index);
    }

    public LayoutId RequestMeasuredLayout(in Style style, Pixels remSize, float scaleFactor, IMeasurable measurable)
    {
        MeasureAdapter adapter;
        if (_measureAdaptersUsed < _measureAdapters.Count)
        {
            adapter = _measureAdapters[_measureAdaptersUsed];
        }
        else
        {
            adapter = new MeasureAdapter(this);
            _measureAdapters.Add(adapter);
        }
        _measureAdaptersUsed++;
        adapter.Target = measurable;
        adapter.ScaleFactor = scaleFactor;
        return new LayoutId(_tree.NewLeafWithMeasure(ToLayoutStyle(style, new Units(remSize, scaleFactor)), adapter).Index);
    }

    public void ComputeLayout(LayoutId root, SizeOf<AvailableSpace> availableSpace, Window window, App app)
    {
        _window = window;
        _app = app;
        try
        {
            // Like Rust's taffy integration, layout runs in device pixels.
            float scale = window.ScaleFactor;
            _tree.ComputeLayout(new L.NodeId(root.Value), new L.Size<L.AvailableSpace>(ToDevice(availableSpace.Width, scale), ToDevice(availableSpace.Height, scale)));
        }
        finally
        {
            _window = null;
            _app = null;
        }
    }

    private static L.AvailableSpace ToDevice(AvailableSpace space, float scale) => space.Kind switch
    {
        AvailableSpaceKind.Definite => L.AvailableSpace.Definite(space.Value.Value * scale),
        AvailableSpaceKind.MinContent => L.AvailableSpace.MinContent,
        AvailableSpaceKind.MaxContent => L.AvailableSpace.MaxContent,
    };

    /// <summary>
    /// Bounds relative to the layout root (the window, or the root passed to compute), with their
    /// corners snapped to device pixels like Rust's <c>LayoutEngine::layout_bounds</c>: the unsnapped
    /// absolute origin and far corner are each rounded half toward zero.
    /// </summary>
    public Bounds<Pixels> LayoutBounds(LayoutId id, float scaleFactor)
    {
        (float x, float y, float width, float height) = OuterLayout(id);
        float left = RoundHalfTowardZero(x), top = RoundHalfTowardZero(y);
        float right = RoundHalfTowardZero(x + width), bottom = RoundHalfTowardZero(y + height);
        return new Bounds<Pixels>(new Point<Pixels>(left / scaleFactor, top / scaleFactor), new Size<Pixels>((right - left) / scaleFactor, (bottom - top) / scaleFactor));
    }

    /// <summary>The node's padding, each edge snapped like its bounds (Rust's <c>LayoutEngine::snapped_padding</c>).</summary>
    public Edges<Pixels> Padding(LayoutId id, float scaleFactor)
    {
        (float x, float y, float width, float height) = OuterLayout(id);
        L.Rect<float> padding = _tree.GetLayout(new L.NodeId(id.Value)).Padding;
        float farX = x + width, farY = y + height;
        float Span(float start, float end) => (RoundHalfTowardZero(end) - RoundHalfTowardZero(start)) / scaleFactor;
        return new Edges<Pixels>(Span(y, y + padding.Top), Span(farX - padding.Right, farX), Span(farY - padding.Bottom, farY), Span(x, x + padding.Left));
    }

    /// <summary>Rounds a logical coordinate to a device pixel, half toward zero (Rust's <c>round_to_device_pixel</c>), in logical pixels.</summary>
    internal static float Snap(float value, float scaleFactor) => RoundHalfTowardZero(value * scaleFactor) / scaleFactor;

    internal static float RoundHalfTowardZero(float value) => MathF.CopySign(MathF.Ceiling(MathF.Abs(value) - 0.5f), value);

    /// <summary>The node's unsnapped border box in device pixels, relative to its layout root.</summary>
    private (float X, float Y, float Width, float Height) OuterLayout(LayoutId id)
    {
        var node = new L.NodeId(id.Value);
        ref readonly L.NodeLayout layout = ref _tree.GetLayout(node);
        float x = layout.Location.X;
        float y = layout.Location.Y;
        L.NodeId? parent = _tree.GetParent(node);
        while (parent is { } p)
        {
            ref readonly L.NodeLayout parentLayout = ref _tree.GetLayout(p);
            x += parentLayout.Location.X;
            y += parentLayout.Location.Y;
            parent = _tree.GetParent(p);
        }
        return (x, y, layout.Size.Width, layout.Size.Height);
    }

    /// <summary>The size of the content laid out inside a node, used for scroll extents.</summary>
    public Size<Pixels> ContentSize(LayoutId id, float scaleFactor)
    {
        ref readonly L.NodeLayout layout = ref _tree.GetLayout(new L.NodeId(id.Value));
        return new Size<Pixels>(layout.ContentSize.Width / scaleFactor, layout.ContentSize.Height / scaleFactor);
    }

    private sealed class MeasureAdapter(LayoutEngine engine) : L.ILayoutMeasure
    {
        public IMeasurable? Target;
        public float ScaleFactor = 1;

        public L.LeafMeasurement MeasureLeaf(L.Size<float?> knownDimensions, L.Size<L.AvailableSpace> availableSpace, L.LeafMeasureMode mode)
        {
            engine.IsFinalMeasure = mode == L.LeafMeasureMode.PerformLayout;
            try
            {
                return new L.LeafMeasurement(Measure(knownDimensions, availableSpace));
            }
            finally
            {
                engine.IsFinalMeasure = false;
            }
        }

        public L.Size<float> Measure(L.Size<float?> knownDimensions, L.Size<L.AvailableSpace> availableSpace)
        {
            if (Target is null || engine._window is null || engine._app is null)
            {
                return new L.Size<float>(knownDimensions.Width ?? 0, knownDimensions.Height ?? 0);
            }
            // The tree is in device pixels and the element measures in logical pixels (Rust's
            // `logical_measurement_limit` and `snap_measured_size_to_device_pixels`).
            float scale = ScaleFactor;
            Size<Pixels> size = Target.Measure(
                new SizeOf<Pixels?>(knownDimensions.Width is { } w ? LogicalLimit(w, scale) : null, knownDimensions.Height is { } h ? LogicalLimit(h, scale) : null),
                new SizeOf<AvailableSpace>(ToLogical(availableSpace.Width, scale), ToLogical(availableSpace.Height, scale)),
                engine._window,
                engine._app);
            return new L.Size<float>(knownDimensions.Width ?? SnapMeasured(size.Width.Value, scale), knownDimensions.Height ?? SnapMeasured(size.Height.Value, scale));
        }

        private static AvailableSpace ToLogical(L.AvailableSpace space, float scale) => space.Kind switch
        {
            L.AvailableSpaceKind.Definite => AvailableSpace.Definite(LogicalLimit(space.Value, scale)),
            L.AvailableSpaceKind.MinContent => AvailableSpace.MinContent,
            L.AvailableSpaceKind.MaxContent => AvailableSpace.MaxContent,
        };

        // A leaf given the device pixels it requested must still fit, although division can round
        // down (36 / 1.2 = 29.999998) even though 30 * 1.2 rounds to 36.
        private static Pixels LogicalLimit(float device, float scale)
        {
            float logical = device / scale;
            float next = MathF.BitIncrement(logical);
            return new Pixels(next * scale == device ? next : logical);
        }

        // A measured size takes whole device pixels, without requesting another one when the
        // multiplication rounds up (27 / 1.2 * 1.2 = 27.000002).
        private static float SnapMeasured(float logical, float scale)
        {
            logical = MathF.Max(logical, 0);
            float device = logical * scale;
            float floor = MathF.Floor(device);
            return floor / scale == logical ? floor : MathF.Ceiling(device);
        }
    }

    internal static L.LayoutStyle ToLayoutStyle(in Style style, Units units)
    {
        var s = L.LayoutStyle.Default;
        s.Display = style.Display switch
        {
            Display.Block => L.Display.Block,
            Display.Flex => L.Display.Flex,
            Display.Grid => L.Display.Grid,
            Display.None => L.Display.None,
        };
        s.Overflow = new L.Point<L.Overflow>(ToOverflow(style.Overflow.X), ToOverflow(style.Overflow.Y));
        s.ScrollbarWidth = units.Device(style.ScrollbarWidth);
        s.Position = style.Position switch
        {
            Position.Relative => L.Position.Relative,
            Position.Absolute => L.Position.Absolute,
        };
        s.Inset = new L.Rect<L.LengthPercentageAuto>(ToLpa(style.Inset.Left, units), ToLpa(style.Inset.Right, units), ToLpa(style.Inset.Top, units), ToLpa(style.Inset.Bottom, units));
        s.Size = new L.Size<L.Dimension>(ToDimension(style.Size.Width, units), ToDimension(style.Size.Height, units));
        s.MinSize = new L.Size<L.Dimension>(ToDimension(style.MinSize.Width, units), ToDimension(style.MinSize.Height, units));
        s.MaxSize = new L.Size<L.Dimension>(ToDimension(style.MaxSize.Width, units), ToDimension(style.MaxSize.Height, units));
        s.AspectRatio = style.AspectRatio;
        s.Margin = new L.Rect<L.LengthPercentageAuto>(ToLpa(style.Margin.Left, units), ToLpa(style.Margin.Right, units), ToLpa(style.Margin.Top, units), ToLpa(style.Margin.Bottom, units));
        s.Padding = new L.Rect<L.LengthPercentage>(ToLp(style.Padding.Left, units), ToLp(style.Padding.Right, units), ToLp(style.Padding.Top, units), ToLp(style.Padding.Bottom, units));
        s.Border = new L.Rect<L.LengthPercentage>(
            L.LengthPercentage.Length(units.DeviceStroke(style.BorderWidths.Left)),
            L.LengthPercentage.Length(units.DeviceStroke(style.BorderWidths.Right)),
            L.LengthPercentage.Length(units.DeviceStroke(style.BorderWidths.Top)),
            L.LengthPercentage.Length(units.DeviceStroke(style.BorderWidths.Bottom)));
        s.AlignItems = style.AlignItems is { } ai ? ToAlignItems(ai) : null;
        s.AlignSelf = style.AlignSelf is { } aself ? (L.AlignSelf)(byte)ToAlignItems(aself) : null;
        s.AlignContent = style.AlignContent is { } ac ? ToAlignContent(ac) : null;
        s.JustifyContent = style.JustifyContent is { } jc ? (L.JustifyContent)(byte)ToAlignContent(jc) : null;
        s.Gap = new L.Size<L.LengthPercentage>(ToLp(style.Gap.Width, units), ToLp(style.Gap.Height, units));
        s.FlexDirection = style.FlexDirection switch
        {
            FlexDirection.Row => L.FlexDirection.Row,
            FlexDirection.Column => L.FlexDirection.Column,
            FlexDirection.RowReverse => L.FlexDirection.RowReverse,
            FlexDirection.ColumnReverse => L.FlexDirection.ColumnReverse,
        };
        s.FlexWrap = style.FlexWrap switch
        {
            FlexWrap.NoWrap => L.FlexWrap.NoWrap,
            FlexWrap.Wrap => L.FlexWrap.Wrap,
            FlexWrap.WrapReverse => L.FlexWrap.WrapReverse,
        };
        s.FlexBasis = ToDimension(style.FlexBasis, units);
        s.FlexGrow = style.FlexGrow;
        s.FlexShrink = style.FlexShrink;
        s.GridTemplateRows = ToGridTemplate(style.GridRows);
        s.GridTemplateColumns = ToGridTemplate(style.GridCols);
        if (style.GridLocation is { } location)
        {
            s.GridRow = new L.Line<L.GridPlacement>(ToGridPlacement(location.Row.Start), ToGridPlacement(location.Row.End));
            s.GridColumn = new L.Line<L.GridPlacement>(ToGridPlacement(location.Column.Start), ToGridPlacement(location.Column.End));
        }

        return s;
    }

    // Track lists are immutable, so each distinct template is built once and shared by every node and frame.
    private static readonly ConcurrentDictionary<GridTemplate, ImmutableArray<L.GridTemplateComponent>> s_gridTemplates = new();

    private static ImmutableArray<L.GridTemplateComponent> ToGridTemplate(GridTemplate? template) =>
        template is { } t ? s_gridTemplates.GetOrAdd(t, static t => [BuildGridTemplate(t)]) : default;

    private static L.GridTemplateComponent BuildGridTemplate(GridTemplate template)
    {
        var track = template.MinSize switch
        {
            // grid-template-*: repeat(<number>, minmax(0, 1fr));
            GridTemplateMinSize.Zero => L.TrackSizingFunction.MinMax(L.MinTrackSizingFunction.Length(0f), L.MaxTrackSizingFunction.Fr(1f)),
            // grid-template-*: repeat(<number>, minmax(min-content, 1fr));
            GridTemplateMinSize.MinContent => L.TrackSizingFunction.MinMax(L.MinTrackSizingFunction.MinContent, L.MaxTrackSizingFunction.Fr(1f)),
            // grid-template-*: repeat(<number>, minmax(0, max-content))
            GridTemplateMinSize.MaxContent => L.TrackSizingFunction.MinMax(L.MinTrackSizingFunction.Length(0f), L.MaxTrackSizingFunction.MaxContent),
        };
        return L.GridTemplateComponent.Repeat(L.RepetitionCount.Count(template.Repeat), track);
    }

    private static L.GridPlacement ToGridPlacement(GridPlacement placement) => placement.Kind switch
    {
        GridPlacementKind.Line => L.GridPlacement.Line(placement.Value),
        GridPlacementKind.Span => L.GridPlacement.Span((ushort)placement.Value),
        GridPlacementKind.Auto => L.GridPlacement.Auto,
    };

    private static L.Overflow ToOverflow(Overflow overflow) => overflow switch
    {
        Overflow.Visible => L.Overflow.Visible,
        Overflow.Clip => L.Overflow.Clip,
        Overflow.Hidden => L.Overflow.Hidden,
        Overflow.Scroll => L.Overflow.Scroll,
    };

    private static L.AlignItems ToAlignItems(AlignItems value) => value switch
    {
        AlignItems.Start => L.AlignItems.Start,
        AlignItems.End => L.AlignItems.End,
        AlignItems.FlexStart => L.AlignItems.FlexStart,
        AlignItems.FlexEnd => L.AlignItems.FlexEnd,
        AlignItems.Center => L.AlignItems.Center,
        AlignItems.Baseline => L.AlignItems.Baseline,
        AlignItems.Stretch => L.AlignItems.Stretch,
    };

    private static L.AlignContent ToAlignContent(AlignContent value) => value switch
    {
        AlignContent.Start => L.AlignContent.Start,
        AlignContent.End => L.AlignContent.End,
        AlignContent.FlexStart => L.AlignContent.FlexStart,
        AlignContent.FlexEnd => L.AlignContent.FlexEnd,
        AlignContent.Center => L.AlignContent.Center,
        AlignContent.Stretch => L.AlignContent.Stretch,
        AlignContent.SpaceBetween => L.AlignContent.SpaceBetween,
        AlignContent.SpaceEvenly => L.AlignContent.SpaceEvenly,
        AlignContent.SpaceAround => L.AlignContent.SpaceAround,
    };

    private static L.Dimension ToDimension(Length length, Units units) => length.Kind switch
    {
        LengthKind.Auto => L.Dimension.Auto,
        LengthKind.Definite => length.Definite.Kind switch
        {
            DefiniteLengthKind.Absolute => L.Dimension.Length(units.Device(length.Definite.Absolute)),
            DefiniteLengthKind.Fraction => L.Dimension.Percent(length.Definite.FractionValue),
        },
    };

    private static L.LengthPercentageAuto ToLpa(Length length, Units units) => length.Kind switch
    {
        LengthKind.Auto => L.LengthPercentageAuto.Auto,
        LengthKind.Definite => length.Definite.Kind switch
        {
            DefiniteLengthKind.Absolute => L.LengthPercentageAuto.Length(units.Device(length.Definite.Absolute)),
            DefiniteLengthKind.Fraction => L.LengthPercentageAuto.Percent(length.Definite.FractionValue),
        },
    };

    private static L.LengthPercentage ToLp(DefiniteLength length, Units units) => length.Kind switch
    {
        DefiniteLengthKind.Absolute => L.LengthPercentage.Length(units.Device(length.Absolute)),
        DefiniteLengthKind.Fraction => L.LengthPercentage.Percent(length.FractionValue),
    };

    /// <summary>
    /// Converts authored lengths to device pixels before layout, rounding each to a whole device
    /// pixel (Rust's pre-layout metric snapping in <c>to_taffy</c>).
    /// </summary>
    internal readonly record struct Units(Pixels RemSize, float ScaleFactor)
    {
        public float Device(AbsoluteLength length) => RoundHalfTowardZero(length.ToPixels(RemSize).Value * ScaleFactor);

        /// <summary>Like <see cref="Device"/>, but a non-zero width keeps at least one device pixel (<c>round_stroke_to_device_pixel</c>).</summary>
        public float DeviceStroke(AbsoluteLength length)
        {
            float logical = length.ToPixels(RemSize).Value;
            return logical == 0 ? 0 : MathF.Max(RoundHalfTowardZero(MathF.Max(logical, 0) * ScaleFactor), 1);
        }
    }
}
