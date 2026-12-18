using Gpui.Renderer.Software;
using Gpui.Text;
using Gpui.Text.OpenType.Collection;

namespace Gpui.Tests;

/// <summary>Renders real text through the OpenType text system and the software renderer.</summary>
public class TextRenderingTests
{
    private static OpenTypeTextSystem PlexOnly()
    {
        var fonts = new FontCollection();
        string path = Path.Combine(System.AppContext.BaseDirectory, "Fonts", "IBMPlexSans-Regular.ttf");
        fonts.AddFile(path);
        return new OpenTypeTextSystem(fonts);
    }

    private sealed class Label : IRender<Label>
    {
        public IIntoElement Render(Window window, Context<Label> cx) =>
            Div().Size(Px(200)).Bg(White()).TextColor(Black()).TextSize(Px(20)).FontFamily("IBM Plex Sans").Child("Hello");
    }

    [Fact]
    public void ShapesAndPaintsGlyphsWithRealFont()
    {
        var cx = new TestAppContext(0, PlexOnly());
        var renderer = new SoftwareRenderer();
        var window = cx.OpenWindow((_, app) => app.New(() => new Label()), new Size<Pixels>(200, 60));
        window.PlatformWindow.SpriteAtlas = renderer.Atlas;
        window.Window.Refresh();
        window.Window.Draw();

        Assert.Equal(5, window.Scene.MonochromeSprites.Count);
        var fb = new Framebuffer();
        fb.Resize(200, 60);
        renderer.Draw(window.Scene, fb);

        // Some pixels in the text's line box are dark; the area right of the text is still white.
        int dark = 0;
        for (int y = 0; y < 32; y++)
        {
            for (int x = 0; x < 60; x++)
            {
                if ((fb.GetPixel(x, y) & 0xFF) < 64)
                {
                    dark++;
                }
            }
        }
        Assert.True(dark > 50, $"only {dark} dark pixels");
        Assert.Equal(0xFFFFFFFFu, fb.GetPixel(150, 15));
    }

    [Fact]
    public void LayoutLineAdvancesAndKerns()
    {
        OpenTypeTextSystem text = PlexOnly();
        FontId font = text.FontId(Font.Create("IBM Plex Sans"));
        LineLayout layout = text.LayoutLine("AV", new Pixels(100), [new FontRun(2, font)]);
        LineLayout spaced = text.LayoutLine("AA", new Pixels(100), [new FontRun(2, font)]);
        Assert.Equal(2, layout.Runs[0].Glyphs.Length);
        // "AV" kerns tighter than the sum of advances suggests "AA" would.
        Assert.True(layout.Runs[0].Glyphs[1].Position.X < spaced.Runs[0].Glyphs[1].Position.X);
        Assert.True(layout.Ascent.Value > 0 && layout.Descent.Value > 0);
    }
}
