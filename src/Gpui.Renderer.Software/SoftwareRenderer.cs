using System.Numerics;
using Gpui.Scheduler;
using Gpui.Util.Pooling;

namespace Gpui.Renderer.Software;

/// <summary>
/// Rasterizes a <see cref="Scene"/> into a <see cref="Framebuffer"/> on the CPU. Used for
/// headless rendering, screenshots, tests, and as a fallback where no GPU backend runs.
/// </summary>
/// <remarks>
/// The frame is drawn in horizontal bands of <see cref="BandHeight"/> rows. Each band draws the
/// primitives that touch it, in paint order, clipped to its rows; every pixel's math depends only
/// on its own coordinates (paths evaluate edges at absolute rows), so the frame is the same byte
/// for byte whatever the band height or the number of threads. With an <see cref="Executor"/>,
/// bands are shared between the calling thread and background workers: the caller claims bands
/// too and only waits for bands a worker has already started, never for queued work.
/// </remarks>
public sealed class SoftwareRenderer
{
    /// <summary>A primitive that touches rows [Y0, Y1), in paint order.</summary>
    private readonly record struct DrawItem(PrimitiveKind Kind, int Index, int Y0, int Y1, int EdgeBands);

    private readonly PooledList<DrawItem> _items = new();
    private readonly PooledList<int> _bandStarts = new();
    private readonly PooledList<int> _bandItems = new();
    private readonly PooledList<int> _bandCursor = new();
    // Binned path edges (absolute coordinates) and, per binned path band, its run of them.
    private readonly PooledList<Vector4> _binnedEdges = new();
    private readonly PooledList<(int Start, int Count)> _edgeBands = new();
    private readonly BandScratch _scratch = new();
    private readonly Stack<BandScratch> _scratchPool = new();
    private readonly Stack<FrameJob> _jobPool = new();
    private readonly Lock _poolLock = new();
    private int _bandHeight = 32;
    private int _parallelFrames;

    public SoftwareRenderer(SoftwareAtlas? atlas = null, BackgroundExecutor? executor = null)
    {
        Atlas = atlas ?? new SoftwareAtlas();
        Executor = executor;
    }

    public SoftwareAtlas Atlas { get; }

    /// <summary>Runs band workers when set; otherwise the calling thread draws every band.</summary>
    public BackgroundExecutor? Executor { get; }

    /// <summary>Background the framebuffer is cleared to (premultiplied BGRA).</summary>
    public uint ClearColor { get; set; } = 0xFFFFFFFF;

    /// <summary>Rows per band (≥ 1). Does not change the output, only work granularity.</summary>
    public int BandHeight
    {
        get => _bandHeight;
        set => _bandHeight = Math.Max(1, value);
    }

    /// <summary>Most threads drawing one frame, the caller included.</summary>
    public int MaxParallelism { get; set; } = Environment.ProcessorCount;

    /// <summary>Frames smaller than this many pixels are drawn on the calling thread alone.</summary>
    public int MinParallelPixels { get; set; } = 256 * 256;

    /// <summary>Paths with at least this many edges spanning several bands get their edges binned per band.</summary>
    internal int PathBinningMinEdges { get; set; } = 64;

    /// <summary>Frames that dispatched band workers (tests).</summary>
    internal int ParallelFrames => _parallelFrames;

    /// <summary>Renders <paramref name="scene"/> into a new <paramref name="size"/> image of straight-alpha BGRA (Rust's <c>render_scene_to_image</c>).</summary>
    public BgraImage RenderToImage(Scene scene, Size<DevicePixels> size)
    {
        var target = new Framebuffer();
        target.Resize(size.Width.Value, size.Height.Value);
        Draw(scene, target);
        byte[] rgba = target.ToRgbaBytes();
        for (int i = 0; i < rgba.Length; i += 4)
        {
            (rgba[i], rgba[i + 2]) = (rgba[i + 2], rgba[i]);
        }
        return new BgraImage(new Size<DevicePixels>(target.Width, target.Height), rgba);
    }

    public void Draw(Scene scene, Framebuffer target)
    {
        if (target.Width == 0 || target.Height == 0)
        {
            return;
        }
        if (scene.Root == scene && scene.EffectLayers.Count > 0)
        {
            DrawEffectLayers(scene, target);
        }
        DrawRows(scene, target, 0, target.Height);
    }

    /// <summary>Draws the bands covering rows [rowStart, rowEnd), clearing them first.</summary>
    private void DrawRows(Scene scene, Framebuffer target, int rowStart, int rowEnd)
    {
        int height = target.Height;
        int bandHeight = _bandHeight;
        int bandCount = (height + bandHeight - 1) / bandHeight;
        int firstBand = rowStart / bandHeight, endBand = ((rowEnd - 1) / bandHeight) + 1;
        Prepare(scene, target, bandHeight, bandCount);
        if (scene.Backdrops.Count == 0)
        {
            DrawBands(scene, target, firstBand, endBand, clear: true);
            return;
        }
        // Port-only backdrop filters read everything drawn before them, across bands: draw the primitives before each
        // one, filter, and go on with the rest.
        int start = 0;
        bool clear = true;
        for (int i = 0; i < _items.Count; i++)
        {
            if (_items[i].Kind != PrimitiveKind.Backdrop)
            {
                continue;
            }
            BinBands(start, i, bandHeight, bandCount);
            DrawBands(scene, target, firstBand, endBand, clear);
            clear = false;
            ApplyBackdrop(scene.Backdrops[_items[i].Index], target);
            start = i + 1;
        }
        BinBands(start, _items.Count, bandHeight, bandCount);
        DrawBands(scene, target, firstBand, endBand, clear);
    }

    private void DrawBands(Scene scene, Framebuffer target, int firstBand, int endBand, bool clear)
    {
        _clearBands = clear;
        int threads = Math.Min(MaxParallelism, endBand - firstBand);
        if (Executor is null || threads < 2 || firstBand != 0 || (long)target.Width * target.Height < MinParallelPixels)
        {
            for (int band = firstBand; band < endBand; band++)
            {
                DrawBand(scene, target, band, _scratch);
            }
            return;
        }
        DrawParallel(scene, target, endBand, threads - 1, Executor);
    }

    // Port-only effect layers (CSS filter): each layer's filtered content, in pixel rectangles of the target.
    private readonly List<(uint[]? Pixels, int X, int Y, int Width, int Height)> _effectResults = [];
    private SoftwareRenderer? _layerRenderer;
    private Framebuffer? _layerTarget;
    private bool _clearBands = true;

    /// <summary>
    /// Renders every effect layer of the frame offscreen (innermost first, so a layer's content can composite its
    /// nested layers), filters it, and keeps the result for its <see cref="EffectComposite"/>.
    /// </summary>
    private void DrawEffectLayers(Scene root, Framebuffer target)
    {
        ReturnEffectResults();
        IReadOnlyList<EffectLayer> layers = root.EffectLayers;
        for (int i = 0; i < layers.Count; i++)
        {
            _effectResults.Add((null, 0, 0, 0, 0));
        }
        _layerRenderer ??= new SoftwareRenderer(Atlas) { ClearColor = 0, BandHeight = BandHeight };
        _layerRenderer.SubpixelLayoutIsBgr = SubpixelLayoutIsBgr;
        _layerRenderer.SharedResults = _effectResults;
        _layerTarget ??= new Framebuffer();
        _layerTarget.Resize(target.Width, target.Height);
        for (int i = layers.Count - 1; i >= 0; i--)
        {
            EffectLayer layer = layers[i];
            Bounds<ScaledPixels> b = layer.Bounds;
            int x0 = Math.Max(0, (int)b.Left.Value), y0 = Math.Max(0, (int)b.Top.Value);
            int x1 = Math.Min(target.Width, (int)b.Right.Value), y1 = Math.Min(target.Height, (int)b.Bottom.Value);
            if (x1 <= x0 || y1 <= y0)
            {
                continue;
            }
            _layerRenderer.DrawRows(layer.Content, _layerTarget, y0, y1);
            int w = x1 - x0, h = y1 - y0;
            uint[] pixels = System.Buffers.ArrayPool<uint>.Shared.Rent(w * h);
            for (int y = 0; y < h; y++)
            {
                _layerTarget.Row(y0 + y).Slice(x0, w).CopyTo(pixels.AsSpan(y * w, w));
            }
            if (layer.Filter is { } filter)
            {
                Filters.Apply(pixels, w, h, filter, layer.Scale, FilterEdge.Transparent);
            }
            if (layer.HasMask)
            {
                // Port-only CSS mask-image: the mask's alpha multiplies the filtered content.
                _layerRenderer.DrawRows(layer.Mask!, _layerTarget, y0, y1);
                for (int y = 0; y < h; y++)
                {
                    Filters.MaskRow(pixels.AsSpan(y * w, w), _layerTarget.Row(y0 + y).Slice(x0, w));
                }
            }
            _effectResults[i] = (pixels, x0, y0, w, h);
        }
    }

