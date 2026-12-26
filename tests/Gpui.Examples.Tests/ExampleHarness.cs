namespace Gpui.Examples.Tests;

/// <summary>Opens an example's root view on the test platform and draws its first frame.</summary>
internal static class ExampleHarness
{
    public static (TestAppContext Cx, TestWindowHandle<TView> Window) Open<TView>(
        Func<Window, App, Entity<TView>> build, float width, float height, Action<App>? init = null)
        where TView : class, IRender<TView>
    {
        var cx = new TestAppContext(0);
        if (init is not null)
        {
            cx.Update(init);
        }
        TestWindowHandle<TView> window = cx.OpenWindow(build, new Size<Pixels>(width, height));
        cx.RunUntilParked();
        window.DrawIfDirty();
        return (cx, window);
    }

    /// <summary>Asserts the last frame painted something: quads, text or paths.</summary>
    public static void AssertPainted(Scene scene)
    {
        Assert.True(scene.Quads.Count > 0 || scene.MonochromeSprites.Count > 0 || scene.Paths.Count > 0, "the example painted nothing");
    }
}
