using System.Numerics;
using Gpui.Renderer.Vulkan;
using Gpui.Util.Pooling;

namespace Gpui.Renderer.D3D11;

/// <summary>The shader program (and instance buffer) a batch draws with.</summary>
internal enum DrawPipeline : byte
{
    Shadow,
    Quad,
    Path,
    Underline,
    MonochromeSprite,
    SubpixelSprite,
    PolychromeSprite,
}

/// <summary>What a batch samples at <c>t0</c>.</summary>
internal enum DrawSource : byte
{
    None,
    /// <summary>The batch's atlas texture (skipped when it was evicted).</summary>
    Atlas,
    /// <summary>Port-only: the effect results image (effect layer composites).</summary>
    EffectResults,
    /// <summary>Port-only: a backdrop filter runs first (<see cref="BatchDraw.BackdropIndex"/>), then its result is composited.</summary>
    Backdrop,
}

/// <summary>
/// One draw of a scene's batch: <see cref="Count"/> instances from <see cref="First"/> (an index into the frame's
/// instance buffer of <see cref="Pipeline"/>). Occludable draws test GREATER against the opaque pass's depth;
/// non-quad batches draw at <see cref="Depth"/> (quads take theirs from their index).
/// </summary>
internal readonly record struct BatchDraw(
    DrawPipeline Pipeline, DrawSource Source, AtlasTextureId TextureId, bool Occludable, int First, int Count, float Depth, int BackdropIndex = -1);

/// <summary>Where an effect layer's or backdrop's filtered pixels are: the viewport rectangle and its copy in the results image.</summary>
internal readonly record struct EffectSlot(int X, int Y, int Width, int Height, int ResultX, int ResultY, int ParamOffset)
{
    public bool IsEmpty => Width <= 0 || Height <= 0;
}

/// <summary>The offscreen images of the port-only effect passes.</summary>
internal enum EffectImage : byte
{
    Scratch0,
    Scratch1,
    Scratch2,
    /// <summary>Where effect layers (and masks) are drawn.</summary>
    Content,
    /// <summary>Where every slot's final pixels are stored for compositing.</summary>
    Results,
}

/// <summary>The fragment program of a filter pass.</summary>
internal enum FilterKind : byte
{
    Blur,
    Matrix,
    Shadow,
    Over,
    Copy,
    Mask,
}

/// <summary>
/// One filter pass writing <see cref="EffectSlot"/>'s rectangle of <see cref="Destination"/> (the slot's place when that
/// is <see cref="EffectImage.Results"/>), reading <see cref="Source"/> at the destination pixel's viewport position
/// offset so the slot's origin reads (<see cref="SourceX"/>, <see cref="SourceY"/>); <see cref="Second"/> is the other
/// image of over and mask passes.
/// </summary>
internal readonly record struct FilterPass(FilterKind Kind, EffectImage Destination, EffectImage Source, EffectImage Second, int SourceX, int SourceY, UInt4 Param, Vector4 Color);

/// <summary>Where each scene's instances start in the frame's buffers (scene 0 is the root, then effect layers, then masks).</summary>
internal struct SceneOffsets
{
    public int Quad, Shadow, Underline, Mono, Subpixel, Poly, Effect, Backdrop, Path;
}

/// <summary>
/// Everything a frame draws, computed on the CPU without a device: the instance buffers (in the shaders' layouts,
/// converted by the Vulkan renderer's <see cref="GpuConvert"/>), path edges binned into row bands, gradient stop
/// tables, the opaque pass, and each scene's batches in paint order with their pipeline, source, depth and
/// occlusion. Port of the batching half of the Vulkan renderer's <c>SceneRenderer</c> (<c>Upload</c>,
/// <c>RecordBatches</c>, <c>PlanEffects</c>); <see cref="D3D11SceneRenderer"/> executes it. Buffers are reused frame
/// to frame.
/// </summary>
internal sealed class FramePlan
{
    private readonly PathBinning _binning = new();
    private readonly List<Scene> _scenes = [];
    private SceneOffsets[] _offsets = new SceneOffsets[1];
    private readonly PooledList<int> _drawStarts = new();

