namespace Gpui.Samples.Gallery.Tests;

public class GalleryTests
{
    private static (TestAppContext Cx, TestWindowHandle<GalleryView> Window, GalleryView View) Open(UiStyle style, bool dark, string? state = null)
    {
        var cx = new TestAppContext(0);
        cx.Update(app =>
        {
            SampleApp.Install(app);
            GalleryView.BindKeys(app);
        });
        TestWindowHandle<GalleryView> window = cx.OpenWindow((w, app) =>
        {
            Theme.Override(w, style, dark);
            return Program.Build(w, app, state);
        }, new Size<Pixels>(Px(1440), Px(1180)));
        cx.RunUntilParked();
        window.DrawIfDirty();
        return (cx, window, window.RootView.Read(cx.App));
    }

    public static TheoryData<UiStyle, bool> Combinations => new()
    {
        { UiStyle.MacOS, false },
        { UiStyle.MacOS, true },
        { UiStyle.Windows11, false },
        { UiStyle.Windows11, true },
    };

    [Theory]
    [MemberData(nameof(Combinations))]
    public void RendersEveryCombination(UiStyle style, bool dark)
    {
        (_, TestWindowHandle<GalleryView> window, _) = Open(style, dark);
        Theme theme = Theme.For(window.Window);
        Assert.Equal(style, theme.Style);
        Assert.Equal(dark, theme.IsDark);
        Assert.True(window.Scene.Quads.Count > 100, $"{window.Scene.Quads.Count} quads");
        Assert.True(window.Scene.MonochromeSprites.Count > 50, $"{window.Scene.MonochromeSprites.Count} sprites");
        // The window background is the style's.
        bool found = false;
        foreach (Quad quad in window.Scene.Quads)
        {
            found |= quad.Background.AsSolid is { } color && color.ToRgba() == theme.WindowBackground.ToRgba();
        }
        Assert.True(found);
    }

    [Fact]
    public void WindowsCaptionButtonsAreWindowControls()
    {
        (TestAppContext cx, TestWindowHandle<GalleryView> window, _) = Open(UiStyle.Windows11, false);
        WindowControlArea? At(float x, float y)
        {
            return window.Window.WindowControlAreaAt(new Point<Pixels>(Px(x), Px(y)));
        }
        Assert.Equal(WindowControlArea.Close, At(1440 - 23, 16));
        Assert.Equal(WindowControlArea.Max, At(1440 - 46 - 23, 16));
        Assert.Equal(WindowControlArea.Min, At(1440 - 92 - 23, 16));
        Assert.Equal(WindowControlArea.Drag, At(400, 16));
        _ = cx;
    }

    [Fact]
    public void MacOSTrafficLightsAreWindowControls()
    {
        (_, TestWindowHandle<GalleryView> window, _) = Open(UiStyle.MacOS, false);
        Assert.Equal(WindowControlArea.Close, window.Window.WindowControlAreaAt(new Point<Pixels>(Px(18), Px(23))));
    }

    [Fact]
    public void SidebarSelectsASection()
    {
        (TestAppContext cx, TestWindowHandle<GalleryView> window, GalleryView view) = Open(UiStyle.Windows11, false);
        // Windows: caption 32 + command bar 48, pane padding 4, the "Library" header, then 36 px items 4 px apart.
        Point<Pixels> lists = default;
        for (float y = 80; y < 600; y += 4)
        {
            window.SimulateClick(new Point<Pixels>(Px(60), Px(y)));
            if (view.Section == GallerySection.Lists)
            {
                lists = new Point<Pixels>(Px(60), Px(y));
                break;
            }
        }
        Assert.Equal(GallerySection.Lists, view.Section);
        Assert.True(lists.Y.Value > 80);
        _ = cx;
    }

    [Theory]
    [InlineData("menu")]
    [InlineData("sheet")]
    [InlineData("prompt")]
    [InlineData("inputs")]
    [InlineData("form")]
    [InlineData("choices")]
    public void StatesFromTheCommandLine(string state)
    {
        (TestAppContext cx, TestWindowHandle<GalleryView> window, GalleryView view) = Open(UiStyle.MacOS, false, state);
        switch (state)
        {
            case "menu":
                Assert.NotNull(view.MenuPosition);
                window.SimulateKeystrokes("escape");
                Assert.Null(view.MenuPosition);
                break;
            case "sheet":
                Assert.True(view.SheetOpen);
                window.SimulateKeystrokes("escape");
                Assert.False(view.SheetOpen);
                Assert.Equal("cancelled", view.LastAction);
                break;
            case "prompt":
                Assert.True(window.Window.HasActivePrompt);
                window.SimulateKeystrokes("enter");
                cx.RunUntilParked();
                Assert.Equal(0, view.PromptAnswer);
                break;
            case "inputs":
                Assert.Equal(GallerySection.Inputs, view.Section);
                break;
            case "form":
                Assert.Equal(GalleryDialog.Form, view.Dialog);
                window.SimulateKeystrokes("enter");
                Assert.Equal(GalleryDialog.None, view.Dialog);
                Assert.Equal("exported", view.LastAction);
                break;
            case "choices":
                Assert.Equal(GalleryDialog.Choices, view.Dialog);
                window.SimulateKeystrokes("escape");
                Assert.Equal(GalleryDialog.None, view.Dialog);
                Assert.Equal("stopped", view.LastAction);
                break;
        }
    }

    [Fact]
    public void TheNameFieldIsFocusedAndSubmits()
    {
        (TestAppContext cx, TestWindowHandle<GalleryView> window, GalleryView view) = Open(UiStyle.Windows11, true);
        window.SimulateInput("Ada");
        window.SimulateKeystrokes("enter");
        Assert.Equal("Ada", view.Submitted);
        _ = cx;
    }

    [Fact]
    public void TheWindowsStyleHidesTheNativeTitlebar()
    {
        (TestAppContext cx, TestWindowHandle<GalleryView> window, _) = Open(UiStyle.MacOS, false);
        Assert.True(window.PlatformWindow.NativeTitlebarVisible);
        Theme.Override(window.Window, UiStyle.Windows11, false);
        window.Refresh();
        window.DrawIfDirty();
        Assert.False(window.PlatformWindow.NativeTitlebarVisible);
        Theme.Override(window.Window, UiStyle.MacOS, true);
        window.Refresh();
        window.DrawIfDirty();
        Assert.True(window.PlatformWindow.NativeTitlebarVisible);
        _ = cx;
    }

    [Theory]
    [InlineData(UiStyle.MacOS)]
    [InlineData(UiStyle.Windows11)]
    public void TheTreeExpandsCollapsesAndSelects(UiStyle style)
    {
        (TestAppContext cx, TestWindowHandle<GalleryView> window, GalleryView view) = Open(style, false, "lists");
        Assert.Contains("controls", view.ExpandedTreeItems);
        window.RootView.Update(cx.App, (v, c) => v.ToggleTreeItem("controls", c));
        window.DrawIfDirty();
        Assert.DoesNotContain("controls", view.ExpandedTreeItems);
        int collapsed = window.Scene.MonochromeSprites.Count;
        window.RootView.Update(cx.App, (v, c) => v.ToggleTreeItem("controls", c));
        window.DrawIfDirty();
        // Expanding shows the two files again (their icons and names).
        Assert.True(window.Scene.MonochromeSprites.Count > collapsed + 2);
    }
}
