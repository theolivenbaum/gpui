using System.Numerics;
using Gpui.Renderer.Vulkan;
using Gpui.Util.Pooling;

namespace Gpui.Renderer.Metal;

/// <summary>One draw call: <see cref="Count"/> instances of <see cref="Kind"/> from <see cref="First"/> in its kind's array.</summary>
/// <param name="Depth">The depth of a batch that isn't quads (quads take theirs from their index).</param>
/// <param name="Backdrop">For a <see cref="PrimitiveKind.Backdrop"/> draw, its slot in <see cref="SceneInstances.BackdropSlots"/>.</param>
internal readonly record struct DrawCommand(PrimitiveKind Kind, int First, int Count, AtlasTextureId TextureId, float Depth, int Backdrop = -1);

/// <summary>Where an effect layer's or backdrop's filtered pixels are: the viewport rectangle and its copy in the results texture.</summary>
/// <param name="ParamOffset">Its filter's first Gaussian weight or color matrix entry in <see cref="SceneInstances.FilterParams"/>.</param>
internal readonly record struct EffectSlot(int X, int Y, int Width, int Height, int ResultX, int ResultY, int ParamOffset)
{
    public bool IsEmpty => Width <= 0 || Height <= 0;
}

/// <summary>The draws of one scene of the frame: <see cref="SceneInstances.Draws"/>[First .. First + Count].</summary>
internal readonly record struct SceneDraws(int First, int Count);

/// <summary>
/// Converts a <see cref="Scene"/> into the instance arrays the GPU shaders read and the draw calls, in paint order, of
/// the root scene and of each port-only effect layer's content and mask scene. Renderer-neutral: it only knows the
/// instance structs shared with the Vulkan renderer (<c>GpuStructs.cs</c>, <see cref="PathBinning"/>) and plans
/// effects as the Vulkan renderer does (<c>SceneRenderer.Effects.cs</c>), so its output is checked on any OS
/// (<c>SceneInstancesTests</c>); the Metal renderer only copies the arrays into its instance buffer and encodes the
/// draws. Every list is cleared and reused, so building a frame allocates nothing in steady state.
/// </summary>
/// <remarks>
/// All scenes share each kind's array, scene after scene (draws carry absolute indices). Subpixel sprites follow each
/// scene's monochrome ones; each scene's poly sprites are followed by its effect composites and its backdrops, drawn
/// as image sprites over the results texture. Depths follow Rust's <c>quad_depth</c>: quad <c>i</c> is at
/// <c>(i + 1) * DepthScale</c> and every other batch at the depth of the next quad painted after it, so the opaque pass
/// (opaque rectangles' fully covered pixels written front to back with their depth first) hides only what was painted
/// before them. Frames with effects have no opaque pass (effects reorder what's drawn).
/// </remarks>
internal sealed class SceneInstances
{
    public PooledList<GpuQuad> Quads { get; } = new();
    public PooledList<GpuShadow> Shadows { get; } = new();
    public PooledList<GpuUnderline> Underlines { get; } = new();
    public PooledList<GpuMonoSprite> MonoSprites { get; } = new();
    public PooledList<GpuPolySprite> PolySprites { get; } = new();
    public PooledList<GpuPath> Paths { get; } = new();

    /// <summary>Port-only gradient stop tables and sprite fill records (two vectors per stop).</summary>
    public PooledList<Vector4> GradientStops { get; } = new();

    /// <summary>Path edges binned into row bands.</summary>
    public PathBinning Binning { get; } = new();

    /// <summary>Every scene's draw calls, scene after scene (see <see cref="SceneDraws"/>).</summary>
    public PooledList<DrawCommand> Draws { get; } = new();

    /// <summary>Scene 0 is the root, scene <c>i + 1</c> effect layer <c>i</c>'s content, then the masks (<see cref="MaskScenes"/>).</summary>
    public PooledList<SceneDraws> Scenes { get; } = new();

    /// <summary>Per effect layer of the root scene: the scene index of its port-only mask, or -1.</summary>
    public PooledList<int> MaskScenes { get; } = new();

    /// <summary>Per effect layer of the root scene: where it's filtered.</summary>
    public PooledList<EffectSlot> LayerSlots { get; } = new();

    /// <summary>Every backdrop filter of every scene (<see cref="DrawCommand.Backdrop"/> indexes it).</summary>
    public PooledList<EffectSlot> BackdropSlots { get; } = new();

    /// <summary>The filter (and device scale) of each <see cref="LayerSlots"/> entry.</summary>
    public PooledList<(ElementFilter? Filter, float Scale)> LayerFilters { get; } = new();

