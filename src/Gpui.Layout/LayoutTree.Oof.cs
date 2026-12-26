namespace Gpui.Layout;

/// <summary>An edge of the area a box's static position is aligned in. Port of <c>taffy::AxisStaticEdge</c>.</summary>
internal enum AxisStaticEdge : byte
{
    Start,
    Center,
    End,
}

/// <summary>
/// Where an absolutely positioned box would sit in one axis if it were in flow: an area of its containing block's
/// border box and how the box is aligned in it. Port of <c>taffy::AxisStaticPosition</c>; GPUI's styles have no
/// <c>safe</c> alignment, so the alignment has no overflow fallback.
/// </summary>
internal readonly record struct AxisStaticPosition(Line<float> Area, AxisStaticEdge Align)
{
    public static AxisStaticPosition FromEdge(float anchor, AxisStaticEdge edge) => new(new Line<float>(anchor, anchor), edge);

    public AxisStaticPosition Translate(float offset) => this with { Area = new Line<float>(Area.Start + offset, Area.End + offset) };
}

/// <summary>
/// An absolutely positioned box waiting for its containing block's positioning pass. Port of
/// <c>taffy::OofCandidate</c>; <paramref name="GridArea"/> is the grid area the box's placement resolves to when its
/// parent is a grid (Taffy resolves it from the grid's <c>DetailedGridInfo</c> during the pass).
/// </summary>
internal readonly record struct OofCandidate(NodeId Node, int Order, Point<AxisStaticPosition> StaticPosition, Rect<float>? GridArea);

// Port of taffy/src/compute/oof.rs (Taffy 0.16.1). Layout algorithms collect their absolutely positioned children as
// candidates, and the containing block's positioning pass (compute_oof_layout, run after the algorithm's final layout)
// sizes and places them. Taffy carries candidates in LayoutOutput and lets those a box does not claim surface to its
// ancestors; GPUI's nodes are all relatively or absolutely positioned, so every box claims its own absolutely
// positioned children and candidates never leave their parent. They are kept on a stack instead: an algorithm pushes
// its candidates above the mark taken when its node's layout started, and the node's positioning pass consumes them.
public sealed partial class LayoutTree
{
    private OofCandidate[] _oofCandidates = new OofCandidate[16];
    private int _oofCount;

    private void PushOofCandidate(in OofCandidate candidate)
    {
        if (_oofCount == _oofCandidates.Length)
        {
            Array.Resize(ref _oofCandidates, _oofCandidates.Length * 2);
        }

        _oofCandidates[_oofCount++] = candidate;
    }

    // compute_oof_layout with ContainingBlockClaims::ALL.
    private void ComputeOofLayout(NodeId node, in LayoutOutput output, int mark)
    {
        if (output.OofPositioningArea is not { } area)
        {
            return;
        }

        var end = _oofCount;
        if (end == mark)
        {
            return;
        }

        var overflow = StyleOf(node).Overflow;
        for (var i = mark; i < end; i++)
        {
            // Laying a candidate out pushes and pops its own subtree's candidates above end.
            var candidate = _oofCandidates[i];
            LayoutOofBox(candidate, area.Size, area.Offset, overflow);
        }
    }

