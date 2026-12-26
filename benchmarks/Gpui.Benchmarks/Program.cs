// C# side of the GPUI port benchmarks. Mirrors benchmarks/rust/src/main.rs:
// same workloads, same harness (warm up, then the median of timed batches).
using System.Diagnostics;
using System.Globalization;
using Gpui;
using Gpui.Renderer.Software;
using Gpui.Testing;
using Gpui.Text;
using HarfBuzz.Collection;
using static Gpui.ColorFunctions;
using static Gpui.Elements;
using static Gpui.Units;
using L = Gpui.Layout;

var filter = args.Length > 0 ? args[0] : null;
// GPUI_BENCH_LIST prints the benchmark names instead of running them (run.sh runs each in its own process).
bool listOnly = Environment.GetEnvironmentVariable("GPUI_BENCH_LIST") is not null;

void Bench(string name, Action body)
{
    // A filter ending in '$' must match the whole name.
    if (filter is not null && !(filter.EndsWith('$') ? name == filter[..^1] : name.Contains(filter, StringComparison.Ordinal)))
    {
        return;
    }
    if (listOnly)
    {
        Console.WriteLine(name);
        return;
    }
    TimeSpan warmup = TimeSpan.FromMilliseconds(500);
    // GPUI_BENCH_SAMPLES lengthens runs, e.g. for a profiler.
    int samples = int.TryParse(Environment.GetEnvironmentVariable("GPUI_BENCH_SAMPLES"), out int n) && n > 0 ? n : 25;
    TimeSpan sampleTime = TimeSpan.FromMilliseconds(80);
    // Warm up for at least 500 ms (as the Rust side), and then until the JIT has compiled nothing new for 250 ms
    // (at most 10 s): tiering and on-stack replacement go on in the background, and timing before they settle measures
    // partly unoptimized code, most of all in a fresh process (run.sh runs each benchmark in its own).
    long start = Stopwatch.GetTimestamp();
    long warmIterations = 0;
    long lastCompiled = System.Runtime.JitInfo.GetCompiledMethodCount();
    long settledSince = start;
    while (true)
    {
        body();
        warmIterations++;
        long now = Stopwatch.GetTimestamp();
        long compiled = System.Runtime.JitInfo.GetCompiledMethodCount();
        if (compiled != lastCompiled)
        {
            lastCompiled = compiled;
            settledSince = now;
        }
        TimeSpan elapsed = Stopwatch.GetElapsedTime(start, now);
        if (elapsed >= TimeSpan.FromSeconds(10)
            || (elapsed >= warmup && Stopwatch.GetElapsedTime(settledSince, now) >= TimeSpan.FromMilliseconds(250)))
        {
            break;
        }
    }
    double perIteration = Stopwatch.GetElapsedTime(start).TotalSeconds / Math.Max(1, warmIterations);
    long batch = Math.Max(1, (long)Math.Ceiling(sampleTime.TotalSeconds / perIteration));
    var times = new double[samples];
    long allocatedBefore = GC.GetAllocatedBytesForCurrentThread();
    for (int s = 0; s < samples; s++)
    {
        long t = Stopwatch.GetTimestamp();
        for (long i = 0; i < batch; i++)
        {
            body();
        }
        times[s] = Stopwatch.GetElapsedTime(t).TotalNanoseconds / batch;
    }
    double allocatedPerIteration = (GC.GetAllocatedBytesForCurrentThread() - allocatedBefore) / (double)(batch * samples);
    Array.Sort(times);
    Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
        $"{{\"name\":\"{name}\",\"median_ns\":{times[samples / 2]:0.0},\"min_ns\":{times[0]:0.0},\"alloc_bytes\":{allocatedPerIteration:0}}}"));
}

// ---- Layout -------------------------------------------------------------------------------

