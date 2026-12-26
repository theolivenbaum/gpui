using System.Numerics;
using System.Runtime.CompilerServices;
using Gpui.Util.Pooling;

namespace Gpui;

/// <summary>A contiguous run of primitives of one kind, in paint order.</summary>
public readonly record struct PrimitiveBatch(PrimitiveKind Kind, int Start, int Count, AtlasTextureId TextureId);

/// <summary>
/// Everything painted in one frame, grouped by primitive kind and sorted by draw order so a
/// renderer can draw each run with one pipeline. Buffers are reused frame to frame.
/// </summary>
/// <remarks>
/// Draw orders come from a <see cref="BoundsTree"/>, as in GPUI: a primitive's order is one
/// above the greatest order among the primitives it overlaps, or shares that order when the
/// overlapped primitive's kind is drawn first anyway (see <see cref="MaxSharedKind"/>). So
/// primitives that don't overlap share orders and batch together, while overlapping ones keep
/// their paint order.
/// </remarks>
public sealed class Scene
{
    private readonly BoundsTree _primitiveBounds = new();
    private readonly PooledList<(ulong Key, int Index)> _sortKeys = new();
    private readonly PooledList<ulong> _packedSortKeys = new();
    private readonly PooledList<int> _sortIndices = new();
    private ulong[] _radixScratch = [];

    // Layers (GPUI's `push_layer`/`pop_layer`). While any layer is open, primitives are staged
    // here and only receive a draw order when the outermost layer pops: each layer is inserted
    // into the bounds tree once, with the union of its primitives' bounds.
    private readonly PooledList<int> _layerStack = new();
    private readonly PooledList<Layer> _layers = new();
    private readonly PooledList<LayerRun> _layerRuns = new();
    private readonly PooledList<(PrimitiveKind Kind, int Index)> _layerPrimitives = new();
    private readonly PooledList<Shadow> _layerShadows = new();
    private readonly PooledList<Quad> _layerQuads = new();
    private readonly PooledList<PaintedPath> _layerPaths = new();
    private readonly PooledList<Underline> _layerUnderlines = new();
    private readonly PooledList<MonochromeSprite> _layerMonochromeSprites = new();
    private readonly PooledList<SubpixelSprite> _layerSubpixelSprites = new();
    private readonly PooledList<PolychromeSprite> _layerPolychromeSprites = new();
    private readonly PooledList<EffectComposite> _layerEffects = new();
    private readonly PooledList<BackdropFilter> _layerBackdrops = new();

    // Port-only effect layers (CSS filter). The root scene owns every layer of the frame, nested ones included; while
    // one is open, primitives go to its content scene (`Target`), but every paint operation is still logged here.
    private readonly Scene? _root;
    private readonly List<EffectLayer> _effectLayers = [];
    private readonly Stack<EffectLayer> _effectLayerPool = new();
    private readonly PooledList<int> _effectStack = new();
    private Bounds<ScaledPixels> _contentBounds;

    // The paint operation log (GPUI's `paint_operations`): every primitive and layer change in
    // paint order, append-only, so a range recorded by a cached view can be replayed into the
    // next frame's scene. The primitive lists above are sorted by `Finish`, so primitives are
    // logged separately.
    private readonly PooledList<(PaintOperationKind Kind, int Index)> _operations = new();
    private readonly PooledList<Shadow> _opShadows = new();
    private readonly PooledList<Quad> _opQuads = new();
    private readonly PooledList<PaintedPath> _opPaths = new();
    private readonly PooledList<Underline> _opUnderlines = new();
    private readonly PooledList<MonochromeSprite> _opMonochromeSprites = new();
    private readonly PooledList<SubpixelSprite> _opSubpixelSprites = new();
    private readonly PooledList<PolychromeSprite> _opPolychromeSprites = new();
    private readonly PooledList<BackdropFilter> _opBackdrops = new();
    private readonly PooledList<EffectParams> _opEffects = new();

    public Scene()
    {
    }

    /// <summary>An effect layer's content scene, owned by <paramref name="root"/>.</summary>
    internal Scene(Scene root) => _root = root;

    /// <summary>Port-only: the scene owning this one's effect layers: itself, or the root of an effect layer's content.</summary>
    public Scene Root => _root ?? this;

    /// <summary>Port-only: every effect layer opened this frame (<see cref="EffectComposite.Layer"/> indexes it); root scenes only.</summary>
    public IReadOnlyList<EffectLayer> EffectLayers => _effectLayers;

    /// <summary>Where primitives go: the innermost open effect layer's content, or this scene.</summary>
    private Scene Target
    {
        get
        {
            if (_effectStack.Count == 0)
            {
                return this;
            }
            EffectLayer layer = _effectLayers[_effectStack[_effectStack.Count - 1]];
            return layer.MaskOpen ? layer.Mask! : layer.Content;
        }
    }

    private enum PaintOperationKind : byte
    {
        Shadow,
        Quad,
        Path,
        Underline,
        MonochromeSprite,
        SubpixelSprite,
        PolychromeSprite,
        PushLayer,
        PopLayer,
        Backdrop,
        PushEffect,
        PopEffect,
        BeginMask,
        EndMask,
    }

    /// <summary>A layer being recorded. Its primitives are runs of <see cref="_layerPrimitives"/>.</summary>
    private struct Layer
    {
        public Bounds<ScaledPixels> Bounds;
        public PrimitiveKind MaxKind;
        public PrimitiveKind MaxSharedKind;
        public int FirstRun;
        public int LastRun;
    }

    /// <summary>A contiguous range of <see cref="_layerPrimitives"/>, linked to the layer's next run.</summary>
    private struct LayerRun
    {
        public int Start;
        public int End;
        public int Next;
    }