    public PooledList<GpuQuad> Quads { get; } = new();
    public PooledList<GpuShadow> Shadows { get; } = new();
    public PooledList<GpuUnderline> Underlines { get; } = new();
    /// <summary>Monochrome sprites, then each scene's subpixel sprites (they share the layout and shaders' vertex stage).</summary>
    public PooledList<GpuMonoSprite> MonoSprites { get; } = new();
    /// <summary>Polychrome sprites, then effect and backdrop composites (as image sprites over the results image).</summary>
    public PooledList<GpuPolySprite> PolySprites { get; } = new();
    public PooledList<GpuPath> Paths { get; } = new();
    public PooledList<UInt4> PathBandRanges { get; } = new();
    /// <summary>Path edges (x0, y0, x1, y1), band after band.</summary>
    public PooledList<Vector4> PathEdges => _binning.Edges;
    public PooledList<GpuPathBand> PathBands => _binning.Bands;
    /// <summary>Port-only gradient stop tables and sprite fill records.</summary>
    public PooledList<Vector4> GradientStops { get; } = new();
    /// <summary>Port-only Gaussian weights and color matrices of the frame's filters.</summary>
    public PooledList<float> FilterParams { get; } = new();
    /// <summary>Every scene's draws, scene after scene (see <see cref="Draws"/>).</summary>
    public PooledList<BatchDraw> AllDraws { get; } = new();

    public PooledList<EffectSlot> LayerSlots { get; } = new();
    /// <summary>Backdrop slots of every scene, scene s's from <see cref="BackdropStarts"/>[s].</summary>
    public PooledList<EffectSlot> BackdropSlots { get; } = new();
    public PooledList<int> BackdropStarts { get; } = new();
    /// <summary>Scene index of layer i's mask, -1 without one.</summary>
    public PooledList<int> MaskScenes { get; } = new();

    public IReadOnlyList<Scene> Scenes => _scenes;

    public ReadOnlySpan<SceneOffsets> Offsets => _offsets.AsSpan(0, _scenes.Count);

    public uint Width { get; private set; }

    public uint Height { get; private set; }

    /// <summary>Quads of every scene (they share the buffer and the depth range).</summary>
    public int TotalQuads { get; private set; }

    /// <summary>Opaque rectangles in the root scene; the opaque pass is skipped without any (or when the frame has effects).</summary>
    public int OpaqueQuads { get; private set; }

    /// <summary>The index of the last opaque rectangle, -1 without any.</summary>
    public int LastOpaqueQuad { get; private set; } = -1;

    /// <summary>Port-only effect layers or backdrop filters are drawn this frame.</summary>
    public bool HasEffects { get; private set; }

    /// <summary>Rows the results image needs.</summary>
    public int ResultHeight { get; private set; }

    /// <summary>Quad <c>i</c>'s depth is <c>(i + 1) * DepthScale</c>.</summary>
    public float DepthScale => DepthScaleFor(TotalQuads);

    /// <summary>Rust's <c>quad_depth_scale</c>: a power of two, so every depth is exact and the same in every shader that computes it.</summary>
    internal static float DepthScaleFor(int quadCount) => 1f / BitOperations.RoundUpToPowerOf2((uint)Math.Min(quadCount, (1 << 24) - 1) + 1);

    /// <summary>Scene <paramref name="sceneIndex"/>'s draws in paint order.</summary>
    public ReadOnlySpan<BatchDraw> Draws(int sceneIndex) =>
        AllDraws.AsReadOnlySpan()[_drawStarts[sceneIndex]..(sceneIndex + 1 < _drawStarts.Count ? _drawStarts[sceneIndex + 1] : AllDraws.Count)];

    /// <summary>
    /// Whether the opaque pass draws <paramref name="quad"/> (opaque_quad_vertex's <c>is_opaque_rectangle</c>, and a
    /// non-empty fully covered pixel rectangle).
    /// </summary>
    internal static bool IsOpaqueRectangle(in GpuQuad quad, uint width, uint height)
    {
        if (quad.Flags.X != 0 || quad.Extra.W != 0 || quad.Color0.W < 1 || quad.CornerRadii != Vector4.Zero || quad.BorderWidths != Vector4.Zero)
        {
            return false;
        }
        float x0 = MathF.Max(MathF.Max(MathF.Ceiling(quad.Bounds.X), MathF.Ceiling(quad.Clip.X)), 0);
        float y0 = MathF.Max(MathF.Max(MathF.Ceiling(quad.Bounds.Y), MathF.Ceiling(quad.Clip.Y)), 0);
        float x1 = MathF.Min(MathF.Min(MathF.Floor(quad.Bounds.X + quad.Bounds.Z), MathF.Floor(quad.Clip.X + quad.Clip.Z)), width);
        float y1 = MathF.Min(MathF.Min(MathF.Floor(quad.Bounds.Y + quad.Bounds.W), MathF.Floor(quad.Clip.Y + quad.Clip.W)), height);
        return x1 > x0 && y1 > y0;
    }

