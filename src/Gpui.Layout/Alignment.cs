namespace Gpui.Layout;

/// <summary>
/// A self- or item-alignment keyword with <c>normal</c>. Port of <c>taffy::AlignItemsKeyword</c> without
/// <c>self-start</c>/<c>self-end</c> (GPUI has neither, nor <c>safe</c>/<c>unsafe</c>, nor a direction other
/// than left-to-right, so alignments always have Taffy's default safety).
/// </summary>
internal enum AlignItemsKeyword : byte
{
    Normal,
    Start,
    End,
    FlexStart,
    FlexEnd,
    Center,
    Baseline,
    Stretch,
}

/// <summary>A content-distribution keyword with <c>normal</c>. Port of <c>taffy::AlignContentKeyword</c>.</summary>
internal enum AlignContentKeyword : byte
{
    Normal,
    Start,
    End,
    FlexStart,
    FlexEnd,
    Center,
    Stretch,
    SpaceBetween,
    SpaceEvenly,
    SpaceAround,
}

// Port of taffy/src/compute/common/alignment.rs (Taffy 0.16.1).
internal static class AlignmentMath
{
    public static AlignItemsKeyword Keyword(this AlignItems? value) => value switch
    {
        null => AlignItemsKeyword.Normal,
        AlignItems.Start => AlignItemsKeyword.Start,
        AlignItems.End => AlignItemsKeyword.End,
        AlignItems.FlexStart => AlignItemsKeyword.FlexStart,
        AlignItems.FlexEnd => AlignItemsKeyword.FlexEnd,
        AlignItems.Center => AlignItemsKeyword.Center,
        AlignItems.Baseline => AlignItemsKeyword.Baseline,
        AlignItems.Stretch => AlignItemsKeyword.Stretch,
        _ => throw new ArgumentOutOfRangeException(nameof(value)),
    };

    /// <summary>The keyword of an item's own alignment, or null for <c>auto</c> (defer to its container).</summary>
    public static AlignItemsKeyword? Keyword(this AlignSelf? value) => value switch
    {
        null => null,
        AlignSelf.Start => AlignItemsKeyword.Start,
        AlignSelf.End => AlignItemsKeyword.End,
        AlignSelf.FlexStart => AlignItemsKeyword.FlexStart,
        AlignSelf.FlexEnd => AlignItemsKeyword.FlexEnd,
        AlignSelf.Center => AlignItemsKeyword.Center,
        AlignSelf.Baseline => AlignItemsKeyword.Baseline,
        AlignSelf.Stretch => AlignItemsKeyword.Stretch,
        _ => throw new ArgumentOutOfRangeException(nameof(value)),
    };

    public static AlignContentKeyword Keyword(this AlignContent? value) => value switch
    {
        null => AlignContentKeyword.Normal,
        AlignContent.Start => AlignContentKeyword.Start,
        AlignContent.End => AlignContentKeyword.End,
        AlignContent.FlexStart => AlignContentKeyword.FlexStart,
        AlignContent.FlexEnd => AlignContentKeyword.FlexEnd,
        AlignContent.Center => AlignContentKeyword.Center,
        AlignContent.Stretch => AlignContentKeyword.Stretch,
        AlignContent.SpaceBetween => AlignContentKeyword.SpaceBetween,
        AlignContent.SpaceEvenly => AlignContentKeyword.SpaceEvenly,
        AlignContent.SpaceAround => AlignContentKeyword.SpaceAround,
        _ => throw new ArgumentOutOfRangeException(nameof(value)),
    };

    public static AlignContentKeyword Keyword(this JustifyContent? value) => value switch
    {
        null => AlignContentKeyword.Normal,
        JustifyContent.Start => AlignContentKeyword.Start,
        JustifyContent.End => AlignContentKeyword.End,
        JustifyContent.FlexStart => AlignContentKeyword.FlexStart,
        JustifyContent.FlexEnd => AlignContentKeyword.FlexEnd,
        JustifyContent.Center => AlignContentKeyword.Center,
        JustifyContent.Stretch => AlignContentKeyword.Stretch,
        JustifyContent.SpaceBetween => AlignContentKeyword.SpaceBetween,
        JustifyContent.SpaceEvenly => AlignContentKeyword.SpaceEvenly,
        JustifyContent.SpaceAround => AlignContentKeyword.SpaceAround,
        _ => throw new ArgumentOutOfRangeException(nameof(value)),
    };