    /// <summary>The filter (and device scale) of each <see cref="BackdropSlots"/> entry.</summary>
    public PooledList<(ElementFilter? Filter, float Scale)> BackdropFilters { get; } = new();

    /// <summary>The filters' Gaussian weights and color matrices, in the order the filter passes read them.</summary>
    public PooledList<float> FilterParams { get; } = new();

    /// <summary>The frame has effect layers or backdrop filters (the encoder needs its effect textures).</summary>
    public bool HasEffects { get; private set; }

    /// <summary>Rows of the results texture the frame's effect slots use.</summary>
    public int ResultsHeight { get; private set; }

    /// <summary>Opaque rectangles in the root scene (the opaque pass runs only with some, and never with effects).</summary>
    public int OpaqueQuads { get; private set; }

    /// <summary>How many quads the root scene has (the opaque pass's instances).</summary>
    public int RootQuads { get; private set; }

    /// <summary>Quad <c>i</c>'s depth is <c>(i + 1) * DepthScale</c>.</summary>
    public float DepthScale { get; private set; } = 1;

    /// <summary>The effect layers, mask scenes and backdrops of the frame, in scene order (layer i is scene i + 1).</summary>
    private readonly List<Scene> _scenes = [];
    private readonly PooledList<int> _backdropStarts = new();
    private int _shelfX, _shelfY, _shelfHeight;

    /// <summary>
    /// Quad <c>i</c>'s depth is <c>(i + 1) * scale</c> (Rust's <c>quad_depth_scale</c>): a power of two, so every depth
    /// is exact and the same in every shader that computes it.
    /// </summary>
    public static float DepthScaleFor(int quadCount) => 1f / BitOperations.RoundUpToPowerOf2((uint)Math.Min(quadCount, (1 << 24) - 1) + 1);

    /// <summary>
    /// Whether the opaque pass draws <paramref name="quad"/> (the shader's <c>is_opaque_rectangle</c>, and a non-empty
    /// fully covered pixel rectangle inside the viewport).
    /// </summary>
    public static bool IsOpaqueRectangle(in GpuQuad quad, uint width, uint height)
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