    public PooledList<Shadow> Shadows { get; } = new();
    public PooledList<Quad> Quads { get; } = new();
    public PooledList<PaintedPath> Paths { get; } = new();
    public PooledList<Underline> Underlines { get; } = new();
    public PooledList<MonochromeSprite> MonochromeSprites { get; } = new();
    public PooledList<SubpixelSprite> SubpixelSprites { get; } = new();
    public PooledList<PolychromeSprite> PolychromeSprites { get; } = new();

    /// <summary>Port-only: effect layer composites (CSS <c>filter</c>).</summary>
    public PooledList<EffectComposite> Effects { get; } = new();

    /// <summary>Port-only: backdrop filters (CSS <c>backdrop-filter</c>).</summary>
    public PooledList<BackdropFilter> Backdrops { get; } = new();

    /// <summary>Where native views show this frame, in paint order (Rust's <c>native_views</c>); renderers don't draw them.</summary>
    public List<PaintNativeView> NativeViews { get; } = [];

    // Port-only: the sprite fills of this frame, on the root scene (MonochromeSprite.Fill indexes it, 1-based).
    private readonly List<SpriteFill> _spriteFills = [];

    /// <summary>
    /// Port-only: registers a fill for <see cref="MonochromeSprite.Fill"/> with the root scene, for this frame. Adding
    /// the fill added last returns its id again, so the sprites of one text element share an entry.
    /// </summary>
    public SpriteFillId AddSpriteFill(SpriteFill fill)
    {
        List<SpriteFill> fills = Root._spriteFills;
        if (fills.Count == 0 || !ReferenceEquals(fills[^1], fill))
        {
            fills.Add(fill);
        }
        return new SpriteFillId(fills.Count);
    }

    /// <summary>Port-only: replays a filled sprite of <paramref name="previous"/>, its fill registered here.</summary>
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private void ReplayFilled(Scene previous, MonochromeSprite sprite)
    {
        sprite.Fill = AddSpriteFill(previous.SpriteFillOf(sprite.Fill)!);
        Insert(sprite);
    }

    /// <summary>Port-only: the fill a sprite's <see cref="MonochromeSprite.Fill"/> names, or null for none.</summary>
    public SpriteFill? SpriteFillOf(SpriteFillId id) => id.IsNone ? null : Root._spriteFills[id.Value - 1];

    /// <summary>Flattened path vertices in scaled pixels, shared by all paths.</summary>
    public PooledList<Vector2> PathVertices { get; } = new();

    /// <summary>Contour end offsets (relative to each path's vertex start).</summary>
    public PooledList<int> PathContourEnds { get; } = new();

    public int Count =>
        Shadows.Count + Quads.Count + Paths.Count + Underlines.Count + MonochromeSprites.Count + SubpixelSprites.Count + PolychromeSprites.Count
        + Effects.Count + Backdrops.Count;

    /// <summary>How many paint operations were recorded: a position to replay from (GPUI's <c>Scene::len</c>).</summary>
    public int PaintOperationCount => _operations.Count;

    public void Clear()
    {
        // Primitive lists keep their stale entries' references (gradient tables and filters: small immutable objects)
        // until overwritten: each primitive is in three lists, and clearing them (megabytes for a frame of 10k glyphs)
        // was a visible share of every frame.
        _operations.Clear();
        _opShadows.ClearRetainingReferences();
        _opQuads.ClearRetainingReferences();
        _opPaths.ClearRetainingReferences();
        _opUnderlines.ClearRetainingReferences();
        _opMonochromeSprites.ClearRetainingReferences();
        _opSubpixelSprites.ClearRetainingReferences();
        _opPolychromeSprites.ClearRetainingReferences();
        _opBackdrops.ClearRetainingReferences();
        _opEffects.ClearRetainingReferences();
        foreach (EffectLayer layer in _effectLayers)
        {
            layer.Content.Clear();
            layer.Mask?.Clear();
            layer.HasMask = false;
            layer.MaskOpen = false;
            _effectLayerPool.Push(layer);
        }
        _effectLayers.Clear();
        _effectStack.Clear();
        _contentBounds = default;
        _primitiveBounds.Clear();
        _layerStack.Clear();
        _layers.Clear();
        _layerRuns.Clear();
        _layerPrimitives.Clear();
        ClearLayerStaging();
        Shadows.ClearRetainingReferences();
        Quads.ClearRetainingReferences();
        Paths.ClearRetainingReferences();
        Underlines.ClearRetainingReferences();
        MonochromeSprites.ClearRetainingReferences();
        SubpixelSprites.ClearRetainingReferences();
        PolychromeSprites.ClearRetainingReferences();
        Effects.ClearRetainingReferences();
        Backdrops.ClearRetainingReferences();
        NativeViews.Clear();
        _spriteFills.Clear();
        PathVertices.Clear();
        PathContourEnds.Clear();
    }

    private void ClearLayerStaging()
    {
        _layerShadows.ClearRetainingReferences();
        _layerQuads.ClearRetainingReferences();
        _layerPaths.ClearRetainingReferences();
        _layerUnderlines.ClearRetainingReferences();
        _layerMonochromeSprites.ClearRetainingReferences();
        _layerSubpixelSprites.ClearRetainingReferences();
        _layerPolychromeSprites.ClearRetainingReferences();
        _layerEffects.ClearRetainingReferences();
        _layerBackdrops.ClearRetainingReferences();
    }