var tree = new L.LayoutTree(4096) { UseRounding = false };
if (Environment.GetEnvironmentVariable("GPUI_BENCH_CHECK") is not null)
{
    // Print results to compare with the Rust side: both engines must compute the same layout (the digests cover every
    // node, depth-first, unrounded as on the Rust side).
    LayoutGrid(tree, 100, 10);
    Console.Error.WriteLine($"grid root {tree.GetLayout(new L.NodeId(tree.Count - 1)).Size} digest {LayoutDigest(tree, new L.NodeId(tree.Count - 1))}");
    foreach (bool sized in new[] { false, true })
    {
        LayoutNested(tree, 5, 4, sized);
        L.NodeId nestedRoot = new(tree.Count - 1);
        ReadOnlySpan<L.NodeId> kids = tree.GetChildren(nestedRoot);
        L.NodeLayout a = tree.GetLayout(kids[0]), b = tree.GetLayout(kids[1]);
        Console.Error.WriteLine($"nested(sized={sized}) root {tree.GetLayout(nestedRoot).Size} first {a.Location} {a.Size} second {b.Location} {b.Size}");
        Console.Error.WriteLine($"nested(sized={sized}) digest {LayoutDigest(tree, nestedRoot)}");
    }
    return;
}

// FNV-1a over every node's location and size in depth-first order, and the node count (layout_digest in main.rs).
static string LayoutDigest(L.LayoutTree tree, L.NodeId root)
{
    ulong hash = 0xcbf29ce484222325;
    int count = 0;
    Visit(root);
    return string.Create(CultureInfo.InvariantCulture, $"({hash:x}, {count:x})");

    void Visit(L.NodeId node)
    {
        L.NodeLayout layout = tree.GetLayout(node);
        foreach (float value in (ReadOnlySpan<float>)[layout.Location.X, layout.Location.Y, layout.Size.Width, layout.Size.Height])
        {
            uint bits = BitConverter.SingleToUInt32Bits(value);
            for (int i = 0; i < 4; i++)
            {
                hash = (hash ^ ((bits >> (8 * i)) & 0xff)) * 0x100000001b3;
            }
        }
        count++;
        foreach (L.NodeId child in tree.GetChildren(node))
        {
            Visit(child);
        }
    }
}

Bench("layout/flex_grid_100x10", () => LayoutGrid(tree, 100, 10));
Bench("layout/nested_wrap_d5_b4", () => LayoutNested(tree, 5, 4));

static void LayoutGrid(L.LayoutTree tree, int rows, int cols)
{
    tree.Clear();
    Span<L.NodeId> rowNodes = stackalloc L.NodeId[rows];
    Span<L.NodeId> cells = stackalloc L.NodeId[cols];
    for (int r = 0; r < rows; r++)
    {
        for (int c = 0; c < cols; c++)
        {
            var style = L.LayoutStyle.Default;
            style.Size = new(L.Dimension.Length(20), L.Dimension.Length(20));
            style.FlexGrow = c % 2 == 0 ? 1 : 0;
            style.Margin = new(L.LengthPercentageAuto.Length(2), L.LengthPercentageAuto.Length(2), L.LengthPercentageAuto.Zero, L.LengthPercentageAuto.Zero);
            cells[c] = tree.NewLeaf(style);
        }
        var row = L.LayoutStyle.Default;
        row.Display = L.Display.Flex;
        row.FlexDirection = L.FlexDirection.Row;
        row.AlignItems = L.AlignItems.Center;
        row.Gap = new(L.LengthPercentage.Length(4), L.LengthPercentage.Zero);
        row.Padding = new(L.LengthPercentage.Length(4), L.LengthPercentage.Length(4), L.LengthPercentage.Length(2), L.LengthPercentage.Length(2));
        rowNodes[r] = tree.NewWithChildren(row, cells);
    }
    var root = L.LayoutStyle.Default;
    root.Display = L.Display.Flex;
    root.FlexDirection = L.FlexDirection.Column;
    root.Size = new(L.Dimension.Length(1200), L.Dimension.Auto);
    L.NodeId rootId = tree.NewWithChildren(root, rowNodes);
    tree.ComputeLayout(rootId, new(L.AvailableSpace.Definite(1200), L.AvailableSpace.MaxContent));
    GC.KeepAlive(tree.GetLayout(rootId).Size);
}

