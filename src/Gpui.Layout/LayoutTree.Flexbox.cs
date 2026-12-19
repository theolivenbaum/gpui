using System.Buffers;

namespace Gpui.Layout;

// Port of taffy/src/compute/flexbox.rs (Taffy 0.9.2), the CSS Flexible Box Layout algorithm
// (https://www.w3.org/TR/css-flexbox-1/#layout-algorithm). Step numbers refer to that section.
public sealed partial class LayoutTree
{
    private struct FlexItem
    {
        public NodeId Node;
        public int Order;
        public Size<float?> Size;
        public Size<float?> MinSize;
        public Size<float?> MaxSize;
        public AlignItems AlignSelf;
        public Point<Overflow> Overflow;
        public float ScrollbarWidth;
        public float FlexShrink;
        public float FlexGrow;
        public float ResolvedMinimumMainSize;
        public Rect<float?> Inset;
        public Rect<float> Margin;
        public Rect<bool> MarginIsAuto;
        public Rect<float> Padding;
        public Rect<float> Border;
        public float FlexBasis;
        public float InnerFlexBasis;
        public float Violation;
        public bool Frozen;
        public float ContentFlexFraction;
        public Size<float> HypotheticalInnerSize;
        public Size<float> HypotheticalOuterSize;
        public Size<float> TargetSize;
        public Size<float> OuterTargetSize;
        public float Baseline;
        public float OffsetMain;
        public float OffsetCross;

        public readonly bool IsScrollContainer => Overflow.X.IsScrollContainer() | Overflow.Y.IsScrollContainer();
    }

    private struct FlexLine
    {
        public int Start;
        public int Count;
        public float CrossSize;
        public float OffsetCross;
    }

    private struct AlgoConstants
    {
        public FlexDirection Dir;
        public bool IsRow;
        public bool IsColumn;
        public bool IsWrap;
        public bool IsWrapReverse;
        public Size<float?> MinSize;
        public Size<float?> MaxSize;
        public Rect<float> Margin;
        public Rect<float> Border;
        public Rect<float> ContentBoxInset;
        public Point<float> ScrollbarGutter;
        public Size<float> Gap;
        public AlignItems AlignItems;
        public AlignContent AlignContent;
        public JustifyContent? JustifyContent;
        public Size<float?> NodeOuterSize;
        public Size<float?> NodeInnerSize;
        public Size<float> ContainerSize;
        public Size<float> InnerContainerSize;
    }

    private static AlignItems ToAlignItems(AlignSelf value) => value switch
    {
        AlignSelf.Start => AlignItems.Start,
        AlignSelf.End => AlignItems.End,
        AlignSelf.FlexStart => AlignItems.FlexStart,
        AlignSelf.FlexEnd => AlignItems.FlexEnd,
        AlignSelf.Center => AlignItems.Center,
        AlignSelf.Baseline => AlignItems.Baseline,
        AlignSelf.Stretch => AlignItems.Stretch,
        _ => throw new ArgumentOutOfRangeException(nameof(value)),
    };

    private static AlignContent ToAlignContent(JustifyContent value) => value switch
    {
        JustifyContent.Start => AlignContent.Start,
        JustifyContent.End => AlignContent.End,
        JustifyContent.FlexStart => AlignContent.FlexStart,
        JustifyContent.FlexEnd => AlignContent.FlexEnd,
        JustifyContent.Center => AlignContent.Center,
        JustifyContent.Stretch => AlignContent.Stretch,
        JustifyContent.SpaceBetween => AlignContent.SpaceBetween,
        JustifyContent.SpaceEvenly => AlignContent.SpaceEvenly,
        JustifyContent.SpaceAround => AlignContent.SpaceAround,
        _ => throw new ArgumentOutOfRangeException(nameof(value)),
    };

    private LayoutOutput ComputeFlexboxLayout(NodeId node, in LayoutInput inputs)
    {
        ref readonly var style = ref StyleOf(node);
        var parentSize = inputs.ParentSize;
        var aspectRatio = style.AspectRatio;
        var padding = style.Padding.ResolveOrZero(parentSize.Width);
        var border = style.Border.ResolveOrZero(parentSize.Width);
        var paddingBorderSum = padding.SumAxes().Add(border.SumAxes());
        var boxSizingAdjustment = style.BoxSizing == BoxSizing.ContentBox ? paddingBorderSum : default;

        var minSize = style.MinSize.MaybeResolve(parentSize).MaybeApplyAspectRatio(aspectRatio).MaybeAdd(boxSizingAdjustment);
        var maxSize = style.MaxSize.MaybeResolve(parentSize).MaybeApplyAspectRatio(aspectRatio).MaybeAdd(boxSizingAdjustment);
        var clampedStyleSize = inputs.SizingMode == SizingMode.InherentSize
            ? style.Size.MaybeResolve(parentSize).MaybeApplyAspectRatio(aspectRatio).MaybeAdd(boxSizingAdjustment).MaybeClamp(minSize, maxSize)
            : default;

        var minMaxDefiniteSize = MinMaxDefiniteSize(minSize, maxSize);
        var styledBasedKnownDimensions = inputs.KnownDimensions.Or(minMaxDefiniteSize.Or(clampedStyleSize).MaybeMax(paddingBorderSum));

        // Short-circuit size computation when both dimensions are already known.
        if (inputs.RunMode == RunMode.ComputeSize
            && styledBasedKnownDimensions.Width is { } w && styledBasedKnownDimensions.Height is { } h)
        {
            return LayoutOutput.FromOuterSize(new Size<float>(w, h));
        }

        return ComputeFlexPreliminary(node, inputs with { KnownDimensions = styledBasedKnownDimensions });
    }

    private LayoutOutput ComputeFlexPreliminary(NodeId node, in LayoutInput inputs)
    {
        var knownDimensions = inputs.KnownDimensions;
        var constants = ComputeFlexConstants(StyleOf(node), knownDimensions, inputs.ParentSize);

        var childCount = ChildCountOf(node);
        var itemArray = ArrayPool<FlexItem>.Shared.Rent(Math.Max(childCount, 1));
        var lineArray = ArrayPool<FlexLine>.Shared.Rent(Math.Max(childCount, 1));
        try
        {
            // 9.1. Initial setup. Generate anonymous flex items.
            var itemCount = GenerateAnonymousFlexItems(node, constants, itemArray);
            var items = itemArray.AsSpan(0, itemCount);

            // 9.2. Line length determination.
            var availableSpace = DetermineAvailableSpace(knownDimensions, inputs.AvailableSpace, constants);

            // 9.3. Determine the flex base size and hypothetical main size of each item.
            DetermineFlexBaseSize(constants, availableSpace, items);

            // 9.4. Collect flex items into flex lines.
            var lineCount = CollectFlexLines(constants, availableSpace, items, lineArray);
            var lines = lineArray.AsSpan(0, lineCount);

            // 9.5. Determine the main size of the container.
            if (constants.NodeInnerSize.Main(constants.Dir) is { } innerMainSize)
            {
                var outerMainSize = innerMainSize + constants.ContentBoxInset.MainAxisSum(constants.Dir);
                constants.InnerContainerSize = constants.InnerContainerSize.WithMain(constants.Dir, innerMainSize);
                constants.ContainerSize = constants.ContainerSize.WithMain(constants.Dir, outerMainSize);
            }
            else
            {
                DetermineContainerMainSize(availableSpace, items, lines, ref constants);
                constants.NodeInnerSize = constants.NodeInnerSize.WithMain(constants.Dir, constants.InnerContainerSize.Main(constants.Dir));
                constants.NodeOuterSize = constants.NodeOuterSize.WithMain(constants.Dir, constants.ContainerSize.Main(constants.Dir));

                // Re-resolve percentage gaps against the now-known main size.
                ref readonly var style = ref StyleOf(node);
                var innerContainerSize = constants.InnerContainerSize.Main(constants.Dir);
                var newGap = style.Gap.Main(constants.Dir).MaybeResolve(innerContainerSize) ?? 0f;
                constants.Gap = constants.Gap.WithMain(constants.Dir, newGap);
            }

            // 9.7. Resolve the flexible lengths of all the flex items.
            foreach (ref var line in lines)
            {
                ResolveFlexibleLengths(items.Slice(line.Start, line.Count), constants);
            }

            // 9.4 (cont.) 7. Determine the hypothetical cross size of each item.
            foreach (ref var line in lines)
            {
                DetermineHypotheticalCrossSize(items.Slice(line.Start, line.Count), constants, availableSpace);
            }

            // Baselines are needed for line cross sizes.
            CalculateChildrenBaseLines(knownDimensions, availableSpace, items, lines, constants);

            // 8. Calculate the cross size of each flex line.
            CalculateCrossSize(items, lines, knownDimensions, constants);

            // 9. Handle 'align-content: stretch'.
            HandleAlignContentStretch(lines, knownDimensions, constants);

            // 11. Determine the used cross size of each flex item.
            DetermineUsedCrossSize(items, lines, constants);

            // 9.5. Main-axis alignment: 12. Distribute any remaining free space.
            DistributeRemainingFreeSpace(items, lines, constants);

            // 9.6. Cross-axis alignment: 13. Resolve cross-axis auto margins; 14. align-self.
            ResolveCrossAxisAutoMargins(items, lines, constants);

            // 15. Determine the flex container's used cross size.
            var totalLineCrossSize = DetermineContainerCrossSize(lines, knownDimensions, ref constants);

            if (inputs.RunMode == RunMode.ComputeSize)
            {
                return LayoutOutput.FromOuterSize(constants.ContainerSize);
            }

            // 16. Align all flex lines per 'align-content'.
            AlignFlexLinesPerAlignContent(lines, constants, totalLineCrossSize);

            // Final layout pass.
            var inflowContentSize = FinalFlexLayoutPass(items, lines, constants);

            // Absolutely positioned children.
            var absoluteContentSize = PerformFlexAbsoluteLayout(node, constants);

            // Hidden children.
            for (var order = 0; order < childCount; order++)
            {
                var child = ChildAt(node, order);
                if (StyleOf(child).Display == Display.None)
                {
                    SetUnroundedLayout(child, NodeLayout.WithOrder(order));
                    PerformChildLayout(child, default, default, LayoutSize.MaxContent, SizingMode.InherentSize, default);
                }
            }

            // 8.5. Flex container baselines.
            float? firstVerticalBaseline = null;
            if (lines.Length > 0 && lines[0].Count > 0)
            {
                var firstLine = items.Slice(lines[0].Start, lines[0].Count);
                var chosen = 0;
                for (var i = 0; i < firstLine.Length; i++)
                {
                    if (constants.IsColumn || firstLine[i].AlignSelf == AlignItems.Baseline)
                    {
                        chosen = i;
                        break;
                    }
                }

                ref readonly var child = ref firstLine[chosen];
                var offsetVertical = constants.IsRow ? child.OffsetCross : child.OffsetMain;
                firstVerticalBaseline = offsetVertical + child.Baseline;
            }

            return LayoutOutput.FromSizesAndBaselines(
                constants.ContainerSize,
                inflowContentSize.F32Max(absoluteContentSize),
                new Point<float?>(null, firstVerticalBaseline));
        }
        finally
        {
            ArrayPool<FlexItem>.Shared.Return(itemArray);
            ArrayPool<FlexLine>.Shared.Return(lineArray);
        }
    }

