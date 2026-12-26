using System.Globalization;

namespace Gpui.VisualTests;

/// <summary>The background a scene draws on. Gamma and blending errors, especially in text, often show on only one.</summary>
public enum Backdrop
{
    /// <summary>Dark content on a light background.</summary>
    Light,

    /// <summary>Light content on a dark background.</summary>
    Dark,
}

/// <summary>Colors for highlighted code.</summary>
public readonly record struct Syntax(Hsla Keyword, Hsla Function, Hsla String, Hsla Number, Hsla Comment, Hsla TypeName);

/// <summary>The colors a scene draws with, chosen by its <see cref="Backdrop"/> (port of <c>scene.rs</c>'s <c>Palette</c>).</summary>
public readonly record struct Palette(
    Backdrop Backdrop,
    Hsla Background,
    Hsla Surface,
    Hsla Raised,
    Hsla Text,
    Hsla MutedText,
    Hsla Border,
    Hsla Accent,
    Hsla AccentText,
    Hsla Selection,
    Hsla CheckerDark,
    Hsla CheckerLight,
    Hsla Tick,
    Hsla Shadow,
    Syntax Syntax)
{
    private static Hsla C(uint hex) => Rgb(hex);

    private static Hsla C(uint hex, float alpha) => ((Hsla)Rgb(hex)).Opacity(alpha);

    public static Palette For(Backdrop backdrop) => backdrop switch
    {
        Backdrop.Light => new(
            backdrop, C(0xffffff), C(0xf3f4f6), C(0xffffff), C(0x111827), C(0x6b7280), C(0xd1d5db), C(0x2563eb), C(0xffffff),
            C(0x2563eb, 0.25f), C(0xe5e7eb), C(0xffffff), C(0xef4444), C(0x000000, 0.35f),
            new Syntax(C(0x7c3aed), C(0x2563eb), C(0x15803d), C(0xc2410c), C(0x6b7280), C(0x0e7490))),
        Backdrop.Dark => new(
            backdrop, C(0x111827), C(0x1f2937), C(0x374151), C(0xf9fafb), C(0x9ca3af), C(0x4b5563), C(0x60a5fa), C(0x111827),
            C(0x60a5fa, 0.3f), C(0x374151), C(0x111827), C(0xf87171), C(0x000000, 0.7f),
            new Syntax(C(0xc4b5fd), C(0x93c5fd), C(0x86efac), C(0xfdba74), C(0x9ca3af), C(0x67e8f9))),
    };
}

/// <summary>One way of rendering a scene: at a scale factor, on a backdrop.</summary>
public readonly record struct Variant(float Scale, Backdrop Backdrop)
{
    /// <summary>The image file name, without extension, of <paramref name="frame"/> of <paramref name="scene"/> (Rust's naming).</summary>
    public string FileStem(SceneSpec scene, Frame frame)
    {
        string scale = Scale.ToString(CultureInfo.InvariantCulture) + "x";
        string backdrop = Backdrop switch
        {
            Backdrop.Light => "light",
            Backdrop.Dark => "dark",
        };
        return scene.Frames.Count == 1 ? $"{scene.Name}@{scale}-{backdrop}" : $"{scene.Name}.{frame.Name}@{scale}-{backdrop}";
    }
}

/// <summary>The scale factors and backdrops a scene renders at: every combination of the two.</summary>
public sealed record Variants(float[] Scales, Backdrop[] Backdrops)
{
    /// <summary>Every scale factor the Rust catalog renders at. 1.25 and 1.5 are common on Windows.</summary>
    public static readonly float[] AllScales = [1f, 1.25f, 1.5f, 2f];

    /// <summary>One whole and one fractional scale factor.</summary>
    public static readonly float[] WholeAndFractional = [1f, 1.5f];

    public static readonly Variants All = new(AllScales, [Backdrop.Light, Backdrop.Dark]);

    /// <summary>Shapes blend the same way on both backdrops, so a dark image would repeat the light one.</summary>
    public static readonly Variants Shapes = new(AllScales, [Backdrop.Light]);