static void LayoutNested(L.LayoutTree tree, int depth, int breadth, bool sized = false)
{
    tree.Clear();
    L.NodeId root = Build(tree, depth, breadth);
    if (sized)
    {
        L.LayoutStyle style = tree.GetStyle(root);
        style.Size = new(L.Dimension.Length(800), L.Dimension.Length(600));
        tree.SetStyle(root, style);
    }
    tree.ComputeLayout(root, new(L.AvailableSpace.Definite(800), L.AvailableSpace.Definite(600)));
    GC.KeepAlive(tree.GetLayout(root).Size);

    static L.NodeId Build(L.LayoutTree tree, int depth, int breadth)
    {
        if (depth == 0)
        {
            var leaf = L.LayoutStyle.Default;
            leaf.Size = new(L.Dimension.Length(10), L.Dimension.Length(10));
            return tree.NewLeaf(leaf);
        }
        Span<L.NodeId> children = stackalloc L.NodeId[breadth];
        for (int i = 0; i < breadth; i++)
        {
            children[i] = Build(tree, depth - 1, breadth);
        }
        var style = L.LayoutStyle.Default;
        style.Display = L.Display.Flex;
        style.FlexDirection = depth % 2 == 0 ? L.FlexDirection.Row : L.FlexDirection.Column;
        style.FlexWrap = L.FlexWrap.Wrap;
        style.Padding = new(L.LengthPercentage.Length(1), L.LengthPercentage.Length(1), L.LengthPercentage.Length(1), L.LengthPercentage.Length(1));
        style.JustifyContent = L.JustifyContent.SpaceBetween;
        return tree.NewWithChildren(style, children);
    }
}

// ---- Text ---------------------------------------------------------------------------------

string fonts = Path.Combine(System.AppContext.BaseDirectory, "Fonts");
var collection = new FontCollection();
collection.AddFile(Path.Combine(fonts, "IBMPlexSans-Regular.ttf"));
collection.AddFile(Path.Combine(fonts, "Lilex-Regular.ttf"));
var text = new OpenTypeTextSystem(collection);
FontId plex = text.FontId(Font.Create("IBM Plex Sans"));
FontId lilex = text.FontId(Font.Create("Lilex"));

const string Sentence = "The quick brown fox jumps over the lazy dog while GPUI renders 120 frames/second.";
FontRun[] sentenceRuns = [new FontRun(Sentence.Length, plex)];
Bench("text/layout_line_latin_80", () => GC.KeepAlive(text.LayoutLine(Sentence, Px(16), sentenceRuns)));

const string Code = "fn main() { let x = a => b != c === d -> e <= f >= g; x |> y :: z }";
FontRun[] codeRuns = [new FontRun(Code.Length, lilex)];
Bench("text/layout_line_code_ligatures", () => GC.KeepAlive(text.LayoutLine(Code, Px(14), codeRuns)));

var glyph = new RenderGlyphParams(plex, text.GlyphForChar(plex, 'g')!.Value, Px(16), 0, 0, 2f, IsEmoji: false);
Bench("text/rasterize_glyph_16px_2x", () =>
{
    Bounds<DevicePixels> bounds = text.GlyphRasterBounds(glyph);
    GC.KeepAlive(text.RasterizeGlyph(glyph, bounds));
});

// ---- Frames -------------------------------------------------------------------------------

void FrameBench<TView>(string name, Func<TView> make) where TView : class, IRender<TView>
{
    var cx = new TestAppContext(0, text);
    var window = cx.OpenWindow((_, app) => app.New(make), new Size<Pixels>(1920, 1080));
    Entity<TView> view = window.RootView;
    // Notifying the root view schedules a frame; the next display tick draws it (as in Rust).
    Bench(name, () =>
    {
        cx.Update(app => view.Update(app, (_, vcx) => vcx.Notify()));
        if (!cx.RunFrame()) throw new InvalidOperationException("notify scheduled no frame");
    });
}

FrameBench("frame/boxes_1000", () => new Boxes(1000));
FrameBench("frame/labels_200", () => new Labels(200));
// The same rows as cached views: notifying the root re-renders it, while every row replays its
// previous output (AnyView.Cached / GPUI's `Entity::cached`).
{
    var cx = new TestAppContext(0, text);
    var window = cx.OpenWindow((_, app) => app.New(() => new CachedLabels(app, 200)), new Size<Pixels>(1920, 1080));
    Entity<CachedLabels> view = window.RootView;
    Bench("frame/labels_200_cached", () =>
    {
        cx.Update(app => view.Update(app, (_, vcx) => vcx.Notify()));
        if (!cx.RunFrame()) throw new InvalidOperationException("notify scheduled no frame");
    });
}