    private void ReturnEffectResults()
    {
        foreach ((uint[]? pixels, _, _, _, _) in _effectResults)
        {
            if (pixels is not null)
            {
                System.Buffers.ArrayPool<uint>.Shared.Return(pixels);
            }
        }
        _effectResults.Clear();
    }

    /// <summary>The effect results a layer renderer reads (its root renderer's).</summary>
    private List<(uint[]? Pixels, int X, int Y, int Width, int Height)>? SharedResults { get; set; }

    /// <summary>Composites an effect layer's result over the target within its bounds and content mask.</summary>
    private void DrawEffect(in EffectComposite effect, Framebuffer target, RowSpan rows)
    {
        List<(uint[]? Pixels, int X, int Y, int Width, int Height)> results = SharedResults ?? _effectResults;
        if ((uint)effect.Layer >= (uint)results.Count || results[effect.Layer] is not { Pixels: { } pixels } result)
        {
            return;
        }
        if (!PixelRect(effect.Bounds, effect.ContentMask, target, rows, out int x0, out int y0, out int x1, out int y1))
        {
            return;
        }
        x0 = Math.Max(x0, result.X);
        y0 = Math.Max(y0, result.Y);
        x1 = Math.Min(x1, result.X + result.Width);
        y1 = Math.Min(y1, result.Y + result.Height);
        for (int y = y0; y < y1; y++)
        {
            Span<uint> row = target.Row(y);
            int source = ((y - result.Y) * result.Width) - result.X;
            for (int x = x0; x < x1; x++)
            {
                uint src = pixels[source + x];
                float factor = MaskCoverage(effect.ContentMask, x, y);
                if (factor < 1f)
                {
                    src = Scale(src, factor);
                }
                row[x] = Blend.Over(src, row[x]);
            }
        }
    }

    /// <summary>
    /// Port-only CSS backdrop-filter: filters the target's pixels inside the backdrop's bounds (blurs mirror at its
    /// edges) and draws the result over them inside its rounded bounds and content mask.
    /// </summary>
    private static void ApplyBackdrop(in BackdropFilter backdrop, Framebuffer target)
    {
        if (!PixelRect(backdrop.Bounds, backdrop.ContentMask, target, out int x0, out int y0, out int x1, out int y1))
        {
            return;
        }
        // The filter reads the whole (on-screen) backdrop box, not only the clipped part.
        int bx0 = Math.Max(0, (int)MathF.Floor(backdrop.Bounds.Left.Value)), by0 = Math.Max(0, (int)MathF.Floor(backdrop.Bounds.Top.Value));
        int bx1 = Math.Min(target.Width, (int)MathF.Ceiling(backdrop.Bounds.Right.Value)), by1 = Math.Min(target.Height, (int)MathF.Ceiling(backdrop.Bounds.Bottom.Value));
        int w = bx1 - bx0, h = by1 - by0;
        uint[] pixels = System.Buffers.ArrayPool<uint>.Shared.Rent(w * h);
        try
        {
            for (int y = 0; y < h; y++)
            {
                target.Row(by0 + y).Slice(bx0, w).CopyTo(pixels.AsSpan(y * w, w));
            }
            Filters.Apply(pixels, w, h, backdrop.Filter, backdrop.Scale, FilterEdge.Mirror);
            bool rounded = backdrop.CornerRadii != default;
            for (int y = y0; y < y1; y++)
            {
                Span<uint> row = target.Row(y);
                for (int x = x0; x < x1; x++)
                {
                    uint src = pixels[((y - by0) * w) + (x - bx0)];
                    float factor = MaskCoverage(backdrop.ContentMask, x, y);
                    if (rounded)
                    {
                        factor *= Shaders.Saturate(0.5f - Shaders.QuadSdf(new Vector2(x + 0.5f, y + 0.5f), backdrop.Bounds, backdrop.CornerRadii));
                    }
                    if (factor < 1f)
                    {
                        src = Scale(src, factor);
                    }
                    row[x] = Blend.Over(src, row[x]);
                }
            }
        }
        finally
        {
            System.Buffers.ArrayPool<uint>.Shared.Return(pixels);
        }
    }

    /// <summary>Lists the primitives in paint order with their rows, bins them per band, and bins large paths' edges.</summary>
    private void Prepare(Scene scene, Framebuffer target, int bandHeight, int bandCount)
    {
        _items.Clear();
        _binnedEdges.Clear();
        _edgeBands.Clear();
        foreach (PrimitiveBatch batch in scene.Batches())
        {
            for (int i = batch.Start; i < batch.Start + batch.Count; i++)
            {
                bool visible;
                int y0, y1;
                switch (batch.Kind)
                {
                    case PrimitiveKind.Shadow:
                        visible = Rows(scene.Shadows[i].Transform.TransformBounds(scene.Shadows[i].Bounds), scene.Shadows[i].ContentMask, target, out y0, out y1);
                        break;
                    case PrimitiveKind.Quad:
                        visible = Rows(scene.Quads[i].Transform.TransformBounds(scene.Quads[i].Bounds), scene.Quads[i].ContentMask, target, out y0, out y1);
                        break;
                    case PrimitiveKind.Path:
                        visible = Rows(scene.Paths[i].Bounds, scene.Paths[i].ContentMask, target, out y0, out y1);
                        break;
                    case PrimitiveKind.Underline:
                        visible = Rows(scene.Underlines[i].Transform.TransformBounds(scene.Underlines[i].Bounds), scene.Underlines[i].ContentMask, target, out y0, out y1);
                        break;
                    case PrimitiveKind.MonochromeSprite:
                    {
                        ref readonly MonochromeSprite sprite = ref scene.MonochromeSprites[i];
                        visible = Rows(sprite.Transformation.IsUnit ? sprite.Bounds : sprite.Transformation.TransformBounds(sprite.Bounds), sprite.ContentMask, target, out y0, out y1);
                        break;
                    }
                    case PrimitiveKind.SubpixelSprite:
                    {
                        ref readonly SubpixelSprite sprite = ref scene.SubpixelSprites[i];
                        visible = Rows(sprite.Transformation.IsUnit ? sprite.Bounds : sprite.Transformation.TransformBounds(sprite.Bounds), sprite.ContentMask, target, out y0, out y1);
                        break;
                    }
                    case PrimitiveKind.PolychromeSprite:
                        visible = Rows(scene.PolychromeSprites[i].Transform.TransformBounds(scene.PolychromeSprites[i].Bounds), scene.PolychromeSprites[i].ContentMask, target, out y0, out y1);
                        break;
                    case PrimitiveKind.Effect:
                        visible = Rows(scene.Effects[i].Bounds, scene.Effects[i].ContentMask, target, out y0, out y1);
                        break;
                    case PrimitiveKind.Backdrop:
                        visible = Rows(scene.Backdrops[i].Bounds, scene.Backdrops[i].ContentMask, target, out y0, out y1);
                        break;
                    default:
                        visible = false;
                        y0 = y1 = 0;
                        break;
                }
                if (!visible)
                {
                    continue;
                }
                int edgeBands = -1;
                if (batch.Kind == PrimitiveKind.Path && (y1 - 1) / bandHeight > y0 / bandHeight)
                {
                    edgeBands = BinPathEdges(scene, scene.Paths[i], y0, y1, bandHeight);
                }
                _items.Add(new DrawItem(batch.Kind, i, y0, y1, edgeBands));
            }
        }

        BinBands(0, _items.Count, bandHeight, bandCount);
    }

    /// <summary>Counting sort of items [from, to) into bands, keeping paint order within each band.</summary>
    private void BinBands(int from, int to, int bandHeight, int bandCount)
    {
        _bandStarts.Clear();
        _bandStarts.EnsureCapacity(bandCount + 1);
        for (int b = 0; b <= bandCount; b++)
        {
            _bandStarts.Add(0);
        }
        Span<int> starts = _bandStarts.AsSpan();
        ReadOnlySpan<DrawItem> items = _items.AsReadOnlySpan()[from..to];
        foreach (DrawItem item in items)
        {
            for (int b = item.Y0 / bandHeight; b <= (item.Y1 - 1) / bandHeight; b++)
            {
                starts[b + 1]++;
            }
        }
        for (int b = 0; b < bandCount; b++)
        {
            starts[b + 1] += starts[b];
        }
        _bandCursor.Clear();
        _bandCursor.AddRange(starts[..bandCount]);
        Span<int> cursor = _bandCursor.AsSpan();
        _bandItems.Clear();
        _bandItems.EnsureCapacity(starts[bandCount]);
        for (int i = 0; i < starts[bandCount]; i++)
        {
            _bandItems.Add(0);
        }
        Span<int> bandItems = _bandItems.AsSpan();
        for (int i = 0; i < items.Length; i++)
        {
            for (int b = items[i].Y0 / bandHeight; b <= (items[i].Y1 - 1) / bandHeight; b++)
            {
                bandItems[cursor[b]++] = from + i;
            }
        }
    }

