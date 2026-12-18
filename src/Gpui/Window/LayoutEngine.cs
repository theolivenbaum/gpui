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

    public void Clear()
    {
        _tree.Clear();
        for (int i = 0; i < _measureAdaptersUsed; i++)
        {
            _measureAdapters[i].Target = null;
        }
        _measureAdaptersUsed = 0;
    }

    public LayoutId RequestLayout(in Style style, Pixels remSize, ReadOnlySpan<LayoutId> children)
    {
        L.LayoutStyle layoutStyle = ToLayoutStyle(style, remSize);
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

    public LayoutId RequestMeasuredLayout(in Style style, Pixels remSize, IMeasurable measurable)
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
        return new LayoutId(_tree.NewLeafWithMeasure(ToLayoutStyle(style, remSize), adapter).Index);
    }

    public void ComputeLayout(LayoutId root, SizeOf<AvailableSpace> availableSpace, Window window, App app)
    {
        _window = window;
        _app = app;
        try
        {
            _tree.ComputeLayout(new L.NodeId(root.Value), new L.Size<L.AvailableSpace>(availableSpace.Width.ToLayout(), availableSpace.Height.ToLayout()));
        }
        finally
        {
            _window = null;
            _app = null;
        }
    }

    /// <summary>Bounds relative to the layout root (the window, or the root passed to compute).</summary>
    public Bounds<Pixels> LayoutBounds(LayoutId id)
    {
        var node = new L.NodeId(id.Value);
        ref readonly L.NodeLayout layout = ref _tree.GetLayout(node);
        float x = layout.Location.X;
        float y = layout.Location.Y;
        var size = new Size<Pixels>(layout.Size.Width, layout.Size.Height);
        L.NodeId? parent = _tree.GetParent(node);
        while (parent is { } p)
        {
            ref readonly L.NodeLayout parentLayout = ref _tree.GetLayout(p);
            x += parentLayout.Location.X;
            y += parentLayout.Location.Y;
            parent = _tree.GetParent(p);
        }
        return new Bounds<Pixels>(new Point<Pixels>(x, y), size);
    }

    /// <summary>The size of the content laid out inside a node, used for scroll extents.</summary>
    public Size<Pixels> ContentSize(LayoutId id)
    {
        ref readonly L.NodeLayout layout = ref _tree.GetLayout(new L.NodeId(id.Value));
        return new Size<Pixels>(layout.ContentSize.Width, layout.ContentSize.Height);
    }

    private sealed class MeasureAdapter(LayoutEngine engine) : L.ILayoutMeasure
    {
        public IMeasurable? Target;

        public L.Size<float> Measure(L.Size<float?> knownDimensions, L.Size<L.AvailableSpace> availableSpace)
        {
            if (Target is null || engine._window is null || engine._app is null)
            {
                return new L.Size<float>(knownDimensions.Width ?? 0, knownDimensions.Height ?? 0);
            }
            Size<Pixels> size = Target.Measure(
                new SizeOf<Pixels?>(knownDimensions.Width is { } w ? new Pixels(w) : null, knownDimensions.Height is { } h ? new Pixels(h) : null),
                new SizeOf<AvailableSpace>(AvailableSpace.FromLayout(availableSpace.Width), AvailableSpace.FromLayout(availableSpace.Height)),
                engine._window,
                engine._app);
            return new L.Size<float>(knownDimensions.Width ?? size.Width.Value, knownDimensions.Height ?? size.Height.Value);
        }
    }

    internal static L.LayoutStyle ToLayoutStyle(in Style style, Pixels remSize)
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
        s.ScrollbarWidth = style.ScrollbarWidth.ToPixels(remSize).Value;
        s.Position = style.Position switch
        {
            Position.Relative => L.Position.Relative,
            Position.Absolute => L.Position.Absolute,
        };
        s.Inset = new L.Rect<L.LengthPercentageAuto>(ToLpa(style.Inset.Left, remSize), ToLpa(style.Inset.Right, remSize), ToLpa(style.Inset.Top, remSize), ToLpa(style.Inset.Bottom, remSize));
        s.Size = new L.Size<L.Dimension>(ToDimension(style.Size.Width, remSize), ToDimension(style.Size.Height, remSize));
        s.MinSize = new L.Size<L.Dimension>(ToDimension(style.MinSize.Width, remSize), ToDimension(style.MinSize.Height, remSize));
        s.MaxSize = new L.Size<L.Dimension>(ToDimension(style.MaxSize.Width, remSize), ToDimension(style.MaxSize.Height, remSize));
        s.AspectRatio = style.AspectRatio;
        s.Margin = new L.Rect<L.LengthPercentageAuto>(ToLpa(style.Margin.Left, remSize), ToLpa(style.Margin.Right, remSize), ToLpa(style.Margin.Top, remSize), ToLpa(style.Margin.Bottom, remSize));
        s.Padding = new L.Rect<L.LengthPercentage>(ToLp(style.Padding.Left, remSize), ToLp(style.Padding.Right, remSize), ToLp(style.Padding.Top, remSize), ToLp(style.Padding.Bottom, remSize));
        s.Border = new L.Rect<L.LengthPercentage>(
            L.LengthPercentage.Length(style.BorderWidths.Left.ToPixels(remSize).Value),
            L.LengthPercentage.Length(style.BorderWidths.Right.ToPixels(remSize).Value),
            L.LengthPercentage.Length(style.BorderWidths.Top.ToPixels(remSize).Value),
            L.LengthPercentage.Length(style.BorderWidths.Bottom.ToPixels(remSize).Value));
        s.AlignItems = style.AlignItems is { } ai ? ToAlignItems(ai) : null;
        s.AlignSelf = style.AlignSelf is { } aself ? (L.AlignSelf)(byte)ToAlignItems(aself) : null;
        s.AlignContent = style.AlignContent is { } ac ? ToAlignContent(ac) : null;
        s.JustifyContent = style.JustifyContent is { } jc ? (L.JustifyContent)(byte)ToAlignContent(jc) : null;
        s.Gap = new L.Size<L.LengthPercentage>(ToLp(style.Gap.Width, remSize), ToLp(style.Gap.Height, remSize));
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
        s.FlexBasis = ToDimension(style.FlexBasis, remSize);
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

    private static L.Dimension ToDimension(Length length, Pixels remSize) => length.Kind switch
    {
        LengthKind.Auto => L.Dimension.Auto,
        LengthKind.Definite => length.Definite.Kind switch
        {
            DefiniteLengthKind.Absolute => L.Dimension.Length(length.Definite.Absolute.ToPixels(remSize).Value),
            DefiniteLengthKind.Fraction => L.Dimension.Percent(length.Definite.FractionValue),
        },
    };

    private static L.LengthPercentageAuto ToLpa(Length length, Pixels remSize) => length.Kind switch
    {
        LengthKind.Auto => L.LengthPercentageAuto.Auto,
        LengthKind.Definite => length.Definite.Kind switch
        {
            DefiniteLengthKind.Absolute => L.LengthPercentageAuto.Length(length.Definite.Absolute.ToPixels(remSize).Value),
            DefiniteLengthKind.Fraction => L.LengthPercentageAuto.Percent(length.Definite.FractionValue),
        },
    };

    private static L.LengthPercentage ToLp(DefiniteLength length, Pixels remSize) => length.Kind switch
    {
        DefiniteLengthKind.Absolute => L.LengthPercentage.Length(length.Absolute.ToPixels(remSize).Value),
        DefiniteLengthKind.Fraction => L.LengthPercentage.Percent(length.FractionValue),
    };
}
