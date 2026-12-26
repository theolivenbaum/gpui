using Gpui.Renderer.Software;
using Gpui.Text;

namespace Gpui.Tests;

/// <summary>Port-only: CSS <c>background-clip: text</c> (<see cref="TextStyle.TextFill"/>).</summary>
public sealed class TextFillTests
{
    private static readonly Background RedToBlue = Background.LinearGradient(90, [new LinearColorStop(Rgb(0xff0000), 0), new LinearColorStop(Rgb(0x0000ff), 1)]);

    [Fact]
    public void FilledGlyphsShareTheElementsFillAndAreGrayscale()
    {
        var cx = new TestAppContext(0);
        var window = cx.OpenWindow((_, app) => app.New(() => new RenderFn(() => Div().W(Px(100)).TextSize(Px(16)).TextFill(RedToBlue).Child("ab"))));
        MonochromeSprite[] sprites = window.Scene.MonochromeSprites.AsSpan().ToArray();
        Assert.Equal(2, sprites.Length);
        Assert.False(sprites[0].Fill.IsNone);
        Assert.Equal(sprites[0].Fill, sprites[1].Fill);
        SpriteFill first = window.Scene.SpriteFillOf(sprites[0].Fill)!;
        Assert.Equal(100f, first.Bounds.Size.Width.Value);
        Assert.Equal(0, window.Scene.SubpixelSprites.Count);

        // Without a fill: Rust's solid sprites; repainting a fill reuses it (no allocation per frame).
        window.Window.Refresh();
        window.Window.Draw();
        Assert.Same(first, window.Scene.SpriteFillOf(window.Scene.MonochromeSprites[0].Fill));
        var plain = new TestAppContext(0).OpenWindow((_, app) => app.New(() => new RenderFn(() => Div().TextSize(Px(16)).Child("ab"))));
        Assert.True(plain.Scene.MonochromeSprites[0].Fill.IsNone);
    }

    private sealed class FilledLabel : IRender<FilledLabel>
    {
        public IIntoElement Render(Window window, Context<FilledLabel> cx) =>
            Div().W(Px(100)).TextSize(Px(16)).TextFill(RedToBlue).Child("ab");
    }

    private sealed class CachedFilledLabel(Entity<FilledLabel> label) : IRender<CachedFilledLabel>
    {
        public IIntoElement Render(Window window, Context<CachedFilledLabel> cx) =>
            Div().Size(Px(200)).Child(label.Cached(new StyleRefinement().W(Px(100)).H(Px(30))));
    }

    [Fact]
    public void ReplayedGlyphsKeepTheirFill()
    {
        // A cached view's sprites are copied from the previous frame's scene; their fill ids name that scene's fills.
        var cx = new TestAppContext(0);
        Entity<FilledLabel> label = default!;
        var window = cx.OpenWindow((_, app) =>
        {
            label = app.New(() => new FilledLabel());
            return app.New(() => new CachedFilledLabel(label));
        });
        SpriteFill first = window.Scene.SpriteFillOf(window.Scene.MonochromeSprites[0].Fill)!;
        cx.Update(app => window.RootView.Update(app, (_, vcx) => vcx.Notify()));
        Assert.True(cx.RunFrame());
        Assert.Equal(2, window.Scene.MonochromeSprites.Count);
        foreach (MonochromeSprite sprite in window.Scene.MonochromeSprites.AsSpan())
        {
            Assert.Same(first, window.Scene.SpriteFillOf(sprite.Fill));
        }
    }

    [Fact]
    public void GlyphsShowTheGradientAcrossTheElement()
    {
        var snapshots = new SnapshotRenderer(new OpenTypeTextSystem());
        Framebuffer image = snapshots.Render((_, _) => Div().W(Px(200)).TextSize(Px(40)).TextFill(RedToBlue).Child("IIIIIIIIIIII"), new Size<Pixels>(200, 60));
        (int R, int B, int Count) left = Ink(image, 0, 40), right = Ink(image, 100, 200);
        Assert.True(left.Count > 20 && right.Count > 20);
        Assert.True(left.R > left.B * 2, $"left {left}");
        Assert.True(right.B > right.R, $"right {right}");

        Framebuffer black = snapshots.Render((_, _) => Div().W(Px(200)).TextSize(Px(40)).Child("IIIIIIIIIIII"), new Size<Pixels>(200, 60));
        Assert.True(Ink(black, 0, 200).R < 10);
    }

    // Average red and blue of the strongly inked pixels in columns [x0, x1).
    private static (int R, int B, int Count) Ink(Framebuffer image, int x0, int x1)
    {
        long r = 0, b = 0;
        int count = 0;
        for (int y = 0; y < image.Height; y++)
        {
            for (int x = x0; x < x1; x++)
            {
                uint p = image.GetPixel(x, y);
                int pr = (int)((p >> 16) & 0xff), pg = (int)((p >> 8) & 0xff), pb = (int)(p & 0xff);
                if (pg < 60)
                {
                    r += pr;
                    b += pb;
                    count++;
                }
            }
        }
        return count == 0 ? (0, 0, 0) : ((int)(r / count), (int)(b / count), count);
    }
}