    // layout_oof_box: sizes and places one absolutely positioned box in the area of its containing block.
    private void LayoutOofBox(in OofCandidate candidate, Size<float> areaSize, Point<float> areaOffset, Point<Overflow> containerOverflow)
    {
        // A grid container positions the box relative to the grid area its placement resolves to.
        if (candidate.GridArea is { } gridArea)
        {
            areaSize = new Size<float>(gridArea.Right - gridArea.Left, gridArea.Bottom - gridArea.Top);
            areaOffset = new Point<float>(gridArea.Left, gridArea.Top);
        }

        ref readonly var childStyle = ref StyleOf(candidate.Node);
        var areaWidth = areaSize.Width;
        var areaHeight = areaSize.Height;
        var aspectRatio = childStyle.AspectRatio;
        var marginStyle = childStyle.Margin;
        var margin = new Rect<float?>(
            marginStyle.Left.ResolveToOption(areaWidth),
            marginStyle.Right.ResolveToOption(areaWidth),
            marginStyle.Top.ResolveToOption(areaWidth),
            marginStyle.Bottom.ResolveToOption(areaWidth));
        var padding = childStyle.Padding.ResolveOrZero(areaWidth);
        var border = childStyle.Border.ResolveOrZero(areaWidth);
        var paddingBorderSum = padding.Add(border).SumAxes();
        var boxSizingAdjustment = childStyle.BoxSizing == BoxSizing.ContentBox ? paddingBorderSum : default;

        var left = childStyle.Inset.Left.MaybeResolve(areaWidth);
        var right = childStyle.Inset.Right.MaybeResolve(areaWidth);
        var top = childStyle.Inset.Top.MaybeResolve(areaHeight);
        var bottom = childStyle.Inset.Bottom.MaybeResolve(areaHeight);

        // Compute known dimensions from min/max/inherent size styles.
        var areaOptions = areaSize.ToOptions();
        var styleSize = childStyle.Size.MaybeResolve(areaOptions).MaybeApplyAspectRatio(aspectRatio).MaybeAdd(boxSizingAdjustment);
        var minSize = childStyle.MinSize.MaybeResolve(areaOptions)
            .MaybeApplyAspectRatio(aspectRatio)
            .MaybeAdd(boxSizingAdjustment)
            .Or(paddingBorderSum.ToOptions())
            .MaybeMax(paddingBorderSum);
        var maxSize = childStyle.MaxSize.MaybeResolve(areaOptions).MaybeApplyAspectRatio(aspectRatio).MaybeAdd(boxSizingAdjustment);
        var knownDimensions = styleSize.MaybeClamp(minSize, maxSize);

        // `auto` (null) behaves as `normal` for absolutely positioned boxes: it does not defer to the `*-items`
        // properties of the containing block.
        var justifySelf = OofAlignmentOf(childStyle.JustifySelf);
        var alignSelf = OofAlignmentOf(childStyle.AlignSelf);
        var overflow = childStyle.Overflow;
        var scrollbarWidth = childStyle.ScrollbarWidth;

        // Static positions are relative to the containing block's border box: make them relative to the
        // inset-resolution area.
        var horizontal = new OofAxis(
            areaWidth,
            new Line<float?>(left, right),
            new Line<float?>(margin.Left, margin.Right),
            candidate.StaticPosition.X.Translate(-areaOffset.X),
            justifySelf,
            IsInline: true,
            containerOverflow.X.IsScrollContainer());
        var vertical = new OofAxis(
            areaHeight,
            new Line<float?>(top, bottom),
            new Line<float?>(margin.Top, margin.Bottom),
            candidate.StaticPosition.Y.Translate(-areaOffset.Y),
            alignSelf,
            IsInline: false,
            containerOverflow.Y.IsScrollContainer());

        // The space available to the box's border box is its stretch-fit size (the IMCB minus its non-auto margins).
        var stretchFitSize = new Size<float>(horizontal.StretchFitSize(), vertical.StretchFitSize());
        var availableSpace = new Size<AvailableSpace>(
            AvailableSpace.Definite(stretchFitSize.Width.MaybeClamp(minSize.Width, maxSize.Width)),
            AvailableSpace.Definite(stretchFitSize.Height.MaybeClamp(minSize.Height, maxSize.Height)));

        // Resolve automatic sizes (https://www.w3.org/TR/css-position-3/#abspos-auto-size): an auto size is the
        // stretch-fit size if the self-alignment in that axis is stretch or normal and neither inset is auto, and the
        // fit-content size (measured below) otherwise. The block axis is the ratio-dependent axis, so a stretched
        // inline size is transferred through the aspect ratio rather than also stretching the block size, except when
        // both axes are explicitly stretched.
        var stretchWidth = knownDimensions.Width is null && horizontal.IsStretchSized();
        var stretchHeight = knownDimensions.Height is null && vertical.IsStretchSized();
        var bothExplicitStretch = horizontal.Alignment == OofAlignment.Stretch && vertical.Alignment == OofAlignment.Stretch;
        var stretchAspectRatio = stretchWidth && stretchHeight && bothExplicitStretch ? null : aspectRatio;
        if (stretchWidth)
        {
            knownDimensions = (knownDimensions with { Width = stretchFitSize.Width })
                .MaybeApplyAspectRatio(stretchAspectRatio)
                .MaybeClamp(minSize, maxSize);
        }

        if (knownDimensions.Height is null && stretchHeight)
        {
            knownDimensions = (knownDimensions with { Height = stretchFitSize.Height })
                .MaybeApplyAspectRatio(stretchAspectRatio)
                .MaybeClamp(minSize, maxSize);
        }

        // A height measured from the box's content is not definite: percentage heights of its children do not
        // resolve against it.
        var heightIsDefinite = knownDimensions.Height is not null;
        Size<float> finalSize;
        if (knownDimensions.Width is { } kw && knownDimensions.Height is { } kh)
        {
            finalSize = new Size<float>(kw, kh);
        }
        else
        {
            var measured = MeasureChildSizeBoth(candidate.Node, knownDimensions, areaOptions, availableSpace, SizingMode.ContentSize, default);
            finalSize = knownDimensions.UnwrapOr(measured);
        }

        finalSize = finalSize.MaybeClamp(minSize, maxSize);

        var layoutInput = new LayoutInput(
            RunMode.PerformLayout,
            SizingMode.ContentSize,
            RequestedAxis.Both,
            finalSize.ToOptions(),
            new Size<bool>(true, heightIsDefinite),
            areaOptions,
            availableSpace,
            default);
        ComputeChildLayout(candidate.Node, layoutInput);

        // Resolve auto margins (https://www.w3.org/TR/css-position-3/#abspos-margins).
        var horizontalMargin = horizontal.ResolveMargins(finalSize.Width);
        var verticalMargin = vertical.ResolveMargins(finalSize.Height);

        // Align the margin box within the IMCB (https://www.w3.org/TR/css-position-3/#abspos-alignment).
        var location = new Point<float>(
            horizontal.Position(finalSize.Width, horizontalMargin) + areaOffset.X,
            vertical.Position(finalSize.Height, verticalMargin) + areaOffset.Y);

        SetUnroundedLayout(candidate.Node, new NodeLayout
        {
            Order = candidate.Order,
            Size = finalSize,
            ScrollbarSize = LayoutMath.ScrollbarSize(overflow, scrollbarWidth),
            Location = location,
            Padding = padding,
            Border = border,
            Margin = new Rect<float>(horizontalMargin.Start, horizontalMargin.End, verticalMargin.Start, verticalMargin.End),
        });
    }