    private static AlgoConstants ComputeFlexConstants(in LayoutStyle style, Size<float?> knownDimensions, Size<float?> parentSize)
    {
        var dir = style.FlexDirection;
        var isRow = dir.IsRow();
        var isWrap = style.FlexWrap is FlexWrap.Wrap or FlexWrap.WrapReverse;
        var isWrapReverse = style.FlexWrap == FlexWrap.WrapReverse;

        var aspectRatio = style.AspectRatio;
        var margin = style.Margin.ResolveOrZero(parentSize.Width);
        var padding = style.Padding.ResolveOrZero(parentSize.Width);
        var border = style.Border.ResolveOrZero(parentSize.Width);
        var paddingBorderSum = padding.SumAxes().Add(border.SumAxes());
        var boxSizingAdjustment = style.BoxSizing == BoxSizing.ContentBox ? paddingBorderSum : default;

        var alignItems = style.AlignItems ?? AlignItems.Stretch;
        var alignContent = style.AlignContent ?? AlignContent.Stretch;

        var scrollbarGutter = LayoutMath.ScrollbarGutter(style);
        var contentBoxInset = padding.Add(border);
        contentBoxInset = contentBoxInset with
        {
            Right = contentBoxInset.Right + scrollbarGutter.X,
            Bottom = contentBoxInset.Bottom + scrollbarGutter.Y,
        };

        var nodeOuterSize = knownDimensions;
        var nodeInnerSize = nodeOuterSize.MaybeSub(contentBoxInset.SumAxes());
        var gap = style.Gap.ResolveOrZero(new Size<float?>(nodeInnerSize.Width ?? 0f, nodeInnerSize.Height ?? 0f));

        return new AlgoConstants
        {
            Dir = dir,
            IsRow = isRow,
            IsColumn = !isRow,
            IsWrap = isWrap,
            IsWrapReverse = isWrapReverse,
            MinSize = style.MinSize.MaybeResolve(parentSize).MaybeApplyAspectRatio(aspectRatio).MaybeAdd(boxSizingAdjustment),
            MaxSize = style.MaxSize.MaybeResolve(parentSize).MaybeApplyAspectRatio(aspectRatio).MaybeAdd(boxSizingAdjustment),
            Margin = margin,
            Border = border,
            Gap = gap,
            ContentBoxInset = contentBoxInset,
            ScrollbarGutter = scrollbarGutter,
            AlignItems = alignItems,
            AlignContent = alignContent,
            JustifyContent = style.JustifyContent,
            NodeOuterSize = nodeOuterSize,
            NodeInnerSize = nodeInnerSize,
            ContainerSize = default,
            InnerContainerSize = default,
        };
    }

    private int GenerateAnonymousFlexItems(NodeId node, in AlgoConstants constants, FlexItem[] items)
    {
        var count = 0;
        var childCount = ChildCountOf(node);
        var innerSize = constants.NodeInnerSize;
        for (var index = 0; index < childCount; index++)
        {
            var child = ChildAt(node, index);
            ref readonly var childStyle = ref StyleOf(child);
            if (childStyle.Position == Position.Absolute || childStyle.Display == Display.None)
            {
                continue;
            }

            var aspectRatio = childStyle.AspectRatio;
            var padding = childStyle.Padding.ResolveOrZero(innerSize.Width);
            var border = childStyle.Border.ResolveOrZero(innerSize.Width);
            var pbSum = padding.Add(border).SumAxes();
            var boxSizingAdjustment = childStyle.BoxSizing == BoxSizing.ContentBox ? pbSum : default;
            var margin = childStyle.Margin;

            items[count++] = new FlexItem
            {
                Node = child,
                Order = index,
                Size = childStyle.Size.MaybeResolve(innerSize).MaybeApplyAspectRatio(aspectRatio).MaybeAdd(boxSizingAdjustment),
                MinSize = childStyle.MinSize.MaybeResolve(innerSize).MaybeApplyAspectRatio(aspectRatio).MaybeAdd(boxSizingAdjustment),
                MaxSize = childStyle.MaxSize.MaybeResolve(innerSize).MaybeApplyAspectRatio(aspectRatio).MaybeAdd(boxSizingAdjustment),
                Inset = childStyle.Inset.MaybeResolve(innerSize),
                Margin = margin.ResolveOrZero(innerSize.Width),
                MarginIsAuto = new Rect<bool>(margin.Left.IsAuto, margin.Right.IsAuto, margin.Top.IsAuto, margin.Bottom.IsAuto),
                Padding = padding,
                Border = border,
                AlignSelf = childStyle.AlignSelf is { } alignSelf ? ToAlignItems(alignSelf) : constants.AlignItems,
                Overflow = childStyle.Overflow,
                ScrollbarWidth = childStyle.ScrollbarWidth,
                FlexGrow = childStyle.FlexGrow,
                FlexShrink = childStyle.FlexShrink,
            };
        }

        return count;
    }

    private static Size<AvailableSpace> DetermineAvailableSpace(Size<float?> knownDimensions, Size<AvailableSpace> outer, in AlgoConstants constants)
    {
        var width = knownDimensions.Width is { } nodeWidth
            ? AvailableSpace.Definite(nodeWidth - constants.ContentBoxInset.HorizontalSum())
            : outer.Width.MaybeSub(constants.Margin.HorizontalSum()).MaybeSub(constants.ContentBoxInset.HorizontalSum());
        var height = knownDimensions.Height is { } nodeHeight
            ? AvailableSpace.Definite(nodeHeight - constants.ContentBoxInset.VerticalSum())
            : outer.Height.MaybeSub(constants.Margin.VerticalSum()).MaybeSub(constants.ContentBoxInset.VerticalSum());
        return new Size<AvailableSpace>(width, height);
    }

