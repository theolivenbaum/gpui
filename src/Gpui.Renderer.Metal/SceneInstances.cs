using System.Numerics;
using Gpui.Renderer.Vulkan;
using Gpui.Util.Pooling;

namespace Gpui.Renderer.Metal;

/// <summary>One draw call: <see cref="Count"/> instances of <see cref="Kind"/> from <see cref="First"/> in its kind's array.</summary>
/// <param name="Depth">The depth of a batch that isn't quads (quads take theirs from their index).</param>
internal readonly record struct DrawCommand(PrimitiveKind Kind, int First, int Count, AtlasTextureId TextureId, float Depth);

/// <summary>
/// Converts a <see cref="Scene"/> into the instance arrays the GPU shaders read and the list of draw calls in paint
/// order. Renderer-neutral: it only knows the instance structs shared with the Vulkan renderer (<c>GpuStructs.cs</c>,
/// <see cref="PathBinning"/>), so its output is checked on any OS (<c>SceneInstancesTests</c>), and the Metal renderer
/// only copies the arrays into its instance buffer and encodes <see cref="Draws"/>. Every list is cleared and reused,
/// so building a frame allocates nothing in steady state.
/// </summary>
/// <remarks>
/// Subpixel sprites follow the monochrome ones in <see cref="MonoSprites"/> (as in the Vulkan renderer). Depths
/// follow Rust's <c>quad_depth</c>: quad <c>i</c> is at <c>(i + 1) * DepthScale</c> and every other batch at the depth
/// of the next quad painted after it, so the opaque pass (opaque rectangles' fully covered pixels written front to back
/// with their depth first) hides only what was painted before them. Port-only effect layers (CSS <c>filter</c>) and
/// backdrop filters are not drawn yet: their batches are counted in <see cref="SkippedEffectBatches"/>.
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

    /// <summary>The frame's draw calls in paint order.</summary>
    public PooledList<DrawCommand> Draws { get; } = new();

    /// <summary>Where the subpixel sprites start in <see cref="MonoSprites"/>.</summary>
    public int SubpixelStart { get; private set; }

    /// <summary>Opaque rectangles in the frame (the opaque pass runs only with some).</summary>
    public int OpaqueQuads { get; private set; }

    /// <summary>Quad <c>i</c>'s depth is <c>(i + 1) * DepthScale</c>.</summary>
    public float DepthScale { get; private set; } = 1;

    /// <summary>Effect and backdrop batches left out of <see cref="Draws"/> (not supported by this renderer yet).</summary>
    public int SkippedEffectBatches { get; private set; }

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

    /// <summary>Builds the instances and draw calls of <paramref name="scene"/> for a <paramref name="width"/> × <paramref name="height"/> target.</summary>
    public void Build(Scene scene, uint width, uint height)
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
        SkippedEffectBatches = 0;

        ReadOnlySpan<Quad> quads = scene.Quads.AsReadOnlySpan();
        Quads.EnsureCapacity(quads.Length);
        int opaque = 0;
        for (int i = 0; i < quads.Length; i++)
        {
            GpuQuad quad = default;
            GpuConvert.Write(quads[i], ref quad, GradientStops);
            if (IsOpaqueRectangle(quad, width, height))
            {
                opaque++;
            }
            Quads.Add(quad);
        }
        OpaqueQuads = opaque;
        DepthScale = DepthScaleFor(quads.Length);

        foreach (ref readonly Shadow shadow in scene.Shadows.AsReadOnlySpan())
        {
            GpuShadow gpu = default;
            GpuConvert.Write(shadow, ref gpu);
            Shadows.Add(gpu);
        }
        foreach (ref readonly Underline underline in scene.Underlines.AsReadOnlySpan())
        {
            GpuUnderline gpu = default;
            GpuConvert.Write(underline, ref gpu);
            Underlines.Add(gpu);
        }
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
        SubpixelStart = MonoSprites.Count;
        foreach (ref readonly SubpixelSprite s in scene.SubpixelSprites.AsReadOnlySpan())
        {
            GpuMonoSprite gpu = default;
            GpuConvert.Write(s.Bounds, s.ContentMask, s.Color, s.Tile, s.Transformation, ref gpu);
            MonoSprites.Add(gpu);
        }
        foreach (ref readonly PolychromeSprite p in scene.PolychromeSprites.AsReadOnlySpan())
        {
            GpuPolySprite gpu = default;
            GpuConvert.Write(p, ref gpu);
            PolySprites.Add(gpu);
        }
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

        int quadCursor = 0;
        foreach (PrimitiveBatch sceneBatch in scene.Batches())
        {
            PrimitiveBatch batch = sceneBatch;
            switch (batch.Kind)
            {
                case PrimitiveKind.Quad:
                    Draws.Add(new DrawCommand(batch.Kind, batch.Start, batch.Count, default, 0));
                    quadCursor = batch.Start + batch.Count;
                    continue;
                case PrimitiveKind.Effect:
                case PrimitiveKind.Backdrop:
                    SkippedEffectBatches++;
                    continue;
                case PrimitiveKind.Shadow:
                case PrimitiveKind.Path:
                case PrimitiveKind.Underline:
                case PrimitiveKind.MonochromeSprite:
                case PrimitiveKind.PolychromeSprite:
                    break;
                case PrimitiveKind.SubpixelSprite:
                    batch = batch with { Start = batch.Start + SubpixelStart };
                    break;
            }
            // Above the quads painted before the batch, below (or level with) the next one.
            Draws.Add(new DrawCommand(batch.Kind, batch.Start, batch.Count, batch.TextureId, (quadCursor + 1) * DepthScale));
        }
    }
}
