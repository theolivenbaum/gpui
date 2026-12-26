namespace Gpui.Svg.Filters;

/// <summary>Applies a filter graph to a premultiplied RGBA8 pixmap in place (<c>filtra::apply</c>).</summary>
internal static class FilterExecutor
{
    /// <summary>
    /// Filters <paramref name="pixmap"/> (<paramref name="width"/> × <paramref name="height"/>, which holds the
    /// source graphic) in place; afterwards every pixel outside the filter region is transparent.
    /// <paramref name="renderImage"/> renders an <c>feImage</c>'s content, given its subregion in user
    /// space, into a transparent image of the pixels it covers.
    /// </summary>
    public static void Apply(FilterGraph filter, byte[] pixmap, int width, int height, FilterTransform transform,
        Action<FeImageContent, FilterRect, PixelImage> renderImage)
    {
        var plan = new FilterPlan(filter, transform, new IntRect(0, 0, width, height));
        FilterRect[] subregions = filter.Subregions();
        var images = new PixelImage?[plan.Rects.Count];
        try
        {
            PixelImage Get(int id) => images[id] ?? throw new InvalidOperationException("image read before it was written");
            foreach (FilterStep step in plan.Steps)
            {
                var dst = new PixelImage(plan.Rects[step.Dst]);
                images[step.Dst]?.Dispose();
                images[step.Dst] = dst;
                switch (step)
                {
                    case SourceStep:
                    {
                        IntRect r = dst.Rect;
                        for (int y = r.Y0; y < r.Y1; y++)
                        {
                            Array.Copy(pixmap, ((y * width) + r.X0) * 4, dst.Data, dst.Index(r.X0, y), r.Width * 4);
                        }
                        break;
                    }
                    case AlphaStep s:
                        FilterKernels.Alpha(Get(s.Src), dst);
                        break;
                    case ConvertStep s:
                        FilterKernels.Convert(Get(s.Src), dst, s.From, s.To);
                        break;
                    case FloodStep s:
                        FilterKernels.Flood(dst, s.R, s.G, s.B, s.A);
                        break;
                    case ImageStep s:
                        if (!dst.Rect.IsEmpty && filter.Nodes[s.Node].Primitive is ImagePrimitive image)
                        {
                            renderImage(image.Content, subregions[s.Node], dst);
                        }
                        break;
                    case OffsetStep s:
                        FilterKernels.Offset(Get(s.Src), dst, s.Dx, s.Dy);
                        break;
                    case TileStep s:
                        FilterKernels.Tile(Get(s.Src), dst, s.Cell);
                        break;
                    case CompositeStep s:
                        FilterKernels.Composite(Get(s.Src), Get(s.Backdrop), dst, s.Op);
                        break;
                    case BlendStep s:
                        FilterKernels.Blend(Get(s.Src), Get(s.Backdrop), dst, s.Mode, s.Composite);
                        break;
                    case MergeStep s:
                        FilterKernels.Merge([.. s.Srcs.Select(Get)], dst);
                        break;
                    case MorphologyStep s:
                        FilterKernels.Morphology(Get(s.Src), dst, s.Dilate, s.Rx, s.Ry);
                        break;
                    case DisplacementMapStep s:
                        FilterKernels.DisplacementMap(Get(s.Src), Get(s.Map), dst, s.ScaleX, s.ScaleY, s.ChannelX, s.ChannelY);
                        break;
                    case TurbulenceStep s:
                        FilterTurbulence.Turbulence(dst, s.Turbulence);
                        break;
                    case ColorMatrixStep s:
                        FilterKernels.ColorMatrix(Get(s.Src), dst, s.Matrix);
                        break;
                    case ComponentTransferStep s:
                        FilterKernels.ComponentTransfer(Get(s.Src), dst, s.Functions);
                        break;
                    case ConvolveMatrixStep s:
                        FilterKernels.ConvolveMatrix(Get(s.Src), dst, s.Convolution);
                        break;
                    case LightingStep s:
                        FilterLighting.Lighting(Get(s.Src), dst, s.Lighting);
                        break;
                    case GaussianBlurStep s:
                        FilterBlur.GaussianBlur(Get(s.Src), dst, s.StdDevX, s.StdDevY);
                        break;
                    default:
                        throw new InvalidOperationException($"Unknown filter step {step}.");
                }
            }
            PixelImage output = Get(plan.Output);
            Array.Clear(pixmap, 0, width * height * 4);
            IntRect o = output.Rect.Intersect(new IntRect(0, 0, width, height));
            for (int y = o.Y0; y < o.Y1; y++)
            {
                Array.Copy(output.Data, output.Index(o.X0, y), pixmap, ((y * width) + o.X0) * 4, o.Width * 4);
            }
        }
        finally
        {
            foreach (PixelImage? image in images)
            {
                image?.Dispose();
            }
        }
    }
}