    /// <summary>
    /// Copies a large path's edges into a run per band it spans (contour order kept, so each
    /// band accumulates the same edges in the same order as without binning). Returns the index
    /// of the path's first band run, or -1 for paths too small to bother.
    /// </summary>
    private int BinPathEdges(Scene scene, in PaintedPath path, int y0, int y1, int bandHeight)
    {
        if (path.VertexCount < PathBinningMinEdges)
        {
            return -1;
        }
        ReadOnlySpan<Vector2> vertices = scene.PathVertices.AsReadOnlySpan().Slice(path.VertexStart, path.VertexCount);
        ReadOnlySpan<int> contours = scene.PathContourEnds.AsReadOnlySpan().Slice(path.ContourStart, path.ContourCount);
        int b0 = y0 / bandHeight, b1 = ((y1 - 1) / bandHeight) + 1;
        int first = _edgeBands.Count;
        for (int b = b0; b < b1; b++)
        {
            _edgeBands.Add((0, 0));
        }
        Span<(int Start, int Count)> runs = _edgeBands.AsSpan(first, b1 - b0);
        int start = 0;
        foreach (int end in contours)
        {
            for (int i = start; i < end; i++)
            {
                if (EdgeBands(vertices[i], vertices[i + 1 < end ? i + 1 : start], bandHeight, b0, b1, out int e0, out int e1))
                {
                    for (int b = e0; b < e1; b++)
                    {
                        runs[b - b0].Count++;
                    }
                }
            }
            start = end;
        }
        int total = _binnedEdges.Count;
        for (int b = 0; b < runs.Length; b++)
        {
            runs[b].Start = total;
            total += runs[b].Count;
            runs[b].Count = 0;
        }
        int edgeBase = _binnedEdges.Count;
        _binnedEdges.EnsureCapacity(total);
        for (int i = edgeBase; i < total; i++)
        {
            _binnedEdges.Add(default);
        }
        Span<Vector4> edges = _binnedEdges.AsSpan();
        start = 0;
        foreach (int end in contours)
        {
            for (int i = start; i < end; i++)
            {
                Vector2 a = vertices[i], c = vertices[i + 1 < end ? i + 1 : start];
                if (EdgeBands(a, c, bandHeight, b0, b1, out int e0, out int e1))
                {
                    for (int b = e0; b < e1; b++)
                    {
                        ref (int Start, int Count) run = ref runs[b - b0];
                        edges[run.Start + run.Count++] = new Vector4(a.X, a.Y, c.X, c.Y);
                    }
                }
            }
            start = end;
        }
        return first;
    }

    /// <summary>The bands [e0, e1) ∩ [b0, b1) whose rows <see cref="AccumulateLine"/> would touch for the edge a→c.</summary>
    private static bool EdgeBands(Vector2 a, Vector2 c, int bandHeight, int b0, int b1, out int e0, out int e1)
    {
        e0 = e1 = 0;
        if (a.Y == c.Y || float.IsNaN(a.Y) || float.IsNaN(c.Y))
        {
            return false;
        }
        float lo = MathF.Floor(MathF.Min(a.Y, c.Y)), hi = MathF.Ceiling(MathF.Max(a.Y, c.Y));
        // Rows [lo, hi); clamp in float first so huge coordinates don't overflow int.
        float top = b0 * (float)bandHeight, bottom = b1 * (float)bandHeight;
        if (hi <= top || lo >= bottom)
        {
            return false;
        }
        e0 = Math.Max(b0, (int)MathF.Max(lo, top) / bandHeight);
        e1 = Math.Min(b1, (((int)MathF.Min(hi, bottom) - 1) / bandHeight) + 1);
        return e1 > e0;
    }

    /// <summary>Clears the band's rows and draws its primitives, in paint order, clipped to its rows.</summary>
    private void DrawBand(Scene scene, Framebuffer target, int band, BandScratch scratch)
    {
        int bandHeight = _bandHeight;
        var rows = new RowSpan(band * bandHeight, Math.Min(target.Height, (band + 1) * bandHeight), band);
        if (_clearBands)
        {
            target.Pixels.Slice(rows.Start * target.Width, (rows.End - rows.Start) * target.Width).Fill(ClearColor);
        }
        ReadOnlySpan<DrawItem> items = _items.AsReadOnlySpan();
        ReadOnlySpan<int> bandItems = _bandItems.AsReadOnlySpan()[_bandStarts[band].._bandStarts[band + 1]];
        foreach (int index in bandItems)
        {
            DrawItem item = items[index];
            int i = item.Index;
            switch (item.Kind)
            {
                case PrimitiveKind.Shadow:
                    DrawShadow(scene.Shadows[i], target, rows);
                    break;
                case PrimitiveKind.Quad:
                    DrawQuad(scene.Quads[i], target, rows);
                    break;
                case PrimitiveKind.Path:
                    DrawPath(scene, scene.Paths[i], item, target, rows, scratch);
                    break;
                case PrimitiveKind.Underline:
                    DrawUnderline(scene.Underlines[i], target, rows);
                    break;
                case PrimitiveKind.MonochromeSprite:
                    DrawMonochrome(scene, scene.MonochromeSprites[i], target, rows);
                    break;
                case PrimitiveKind.SubpixelSprite:
                    DrawSubpixel(scene.SubpixelSprites[i], target, rows);
                    break;
                case PrimitiveKind.PolychromeSprite:
                    DrawPolychrome(scene.PolychromeSprites[i], target, rows);
                    break;
                case PrimitiveKind.Effect:
                    DrawEffect(scene.Effects[i], target, rows);
                    break;
                case PrimitiveKind.Backdrop:
                    // Applied between bands (DrawRows).
                    break;
            }
        }
    }

    private void DrawParallel(Scene scene, Framebuffer target, int bandCount, int workers, BackgroundExecutor executor)
    {
        FrameJob job;
        lock (_poolLock)
        {
            job = _jobPool.Count > 0 ? _jobPool.Pop() : new FrameJob();
        }
        job.Start(this, scene, target, bandCount, workers + 1);
        for (int w = 0; w < workers; w++)
        {
            executor.Dispatcher.Dispatch(new Runnable(static state => ((FrameJob)state!).RunWorker(), job), Priority.High);
        }
        _parallelFrames++;
        // The caller draws bands too, then waits only for bands that workers have claimed.
        job.DrawBands(_scratch);
        var spin = default(SpinWait);
        while (Volatile.Read(ref job.Done) < bandCount)
        {
            spin.SpinOnce(sleep1Threshold: -1);
        }
        Exception? error = job.Error;
        job.Release();
        if (error is not null)
        {
            throw new AggregateException("A software renderer band failed.", error);
        }
    }

    private BandScratch RentScratch()
    {
        lock (_poolLock)
        {
            return _scratchPool.Count > 0 ? _scratchPool.Pop() : new BandScratch();
        }
    }

    private void Return(BandScratch scratch)
    {
        lock (_poolLock)
        {
            _scratchPool.Push(scratch);
        }
    }

    private void Return(FrameJob job)
    {
        lock (_poolLock)
        {
            _jobPool.Push(job);
        }
    }

    /// <summary>
    /// One frame's band queue, shared by the caller and its workers. Pooled: it returns to the
    /// renderer only once every worker dispatched for it has run (late workers find no bands).
    /// </summary>
    private sealed class FrameJob
    {
        private SoftwareRenderer? _renderer;
        private Scene? _scene;
        private Framebuffer? _target;
        private int _bandCount;
        private int _next;
        private int _references;
        public int Done;
        public Exception? Error;

        public void Start(SoftwareRenderer renderer, Scene scene, Framebuffer target, int bandCount, int references)
        {
            _renderer = renderer;
            _scene = scene;
            _target = target;
            _bandCount = bandCount;
            _next = 0;
            Done = 0;
            Error = null;
            Volatile.Write(ref _references, references);
        }

        public void RunWorker()
        {
            SoftwareRenderer renderer = _renderer!;
            BandScratch? scratch = null;
            try
            {
                if (Volatile.Read(ref _next) < _bandCount)
                {
                    scratch = renderer.RentScratch();
                    DrawBands(scratch);
                }
            }
            finally
            {
                if (scratch is not null)
                {
                    renderer.Return(scratch);
                }
                Release();
            }
        }

        public void DrawBands(BandScratch scratch)
        {
            while (true)
            {
                int band = Interlocked.Increment(ref _next) - 1;
                if (band >= _bandCount)
                {
                    return;
                }
                try
                {
                    _renderer!.DrawBand(_scene!, _target!, band, scratch);
                }
                catch (Exception e)
                {
                    Interlocked.CompareExchange(ref Error, e, null);
                }
                Interlocked.Increment(ref Done);
            }
        }

        public void Release()
        {
            if (Interlocked.Decrement(ref _references) == 0)
            {
                SoftwareRenderer renderer = _renderer!;
                _scene = null;
                _target = null;
                renderer.Return(this);
            }
        }
    }

    /// <summary>Per-thread scratch buffers for path accumulation.</summary>
    private sealed class BandScratch
    {
        public PooledList<float> Accumulation { get; } = new();
        public PooledList<byte> Coverage { get; } = new();
    }

    /// <summary>The rows [Start, End) of band <see cref="Band"/>.</summary>
    private readonly record struct RowSpan(int Start, int End, int Band);