    /// <summary>
    /// The greatest kind whose topmost overlapped primitive a primitive of
    /// <paramref name="kind"/> may share a draw order with.
    /// </summary>
    /// <remarks>
    /// Overlapping primitives are drawn in paint order. But, to improve batching, primitives that
    /// share a draw order are drawn by kind, then by atlas texture, and only then in paint order.
    /// So a primitive can only share the draw order of the topmost primitive it overlaps if that
    /// primitive's kind is at most the one returned here. Otherwise, it needs a new draw order.
    /// </remarks>
    internal static PrimitiveKind MaxSharedKind(PrimitiveKind kind) => kind switch
    {
        PrimitiveKind.MonochromeSprite => PrimitiveKind.Underline,
        PrimitiveKind.SubpixelSprite => PrimitiveKind.MonochromeSprite,
        PrimitiveKind.PolychromeSprite => PrimitiveKind.SubpixelSprite,
        // Port-only: drawn after whatever they overlap at the same order (they read or cover it as a whole).
        PrimitiveKind.Effect => PrimitiveKind.PolychromeSprite,
        PrimitiveKind.Backdrop => PrimitiveKind.Effect,
        PrimitiveKind.Shadow or PrimitiveKind.Quad or PrimitiveKind.Path or PrimitiveKind.Underline => kind,
    };

    public void PushLayer()
    {
        _operations.Add((PaintOperationKind.PushLayer, 0));
        Target.PushLayerCore();
    }

    private void PushLayerCore()
    {
        _layerStack.Add(_layers.Count);
        _layers.Add(new Layer
        {
            Bounds = default,
            MaxKind = PrimitiveKind.Shadow,
            // GPUI starts at its greatest kind (`NativeView`); every recorded primitive lowers it.
            MaxSharedKind = PrimitiveKind.Backdrop,
            FirstRun = -1,
            LastRun = -1,
        });
    }

    public void PopLayer()
    {
        Scene target = Target;
        if (target._layerStack.Count == 0)
        {
            throw new InvalidOperationException("Unbalanced scene layers.");
        }
        _operations.Add((PaintOperationKind.PopLayer, 0));
        target.PopLayerCore();
    }

    private void PopLayerCore()
    {
        _layerStack.RemoveLast();
        if (_layerStack.Count == 0)
        {
            for (int i = 0; i < _layers.Count; i++)
            {
                InsertLayer(_layers[i]);
            }
            _layers.Clear();
            _layerRuns.Clear();
            _layerPrimitives.Clear();
            ClearLayerStaging();
        }
    }

    private void InsertLayer(in Layer layer)
    {
        if (layer.FirstRun < 0)
        {
            return;
        }
        DrawOrder order = new(_primitiveBounds.Insert(layer.Bounds, layer.MaxKind, layer.MaxSharedKind));
        for (int run = layer.FirstRun; run >= 0; run = _layerRuns[run].Next)
        {
            for (int i = _layerRuns[run].Start; i < _layerRuns[run].End; i++)
            {
                (PrimitiveKind kind, int index) = _layerPrimitives[i];
                switch (kind)
                {
                    case PrimitiveKind.Shadow: Push(Shadows, _layerShadows[index], order); break;
                    case PrimitiveKind.Quad: Push(Quads, _layerQuads[index], order); break;
                    case PrimitiveKind.Path: Push(Paths, _layerPaths[index], order); break;
                    case PrimitiveKind.Underline: Push(Underlines, _layerUnderlines[index], order); break;
                    case PrimitiveKind.MonochromeSprite: Push(MonochromeSprites, _layerMonochromeSprites[index], order); break;
                    case PrimitiveKind.SubpixelSprite: Push(SubpixelSprites, _layerSubpixelSprites[index], order); break;
                    case PrimitiveKind.PolychromeSprite: Push(PolychromeSprites, _layerPolychromeSprites[index], order); break;
                    case PrimitiveKind.Effect: Push(Effects, _layerEffects[index], order); break;
                    case PrimitiveKind.Backdrop: Push(Backdrops, _layerBackdrops[index], order); break;
                }
            }
        }
    }

    private static void Push<T>(PooledList<T> list, in T primitive, DrawOrder order) where T : struct, IOrderedPrimitive
    {
        ref T slot = ref list.AddRef();
        slot = primitive;
        slot.Order = order;
    }

    /// <summary>
    /// Assigns <paramref name="primitive"/> a draw order and adds it to <paramref name="list"/>,
    /// or stages it in <paramref name="staging"/> while a layer is open (GPUI's
    /// <c>try_insert_primitive</c>).
    /// </summary>
    private void InsertPrimitive<T>(in T primitive, PrimitiveKind kind, in Bounds<ScaledPixels> clippedBounds, PooledList<T> list, PooledList<T> staging)
        where T : struct, IOrderedPrimitive
    {
        if (_root is not null)
        {
            _contentBounds = Join(_contentBounds, clippedBounds);
        }
        if (_layerStack.Count > 0)
        {
            ref Layer layer = ref _layers[_layerStack[_layerStack.Count - 1]];
            layer.Bounds = Join(layer.Bounds, clippedBounds);
            layer.MaxKind = kind > layer.MaxKind ? kind : layer.MaxKind;
            PrimitiveKind shared = MaxSharedKind(kind);
            layer.MaxSharedKind = shared < layer.MaxSharedKind ? shared : layer.MaxSharedKind;
            int index = _layerPrimitives.Count;
            _layerPrimitives.Add((kind, staging.Count));
            staging.Add(primitive);
            if (layer.LastRun >= 0 && _layerRuns[layer.LastRun].End == index)
            {
                _layerRuns[layer.LastRun].End++;
            }
            else
            {
                int run = _layerRuns.Count;
                _layerRuns.Add(new LayerRun { Start = index, End = index + 1, Next = -1 });
                if (layer.LastRun >= 0)
                {
                    _layerRuns[layer.LastRun].Next = run;
                }
                else
                {
                    layer.FirstRun = run;
                }
                layer.LastRun = run;
            }
        }
        else
        {
            DrawOrder order = new(_primitiveBounds.Insert(clippedBounds, kind, MaxSharedKind(kind)));
            Push(list, primitive, order);
        }
    }

