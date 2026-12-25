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
        Assert.NotNull(sprites[0].Fill);
        Assert.Same(sprites[0].Fill, sprites[1].Fill);
        Assert.Equal(100f, sprites[0].Fill!.Bounds.Size.Width.Value);
        Assert.Equal(0, window.Scene.SubpixelSprites.Count);

        // Without a fill: Rust's solid sprites; repainting a fill reuses it (no allocation per frame).
        SpriteFill first = sprites[0].Fill!;
        window.Window.Refresh();
        window.Window.Draw();
        Assert.Same(first, window.Scene.MonochromeSprites[0].Fill);
        var plain = new TestAppContext(0).OpenWindow((_, app) => app.New(() => new RenderFn(() => Div().TextSize(Px(16)).Child("ab"))));
        Assert.Null(plain.Scene.MonochromeSprites[0].Fill);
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
