using Gpui.Renderer.Software;
using Gpui.Text;

namespace Gpui.Tests;

/// <summary>Port-only: CSS <c>text-shadow</c> (offset, color, Gaussian blur of σ = radius / 2).</summary>
public sealed class TextShadowTests
{
    private static readonly Hsla ShadowColor = Rgb(0xff0000);

    [Fact]
    public void TextWithoutShadowsPaintsOnlyItsGlyphs()
    {
        var cx = new TestAppContext(0);
        var window = cx.OpenWindow((_, app) => app.New(() => new RenderFn(() => Div().TextSize(Px(16)).Child("ab"))));
        Assert.Equal(2, window.Scene.MonochromeSprites.Count);
    }

    [Fact]
    public void ShadowsPaintBelowTheGlyphsOffsetAndInTheirColor()
    {
        var cx = new TestAppContext(0);
        var window = cx.OpenWindow((_, app) => app.New(() => new RenderFn(() =>
            Div().TextSize(Px(16)).TextShadow(new TextShadow(ShadowColor, new Point<Pixels>(3, 2))).Child("ab"))));
        MonochromeSprite[] sprites = window.Scene.MonochromeSprites.AsSpan().ToArray();
        Assert.Equal(4, sprites.Length);
        MonochromeSprite[] shadows = [.. sprites.Where(s => s.Color == ShadowColor)];
        MonochromeSprite[] glyphs = [.. sprites.Where(s => s.Color != ShadowColor)];
        Assert.Equal(2, shadows.Length);
        Assert.Equal(glyphs[0].Bounds.Origin.X.Value + 3, shadows[0].Bounds.Origin.X.Value);
        Assert.Equal(glyphs[0].Bounds.Origin.Y.Value + 2, shadows[0].Bounds.Origin.Y.Value);
        Assert.True(shadows.Max(s => s.Order.Value) < glyphs.Min(g => g.Order.Value), "shadows paint under the glyphs");
    }

    [Fact]
    public void BlurredShadowsUseALargerBlurredMask()
    {
        var cx = new TestAppContext(0);
        var window = cx.OpenWindow((_, app) => app.New(() => new RenderFn(() =>
            Div().TextSize(Px(16)).TextShadow(new TextShadow(ShadowColor, default, Px(4))).Child("a"))));
        MonochromeSprite shadow = window.Scene.MonochromeSprites.AsSpan().ToArray().Single(s => s.Color == ShadowColor);
        MonochromeSprite glyph = window.Scene.MonochromeSprites.AsSpan().ToArray().Single(s => s.Color != ShadowColor);
        // σ = 2, padded by 3σ = 6 on each side.
        Assert.Equal(glyph.Bounds.Size.Width.Value + 12, shadow.Bounds.Size.Width.Value);
        Assert.Equal(glyph.Bounds.Origin.X.Value - 6, shadow.Bounds.Origin.X.Value);
    }

    [Fact]
    public void GaussianBlurKeepsCoverageAndSpreadsIt()
    {
        float[] plane = new float[21 * 21];
        plane[(10 * 21) + 10] = 1f;
        TextSystem.GaussianBlur(plane, 21, 21, 2f);
        Assert.Equal(1f, plane.Sum(), 3);
        Assert.True(plane[(10 * 21) + 10] < 0.05f);
        Assert.Equal(plane[(10 * 21) + 8], plane[(10 * 21) + 12], 5);
        Assert.Equal(plane[(8 * 21) + 10], plane[(10 * 21) + 8], 5);
    }

    [Fact]
    public void RealGlyphShadowsRasterizeBlurred()
    {
        var cx = new TestAppContext(0, new OpenTypeTextSystem());
        var renderer = new SoftwareRenderer { ClearColor = 0xFFFFFFFF };
        var window = cx.OpenWindow((_, app) => app.New(() => new RenderFn(() =>
            Div().Size(Px(80)).Bg(Rgb(0xffffff)).TextSize(Px(40)).TextColor(Rgb(0xffffff)).TextShadow(new TextShadow(Rgb(0x000000), new Point<Pixels>(0, 0), Px(6))).Child("I"))),
            new Size<Pixels>(Px(80), Px(80)));
        window.PlatformWindow.SpriteAtlas = renderer.Atlas;
        window.Window.Refresh();
        window.Window.Draw();
        var fb = new Framebuffer();
        fb.Resize(80, 80);
        renderer.Draw(window.Scene, fb);
        // The white glyph covers its own pixels; the blurred black shadow shows as a soft gray halo around it.
        int gray = 0;
        for (int y = 0; y < 80; y++)
        {
            for (int x = 0; x < 80; x++)
            {
                uint p = fb.GetPixel(x, y) & 0xff;
                if (p is > 20 and < 235)
                {
                    gray++;
                }
            }
        }
        Assert.True(gray > 100, $"{gray} soft pixels");
    }
}