    /// <summary>Builds the instances and draw calls of <paramref name="root"/> for a <paramref name="width"/> × <paramref name="height"/> target.</summary>
    public void Build(Scene root, uint width, uint height)
    {
        Quads.Clear();
        Shadows.Clear();
        Underlines.Clear();
        MonoSprites.Clear();
        PolySprites.Clear();
        Paths.Clear();
        GradientStops.Clear();
        Binning.Clear();
        Draws.Clear();
        Scenes.Clear();

        CollectScenes(root);
        PlanEffects(root, width, height);

        int totalQuads = 0;
        foreach (Scene scene in _scenes)
        {
            totalQuads += scene.Quads.Count;
        }
        DepthScale = DepthScaleFor(totalQuads);
        RootQuads = root.Quads.Count;
        int opaque = 0;
        for (int s = 0; s < _scenes.Count; s++)
        {
            Scene scene = _scenes[s];
            int quadStart = Quads.Count;
            foreach (ref readonly Quad q in scene.Quads.AsReadOnlySpan())
            {
                GpuQuad quad = default;
                GpuConvert.Write(q, ref quad, GradientStops);
                // Only the root scene has an opaque pass, and none when effects reorder what's drawn.
                if (s == 0 && !HasEffects && IsOpaqueRectangle(quad, width, height))
                {
                    opaque++;
                }
                Quads.Add(quad);
            }
            int shadowStart = Shadows.Count;
            foreach (ref readonly Shadow shadow in scene.Shadows.AsReadOnlySpan())
            {
                GpuShadow gpu = default;
                GpuConvert.Write(shadow, ref gpu);
                Shadows.Add(gpu);
            }
            int underlineStart = Underlines.Count;
            foreach (ref readonly Underline underline in scene.Underlines.AsReadOnlySpan())
            {
                GpuUnderline gpu = default;
                GpuConvert.Write(underline, ref gpu);
                Underlines.Add(gpu);
            }
            int monoStart = MonoSprites.Count;
            SpriteFill? writtenFill = null;
            float fillRecord = 0;
            foreach (ref readonly MonochromeSprite m in scene.MonochromeSprites.AsReadOnlySpan())
            {
                GpuMonoSprite gpu = default;
                GpuConvert.Write(m.Bounds, m.ContentMask, m.Color, m.Tile, m.Transformation, ref gpu);
                if (scene.SpriteFillOf(m.Fill) is { } fill)
                {
                    if (!ReferenceEquals(fill, writtenFill))
                    {
                        fillRecord = GpuConvert.AppendSpriteFill(fill, GradientStops);
                        writtenFill = fill;
                    }
                    gpu.Translation.W = fillRecord;
                }
                MonoSprites.Add(gpu);
            }
            int subpixelStart = MonoSprites.Count;
            foreach (ref readonly SubpixelSprite sp in scene.SubpixelSprites.AsReadOnlySpan())
            {
                GpuMonoSprite gpu = default;
                GpuConvert.Write(sp.Bounds, sp.ContentMask, sp.Color, sp.Tile, sp.Transformation, ref gpu);
                MonoSprites.Add(gpu);
            }
            int polyStart = PolySprites.Count;
            foreach (ref readonly PolychromeSprite p in scene.PolychromeSprites.AsReadOnlySpan())
            {
                GpuPolySprite gpu = default;
                GpuConvert.Write(p, ref gpu);
                PolySprites.Add(gpu);
            }
            int effectStart = PolySprites.Count;
            foreach (ref readonly EffectComposite effect in scene.Effects.AsReadOnlySpan())
            {
                EffectSlot slot = (uint)effect.Layer < (uint)LayerSlots.Count ? LayerSlots[effect.Layer] : default;
                PolySprites.Add(SlotSprite(slot, effect.ContentMask, default));
            }
            int backdropStart = PolySprites.Count;
            int backdropSlot0 = s < _backdropStarts.Count ? _backdropStarts[s] : -1;
            ReadOnlySpan<BackdropFilter> backdrops = scene.Backdrops.AsReadOnlySpan();
            for (int i = 0; i < backdrops.Length; i++)
            {
                EffectSlot slot = backdropSlot0 >= 0 ? BackdropSlots[backdropSlot0 + i] : default;
                PolySprites.Add(SlotSprite(slot, backdrops[i].ContentMask, backdrops[i].CornerRadii));
            }
            int pathStart = Paths.Count;
            ReadOnlySpan<Vector2> vertices = scene.PathVertices.AsReadOnlySpan();
            ReadOnlySpan<int> contours = scene.PathContourEnds.AsReadOnlySpan();
            foreach (ref readonly PaintedPath path in scene.Paths.AsReadOnlySpan())
            {
                (int row0, int rowCount) = PathBinning.Rows(path.Bounds, path.ContentMask, height);
                (int firstBand, int bandCount, int bandHeight) = Binning.Bin(vertices.Slice(path.VertexStart, path.VertexCount), contours.Slice(path.ContourStart, path.ContourCount), row0, rowCount);
                GpuPath gpu = default;
                GpuConvert.Write(path, new UInt4((uint)firstBand, (uint)bandCount, (uint)row0, (uint)bandHeight), ref gpu, GradientStops);
                Paths.Add(gpu);
            }

            int firstDraw = Draws.Count;
            int quadCursor = 0;
            foreach (PrimitiveBatch batch in scene.Batches())
            {
                // Above the quads painted before the batch, below (or level with) the next one.
                float depth = (quadCursor + 1) * DepthScale;
                switch (batch.Kind)
                {
                    case PrimitiveKind.Quad:
                        Draws.Add(new DrawCommand(batch.Kind, quadStart + batch.Start, batch.Count, default, 0));
                        quadCursor = batch.Start + batch.Count;
                        break;
                    case PrimitiveKind.Shadow:
                        Draws.Add(new DrawCommand(batch.Kind, shadowStart + batch.Start, batch.Count, default, depth));
                        break;
                    case PrimitiveKind.Underline:
                        Draws.Add(new DrawCommand(batch.Kind, underlineStart + batch.Start, batch.Count, default, depth));
                        break;
                    case PrimitiveKind.Path:
                        Draws.Add(new DrawCommand(batch.Kind, pathStart + batch.Start, batch.Count, default, depth));
                        break;
                    case PrimitiveKind.MonochromeSprite:
                        Draws.Add(new DrawCommand(batch.Kind, monoStart + batch.Start, batch.Count, batch.TextureId, depth));
                        break;
                    case PrimitiveKind.SubpixelSprite:
                        Draws.Add(new DrawCommand(batch.Kind, subpixelStart + batch.Start, batch.Count, batch.TextureId, depth));
                        break;
                    case PrimitiveKind.PolychromeSprite:
                        Draws.Add(new DrawCommand(batch.Kind, polyStart + batch.Start, batch.Count, batch.TextureId, depth));
                        break;
                    case PrimitiveKind.Effect:
                        Draws.Add(new DrawCommand(batch.Kind, effectStart + batch.Start, batch.Count, default, depth));
                        break;
                    case PrimitiveKind.Backdrop:
                        // Each backdrop ends the pass, filters a copy of what's drawn, and resumes: one draw each.
                        for (int i = batch.Start; i < batch.Start + batch.Count; i++)
                        {
                            if (backdropSlot0 >= 0 && !BackdropSlots[backdropSlot0 + i].IsEmpty)
                            {
                                Draws.Add(new DrawCommand(batch.Kind, backdropStart + i, 1, default, depth, backdropSlot0 + i));
                            }
                        }
                        break;
                }
            }
            Scenes.Add(new SceneDraws(firstDraw, Draws.Count - firstDraw));
        }
        OpaqueQuads = opaque;
    }

