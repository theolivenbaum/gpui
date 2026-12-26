using Gpui.Renderer.Software;
using Gpui.Text;
using HarfBuzz.Collection;

namespace Gpui.Tests;

/// <summary>Flex items aligned with <c>ItemsBaseline</c> line up on the first line of their text (Rust's taffy.rs leaf baselines).</summary>
public class BaselineAlignmentTests
{
    private sealed class Sizes : IRender<Sizes>
    {
        public IIntoElement Render(Window window, Context<Sizes> cx) =>
            Div().Flex().ItemsBaseline().Gap4().Size(Px(400)).TextColor(Black()).FontFamily("IBM Plex Sans")
                .Child(Div().TextSize(Px(16)).Child("x"))
                .Child(Div().TextSize(Px(32)).Child("x"))
                .Child(Div().Pt(Px(7)).TextSize(Px(48)).Child("x"));
    }

    [Fact]
    public void BaselineAlignedItemsShareTheBaselineOfTheirFirstLine()
    {
        var fonts = new FontCollection();
        fonts.AddFile(Path.Combine(AppContext.BaseDirectory, "Fonts", "IBMPlexSans-Regular.ttf"));
        var cx = new TestAppContext(0, new OpenTypeTextSystem(fonts));
        var renderer = new SoftwareRenderer();
        var window = cx.OpenWindow((_, app) => app.New(() => new Sizes()), new Size<Pixels>(400, 200));
        window.PlatformWindow.SpriteAtlas = renderer.Atlas;
        window.Window.Refresh();
        window.Window.Draw();
        // 'x' sits on the baseline: its sprites' bottoms line up to a device pixel (hinting rounds them).
        float[] bottoms = [.. window.Scene.MonochromeSprites.AsSpan().ToArray().Select(s => s.Bounds.Origin.Y.Value + s.Bounds.Size.Height.Value)];
        Assert.Equal(3, bottoms.Length);
        Assert.All(bottoms, b => Assert.InRange(b, bottoms[0] - 1, bottoms[0] + 1));
    }
}

/// <summary>
/// Upstream 83375ca (#942): font metrics report a negative descent and line layouts a positive one, and
/// <see cref="TextSystem.BaselineOffset"/> agrees with where text is painted. The port's <c>FontMetrics.DescentFor</c>
/// (and <c>TextSystem.Descent</c>) already return the positive distance, so this was already right here.
/// </summary>
public class BaselineOffsetTests
{
    [Fact]
    public void BaselineOffsetCentersGlyphsInLineHeight()
    {
        var cx = new TestAppContext(0);
        TextSystem system = cx.App.TextSystem;
        FontId fontId = system.ResolveFont(TextStyle.Default.Font);
        Pixels fontSize = Px(10), lineHeight = Px(20);
        Assert.True(system.Metrics(fontId).Descent < 0);
        Pixels ascent = system.Ascent(fontId, fontSize), descent = system.Descent(fontId, fontSize);
        Assert.Equal((Px(8), Px(2)), (ascent, descent));

        Pixels baseline = system.BaselineOffset(fontId, fontSize, lineHeight);
        Assert.Equal(Px(13), baseline);
        Assert.Equal(baseline - ascent, lineHeight - baseline - descent);
        LineLayout layout = system.LayoutLine("a", fontSize, [new FontRun(1, fontId)]);
        Assert.Equal(baseline, ((lineHeight - layout.Ascent - layout.Descent) / 2) + layout.Ascent);
    }

    [Fact]
    public void FontMetricsBaselineOffsetMatchesTheLineLayout()
    {
        var fonts = new FontCollection();
        fonts.AddFile(Path.Combine(AppContext.BaseDirectory, "Fonts", "IBMPlexSans-Regular.ttf"));
        var cx = new TestAppContext(0, new OpenTypeTextSystem(fonts));
        TextSystem system = cx.App.TextSystem;
        FontId fontId = system.ResolveFont(TextStyle.Default.Font with { Family = "IBM Plex Sans" });
        Pixels fontSize = Px(20), lineHeight = Px(30);
        Assert.True(system.Metrics(fontId).Descent < 0);

        LineLayout layout = system.LayoutLine("Am", fontSize, [new FontRun(2, fontId)]);
        Assert.True(layout.Descent > Px(0));
        Pixels painted = ((lineHeight - layout.Ascent - layout.Descent) / 2) + layout.Ascent;
        Assert.InRange(system.BaselineOffset(fontId, fontSize, lineHeight).Value, painted.Value - 0.01f, painted.Value + 0.01f);
    }
}