// ---- Port-only: CPU rasterization of a frame (no Rust counterpart; GPUI renders on the GPU) ----

{
    var cx = new TestAppContext(0, text);
    var renderer = new SoftwareRenderer();
    var window = cx.OpenWindow((_, app) => app.New(() => new Labels(60)), new Size<Pixels>(1280, 800));
    window.PlatformWindow.SpriteAtlas = renderer.Atlas;
    window.Window.Refresh();
    window.Window.Draw();
    var framebuffer = new Framebuffer();
    framebuffer.Resize(1280, 800);
    Bench("port_only/software_render_labels_1280x800", () => renderer.Draw(window.Scene, framebuffer));
    // The same frame with bands shared between the caller and background-executor workers.
    var parallel = new SoftwareRenderer(renderer.Atlas, new Gpui.Scheduler.BackgroundExecutor(new Gpui.Scheduler.MainThreadDispatcher()));
    Bench("port_only/software_render_labels_1280x800_parallel", () => parallel.Draw(window.Scene, framebuffer));
}

// ---- Port-only: the same frame on the Vulkan renderer, including readback to the CPU ----
// Skipped when no Vulkan device is present. On lavapipe (CPU Vulkan) this measures LLVM-compiled
// shaders on the CPU, not a GPU.
if (Gpui.Renderer.Vulkan.VulkanRenderer.TryCreate(out Gpui.Renderer.Vulkan.VulkanRenderer? vulkan, out string? vulkanError))
{
    using (vulkan)
    {
        var cx = new TestAppContext(0, text);
        var window = cx.OpenWindow((_, app) => app.New(() => new Labels(60)), new Size<Pixels>(1280, 800));
        window.PlatformWindow.SpriteAtlas = vulkan!.Atlas;
        window.Window.Refresh();
        window.Window.Draw();
        var framebuffer = new Framebuffer();
        framebuffer.Resize(1280, 800);
        Bench("port_only/vulkan_render_labels_1280x800", () => vulkan.Draw(window.Scene, framebuffer));
        var cx2 = new TestAppContext(0, text);
        var window2 = cx2.OpenWindow((_, app) => app.New(() => new Panels()), new Size<Pixels>(1280, 800));
        window2.PlatformWindow.SpriteAtlas = vulkan!.Atlas;
        window2.Window.Refresh();
        window2.Window.Draw();
        Bench("port_only/vulkan_render_panels_1280x800", () => vulkan.Draw(window2.Scene, framebuffer));
    }
}
else
{
    Console.Error.WriteLine($"skipping port_only/vulkan_render_labels_1280x800: {vulkanError}");
}

// ---- Port-only: a path-heavy frame (a filled 2,000-point area chart and 300 small icon paths) ----

{
    Scene paths = PathScene.Build(1280, 800);
    var renderer = new SoftwareRenderer();
    var framebuffer = new Framebuffer();
    framebuffer.Resize(1280, 800);
    Bench("port_only/software_render_paths_1280x800", () => renderer.Draw(paths, framebuffer));
    var parallel = new SoftwareRenderer(renderer.Atlas, new Gpui.Scheduler.BackgroundExecutor(new Gpui.Scheduler.MainThreadDispatcher()));
    Bench("port_only/software_render_paths_1280x800_parallel", () => parallel.Draw(paths, framebuffer));
    if (Gpui.Renderer.Vulkan.VulkanRenderer.TryCreate(out Gpui.Renderer.Vulkan.VulkanRenderer? vulkanPaths, out _))
    {
        using (vulkanPaths)
        {
            Bench("port_only/vulkan_render_paths_1280x800", () => vulkanPaths!.Draw(paths, framebuffer));
        }
    }
}