    /// <summary>Plans <paramref name="root"/> for a <paramref name="width"/> × <paramref name="height"/> target.</summary>
    public void Build(Scene root, uint width, uint height)
    {
        Width = width;
        Height = height;
        PlanEffects(root, width, height);
        CollectScenes(root);
        BuildInstances(width, height);
        BuildDraws();
    }

    private void CollectScenes(Scene root)
    {
        _scenes.Clear();
        _scenes.Add(root);
        // Indexed: enumerating the IReadOnlyList would box its enumerator every frame.
        for (int layerIndex = 0; layerIndex < root.EffectLayers.Count; layerIndex++)
        {
            _scenes.Add(root.EffectLayers[layerIndex].Content);
        }
        // Port-only masks follow the contents.
        MaskScenes.Clear();
        for (int layerIndex = 0; layerIndex < root.EffectLayers.Count; layerIndex++)
        {
            EffectLayer layer = root.EffectLayers[layerIndex];
            MaskScenes.Add(layer.HasMask ? _scenes.Count : -1);
            if (layer.HasMask)
            {
                _scenes.Add(layer.Mask!);
            }
        }
        if (_offsets.Length < _scenes.Count)
        {
            _offsets = new SceneOffsets[Math.Max(_scenes.Count, _offsets.Length * 2)];
        }
        int quads = 0, shadows = 0, underlines = 0, mono = 0, poly = 0, paths = 0;
        for (int s = 0; s < _scenes.Count; s++)
        {
            Scene scene = _scenes[s];
            ref SceneOffsets o = ref _offsets[s];
            o.Quad = quads;
            o.Shadow = shadows;
            o.Underline = underlines;
            o.Mono = mono;
            o.Subpixel = mono + scene.MonochromeSprites.Count;
            o.Poly = poly;
            o.Effect = poly + scene.PolychromeSprites.Count;
            o.Backdrop = o.Effect + scene.Effects.Count;
            o.Path = paths;
            quads += scene.Quads.Count;
            shadows += scene.Shadows.Count;
            underlines += scene.Underlines.Count;
            mono += scene.MonochromeSprites.Count + scene.SubpixelSprites.Count;
            poly += scene.PolychromeSprites.Count + scene.Effects.Count + scene.Backdrops.Count;
            paths += scene.Paths.Count;
        }
        TotalQuads = quads;
    }