    /// <summary>The root, each effect layer's content, then each layer's mask (Vulkan's <c>Upload</c> order).</summary>
    private void CollectScenes(Scene root)
    {
        _scenes.Clear();
        _scenes.Add(root);
        // Indexed: enumerating the IReadOnlyList would box its enumerator every frame.
        for (int i = 0; i < root.EffectLayers.Count; i++)
        {
            _scenes.Add(root.EffectLayers[i].Content);
        }
        MaskScenes.Clear();
        for (int i = 0; i < root.EffectLayers.Count; i++)
        {
            EffectLayer layer = root.EffectLayers[i];
            MaskScenes.Add(layer.HasMask ? _scenes.Count : -1);
            if (layer.HasMask)
            {
                _scenes.Add(layer.Mask!);
            }
        }
    }

    /// <summary>Lays out the frame's effect results (shelves in the results texture) and filter parameters (Vulkan's <c>PlanEffects</c>).</summary>
    private void PlanEffects(Scene root, uint width, uint height)
    {
        FilterParams.Clear();
        LayerSlots.Clear();
        LayerFilters.Clear();
        BackdropSlots.Clear();
        BackdropFilters.Clear();
        _backdropStarts.Clear();
        _shelfX = _shelfY = _shelfHeight = 0;
        bool any = root.EffectLayers.Count > 0;
        for (int i = 0; i < root.EffectLayers.Count; i++)
        {
            EffectLayer layer = root.EffectLayers[i];
            LayerSlots.Add(layer.Bounds.IsEmpty ? default : Allocate(layer.Bounds, layer.Filter, layer.Scale, width, height));
            LayerFilters.Add((layer.Filter, layer.Scale));
        }
        // Backdrops of the root and of each layer's content (masks have none that draw).
        for (int s = 0; s <= root.EffectLayers.Count; s++)
        {
            Scene scene = s == 0 ? root : root.EffectLayers[s - 1].Content;
            _backdropStarts.Add(BackdropSlots.Count);
            foreach (ref readonly BackdropFilter backdrop in scene.Backdrops.AsReadOnlySpan())
            {
                BackdropSlots.Add(Allocate(backdrop.Bounds, backdrop.Filter, backdrop.Scale, width, height));
                BackdropFilters.Add((backdrop.Filter, backdrop.Scale));
                any = true;
            }
        }
        HasEffects = any;
        ResultsHeight = _shelfY + _shelfHeight;
    }

    private EffectSlot Allocate(Bounds<ScaledPixels> bounds, ElementFilter? filter, float scale, uint width, uint height)
    {
        int x0 = Math.Max(0, (int)MathF.Floor(bounds.Left.Value)), y0 = Math.Max(0, (int)MathF.Floor(bounds.Top.Value));
        int x1 = Math.Min((int)width, (int)MathF.Ceiling(bounds.Right.Value)), y1 = Math.Min((int)height, (int)MathF.Ceiling(bounds.Bottom.Value));
        if (x1 <= x0 || y1 <= y0)
        {
            return default;
        }
        int w = x1 - x0, h = y1 - y0;
        if (_shelfX + w > width)
        {
            _shelfY += _shelfHeight;
            _shelfX = 0;
            _shelfHeight = 0;
        }
        var slot = new EffectSlot(x0, y0, w, h, _shelfX, _shelfY, FilterParams.Count);
        _shelfX += w;
        _shelfHeight = Math.Max(_shelfHeight, h);
        if (filter is not null)
        {
            AppendFilterParams(filter, scale);
        }
        return slot;
    }

    /// <summary>The Gaussian weights and color matrices of <paramref name="filter"/>'s passes, in the order the encoder's <c>RunFilters</c> reads them.</summary>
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

    /// <summary>An effect composite or backdrop as an image sprite over its slot in the results texture.</summary>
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
}