    /// <summary>The pixel rows covered by <paramref name="bounds"/> ∩ <paramref name="mask"/> ∩ target, as <see cref="PixelRect"/>.</summary>
    private static bool Rows(in Bounds<ScaledPixels> bounds, in ContentMask<ScaledPixels> mask, Framebuffer target, out int y0, out int y1)
    {
        bool visible = PixelRect(bounds, mask, target, out _, out y0, out _, out y1);
        return visible;
    }

    /// <summary><see cref="PixelRect"/> limited to the band's rows.</summary>
    private static bool PixelRect(in Bounds<ScaledPixels> bounds, in ContentMask<ScaledPixels> mask, Framebuffer target, RowSpan rows, out int x0, out int y0, out int x1, out int y1)
    {
        if (!PixelRect(bounds, mask, target, out x0, out y0, out x1, out y1))
        {
            return false;
        }
        y0 = Math.Max(y0, rows.Start);
        y1 = Math.Min(y1, rows.End);
        return y1 > y0;
    }

    /// <summary>The pixel rectangle covered by <paramref name="bounds"/> ∩ <paramref name="mask"/> ∩ target.</summary>
    private static bool PixelRect(in Bounds<ScaledPixels> bounds, in ContentMask<ScaledPixels> mask, Framebuffer target, out int x0, out int y0, out int x1, out int y1)
    {
        Bounds<ScaledPixels> clip = bounds.Intersect(mask.Bounds);
        x0 = Math.Max(0, (int)MathF.Floor(clip.Left.Value));
        y0 = Math.Max(0, (int)MathF.Floor(clip.Top.Value));
        x1 = Math.Min(target.Width, (int)MathF.Ceiling(clip.Right.Value));
        y1 = Math.Min(target.Height, (int)MathF.Ceiling(clip.Bottom.Value));
        return x1 > x0 && y1 > y0;
    }

    /// <summary>Fractional coverage of a pixel by the content mask, so clipped edges antialias like the GPU path.</summary>
    private static float MaskCoverage(in ContentMask<ScaledPixels> mask, int x, int y)
    {
        float left = Math.Clamp(mask.Bounds.Left.Value - x, 0f, 1f);
        float right = Math.Clamp(x + 1 - mask.Bounds.Right.Value, 0f, 1f);
        float top = Math.Clamp(mask.Bounds.Top.Value - y, 0f, 1f);
        float bottom = Math.Clamp(y + 1 - mask.Bounds.Bottom.Value, 0f, 1f);
        return (1f - left - right) * (1f - top - bottom);
    }

    private static bool IsPixelAligned(in Bounds<ScaledPixels> b) =>
        b.Left.Value == MathF.Floor(b.Left.Value) && b.Top.Value == MathF.Floor(b.Top.Value)
        && b.Right.Value == MathF.Floor(b.Right.Value) && b.Bottom.Value == MathF.Floor(b.Bottom.Value);

    /// <summary>Port-only: maps window pixel centers into a rigidly transformed primitive's own space.</summary>
    private readonly struct InverseRigid
    {
        private readonly float _cos, _sin, _tx, _ty;

        public InverseRigid(in RigidTransform t)
        {
            (_sin, _cos) = MathF.SinCos(t.Angle);
            _tx = t.Tx;
            _ty = t.Ty;
        }

        public Vector2 Map(float x, float y)
        {
            float dx = x - _tx, dy = y - _ty;
            return new Vector2((_cos * dx) + (_sin * dy), (-_sin * dx) + (_cos * dy));
        }
    }

    private static void DrawQuad(in Quad quad, Framebuffer target, RowSpan rows)
    {
        if (!quad.Transform.IsIdentity)
        {
            DrawTransformedQuad(quad, target, rows);
            return;
        }
        if (!PixelRect(quad.Bounds, quad.ContentMask, target, rows, out int x0, out int y0, out int x1, out int y1))
        {
            return;
        }
        bool plain = quad.Background.Tag == BackgroundTag.Solid
            && quad.CornerRadii == default
            && (quad.BorderWidths == default || !quad.HasVisibleBorderColor)
            && IsPixelAligned(quad.Bounds.Intersect(quad.ContentMask.Bounds));
        if (plain)
        {
            // Fast path: a SIMD row fill.
            uint color = ColorF.From(quad.Background.SolidColor).ToPremultiplied(1f);
            for (int y = y0; y < y1; y++)
            {
                Blend.OverRow(target.Row(y).Slice(x0, x1 - x0), color);
            }
            return;
        }
        Shaders.PreparedBackground prepared = Shaders.Prepare(quad.Background, quad.Bounds);
        ColorF borderColor = ColorF.From(quad.BorderColor);
        Shaders.SideColors? sides = Shaders.SideColors.From(quad.BorderColors);
        for (int y = y0; y < y1; y++)
        {
            Span<uint> row = target.Row(y);
            for (int x = x0; x < x1; x++)
            {
                (ColorF color, float coverage) = Shaders.Quad(quad, prepared, borderColor, sides, new Vector2(x + 0.5f, y + 0.5f));
                coverage *= MaskCoverage(quad.ContentMask, x, y);
                if (coverage > 0f && color.A > 0f)
                {
                    row[x] = Blend.Over(color.ToPremultiplied(coverage), row[x]);
                }
            }
        }
        Shaders.Release(prepared);
    }

    /// <summary>Port-only: a quad inside a rotated element, shaded in its own space at each pixel center.</summary>
    private static void DrawTransformedQuad(in Quad quad, Framebuffer target, RowSpan rows)
    {
        if (!PixelRect(quad.Transform.TransformBounds(quad.Bounds), quad.ContentMask, target, rows, out int x0, out int y0, out int x1, out int y1))
        {
            return;
        }
        var inverse = new InverseRigid(quad.Transform);
        Shaders.PreparedBackground prepared = Shaders.Prepare(quad.Background, quad.Bounds);
        ColorF borderColor = ColorF.From(quad.BorderColor);
        Shaders.SideColors? sides = Shaders.SideColors.From(quad.BorderColors);
        for (int y = y0; y < y1; y++)
        {
            Span<uint> row = target.Row(y);
            for (int x = x0; x < x1; x++)
            {
                (ColorF color, float coverage) = Shaders.Quad(quad, prepared, borderColor, sides, inverse.Map(x + 0.5f, y + 0.5f));
                coverage *= MaskCoverage(quad.ContentMask, x, y);
                if (coverage > 0f && color.A > 0f)
                {
                    row[x] = Blend.Over(color.ToPremultiplied(coverage), row[x]);
                }
            }
        }
        Shaders.Release(prepared);
    }

    private static void DrawShadow(in Shadow shadow, Framebuffer target, RowSpan rows)
    {
        bool transformed = !shadow.Transform.IsIdentity;
        if (!PixelRect(transformed ? shadow.Transform.TransformBounds(shadow.Bounds) : shadow.Bounds, shadow.ContentMask, target, rows, out int x0, out int y0, out int x1, out int y1))
        {
            return;
        }
        var inverse = new InverseRigid(shadow.Transform);
        ColorF color = ColorF.From(shadow.Color);
        var shapeSize = new Vector2(shadow.ShapeBounds.Size.Width.Value, shadow.ShapeBounds.Size.Height.Value);
        Vector2 center = new Vector2(shadow.ShapeBounds.Origin.X.Value, shadow.ShapeBounds.Origin.Y.Value) + (shapeSize / 2f);
        Shaders.BlurredRect prepared = Shaders.PrepareBlurredRoundedRect(shapeSize, shadow.ShapeCornerRadii, shadow.BlurRadius.Value);
        for (int y = y0; y < y1; y++)
        {
            Span<uint> row = target.Row(y);
            for (int x = x0; x < x1; x++)
            {
                Vector2 p = transformed ? inverse.Map(x + 0.5f, y + 0.5f) : new Vector2(x + 0.5f, y + 0.5f);
                float alpha = shadow.BlurRadius.Value == 0f
                    ? Shaders.Saturate(0.5f - Shaders.QuadSdf(p, shadow.ShapeBounds, shadow.ShapeCornerRadii))
                    : Shaders.BlurredRoundedRect(p - center, prepared);
                if (shadow.Inset)
                {
                    alpha = (1f - alpha) * Shaders.Saturate(0.5f - Shaders.QuadSdf(p, shadow.Bounds, shadow.CornerRadii));
                }
                else if (shadow.ExcludesBox)
                {
                    alpha *= 1f - Shaders.Saturate(0.5f - Shaders.QuadSdf(p, shadow.ExcludedBounds, shadow.CornerRadii));
                }
                alpha *= MaskCoverage(shadow.ContentMask, x, y);
                if (alpha > 0f)
                {
                    row[x] = Blend.Over(color.ToPremultiplied(alpha), row[x]);
                }
            }
        }
    }