    private void DetermineFlexBaseSize(in AlgoConstants constants, Size<AvailableSpace> availableSpace, Span<FlexItem> items)
    {
        var dir = constants.Dir;
        foreach (ref var child in items)
        {
            ref readonly var childStyle = ref StyleOf(child.Node);

            // Parent size for child sizing.
            var crossAxisParentSize = constants.NodeInnerSize.Cross(dir);
            var childParentSize = AxisHelpers.FromCross(dir, crossAxisParentSize);

            // Available space for child sizing.
            var crossAxisMarginSum = constants.Margin.CrossAxisSum(dir);
            var childMinCross = child.MinSize.Cross(dir).MaybeAdd(crossAxisMarginSum);
            var childMaxCross = child.MaxSize.Cross(dir).MaybeAdd(crossAxisMarginSum);
            var crossAvailable = availableSpace.Cross(dir);
            var crossAxisAvailableSpace = crossAvailable.Kind switch
            {
                AvailableSpaceKind.Definite => AvailableSpace.Definite((crossAxisParentSize ?? crossAvailable.Value).MaybeClamp(childMinCross, childMaxCross)),
                AvailableSpaceKind.MinContent => childMinCross is { } min ? AvailableSpace.Definite(min) : AvailableSpace.MinContent,
                AvailableSpaceKind.MaxContent => childMaxCross is { } max ? AvailableSpace.Definite(max) : AvailableSpace.MaxContent,
                _ => throw new InvalidOperationException("invalid available space"),
            };

            // Known dimensions for child sizing.
            var childKnownDimensions = child.Size.WithMain(dir, null);
            if (child.AlignSelf == AlignItems.Stretch
                && !child.MarginIsAuto.CrossStart(dir)
                && !child.MarginIsAuto.CrossEnd(dir)
                && childKnownDimensions.Cross(dir) is null)
            {
                childKnownDimensions = childKnownDimensions.WithCross(dir, crossAxisAvailableSpace.AsOption().MaybeSub(child.Margin.CrossAxisSum(dir)));
            }

            var containerWidth = constants.NodeInnerSize.Main(dir);
            var boxSizingAdjustment = childStyle.BoxSizing == BoxSizing.ContentBox
                ? childStyle.Padding.ResolveOrZero(containerWidth).Add(childStyle.Border.ResolveOrZero(containerWidth)).SumAxes().Main(dir)
                : 0f;
            var flexBasis = childStyle.FlexBasis.MaybeResolve(containerWidth).MaybeAdd(boxSizingAdjustment);

            // A. If the item has a definite used flex basis, that's the flex base size.
            // B. (aspect ratio) handled by the size resolution above.
            // C-E. Otherwise size the item into the available space using its used flex basis of content.
            if ((flexBasis ?? child.Size.Main(dir)) is { } definiteBasis)
            {
                child.FlexBasis = definiteBasis;
            }
            else
            {
                var mainAvailable = availableSpace.Main(dir).Kind == AvailableSpaceKind.MinContent
                    ? AvailableSpace.MinContent
                    : AvailableSpace.MaxContent;
                var childAvailableSpace = LayoutSize.MaxContent.WithMain(dir, mainAvailable).WithCross(dir, crossAxisAvailableSpace);
                child.FlexBasis = MeasureChildSize(
                    child.Node,
                    childKnownDimensions,
                    childParentSize,
                    childAvailableSpace,
                    SizingMode.ContentSize,
                    dir.MainAxis(),
                    default);
            }

            // Floor flex-basis by the padding + border sum (box-sizing: border-box).
            var paddingBorderSum = child.Padding.MainAxisSum(dir) + child.Border.MainAxisSum(dir);
            child.FlexBasis = LayoutMath.Max(child.FlexBasis, paddingBorderSum);

            // The hypothetical main size is the item's flex base size clamped by its used min and max main sizes
            // (and flooring the content box size at zero).
            child.InnerFlexBasis = child.FlexBasis - child.Padding.MainAxisSum(dir) - child.Border.MainAxisSum(dir);

            var paddingBorderAxesSums = child.Padding.Add(child.Border).SumAxes();
            // 4.5. Automatic minimum size of flex items: zero for scroll containers.
            var overflowMin = new Size<float?>(child.Overflow.X.MaybeIntoAutomaticMinSize(), child.Overflow.Y.MaybeIntoAutomaticMinSize());
            var styleMinMainSize = child.MinSize.Or(overflowMin).Main(dir);

            if (styleMinMainSize is { } styleMin)
            {
                child.ResolvedMinimumMainSize = styleMin;
            }
            else
            {
                var minContentAvailable = LayoutSize.MinContent.WithCross(dir, crossAxisAvailableSpace);
                var minContentMainSize = MeasureChildSize(
                    child.Node,
                    childKnownDimensions,
                    childParentSize,
                    minContentAvailable,
                    SizingMode.ContentSize,
                    dir.MainAxis(),
                    default);

                // 4.5. The content-based minimum size is the min-content size clamped by the specified and max
                // main sizes.
                var clamped = minContentMainSize.MaybeMin(child.Size.Main(dir)).MaybeMin(child.MaxSize.Main(dir));
                child.ResolvedMinimumMainSize = clamped.MaybeMax(paddingBorderAxesSums.Main(dir));
            }

            var hypotheticalInnerMinMain = child.ResolvedMinimumMainSize.MaybeMax(paddingBorderAxesSums.Main(dir));
            var hypotheticalInnerSize = child.FlexBasis.MaybeClamp(hypotheticalInnerMinMain, child.MaxSize.Main(dir));
            var hypotheticalOuterSize = hypotheticalInnerSize + child.Margin.MainAxisSum(dir);

            child.HypotheticalInnerSize = child.HypotheticalInnerSize.WithMain(dir, hypotheticalInnerSize);
            child.HypotheticalOuterSize = child.HypotheticalOuterSize.WithMain(dir, hypotheticalOuterSize);
        }
    }

    private static int CollectFlexLines(in AlgoConstants constants, Size<AvailableSpace> availableSpace, ReadOnlySpan<FlexItem> items, FlexLine[] lines)
    {
        if (!constants.IsWrap)
        {
            lines[0] = new FlexLine { Start = 0, Count = items.Length };
            return 1;
        }

        var mainAxisAvailableSpace = constants.MaxSize.Main(constants.Dir) is { } maxSize
            ? AvailableSpace.Definite((availableSpace.Main(constants.Dir).AsOption() ?? maxSize).MaybeMax(constants.MinSize.Main(constants.Dir)))
            : availableSpace.Main(constants.Dir);

        switch (mainAxisAvailableSpace.Kind)
        {
            // Under max-content, every item fits on one line.
            case AvailableSpaceKind.MaxContent:
                lines[0] = new FlexLine { Start = 0, Count = items.Length };
                return 1;

            // Under min-content, every item is on its own line.
            case AvailableSpaceKind.MinContent:
                for (var i = 0; i < items.Length; i++)
                {
                    lines[i] = new FlexLine { Start = i, Count = 1 };
                }

                return items.Length;

            case AvailableSpaceKind.Definite:
            {
                var available = mainAxisAvailableSpace.Value;
                var mainAxisGap = constants.Gap.Main(constants.Dir);
                var lineCount = 0;
                var start = 0;
                while (start < items.Length)
                {
                    // Each item is added to the line until the line would overflow; a line always holds at least
                    // one item.
                    var lineLength = 0f;
                    var end = items.Length;
                    for (var i = start; i < items.Length; i++)
                    {
                        var idx = i - start;
                        var gapContribution = idx == 0 ? 0f : mainAxisGap;
                        lineLength += items[i].HypotheticalOuterSize.Main(constants.Dir) + gapContribution;
                        if (lineLength > available && idx != 0)
                        {
                            end = i;
                            break;
                        }
                    }

                    lines[lineCount++] = new FlexLine { Start = start, Count = end - start };
                    start = end;
                }

                return lineCount;
            }

            default:
                throw new InvalidOperationException("invalid available space");
        }
    }

    private void DetermineContainerMainSize(Size<AvailableSpace> availableSpace, Span<FlexItem> items, Span<FlexLine> lines, ref AlgoConstants constants)
    {
        var dir = constants.Dir;
        var mainContentBoxInset = constants.ContentBoxInset.MainAxisSum(dir);

        float outerMainSize;
        if (constants.NodeOuterSize.Main(dir) is { } knownOuter)
        {
            outerMainSize = knownOuter;
        }
        else
        {
            var mainAvailable = availableSpace.Main(dir);
            switch (mainAvailable.Kind)
            {
                case AvailableSpaceKind.Definite:
                {
                    var longestLineLength = LongestLineLength(items, lines, constants);
                    var size = longestLineLength + mainContentBoxInset;
                    outerMainSize = lines.Length > 1 ? LayoutMath.Max(size, mainAvailable.Value) : size;
                    break;
                }

                case AvailableSpaceKind.MinContent when constants.IsWrap:
                    outerMainSize = LongestLineLength(items, lines, constants) + mainContentBoxInset;
                    break;

                case AvailableSpaceKind.MinContent:
                case AvailableSpaceKind.MaxContent:
                    outerMainSize = IntrinsicMainSize(availableSpace, items, lines, constants) + mainContentBoxInset;
                    break;

                default:
                    throw new InvalidOperationException("invalid available space");
            }
        }

        outerMainSize = outerMainSize
            .MaybeClamp(constants.MinSize.Main(dir), constants.MaxSize.Main(dir))
            .MaybeMax(mainContentBoxInset - constants.ScrollbarGutter.Main(dir));

        var innerMainSize = LayoutMath.Max(outerMainSize - mainContentBoxInset, 0f);
        constants.ContainerSize = constants.ContainerSize.WithMain(dir, outerMainSize);
        constants.InnerContainerSize = constants.InnerContainerSize.WithMain(dir, innerMainSize);
        constants.NodeInnerSize = constants.NodeInnerSize.WithMain(dir, innerMainSize);
    }

    private static float LongestLineLength(ReadOnlySpan<FlexItem> items, ReadOnlySpan<FlexLine> lines, in AlgoConstants constants)
    {
        var dir = constants.Dir;
        var longest = 0f;
        var any = false;
        foreach (ref readonly var line in lines)
        {
            var lineMainAxisGap = SumAxisGaps(constants.Gap.Main(dir), line.Count);
            var totalTargetSize = 0f;
            foreach (ref readonly var child in items.Slice(line.Start, line.Count))
            {
                var paddingBorderSum = child.Padding.Add(child.Border).MainAxisSum(dir);
                totalTargetSize += LayoutMath.Max(
                    child.FlexBasis.MaybeMax(child.MinSize.Main(dir)) + child.Margin.MainAxisSum(dir),
                    paddingBorderSum);
            }

            var length = totalTargetSize + lineMainAxisGap;
            longest = !any || length >= longest ? length : longest;
            any = true;
        }

        return longest;
    }

