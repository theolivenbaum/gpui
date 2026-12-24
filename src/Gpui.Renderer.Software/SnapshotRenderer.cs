using Gpui.Testing;

namespace Gpui.Renderer.Software;

/// <summary>Options for <see cref="SnapshotRenderer.Render{TView}"/>.</summary>
/// <param name="ScaleFactor">Device pixels per logical pixel; the image is <c>ceil(size × scale)</c> pixels.</param>
/// <param name="Frames">How many frames to draw before capturing, letting views settle (images, measured layouts).</param>
public readonly record struct SnapshotOptions(float ScaleFactor = 1, int Frames = 3)
{
    public SnapshotOptions()
        : this(1)
    {
    }
}

/// <summary>
/// Port-only: renders views off screen with the software renderer, deterministically (a seeded test dispatcher, no
/// display, no wall clock), for screenshots, golden images and documentation. Install globals (themes, fonts) with
/// <see cref="Update(Action{App})"/> first, then <see cref="Render{TView}"/> views at any size and scale factor.
/// </summary>
/// <example>
/// <code>
/// var snapshots = new SnapshotRenderer(new OpenTypeTextSystem());
/// snapshots.Update(app => Theme.Install(app));
/// Framebuffer image = snapshots.Render((window, app) => Div().Size(Px(100)).Bg(Rgb(0xff0000)), new Size&lt;Pixels&gt;(100, 100));
/// image.SavePng("out.png");
/// </code>
/// </example>
public sealed class SnapshotRenderer
{
    private readonly TestAppContext _cx;
    private readonly SoftwareRenderer _renderer = new();

    /// <param name="textSystem">The text system, e.g. Gpui.Text's <c>OpenTypeTextSystem</c>; null draws text as GPUI's test boxes.</param>
    /// <param name="seed">The test dispatcher's seed (the order of concurrent work).</param>
    public SnapshotRenderer(IPlatformTextSystem? textSystem = null, ulong seed = 0)
    {
        _cx = new TestAppContext(seed, textSystem);
    }

    /// <summary>The color the image starts from (premultiplied BGRA); opaque white by default.</summary>
    public uint ClearColor
    {
        get => _renderer.ClearColor;
        set => _renderer.ClearColor = value;
    }

    /// <summary>The application the views are rendered in.</summary>
    public App App => _cx.App;

    /// <summary>Updates the application (installs globals, themes, fonts).</summary>
    public void Update(Action<App> update) => _cx.Update(update);

    /// <summary>Updates the application and returns a value.</summary>
    public TResult Update<TResult>(Func<App, TResult> update) => _cx.Update(update);

    /// <summary>Advances the deterministic clock (animations, timers) and runs the work that becomes due.</summary>
    public void AdvanceClock(TimeSpan duration)
    {
        _cx.AdvanceClock(duration);
        _cx.RunUntilParked();
    }

    /// <summary>Renders the view built by <paramref name="build"/> in a window of <paramref name="size"/> logical pixels.</summary>
    public Framebuffer Render<TView>(Func<Window, App, Entity<TView>> build, Size<Pixels> size, SnapshotOptions options = default)
        where TView : class, IRender<TView>
    {
        if (options == default)
        {
            options = new SnapshotOptions();
        }
        TestWindowHandle<TView> window = _cx.OpenWindow(build, size);
        try
        {
            window.PlatformWindow.ScaleFactor = options.ScaleFactor;
            window.PlatformWindow.SpriteAtlas = _renderer.Atlas;
            for (int i = 0; i < Math.Max(1, options.Frames); i++)
            {
                _cx.RunUntilParked();
                window.Window.Refresh();
                window.Window.Draw();
            }
            _cx.RunUntilParked();
            var framebuffer = new Framebuffer();
            framebuffer.Resize((int)MathF.Ceiling(size.Width.Value * options.ScaleFactor), (int)MathF.Ceiling(size.Height.Value * options.ScaleFactor));
            _renderer.Draw(window.Scene, framebuffer);
            return framebuffer;
        }
        finally
        {
            window.Window.Close();
            _cx.RunUntilParked();
        }
    }

    /// <summary>Renders the element <paramref name="render"/> returns (called on every frame) in a window of <paramref name="size"/>.</summary>
    public Framebuffer Render(Func<Window, App, IIntoElement> render, Size<Pixels> size, SnapshotOptions options = default) =>
        Render((_, app) => app.New(() => new FunctionView(render)), size, options);

    private sealed class FunctionView(Func<Window, App, IIntoElement> render) : IRender<FunctionView>
    {
        public IIntoElement Render(Window window, Context<FunctionView> cx) => render(window, cx.App);
    }
}