    private static void DrawUnderline(in Underline underline, Framebuffer target, RowSpan rows)
    {
        bool transformed = !underline.Transform.IsIdentity;
        if (!PixelRect(transformed ? underline.Transform.TransformBounds(underline.Bounds) : underline.Bounds, underline.ContentMask, target, rows, out int x0, out int y0, out int x1, out int y1))
        {
            return;
        }
        var inverse = new InverseRigid(underline.Transform);
        ColorF color = ColorF.From(underline.Color);
        float thickness = underline.Thickness.Value;
        for (int y = y0; y < y1; y++)
        {
            Span<uint> row = target.Row(y);
            for (int x = x0; x < x1; x++)
            {
                float alpha;
                if (underline.Wavy)
                {
                    // The original's `fs_underline`: distance to a sine wave across the bounds' middle.
                    const float WaveFrequency = 2f, WaveHeightRatio = 0.8f;
                    float waveThickness = underline.WaveThickness.Value;
                    float height = underline.Bounds.Size.Height.Value;
                    Vector2 local = transformed ? inverse.Map(x + 0.5f, y + 0.5f) : new Vector2(x + 0.5f, y + 0.5f);
                    float stx = (local.X - underline.Bounds.Origin.X.Value) / height;
                    float sty = ((local.Y - underline.Bounds.Origin.Y.Value) / height) - 0.5f;
                    float frequency = MathF.PI * WaveFrequency * waveThickness / height;
                    float amplitude = waveThickness * WaveHeightRatio / height;
                    float sine = MathF.Sin(stx * frequency) * amplitude;
                    float dSine = MathF.Cos(stx * frequency) * amplitude * frequency;
                    float distance = (sty - sine) / MathF.Sqrt(1f + (dSine * dSine)) * height;
                    float half = thickness * 0.5f;
                    alpha = Shaders.Saturate(0.5f - MathF.Max(-(distance + half), distance - half));
                }
                else
                {
                    alpha = 1f;
                }
                if (transformed)
                {
                    // Port-only: a rotated underline's edges are antialiased in its own space.
                    alpha *= Shaders.Saturate(0.5f - Shaders.QuadSdf(inverse.Map(x + 0.5f, y + 0.5f), underline.Bounds, default));
                }
                alpha *= MaskCoverage(underline.ContentMask, x, y);
                if (alpha > 0)
                {
                    row[x] = Blend.Over(color.ToPremultiplied(alpha), row[x]);
                }
            }
        }
    }

    private void DrawMonochrome(Scene scene, in MonochromeSprite sprite, Framebuffer target, RowSpan rows)
    {
        AtlasTexture texture = Atlas.Texture(sprite.Tile.TextureId);
        if (texture.Alpha is not { } alpha)
        {
            return;
        }
        if (!sprite.Transformation.IsUnit)
        {
            DrawTransformedMonochrome(sprite, texture, alpha, target, rows);
            return;
        }
        if (!PixelRect(sprite.Bounds, sprite.ContentMask, target, rows, out int x0, out int y0, out int x1, out int y1))
        {
            return;
        }
        ColorF color = ColorF.From(sprite.Color);
        int ox = (int)MathF.Floor(sprite.Bounds.Origin.X.Value);
        int oy = (int)MathF.Floor(sprite.Bounds.Origin.Y.Value);
        int tx = sprite.Tile.Bounds.Origin.X.Value;
        int ty = sprite.Tile.Bounds.Origin.Y.Value;
        int tw = sprite.Tile.Bounds.Size.Width.Value;
        int th = sprite.Tile.Bounds.Size.Height.Value;
        float bw = sprite.Bounds.Size.Width.Value;
        float bh = sprite.Bounds.Size.Height.Value;
        if (MathF.Abs(bw - tw) > 0.5f || MathF.Abs(bh - th) > 0.5f)
        {
            DrawScaledMonochrome(sprite, texture, alpha, color, target, x0, y0, x1, y1);
            return;
        }
        x1 = Math.Min(x1, ox + tw);
        y1 = Math.Min(y1, oy + th);
        x0 = Math.Max(x0, ox);
        y0 = Math.Max(y0, oy);
        if (x1 <= x0)
        {
            return;
        }
        byte[] lut = CoverageCorrection(color);
        int width = x1 - x0;
        if (scene.SpriteFillOf(sprite.Fill) is { } fill)
        {
            DrawFilledMonochrome(fill, lut, alpha, texture.Size, tx + (x0 - ox), ty + (y0 - oy), target, x0, y0, x1, y1);
            return;
        }
        byte[] rented = System.Buffers.ArrayPool<byte>.Shared.Rent(width);
        Span<byte> corrected = rented.AsSpan(0, width);
        for (int y = y0; y < y1; y++)
        {
            ReadOnlySpan<byte> coverage = alpha.AsSpan(((ty + y - oy) * texture.Size) + tx + (x0 - ox), width);
            for (int i = 0; i < width; i++)
            {
                corrected[i] = lut[coverage[i]];
            }
            Blend.OverRowWithCoverage(target.Row(y).Slice(x0, width), corrected, color);
        }
        System.Buffers.ArrayPool<byte>.Shared.Return(rented);
    }

    /// <summary>
    /// Port-only: a glyph mask filled with a background spanning its text element (<see cref="SpriteFill"/>), sampled
    /// per pixel as the quad shader does; texel (<paramref name="u0"/>, <paramref name="v0"/>) maps to pixel (x0, y0).
    /// </summary>
    private static void DrawFilledMonochrome(SpriteFill fill, byte[] lut, byte[] alpha, int stride, int u0, int v0, Framebuffer target, int x0, int y0, int x1, int y1)
    {
        Bounds<ScaledPixels> area = fill.Bounds;
        Shaders.PreparedBackground prepared = Shaders.Prepare(fill.Background, area);
        try
        {
            for (int y = y0; y < y1; y++)
            {
                Span<uint> row = target.Row(y);
                int texel = ((v0 + y - y0) * stride) + u0;
                for (int x = x0; x < x1; x++)
                {
                    byte coverage = lut[alpha[texel + x - x0]];
                    if (coverage == 0)
                    {
                        continue;
                    }
                    ColorF color = Shaders.BackgroundColor(prepared, fill.Background, area, new System.Numerics.Vector2(x + 0.5f, y + 0.5f));
                    if (color.A > 0f)
                    {
                        row[x] = Blend.Over(color.ToPremultiplied(coverage / 255f), row[x]);
                    }
                }
            }
        }
        finally
        {
            Shaders.Release(prepared);
        }
    }

    [ThreadStatic] private static byte[]? t_correction;
    [ThreadStatic] private static ColorF t_correctionColor;

    /// <summary>
    /// GPUI's contrast and gamma correction of monochrome sprite coverage for a color, as a lookup
    /// table; the last table is kept per thread, since consecutive glyphs mostly share a color.
    /// </summary>
    private static byte[] CoverageCorrection(ColorF color)
    {
        if (t_correction is not { } lut || t_correctionColor != color)
        {
            lut = t_correction ??= new byte[256];
            Shaders.TextCoverageCorrection(lut, color.R, color.G, color.B);
            t_correctionColor = color;
        }
        return lut;
    }

    /// <summary>
    /// Draws a mask through its transformation (rotated/scaled SVGs), like the Vulkan shader: every
    /// pixel whose center maps back inside the sprite's bounds samples the tile bilinearly there,
    /// times the content mask's coverage.
    /// </summary>
    private static void DrawTransformedMonochrome(in MonochromeSprite sprite, AtlasTexture texture, byte[] alpha, Framebuffer target, RowSpan rows)
    {
        TransformationMatrix m = sprite.Transformation;
        float det = (m.M00 * m.M11) - (m.M01 * m.M10);
        float bw = sprite.Bounds.Size.Width.Value, bh = sprite.Bounds.Size.Height.Value;
        if (MathF.Abs(det) < 1e-12f || bw <= 0 || bh <= 0)
        {
            return;
        }
        Bounds<ScaledPixels> transformed = m.TransformBounds(sprite.Bounds);
        if (!PixelRect(transformed, sprite.ContentMask, target, rows, out int x0, out int y0, out int x1, out int y1))
        {
            return;
        }
        // Inverse of the 2×3 affine matrix.
        float i00 = m.M11 / det, i01 = -m.M01 / det, i10 = -m.M10 / det, i11 = m.M00 / det;
        float itx = -((i00 * m.Tx) + (i01 * m.Ty)), ity = -((i10 * m.Tx) + (i11 * m.Ty));
        float bx = sprite.Bounds.Origin.X.Value, by = sprite.Bounds.Origin.Y.Value;
        int tx = sprite.Tile.Bounds.Origin.X.Value, ty = sprite.Tile.Bounds.Origin.Y.Value;
        int tw = sprite.Tile.Bounds.Size.Width.Value, th = sprite.Tile.Bounds.Size.Height.Value;
        float sx = tw / bw, sy = th / bh;
        int stride = texture.Size;
        ColorF color = ColorF.From(sprite.Color);
        byte[] lut = CoverageCorrection(color);
        int width = x1 - x0;
        byte[] rented = System.Buffers.ArrayPool<byte>.Shared.Rent(width);
        Span<byte> coverage = rented.AsSpan(0, width);
        try
        {
            for (int y = y0; y < y1; y++)
            {
                float py = y + 0.5f;
                bool any = false;
                for (int x = x0; x < x1; x++)
                {
                    float px = x + 0.5f;
                    float u = (i00 * px) + (i01 * py) + itx - bx;
                    float v = (i10 * px) + (i11 * py) + ity - by;
                    if (u < 0 || v < 0 || u >= bw || v >= bh)
                    {
                        coverage[x - x0] = 0;
                        continue;
                    }
                    // Texel space, sampled at texel centers and clamped to the tile (no atlas bleeding).
                    float fu = Math.Clamp((u * sx) - 0.5f, 0, tw - 1);
                    float fv = Math.Clamp((v * sy) - 0.5f, 0, th - 1);
                    int u0 = (int)fu, v0 = (int)fv;
                    int u1 = Math.Min(u0 + 1, tw - 1), v1 = Math.Min(v0 + 1, th - 1);
                    float au = fu - u0, av = fv - v0;
                    int r0 = ((ty + v0) * stride) + tx, r1 = ((ty + v1) * stride) + tx;
                    float top = alpha[r0 + u0] + ((alpha[r0 + u1] - alpha[r0 + u0]) * au);
                    float bottom = alpha[r1 + u0] + ((alpha[r1 + u1] - alpha[r1 + u0]) * au);
                    float sample = lut[(int)Math.Clamp(MathF.Round(top + ((bottom - top) * av)), 0, 255)] * MaskCoverage(sprite.ContentMask, x, y);
                    coverage[x - x0] = (byte)Math.Clamp((int)MathF.Round(sample), 0, 255);
                    any = true;
                }
                if (any)
                {
                    Blend.OverRowWithCoverage(target.Row(y).Slice(x0, width), coverage, color);
                }
            }
        }
        finally
        {
            System.Buffers.ArrayPool<byte>.Shared.Return(rented);
        }
    }