    /// <summary>GPUI's <c>Bounds::join</c>: the union, ignoring empty bounds.</summary>
    private static Bounds<ScaledPixels> Join(Bounds<ScaledPixels> a, Bounds<ScaledPixels> b) =>
        a.IsEmpty ? b : b.IsEmpty ? a : a.Union(b);

    /// <summary>
    /// The primitive's bounds after its transformation, clipped to its content mask, or
    /// <c>false</c> when nothing of it is visible.
    /// </summary>
    /// <remarks>
    /// Takes its arguments by reference and spells out <see cref="Bounds{T}.Intersect"/> on floats
    /// for the untransformed case: copying the primitives' fields through the generic geometry made
    /// the JIT spill and reload them, which stalled store forwarding on every primitive.
    /// </remarks>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TryClip(in Bounds<ScaledPixels> bounds, in TransformationMatrix transformation, in ContentMask<ScaledPixels> mask, out Bounds<ScaledPixels> clipped)
    {
        if (!IsUnit(transformation))
        {
            clipped = transformation.TransformBounds(bounds).Intersect(mask.Bounds);
            return !clipped.IsEmpty;
        }
        return TryClipUntransformed(bounds, mask, out clipped);
    }

    /// <summary><see cref="TransformationMatrix.IsUnit"/>, compared field by field (identical for these constants).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool IsUnit(in TransformationMatrix t) =>
        t.M00 == 1f && t.M01 == 0f && t.M10 == 0f && t.M11 == 1f && t.Tx == 0f && t.Ty == 0f;

    /// <summary>
    /// <c>bounds.Intersect(mask.Bounds)</c> and <c>!IsEmpty</c>, with the same comparisons in the same
    /// order (so NaN and signed zeros come out the same).
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool TryClipUntransformed(in Bounds<ScaledPixels> bounds, in ContentMask<ScaledPixels> mask, out Bounds<ScaledPixels> clipped)
    {
        Bounds<ScaledPixels> m = mask.Bounds;
        float x = bounds.Origin.X.Value, y = bounds.Origin.Y.Value;
        float mx = m.Origin.X.Value, my = m.Origin.Y.Value;
        float right = x + bounds.Size.Width.Value, bottom = y + bounds.Size.Height.Value;
        float maskRight = mx + m.Size.Width.Value, maskBottom = my + m.Size.Height.Value;
        // Origin.Max(other.Origin)
        float left = x > mx ? x : mx;
        float top = y > my ? y : my;
        // BottomRight.Min(other.BottomRight).Max(upperLeft)
        float lowerX = right < maskRight ? right : maskRight;
        float lowerY = bottom < maskBottom ? bottom : maskBottom;
        lowerX = lowerX > left ? lowerX : left;
        lowerY = lowerY > top ? lowerY : top;
        float width = lowerX - left, height = lowerY - top;
        clipped = new(new(new(left), new(top)), new(new(width), new(height)));
        return !(width <= 0f || height <= 0f);
    }

    /// <summary>Port-only: the bounds of a rigidly transformed primitive, clipped to its mask.</summary>
    private static bool TryClip(in Bounds<ScaledPixels> bounds, in RigidTransform transform, in ContentMask<ScaledPixels> mask, out Bounds<ScaledPixels> clipped)
    {
        if (transform.IsIdentity)
        {
            return TryClipUntransformed(bounds, mask, out clipped);
        }
        clipped = transform.TransformBounds(bounds).Intersect(mask.Bounds);
        return !clipped.IsEmpty;
    }

    public void Insert(in Shadow shadow)
    {
        if (TryClip(shadow.Bounds, shadow.Transform, shadow.ContentMask, out Bounds<ScaledPixels> clipped))
        {
            Log(_opShadows, shadow, PaintOperationKind.Shadow);
            Scene target = Target;
            target.InsertPrimitive(shadow, PrimitiveKind.Shadow, clipped, target.Shadows, target._layerShadows);
        }
    }

    public void Insert(in Quad quad)
    {
        if (TryClip(quad.Bounds, quad.Transform, quad.ContentMask, out Bounds<ScaledPixels> clipped))
        {
            Log(_opQuads, quad, PaintOperationKind.Quad);
            Scene target = Target;
            target.InsertPrimitive(quad, PrimitiveKind.Quad, clipped, target.Quads, target._layerQuads);
        }
    }

    public void Insert(in Underline underline)
    {
        if (TryClip(underline.Bounds, underline.Transform, underline.ContentMask, out Bounds<ScaledPixels> clipped))
        {
            Log(_opUnderlines, underline, PaintOperationKind.Underline);
            Scene target = Target;
            target.InsertPrimitive(underline, PrimitiveKind.Underline, clipped, target.Underlines, target._layerUnderlines);
        }
    }

    public void Insert(in MonochromeSprite sprite)
    {
        if (TryClip(sprite.Bounds, sprite.Transformation, sprite.ContentMask, out Bounds<ScaledPixels> clipped))
        {
            Log(_opMonochromeSprites, sprite, PaintOperationKind.MonochromeSprite);
            Scene target = Target;
            target.InsertPrimitive(sprite, PrimitiveKind.MonochromeSprite, clipped, target.MonochromeSprites, target._layerMonochromeSprites);
        }
    }