    private void BuildInstances(uint width, uint height)
    {
        Quads.Clear();
        Shadows.Clear();
        Underlines.Clear();
        MonoSprites.Clear();
        PolySprites.Clear();
        Paths.Clear();
        PathBandRanges.Clear();
        GradientStops.Clear();
        _binning.Clear();
        // Paths: edges (x0, y0, x1, y1) binned into row bands, closing every contour.
        foreach (Scene scene in _scenes)
        {
            ReadOnlySpan<Vector2> allVertices = scene.PathVertices.AsReadOnlySpan();
            ReadOnlySpan<int> allContours = scene.PathContourEnds.AsReadOnlySpan();
            foreach (ref readonly PaintedPath path in scene.Paths.AsReadOnlySpan())
            {
                (int row0, int rowCount) = PathBinning.Rows(path.Bounds, path.ContentMask, height);
                (int firstBand, int bandCount, int bandHeight) = _binning.Bin(allVertices.Slice(path.VertexStart, path.VertexCount),
                    allContours.Slice(path.ContourStart, path.ContourCount), row0, rowCount);
                PathBandRanges.Add(new((uint)firstBand, (uint)bandCount, (uint)row0, (uint)bandHeight));
            }
        }
        int opaque = 0, lastOpaque = -1;
        for (int s = 0; s < _scenes.Count; s++)
        {
            Scene scene = _scenes[s];
            SceneOffsets o = _offsets[s];
            ReadOnlySpan<Quad> sceneQuads = scene.Quads.AsReadOnlySpan();
            for (int i = 0; i < sceneQuads.Length; i++)
            {
                ref GpuQuad quad = ref Quads.AddRef();
                quad = default;
                GpuConvert.Write(sceneQuads[i], ref quad, GradientStops);
                // Only the root scene has an opaque pass, and none when effects reorder what's drawn.
                if (s == 0 && !HasEffects && IsOpaqueRectangle(quad, width, height))
                {
                    opaque++;
                    lastOpaque = i;
                }
            }
            foreach (ref readonly Shadow shadow in scene.Shadows.AsReadOnlySpan())
            {
                ref GpuShadow g = ref Shadows.AddRef();
                g = default;
                GpuConvert.Write(shadow, ref g);
            }
            foreach (ref readonly Underline underline in scene.Underlines.AsReadOnlySpan())
            {
                ref GpuUnderline g = ref Underlines.AddRef();
                g = default;
                GpuConvert.Write(underline, ref g);
            }
            SpriteFill? writtenFill = null;
            float fillRecord = 0;
            foreach (ref readonly MonochromeSprite m in scene.MonochromeSprites.AsReadOnlySpan())
            {
                ref GpuMonoSprite g = ref MonoSprites.AddRef();
                g = default;
                GpuConvert.Write(m.Bounds, m.ContentMask, m.Color, m.Tile, m.Transformation, ref g);
                if (scene.SpriteFillOf(m.Fill) is { } fill)
                {
                    if (!ReferenceEquals(fill, writtenFill))
                    {
                        fillRecord = GpuConvert.AppendSpriteFill(fill, GradientStops);
                        writtenFill = fill;
                    }
                    g.Translation.W = fillRecord;
                }
            }
            foreach (ref readonly SubpixelSprite m in scene.SubpixelSprites.AsReadOnlySpan())
            {
                ref GpuMonoSprite g = ref MonoSprites.AddRef();
                g = default;
                GpuConvert.Write(m.Bounds, m.ContentMask, m.Color, m.Tile, m.Transformation, ref g);
            }
            foreach (ref readonly PolychromeSprite p in scene.PolychromeSprites.AsReadOnlySpan())
            {
                ref GpuPolySprite g = ref PolySprites.AddRef();
                g = default;
                GpuConvert.Write(p, ref g);
            }
            WriteEffectSprites(s);
            ReadOnlySpan<PaintedPath> scenePaths = scene.Paths.AsReadOnlySpan();
            for (int p = 0; p < scenePaths.Length; p++)
            {
                ref GpuPath g = ref Paths.AddRef();
                g = default;
                GpuConvert.Write(scenePaths[p], PathBandRanges[o.Path + p], ref g, GradientStops);
            }
        }
        OpaqueQuads = opaque;
        LastOpaqueQuad = lastOpaque;
    }

