namespace Gpui.Tests;

/// <summary>
/// Hot reload (Rust's <c>hot_reload.rs</c>: after a patch, <c>cx.refresh_windows()</c>). In .NET the runtime applies the
/// edit (<c>dotnet watch</c>) and calls the assembly's <c>MetadataUpdateHandler</c>; GPUI then renders every window again.
/// </summary>
public class HotReloadTests
{
    private sealed class Child : IRender<Child>
    {
        public int Count = 7;
        public int Renders;

        public IIntoElement Render(Window window, Context<Child> cx)
        {
            Renders++;
            return Div().Size(Px(10));
        }
    }

    private sealed class Root : IRender<Root>
    {
        public required Entity<Child> Child;

        public IIntoElement Render(Window window, Context<Root> cx) =>
            Div().Size(Px(100)).Child(Child.Cached(new StyleRefinement().Size(Px(10))));
    }

    // Port of hot_reload.rs `refresh_renders_cached_views_without_recreating_state`, driven through the update handler.
    [Fact]
    public async Task AnAppliedCodeUpdateRendersCachedViewsAgainWithoutRecreatingState()
    {
        var cx = new TestAppContext(0);
        var window = cx.OpenWindow((_, app) => app.New(() => new Root { Child = app.New(() => new Child()) }));
        Entity<Child> child = cx.Update(app => window.RootView.Read(app).Child);
        int renders = cx.Update(app => child.Read(app).Renders);
        Assert.True(renders > 0);

        // The runtime's handler refreshes every live app (only this one here: other tests' apps run in parallel), from a
        // thread of its own; the refresh happens on the app's foreground executor.
        Assert.Contains(cx.App, HotReload.LiveApps());
        await Task.Run(() => HotReload.Refresh([cx.App]), TestContext.Current.CancellationToken);
        cx.RunUntilParked();
        window.DrawIfDirty();

        Assert.True(cx.Update(app => child.Read(app).Renders) > renders);
        Assert.Equal(7, cx.Update(app => child.Read(app).Count));
    }
}