    /// <summary>
    /// Draws a mask whose tile size differs from its bounds (SVGs rasterize at 2× and scale
    /// down), box-filtering the texels each destination pixel covers.
    /// </summary>
    private static void DrawScaledMonochrome(in MonochromeSprite sprite, AtlasTexture texture, byte[] alpha, ColorF color, Framebuffer target, int x0, int y0, int x1, int y1)
    {
        float bx = sprite.Bounds.Origin.X.Value, by = sprite.Bounds.Origin.Y.Value;
        float bw = sprite.Bounds.Size.Width.Value, bh = sprite.Bounds.Size.Height.Value;
        if (bw <= 0 || bh <= 0)
        {
            return;
        }
        int tx = sprite.Tile.Bounds.Origin.X.Value, ty = sprite.Tile.Bounds.Origin.Y.Value;
        int tw = sprite.Tile.Bounds.Size.Width.Value, th = sprite.Tile.Bounds.Size.Height.Value;
        float sx = tw / bw, sy = th / bh;
        int width = x1 - x0;
        byte[] lut = CoverageCorrection(color);
        byte[] rented = System.Buffers.ArrayPool<byte>.Shared.Rent(width);
        Span<byte> coverage = rented.AsSpan(0, width);
        try
        {
            for (int y = y0; y < y1; y++)
            {
                int v0 = Math.Clamp((int)MathF.Floor((y - by) * sy), 0, th - 1);
                int v1 = Math.Clamp((int)MathF.Ceiling((y + 1 - by) * sy), v0 + 1, th);
                for (int x = x0; x < x1; x++)
                {
                    int u0 = Math.Clamp((int)MathF.Floor((x - bx) * sx), 0, tw - 1);
                    int u1 = Math.Clamp((int)MathF.Ceiling((x + 1 - bx) * sx), u0 + 1, tw);
                    int sum = 0;
                    for (int v = v0; v < v1; v++)
                    {
                        int row = ((ty + v) * texture.Size) + tx;
                        for (int u = u0; u < u1; u++)
                        {
                            sum += alpha[row + u];
                        }
                    }
                    coverage[x - x0] = lut[sum / ((v1 - v0) * (u1 - u0))];
                }
                Blend.OverRowWithCoverage(target.Row(y).Slice(x0, width), coverage, color);
            }
        }
        finally
        {
            System.Buffers.ArrayPool<byte>.Shared.Return(rented);
        }
    }

    /// <summary>
    /// Whether the panel's subpixels are blue-green-red (Rust's <c>set_subpixel_layout</c>): subpixel sprites then
    /// apply their red coverage to blue and the other way round.
    /// </summary>
    public bool SubpixelLayoutIsBgr { get; set; }

    [ThreadStatic] private static byte[]? t_subpixelCorrection;
    [ThreadStatic] private static ColorF t_subpixelCorrectionColor;

    /// <summary>
    /// Draws subpixel (LCD) text as GPUI's <c>fs_subpixel_sprite</c> with dual-source blending does: each color
    /// channel has its own coverage (B, G, R in the tile), corrected per channel, and
    /// <c>dst.c = color.c × a.c + dst.c × (1 − a.c)</c> with <c>a.c = color.a × coverage.c</c>; the destination's
    /// alpha is not written. Glyph sprites are drawn 1:1 (untransformed, tile-sized), as GPUI paints them.
    /// </summary>
    private void DrawSubpixel(in SubpixelSprite sprite, Framebuffer target, RowSpan rows)
    {
        AtlasTexture texture = Atlas.Texture(sprite.Tile.TextureId);
        if (texture.Bgra is not { } texels)
        {
            return;
        }
        if (!PixelRect(sprite.Bounds, sprite.ContentMask, target, rows, out int x0, out int y0, out int x1, out int y1))
        {
            return;
        }
        ColorF color = ColorF.From(sprite.Color);
        int ox = (int)MathF.Floor(sprite.Bounds.Origin.X.Value);
        int oy = (int)MathF.Floor(sprite.Bounds.Origin.Y.Value);
        int tx = sprite.Tile.Bounds.Origin.X.Value;
        int ty = sprite.Tile.Bounds.Origin.Y.Value;
        x1 = Math.Min(x1, ox + sprite.Tile.Bounds.Size.Width.Value);
        y1 = Math.Min(y1, oy + sprite.Tile.Bounds.Size.Height.Value);
        x0 = Math.Max(x0, ox);
        y0 = Math.Max(y0, oy);
        if (x1 <= x0 || y1 <= y0)
        {
            return;
        }
        if (t_subpixelCorrection is not { } lut || t_subpixelCorrectionColor != color)
        {
            lut = t_subpixelCorrection ??= new byte[3 * 256];
            Shaders.SubpixelCoverageCorrection(lut, Math.Clamp(color.R, 0f, 1f), Math.Clamp(color.G, 0f, 1f), Math.Clamp(color.B, 0f, 1f));
            t_subpixelCorrectionColor = color;
        }
        float alpha = Math.Clamp(color.A, 0f, 1f);
        float cr = Math.Clamp(color.R, 0f, 1f) * 255f, cg = Math.Clamp(color.G, 0f, 1f) * 255f, cb = Math.Clamp(color.B, 0f, 1f) * 255f;
        int redShift = SubpixelLayoutIsBgr ? 0 : 16, blueShift = SubpixelLayoutIsBgr ? 16 : 0;
        for (int y = y0; y < y1; y++)
        {
            Span<uint> row = target.Row(y);
            int source = ((ty + y - oy) * texture.Size) + tx - ox;
            for (int x = x0; x < x1; x++)
            {
                uint texel = texels[source + x];
                if ((texel & 0x00FFFFFF) == 0)
                {
                    continue;
                }
                float ar = alpha * lut[(int)((texel >> redShift) & 0xFF)] / 255f;
                float ag = alpha * lut[256 + (int)((texel >> 8) & 0xFF)] / 255f;
                float ab = alpha * lut[512 + (int)((texel >> blueShift) & 0xFF)] / 255f;
                uint dst = row[x];
                uint r = (uint)((cr * ar) + (((dst >> 16) & 0xFF) * (1f - ar)) + 0.5f);
                uint g = (uint)((cg * ag) + (((dst >> 8) & 0xFF) * (1f - ag)) + 0.5f);
                uint b = (uint)((cb * ab) + ((dst & 0xFF) * (1f - ab)) + 0.5f);
                row[x] = (dst & 0xFF000000) | (Math.Min(r, 255u) << 16) | (Math.Min(g, 255u) << 8) | Math.Min(b, 255u);
            }
        }
    }