    public void Insert(in SubpixelSprite sprite)
    {
        if (TryClip(sprite.Bounds, sprite.Transformation, sprite.ContentMask, out Bounds<ScaledPixels> clipped))
        {
            Log(_opSubpixelSprites, sprite, PaintOperationKind.SubpixelSprite);
            Scene target = Target;
            target.InsertPrimitive(sprite, PrimitiveKind.SubpixelSprite, clipped, target.SubpixelSprites, target._layerSubpixelSprites);
        }
    }

    public void Insert(in PolychromeSprite sprite)
    {
        if (TryClip(sprite.Bounds, sprite.Transform, sprite.ContentMask, out Bounds<ScaledPixels> clipped))
        {
            Log(_opPolychromeSprites, sprite, PaintOperationKind.PolychromeSprite);
            Scene target = Target;
            target.InsertPrimitive(sprite, PrimitiveKind.PolychromeSprite, clipped, target.PolychromeSprites, target._layerPolychromeSprites);
        }
    }

    /// <summary>Inserts a path whose contours (closed polylines in scaled pixels) are given.</summary>
    public void InsertPath(ReadOnlySpan<Vector2> vertices, ReadOnlySpan<int> contourEnds, Background color, FillRule fillRule, ContentMask<ScaledPixels> contentMask)
    {
        if (vertices.Length < 3)
        {
            return;
        }
        Vector2 min = vertices[0];
        Vector2 max = vertices[0];
        foreach (Vector2 v in vertices)
        {
            min = Vector2.Min(min, v);
            max = Vector2.Max(max, v);
        }
        var bounds = Bounds<ScaledPixels>.FromCorners(new(new(min.X), new(min.Y)), new(new(max.X), new(max.Y)));
        if (!TryClipUntransformed(bounds, contentMask, out Bounds<ScaledPixels> clipped))
        {
            return;
        }
        var path = new PaintedPath
        {
            Bounds = bounds,
            ContentMask = contentMask,
            Color = color,
            FillRule = fillRule,
            VertexStart = PathVertices.Count,
            VertexCount = vertices.Length,
            ContourStart = PathContourEnds.Count,
            ContourCount = contourEnds.Length,
        };
        // The log's copy of the outline stays here even when the path goes to an effect layer's content.
        PathVertices.AddRange(vertices);
        PathContourEnds.AddRange(contourEnds);
        Log(_opPaths, path, PaintOperationKind.Path);
        Scene target = Target;
        if (target != this)
        {
            path.VertexStart = target.PathVertices.Count;
            path.ContourStart = target.PathContourEnds.Count;
            target.PathVertices.AddRange(vertices);
            target.PathContourEnds.AddRange(contourEnds);
        }
        target.InsertPrimitive(path, PrimitiveKind.Path, clipped, target.Paths, target._layerPaths);
    }

    /// <summary>Port-only: a backdrop filter (CSS <c>backdrop-filter</c>) over what's drawn so far.</summary>
    public void Insert(in BackdropFilter backdrop)
    {
        if (TryClipUntransformed(backdrop.Bounds, backdrop.ContentMask, out Bounds<ScaledPixels> clipped))
        {
            Log(_opBackdrops, backdrop, PaintOperationKind.Backdrop);
            Scene target = Target;
            target.InsertPrimitive(backdrop, PrimitiveKind.Backdrop, clipped, target.Backdrops, target._layerBackdrops);
        }
    }

    /// <summary>
    /// Port-only: opens an effect layer (CSS <c>filter</c>): until <see cref="PopEffect"/>, primitives are drawn offscreen
    /// into its own scene, which is then filtered and composited here as one <see cref="EffectComposite"/>.
    /// </summary>
    public void PushEffect(in EffectParams effect)
    {
        _operations.Add((PaintOperationKind.PushEffect, _opEffects.Count));
        _opEffects.Add(effect);
        EffectLayer layer = _effectLayerPool.Count > 0 ? _effectLayerPool.Pop() : new EffectLayer(this);
        layer.Filter = effect.Filter;
        layer.Scale = effect.Scale;
        layer.ContentMask = effect.ContentMask;
        layer.Bounds = default;
        layer.HasMask = false;
        layer.MaskOpen = false;
        _effectStack.Add(_effectLayers.Count);
        _effectLayers.Add(layer);
    }

    /// <summary>
    /// Port-only CSS <c>mask-image</c>: until <see cref="EndEffectMask"/>, primitives paint the innermost effect layer's
    /// mask (<see cref="EffectLayer.Mask"/>), whose alpha the layer's content is multiplied by.
    /// </summary>
    public void BeginEffectMask()
    {
        if (_effectStack.Count == 0)
        {
            throw new InvalidOperationException("BeginEffectMask outside an effect layer.");
        }
        EffectLayer layer = _effectLayers[_effectStack[_effectStack.Count - 1]];
        if (layer.MaskOpen)
        {
            throw new InvalidOperationException("The effect layer's mask is already open.");
        }
        _operations.Add((PaintOperationKind.BeginMask, 0));
        layer.Mask ??= new Scene(this);
        layer.HasMask = true;
        layer.MaskOpen = true;
    }

    /// <summary>Port-only: ends the mask <see cref="BeginEffectMask"/> opened.</summary>
    public void EndEffectMask()
    {
        EffectLayer? layer = _effectStack.Count > 0 ? _effectLayers[_effectStack[_effectStack.Count - 1]] : null;
        if (layer is not { MaskOpen: true } || layer.Mask!._layerStack.Count != 0)
        {
            throw new InvalidOperationException("EndEffectMask without BeginEffectMask.");
        }
        _operations.Add((PaintOperationKind.EndMask, 0));
        layer.MaskOpen = false;
    }