    private float IntrinsicMainSize(Size<AvailableSpace> availableSpace, Span<FlexItem> items, ReadOnlySpan<FlexLine> lines, in AlgoConstants constants)
    {
        // Determine the main size of the container under min- or max-content constraints: the largest sum of
        // the items' content contributions (https://www.w3.org/TR/css-flexbox-1/#intrinsic-main-sizes).
        var dir = constants.Dir;
        var mainContentBoxInset = constants.ContentBoxInset.MainAxisSum(dir);
        var mainSize = 0f;
        foreach (ref readonly var line in lines)
        {
            var lineItems = items.Slice(line.Start, line.Count);
            foreach (ref var item in lineItems)
            {
                var styleMin = item.MinSize.Main(dir);
                var stylePreferred = item.Size.Main(dir);
                var styleMax = item.MaxSize.Main(dir);

                // The spec says to clamp by the flex basis when the item cannot grow or shrink.
                var clampingBasis = ((float?)item.FlexBasis).MaybeMax(stylePreferred);
                var flexBasisMin = item.FlexShrink == 0f ? clampingBasis : null;
                var flexBasisMax = item.FlexGrow == 0f ? clampingBasis : null;

                var minMainSize = LayoutMath.Max(
                    (styleMin.MaybeMax(flexBasisMin) ?? flexBasisMin) ?? item.ResolvedMinimumMainSize,
                    item.ResolvedMinimumMainSize);
                var maxMainSize = (styleMax.MaybeMin(flexBasisMax) ?? flexBasisMax) ?? float.PositiveInfinity;

                float contentContribution;
                if (stylePreferred is { } pref && (maxMainSize <= minMainSize || maxMainSize <= pref))
                {
                    // If the clamping values are such that max <= min, we can avoid measuring the child.
                    contentContribution = LayoutMath.Max(LayoutMath.Min(pref, maxMainSize), minMainSize) + item.Margin.MainAxisSum(dir);
                }
                else if (maxMainSize <= minMainSize)
                {
                    contentContribution = minMainSize + item.Margin.MainAxisSum(dir);
                }
                else if (item.IsScrollContainer)
                {
                    // Scroll containers contribute their flex basis.
                    contentContribution = item.FlexBasis + item.Margin.MainAxisSum(dir);
                }
                else
                {
                    // Else compute the min- or max-content size and apply the clamping.
                    var crossAxisParentSize = constants.NodeInnerSize.Cross(dir);
                    var crossAxisMarginSum = constants.Margin.CrossAxisSum(dir);
                    var childMinCross = item.MinSize.Cross(dir).MaybeAdd(crossAxisMarginSum);
                    var childMaxCross = item.MaxSize.Cross(dir).MaybeAdd(crossAxisMarginSum);
                    var crossAvailable = availableSpace.Cross(dir);
                    if (crossAvailable.IsDefinite)
                    {
                        crossAvailable = AvailableSpace.Definite(crossAxisParentSize ?? crossAvailable.Value);
                    }

                    var crossAxisAvailableSpace = crossAvailable.MaybeClamp(childMinCross, childMaxCross);
                    var childAvailableSpace = availableSpace.WithCross(dir, crossAxisAvailableSpace);

                    var childKnownDimensions = item.Size.WithMain(dir, null);
                    if (item.AlignSelf == AlignItems.Stretch && childKnownDimensions.Cross(dir) is null)
                    {
                        childKnownDimensions = childKnownDimensions.WithCross(dir, crossAxisAvailableSpace.AsOption().MaybeSub(item.Margin.CrossAxisSum(dir)));
                    }

                    var contentMainSize = MeasureChildSize(
                        item.Node,
                        childKnownDimensions,
                        constants.NodeInnerSize,
                        childAvailableSpace,
                        SizingMode.InherentSize,
                        dir.MainAxis(),
                        default) + item.Margin.MainAxisSum(dir);

                    // Intrinsic sizes of column containers additionally floor at the flex basis.
                    contentContribution = constants.IsRow
                        ? LayoutMath.Max(contentMainSize.MaybeClamp(styleMin, styleMax), mainContentBoxInset)
                        : LayoutMath.Max(LayoutMath.Max(contentMainSize, item.FlexBasis).MaybeClamp(styleMin, styleMax), mainContentBoxInset);
                }

                var diff = contentContribution - item.FlexBasis;
                item.ContentFlexFraction = diff > 0f
                    ? diff / LayoutMath.Max(1f, item.FlexGrow)
                    : diff < 0f
                        ? diff / LayoutMath.Max(1f, item.FlexShrink * item.InnerFlexBasis)
                        : 0f;
            }

            // Taffy uses each item's own flex fraction rather than the line's largest one (as the spec says):
            // the spec's algorithm produces surprising results for items that cannot flex.
            var itemMainSizeSum = 0f;
            foreach (ref var item in lineItems)
            {
                var flexFraction = item.ContentFlexFraction;
                var flexContribution = flexFraction > 0f
                    ? LayoutMath.Max(1f, item.FlexGrow) * flexFraction
                    : flexFraction < 0f
                        ? LayoutMath.Max(1f, item.FlexShrink) * item.InnerFlexBasis * flexFraction
                        : 0f;
                var size = item.FlexBasis + flexContribution;
                item.OuterTargetSize = item.OuterTargetSize.WithMain(dir, size);
                item.TargetSize = item.TargetSize.WithMain(dir, size);
                itemMainSizeSum += size;
            }

            var gapSum = SumAxisGaps(constants.Gap.Main(dir), line.Count);
            mainSize = LayoutMath.Max(mainSize, itemMainSizeSum + gapSum);
        }

        return mainSize;
    }

    private static void ResolveFlexibleLengths(Span<FlexItem> line, in AlgoConstants constants)
    {
        var dir = constants.Dir;
        var totalMainAxisGap = SumAxisGaps(constants.Gap.Main(dir), line.Length);

        // 1. Determine the used flex factor.
        var totalHypotheticalOuterMainSize = 0f;
        foreach (ref readonly var child in line)
        {
            totalHypotheticalOuterMainSize += child.HypotheticalOuterSize.Main(dir);
        }

        var usedFlexFactor = totalMainAxisGap + totalHypotheticalOuterMainSize;
        var innerMain = constants.NodeInnerSize.Main(dir);
        var growing = usedFlexFactor < (innerMain ?? 0f);
        var shrinking = usedFlexFactor > (innerMain ?? 0f);
        var exactlySized = !growing & !shrinking;

        // 2. Size inflexible items.
        foreach (ref var child in line)
        {
            var innerTargetSize = child.HypotheticalInnerSize.Main(dir);
            child.TargetSize = child.TargetSize.WithMain(dir, innerTargetSize);

            if (exactlySized
                || (child.FlexGrow == 0f && child.FlexShrink == 0f)
                || (growing && child.FlexBasis > child.HypotheticalInnerSize.Main(dir))
                || (shrinking && child.FlexBasis < child.HypotheticalInnerSize.Main(dir)))
            {
                child.Frozen = true;
                child.OuterTargetSize = child.OuterTargetSize.WithMain(dir, innerTargetSize + child.Margin.MainAxisSum(dir));
            }
        }

        if (exactlySized)
        {
            return;
        }

        // 3. Calculate initial free space.
        var initialUsedSpace = totalMainAxisGap + UsedSpace(line, dir);
        var initialFreeSpace = innerMain.MaybeSub(initialUsedSpace) ?? 0f;

        // 4. Loop.
        while (true)
        {
            // a. Check for flexible items.
            var allFrozen = true;
            foreach (ref readonly var child in line)
            {
                if (!child.Frozen)
                {
                    allFrozen = false;
                    break;
                }
            }

            if (allFrozen)
            {
                break;
            }

            // b. Calculate the remaining free space.
            var usedSpace = totalMainAxisGap + UsedSpace(line, dir);
            var sumFlexGrow = 0f;
            var sumFlexShrink = 0f;
            foreach (ref readonly var child in line)
            {
                if (!child.Frozen)
                {
                    sumFlexGrow += child.FlexGrow;
                    sumFlexShrink += child.FlexShrink;
                }
            }

            float freeSpace;
            if (growing && sumFlexGrow < 1f)
            {
                freeSpace = (initialFreeSpace * sumFlexGrow - totalMainAxisGap).MaybeMin(innerMain.MaybeSub(usedSpace));
            }
            else if (shrinking && sumFlexShrink < 1f)
            {
                freeSpace = (initialFreeSpace * sumFlexShrink - totalMainAxisGap).MaybeMax(innerMain.MaybeSub(usedSpace));
            }
            else
            {
                freeSpace = innerMain.MaybeSub(usedSpace) ?? (usedFlexFactor - usedSpace);
            }

            // c. Distribute free space proportional to the flex factors.
            if (float.IsNormal(freeSpace))
            {
                if (growing && sumFlexGrow > 0f)
                {
                    foreach (ref var child in line)
                    {
                        if (!child.Frozen)
                        {
                            child.TargetSize = child.TargetSize.WithMain(dir, child.FlexBasis + freeSpace * (child.FlexGrow / sumFlexGrow));
                        }
                    }
                }
                else if (shrinking && sumFlexShrink > 0f)
                {
                    var sumScaledShrinkFactor = 0f;
                    foreach (ref readonly var child in line)
                    {
                        if (!child.Frozen)
                        {
                            sumScaledShrinkFactor += child.InnerFlexBasis * child.FlexShrink;
                        }
                    }

                    if (sumScaledShrinkFactor > 0f)
                    {
                        foreach (ref var child in line)
                        {
                            if (!child.Frozen)
                            {
                                var scaledShrinkFactor = child.InnerFlexBasis * child.FlexShrink;
                                child.TargetSize = child.TargetSize.WithMain(dir, child.FlexBasis + freeSpace * (scaledShrinkFactor / sumScaledShrinkFactor));
                            }
                        }
                    }
                }
            }

            // d. Fix min/max violations.
            var totalViolation = 0f;
            foreach (ref var child in line)
            {
                if (child.Frozen)
                {
                    continue;
                }

                float? resolvedMinMain = child.ResolvedMinimumMainSize;
                var maxMain = child.MaxSize.Main(dir);
                var clamped = LayoutMath.Max(child.TargetSize.Main(dir).MaybeClamp(resolvedMinMain, maxMain), 0f);
                child.Violation = clamped - child.TargetSize.Main(dir);
                child.TargetSize = child.TargetSize.WithMain(dir, clamped);
                child.OuterTargetSize = child.OuterTargetSize.WithMain(dir, clamped + child.Margin.MainAxisSum(dir));
                totalViolation += child.Violation;
            }

            // e. Freeze over-flexed items.
            foreach (ref var child in line)
            {
                if (child.Frozen)
                {
                    continue;
                }

                child.Frozen = totalViolation > 0f ? child.Violation > 0f
                    : totalViolation < 0f ? child.Violation < 0f
                    : true;
            }
        }
    }

