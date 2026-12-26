using HarfBuzz.Collection;
using Gpui.Text;

namespace Gpui.VisualTests;

/// <summary>One captured frame of a scene.</summary>
public sealed record RenderedImage(string FileStem, Framebuffer Pixels);

/// <summary>
/// Renders scenes on the deterministic test platform with only the bundled fonts, then rasterizes
/// each frame's scene with a renderer (port of <c>render.rs</c>). The test clock drives animations
/// and input drives interaction states, so every run paints the same scene.
/// </summary>
public static class SceneRenderer
{
    /// <summary>The font family of text a scene doesn't give a family.</summary>
    public const string UiFont = "IBM Plex Sans";

    /// <summary>The monospace font family scenes use.</summary>
    public const string MonoFont = "Lilex";

    /// <summary>The font that draws every character as a crossed box; it ends every fallback list, as in Rust.</summary>
    public const string TofuFont = "GpuiVisualTofu";

    /// <summary>The CJK font Rust's scenes use, downloaded by <c>fonts/fetch-cjk-font.sh</c> (16 MB, gitignored).</summary>
    public const string CjkFont = "Noto Sans CJK SC";

    /// <summary>The fallback families of all text in scenes, in Rust's order (<c>FALLBACK_FONTS</c>).</summary>
    public static readonly string[] FallbackFonts = ["Noto Sans Arabic", "Noto Sans Hebrew", "Noto Sans Devanagari", CjkFont, TofuFont];

    private static readonly string s_fontDirectory = Path.Combine(System.AppContext.BaseDirectory, "Fonts");

    /// <summary>Whether the CJK font was downloaded; scenes with CJK text (<see cref="SceneSpec.NeedsCjkFont"/>) skip without it.</summary>
    public static bool HasCjkFont { get; } = File.Exists(Path.Combine(s_fontDirectory, "NotoSansCJKsc-Regular.otf"));

    /// <summary>Why a scene with CJK text is skipped.</summary>
    public const string MissingCjkFont = "needs Noto Sans CJK SC: run `bash .references/gpui/crates/gpui_visual_tests/fonts/fetch-cjk-font.sh`";

    private static readonly Lazy<ReadOnlyMemory<byte>[]> s_fonts = new(() =>
        [.. Directory.GetFiles(s_fontDirectory)
            .Where(path => path.EndsWith(".ttf", StringComparison.Ordinal) || path.EndsWith(".otf", StringComparison.Ordinal))
            .Order(StringComparer.Ordinal)
            .Select(path => (ReadOnlyMemory<byte>)File.ReadAllBytes(path))]);

    /// <summary>
    /// A text system that knows only the bundled fonts, so machines with different fonts render alike. With
    /// <c>GPUI_VISUAL_TEXT_SYSTEM=native</c> on Windows or macOS, scenes are laid out and rasterized by DirectWrite or
    /// CoreText instead (with the bundled fonts added; installed fonts stay visible to them), to compare the native text
    /// systems with the references; on other OSes the variable is ignored.
    /// </summary>
    public static IPlatformTextSystem BundledTextSystem()
    {
        IPlatformTextSystem system = UseNativeTextSystem ? NativeTextSystem() : new OpenTypeTextSystem(new FontCollection());
        system.AddFonts(s_fonts.Value);
        return system;
    }

    /// <summary>Whether <c>GPUI_VISUAL_TEXT_SYSTEM=native</c> asks for the OS's text system (Windows and macOS only).</summary>
    public static bool UseNativeTextSystem { get; } =
        string.Equals(Environment.GetEnvironmentVariable("GPUI_VISUAL_TEXT_SYSTEM"), "native", StringComparison.OrdinalIgnoreCase)
        && (OperatingSystem.IsWindows() || OperatingSystem.IsMacOS());

    private static IPlatformTextSystem NativeTextSystem()
    {
        if (OperatingSystem.IsWindows())
        {
            return new Gpui.Platform.Windows.DirectWrite.DirectWriteTextSystem();
        }
        if (OperatingSystem.IsMacOS())
        {
            return new Gpui.Platform.MacOS.CoreText.CoreTextTextSystem();
        }
        throw new PlatformNotSupportedException("No native text system on this OS.");
    }

    /// <summary>[families..., <see cref="FallbackFonts"/>...].</summary>
    public static IReadOnlyList<string> Fallbacks(params string[] families) => [.. families, .. FallbackFonts];

    public static string AssetPath(string name) => Path.Combine(System.AppContext.BaseDirectory, "Assets", name);

    /// <summary>
    /// Renders every frame of <paramref name="scene"/> in <paramref name="variant"/>. Each frame's
    /// scene is painted with sprites in <paramref name="atlas"/> and rasterized by <paramref name="draw"/>.
    /// </summary>
    public static List<RenderedImage> Render(SceneSpec scene, Variant variant, IPlatformAtlas atlas, Action<Scene, Framebuffer> draw)
    {
        Palette palette = Palette.For(variant.Backdrop);
        var cx = new TestAppContext(0, BundledTextSystem());
        AnyView? view = null;
        TestWindowHandle<Host> window = cx.OpenWindow((w, app) =>
        {
            view = scene.Build(palette, w, app);
            return app.New(() => new Host(view, palette));
        }, scene.Size);
        window.PlatformWindow.SpriteAtlas = atlas;
        window.PlatformWindow.ScaleFactor = variant.Scale;
        Settle(cx, window);

        var context = new FrameContext(cx, window.Window, window.PlatformWindow, view!);
        var images = new List<RenderedImage>(scene.Frames.Count);
        foreach (Frame frame in scene.Frames)
        {
            frame.Prepare(context);
            Draw(cx, window);
            var pixels = new Framebuffer();
            pixels.Resize((int)MathF.Round(scene.Size.Width.Value * variant.Scale), (int)MathF.Round(scene.Size.Height.Value * variant.Scale));
            draw(window.Scene, pixels);
            images.Add(new RenderedImage(variant.FileStem(scene, frame), pixels));
        }
        return images;
    }

    /// <summary>Draws until images and other work the first draw started have finished.</summary>
    private static void Settle(TestAppContext cx, TestWindowHandle<Host> window)
    {
        Draw(cx, window);
        Draw(cx, window);
    }

    /// <summary>Redraws the whole window.</summary>
    private static void Draw(TestAppContext cx, TestWindowHandle<Host> window)
    {
        cx.RunUntilParked();
        window.Window.Refresh();
        window.Window.Draw();
        cx.RunUntilParked();
    }

    /// <summary>The root view of a scene's window: the scene on the backdrop, in the UI font.</summary>
    private sealed class Host(AnyView view, Palette palette) : IRender<Host>
    {
        public IIntoElement Render(Window window, Context<Host> cx)
        {
            Div root = Div().SizeFull().Bg(palette.Background).TextColor(palette.Text).FontFamily(UiFont).TextSize(Px(13)).Child(view);
            root.Style.TextMut.FontFallbacks = Fallbacks();
            return root;
        }
    }
}