    /// <summary>Port-only: closes the innermost effect layer and composites it into the scene it was opened in.</summary>
    public void PopEffect()
    {
        if (_effectStack.Count == 0)
        {
            throw new InvalidOperationException("Unbalanced effect layers.");
        }
        int index = _effectStack[_effectStack.Count - 1];
        EffectLayer layer = _effectLayers[index];
        if (layer.Content._layerStack.Count != 0 || layer.MaskOpen)
        {
            throw new InvalidOperationException("Unbalanced scene layers inside an effect layer.");
        }
        _operations.Add((PaintOperationKind.PopEffect, 0));
        _effectStack.RemoveLast();
        Bounds<ScaledPixels> content = layer.Content._contentBounds;
        if (content.IsEmpty)
        {
            return;
        }
        Edges<float> outset = layer.Filter?.Outset(layer.Scale) ?? default;
        // Whole device pixels around the content and how far the filter spreads it.
        float left = MathF.Floor(content.Left.Value - outset.Left), top = MathF.Floor(content.Top.Value - outset.Top);
        float right = MathF.Ceiling(content.Right.Value + outset.Right), bottom = MathF.Ceiling(content.Bottom.Value + outset.Bottom);
        var output = Bounds<ScaledPixels>.FromCorners(new(new(left), new(top)), new(new(right), new(bottom)));
        if (!TryClipUntransformed(output, layer.ContentMask, out Bounds<ScaledPixels> clipped))
        {
            return;
        }
        // Only what the parent's clip shows is drawn (and filtered): whole pixels of it.
        layer.Bounds = Bounds<ScaledPixels>.FromCorners(
            new(new(MathF.Floor(clipped.Left.Value)), new(MathF.Floor(clipped.Top.Value))),
            new(new(MathF.Ceiling(clipped.Right.Value)), new(MathF.Ceiling(clipped.Bottom.Value))));
        var composite = new EffectComposite { Layer = index, Bounds = layer.Bounds, ContentMask = layer.ContentMask };
        Scene target = Target;
        target.InsertPrimitive(composite, PrimitiveKind.Effect, clipped, target.Effects, target._layerEffects);
    }

    private void Log<T>(PooledList<T> list, in T primitive, PaintOperationKind kind) where T : struct
    {
        _operations.Add((kind, list.Count));
        list.Add(primitive);
    }

    /// <summary>
    /// Re-inserts paint operations <paramref name="start"/>..<paramref name="end"/> of
    /// <paramref name="previous"/> (the last frame's scene) into this scene, assigning fresh draw
    /// orders. Port of GPUI's <c>Scene::replay</c>, used when a cached view reuses its paint.
    /// <paramref name="previous"/> may be this scene: a range painted earlier in the frame is re-inserted.
    /// </summary>
    public void Replay(Scene previous, int start, int end)
    {
        bool own = ReferenceEquals(previous, this);
        for (int i = start; i < end; i++)
        {
            (PaintOperationKind kind, int index) = previous._operations[i];
            switch (kind)
            {
                case PaintOperationKind.Shadow: Insert(previous._opShadows[index]); break;
                case PaintOperationKind.Quad: Insert(previous._opQuads[index]); break;
                case PaintOperationKind.Underline: Insert(previous._opUnderlines[index]); break;
                case PaintOperationKind.MonochromeSprite:
                {
                    ref readonly MonochromeSprite sprite = ref previous._opMonochromeSprites[index];
                    if (sprite.Fill.IsNone)
                    {
                        Insert(sprite);
                    }
                    else
                    {
                        ReplayFilled(previous, sprite);
                    }
                    break;
                }
                case PaintOperationKind.SubpixelSprite: Insert(previous._opSubpixelSprites[index]); break;
                case PaintOperationKind.PolychromeSprite: Insert(previous._opPolychromeSprites[index]); break;
                case PaintOperationKind.Path:
                {
                    PaintedPath path = previous._opPaths[index];
                    ReadOnlySpan<Vector2> vertices = previous.PathVertices.AsReadOnlySpan().Slice(path.VertexStart, path.VertexCount);
                    ReadOnlySpan<int> contours = previous.PathContourEnds.AsReadOnlySpan().Slice(path.ContourStart, path.ContourCount);
                    if (own)
                    {
                        // Inserting appends to the lists the spans point into.
                        InsertPath(vertices.ToArray(), contours.ToArray(), path.Color, path.FillRule, path.ContentMask);
                    }
                    else
                    {
                        InsertPath(vertices, contours, path.Color, path.FillRule, path.ContentMask);
                    }
                    break;
                }
                case PaintOperationKind.PushLayer: PushLayer(); break;
                case PaintOperationKind.PopLayer: PopLayer(); break;
                case PaintOperationKind.Backdrop: Insert(previous._opBackdrops[index]); break;
                case PaintOperationKind.PushEffect: PushEffect(previous._opEffects[index]); break;
                case PaintOperationKind.PopEffect: PopEffect(); break;
                case PaintOperationKind.BeginMask: BeginEffectMask(); break;
                case PaintOperationKind.EndMask: EndEffectMask(); break;
            }
        }
    }

    /// <summary>Sorts primitives into paint order. Call once after painting.</summary>
    /// <summary>
    /// Drops every paint of a native view but its first (Rust's <c>keep_first_painted_native_views</c>): a reused cached
    /// view replays its record even when the view was painted earlier in the frame.
    /// </summary>
    private void KeepFirstPaintedNativeViews()
    {
        List<PaintNativeView> views = NativeViews;
        int kept = 0;
        for (int i = 0; i < views.Count; i++)
        {
            bool seen = false;
            for (int j = 0; j < kept && !seen; j++)
            {
                seen = views[j].Id == views[i].Id;
            }
            if (!seen)
            {
                views[kept++] = views[i];
            }
        }
        views.RemoveRange(kept, views.Count - kept);
    }