    /// <summary>Each scene's batches in paint order (the Vulkan renderer's <c>RecordBatches</c>, minus the device).</summary>
    private void BuildDraws()
    {
        AllDraws.Clear();
        _drawStarts.Clear();
        float depthScale = DepthScale;
        for (int s = 0; s < _scenes.Count; s++)
        {
            _drawStarts.Add(AllDraws.Count);
            Scene scene = _scenes[s];
            SceneOffsets o = _offsets[s];
            // Only the root scene draws with the opaque pass's depth.
            int lastOpaque = s == 0 ? LastOpaqueQuad : -1;
            int quadCursor = 0;
            foreach (PrimitiveBatch batch in scene.Batches())
            {
                // Only an opaque rectangle painted later (index ≥ the quads painted before the batch) can cover a batch.
                int cursor = batch.Kind == PrimitiveKind.Quad ? batch.Start : quadCursor;
                bool occludable = cursor <= lastOpaque;
                // Above the quads painted before the batch, below (or level with) the next one.
                float depth = (quadCursor + 1) * depthScale;
                switch (batch.Kind)
                {
                    case PrimitiveKind.Quad:
                        AllDraws.Add(new(DrawPipeline.Quad, DrawSource.None, default, occludable, o.Quad + batch.Start, batch.Count, 0));
                        quadCursor = batch.Start + batch.Count;
                        break;
                    case PrimitiveKind.Shadow:
                        AllDraws.Add(new(DrawPipeline.Shadow, DrawSource.None, default, occludable, o.Shadow + batch.Start, batch.Count, depth));
                        break;
                    case PrimitiveKind.Path:
                        AllDraws.Add(new(DrawPipeline.Path, DrawSource.None, default, occludable, o.Path + batch.Start, batch.Count, depth));
                        break;
                    case PrimitiveKind.Underline:
                        AllDraws.Add(new(DrawPipeline.Underline, DrawSource.None, default, occludable, o.Underline + batch.Start, batch.Count, depth));
                        break;
                    case PrimitiveKind.MonochromeSprite:
                        AllDraws.Add(new(DrawPipeline.MonochromeSprite, DrawSource.Atlas, batch.TextureId, occludable, o.Mono + batch.Start, batch.Count, depth));
                        break;
                    case PrimitiveKind.SubpixelSprite:
                        AllDraws.Add(new(DrawPipeline.SubpixelSprite, DrawSource.Atlas, batch.TextureId, occludable, o.Subpixel + batch.Start, batch.Count, depth));
                        break;
                    case PrimitiveKind.PolychromeSprite:
                        AllDraws.Add(new(DrawPipeline.PolychromeSprite, DrawSource.Atlas, batch.TextureId, occludable, o.Poly + batch.Start, batch.Count, depth));
                        break;
                    case PrimitiveKind.Effect:
                        // Port-only: effect layers are composited as image sprites over the results image.
                        AllDraws.Add(new(DrawPipeline.PolychromeSprite, DrawSource.EffectResults, default, occludable, o.Effect + batch.Start, batch.Count, depth));
                        break;
                    case PrimitiveKind.Backdrop:
                        // Port-only: each backdrop filters a copy of what's drawn, then composites it (unoccluded, at depth 0).
                        for (int i = batch.Start; i < batch.Start + batch.Count; i++)
                        {
                            AllDraws.Add(new(DrawPipeline.PolychromeSprite, DrawSource.Backdrop, default, false, o.Backdrop + i, 1, 0, i));
                        }
                        break;
                }
            }
        }
    }

    // ---- Port-only effects -------------------------------------------------------------------

    /// <summary>Lays out the frame's effect results and filter parameters (before the instances, which hold their sprites).</summary>
    private void PlanEffects(Scene root, uint width, uint height)
    {
        FilterParams.Clear();
        LayerSlots.Clear();
        BackdropSlots.Clear();
        BackdropStarts.Clear();
        ResultHeight = 0;
        HasEffects = root.EffectLayers.Count > 0 || root.Backdrops.Count > 0;
        if (!HasEffects)
        {
            return;
        }
        int shelfX = 0, shelfY = 0, shelfHeight = 0;
        EffectSlot Allocate(Bounds<ScaledPixels> bounds, ElementFilter? filter, float scale)
        {
            int x0 = Math.Max(0, (int)MathF.Floor(bounds.Left.Value)), y0 = Math.Max(0, (int)MathF.Floor(bounds.Top.Value));
            int x1 = Math.Min((int)width, (int)MathF.Ceiling(bounds.Right.Value)), y1 = Math.Min((int)height, (int)MathF.Ceiling(bounds.Bottom.Value));
            if (x1 <= x0 || y1 <= y0)
            {
                return default;
            }
            int w = x1 - x0, h = y1 - y0;
            if (shelfX + w > width)
            {
                shelfY += shelfHeight;
                shelfX = 0;
                shelfHeight = 0;
            }
            var slot = new EffectSlot(x0, y0, w, h, shelfX, shelfY, FilterParams.Count);
            shelfX += w;
            shelfHeight = Math.Max(shelfHeight, h);
            if (filter is not null)
            {
                AppendFilterParams(filter, scale);
            }
            return slot;
        }
        // Indexed: enumerating the IReadOnlyList would box its enumerator every frame.
        for (int layerIndex = 0; layerIndex < root.EffectLayers.Count; layerIndex++)
        {
            EffectLayer layer = root.EffectLayers[layerIndex];
            LayerSlots.Add(layer.Bounds.IsEmpty ? default : Allocate(layer.Bounds, layer.Filter, layer.Scale));
        }
        for (int s = 0; s <= root.EffectLayers.Count; s++)
        {
            Scene scene = s == 0 ? root : root.EffectLayers[s - 1].Content;
            BackdropStarts.Add(BackdropSlots.Count);
            foreach (ref readonly BackdropFilter backdrop in scene.Backdrops.AsReadOnlySpan())
            {
                BackdropSlots.Add(Allocate(backdrop.Bounds, backdrop.Filter, backdrop.Scale));
                HasEffects = true;
            }
        }
        ResultHeight = shelfY + shelfHeight;
    }