    private static OofAlignment OofAlignmentOf(AlignSelf? alignment) => alignment switch
    {
        null => OofAlignment.Normal,
        AlignSelf.Stretch => OofAlignment.Stretch,
        AlignSelf.Center => OofAlignment.Center,
        AlignSelf.End or AlignSelf.FlexEnd => OofAlignment.End,
        // The fallback alignment of baseline is start.
        AlignSelf.Start or AlignSelf.FlexStart or AlignSelf.Baseline => OofAlignment.Start,
        _ => throw new ArgumentOutOfRangeException(nameof(alignment)),
    };

    private static float AlignInLine(Line<float> container, float size, AxisStaticEdge edge) => edge switch
    {
        AxisStaticEdge.Start => container.Start,
        AxisStaticEdge.End => container.End - size,
        AxisStaticEdge.Center => (container.Start + container.End - size) / 2f,
        _ => throw new ArgumentOutOfRangeException(nameof(edge)),
    };

    /// <summary>The used self-alignment of an absolutely positioned box in one axis.</summary>
    private enum OofAlignment : byte
    {
        Normal,
        Stretch,
        Start,
        Center,
        End,
    }

    /// <summary>
    /// One axis of an absolutely positioned box and its containing block. Port of <c>OofAxis</c> for left-to-right
    /// boxes without <c>safe</c>/<c>unsafe</c> alignment, replaced elements or tables (none exist in GPUI).
    /// </summary>
    private readonly record struct OofAxis(
        float CbSize,
        Line<float?> Inset,
        Line<float?> Margin,
        AxisStaticPosition StaticPosition,
        OofAlignment Alignment,
        bool IsInline,
        bool IsScrollAxis)
    {
        private Line<float> InsetModifiedContainingBlock()
        {
            Line<float> imcb;
            AxisStaticEdge weakerEdge;
            switch (Inset.Start, Inset.End)
            {
                case ({ } start, { } end):
                    (imcb, weakerEdge) = (new Line<float>(start, CbSize - end), AxisStaticEdge.End);
                    break;
                // A lone auto inset resolves to zero, and is the weaker inset.
                case ({ } start, null):
                    (imcb, weakerEdge) = (new Line<float>(start, CbSize), AxisStaticEdge.End);
                    break;
                case (null, { } end):
                    (imcb, weakerEdge) = (new Line<float>(0f, CbSize - end), AxisStaticEdge.Start);
                    break;
                // Both insets are auto: resolve them from the static position rectangle and the alignment within it.
                default:
                    var sp = StaticPosition;
                    switch (sp.Align)
                    {
                        case AxisStaticEdge.Start:
                            imcb = new Line<float>(sp.Area.Start, CbSize);
                            break;
                        case AxisStaticEdge.End:
                            imcb = new Line<float>(0f, sp.Area.End);
                            break;
                        case AxisStaticEdge.Center:
                            // Center the IMCB on the static position rectangle's center, bounded by the nearer edge of
                            // the containing block.
                            var center = (sp.Area.Start + sp.Area.End) / 2f;
                            var startDistance = center;
                            var endDistance = CbSize - center;
                            imcb = MathF.Abs(startDistance) <= MathF.Abs(endDistance)
                                ? new Line<float>(0f, 2f * startDistance)
                                : new Line<float>(CbSize - 2f * endDistance, CbSize);
                            break;
                        default:
                            throw new InvalidOperationException("invalid static edge");
                    }

                    weakerEdge = AxisStaticEdge.End;
                    break;
            }

            // Overconstrained insets: the weaker inset is reduced to bring the IMCB size up to zero.
            if (imcb.End < imcb.Start)
            {
                imcb = weakerEdge == AxisStaticEdge.Start ? imcb with { Start = imcb.End } : imcb with { End = imcb.Start };
            }

            return imcb;
        }

        public float StretchFitSize()
        {
            var imcb = InsetModifiedContainingBlock();
            var nonAutoMarginSum = (Margin.Start ?? 0f) + (Margin.End ?? 0f);
            return LayoutMath.Max(imcb.End - imcb.Start - nonAutoMarginSum, 0f);
        }

        public bool IsStretchSized() =>
            Inset.Start is not null && Inset.End is not null
            && Alignment is OofAlignment.Stretch or OofAlignment.Normal;

        public Line<float> ResolveMargins(float size)
        {
            var bothInsets = Inset.Start is not null && Inset.End is not null;
            var imcb = InsetModifiedContainingBlock();
            var freeSpace = imcb.End - imcb.Start - size;
            return (Margin.Start, Margin.End) switch
            {
                ({ } start, { } end) => new Line<float>(start, end),
                // If either inset is auto then auto margins resolve to zero.
                _ when !bothInsets => new Line<float>(Margin.Start ?? 0f, Margin.End ?? 0f),
                ({ } start, null) => new Line<float>(start, freeSpace - start),
                (null, { } end) => new Line<float>(freeSpace - end, end),
                // In the inline axis, negative free space is absorbed entirely by the end margin.
                (null, null) => freeSpace < 0f && IsInline
                    ? new Line<float>(0f, freeSpace)
                    : new Line<float>(freeSpace / 2f, freeSpace / 2f),
            };
        }

        public float Position(float size, Line<float> margin)
        {
            var imcb = InsetModifiedContainingBlock();
            switch (Inset.Start, Inset.End)
            {
                // Both insets are auto: static alignment.
                case (null, null):
                    var sp = StaticPosition;
                    return AlignInLine(sp.Area, size + margin.Start + margin.End, sp.Align) + margin.Start;
                // One auto inset: the margin box is aligned to the edge of the stronger inset.
                case (not null, null):
                    return imcb.Start + margin.Start;
                case (null, not null):
                    return imcb.End - size - margin.End;
                default:
                    // Auto margins have already absorbed all of the free space.
                    if (Margin.Start is null || Margin.End is null)
                    {
                        return imcb.Start + margin.Start;
                    }

                    var marginBoxSize = size + margin.Start + margin.End;
                    var imcbSize = imcb.End - imcb.Start;
                    var edge = Alignment switch
                    {
                        OofAlignment.Center => AxisStaticEdge.Center,
                        OofAlignment.End => AxisStaticEdge.End,
                        OofAlignment.Normal or OofAlignment.Stretch or OofAlignment.Start => AxisStaticEdge.Start,
                        _ => throw new InvalidOperationException("invalid alignment"),
                    };
                    float marginBoxStart;
                    // Default overflow alignment for absolutely positioned boxes
                    // (https://www.w3.org/TR/css-align-3/#auto-safety-position).
                    if (marginBoxSize <= imcbSize || Alignment == OofAlignment.Normal)
                    {
                        // 1. Fits within the IMCB: align as specified.
                        marginBoxStart = AlignInLine(imcb, marginBoxSize, edge);
                    }
                    else
                    {
                        // The overflow limit rect is the bounding rect of the IMCB and the containing block, extended
                        // to infinity in the scrollable direction of a scroll container.
                        var limit = new Line<float>(MathF.Min(imcb.Start, 0f), LayoutMath.Max(imcb.End, CbSize));
                        if (IsScrollAxis)
                        {
                            limit = limit with { End = float.PositiveInfinity };
                        }

                        if (marginBoxSize <= limit.End - limit.Start)
                        {
                            // 2. Fits within the overflow limit rect: cover the IMCB and align as specified as far as
                            // possible without overflowing the limit.
                            var start = AlignInLine(imcb, marginBoxSize, edge);
                            marginBoxStart = LayoutMath.Max(MathF.Min(start, limit.End - marginBoxSize), limit.Start);
                        }
                        else
                        {
                            // 3. Start-align within the overflow limit rect.
                            marginBoxStart = AlignInLine(limit, marginBoxSize, AxisStaticEdge.Start);
                        }
                    }

                    return marginBoxStart + margin.Start;
            }
        }
    }
}