    /// <summary>
    /// The first baseline of a child for baseline alignment: a scroll container's baseline is clamped to its border
    /// box, and synthesized from its bottom edge when it has none.
    /// </summary>
    public static float? ChildFirstBaseline(float? firstBaseline, float height, Overflow overflowY) =>
        overflowY.IsScrollContainer()
            ? LayoutMath.Max(MathF.Min(firstBaseline ?? height, height), 0f)
            : firstBaseline;

    /// <summary>
    /// Resolves the fallback of a content-distribution alignment (https://www.w3.org/TR/css-align-3/#distribution-values).
    /// </summary>
    public static AlignContentKeyword ApplyAlignmentFallback(float freeSpace, int numItems, AlignContentKeyword alignment)
    {
        var keyword = alignment == AlignContentKeyword.Normal ? AlignContentKeyword.Stretch : alignment;
        var isSafe = false;
        // 1. If there is only a single item being aligned or the items overflow the container, the distributed
        //    alignment keywords fall back to a positional keyword. The space-* fallbacks gain implicit safe semantics
        //    so step 2 can flip them to start on overflow, whereas stretch falls back to plain flex-start.
        if (numItems <= 1 || freeSpace <= 0f)
        {
            (keyword, isSafe) = keyword switch
            {
                AlignContentKeyword.Stretch => (AlignContentKeyword.FlexStart, isSafe),
                AlignContentKeyword.SpaceBetween => (AlignContentKeyword.FlexStart, true),
                AlignContentKeyword.SpaceAround or AlignContentKeyword.SpaceEvenly => (AlignContentKeyword.Center, true),
                _ => (keyword, isSafe),
            };
        }

        // 2. Safe alignment falls back to start whenever the alignment subject would overflow the alignment container.
        if (freeSpace <= 0f && isSafe)
        {
            keyword = AlignContentKeyword.Start;
        }

        return keyword;
    }

    /// <summary>The offset of one item (or line) along the axis being aligned.</summary>
    public static float ComputeAlignmentOffset(
        float freeSpace,
        int numItems,
        float gap,
        AlignContentKeyword alignment,
        bool layoutIsFlexReversed,
        bool isFirst)
    {
        if (isFirst)
        {
            return alignment switch
            {
                AlignContentKeyword.Start => 0f,
                AlignContentKeyword.FlexStart => layoutIsFlexReversed ? freeSpace : 0f,
                AlignContentKeyword.End => freeSpace,
                AlignContentKeyword.FlexEnd => layoutIsFlexReversed ? 0f : freeSpace,
                AlignContentKeyword.Center => freeSpace / 2f,
                AlignContentKeyword.Normal or AlignContentKeyword.Stretch => 0f,
                AlignContentKeyword.SpaceBetween => 0f,
                AlignContentKeyword.SpaceAround => freeSpace >= 0f ? freeSpace / numItems / 2f : freeSpace / 2f,
                AlignContentKeyword.SpaceEvenly => freeSpace >= 0f ? freeSpace / (numItems + 1) : freeSpace / 2f,
                _ => throw new ArgumentOutOfRangeException(nameof(alignment)),
            };
        }

        freeSpace = LayoutMath.Max(freeSpace, 0f);
        return gap + alignment switch
        {
            AlignContentKeyword.Start or AlignContentKeyword.FlexStart or AlignContentKeyword.End
                or AlignContentKeyword.FlexEnd or AlignContentKeyword.Center or AlignContentKeyword.Normal
                or AlignContentKeyword.Stretch => 0f,
            AlignContentKeyword.SpaceBetween => freeSpace / (numItems - 1),
            AlignContentKeyword.SpaceAround => freeSpace / numItems,
            AlignContentKeyword.SpaceEvenly => freeSpace / (numItems + 1),
            _ => throw new ArgumentOutOfRangeException(nameof(alignment)),
        };
    }

    /// <summary>The total size of the gaps between <paramref name="numItems"/> items.</summary>
    public static float SumAxisGaps(float gap, int numItems) => numItems <= 1 ? 0f : gap * (numItems - 1);
}