static class PathScene
{
    public static Scene Build(int width, int height)
    {
        var scene = new Scene();
        var mask = new ContentMask<ScaledPixels>(new Bounds<ScaledPixels>(new(new(0), new(0)), new(new(width), new(height))));
        var random = new Random(42);
        using (var area = new PathBuilder())
        {
            // An area chart: a 2,000-point random walk closed along the bottom edge.
            float y = height * 0.5f;
            area.MoveTo(new(new(0), new(height)));
            for (int i = 0; i < 2000; i++)
            {
                y = Math.Clamp(y + ((float)random.NextDouble() - 0.5f) * 24f, 40, height - 40);
                area.LineTo(new(new(i * (width - 1) / 1999f), new(y)));
            }
            area.LineTo(new(new(width), new(height)));
            area.Close();
            scene.InsertPath(area.Vertices.AsReadOnlySpan(), area.ContourEnds.AsReadOnlySpan(), Rgba(0x3366cc99), FillRule.NonZero, mask);
        }
        for (int i = 0; i < 300; i++)
        {
            // Icon-sized rings (two contours, even-odd) like a toolbar of SVG paths.
            using var icon = new PathBuilder { FillRule = FillRule.EvenOdd };
            float cx = 16 + (i % 30 * 42), cy = 16 + (i / 30 * 42), r = 14;
            for (int c = 0; c < 2; c++)
            {
                float rr = c == 0 ? r : r * 0.55f;
                for (int k = 0; k < 24; k++)
                {
                    float a = k * MathF.PI * 2 / 24;
                    var p = new Point<Pixels>(new(cx + (rr * MathF.Cos(a))), new(cy + (rr * MathF.Sin(a))));
                    if (k == 0)
                    {
                        icon.MoveTo(p);
                    }
                    else
                    {
                        icon.LineTo(p);
                    }
                }
                icon.Close();
            }
            scene.InsertPath(icon.Vertices.AsReadOnlySpan(), icon.ContourEnds.AsReadOnlySpan(), Hsla(i % 17 / 17f, 0.7f, 0.45f, 1), FillRule.EvenOdd, mask);
        }
        scene.Finish();
        return scene;
    }
}

sealed class Panels : IRender<Panels>
{
    public IIntoElement Render(Window window, Context<Panels> cx)
    {
        Div root = Div().Flex().SizeFull().Bg(Rgb(0xf0f0f0)).P2();
        Div panel = Div().Flex().FlexCol().SizeFull().Bg(Rgb(0xe0e0e0)).P2();
        Div inner = Div().Flex().FlexWrap().SizeFull().Bg(Rgb(0xffffff)).Gap1().P1();
        for (int i = 0; i < 1500; i++)
        {
            inner.Child(Div().W(Px(60)).H(Px(18)).Bg(Rgb(0x3366cc + (uint)(i % 64))));
        }
        return root.Child(panel.Child(inner));
    }
}

sealed class Boxes(int count) : IRender<Boxes>
{
    public IIntoElement Render(Window window, Context<Boxes> cx)
    {
        Div root = Div().Flex().FlexWrap().Gap1().P2().SizeFull().Bg(Rgb(0xf0f0f0));
        for (int i = 0; i < count; i++)
        {
            root.Child(Div().Size(Px(24)).Bg(Rgb(0x3366cc + (uint)(i % 64))).Border1().BorderColor(Rgb(0x000000)).RoundedSm());
        }
        return root;
    }
}

sealed class LabelRow(int index) : IRender<LabelRow>
{
    public IIntoElement Render(Window window, Context<LabelRow> cx) =>
        Div().Flex().Gap2().Child($"Row {index}").Child("The quick brown fox jumps over the lazy dog.");
}

sealed class CachedLabels : IRender<CachedLabels>
{
    private readonly Entity<LabelRow>[] _rows;
    private readonly StyleRefinement _rowStyle = new StyleRefinement().WFull().H(Px(23)).FlexShrink0();

    public CachedLabels(App app, int count) =>
        _rows = [.. Enumerable.Range(0, count).Select(i => app.New(() => new LabelRow(i)))];

    public IIntoElement Render(Window window, Context<CachedLabels> cx)
    {
        Div root = Div().Flex().FlexCol().SizeFull().FontFamily("IBM Plex Sans").TextSize(Px(14));
        foreach (Entity<LabelRow> row in _rows)
        {
            root.Child(row.Cached(_rowStyle));
        }
        return root;
    }
}

sealed class Labels(int count) : IRender<Labels>
{
    public IIntoElement Render(Window window, Context<Labels> cx)
    {
        Div root = Div().Flex().FlexCol().SizeFull().FontFamily("IBM Plex Sans").TextSize(Px(14));
        for (int i = 0; i < count; i++)
        {
            root.Child(Div().Flex().Gap2().Child($"Row {i}").Child("The quick brown fox jumps over the lazy dog."));
        }
        return root;
    }
}
