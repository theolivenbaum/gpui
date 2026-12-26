namespace Gpui.Svg.Tests;

/// <summary>Text on a path and <c>textLength</c> (usvg's layout); text_path.svg checks the rendering against resvg.</summary>
public class TextPathTests
{
    private static byte[] Render(string body, int width, int height) =>
        SvgDocument.Parse($"<svg xmlns='http://www.w3.org/2000/svg' width='{width}' height='{height}'>{body}</svg>", TestFonts.Options).RenderAlphaMask(width, height);

    private static (int MinX, int MaxX)? InkColumns(byte[] mask, int width, int height, int y0 = 0, int y1 = int.MaxValue)
    {
        int min = int.MaxValue, max = -1;
        for (int y = Math.Max(0, y0); y < Math.Min(height, y1); y++)
        {
            for (int x = 0; x < width; x++)
            {
                if (mask[(y * width) + x] > 0)
                {
                    min = Math.Min(min, x);
                    max = Math.Max(max, x);
                }
            }
        }
        return max < 0 ? null : (min, max);
    }

    [Fact]
    public void CharactersPastTheEndOfThePathAreHidden()
    {
        // Glyphs that don't fit would otherwise stay at the text's origin (0, 30).
        byte[] mask = Render("<path id='p' d='M40 30 H70'/><text font-size='10'><textPath href='#p'>overflowing text</textPath></text>", 100, 40);
        (int minX, int maxX) = InkColumns(mask, 100, 40)!.Value;
        Assert.True(minX >= 40 && maxX <= 72, $"ink from {minX} to {maxX}");
    }

    [Fact]
    public void TextFollowsTheDirectionOfThePath()
    {
        // A vertical path going down: the glyphs are rotated by 90° and stack vertically.
        byte[] mask = Render("<path id='p' d='M20 5 V95'/><text font-size='10'><textPath href='#p'>abcdef</textPath></text>", 40, 100);
        (int minX, int maxX) = InkColumns(mask, 40, 100)!.Value;
        Assert.True(maxX - minX < 14 && minX >= 8, $"ink from {minX} to {maxX}");
        Assert.NotNull(InkColumns(mask, 40, 100, 20, 30));
        Assert.Null(InkColumns(mask, 40, 100, 50, 100));
    }

    [Fact]
    public void GlyphsTurnWithThePath()
    {
        // Along a path going left, the glyphs are upside down: their ink hangs below the path.
        byte[] mask = Render("<path id='p' d='M90 20 H10'/><text font-size='10'><textPath href='#p'>xxxx</textPath></text>", 100, 40);
        Assert.Null(InkColumns(mask, 100, 40, 0, 19));
        Assert.NotNull(InkColumns(mask, 100, 40, 22, 28));
    }

    [Fact]
    public void StartOffsetPercentageIsAlongThePath()
    {
        byte[] mask = Render("<path id='p' d='M0 30 H200'/><text font-size='10'><textPath href='#p' startOffset='50%'>x</textPath></text>", 200, 40);
        (int minX, _) = InkColumns(mask, 200, 40)!.Value;
        Assert.InRange(minX, 99, 104);
    }

    [Fact]
    public void InvalidTextPathsSkipTheirCharacters()
    {
        byte[] mask = Render("<text font-size='10' x='5' y='20'><textPath href='#missing'>gone</textPath></text>", 60, 30);
        Assert.Null(InkColumns(mask, 60, 30));
    }

    [Theory]
    [InlineData("spacing")]
    [InlineData("spacingAndGlyphs")]
    public void TextLengthStretchesTheText(string adjust)
    {
        byte[] mask = Render($"<text x='10' y='20' font-size='8' textLength='150' lengthAdjust='{adjust}'>stretch me</text>", 200, 30);
        (int minX, int maxX) = InkColumns(mask, 200, 30)!.Value;
        Assert.InRange(minX, 10, 12);
        Assert.InRange(maxX, 152, 162);
    }
}