    private static float UsedSpace(ReadOnlySpan<FlexItem> line, FlexDirection dir)
    {
        var sum = 0f;
        foreach (ref readonly var child in line)
        {
            sum += child.Frozen ? child.OuterTargetSize.Main(dir) : child.FlexBasis + child.Margin.MainAxisSum(dir);
        }

        return sum;
    }

    private void DetermineHypotheticalCrossSize(Span<FlexItem> line, in AlgoConstants constants, Size<AvailableSpace> availableSpace)
    {
        var dir = constants.Dir;
        foreach (ref var child in line)
        {
            var paddingBorderSum = child.Padding.Add(child.Border).CrossAxisSum(dir);
            var childKnownMain = AvailableSpace.Definite(constants.ContainerSize.Main(dir));
            var childCross = child.Size.Cross(dir)
                .MaybeClamp(child.MinSize.Cross(dir), child.MaxSize.Cross(dir))
                .MaybeMax(paddingBorderSum);
            var childAvailableCross = availableSpace.Cross(dir)
                .MaybeClamp(child.MinSize.Cross(dir), child.MaxSize.Cross(dir))
                .MaybeMax(paddingBorderSum);

            float childInnerCross;
            if (childCross is { } definiteCross)
            {
                childInnerCross = definiteCross;
            }
            else
            {
                var known = new Size<float?>(
                    constants.IsRow ? child.TargetSize.Width : childCross,
                    constants.IsRow ? childCross : child.TargetSize.Height);
                var available = new Size<AvailableSpace>(
                    constants.IsRow ? childKnownMain : childAvailableCross,
                    constants.IsRow ? childAvailableCross : childKnownMain);
                var measured = MeasureChildSize(child.Node, known, constants.NodeInnerSize, available, SizingMode.ContentSize, dir.CrossAxis(), default);
                childInnerCross = LayoutMath.Max(measured.MaybeClamp(child.MinSize.Cross(dir), child.MaxSize.Cross(dir)), paddingBorderSum);
            }

            var childOuterCross = childInnerCross + child.Margin.CrossAxisSum(dir);
            child.HypotheticalInnerSize = child.HypotheticalInnerSize.WithCross(dir, childInnerCross);
            child.HypotheticalOuterSize = child.HypotheticalOuterSize.WithCross(dir, childOuterCross);
        }
    }

    private void CalculateChildrenBaseLines(Size<float?> nodeSize, Size<AvailableSpace> availableSpace, Span<FlexItem> items, ReadOnlySpan<FlexLine> lines, in AlgoConstants constants)
    {
        // Only row containers align items on baselines.
        if (!constants.IsRow)
        {
            return;
        }

        foreach (ref readonly var line in lines)
        {
            var lineItems = items.Slice(line.Start, line.Count);

            // A single baseline-aligned item in a line has nothing to align with.
            var baselineChildCount = 0;
            foreach (ref readonly var child in lineItems)
            {
                if (child.AlignSelf == AlignItems.Baseline)
                {
                    baselineChildCount++;
                }
            }

            if (baselineChildCount <= 1)
            {
                continue;
            }

            foreach (ref var child in lineItems)
            {
                if (child.AlignSelf != AlignItems.Baseline)
                {
                    continue;
                }

                var output = PerformChildLayout(
                    child.Node,
                    new Size<float?>(
                        constants.IsRow ? child.TargetSize.Width : child.HypotheticalInnerSize.Width,
                        constants.IsRow ? child.HypotheticalInnerSize.Height : child.TargetSize.Height),
                    constants.NodeInnerSize,
                    new Size<AvailableSpace>(
                        constants.IsRow ? AvailableSpace.Definite(constants.ContainerSize.Width) : availableSpace.Width.MaybeSet(nodeSize.Width),
                        constants.IsRow ? availableSpace.Height.MaybeSet(nodeSize.Height) : AvailableSpace.Definite(constants.ContainerSize.Height)),
                    SizingMode.ContentSize,
                    default);

                child.Baseline = (output.FirstBaselines.Y ?? output.Size.Height) + child.Margin.Top;
            }
        }
    }

    private static void CalculateCrossSize(Span<FlexItem> items, Span<FlexLine> lines, Size<float?> nodeSize, in AlgoConstants constants)
    {
        var dir = constants.Dir;

        // If the container is single-line with a definite cross size, the line's cross size is the container's
        // inner cross size.
        if (!constants.IsWrap && nodeSize.Cross(dir) is { } nodeCross)
        {
            var crossAxisPaddingBorder = constants.ContentBoxInset.CrossAxisSum(dir);
            lines[0].CrossSize = LayoutMath.Max(
                nodeCross.MaybeClamp(constants.MinSize.Cross(dir), constants.MaxSize.Cross(dir)) - crossAxisPaddingBorder,
                0f);
            return;
        }

        // Otherwise each line's cross size is its largest outer hypothetical cross size, accounting for baselines.
        foreach (ref var line in lines)
        {
            var lineItems = items.Slice(line.Start, line.Count);
            var maxBaseline = 0f;
            foreach (ref readonly var child in lineItems)
            {
                maxBaseline = LayoutMath.Max(maxBaseline, child.Baseline);
            }

            var crossSize = 0f;
            foreach (ref readonly var child in lineItems)
            {
                var contribution = child.AlignSelf == AlignItems.Baseline
                    && !child.MarginIsAuto.CrossStart(dir)
                    && !child.MarginIsAuto.CrossEnd(dir)
                    ? maxBaseline - child.Baseline + child.HypotheticalOuterSize.Cross(dir)
                    : child.HypotheticalOuterSize.Cross(dir);
                crossSize = LayoutMath.Max(crossSize, contribution);
            }

            line.CrossSize = crossSize;
        }

        // A single line is clamped by the container's min and max cross sizes.
        if (!constants.IsWrap)
        {
            var crossAxisPaddingBorder = constants.ContentBoxInset.CrossAxisSum(dir);
            lines[0].CrossSize = lines[0].CrossSize.MaybeClamp(
                constants.MinSize.Cross(dir).MaybeSub(crossAxisPaddingBorder),
                constants.MaxSize.Cross(dir).MaybeSub(crossAxisPaddingBorder));
        }
    }

    private static void HandleAlignContentStretch(Span<FlexLine> lines, Size<float?> nodeSize, in AlgoConstants constants)
    {
        if (constants.AlignContent != AlignContent.Stretch)
        {
            return;
        }

        var dir = constants.Dir;
        var crossAxisPaddingBorder = constants.ContentBoxInset.CrossAxisSum(dir);
        var crossMinSize = constants.MinSize.Cross(dir);
        var crossMaxSize = constants.MaxSize.Cross(dir);
        var containerMinInnerCross = (nodeSize.Cross(dir) ?? crossMinSize) is { } c
            ? LayoutMath.Max(c.MaybeClamp(crossMinSize, crossMaxSize) - crossAxisPaddingBorder, 0f)
            : 0f;

        var totalCrossAxisGap = SumAxisGaps(constants.Gap.Cross(dir), lines.Length);
        var linesTotalCross = totalCrossAxisGap;
        foreach (ref readonly var line in lines)
        {
            linesTotalCross += line.CrossSize;
        }

        if (linesTotalCross < containerMinInnerCross)
        {
            var addition = (containerMinInnerCross - linesTotalCross) / lines.Length;
            foreach (ref var line in lines)
            {
                line.CrossSize += addition;
            }
        }
    }

