namespace Gpui.Platform.MacOS.Tests;

public sealed class TitlebarTests
{
    [Fact]
    public void TrafficLightsMoveToThePositionAndKeepTheirSpacing()
    {
        // AppKit's default layout: 14 × 16 buttons 6 apart in a 28 pt container at the top of a 600 pt window.
        var titlebar = new CGRectValue(0, 572, 800, 28);
        var close = new CGRectValue(7, 6, 14, 16);
        var minimize = new CGRectValue(27, 6, 14, 16);

        TrafficLightLayout layout = MacTitlebar.LayOutTrafficLights(new Point<Pixels>(14, 13), titlebar, close, minimize, 600);

        // The container is a button tall plus the position's y above and below, still at the top of the window.
        Assert.Equal(new CGRectValue(0, 600 - 42, 800, 42), layout.Titlebar);
        Assert.Equal((14d, 13d), layout.Close);
        Assert.Equal((34d, 13d), layout.Minimize);
        Assert.Equal((54d, 13d), layout.Zoom);
    }

    [Theory]
    [InlineData(null, nameof(TitlebarDoubleClickAction.Zoom))]
    [InlineData("Maximize", nameof(TitlebarDoubleClickAction.Zoom))]
    [InlineData("Minimize", nameof(TitlebarDoubleClickAction.Minimize))]
    [InlineData("None", nameof(TitlebarDoubleClickAction.None))]
    [InlineData("Fill", nameof(TitlebarDoubleClickAction.Fill))]
    [InlineData("SomethingNewer", nameof(TitlebarDoubleClickAction.Zoom))]
    public void DoubleClickFollowsTheSystemSetting(string? setting, string expected) =>
        Assert.Equal(expected, MacTitlebar.DoubleClickAction(setting).ToString());

    [Fact]
    public void DoubleClickRespectsWhatTheWindowAllows()
    {
        Assert.False(MacTitlebar.Allows(TitlebarDoubleClickAction.Zoom, isResizable: false, isMinimizable: true));
        Assert.False(MacTitlebar.Allows(TitlebarDoubleClickAction.Fill, isResizable: false, isMinimizable: true));
        Assert.False(MacTitlebar.Allows(TitlebarDoubleClickAction.Minimize, isResizable: true, isMinimizable: false));
        Assert.False(MacTitlebar.Allows(TitlebarDoubleClickAction.None, isResizable: true, isMinimizable: true));
        Assert.True(MacTitlebar.Allows(TitlebarDoubleClickAction.Zoom, isResizable: true, isMinimizable: false));
        Assert.True(MacTitlebar.Allows(TitlebarDoubleClickAction.Minimize, isResizable: false, isMinimizable: true));
    }

    [Fact]
    public void StyleMaskFollowsTheTitlebarAndWindowOptions()
    {
        const ulong titled = MacTitlebar.Titled, closable = MacTitlebar.Closable, min = MacTitlebar.Miniaturizable,
            resizable = MacTitlebar.Resizable, fullSize = MacTitlebar.FullSizeContentView;
        Assert.Equal(titled | closable | min | resizable, MacTitlebar.StyleMask(new TitlebarOptions(), true, true));
        Assert.Equal(titled | closable | min | resizable | fullSize, MacTitlebar.StyleMask(new TitlebarOptions(AppearsTransparent: true), true, true));
        Assert.Equal(titled | closable, MacTitlebar.StyleMask(new TitlebarOptions(), false, false));
        // Without a titlebar Rust's window is only titled, with a full-size content view.
        Assert.Equal(titled | fullSize, MacTitlebar.StyleMask(null, true, true));
    }
}