    public void Finish()
    {
        if (_layerStack.Count != 0 || _effectStack.Count != 0)
        {
            throw new InvalidOperationException("Unbalanced scene layers.");
        }
        foreach (EffectLayer layer in _effectLayers)
        {
            layer.Content.Finish();
            if (layer.HasMask)
            {
                layer.Mask!.Finish();
            }
        }
        KeepFirstPaintedNativeViews();
        Sort(Shadows, static (in Shadow s) => (ulong)s.Order.Value << 32);
        Sort(Quads, static (in Quad q) => (ulong)q.Order.Value << 32);
        Sort(Paths, static (in PaintedPath p) => (ulong)p.Order.Value << 32);
        Sort(Underlines, static (in Underline u) => (ulong)u.Order.Value << 32);
        Sort(MonochromeSprites, static (in MonochromeSprite s) => ((ulong)s.Order.Value << 32) | s.Tile.TextureId.Index);
        Sort(SubpixelSprites, static (in SubpixelSprite s) => ((ulong)s.Order.Value << 32) | s.Tile.TextureId.Index);
        Sort(PolychromeSprites, static (in PolychromeSprite s) => ((ulong)s.Order.Value << 32) | s.Tile.TextureId.Index);
        Sort(Effects, static (in EffectComposite e) => (ulong)e.Order.Value << 32);
        Sort(Backdrops, static (in BackdropFilter b) => (ulong)b.Order.Value << 32);
    }

    private delegate ulong KeyOf<T>(in T item);

    private void Sort<T>(PooledList<T> items, KeyOf<T> key)
    {
        Span<T> span = items.AsSpan();
        bool sorted = true;
        for (int i = 1; i < span.Length; i++)
        {
            if (key(span[i - 1]) > key(span[i]))
            {
                sorted = false;
                break;
            }
        }
        if (sorted)
        {
            return;
        }
        // Sort small keys holding each primitive's index instead of the primitives themselves, so
        // ties keep paint order (GPUI's `sort_in_place`). When the (order, minor) key and the
        // index fit in 64 bits together, which is the common case, pack them into one integer.
        ulong maxMajor = 0, maxMinor = 0;
        for (int i = 0; i < span.Length; i++)
        {
            ulong k = key(span[i]);
            maxMajor = Math.Max(maxMajor, k >> 32);
            maxMinor = Math.Max(maxMinor, k & uint.MaxValue);
        }
        int minorBits = 64 - BitOperations.LeadingZeroCount(maxMinor);
        int indexBits = 64 - BitOperations.LeadingZeroCount((ulong)span.Length - 1);
        int majorBits = 64 - BitOperations.LeadingZeroCount(maxMajor);
        _sortIndices.Clear();
        if (majorBits + minorBits + indexBits <= 64)
        {
            _packedSortKeys.Clear();
            for (int i = 0; i < span.Length; i++)
            {
                ulong k = key(span[i]);
                _packedSortKeys.Add(((((k >> 32) << minorBits) | (k & uint.MaxValue)) << indexBits) | (uint)i);
            }
            RadixSort(_packedSortKeys.AsSpan(), indexBits, indexBits + majorBits + minorBits);
            ulong indexMask = (1UL << indexBits) - 1;
            foreach (ulong packed in _packedSortKeys)
            {
                _sortIndices.Add((int)(packed & indexMask));
            }
        }
        else
        {
            _sortKeys.Clear();
            for (int i = 0; i < span.Length; i++)
            {
                _sortKeys.Add((key(span[i]), i));
            }
            _sortKeys.AsSpan().Sort();
            foreach ((ulong _, int index) in _sortKeys)
            {
                _sortIndices.Add(index);
            }
        }

        // `sources[target]` is the source index for `target`. Follow each cycle of that
        // permutation, marking visited slots by pointing them at themselves, so each primitive
        // moves once.
        Span<int> sources = _sortIndices.AsSpan();
        for (int start = 0; start < span.Length; start++)
        {
            if (sources[start] == start)
            {
                continue;
            }
            T displaced = span[start];
            int target = start;
            while (true)
            {
                int source = sources[target];
                sources[target] = target;
                if (source == start)
                {
                    span[target] = displaced;
                    break;
                }
                span[target] = span[source];
                target = source;
            }
        }
    }

    /// <summary>
    /// Sorts <paramref name="keys"/> by bits <paramref name="lowBit"/>..<paramref name="highBit"/>
    /// with a stable least-significant-digit radix sort. The bits below are the original indices,
    /// which are already ascending, so stability keeps ties in paint order.
    /// </summary>
    private void RadixSort(Span<ulong> keys, int lowBit, int highBit)
    {
        if (_radixScratch.Length < keys.Length)
        {
            _radixScratch = new ulong[Math.Max(keys.Length, _radixScratch.Length * 2)];
        }
        Span<ulong> source = keys;
        Span<ulong> destination = _radixScratch.AsSpan(0, keys.Length);
        Span<int> offsets = stackalloc int[256];
        for (int shift = lowBit; shift < highBit; shift += 8)
        {
            offsets.Clear();
            foreach (ulong key in source)
            {
                offsets[(int)((key >> shift) & 0xff)]++;
            }
            int total = 0;
            for (int digit = 0; digit < 256; digit++)
            {
                int count = offsets[digit];
                offsets[digit] = total;
                total += count;
            }
            foreach (ulong key in source)
            {
                destination[offsets[(int)((key >> shift) & 0xff)]++] = key;
            }
            Span<ulong> swap = source;
            source = destination;
            destination = swap;
        }
        if (source != keys)
        {
            source.CopyTo(keys);
        }
    }