    public static readonly Variants Interface = new(WholeAndFractional, [Backdrop.Light, Backdrop.Dark]);

    public static readonly Variants LightInterface = new(WholeAndFractional, [Backdrop.Light]);

    /// <summary>Animation steps, which differ in time rather than in rendering.</summary>
    public static readonly Variants Animation = new([1.5f], [Backdrop.Light]);

    public IEnumerable<Variant> Each() => Scales.SelectMany(scale => Backdrops.Select(backdrop => new Variant(scale, backdrop)));
}

/// <summary>Brings a scene's window into the state one frame shows, such as hovering a button.</summary>
public sealed record Frame(string Name, Action<FrameContext> Prepare)
{
    public static Frame Default { get; } = new("default", _ => { });
}

/// <summary>A scene of the catalog (port of <c>scene.rs</c>'s <c>SceneSpec</c>).</summary>
public sealed record SceneSpec(string Name, string Description, Size<Pixels> Size, Func<Palette, Window, App, AnyView> Build)
{
    public IReadOnlyList<Frame> Frames { get; init; } = [Frame.Default];

    public Variants Variants { get; init; } = Variants.All;

    public SceneSpec WithFrames(params Frame[] frames) => this with { Frames = frames };

    public SceneSpec WithVariants(Variants variants) => this with { Variants = variants };

    /// <summary>Whether the scene draws CJK text with <see cref="SceneRenderer.CjkFont"/>, so it skips when that font isn't downloaded.</summary>
    public bool NeedsCjkFont { get; init; }

    public SceneSpec WithCjkText() => this with { NeedsCjkFont = true };

    public override string ToString() => Name;

    public static SceneSpec Create(string name, string description, float width, float height, Func<Palette, Window, App, AnyView> build) =>
        new(name, description, new Size<Pixels>(width, height), build);

    /// <summary>A scene whose root view renders whatever <paramref name="render"/> returns.</summary>
    public static SceneSpec Elements(string name, string description, float width, float height, Func<Palette, App, Func<Window, App, IIntoElement>> build) =>
        new(name, description, new Size<Pixels>(width, height), (palette, _, cx) => ElementView.Create(cx, build(palette, cx)));
}

/// <summary>What a <see cref="Frame"/> gets to change the scene's window, in logical pixels from the scene's top left.</summary>
public sealed class FrameContext(TestAppContext cx, Window window, TestWindow platformWindow, AnyView view)
{
    public AnyView View => view;

    public Window Window => window;

    private void Dispatch(PlatformInput input)
    {
        platformWindow.SimulateInput(input);
        cx.RunUntilParked();
    }

    public void MoveMouse(Point<Pixels> position) => Dispatch(new MouseMoveEvent(position, null, Modifiers.None));

    public void MouseDown(Point<Pixels> position) => Dispatch(new MouseDownEvent(MouseButton.Left, position, Modifiers.None));

    public void MouseUp(Point<Pixels> position) => Dispatch(new MouseUpEvent(MouseButton.Left, position, Modifiers.None));

    public void PressKey(string keystroke)
    {
        Keystroke parsed = Keystroke.Parse(keystroke);
        Dispatch(new KeyDownEvent(parsed));
        Dispatch(new KeyUpEvent(parsed));
    }

    /// <summary>Advances the clock that animations read.</summary>
    public void AdvanceClock(TimeSpan duration)
    {
        cx.AdvanceClock(duration);
        cx.RunUntilParked();
    }

    public void Update(Action<App> update)
    {
        cx.Update(update);
        cx.RunUntilParked();
    }
}

/// <summary>A view that renders the element a function returns (Rust's <c>element_view</c>).</summary>
public sealed class ElementView(Func<Window, App, IIntoElement> render) : IRender<ElementView>
{
    public IIntoElement Render(Window window, Context<ElementView> cx) => render(window, cx.App);

    public static AnyView Create(App cx, Func<Window, App, IIntoElement> render) => cx.New(() => new ElementView(render)).AsView();
}
