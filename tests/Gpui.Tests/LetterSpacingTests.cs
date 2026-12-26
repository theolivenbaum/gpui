namespace Gpui.Tests;

/// <summary>Port-only: CSS <c>letter-spacing</c>, added after every cluster (the test font advances 9.6 px at 16 px).</summary>
public sealed class LetterSpacingTests
{
    private static TextRun Run(int length, Pixels spacing) =>
        TextStyle.Default.ToRun(length) with { LetterSpacing = spacing };

    [Fact]
    public void SpacingWidensTheLineAndMovesEveryGlyph()
    {
        var system = new TextSystem(new TestTextSystem());
        ShapedLine plain = system.ShapeLine("abc", Px(16), [Run(3, Px(0))]);
        ShapedLine spaced = system.ShapeLine("abc", Px(16), [Run(3, Px(2))]);
        Assert.Equal(plain.Width.Value + 6, spaced.Width.Value, 3);
        ShapedGlyph[] glyphs = spaced.Layout.Runs[0].Glyphs;
        Assert.Equal(0f, glyphs[0].Position.X.Value, 3);
        Assert.Equal(9.6f + 2, glyphs[1].Position.X.Value, 3);
        Assert.Equal((9.6f + 2) * 2, glyphs[2].Position.X.Value, 3);
        // Carets follow the spacing.
        Assert.Equal((9.6f + 2) * 2, spaced.Layout.XForIndex(2).Value, 3);
        Assert.Equal(2, spaced.Layout.ClosestIndexForX(Px(23.5f)));
    }

    [Fact]
    public void SpacingAppliesPerRun()
    {
        var system = new TextSystem(new TestTextSystem());
        ShapedLine line = system.ShapeLine("abcd", Px(16), [Run(2, Px(0)), Run(2, Px(4))]);
        ShapedGlyph[] glyphs = [.. line.Layout.Runs.SelectMany(r => r.Glyphs)];
        Assert.Equal(19.2f, glyphs[2].Position.X.Value, 3);
        Assert.Equal(19.2f + 9.6f + 4, glyphs[3].Position.X.Value, 3);
        Assert.Equal((9.6f * 4) + 8, line.Width.Value, 3);
    }

    [Fact]
    public void TextElementsMeasureWithTheirLetterSpacing()
    {
        var cx = new TestAppContext(0);
        Hsla marker = Rgb(0x123456);
        var window = cx.OpenWindow((_, app) => app.New(() => new RenderFn(() =>
            Div().Flex().TextSize(Px(16)).LetterSpacing(Px(1)).Child(Div().Child("abcde")).Child(Div().Size(Px(4)).Bg(marker)))));
        Quad quad = window.Scene.Quads.AsSpan().ToArray().Single(q => q.Background.SolidColor == marker);
        Assert.Equal(53f, quad.Bounds.Origin.X.Value); // 5 × 9.6 + 5 × 1 = 53
    }
}
