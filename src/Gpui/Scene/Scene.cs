using System.Numerics;
using Gpui.Util.Pooling;

namespace Gpui;

/// <summary>A contiguous run of primitives of one kind, in paint order.</summary>
public readonly record struct PrimitiveBatch(PrimitiveKind Kind, int Start, int Count, AtlasTextureId TextureId);

/// <summary>
/// Everything painted in one frame, grouped by primitive kind and sorted by draw order so a
/// renderer can draw each run with one pipeline. Buffers are reused frame to frame.
/// </summary>
/// <remarks>
/// TODO(port): the Rust scene assigns draw orders with a bounds tree so that non-overlapping
/// primitives share an order and batch together. This port currently assigns a strictly
/// increasing order, which is always correct but batches less.
/// </remarks>
public sealed class Scene
{
    private uint _nextOrder;
    private int _layerDepth;
    private readonly PooledList<(ulong Key, int Index)> _sortKeys = new();

    public PooledList<Shadow> Shadows { get; } = new();
    public PooledList<Quad> Quads { get; } = new();
    public PooledList<PaintedPath> Paths { get; } = new();
    public PooledList<Underline> Underlines { get; } = new();
    public PooledList<MonochromeSprite> MonochromeSprites { get; } = new();
    public PooledList<SubpixelSprite> SubpixelSprites { get; } = new();
    public PooledList<PolychromeSprite> PolychromeSprites { get; } = new();

    /// <summary>Flattened path vertices in scaled pixels, shared by all paths.</summary>
    public PooledList<Vector2> PathVertices { get; } = new();

    /// <summary>Contour end offsets (relative to each path's vertex start).</summary>
    public PooledList<int> PathContourEnds { get; } = new();

    public int Count =>
        Shadows.Count + Quads.Count + Paths.Count + Underlines.Count + MonochromeSprites.Count + SubpixelSprites.Count + PolychromeSprites.Count;

    public void Clear()
    {
        _nextOrder = 0;
        _layerDepth = 0;
        Shadows.Clear();
        Quads.Clear();
        Paths.Clear();
        Underlines.Clear();
        MonochromeSprites.Clear();
        SubpixelSprites.Clear();
        PolychromeSprites.Clear();
        PathVertices.Clear();
        PathContourEnds.Clear();
    }

    public void PushLayer() => _layerDepth++;

    public void PopLayer()
    {
        if (_layerDepth == 0)
        {
            throw new InvalidOperationException("Unbalanced scene layers.");
        }
        _layerDepth--;
    }

    private DrawOrder NextOrder() => new(_nextOrder++);

    public void Insert(Shadow shadow)
    {
        if (Clipped(shadow.Bounds, shadow.ContentMask))
        {
            return;
        }
        shadow.Order = NextOrder();
        Shadows.Add(shadow);
    }

    public void Insert(Quad quad)
    {
        if (Clipped(quad.Bounds, quad.ContentMask))
        {
            return;
        }
        quad.Order = NextOrder();
        Quads.Add(quad);
    }

    public void Insert(Underline underline)
    {
        if (Clipped(underline.Bounds, underline.ContentMask))
        {
            return;
        }
        underline.Order = NextOrder();
        Underlines.Add(underline);
    }

    public void Insert(MonochromeSprite sprite)
    {
        if (sprite.Transformation.IsUnit && Clipped(sprite.Bounds, sprite.ContentMask))
        {
            return;
        }
        sprite.Order = NextOrder();
        MonochromeSprites.Add(sprite);
    }

    public void Insert(SubpixelSprite sprite)
    {
        if (sprite.Transformation.IsUnit && Clipped(sprite.Bounds, sprite.ContentMask))
        {
            return;
        }
        sprite.Order = NextOrder();
        SubpixelSprites.Add(sprite);
    }

