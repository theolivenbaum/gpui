using System.Numerics;

namespace Gpui;

// Port-only: paint-time transforms of elements and their subtrees (CSS `transform` on a div). Rust GPUI only transforms
// SVG sprites.
public sealed partial class Window
{
    private readonly List<PaintTransformState> _paintTransformStack = [];

    /// <summary>A pushed transform: the device-space matrix and its decomposition into scale, rotation and translation.</summary>
    private readonly record struct PaintTransformState(TransformationMatrix Matrix, float ScaleX, float ScaleY, RigidTransform Rigid, bool Rotated, ContentMask<ScaledPixels> OuterMask);

    /// <summary>True while painting inside <see cref="PushPaintTransform"/>.</summary>
    public bool HasPaintTransform => _paintTransformStack.Count > 0;

    /// <summary>The device-space transform applied to what is painted now (identity outside transformed elements).</summary>
    public TransformationMatrix PaintTransform => _paintTransformStack.Count > 0 ? _paintTransformStack[^1].Matrix : TransformationMatrix.Unit;

    /// <summary>
    /// Port-only: transforms everything painted until <see cref="PopPaintTransform"/> by <paramref name="transform"/>, an
    /// affine map of logical window coordinates (compose it about the element's origin, e.g. with
    /// <see cref="ElementTransform.ToMatrix"/>), after any transform already pushed. Returns false (nothing pushed) for
    /// the identity.
    /// <para>
    /// Limits: layout and hit testing are not transformed (like CSS transforms, layout isn't; unlike CSS, mouse events hit
    /// the untransformed bounds); skew and mirroring are approximated by scale and rotation for quads, shadows,
    /// underlines and images (paths, glyphs and SVGs take the full matrix); content masks pushed inside a rotated element
    /// clip to their rotated bounding box; deferred draws (overlays) are painted untransformed.
    /// </para>
    /// </summary>
    public bool PushPaintTransform(TransformationMatrix transform)
    {
        if (transform.IsUnit)
        {
            return false;
        }
        float s = ScaleFactor;
        // Logical → device: S · T · S⁻¹, then after the current transform.
        var device = new TransformationMatrix(transform.M00, transform.M01, transform.M10, transform.M11, transform.Tx * s, transform.Ty * s);
        ContentMask<ScaledPixels> outer = ScaledContentMask();
        TransformationMatrix matrix = PaintTransform.Compose(device);
        float sx = MathF.Sqrt((matrix.M00 * matrix.M00) + (matrix.M10 * matrix.M10));
        float det = (matrix.M00 * matrix.M11) - (matrix.M01 * matrix.M10);
        float sy = sx > 0 ? MathF.Abs(det) / sx : 0;
        float angle = MathF.Atan2(matrix.M10, matrix.M00);
        bool rotated = MathF.Abs(MathF.Sin(angle)) > 1e-6f || MathF.Cos(angle) < 0;
        _paintTransformStack.Add(new PaintTransformState(matrix, sx, sy, new RigidTransform(angle, matrix.Tx, matrix.Ty), rotated, outer));
        // Masks pushed inside start from the outer mask mapped back into the untransformed space.
        Bounds<Pixels> logicalOuter = InverseBoundsLogical(matrix, outer.Bounds);
        _contentMaskStack.Add(new ContentMask<Pixels>(logicalOuter));
        return true;
    }

    /// <summary>Ends the transform of the last <see cref="PushPaintTransform"/> that returned true.</summary>
    public void PopPaintTransform()
    {
        _paintTransformStack.RemoveAt(_paintTransformStack.Count - 1);
        _contentMaskStack.RemoveAt(_contentMaskStack.Count - 1);
    }

    /// <summary>Paints <paramref name="body"/> transformed by <paramref name="transform"/> (see <see cref="PushPaintTransform"/>).</summary>
    public void WithPaintTransform(TransformationMatrix transform, Action body)
    {
        bool pushed = PushPaintTransform(transform);
        try
        {
            body();
        }
        finally
        {
            if (pushed)
            {
                PopPaintTransform();
            }
        }
    }

    private Bounds<Pixels> InverseBoundsLogical(TransformationMatrix m, Bounds<ScaledPixels> device)
    {
        float det = (m.M00 * m.M11) - (m.M01 * m.M10);
        if (MathF.Abs(det) < 1e-12f)
        {
            return new Bounds<Pixels>(default, ViewportSize);
        }
        float i00 = m.M11 / det, i01 = -m.M01 / det, i10 = -m.M10 / det, i11 = m.M00 / det;
        var inverse = new TransformationMatrix(i00, i01, i10, i11, -((i00 * m.Tx) + (i01 * m.Ty)), -((i10 * m.Tx) + (i11 * m.Ty)));
        Bounds<ScaledPixels> back = inverse.TransformBounds(device);
        float s = ScaleFactor;
        return new Bounds<Pixels>(new Point<Pixels>(back.Origin.X.Value / s, back.Origin.Y.Value / s), new Size<Pixels>(back.Size.Width.Value / s, back.Size.Height.Value / s));
    }

    /// <summary>The current content mask in window device pixels, under the current transform: its bounding box.</summary>
    private ContentMask<ScaledPixels> TransformedContentMask(ContentMask<ScaledPixels> untransformed)
    {
        PaintTransformState state = _paintTransformStack[^1];
        return new ContentMask<ScaledPixels>(state.Matrix.TransformBounds(untransformed.Bounds).Intersect(state.OuterMask.Bounds));
    }

