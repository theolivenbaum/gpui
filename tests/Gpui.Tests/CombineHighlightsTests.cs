namespace Gpui.Tests;

/// <summary>Port of style.rs <c>test_combine_highlights</c> and upstream d83d473's (#982) ordering test.</summary>
public sealed class CombineHighlightsTests
{
    private static HighlightStyle C(Hsla color) => new(Color: color);

    [Fact]
    public void CombinesHighlights()
    {
        (Range, HighlightStyle)[] combined =
        [
            .. HighlightStyle.Combine(
                [(0..5, C(Green())), (4..10, new HighlightStyle(FontWeight: FontWeight.Bold)), (15..20, C(Yellow()))],
                [(2..6, new HighlightStyle(FontStyle: FontStyle.Italic)), (1..3, C(Blue())), (21..23, C(Red()))]),
        ];
        (Range, HighlightStyle)[] expected =
        [
            (0..1, C(Green())),
            (1..2, C(Blue())),
            (2..3, new HighlightStyle(Color: Blue(), FontStyle: FontStyle.Italic)),
            (3..4, new HighlightStyle(Color: Green(), FontStyle: FontStyle.Italic)),
            (4..5, new HighlightStyle(Color: Green(), FontWeight: FontWeight.Bold, FontStyle: FontStyle.Italic)),
            (5..6, new HighlightStyle(FontWeight: FontWeight.Bold, FontStyle: FontStyle.Italic)),
            (6..10, new HighlightStyle(FontWeight: FontWeight.Bold)),
            (15..20, C(Yellow())),
            (21..23, C(Red())),
        ];
        Assert.Equal(expected, combined);
    }

    [Fact]
    public void CombineHighlightsAppliesLaterHighlightsLast()
    {
        Hsla[] colors = [Red(), Green(), Blue(), Yellow()];
        foreach (Hsla first in colors)
        {
            foreach (Hsla second in colors)
            {
                foreach (Hsla third in colors)
                {
                    (Range, HighlightStyle)[] combined = [.. HighlightStyle.Combine([(0..4, C(first)), (0..4, C(second))], [(0..4, C(third))])];
                    Assert.Equal([(0..4, C(third))], combined);
                }
            }
        }
    }
}