    /// <summary>Enumerates batches in paint order without allocating.</summary>
    public BatchEnumerator Batches() => new(this);

    public struct BatchEnumerator
    {
        private readonly Scene _scene;
        private int _shadow, _quad, _path, _underline, _mono, _subpixel, _poly, _effect, _backdrop;

        internal BatchEnumerator(Scene scene)
        {
            _scene = scene;
            Current = default;
        }

        public PrimitiveBatch Current { get; private set; }

        public readonly BatchEnumerator GetEnumerator() => this;

        public bool MoveNext()
        {
            Scene s = _scene;
            // GPUI sorts each kind's next (order, kind), with exhausted kinds at u32::MAX, and
            // batches the first kind while its primitives stay below the second.
            Span<uint> orders =
            [
                _shadow < s.Shadows.Count ? s.Shadows[_shadow].Order.Value : uint.MaxValue,
                _quad < s.Quads.Count ? s.Quads[_quad].Order.Value : uint.MaxValue,
                _path < s.Paths.Count ? s.Paths[_path].Order.Value : uint.MaxValue,
                _underline < s.Underlines.Count ? s.Underlines[_underline].Order.Value : uint.MaxValue,
                _mono < s.MonochromeSprites.Count ? s.MonochromeSprites[_mono].Order.Value : uint.MaxValue,
                _subpixel < s.SubpixelSprites.Count ? s.SubpixelSprites[_subpixel].Order.Value : uint.MaxValue,
                _poly < s.PolychromeSprites.Count ? s.PolychromeSprites[_poly].Order.Value : uint.MaxValue,
                _effect < s.Effects.Count ? s.Effects[_effect].Order.Value : uint.MaxValue,
                _backdrop < s.Backdrops.Count ? s.Backdrops[_backdrop].Order.Value : uint.MaxValue,
            ];
            bool any = _shadow < s.Shadows.Count || _quad < s.Quads.Count || _path < s.Paths.Count || _underline < s.Underlines.Count
                || _mono < s.MonochromeSprites.Count || _subpixel < s.SubpixelSprites.Count || _poly < s.PolychromeSprites.Count
                || _effect < s.Effects.Count || _backdrop < s.Backdrops.Count;
            if (!any)
            {
                return false;
            }

            // Kinds are indexed in ascending kind order, so strict `<` breaks ties by kind.
            int first = 0;
            for (int k = 1; k < orders.Length; k++)
            {
                if (orders[k] < orders[first])
                {
                    first = k;
                }
            }
            int second = first == 0 ? 1 : 0;
            for (int k = second + 1; k < orders.Length; k++)
            {
                if (k != first && orders[k] < orders[second])
                {
                    second = k;
                }
            }
            var kind = (PrimitiveKind)first;
            var limit = new BatchLimit(orders[second], (PrimitiveKind)second);
            Current = kind switch
            {
                PrimitiveKind.Shadow => Take(s.Shadows, ref _shadow, limit, kind, static (in Shadow x) => x.Order.Value, null),
                PrimitiveKind.Quad => Take(s.Quads, ref _quad, limit, kind, static (in Quad x) => x.Order.Value, null),
                PrimitiveKind.Path => Take(s.Paths, ref _path, limit, kind, static (in PaintedPath x) => x.Order.Value, null),
                PrimitiveKind.Underline => Take(s.Underlines, ref _underline, limit, kind, static (in Underline x) => x.Order.Value, null),
                PrimitiveKind.MonochromeSprite => Take(s.MonochromeSprites, ref _mono, limit, kind, static (in MonochromeSprite x) => x.Order.Value, static (in MonochromeSprite x) => x.Tile.TextureId),
                PrimitiveKind.SubpixelSprite => Take(s.SubpixelSprites, ref _subpixel, limit, kind, static (in SubpixelSprite x) => x.Order.Value, static (in SubpixelSprite x) => x.Tile.TextureId),
                PrimitiveKind.PolychromeSprite => Take(s.PolychromeSprites, ref _poly, limit, kind, static (in PolychromeSprite x) => x.Order.Value, static (in PolychromeSprite x) => x.Tile.TextureId),
                PrimitiveKind.Effect => Take(s.Effects, ref _effect, limit, kind, static (in EffectComposite x) => x.Order.Value, null),
                PrimitiveKind.Backdrop => Take(s.Backdrops, ref _backdrop, limit, kind, static (in BackdropFilter x) => x.Order.Value, null),
            };
            return true;
        }

        /// <summary>The (order, kind) of the next primitive of any other kind.</summary>
        private readonly record struct BatchLimit(uint Order, PrimitiveKind Kind)
        {
            /// <summary>Whether a primitive of <paramref name="kind"/> at <paramref name="order"/> is drawn before this.</summary>
            public bool DrawsBefore(uint order, PrimitiveKind kind) => order < Order || (order == Order && kind < Kind);
        }

        private delegate uint OrderOf<T>(in T item);

        private delegate AtlasTextureId TextureOf<T>(in T item);

        private static PrimitiveBatch Take<T>(PooledList<T> list, ref int cursor, BatchLimit limit, PrimitiveKind kind, OrderOf<T> order, TextureOf<T>? texture)
        {
            int start = cursor;
            AtlasTextureId textureId = texture is null ? default : texture(list[start]);
            int end = start + 1;
            while (end < list.Count && limit.DrawsBefore(order(list[end]), kind) && (texture is null || texture(list[end]) == textureId))
            {
                end++;
            }
            cursor = end;
            return new PrimitiveBatch(kind, start, end - start, textureId);
        }
    }
}
