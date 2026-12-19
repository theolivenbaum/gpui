using Gpui.Examples.Accessibility;
using Gpui.Examples.Anchor;
using Gpui.Examples.DataTable;
using Gpui.Examples.DragDrop;
using Gpui.Examples.FocusVisible;
using Gpui.Examples.Gradient;
using Gpui.Examples.GridLayout;
using Gpui.Examples.ListExample;
using Gpui.Examples.Opacity;
using Gpui.Examples.Painting;
using Gpui.Examples.Pattern;
using Gpui.Examples.Popover;
using Gpui.Examples.Scrollable;
using Gpui.Examples.Shadow;
using Gpui.Examples.TabStop;
using Gpui.Examples.Text;
using Gpui.Examples.TextLayout;
using Gpui.Examples.TextWrapper;
using Gpui.Examples.Tree;
using Gpui.Examples.UniformList;
using Gpui.Examples.WindowDemo;
using Gpui.Examples.WindowShadow;

using static Gpui.ColorFunctions;

namespace Gpui.Examples.Tests;

/// <summary>Every ported example renders a first frame on the test platform without throwing.</summary>
public class RenderTests
{
    private static TestWindowHandle<TView> Render<TView>(Func<Window, App, Entity<TView>> build, float width, float height, Action<App>? init = null)
        where TView : class, IRender<TView>
    {
        (_, TestWindowHandle<TView> window) = ExampleHarness.Open(build, width, height, init);
        ExampleHarness.AssertPainted(window.Scene);
        return window;
    }

    [Fact] public void UniformList() => Render(UniformListExample.Build, 300, 300);
    [Fact] public void Scrollable() => Render(ScrollableExample.Build, 500, 500);
    [Fact] public void Pattern() => Render(PatternExample.Build, 600, 600);
    [Fact] public void Gradient() => Assert.True(Render(GradientViewer.Build, 1024, 700).Scene.Paths.Count > 0);
    [Fact] public void Shadow() => Assert.True(Render(ShadowExample.Build, 1000, 800).Scene.Shadows.Count > 0);
    [Fact] public void Opacity() => Render(OpacityExample.Build, 500, 500, OpacityExample.Init);
    [Fact] public void Tree() => Assert.True(Render(TreeExample.Build, 300, 300).Scene.Quads.Count > 50);
    [Fact] public void TextWrapper() => Render(TextWrapperExample.Build, 800, 600);
    [Fact] public void TextLayout() => Render(TextLayoutExample.Build, 800, 600);
    [Fact] public void Text() => Render(TextExample.Build, 920, 720, TextExample.Init);
    [Fact] public void DataTable() => Render(DataTableExample.Build, 1280, 1000);
    [Fact] public void FocusVisible() => Render(FocusVisibleExample.Build, 800, 600, FocusVisibleExample.BindKeys);
    [Fact] public void WindowDemo() => Render(WindowDemoExample.Build, 800, 600);
    [Fact] public void WindowShadow() => Render(WindowShadowExample.Build, 600, 600);
    [Fact] public void Anchor() => Render(AnchorDemo.Build, 750, 600);
    [Fact] public void Popover() => Render(PopoverExample.Build, 1024, 700);
    [Fact] public void TabStop() => Render(TabStopExample.Build, 800, 600, TabStopExample.BindKeys);
    [Fact] public void Accessibility() => Render(AccessibilityExample.Build, 500, 400, AccessibilityExample.BindKeys);
    [Fact] public void DragDrop() => Render(DragDropExample.Build, 800, 600);
    [Fact] public void Painting() => Assert.True(Render(PaintingViewer.Build, 1024, 700).Scene.Paths.Count > 0);

    [Fact]
    public void ListExampleKeepsTheThumbOnTheTrack()
    {
        TestWindowHandle<BottomListDemo> window = Render(BottomListDemo.Build, 400, 500);
        window.Refresh();
        ListState state = window.RootView.Read(window.Window.App).ListState;
        // Bottom aligned and fully measured: scrolled to the end, so the fraction is exactly 1.
        Assert.True(state.MaxOffsetForScrollbar.Y > Px(0));
        Assert.Equal(-state.MaxOffsetForScrollbar.Y, state.ScrollPxOffsetForScrollbar.Y);
        Assert.True(state.ViewportBounds.Size.Height > Px(0));
    }

    [Fact]
    public void GridLayoutSwitchesToAColumnWhenNarrow()
    {
        TestWindowHandle<HolyGrailExample> wide = Render(HolyGrailExample.Build, 500, 500);
        TestWindowHandle<HolyGrailExample> narrow = Render(HolyGrailExample.Build, 300, 500);
        // Stacked, the five blocks start on five different rows; in the grid the table of contents,
        // content and ad share a row.
        Assert.Equal(5, DistinctBlockTops(narrow.Scene));
        Assert.Equal(3, DistinctBlockTops(wide.Scene));
    }

    private static int DistinctBlockTops(Scene scene)
    {
        var tops = new HashSet<float>();
        foreach (Quad quad in scene.Quads.AsReadOnlySpan())
        {
            // The blocks are the filled quads inside the 0x505050 container (skip the container itself).
            if (quad.Background.Tag == BackgroundTag.Solid && !quad.Background.SolidColor.IsTransparent
                && quad.Bounds.Size.Height.Value > 20 && quad.Background.SolidColor != (Hsla)Rgb(0x505050))
            {
                tops.Add(quad.Bounds.Origin.Y.Value);
            }
        }
        return tops.Count;
    }
}