    private void DrawPolychrome(in PolychromeSprite sprite, Framebuffer target, RowSpan rows)
    {
        AtlasTexture texture = Atlas.Texture(sprite.Tile.TextureId);
        if (texture.Bgra is not { } pixels)
        {
            return;
        }
        if (!sprite.Tiling.IsNone)
        {
            DrawTiledPolychrome(sprite, texture, pixels, target, rows);
            return;
        }
        if (!sprite.Transform.IsIdentity)
        {
            DrawTransformedPolychrome(sprite, texture, pixels, target, rows);
            return;
        }
        if (!PixelRect(sprite.Bounds, sprite.ContentMask, target, rows, out int x0, out int y0, out int x1, out int y1))
        {
            return;
        }
        float bw = sprite.Bounds.Size.Width.Value;
        float bh = sprite.Bounds.Size.Height.Value;
        int tw = sprite.Tile.Bounds.Size.Width.Value;
        int th = sprite.Tile.Bounds.Size.Height.Value;
        bool rounded = sprite.CornerRadii != default;
        int tx = sprite.Tile.Bounds.Origin.X.Value, ty = sprite.Tile.Bounds.Origin.Y.Value;
        int stride = texture.Size;
        float bx = sprite.Bounds.Origin.X.Value, by = sprite.Bounds.Origin.Y.Value;
        float sx = tw / bw, sy = th / bh;
        for (int y = y0; y < y1; y++)
        {
            Span<uint> row = target.Row(y);
            // Bilinear sampling at the pixel center, clamped to the tile's outermost texel centers, like
            // the original's linear atlas sampler (`fs_poly_sprite`). No mipmaps: minified images alias.
            float fv = Math.Clamp(((y + 0.5f - by) * sy) - 0.5f, 0, th - 1);
            int v0 = (int)fv;
            int v1 = Math.Min(v0 + 1, th - 1);
            float av = fv - v0;
            int r0 = ((ty + v0) * stride) + tx, r1 = ((ty + v1) * stride) + tx;
            for (int x = x0; x < x1; x++)
            {
                float fu = Math.Clamp(((x + 0.5f - bx) * sx) - 0.5f, 0, tw - 1);
                int u0 = (int)fu;
                int u1 = Math.Min(u0 + 1, tw - 1);
                float au = fu - u0;
                uint src = Bilinear(pixels[r0 + u0], pixels[r0 + u1], pixels[r1 + u0], pixels[r1 + u1], au, av);
                float factor = sprite.Opacity * MaskCoverage(sprite.ContentMask, x, y);
                if (rounded)
                {
                    factor *= Shaders.Saturate(0.5f - Shaders.QuadSdf(new Vector2(x + 0.5f, y + 0.5f), sprite.Bounds, sprite.CornerRadii));
                }
                if (sprite.Grayscale)
                {
                    uint a = src >> 24;
                    uint l = (((src >> 16) & 0xFF) * 54 + ((src >> 8) & 0xFF) * 183 + (src & 0xFF) * 19) >> 8;
                    src = (a << 24) | (l << 16) | (l << 8) | l;
                }
                if (factor < 1f)
                {
                    src = Scale(src, factor);
                }
                row[x] = Blend.Over(src, row[x]);
            }
        }
    }

    /// <summary>Port-only: an image inside a rotated element, sampled in its own space, its edges antialiased.</summary>
    private static void DrawTransformedPolychrome(in PolychromeSprite sprite, AtlasTexture texture, uint[] pixels, Framebuffer target, RowSpan rows)
    {
        if (!PixelRect(sprite.Transform.TransformBounds(sprite.Bounds), sprite.ContentMask, target, rows, out int x0, out int y0, out int x1, out int y1))
        {
            return;
        }
        var inverse = new InverseRigid(sprite.Transform);
        float bw = sprite.Bounds.Size.Width.Value, bh = sprite.Bounds.Size.Height.Value;
        int tw = sprite.Tile.Bounds.Size.Width.Value, th = sprite.Tile.Bounds.Size.Height.Value;
        int tx = sprite.Tile.Bounds.Origin.X.Value, ty = sprite.Tile.Bounds.Origin.Y.Value;
        int stride = texture.Size;
        float bx = sprite.Bounds.Origin.X.Value, by = sprite.Bounds.Origin.Y.Value;
        float sx = tw / bw, sy = th / bh;
        for (int y = y0; y < y1; y++)
        {
            Span<uint> row = target.Row(y);
            for (int x = x0; x < x1; x++)
            {
                Vector2 local = inverse.Map(x + 0.5f, y + 0.5f);
                float edge = Shaders.Saturate(0.5f - Shaders.QuadSdf(local, sprite.Bounds, sprite.CornerRadii));
                if (edge <= 0f)
                {
                    continue;
                }
                float fu = Math.Clamp(((local.X - bx) * sx) - 0.5f, 0, tw - 1);
                float fv = Math.Clamp(((local.Y - by) * sy) - 0.5f, 0, th - 1);
                int u0 = (int)fu, v0 = (int)fv;
                int u1 = Math.Min(u0 + 1, tw - 1), v1 = Math.Min(v0 + 1, th - 1);
                int r0 = ((ty + v0) * stride) + tx, r1 = ((ty + v1) * stride) + tx;
                uint src = Bilinear(pixels[r0 + u0], pixels[r0 + u1], pixels[r1 + u0], pixels[r1 + u1], fu - u0, fv - v0);
                if (sprite.Grayscale)
                {
                    uint a = src >> 24;
                    uint l = (((src >> 16) & 0xFF) * 54 + ((src >> 8) & 0xFF) * 183 + (src & 0xFF) * 19) >> 8;
                    src = (a << 24) | (l << 16) | (l << 8) | l;
                }
                float factor = sprite.Opacity * MaskCoverage(sprite.ContentMask, x, y) * edge;
                if (factor < 1f)
                {
                    src = Scale(src, factor);
                }
                row[x] = Blend.Over(src, row[x]);
            }
        }
    }

    /// <summary>
    /// Port-only: an image repeated over the sprite's bounds (CSS background tiling, <see cref="SpriteTiling"/>), each copy
    /// sampled bilinearly within its own texels, rotated like <see cref="DrawTransformedPolychrome"/> when transformed.
    /// </summary>
    private static void DrawTiledPolychrome(in PolychromeSprite sprite, AtlasTexture texture, uint[] pixels, Framebuffer target, RowSpan rows)
    {
        bool transformed = !sprite.Transform.IsIdentity;
        if (!PixelRect(transformed ? sprite.Transform.TransformBounds(sprite.Bounds) : sprite.Bounds, sprite.ContentMask, target, rows, out int x0, out int y0, out int x1, out int y1))
        {
            return;
        }
        var inverse = new InverseRigid(sprite.Transform);
        SpriteTiling tiling = sprite.Tiling;
        bool repeatX = (tiling.Flags & SpriteTilingFlags.RepeatX) != 0, repeatY = (tiling.Flags & SpriteTilingFlags.RepeatY) != 0;
        int tw = sprite.Tile.Bounds.Size.Width.Value, th = sprite.Tile.Bounds.Size.Height.Value;
        int tx = sprite.Tile.Bounds.Origin.X.Value, ty = sprite.Tile.Bounds.Origin.Y.Value;
        int stride = texture.Size;
        float sx = tw / tiling.TileWidth, sy = th / tiling.TileHeight;
        bool rounded = sprite.CornerRadii != default || transformed;
        for (int y = y0; y < y1; y++)
        {
            Span<uint> row = target.Row(y);
            for (int x = x0; x < x1; x++)
            {
                Vector2 local = transformed ? inverse.Map(x + 0.5f, y + 0.5f) : new Vector2(x + 0.5f, y + 0.5f);
                float cover = SpriteTiling.Cover(local.X, tiling.OriginX, tiling.TileWidth, tiling.StepX, repeatX, out float lx)
                    * SpriteTiling.Cover(local.Y, tiling.OriginY, tiling.TileHeight, tiling.StepY, repeatY, out float ly);
                if (cover <= 0f)
                {
                    continue;
                }
                float factor = sprite.Opacity * MaskCoverage(sprite.ContentMask, x, y) * cover;
                if (rounded)
                {
                    factor *= Shaders.Saturate(0.5f - Shaders.QuadSdf(local, sprite.Bounds, sprite.CornerRadii));
                }
                if (factor <= 0f)
                {
                    continue;
                }
                // Along a repeated axis the filter wraps into the neighbouring copy (CSS images repeat as a shader does).
                (int u0, int u1, float au) = TileTexels((lx * sx) - 0.5f, tw, repeatX && tiling.StepX == tiling.TileWidth);
                (int v0, int v1, float av) = TileTexels((ly * sy) - 0.5f, th, repeatY && tiling.StepY == tiling.TileHeight);
                int r0 = ((ty + v0) * stride) + tx, r1 = ((ty + v1) * stride) + tx;
                uint src = Bilinear(pixels[r0 + u0], pixels[r0 + u1], pixels[r1 + u0], pixels[r1 + u1], au, av);
                if (sprite.Grayscale)
                {
                    uint a = src >> 24;
                    uint l = (((src >> 16) & 0xFF) * 54 + ((src >> 8) & 0xFF) * 183 + (src & 0xFF) * 19) >> 8;
                    src = (a << 24) | (l << 16) | (l << 8) | l;
                }
                if (factor < 1f)
                {
                    src = Scale(src, factor);
                }
                row[x] = Blend.Over(src, row[x]);
            }
        }
    }

