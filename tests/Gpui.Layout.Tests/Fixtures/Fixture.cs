namespace Gpui.Layout.Tests.Fixtures;

/// <summary>Assertions used by the translated Taffy fixtures.</summary>
internal static class Fixture
{
    public static void Check(float expected, float actual, string what)
    {
        // Within 0.1, as taffy/tests/xml.rs compares layouts.
        if (!(MathF.Abs(actual - expected) < 0.1f))
        {
            Assert.Fail($"{what}: expected {expected}, actual {actual}");
        }
    }

    public static void CheckApprox(float expected, float actual, string what)
    {
        if (!(MathF.Abs(actual - expected) < 0.1f))
        {
            Assert.Fail($"{what}: expected {expected} (±0.1), actual {actual}");
        }
    }
}

/// <summary>The inline axis of a test text measure.</summary>
public enum WritingMode
{
    Horizontal,
    Vertical,
}

/// <summary>
/// Measures text in the Ahem font, where every glyph is a 10×10 square, splitting lines at zero-width spaces.
/// Port of <c>AhemTextMeasureData</c> from Taffy's test helpers.
/// </summary>
public sealed class AhemTextMeasure(string text, WritingMode writingMode) : ILayoutMeasure
{
    private const char Zws = '\u200B';
    private const float HWidth = 10f;
    private const float HHeight = 10f;

    /// <summary>How many times the measure function was called.</summary>
    public int Count { get; private set; }

    /// <summary>
    /// Ahem text (10px, line-height 1) has an ascent of 8px and a descent of 2px per line, as
    /// <c>test_measure_function</c> reports.
    /// </summary>
    public LeafMeasurement MeasureLeaf(Size<float?> knownDimensions, Size<AvailableSpace> availableSpace, LeafMeasureMode mode)
    {
        var size = Measure(knownDimensions, availableSpace);
        return writingMode == WritingMode.Horizontal
            ? new LeafMeasurement(size, FirstBaseline: 8f, LastBaselineFromBottom: 2f)
            : new LeafMeasurement(size);
    }

    public Size<float> Measure(Size<float?> knownDimensions, Size<AvailableSpace> availableSpace)
    {
        if (knownDimensions.Width is { } kw && knownDimensions.Height is { } kh)
        {
            return new Size<float>(kw, kh);
        }

        Count++;

        var horizontal = writingMode == WritingMode.Horizontal;
        var knownInline = horizontal ? knownDimensions.Width : knownDimensions.Height;
        var knownBlock = horizontal ? knownDimensions.Height : knownDimensions.Width;
        var availableInline = horizontal ? availableSpace.Width : availableSpace.Height;

        var words = text.Split(Zws);
        var minLineLength = 0;
        var maxLineLength = 0;
        foreach (var word in words)
        {
            minLineLength = Math.Max(minLineLength, word.Length);
            maxLineLength += word.Length;
        }

        var inlineSize = knownInline ?? availableInline.Kind switch
        {
            AvailableSpaceKind.MinContent => minLineLength * HWidth,
            AvailableSpaceKind.MaxContent => maxLineLength * HWidth,
            AvailableSpaceKind.Definite => MathF.Min(availableInline.Value, maxLineLength * HWidth),
            _ => throw new InvalidOperationException(),
        };
        inlineSize = MathF.Max(inlineSize, minLineLength * HWidth);

        float blockSize;
        if (knownBlock is { } kb)
        {
            blockSize = kb;
        }
        else
        {
            var inlineLineLength = (int)MathF.Floor(inlineSize / HWidth);
            var lineCount = 1;
            var currentLineLength = 0;
            foreach (var word in words)
            {
                if (currentLineLength + word.Length > inlineLineLength)
                {
                    if (currentLineLength > 0)
                    {
                        lineCount++;
                    }

                    currentLineLength = word.Length;
                }
                else
                {
                    currentLineLength += word.Length;
                }
            }

            blockSize = lineCount * HHeight;
        }

        var size = horizontal ? new Size<float>(inlineSize, blockSize) : new Size<float>(blockSize, inlineSize);
        return new Size<float>(knownDimensions.Width ?? size.Width, knownDimensions.Height ?? size.Height);
    }
}
