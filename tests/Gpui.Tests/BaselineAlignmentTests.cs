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