    /// <summary>
    /// The two texels a bilinear sample at texel coordinate <paramref name="f"/> blends and the weight of the second:
    /// clamped to the outermost texel centers, or wrapping around the tile when <paramref name="wrap"/>.
    /// </summary>
    private static (int T0, int T1, float Weight) TileTexels(float f, int size, bool wrap)
    {
        if (!wrap)
        {
            float c = Math.Clamp(f, 0, size - 1);
            int t = (int)c;
            return (t, Math.Min(t + 1, size - 1), c - t);
        }
        float floor = MathF.Floor(f);
        int t0 = (int)floor;
        float weight = f - floor;
        t0 = t0 < 0 ? t0 + size : t0 >= size ? t0 - size : t0;
        int t1 = t0 + 1 >= size ? 0 : t0 + 1;
        return (t0, t1, weight);
    }

    /// <summary>Interpolates four premultiplied BGRA texels, rounding each channel to the nearest level.</summary>
    private static uint Bilinear(uint c00, uint c10, uint c01, uint c11, float au, float av)
    {
        if (au == 0 && av == 0)
        {
            return c00;
        }
        uint result = 0;
        for (int shift = 0; shift < 32; shift += 8)
        {
            float a = (c00 >> shift) & 0xFF, b = (c10 >> shift) & 0xFF, c = (c01 >> shift) & 0xFF, d = (c11 >> shift) & 0xFF;
            float top = a + ((b - a) * au);
            float bottom = c + ((d - c) * au);
            uint value = (uint)Math.Clamp((int)MathF.Round(top + ((bottom - top) * av)), 0, 255);
            result |= value << shift;
        }
        return result;
    }

    private static uint Scale(uint premultiplied, float factor)
    {
        uint f = (uint)(Math.Clamp(factor, 0f, 1f) * 256f);
        uint rb = ((premultiplied & 0x00FF00FF) * f >> 8) & 0x00FF00FF;
        uint ag = (((premultiplied >> 8) & 0x00FF00FF) * f) & 0xFF00FF00;
        return rb | ag;
    }

    /// <summary>
    /// Fills a path with signed-area accumulation (as font rasterizers do): each edge adds its
    /// exact area coverage to a float buffer; a prefix sum per row gives winding coverage. Only
    /// the band's rows are accumulated, with each edge evaluated at absolute rows, so a row's
    /// coverage is the same whichever band draws it.
    /// </summary>
    private void DrawPath(Scene scene, in PaintedPath path, DrawItem item, Framebuffer target, RowSpan rows, BandScratch scratch)
    {
        if (!PixelRect(path.Bounds, path.ContentMask, target, rows, out int x0, out int y0, out int x1, out int y1))
        {
            return;
        }
        int width = x1 - x0 + 2;
        int height = y1 - y0;
        PooledList<float> accumulation = scratch.Accumulation;
        accumulation.Clear();
        accumulation.EnsureCapacity(width * height);
        for (int i = 0; i < width * height; i++)
        {
            accumulation.Add(0f);
        }
        Span<float> acc = accumulation.AsSpan();
        var origin = new Vector2(x0, 0);
        if (item.EdgeBands >= 0)
        {
            (int start, int count) = _edgeBands[item.EdgeBands + rows.Band - (item.Y0 / _bandHeight)];
            foreach (Vector4 edge in _binnedEdges.AsReadOnlySpan().Slice(start, count))
            {
                AccumulateLine(acc, width, y0, y1, new Vector2(edge.X, edge.Y) - origin, new Vector2(edge.Z, edge.W) - origin);
            }
        }
        else
        {
            ReadOnlySpan<Vector2> vertices = scene.PathVertices.AsReadOnlySpan().Slice(path.VertexStart, path.VertexCount);
            ReadOnlySpan<int> contours = scene.PathContourEnds.AsReadOnlySpan().Slice(path.ContourStart, path.ContourCount);
            int start = 0;
            foreach (int end in contours)
            {
                for (int i = start; i < end; i++)
                {
                    AccumulateLine(acc, width, y0, y1, vertices[i] - origin, vertices[i + 1 < end ? i + 1 : start] - origin);
                }
                start = end;
            }
        }

        PooledList<byte> coverageList = scratch.Coverage;
        coverageList.Clear();
        coverageList.EnsureCapacity(width);
        for (int i = 0; i < width; i++)
        {
            coverageList.Add(0);
        }
        Span<byte> coverage = coverageList.AsSpan();
        Shaders.PreparedBackground prepared = Shaders.Prepare(path.Color, path.Bounds);
        bool solid = path.Color.Tag == BackgroundTag.Solid;
        ColorF solidColor = prepared.Color0;
        bool evenOdd = path.FillRule == FillRule.EvenOdd;
        Bounds<ScaledPixels> clip = path.ContentMask.Bounds;
        bool clipCoversColumns = clip.Left.Value <= x0 && clip.Right.Value >= x1;
        for (int y = 0; y < height; y++)
        {
            Blend.AccumulationToCoverage(acc.Slice(y * width, width), coverage, evenOdd);
            Span<uint> row = target.Row(y0 + y);
            if (solid && clipCoversColumns && clip.Top.Value <= y0 + y && clip.Bottom.Value >= y0 + y + 1)
            {
                // The mask covers the whole row (coverage factor exactly 1): blend it with SIMD.
                Blend.OverRowWithCoverage(row.Slice(x0, x1 - x0), coverage[..(x1 - x0)], solidColor);
                continue;
            }
            for (int x = 0; x < x1 - x0; x++)
            {
                byte c = coverage[x];
                if (c == 0)
                {
                    continue;
                }
                int px = x0 + x;
                ColorF color = solid ? solidColor : Shaders.BackgroundColor(prepared, path.Color, path.Bounds, new Vector2(px + 0.5f, y0 + y + 0.5f));
                float alpha = c / 255f * MaskCoverage(path.ContentMask, px, y0 + y);
                row[px] = Blend.Over(color.ToPremultiplied(alpha), row[px]);
            }
        }
        Shaders.Release(prepared);
    }

    /// <summary>
    /// Adds a line's signed area coverage (font-rs algorithm) to rows [<paramref name="rowStart"/>,
    /// <paramref name="rowEnd"/>) of <paramref name="acc"/>. Points have x relative to the buffer's
    /// left and absolute y; x at each row is evaluated from p0 directly (not stepped from the row
    /// above), so a row's contribution does not depend on where the buffer starts.
    /// </summary>
    internal static void AccumulateLine(Span<float> acc, int width, int rowStart, int rowEnd, Vector2 p0, Vector2 p1)
    {
        if (p0.Y == p1.Y)
        {
            return;
        }
        float dir = p0.Y < p1.Y ? 1f : -1f;
        if (dir < 0)
        {
            (p0, p1) = (p1, p0);
        }
        float dxdy = (p1.X - p0.X) / (p1.Y - p0.Y);
        // Clamp in float before converting so far-offscreen points don't overflow int.
        int yStart = (int)MathF.Max(rowStart, MathF.Floor(p0.Y));
        int yEnd = (int)MathF.Min(rowEnd, MathF.Ceiling(p1.Y));
        for (int y = yStart; y < yEnd; y++)
        {
            int linestart = (y - rowStart) * width;
            float top = MathF.Max(y, p0.Y);
            float bottom = MathF.Min(y + 1f, p1.Y);
            float dy = bottom - top;
            float x = p0.X + ((top - p0.Y) * dxdy);
            float xnext = p0.X + ((bottom - p0.Y) * dxdy);
            float d = dy * dir;
            (float xa, float xb) = x < xnext ? (x, xnext) : (xnext, x);
            xa = Math.Clamp(xa, 0, width - 1);
            xb = Math.Clamp(xb, 0, width - 1);
            float x0floor = MathF.Floor(xa);
            int x0i = (int)x0floor;
            float x1ceil = MathF.Ceiling(xb);
            int x1i = (int)x1ceil;
            if (x1i <= x0i + 1)
            {
                float xmf = (0.5f * (x + xnext)) - x0floor;
                int i = linestart + x0i;
                acc[i] += d - (d * xmf);
                if (x0i + 1 < width)
                {
                    acc[i + 1] += d * xmf;
                }
            }
            else
            {
                float s = 1f / (xb - xa);
                float x0f = xa - x0floor;
                float a0 = 0.5f * s * (1f - x0f) * (1f - x0f);
                float x1f = xb - x1ceil + 1f;
                float am = 0.5f * s * x1f * x1f;
                int i = linestart + x0i;
                acc[i] += d * a0;
                if (x1i == x0i + 2)
                {
                    acc[i + 1] += d * (1f - a0 - am);
                }
                else
                {
                    float a1 = s * (1.5f - x0f);
                    acc[i + 1] += d * (a1 - a0);
                    for (int xi = x0i + 2; xi < x1i - 1; xi++)
                    {
                        acc[linestart + xi] += d * s;
                    }
                    float a2 = a1 + ((x1i - x0i - 3) * s);
                    acc[linestart + x1i - 1] += d * (1f - a2 - am);
                }
                if (x1i < width)
                {
                    acc[linestart + x1i] += d * am;
                }
            }
        }
    }
}