    /// <summary>The Gaussian weights and color matrices of <paramref name="filter"/>'s passes, in the order <see cref="AppendFilterPasses"/> reads them.</summary>
    private void AppendFilterParams(ElementFilter filter, float scale)
    {
        ReadOnlySpan<FilterFunction> functions = filter.Functions;
        for (int i = 0; i < functions.Length;)
        {
            FilterFunction f = functions[i];
            if (f.IsColorMatrix)
            {
                int end = i;
                while (end < functions.Length && functions[end].IsColorMatrix)
                {
                    end++;
                }
                for (int k = i; k < end; k++)
                {
                    FilterParams.AddRange(filter.ColorMatrix(k));
                }
                i = end;
                continue;
            }
            int radius = ElementFilter.BlurExtent(f.Amount * scale);
            if (radius > 0)
            {
                int start = FilterParams.Count;
                for (int k = 0; k < (2 * radius) + 1; k++)
                {
                    FilterParams.Add(0);
                }
                ElementFilter.GaussianWeights(f.Amount * scale, FilterParams.AsSpan(start, (2 * radius) + 1));
            }
            i++;
        }
    }

    /// <summary>Scene <paramref name="sceneIndex"/>'s effect and backdrop composites, as image sprites over the results image.</summary>
    private void WriteEffectSprites(int sceneIndex)
    {
        Scene scene = _scenes[sceneIndex];
        ReadOnlySpan<EffectComposite> effects = scene.Effects.AsReadOnlySpan();
        for (int i = 0; i < effects.Length; i++)
        {
            EffectSlot slot = (uint)effects[i].Layer < (uint)LayerSlots.Count ? LayerSlots[effects[i].Layer] : default;
            PolySprites.Add(SlotSprite(slot, effects[i].ContentMask, default));
        }
        ReadOnlySpan<BackdropFilter> backdrops = scene.Backdrops.AsReadOnlySpan();
        for (int i = 0; i < backdrops.Length; i++)
        {
            EffectSlot slot = BackdropSlot(sceneIndex, i);
            PolySprites.Add(SlotSprite(slot, backdrops[i].ContentMask, backdrops[i].CornerRadii));
        }
    }

    /// <summary>Backdrop <paramref name="index"/> of scene <paramref name="sceneIndex"/>'s slot (empty when masks or out of range).</summary>
    public EffectSlot BackdropSlot(int sceneIndex, int index)
    {
        int at = sceneIndex < BackdropStarts.Count ? BackdropStarts[sceneIndex] + index : -1;
        return at >= 0 && at < BackdropSlots.Count ? BackdropSlots[at] : default;
    }

    internal static GpuPolySprite SlotSprite(EffectSlot slot, in ContentMask<ScaledPixels> mask, Corners<ScaledPixels> radii) => slot.IsEmpty
        ? default
        : new GpuPolySprite
        {
            Bounds = new(slot.X, slot.Y, slot.Width, slot.Height),
            Clip = GpuConvert.Rect(mask.Bounds),
            Tile = new(slot.ResultX, slot.ResultY, slot.Width, slot.Height),
            Radii = GpuConvert.Radii(radii),
            Params = new(1, 0, radii != default ? 1 : 0, 0),
        };

    /// <summary>Scratch image <paramref name="i"/> of the three the filter passes ping-pong between.</summary>
    internal static EffectImage Scratch(int i) => i switch
    {
        0 => EffectImage.Scratch0,
        1 => EffectImage.Scratch1,
        2 => EffectImage.Scratch2,
        _ => throw new ArgumentOutOfRangeException(nameof(i)),
    };