    public void Insert(PolychromeSprite sprite)
    {
        if (Clipped(sprite.Bounds, sprite.ContentMask))
        {
            return;
        }
        sprite.Order = NextOrder();
        PolychromeSprites.Add(sprite);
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
        if (Clipped(bounds, contentMask))
        {
            return;
        }
        var path = new PaintedPath
        {
            Order = NextOrder(),
            Bounds = bounds,
            ContentMask = contentMask,
            Color = color,
            FillRule = fillRule,
            VertexStart = PathVertices.Count,
            VertexCount = vertices.Length,
            ContourStart = PathContourEnds.Count,
            ContourCount = contourEnds.Length,
        };
        PathVertices.AddRange(vertices);
        PathContourEnds.AddRange(contourEnds);
        Paths.Add(path);
    }

    private static bool Clipped(Bounds<ScaledPixels> bounds, ContentMask<ScaledPixels> mask) =>
        bounds.Intersect(mask.Bounds).IsEmpty;

    /// <summary>Sorts primitives into paint order. Call once after painting.</summary>
    public void Finish()
    {
        if (_layerDepth != 0)
        {
            throw new InvalidOperationException("Unbalanced scene layers.");
        }
        Sort(Shadows, static (in Shadow s) => (ulong)s.Order.Value << 32);
        Sort(Quads, static (in Quad q) => (ulong)q.Order.Value << 32);
        Sort(Paths, static (in PaintedPath p) => (ulong)p.Order.Value << 32);
        Sort(Underlines, static (in Underline u) => (ulong)u.Order.Value << 32);
        Sort(MonochromeSprites, static (in MonochromeSprite s) => ((ulong)s.Order.Value << 32) | s.Tile.TextureId.Index);
        Sort(SubpixelSprites, static (in SubpixelSprite s) => ((ulong)s.Order.Value << 32) | s.Tile.TextureId.Index);
        Sort(PolychromeSprites, static (in PolychromeSprite s) => ((ulong)s.Order.Value << 32) | s.Tile.TextureId.Index);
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
        _sortKeys.Clear();
        for (int i = 0; i < span.Length; i++)
        {
            _sortKeys.Add((key(span[i]), i));
        }
        _sortKeys.AsSpan().Sort();
        using var scratch = new SpanOwner<T>(span.Length);
        span.CopyTo(scratch.Span);
        for (int i = 0; i < span.Length; i++)
        {
            span[i] = scratch.Span[_sortKeys[i].Index];
        }
    }

    /// <summary>Enumerates batches in paint order without allocating.</summary>
    public BatchEnumerator Batches() => new(this);

    public struct BatchEnumerator
    {
        private readonly Scene _scene;
        private int _shadow, _quad, _path, _underline, _mono, _subpixel, _poly;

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
            // Pick the kind whose next primitive has the lowest order; ties go to the earlier kind.
            PrimitiveKind kind = PrimitiveKind.Shadow;
            uint best = uint.MaxValue;
            bool any = false;
            Consider(ref any, ref best, ref kind, _shadow < s.Shadows.Count, _shadow < s.Shadows.Count ? s.Shadows[_shadow].Order.Value : 0, PrimitiveKind.Shadow);
            Consider(ref any, ref best, ref kind, _quad < s.Quads.Count, _quad < s.Quads.Count ? s.Quads[_quad].Order.Value : 0, PrimitiveKind.Quad);
            Consider(ref any, ref best, ref kind, _path < s.Paths.Count, _path < s.Paths.Count ? s.Paths[_path].Order.Value : 0, PrimitiveKind.Path);
            Consider(ref any, ref best, ref kind, _underline < s.Underlines.Count, _underline < s.Underlines.Count ? s.Underlines[_underline].Order.Value : 0, PrimitiveKind.Underline);
            Consider(ref any, ref best, ref kind, _mono < s.MonochromeSprites.Count, _mono < s.MonochromeSprites.Count ? s.MonochromeSprites[_mono].Order.Value : 0, PrimitiveKind.MonochromeSprite);
            Consider(ref any, ref best, ref kind, _subpixel < s.SubpixelSprites.Count, _subpixel < s.SubpixelSprites.Count ? s.SubpixelSprites[_subpixel].Order.Value : 0, PrimitiveKind.SubpixelSprite);
            Consider(ref any, ref best, ref kind, _poly < s.PolychromeSprites.Count, _poly < s.PolychromeSprites.Count ? s.PolychromeSprites[_poly].Order.Value : 0, PrimitiveKind.PolychromeSprite);
            if (!any)
            {
                return false;
            }

