namespace Gpui.Layout;

/// <summary>Identifies a node of a <see cref="LayoutTree"/>. Valid until the tree is cleared.</summary>
public readonly record struct NodeId(int Index)
{
    public override string ToString() => $"NodeId({Index})";
}

/// <summary>The computed layout of one node. Port of <c>taffy::tree::Layout</c>.</summary>
public readonly record struct NodeLayout
{
    /// <summary>The node's index among its parent's children, as Taffy's <c>order</c>.</summary>
    public int Order { get; init; }

    /// <summary>The top-left of the node's border box, relative to its parent's border box origin.</summary>
    public Point<float> Location { get; init; }

    /// <summary>The size of the node's border box.</summary>
    public Size<float> Size { get; init; }

    /// <summary>The size of the node's content, which may exceed <see cref="Size"/> when it overflows.</summary>
    public Size<float> ContentSize { get; init; }

    /// <summary>The space reserved for scrollbars (width for the vertical one, height for the horizontal one).</summary>
    public Size<float> ScrollbarSize { get; init; }

    /// <summary>Resolved border widths.</summary>
    public Rect<float> Border { get; init; }

    /// <summary>Resolved padding.</summary>
    public Rect<float> Padding { get; init; }

    /// <summary>Resolved margins (auto margins resolved to the space they took).</summary>
    public Rect<float> Margin { get; init; }

    /// <summary>The width of the content box.</summary>
    public float ContentBoxWidth => Size.Width - Padding.Left - Padding.Right - Border.Left - Border.Right;

    /// <summary>The height of the content box.</summary>
    public float ContentBoxHeight => Size.Height - Padding.Top - Padding.Bottom - Border.Top - Border.Bottom;

    /// <summary>How far the content can be scrolled horizontally.</summary>
    public float ScrollWidth => LayoutMath.Max(
        0f,
        ContentSize.Width + LayoutMath.Min(ScrollbarSize.Width, Size.Width) - Size.Width + Border.Right);

    /// <summary>How far the content can be scrolled vertically.</summary>
    public float ScrollHeight => LayoutMath.Max(
        0f,
        ContentSize.Height + LayoutMath.Min(ScrollbarSize.Height, Size.Height) - Size.Height + Border.Bottom);

    internal static NodeLayout WithOrder(int order) => new() { Order = order };
}

/// <summary>Whether a measure call is the final layout of a leaf or only a size probe.</summary>
public enum LeafMeasureMode : byte
{
    /// <summary>The algorithm is only computing a size (intrinsic sizing, flex basis, ...).</summary>
    ComputeSize,
    /// <summary>The final layout of the leaf: the size it is measured with is the one it will have.</summary>
    PerformLayout,
}

/// <summary>What a measure function found for a leaf's content.</summary>
/// <param name="Size">The size of the content box contents.</param>
/// <param name="FirstBaseline">
/// The distance from the top of the content to its first baseline (such as the first line of text), or null.
/// Items aligned with <see cref="AlignItems.Baseline"/> line up on it.
/// </param>
public readonly record struct LeafMeasurement(Size<float> Size, float? FirstBaseline = null);

/// <summary>Measures the content of a leaf node, such as text or an image.</summary>
/// <remarks>
/// Called during <see cref="LayoutTree.ComputeLayout"/>, possibly several times per node with different constraints
/// (results are cached per constraint kind). Implementations must not modify the tree.
/// </remarks>
public interface ILayoutMeasure
{
    /// <summary>
    /// Measures the content. <paramref name="knownDimensions"/> holds the dimensions the algorithm has already
    /// decided; return them unchanged. <paramref name="availableSpace"/> is the space for the content box.
    /// </summary>
    Size<float> Measure(Size<float?> knownDimensions, Size<AvailableSpace> availableSpace);

    /// <summary>
    /// Measures the content and reports its first baseline. Override to provide a baseline or to tell final
    /// layout from size probes; the default calls <see cref="Measure"/> and reports no baseline.
    /// </summary>
    LeafMeasurement MeasureLeaf(Size<float?> knownDimensions, Size<AvailableSpace> availableSpace, LeafMeasureMode mode) =>
        new(Measure(knownDimensions, availableSpace));
}