    private void DetermineUsedCrossSize(Span<FlexItem> items, ReadOnlySpan<FlexLine> lines, in AlgoConstants constants)
    {
        var dir = constants.Dir;
        foreach (ref readonly var line in lines)
        {
            var lineCrossSize = line.CrossSize;
            foreach (ref var child in items.Slice(line.Start, line.Count))
            {
                ref readonly var childStyle = ref StyleOf(child.Node);
                float targetCross;
                if (child.AlignSelf == AlignItems.Stretch
                    && !child.MarginIsAuto.CrossStart(dir)
                    && !child.MarginIsAuto.CrossEnd(dir)
                    && childStyle.Size.Cross(dir).IsAuto)
                {
                    // For some reason this particular usage of max_width is an exception to the rule that
                    // max_width's transfer using the aspect_ratio (if set). Both Chrome and Firefox agree.
                    var padding = childStyle.Padding.ResolveOrZero(constants.NodeInnerSize.Width);
                    var border = childStyle.Border.ResolveOrZero(constants.NodeInnerSize.Width);
                    var pbSum = padding.Add(border).SumAxes();
                    var boxSizingAdjustment = childStyle.BoxSizing == BoxSizing.ContentBox ? pbSum : default;
                    var maxSizeIgnoringAspectRatio = childStyle.MaxSize.MaybeResolve(constants.NodeInnerSize).MaybeAdd(boxSizingAdjustment);
                    targetCross = (lineCrossSize - child.Margin.CrossAxisSum(dir))
                        .MaybeClamp(child.MinSize.Cross(dir), maxSizeIgnoringAspectRatio.Cross(dir));
                }
                else
                {
                    targetCross = child.HypotheticalInnerSize.Cross(dir);
                }

                child.TargetSize = child.TargetSize.WithCross(dir, targetCross);
                child.OuterTargetSize = child.OuterTargetSize.WithCross(dir, targetCross + child.Margin.CrossAxisSum(dir));
            }
        }
    }

    private static void DistributeRemainingFreeSpace(Span<FlexItem> items, ReadOnlySpan<FlexLine> lines, in AlgoConstants constants)
    {
        var dir = constants.Dir;
        foreach (ref readonly var line in lines)
        {
            var lineItems = items.Slice(line.Start, line.Count);
            var totalMainAxisGap = SumAxisGaps(constants.Gap.Main(dir), lineItems.Length);
            var usedSpace = totalMainAxisGap;
            var numAutoMargins = 0;
            foreach (ref readonly var child in lineItems)
            {
                usedSpace += child.OuterTargetSize.Main(dir);
                if (child.MarginIsAuto.MainStart(dir))
                {
                    numAutoMargins++;
                }

                if (child.MarginIsAuto.MainEnd(dir))
                {
                    numAutoMargins++;
                }
            }

            var freeSpace = constants.InnerContainerSize.Main(dir) - usedSpace;

            if (freeSpace > 0f && numAutoMargins > 0)
            {
                var margin = freeSpace / numAutoMargins;
                foreach (ref var child in lineItems)
                {
                    if (child.MarginIsAuto.MainStart(dir))
                    {
                        child.Margin = constants.IsRow ? child.Margin with { Left = margin } : child.Margin with { Top = margin };
                    }

                    if (child.MarginIsAuto.MainEnd(dir))
                    {
                        child.Margin = constants.IsRow ? child.Margin with { Right = margin } : child.Margin with { Bottom = margin };
                    }
                }
            }
            else
            {
                var numItems = lineItems.Length;
                var layoutReverse = dir.IsReverse();
                var gap = constants.Gap.Main(dir);
                const bool isSafe = false; // TODO: safe alignment, as Taffy.
                var rawJustifyContentMode = constants.JustifyContent is { } jc ? ToAlignContent(jc) : AlignContent.FlexStart;
                var justifyContentMode = ApplyAlignmentFallback(freeSpace, numItems, rawJustifyContentMode, isSafe);

                for (var i = 0; i < numItems; i++)
                {
                    ref var child = ref layoutReverse ? ref lineItems[numItems - 1 - i] : ref lineItems[i];
                    child.OffsetMain = ComputeAlignmentOffset(freeSpace, numItems, gap, justifyContentMode, layoutReverse, i == 0);
                }
            }
        }
    }

    private static void ResolveCrossAxisAutoMargins(Span<FlexItem> items, ReadOnlySpan<FlexLine> lines, in AlgoConstants constants)
    {
        var dir = constants.Dir;
        foreach (ref readonly var line in lines)
        {
            var lineItems = items.Slice(line.Start, line.Count);
            var lineCrossSize = line.CrossSize;
            var maxBaseline = 0f;
            foreach (ref readonly var child in lineItems)
            {
                maxBaseline = LayoutMath.Max(maxBaseline, child.Baseline);
            }

            foreach (ref var child in lineItems)
            {
                var freeSpace = lineCrossSize - child.OuterTargetSize.Cross(dir);
                var autoStart = child.MarginIsAuto.CrossStart(dir);
                var autoEnd = child.MarginIsAuto.CrossEnd(dir);
                if (autoStart && autoEnd)
                {
                    child.Margin = constants.IsRow
                        ? child.Margin with { Top = freeSpace / 2f, Bottom = freeSpace / 2f }
                        : child.Margin with { Left = freeSpace / 2f, Right = freeSpace / 2f };
                }
                else if (autoStart)
                {
                    child.Margin = constants.IsRow ? child.Margin with { Top = freeSpace } : child.Margin with { Left = freeSpace };
                }
                else if (autoEnd)
                {
                    child.Margin = constants.IsRow ? child.Margin with { Bottom = freeSpace } : child.Margin with { Right = freeSpace };
                }
                else
                {
                    // 14. Align all flex items along the cross axis.
                    child.OffsetCross = AlignFlexItemAlongCrossAxis(child, freeSpace, maxBaseline, constants);
                }
            }
        }
    }

    private static float AlignFlexItemAlongCrossAxis(in FlexItem child, float freeSpace, float maxBaseline, in AlgoConstants constants) =>
        child.AlignSelf switch
        {
            AlignItems.Start => 0f,
            AlignItems.FlexStart => constants.IsWrapReverse ? freeSpace : 0f,
            AlignItems.End => freeSpace,
            AlignItems.FlexEnd => constants.IsWrapReverse ? 0f : freeSpace,
            AlignItems.Center => freeSpace / 2f,
            AlignItems.Baseline => constants.IsRow
                ? maxBaseline - child.Baseline
                // Until column baselines are supported, baseline acts as flex-start.
                : constants.IsWrapReverse ? freeSpace : 0f,
            AlignItems.Stretch => constants.IsWrapReverse ? freeSpace : 0f,
            _ => throw new InvalidOperationException("invalid align-self"),
        };

    private static float DetermineContainerCrossSize(ReadOnlySpan<FlexLine> lines, Size<float?> nodeSize, ref AlgoConstants constants)
    {
        var dir = constants.Dir;
        var totalCrossAxisGap = SumAxisGaps(constants.Gap.Cross(dir), lines.Length);
        var totalLineCrossSize = 0f;
        foreach (ref readonly var line in lines)
        {
            totalLineCrossSize += line.CrossSize;
        }

        var paddingBorderSum = constants.ContentBoxInset.CrossAxisSum(dir);
        var crossScrollbarGutter = constants.ScrollbarGutter.Cross(dir);

        var outerContainerSize = LayoutMath.Max(
            (nodeSize.Cross(dir) ?? (totalLineCrossSize + totalCrossAxisGap + paddingBorderSum))
                .MaybeClamp(constants.MinSize.Cross(dir), constants.MaxSize.Cross(dir)),
            paddingBorderSum - crossScrollbarGutter);
        var innerContainerSize = LayoutMath.Max(outerContainerSize - paddingBorderSum, 0f);

        constants.ContainerSize = constants.ContainerSize.WithCross(dir, outerContainerSize);
        constants.InnerContainerSize = constants.InnerContainerSize.WithCross(dir, innerContainerSize);
        return totalLineCrossSize;
    }

    private static void AlignFlexLinesPerAlignContent(Span<FlexLine> lines, in AlgoConstants constants, float totalCrossSize)
    {
        var numLines = lines.Length;
        var gap = constants.Gap.Cross(constants.Dir);
        var totalCrossAxisGap = SumAxisGaps(gap, numLines);
        var freeSpace = constants.InnerContainerSize.Cross(constants.Dir) - totalCrossSize - totalCrossAxisGap;
        const bool isSafe = false; // TODO: safe alignment, as Taffy.
        var alignContentMode = ApplyAlignmentFallback(freeSpace, numLines, constants.AlignContent, isSafe);

        for (var i = 0; i < numLines; i++)
        {
            ref var line = ref constants.IsWrapReverse ? ref lines[numLines - 1 - i] : ref lines[i];
            line.OffsetCross = ComputeAlignmentOffset(freeSpace, numLines, gap, alignContentMode, constants.IsWrapReverse, i == 0);
        }
    }

