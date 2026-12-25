namespace Gpui;

// Port-only: CSS filter (offscreen effect layers) and backdrop-filter.
public sealed partial class Window
{
    private int _effectDepth;

    /// <summary>
    /// Port-only: draws everything painted until <see cref="PopEffect"/> into an offscreen layer that is then filtered
    /// by <paramref name="filter"/> (CSS <c>filter</c>) and composited within the current content mask. Filters work in
    /// window space (a rotated element's drop shadow isn't rotated), and only what's inside the window is filtered.
    /// Returns false, pushing nothing, for a null filter. Paint phase only.
    /// </summary>
    public bool PushEffect(ElementFilter? filter)
    {
        if (filter is null)
        {
            return false;
        }
        PushEffectLayer(filter);
        return true;
    }

    /// <summary>
    /// Port-only: opens an offscreen layer as <see cref="PushEffect"/> does, also without a filter (for a mask painted with
    /// <see cref="BeginEffectMask"/>). Close it with <see cref="PopEffect"/>. Paint phase only.
    /// </summary>
    public void PushEffectLayer(ElementFilter? filter)
    {
        AssertPhase(DrawPhase.Paint, nameof(PushEffectLayer));
        Scene.PushEffect(new EffectParams(filter, ScaleFactor * GlyphTransformScale, ScaledContentMask()));
        _effectDepth++;
    }

    /// <summary>
    /// Port-only CSS <c>mask-image</c>: what's painted until <see cref="EndEffectMask"/> becomes the innermost effect
    /// layer's mask (its alpha multiplies the layer's content; outside it the layer is hidden). Painted at full opacity.
    /// </summary>
    public void BeginEffectMask()
    {
        AssertPhase(DrawPhase.Paint, nameof(BeginEffectMask));
        Scene.BeginEffectMask();
        // The element's opacity applies to its content, not to its mask.
        _opacityStack.Add(1f);
    }

    /// <summary>Port-only: ends the mask <see cref="BeginEffectMask"/> opened.</summary>
    public void EndEffectMask()
    {
        Scene.EndEffectMask();
        _opacityStack.RemoveAt(_opacityStack.Count - 1);
    }

    /// <summary>Port-only: closes the layer <see cref="PushEffect"/> opened.</summary>
    public void PopEffect()
    {
        if (_effectDepth == 0)
        {
            throw new InvalidOperationException("PopEffect without PushEffect.");
        }
        _effectDepth--;
        Scene.PopEffect();
    }

    /// <summary>
    /// Port-only: CSS <c>backdrop-filter</c>: filters what has been drawn so far inside <paramref name="bounds"/> rounded
    /// by <paramref name="cornerRadii"/> (within the current effect layer, if any, as CSS's backdrop root). Inside a
    /// rotated element the filter covers its bounding box without corners. Paint phase only.
    /// </summary>
    public void PaintBackdropFilter(Bounds<Pixels> bounds, Corners<Pixels> cornerRadii, ElementFilter filter)
    {
        AssertPhase(DrawPhase.Paint, nameof(PaintBackdropFilter));
        Bounds<ScaledPixels> snapped = SnapBounds(bounds);
        if (snapped.IsEmpty)
        {
            return;
        }
        Corners<ScaledPixels> radii = SnapCornerRadii(cornerRadii, bounds.Size, snapped.Size);
        if (_paintTransformStack.Count > 0)
        {
            PaintTransformState t = _paintTransformStack[^1];
            snapped = t.Matrix.TransformBounds(snapped);
            radii = t.Rotated ? default : ScaleRadii(t, radii);
        }
        Scene.Insert(new BackdropFilter
        {
            Bounds = snapped,
            CornerRadii = radii,
            ContentMask = ScaledContentMask(),
            Filter = filter,
            Scale = ScaleFactor * GlyphTransformScale,
        });
    }
}