    /// <summary>
    /// Appends the passes of <paramref name="filter"/> over scratch image 0's <paramref name="slot"/> rectangle (they
    /// ping-pong between the three scratch images) and returns the scratch image holding the result (the Vulkan
    /// renderer's <c>RunFilters</c>). <paramref name="mirror"/>: blur edges mirror (backdrops) instead of fading.
    /// </summary>
    internal static int AppendFilterPasses(EffectSlot slot, ElementFilter? filter, float scale, bool mirror, PooledList<FilterPass> passes)
    {
        if (filter is null)
        {
            return 0;
        }
        int current = 0;
        uint param = (uint)slot.ParamOffset;
        ReadOnlySpan<FilterFunction> functions = filter.Functions;
        for (int i = 0; i < functions.Length;)
        {
            FilterFunction f = functions[i];
            int other = (current + 1) % 3, third = (current + 2) % 3;
            if (f.IsColorMatrix)
            {
                int end = i;
                while (end < functions.Length && functions[end].IsColorMatrix)
                {
                    end++;
                }
                // Eight matrices per pass, rounded to 8 bits between passes like Filters.ColorMatrices.
                for (int k = i; k < end; k += 8)
                {
                    uint count = (uint)Math.Min(8, end - k);
                    passes.Add(new(FilterKind.Matrix, Scratch(other), Scratch(current), Scratch(current), slot.X, slot.Y, new(param, count, 0, 0), default));
                    param += count * 20;
                    (current, other) = (other, current);
                }
                i = end;
                continue;
            }
            int radius = ElementFilter.BlurExtent(f.Amount * scale);
            if (f.Kind == FilterFunctionKind.Blur)
            {
                if (radius > 0)
                {
                    uint edge = mirror ? 2u : 0u;
                    passes.Add(new(FilterKind.Blur, Scratch(other), Scratch(current), Scratch(current), slot.X, slot.Y, new(param, (uint)radius, 1 | edge, 0), default));
                    passes.Add(new(FilterKind.Blur, Scratch(current), Scratch(other), Scratch(other), slot.X, slot.Y, new(param, (uint)radius, edge, 0), default));
                    param += (uint)((2 * radius) + 1);
                }
            }
            else
            {
                // Drop shadow: the colored, offset alpha into `other`, blurred through `third`, then the image over it.
                (int dx, int dy) = f.DeviceShadowOffset(scale);
                Rgba c = f.Color.ToRgba();
                passes.Add(new(FilterKind.Shadow, Scratch(other), Scratch(current), Scratch(current), slot.X - dx, slot.Y - dy, default, new(c.R, c.G, c.B, c.A)));
                if (radius > 0)
                {
                    passes.Add(new(FilterKind.Blur, Scratch(third), Scratch(other), Scratch(other), slot.X, slot.Y, new(param, (uint)radius, 1, 0), default));
                    passes.Add(new(FilterKind.Blur, Scratch(other), Scratch(third), Scratch(third), slot.X, slot.Y, new(param, (uint)radius, 0, 0), default));
                    param += (uint)((2 * radius) + 1);
                }
                passes.Add(new(FilterKind.Over, Scratch(third), Scratch(current), Scratch(other), slot.X, slot.Y, default, default));
                current = third;
            }
            i++;
        }
        return current;
    }

    /// <summary>
    /// The constant buffer of <paramref name="pass"/> over <paramref name="slot"/>: the destination rectangle (the slot's
    /// place in the results image for <see cref="EffectImage.Results"/>), the source delta and bounds.
    /// </summary>
    internal static FilterPassParams PassParams(in FilterPass pass, EffectSlot slot, uint viewportWidth, uint viewportHeight, uint resultsWidth, uint resultsHeight)
    {
        bool toResults = pass.Destination == EffectImage.Results;
        int dx = toResults ? slot.ResultX : slot.X, dy = toResults ? slot.ResultY : slot.Y;
        return new FilterPassParams
        {
            DstRect = new(dx, dy, slot.Width, slot.Height),
            DstSize = toResults ? new(resultsWidth, resultsHeight) : new(viewportWidth, viewportHeight),
            SrcDeltaX = pass.SourceX - dx,
            SrcDeltaY = pass.SourceY - dy,
            SrcX0 = slot.X,
            SrcY0 = slot.Y,
            SrcX1 = slot.X + slot.Width,
            SrcY1 = slot.Y + slot.Height,
            Param0 = pass.Param.X,
            Param1 = pass.Param.Y,
            Param2 = pass.Param.Z,
            Param3 = pass.Param.W,
            Color = pass.Color,
        };
    }
}