    private Size<float> FinalFlexLayoutPass(Span<FlexItem> items, Span<FlexLine> lines, in AlgoConstants constants)
    {
        var totalOffsetCross = constants.ContentBoxInset.CrossStart(constants.Dir);
        var contentSize = default(Size<float>);

        for (var l = 0; l < lines.Length; l++)
        {
            ref var line = ref constants.IsWrapReverse ? ref lines[lines.Length - 1 - l] : ref lines[l];
            CalculateLayoutLine(items.Slice(line.Start, line.Count), ref line, ref totalOffsetCross, ref contentSize, constants);
        }

        contentSize = new Size<float>(
            contentSize.Width + constants.ContentBoxInset.Right - constants.Border.Right - constants.ScrollbarGutter.X,
            contentSize.Height + constants.ContentBoxInset.Bottom - constants.Border.Bottom - constants.ScrollbarGutter.Y);
        return contentSize;
    }

    private void CalculateLayoutLine(Span<FlexItem> lineItems, ref FlexLine line, ref float totalOffsetCross, ref Size<float> contentSize, in AlgoConstants constants)
    {
        var dir = constants.Dir;
        var totalOffsetMain = constants.ContentBoxInset.MainStart(dir);
        var lineOffsetCross = line.OffsetCross;
        var reverse = dir.IsReverse();
        for (var i = 0; i < lineItems.Length; i++)
        {
            ref var item = ref reverse ? ref lineItems[lineItems.Length - 1 - i] : ref lineItems[i];
            CalculateFlexItem(ref item, ref totalOffsetMain, totalOffsetCross, lineOffsetCross, ref contentSize, constants);
        }

        totalOffsetCross += lineOffsetCross + line.CrossSize;
    }

    private void CalculateFlexItem(ref FlexItem item, ref float totalOffsetMain, float totalOffsetCross, float lineOffsetCross, ref Size<float> totalContentSize, in AlgoConstants constants)
    {
        var dir = constants.Dir;
        var layoutOutput = PerformChildLayout(
            item.Node,
            item.TargetSize.ToOptions(),
            constants.NodeInnerSize,
            constants.ContainerSize.ToAvailable(),
            SizingMode.ContentSize,
            default);
        var size = layoutOutput.Size;
        var contentSize = layoutOutput.ContentSize;

        var offsetMain = totalOffsetMain
            + item.OffsetMain
            + item.Margin.MainStart(dir)
            + ((item.Inset.MainStart(dir) ?? -item.Inset.MainEnd(dir)) ?? 0f);
        var offsetCross = totalOffsetCross
            + item.OffsetCross
            + lineOffsetCross
            + item.Margin.CrossStart(dir)
            + ((item.Inset.CrossStart(dir) ?? -item.Inset.CrossEnd(dir)) ?? 0f);

        if (dir.IsRow())
        {
            var baselineOffsetCross = totalOffsetCross + item.OffsetCross + item.Margin.CrossStart(dir);
            var innerBaseline = layoutOutput.FirstBaselines.Y ?? size.Height;
            item.Baseline = baselineOffsetCross + innerBaseline;
        }
        else
        {
            var baselineOffsetMain = totalOffsetMain + item.OffsetMain + item.Margin.MainStart(dir);
            var innerBaseline = layoutOutput.FirstBaselines.Y ?? size.Height;
            item.Baseline = baselineOffsetMain + innerBaseline;
        }

        var location = dir.IsRow() ? new Point<float>(offsetMain, offsetCross) : new Point<float>(offsetCross, offsetMain);
        SetUnroundedLayout(item.Node, new NodeLayout
        {
            Order = item.Order,
            Size = size,
            ContentSize = contentSize,
            ScrollbarSize = LayoutMath.ScrollbarSize(item.Overflow, item.ScrollbarWidth),
            Location = location,
            Padding = item.Padding,
            Border = item.Border,
            Margin = item.Margin,
        });

        totalOffsetMain += item.OffsetMain + item.Margin.MainAxisSum(dir) + size.Main(dir);
        totalContentSize = totalContentSize.F32Max(ContentSizeContribution(location, size, contentSize, item.Overflow));
    }