    private Bounds<ScaledPixels> ScaleForTransform(in PaintTransformState t, Bounds<ScaledPixels> b)
    {
        if (!t.Rotated)
        {
            // Axis-aligned: the whole transform goes into the geometry.
            return t.Matrix.TransformBounds(b);
        }
        return new Bounds<ScaledPixels>(
            new Point<ScaledPixels>(new(b.Origin.X.Value * t.ScaleX), new(b.Origin.Y.Value * t.ScaleY)),
            new Size<ScaledPixels>(new(b.Size.Width.Value * t.ScaleX), new(b.Size.Height.Value * t.ScaleY)));
    }

    private static Corners<ScaledPixels> ScaleRadii(in PaintTransformState t, Corners<ScaledPixels> r)
    {
        float k = (t.ScaleX + t.ScaleY) / 2;
        return new(new(r.TopLeft.Value * k), new(r.TopRight.Value * k), new(r.BottomRight.Value * k), new(r.BottomLeft.Value * k));
    }

    private void InsertQuad(in Quad quad)
    {
        if (_paintTransformStack.Count == 0)
        {
            Scene.Insert(quad);
            return;
        }
        PaintTransformState t = _paintTransformStack[^1];
        Quad q = quad;
        q.Bounds = ScaleForTransform(t, q.Bounds);
        q.CornerRadii = ScaleRadii(t, q.CornerRadii);
        Edges<ScaledPixels> w = q.BorderWidths;
        q.BorderWidths = new(new(w.Top.Value * t.ScaleY), new(w.Right.Value * t.ScaleX), new(w.Bottom.Value * t.ScaleY), new(w.Left.Value * t.ScaleX));
        q.Transform = t.Rotated ? t.Rigid : default;
        Scene.Insert(q);
    }

    private void InsertShadow(in Shadow shadow)
    {
        if (_paintTransformStack.Count == 0)
        {
            Scene.Insert(shadow);
            return;
        }
        PaintTransformState t = _paintTransformStack[^1];
        Shadow s = shadow;
        float k = (t.ScaleX + t.ScaleY) / 2;
        s.Bounds = ScaleForTransform(t, s.Bounds);
        s.ShapeBounds = ScaleForTransform(t, s.ShapeBounds);
        s.ExcludedBounds = ScaleForTransform(t, s.ExcludedBounds);
        s.CornerRadii = ScaleRadii(t, s.CornerRadii);
        s.ShapeCornerRadii = ScaleRadii(t, s.ShapeCornerRadii);
        s.BlurRadius = new(s.BlurRadius.Value * k);
        s.Transform = t.Rotated ? t.Rigid : default;
        Scene.Insert(s);
    }

    private void InsertUnderline(in Underline underline)
    {
        if (_paintTransformStack.Count == 0)
        {
            Scene.Insert(underline);
            return;
        }
        PaintTransformState t = _paintTransformStack[^1];
        Underline u = underline;
        u.Bounds = ScaleForTransform(t, u.Bounds);
        u.Thickness = new(u.Thickness.Value * t.ScaleY);
        u.WaveThickness = new(u.WaveThickness.Value * t.ScaleY);
        u.Transform = t.Rotated ? t.Rigid : default;
        Scene.Insert(u);
    }

    private void InsertPolychromeSprite(in PolychromeSprite sprite)
    {
        if (_paintTransformStack.Count == 0)
        {
            Scene.Insert(sprite);
            return;
        }
        PaintTransformState t = _paintTransformStack[^1];
        PolychromeSprite p = sprite;
        p.Bounds = ScaleForTransform(t, p.Bounds);
        p.CornerRadii = ScaleRadii(t, p.CornerRadii);
        p.Transform = t.Rotated ? t.Rigid : default;
        if (!p.Tiling.IsNone)
        {
            SpriteTiling g = p.Tiling;
            (float ox, float oy) = t.Rotated ? (g.OriginX * t.ScaleX, g.OriginY * t.ScaleY) : t.Matrix.Apply(g.OriginX, g.OriginY);
            p.Tiling = g with
            {
                OriginX = ox,
                OriginY = oy,
                TileWidth = g.TileWidth * t.ScaleX,
                TileHeight = g.TileHeight * t.ScaleY,
                StepX = g.StepX * t.ScaleX,
                StepY = g.StepY * t.ScaleY,
            };
        }
        Scene.Insert(p);
    }

    /// <summary>A monochrome sprite (SVG, glyph) takes the full matrix after its own transformation.</summary>
    private void InsertMonochromeSprite(in MonochromeSprite sprite)
    {
        if (_paintTransformStack.Count == 0)
        {
            Scene.Insert(sprite);
            return;
        }
        MonochromeSprite m = sprite;
        m.Transformation = _paintTransformStack[^1].Matrix.Compose(sprite.Transformation.IsUnit || sprite.Transformation == default ? TransformationMatrix.Unit : sprite.Transformation);
        Scene.Insert(m);
    }

    /// <summary>The uniform scale glyphs are rasterized at under the current transform (1 outside one).</summary>
    private float GlyphTransformScale => _paintTransformStack.Count == 0 ? 1f : MathF.Sqrt(_paintTransformStack[^1].ScaleX * _paintTransformStack[^1].ScaleY);

    private void InsertPath(Span<Vector2> vertices, ReadOnlySpan<int> contourEnds, Background color, FillRule rule, ContentMask<ScaledPixels> mask)
    {
        if (_paintTransformStack.Count > 0)
        {
            TransformationMatrix m = _paintTransformStack[^1].Matrix;
            for (int i = 0; i < vertices.Length; i++)
            {
                (float x, float y) = m.Apply(vertices[i].X, vertices[i].Y);
                vertices[i] = new Vector2(x, y);
            }
        }
        Scene.InsertPath(vertices, contourEnds, color, rule, mask);
    }
}
