using Gpui.Renderer.Software;

namespace Gpui.Tests;

/// <summary>Upstream cd1eb2e (#930): glyphs left of the window keep their subpixel position.</summary>
public sealed class GlyphSubpixelPositionTests
{
    [Theory]
    [InlineData(1f)]
    [InlineData(2f)]
    public void GlyphsLeftOfTheWindowKeepTheirSubpixelPosition(float scale)
    {
        for (int quarter = 0; quarter < 4; quarter++)
        {
            float deviceX = (quarter / 4f) - 2;
            var cx = new TestAppContext(0);
            var renderer = new SoftwareRenderer();
            var window = cx.OpenWindow((_, app) => app.New(() => new RenderFn(() =>
                Div().Size(Px(100)).Child(Canvas((_, w, app) =>
                {
                    FontId font = app.TextSystem.ResolveFont(TextStyle.Default.Font);
                    foreach (float x in (float[])[deviceX, deviceX + 10])
                    {
                        w.PaintGlyph(new Point<Pixels>(Px(x / w.ScaleFactor), Px(14)), font, new GlyphId('a'), Px(16), Black());
                    }
                })))));
            window.PlatformWindow.SpriteAtlas = renderer.Atlas;
            window.PlatformWindow.ScaleFactor = scale;
            window.Window.Refresh();
            window.Window.Draw();
            MonochromeSprite[] sprites = window.Scene.MonochromeSprites.AsSpan().ToArray();
            Assert.Equal(2, sprites.Length);
            (MonochromeSprite left, MonochromeSprite right) = (sprites[0], sprites[1]);
            Assert.True(left.Tile == right.Tile, $"deviceX={deviceX}");
            Assert.Equal(10f, right.Bounds.Origin.X.Value - left.Bounds.Origin.X.Value);
        }
    }
}