    private Size<float> PerformFlexAbsoluteLayout(NodeId node, in AlgoConstants constants)
    {
        var dir = constants.Dir;
        var containerWidth = constants.ContainerSize.Width;
        var containerHeight = constants.ContainerSize.Height;
        var insetRelativeSize = constants.ContainerSize
            .Sub(constants.Border.SumAxes())
            .Sub(new Size<float>(constants.ScrollbarGutter.X, constants.ScrollbarGutter.Y));

        var contentSize = default(Size<float>);
        var childCount = ChildCountOf(node);
        for (var order = 0; order < childCount; order++)
        {
            var child = ChildAt(node, order);
            ref readonly var childStyle = ref StyleOf(child);

            // Skip hidden and in-flow children.
            if (childStyle.Display == Display.None || childStyle.Position != Position.Absolute)
            {
                continue;
            }

            var overflow = childStyle.Overflow;
            var scrollbarWidth = childStyle.ScrollbarWidth;
            var aspectRatio = childStyle.AspectRatio;
            var alignSelf = childStyle.AlignSelf is { } a ? ToAlignItems(a) : constants.AlignItems;
            var margin = childStyle.Margin.ResolveToOption(insetRelativeSize.Width);
            var padding = childStyle.Padding.ResolveOrZero((float?)insetRelativeSize.Width);
            var border = childStyle.Border.ResolveOrZero((float?)insetRelativeSize.Width);
            var paddingBorderSum = padding.Add(border).SumAxes();
            var boxSizingAdjustment = childStyle.BoxSizing == BoxSizing.ContentBox ? paddingBorderSum : default;

            // Resolve inset.
            var left = childStyle.Inset.Left.MaybeResolve(insetRelativeSize.Width);
            var right = childStyle.Inset.Right.MaybeResolve(insetRelativeSize.Width);
            var top = childStyle.Inset.Top.MaybeResolve(insetRelativeSize.Height);
            var bottom = childStyle.Inset.Bottom.MaybeResolve(insetRelativeSize.Height);

            // Compute known dimensions from min/max/inherent size styles.
            var insetRelative = insetRelativeSize.ToOptions();
            var styleSize = childStyle.Size.MaybeResolve(insetRelative).MaybeApplyAspectRatio(aspectRatio).MaybeAdd(boxSizingAdjustment);
            var minSize = childStyle.MinSize.MaybeResolve(insetRelative)
                .MaybeApplyAspectRatio(aspectRatio)
                .MaybeAdd(boxSizingAdjustment)
                .Or(paddingBorderSum.ToOptions())
                .MaybeMax(paddingBorderSum);
            var maxSize = childStyle.MaxSize.MaybeResolve(insetRelative).MaybeApplyAspectRatio(aspectRatio).MaybeAdd(boxSizingAdjustment);
            var knownDimensions = styleSize.MaybeClamp(minSize, maxSize);

            // Fill in width from left/right and reapply aspect ratio if:
            //   - Width is not already known
            //   - Item has both left and right inset properties set
            if (knownDimensions.Width is null && left is { } l && right is { } r)
            {
                var newWidthRaw = insetRelativeSize.Width.MaybeSub(margin.Left).MaybeSub(margin.Right) - l - r;
                knownDimensions = knownDimensions with { Width = LayoutMath.Max(newWidthRaw, 0f) };
                knownDimensions = knownDimensions.MaybeApplyAspectRatio(aspectRatio).MaybeClamp(minSize, maxSize);
            }

            // Fill in height from top/bottom and reapply aspect ratio likewise.
            if (knownDimensions.Height is null && top is { } t && bottom is { } b)
            {
                var newHeightRaw = insetRelativeSize.Height.MaybeSub(margin.Top).MaybeSub(margin.Bottom) - t - b;
                knownDimensions = knownDimensions with { Height = LayoutMath.Max(newHeightRaw, 0f) };
                knownDimensions = knownDimensions.MaybeApplyAspectRatio(aspectRatio).MaybeClamp(minSize, maxSize);
            }

            var childAvailable = new Size<AvailableSpace>(
                AvailableSpace.Definite(containerWidth.MaybeClamp(minSize.Width, maxSize.Width)),
                AvailableSpace.Definite(containerHeight.MaybeClamp(minSize.Height, maxSize.Height)));
            var measuredSize = MeasureChildSizeBoth(child, knownDimensions, constants.NodeInnerSize, childAvailable, SizingMode.InherentSize, default);
            var finalSize = knownDimensions.UnwrapOr(measuredSize).MaybeClamp(minSize, maxSize);

            var layoutOutput = PerformChildLayout(child, finalSize.ToOptions(), constants.NodeInnerSize, childAvailable, SizingMode.InherentSize, default);

            var nonAutoMargin = new Rect<float>(margin.Left ?? 0f, margin.Right ?? 0f, margin.Top ?? 0f, margin.Bottom ?? 0f);
            var freeSpace = new Size<float>(
                constants.ContainerSize.Width - finalSize.Width - nonAutoMargin.HorizontalSum(),
                constants.ContainerSize.Height - finalSize.Height - nonAutoMargin.VerticalSum()).F32Max(default);

            // Expand auto margins to fill available space.
            var autoMarginWidthCount = (margin.Left is null ? 1 : 0) + (margin.Right is null ? 1 : 0);
            var autoMarginHeightCount = (margin.Top is null ? 1 : 0) + (margin.Bottom is null ? 1 : 0);
            var autoMarginWidth = autoMarginWidthCount > 0 ? freeSpace.Width / autoMarginWidthCount : 0f;
            var autoMarginHeight = autoMarginHeightCount > 0 ? freeSpace.Height / autoMarginHeightCount : 0f;
            var resolvedMargin = new Rect<float>(
                margin.Left ?? autoMarginWidth,
                margin.Right ?? autoMarginWidth,
                margin.Top ?? autoMarginHeight,
                margin.Bottom ?? autoMarginHeight);

            // Determine flex-relative insets.
            var (startMain, endMain) = constants.IsRow ? (left, right) : (top, bottom);
            var (startCross, endCross) = constants.IsRow ? (top, bottom) : (left, right);

            // Apply main-axis alignment.
            float offsetMain;
            if (startMain is { } sm)
            {
                offsetMain = sm + constants.Border.MainStart(dir) + resolvedMargin.MainStart(dir);
            }
            else if (endMain is { } em)
            {
                offsetMain = constants.ContainerSize.Main(dir)
                    - constants.Border.MainEnd(dir)
                    - constants.ScrollbarGutter.Main(dir)
                    - finalSize.Main(dir)
                    - em
                    - resolvedMargin.MainEnd(dir);
            }
            else
            {
                var justify = constants.JustifyContent ?? JustifyContent.Start;
                var mainStart = constants.ContentBoxInset.MainStart(dir) + resolvedMargin.MainStart(dir);
                var mainEnd = constants.ContainerSize.Main(dir)
                    - constants.ContentBoxInset.MainEnd(dir)
                    - finalSize.Main(dir)
                    - resolvedMargin.MainEnd(dir);
                var mainCenter = (constants.ContainerSize.Main(dir)
                    + constants.ContentBoxInset.MainStart(dir)
                    - constants.ContentBoxInset.MainEnd(dir)
                    - finalSize.Main(dir)
                    + resolvedMargin.MainStart(dir)
                    - resolvedMargin.MainEnd(dir)) / 2f;
                offsetMain = (justify, constants.IsWrapReverse) switch
                {
                    (JustifyContent.SpaceBetween, _)
                        or (JustifyContent.Start, _)
                        or (JustifyContent.Stretch, false)
                        or (JustifyContent.FlexStart, false)
                        or (JustifyContent.FlexEnd, true) => mainStart,
                    (JustifyContent.End, _)
                        or (JustifyContent.FlexEnd, false)
                        or (JustifyContent.FlexStart, true)
                        or (JustifyContent.Stretch, true) => mainEnd,
                    (JustifyContent.SpaceEvenly, _)
                        or (JustifyContent.SpaceAround, _)
                        or (JustifyContent.Center, _) => mainCenter,
                    _ => throw new InvalidOperationException("invalid justify-content"),
                };
            }

            // Apply cross-axis alignment.
            float offsetCross;
            if (startCross is { } sc)
            {
                offsetCross = sc + constants.Border.CrossStart(dir) + resolvedMargin.CrossStart(dir);
            }
            else if (endCross is { } ec)
            {
                offsetCross = constants.ContainerSize.Cross(dir)
                    - constants.Border.CrossEnd(dir)
                    - constants.ScrollbarGutter.Cross(dir)
                    - finalSize.Cross(dir)
                    - ec
                    - resolvedMargin.CrossEnd(dir);
            }
            else
            {
                var crossStart = constants.ContentBoxInset.CrossStart(dir) + resolvedMargin.CrossStart(dir);
                var crossEnd = constants.ContainerSize.Cross(dir)
                    - constants.ContentBoxInset.CrossEnd(dir)
                    - finalSize.Cross(dir)
                    - resolvedMargin.CrossEnd(dir);
                var crossCenter = (constants.ContainerSize.Cross(dir)
                    + constants.ContentBoxInset.CrossStart(dir)
                    - constants.ContentBoxInset.CrossEnd(dir)
                    - finalSize.Cross(dir)
                    + resolvedMargin.CrossStart(dir)
                    - resolvedMargin.CrossEnd(dir)) / 2f;
                offsetCross = (alignSelf, constants.IsWrapReverse) switch
                {
                    // Stretch alignment does not apply to absolutely positioned items: treat as flex-start.
                    (AlignItems.Start, _)
                        or (AlignItems.Baseline or AlignItems.Stretch or AlignItems.FlexStart, false)
                        or (AlignItems.FlexEnd, true) => crossStart,
                    (AlignItems.End, _)
                        or (AlignItems.Baseline or AlignItems.Stretch or AlignItems.FlexStart, true)
                        or (AlignItems.FlexEnd, false) => crossEnd,
                    (AlignItems.Center, _) => crossCenter,
                    _ => throw new InvalidOperationException("invalid align-self"),
                };
            }

            var location = constants.IsRow ? new Point<float>(offsetMain, offsetCross) : new Point<float>(offsetCross, offsetMain);
            SetUnroundedLayout(child, new NodeLayout
            {
                Order = order,
                Size = finalSize,
                ContentSize = layoutOutput.ContentSize,
                ScrollbarSize = LayoutMath.ScrollbarSize(overflow, scrollbarWidth),
                Location = location,
                Padding = padding,
                Border = border,
                Margin = resolvedMargin,
            });

            var contribution = new Size<float>(
                overflow.X == Overflow.Visible ? LayoutMath.Max(finalSize.Width, layoutOutput.ContentSize.Width) : finalSize.Width,
                overflow.Y == Overflow.Visible ? LayoutMath.Max(finalSize.Height, layoutOutput.ContentSize.Height) : finalSize.Height);
            if (contribution.Width > 0f && contribution.Height > 0f)
            {
                contentSize = contentSize.F32Max(new Size<float>(location.X + contribution.Width, location.Y + contribution.Height));
            }
        }

        return contentSize;
    }

    private static float SumAxisGaps(float gap, int numItems) => numItems <= 1 ? 0f : gap * (numItems - 1);

    /// <summary>How far a child extends its parent's content size. Port of <c>compute_content_size_contribution</c>.</summary>
    private static Size<float> ContentSizeContribution(Point<float> location, Size<float> size, Size<float> contentSize, Point<Overflow> overflow)
    {
        var contribution = new Size<float>(
            overflow.X == Overflow.Visible ? LayoutMath.Max(size.Width, contentSize.Width) : size.Width,
            overflow.Y == Overflow.Visible ? LayoutMath.Max(size.Height, contentSize.Height) : size.Height);
        return contribution.Width > 0f && contribution.Height > 0f
            ? new Size<float>(location.X + contribution.Width, location.Y + contribution.Height)
            : default;
    }

    // Port of taffy/src/compute/common/alignment.rs.
    private static AlignContent ApplyAlignmentFallback(float freeSpace, int numItems, AlignContent alignmentMode, bool isSafe)
    {
        // Fallback occurs in two cases:
        // 1. If there is only a single item being aligned and alignment is a distributed alignment keyword.
        // 2. If space is negative and alignment is a distributed alignment keyword.
        if (numItems <= 1 || freeSpace <= 0f)
        {
            (alignmentMode, isSafe) = alignmentMode switch
            {
                AlignContent.Stretch => (AlignContent.FlexStart, true),
                AlignContent.SpaceBetween => (AlignContent.FlexStart, true),
                AlignContent.SpaceAround => (AlignContent.Center, true),
                AlignContent.SpaceEvenly => (AlignContent.Center, true),
                AlignContent.Start or AlignContent.End or AlignContent.FlexStart or AlignContent.FlexEnd or AlignContent.Center => (alignmentMode, isSafe),
                _ => throw new ArgumentOutOfRangeException(nameof(alignmentMode)),
            };
        }

        // Safe alignment falls back to start when the alignment subject overflows.
        if (freeSpace <= 0f && isSafe)
        {
            alignmentMode = AlignContent.Start;
        }

        return alignmentMode;
    }

    private static float ComputeAlignmentOffset(float freeSpace, int numItems, float gap, AlignContent alignmentMode, bool layoutIsFlexReversed, bool isFirst)
    {
        if (isFirst)
        {
            return alignmentMode switch
            {
                AlignContent.Start => 0f,
                AlignContent.FlexStart => layoutIsFlexReversed ? freeSpace : 0f,
                AlignContent.End => freeSpace,
                AlignContent.FlexEnd => layoutIsFlexReversed ? 0f : freeSpace,
                AlignContent.Center => freeSpace / 2f,
                AlignContent.Stretch => 0f,
                AlignContent.SpaceBetween => 0f,
                AlignContent.SpaceAround => freeSpace >= 0f ? freeSpace / numItems / 2f : freeSpace / 2f,
                AlignContent.SpaceEvenly => freeSpace >= 0f ? freeSpace / (numItems + 1) : freeSpace / 2f,
                _ => throw new ArgumentOutOfRangeException(nameof(alignmentMode)),
            };
        }

        freeSpace = LayoutMath.Max(freeSpace, 0f);
        return gap + alignmentMode switch
        {
            AlignContent.Start or AlignContent.FlexStart or AlignContent.End or AlignContent.FlexEnd
                or AlignContent.Center or AlignContent.Stretch => 0f,
            AlignContent.SpaceBetween => freeSpace / (numItems - 1),
            AlignContent.SpaceAround => freeSpace / numItems,
            AlignContent.SpaceEvenly => freeSpace / (numItems + 1),
            _ => throw new ArgumentOutOfRangeException(nameof(alignmentMode)),
        };
    }
}