            // The batch extends while this kind's orders stay below every other kind's next order.
            uint limit = NextOrderExcluding(kind);
            Current = kind switch
            {
                PrimitiveKind.Shadow => Take(s.Shadows, ref _shadow, limit, kind, static (in Shadow x) => x.Order.Value, null),
                PrimitiveKind.Quad => Take(s.Quads, ref _quad, limit, kind, static (in Quad x) => x.Order.Value, null),
                PrimitiveKind.Path => Take(s.Paths, ref _path, limit, kind, static (in PaintedPath x) => x.Order.Value, null),
                PrimitiveKind.Underline => Take(s.Underlines, ref _underline, limit, kind, static (in Underline x) => x.Order.Value, null),
                PrimitiveKind.MonochromeSprite => Take(s.MonochromeSprites, ref _mono, limit, kind, static (in MonochromeSprite x) => x.Order.Value, static (in MonochromeSprite x) => x.Tile.TextureId),
                PrimitiveKind.SubpixelSprite => Take(s.SubpixelSprites, ref _subpixel, limit, kind, static (in SubpixelSprite x) => x.Order.Value, static (in SubpixelSprite x) => x.Tile.TextureId),
                PrimitiveKind.PolychromeSprite => Take(s.PolychromeSprites, ref _poly, limit, kind, static (in PolychromeSprite x) => x.Order.Value, static (in PolychromeSprite x) => x.Tile.TextureId),
            };
            return true;
        }

        private static void Consider(ref bool any, ref uint best, ref PrimitiveKind kind, bool has, uint order, PrimitiveKind candidate)
        {
            if (has && (!any || order < best))
            {
                any = true;
                best = order;
                kind = candidate;
            }
        }

        private readonly uint NextOrderExcluding(PrimitiveKind excluded)
        {
            Scene s = _scene;
            uint min = uint.MaxValue;
            if (excluded != PrimitiveKind.Shadow && _shadow < s.Shadows.Count) min = Math.Min(min, s.Shadows[_shadow].Order.Value);
            if (excluded != PrimitiveKind.Quad && _quad < s.Quads.Count) min = Math.Min(min, s.Quads[_quad].Order.Value);
            if (excluded != PrimitiveKind.Path && _path < s.Paths.Count) min = Math.Min(min, s.Paths[_path].Order.Value);
            if (excluded != PrimitiveKind.Underline && _underline < s.Underlines.Count) min = Math.Min(min, s.Underlines[_underline].Order.Value);
            if (excluded != PrimitiveKind.MonochromeSprite && _mono < s.MonochromeSprites.Count) min = Math.Min(min, s.MonochromeSprites[_mono].Order.Value);
            if (excluded != PrimitiveKind.SubpixelSprite && _subpixel < s.SubpixelSprites.Count) min = Math.Min(min, s.SubpixelSprites[_subpixel].Order.Value);
            if (excluded != PrimitiveKind.PolychromeSprite && _poly < s.PolychromeSprites.Count) min = Math.Min(min, s.PolychromeSprites[_poly].Order.Value);
            return min;
        }

        private delegate uint OrderOf<T>(in T item);

        private delegate AtlasTextureId TextureOf<T>(in T item);

        private static PrimitiveBatch Take<T>(PooledList<T> list, ref int cursor, uint limit, PrimitiveKind kind, OrderOf<T> order, TextureOf<T>? texture)
        {
            int start = cursor;
            AtlasTextureId textureId = texture is null ? default : texture(list[start]);
            int end = start + 1;
            while (end < list.Count && order(list[end]) < limit && (texture is null || texture(list[end]) == textureId))
            {
                end++;
            }
            cursor = end;
            return new PrimitiveBatch(kind, start, end - start, textureId);
        }
    }
}
