using System.Globalization;
using System.Numerics;
using Gpui.Svg.Filters;

namespace Gpui.Svg;

/// <summary>Filters: usvg 0.51's conversion of <c>filter</c> (parser/filter.rs) and resvg's filter layers (render.rs).</summary>
internal sealed partial class SvgRenderer
{
    // ---- Conversion ------------------------------------------------------------------------

    /// <summary>
    /// The filters of <paramref name="node"/>'s <c>filter</c> property. False when the element must not
    /// be rendered: a reference to a missing or invalid filter with no valid filter left.
    /// </summary>
    private bool TryConvertFilters(SvgNode node, out List<FilterGraph> filters)
    {
        filters = [];
        if (node.Prop("filter") is not { } value || value == "none")
        {
            return true;
        }
        if (!FilterValues.TryParse(value, out List<FilterValue> values))
        {
            return true; // Skip the whole attribute on a parse error.
        }
        FilterRect? bbox = null;
        bool bboxComputed = false;
        FilterRect? ObjectBbox()
        {
            if (!bboxComputed)
            {
                bboxComputed = true;
                if (ObjectBounds(node, SvgTransform.Identity) is { } b && b.Max.X > b.Min.X && b.Max.Y > b.Min.Y)
                {
                    bbox = new FilterRect(b.Min.X, b.Min.Y, b.Max.X - b.Min.X, b.Max.Y - b.Min.Y);
                }
            }
            return bbox;
        }
        bool hasInvalidUrls = false;
        foreach (FilterValue v in values)
        {
            if (v.Url is { } url)
            {
                if (_doc.Ids.TryGetValue(url, out SvgNode? link) && ConvertFilterElement(link, ObjectBbox()) is { } graph)
                {
                    filters.Add(graph);
                }
                else
                {
                    hasInvalidUrls = true;
                }
                continue;
            }
            if (ObjectBbox() is not { } objectBbox)
            {
                continue; // Filter functions need a bounding box.
            }
            FilterFunction function = v.Function(node, _viewport);
            // Filter functions have no filter region; usvg uses a fairly large one.
            FilterRect unit = function.Kind is FilterFunctionKind.DropShadow or FilterFunctionKind.Blur ? new FilterRect(-0.5f, -0.5f, 2, 2) : new FilterRect(-0.1f, -0.1f, 1.2f, 1.2f);
            FilterRect region = BboxTransform(unit, objectBbox);
            FilterGraph functionGraph = FilterFunction.FromFunctions([function], region);
            functionGraph.Region = region;
            filters.Add(functionGraph);
        }
        return !(filters.Count == 0 && hasInvalidUrls);
    }

    private static FilterRect BboxTransform(FilterRect r, FilterRect bbox) =>
        new(bbox.X + (r.X * bbox.Width), bbox.Y + (r.Y * bbox.Height), r.Width * bbox.Width, r.Height * bbox.Height);

    /// <summary>The nodes of a filter's <c>href</c> chain, starting with the filter itself.</summary>
    private IEnumerable<SvgNode> HrefChain(SvgNode node)
    {
        var seen = new HashSet<SvgNode>();
        for (SvgNode? n = node; n is not null && seen.Add(n); n = Href(n))
        {
            yield return n;
        }
    }

    /// <summary>An attribute of a filter element, taken from the filters it references when it isn't valid there.</summary>
    private string? FilterAttr(SvgNode filter, string name, Func<string, bool> valid)
    {
        foreach (SvgNode link in HrefChain(filter))
        {
            if (link.Name != "filter")
            {
                break;
            }
            if (link.Attr(name) is { } v && valid(v))
            {
                return v;
            }
        }
        return null;
    }

    private static bool IsUnits(string v) => v is "userSpaceOnUse" or "objectBoundingBox";

    /// <summary>A length in the given units: numbers and percentages are fractions in objectBoundingBox units.</summary>
    private static bool TryUnitLength(string? text, bool bboxUnits, float reference, out float value)
    {
        value = 0;
        if (text is null)
        {
            return false;
        }
        string t = text.Trim();
        if (bboxUnits && t.EndsWith('%'))
        {
            if (!float.TryParse(t[..^1], NumberStyles.Float, CultureInfo.InvariantCulture, out value))
            {
                return false;
            }
            value /= 100;
            return true;
        }
        return Lengths.TryParse(t, reference, out value);
    }

    private FilterGraph? ConvertFilterElement(SvgNode node, FilterRect? objectBbox)
    {
        if (node.Name != "filter")
        {
            return null;
        }
        bool bboxUnits = (FilterAttr(node, "filterUnits", IsUnits) ?? "objectBoundingBox") == "objectBoundingBox";
        bool primitiveBbox = (FilterAttr(node, "primitiveUnits", IsUnits) ?? "userSpaceOnUse") == "objectBoundingBox";
        float Number(string name, float reference, float defaultFraction)
        {
            string? text = FilterAttr(node, name, v => TryUnitLength(v, bboxUnits, reference, out _));
            if (TryUnitLength(text, bboxUnits, reference, out float v))
            {
                return v;
            }
            return bboxUnits ? defaultFraction : defaultFraction * reference;
        }
        float vw = _viewport.W, vh = _viewport.H;
        var rect = new FilterRect(Number("x", vw, -0.1f), Number("y", vh, -0.1f), Number("width", vw, 1.2f), Number("height", vh, 1.2f));
        if (!(rect.Width > 0 && rect.Height > 0) || !float.IsFinite(rect.X + rect.Y + rect.Width + rect.Height))
        {
            return null; // An invalid region.
        }
        if (bboxUnits)
        {
            if (objectBbox is not { } b)
            {
                return null; // Filters on zero-sized shapes are not allowed.
            }
            rect = BboxTransform(rect, b);
        }
        SvgNode? withPrimitives = null;
        foreach (SvgNode link in HrefChain(node))
        {
            if (link.Name != "filter")
            {
                return null;
            }
            if (link.Children.Any(c => !c.IsTextNode))
            {
                withPrimitives = link;
                break;
            }
        }
        if (withPrimitives is null)
        {
            return null;
        }
        FilterGraph filter = CollectPrimitives(withPrimitives, primitiveBbox, objectBbox, rect);
        return filter.Nodes.Count == 0 ? null : filter;
    }

    private FilterGraph CollectPrimitives(SvgNode filterNode, bool bboxUnits, FilterRect? objectBbox, FilterRect region)
    {
        var converted = new FilterGraph(region);
        var results = new List<string?>();
        if (bboxUnits && objectBbox is null)
        {
            return converted;
        }
        FilterRect? bbox = bboxUnits ? objectBbox : null;
        (float sw, float sh) = bbox is { } bb ? (bb.Width, bb.Height) : (1f, 1f);
        foreach (SvgNode child in filterNode.Children)
        {
            if (child.IsTextNode)
            {
                continue;
            }
            FilterSubregion subregion = ConvertSubregion(child, bboxUnits, bbox);
            FilterNode? fe = child.Name switch
            {
                "feDropShadow" => DropShadow(child, sw, sh, results),
                "feGaussianBlur" => new FilterNode(new GaussianBlurPrimitive(StdDev(child, sw, sh, 0).X, StdDev(child, sw, sh, 0).Y), [Input(child, "in", results)]),
                "feOffset" => new FilterNode(new OffsetPrimitive(Num(child, "dx", 0) * sw, Num(child, "dy", 0) * sh), [Input(child, "in", results)]),
                "feBlend" => new FilterNode(new BlendPrimitive(BlendModeOf(child.Attr("mode"))), [Input(child, "in", results), Input(child, "in2", results)]),
                "feFlood" => new FilterNode(Flood(child), []),
                "feComposite" => Composite(child, results),
                "feMerge" => new FilterNode(new MergePrimitive(), [.. child.Children.Where(c => !c.IsTextNode).Select(c => Input(c, "in", results))]),
                "feTile" => new FilterNode(new TilePrimitive(), [Input(child, "in", results)]),
                "feImage" => FeImage(child, subregion, region),
                "feComponentTransfer" => ComponentTransfer(child, results),
                "feColorMatrix" => new FilterNode(ColorMatrixOf(child) ?? new ColorMatrixPrimitive(ColorMatrixPrimitive.IdentityMatrix), [Input(child, "in", results)]),
                "feConvolveMatrix" => ConvolveMatrix(child, results),
                "feMorphology" => Morphology(child, sw, sh, results),
                "feDisplacementMap" => DisplacementMap(child, sw, sh, results),
                "feTurbulence" => Turbulence(child),
                "feDiffuseLighting" => DiffuseLighting(child, results) ?? TransparentBlack(child, results),
                "feSpecularLighting" => SpecularLighting(child, results) ?? TransparentBlack(child, results),
                _ => null,
            };
            if (fe is null)
            {
                continue; // Not a filter primitive.
            }
            fe.Subregion = subregion;
            fe.ColorInterpolation = child.FindProp("color-interpolation-filters") switch
            {
                "sRGB" => ColorInterpolation.Srgb,
                _ => ColorInterpolation.LinearRgb,
            };
            converted.Push(fe);
            results.Add(child.Attr("result"));
        }
        return converted;
    }

    private FilterSubregion ConvertSubregion(SvgNode fe, bool bboxUnits, FilterRect? bbox)
    {
        float? Length(string name, float reference) => TryUnitLength(fe.Attr(name), bboxUnits, reference, out float v) ? v : null;
        float? x = Length("x", _viewport.W), y = Length("y", _viewport.H), w = Length("width", _viewport.W), h = Length("height", _viewport.H);
        if (bbox is { } b)
        {
            x = x is { } xv ? b.X + (xv * b.Width) : null;
            y = y is { } yv ? b.Y + (yv * b.Height) : null;
            w = w is { } wv ? wv * b.Width : null;
            h = h is { } hv ? hv * b.Height : null;
        }
        return new FilterSubregion(x, y, w, h);
    }

    // A malformed primitive produces transparent black; a zero color matrix keeps the input the default subregion comes from.
    private static FilterNode TransparentBlack(SvgNode fe, List<string?> results) =>
        new(new ColorMatrixPrimitive(new float[20]), [Input(fe, "in", results)]);

    private static FilterInput Input(SvgNode node, string attribute, List<string?> results)
    {
        // Without `in`, or with an unknown result name, the input is the previous result (SourceGraphic first).
        FilterInput Previous() => results.Count == 0 ? FilterInput.SourceGraphic : FilterInput.Result(results.Count - 1);
        switch (node.Attr(attribute))
        {
            case "SourceGraphic" or "BackgroundImage" or "BackgroundAlpha" or "FillPaint" or "StrokePaint":
                return FilterInput.SourceGraphic;
            case "SourceAlpha":
                return FilterInput.SourceAlpha;
            case { } name:
                int index = results.LastIndexOf(name);
                return index >= 0 ? FilterInput.Result(index) : Previous();
            case null:
                return Previous();
        }
    }

    private static float? NumOpt(SvgNode node, string name) =>
        node.Attr(name) is { } t && float.TryParse(t.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out float v) ? v : null;

    private static float Num(SvgNode node, string name, float fallback) => NumOpt(node, name) ?? fallback;

    /// <summary>A number list (svgtypes' NumberListParser); null when absent or malformed.</summary>
    private static float[]? NumList(SvgNode node, string name)
    {
        if (node.Attr(name) is not { } text)
        {
            return null;
        }
        var list = new List<float>();
        foreach (string part in text.Split([' ', '\t', '\n', '\r', ','], StringSplitOptions.RemoveEmptyEntries))
        {
            if (!float.TryParse(part, NumberStyles.Float, CultureInfo.InvariantCulture, out float v))
            {
                return null;
            }
            list.Add(v);
        }
        return [.. list];
    }

    private static (float X, float Y)? NumberOptionalNumber(SvgNode node, string name) => NumList(node, name) switch
    {
        [float n] => (n, n),
        [float x, float y] => (x, y),
        _ => null,
    };

    private static (float X, float Y) StdDev(SvgNode fe, float sw, float sh, float fallback)
    {
        (float x, float y) = NumberOptionalNumber(fe, "stdDeviation") ?? (fallback, fallback);
        return (x * sw, y * sh);
    }

    private static FilterColor ColorProp(SvgNode node, string name, FilterColor fallback)
    {
        string? text = node.Prop(name);
        if (text is null)
        {
            return fallback;
        }
        if (text.Trim() == "currentColor")
        {
            text = node.FindProp("color") ?? "black";
        }
        return SvgColor.TryParse(text, out SvgColor c) ? new FilterColor(Quantize(c.R), Quantize(c.G), Quantize(c.B), Quantize(c.A)) : fallback;
    }

    // usvg colors are 8-bit.
    private static float Quantize(float v) => MathF.Round(Math.Clamp(v, 0, 1) * 255) / 255f;

    private static FloodPrimitive Flood(SvgNode fe) =>
        new(ColorProp(fe, "flood-color", FilterColor.Black), Math.Clamp(Lengths.ParseFraction(fe.Prop("flood-opacity"), 1), 0, 1));

    private static FilterNode DropShadow(SvgNode fe, float sw, float sh, List<string?> results)
    {
        (float sx, float sy) = StdDev(fe, sw, sh, 2);
        FloodPrimitive flood = Flood(fe);
        return new FilterNode(new DropShadowPrimitive(Num(fe, "dx", 2) * sw, Num(fe, "dy", 2) * sh, sx, sy, flood.Color, flood.Opacity), [Input(fe, "in", results)]);
    }

    private static FilterBlendMode BlendModeOf(string? mode) => mode?.Trim() switch
    {
        "multiply" => FilterBlendMode.Multiply,
        "screen" => FilterBlendMode.Screen,
        "overlay" => FilterBlendMode.Overlay,
        "darken" => FilterBlendMode.Darken,
        "lighten" => FilterBlendMode.Lighten,
        "color-dodge" => FilterBlendMode.ColorDodge,
        "color-burn" => FilterBlendMode.ColorBurn,
        "hard-light" => FilterBlendMode.HardLight,
        "soft-light" => FilterBlendMode.SoftLight,
        "difference" => FilterBlendMode.Difference,
        "exclusion" => FilterBlendMode.Exclusion,
        "hue" => FilterBlendMode.Hue,
        "saturation" => FilterBlendMode.Saturation,
        "color" => FilterBlendMode.Color,
        "luminosity" => FilterBlendMode.Luminosity,
        _ => FilterBlendMode.Normal, // normal, plus-lighter and invalid values
    };

    private static FilterNode Composite(SvgNode fe, List<string?> results)
    {
        CompositePrimitive op = (fe.Attr("operator") ?? "over") switch
        {
            "in" => new CompositePrimitive(CompositeOperator.In),
            "out" => new CompositePrimitive(CompositeOperator.Out),
            "atop" => new CompositePrimitive(CompositeOperator.Atop),
            "xor" => new CompositePrimitive(CompositeOperator.Xor),
            "lighter" => new CompositePrimitive(CompositeOperator.Lighter),
            "arithmetic" => new CompositePrimitive(CompositeOperator.Arithmetic, Num(fe, "k1", 0), Num(fe, "k2", 0), Num(fe, "k3", 0), Num(fe, "k4", 0)),
            _ => new CompositePrimitive(CompositeOperator.Over),
        };
        return new FilterNode(op, [Input(fe, "in", results), Input(fe, "in2", results)]);
    }

    private static ColorMatrixPrimitive? ColorMatrixOf(SvgNode fe)
    {
        float[]? values = NumList(fe, "values");
        switch (fe.Attr("type"))
        {
            case "saturate":
                return values is null ? null : ColorMatrixPrimitive.Saturate(values.Length > 0 ? values[0] : 1);
            case "hueRotate":
                return values is null ? null : ColorMatrixPrimitive.HueRotate(values.Length > 0 ? values[0] : 0);
            case "luminanceToAlpha":
                return ColorMatrixPrimitive.LuminanceToAlpha;
            default:
                return values is { Length: 20 } ? new ColorMatrixPrimitive(values) : null;
        }
    }

    private static FilterNode ComponentTransfer(SvgNode fe, List<string?> results)
    {
        TransferFunction r = TransferFunction.Identity, g = r, b = r, a = r;
        foreach (SvgNode child in fe.Children)
        {
            if (child.IsTextNode || TransferOf(child) is not { } f)
            {
                continue;
            }
            switch (child.Name)
            {
                case "feFuncR":
                    r = f;
                    break;
                case "feFuncG":
                    g = f;
                    break;
                case "feFuncB":
                    b = f;
                    break;
                case "feFuncA":
                    a = f;
                    break;
                default:
                    break;
            }
        }
        return new FilterNode(new ComponentTransferPrimitive(r, g, b, a), [Input(fe, "in", results)]);
    }

    private static TransferFunction? TransferOf(SvgNode node) => node.Attr("type") switch
    {
        "identity" => TransferFunction.Identity,
        "table" => new TransferFunction(TransferKind.Table, NumList(node, "tableValues") ?? []),
        "discrete" => new TransferFunction(TransferKind.Discrete, NumList(node, "tableValues") ?? []),
        "linear" => new TransferFunction(TransferKind.Linear, [], Slope: Num(node, "slope", 1), Intercept: Num(node, "intercept", 0)),
        "gamma" => new TransferFunction(TransferKind.Gamma, [], Amplitude: Num(node, "amplitude", 1), Exponent: Num(node, "exponent", 1), Offset: Num(node, "offset", 0)),
        _ => null,
    };

    private static FilterNode ConvolveMatrix(SvgNode fe, List<string?> results)
    {
        (int ox, int oy) = NumberOptionalNumber(fe, "order") is { } o && o.X >= 1 && o.Y >= 1 ? ((int)o.X, (int)o.Y) : (3, 3);
        EdgeMode edge = (fe.Attr("edgeMode") ?? "duplicate") switch
        {
            "none" => EdgeMode.None,
            "wrap" => EdgeMode.Wrap,
            "mirror" => EdgeMode.Mirror,
            _ => EdgeMode.Duplicate,
        };
        var primitive = new ConvolveMatrixPrimitive(ox, oy, NumList(fe, "kernelMatrix") ?? [], NumOpt(fe, "divisor"), Num(fe, "bias", 0),
            NumOpt(fe, "targetX") is { } tx ? (int)tx : null, NumOpt(fe, "targetY") is { } ty ? (int)ty : null, edge, fe.Attr("preserveAlpha") == "true");
        return new FilterNode(primitive, [Input(fe, "in", results)]);
    }

    private static ColorChannel Channel(string? v) => v switch
    {
        "R" => ColorChannel.R,
        "G" => ColorChannel.G,
        "B" => ColorChannel.B,
        _ => ColorChannel.A,
    };

    private static FilterNode DisplacementMap(SvgNode fe, float sw, float sh, List<string?> results)
    {
        float scale = (sw + sh) / 2;
        var primitive = new DisplacementMapPrimitive(Num(fe, "scale", 0) * scale, Channel(fe.Attr("xChannelSelector")), Channel(fe.Attr("yChannelSelector")));
        return new FilterNode(primitive, [Input(fe, "in", results), Input(fe, "in2", results)]);
    }

    private static FilterNode Morphology(SvgNode fe, float sw, float sh, List<string?> results)
    {
        bool dilate = (fe.Attr("operator") ?? "erode") == "dilate";
        (float rx, float ry) = NumberOptionalNumber(fe, "radius") ?? (0, 0);
        return new FilterNode(new MorphologyPrimitive(dilate, rx * sw, ry * sh), [Input(fe, "in", results)]);
    }

    private static FilterNode Turbulence(SvgNode fe)
    {
        (float fx, float fy) = NumberOptionalNumber(fe, "baseFrequency") ?? (0, 0);
        var primitive = new TurbulencePrimitive(fx, fy, (int)MathF.Round(Num(fe, "numOctaves", 1), MidpointRounding.AwayFromZero), Num(fe, "seed", 0),
            fe.Attr("stitchTiles") == "stitch", fe.Attr("type") == "fractalNoise");
        return new FilterNode(primitive, []);
    }

    private static LightSource? LightOf(SvgNode parent)
    {
        SvgNode? child = parent.Children.FirstOrDefault(n => n.Name is "feDistantLight" or "fePointLight" or "feSpotLight");
        return child?.Name switch
        {
            "feDistantLight" => new LightSource(LightKind.Distant, Azimuth: Num(child, "azimuth", 0), Elevation: Num(child, "elevation", 0)),
            "fePointLight" => new LightSource(LightKind.Point, X: Num(child, "x", 0), Y: Num(child, "y", 0), Z: Num(child, "z", 0)),
            "feSpotLight" => new LightSource(LightKind.Spot, X: Num(child, "x", 0), Y: Num(child, "y", 0), Z: Num(child, "z", 0),
                PointsAtX: Num(child, "pointsAtX", 0), PointsAtY: Num(child, "pointsAtY", 0), PointsAtZ: Num(child, "pointsAtZ", 0),
                SpecularExponent: Num(child, "specularExponent", 1), LimitingConeAngle: NumOpt(child, "limitingConeAngle")),
            _ => null,
        };
    }

    private static FilterNode? DiffuseLighting(SvgNode fe, List<string?> results) => LightOf(fe) is { } light
        ? new FilterNode(new DiffuseLightingPrimitive(Num(fe, "surfaceScale", 1), Num(fe, "diffuseConstant", 1), ColorProp(fe, "lighting-color", FilterColor.White), light),
            [Input(fe, "in", results)])
        : null;

    private static FilterNode? SpecularLighting(SvgNode fe, List<string?> results) => LightOf(fe) is { } light
        ? new FilterNode(new SpecularLightingPrimitive(Num(fe, "surfaceScale", 1), Num(fe, "specularConstant", 1), Num(fe, "specularExponent", 1),
            ColorProp(fe, "lighting-color", FilterColor.White), light), [Input(fe, "in", results)])
        : null;

    private FilterNode FeImage(SvgNode fe, FilterSubregion subregion, FilterRect filterRegion)
    {
        FeImageContent? content = null;
        bool smooth = fe.FindProp("image-rendering") is not ("optimizeSpeed" or "pixelated" or "crisp-edges");
        if (fe.Attr("href") is { } href)
        {
            if (href.StartsWith('#'))
            {
                if (_doc.Ids.TryGetValue(href[1..], out SvgNode? element) && IsGraphicElement(element) && element.Prop("display") != "none")
                {
                    content = new FeImageContent(element, null, null, smooth, 0, 0);
                }
            }
            else if (_doc.FeImageContent(fe) is { } image)
            {
                // The default subregion of feImage, which has no inputs, is the filter region.
                float w = subregion.Width ?? filterRegion.Width, h = subregion.Height ?? filterRegion.Height;
                if (w > 0 && h > 0)
                {
                    content = new FeImageContent(null, image, fe.Attr("preserveAspectRatio"), smooth, w, h);
                }
            }
        }
        return content is null
            ? new FilterNode(new FloodPrimitive(FilterColor.Transparent, 1), [])
            : new FilterNode(new ImagePrimitive(content), []);
    }

    private static bool IsGraphicElement(SvgNode node) => node.Name is "circle" or "ellipse" or "image" or "line" or "path" or "polygon" or "polyline"
        or "rect" or "text" or "use" or "g" or "switch" or "svg";

    // ---- Rendering -------------------------------------------------------------------------

    /// <summary>
    /// resvg's layer for a group with filters: the content is rendered without the rotation and skew
    /// of <paramref name="ctm"/> into a layer covering the filter region, filtered, then drawn with
    /// what remains; clip paths and masks apply afterwards.
    /// </summary>
    private void RenderFiltered(SvgNode node, SvgTransform ctm, RenderState state, Layer target, int useDepth, SvgNode? useSite,
        List<FilterGraph> filters, float opacity, SvgNode? clip, SvgNode? mask)
    {
        float sx = MathF.Sqrt((ctm.A * ctm.A) + (ctm.B * ctm.B)), sy = MathF.Sqrt((ctm.C * ctm.C) + (ctm.D * ctm.D));
        var rest = new SvgTransform(ctm.A / sx, ctm.B / sx, ctm.C / sy, ctm.D / sy, 0, 0);
        if (!rest.IsInvertible)
        {
            return;
        }
        SvgTransform invRest = rest.Invert();
        SvgTransform t = invRest.Then(ctm);
        if (TransformRect(ToRect(_maxBbox), invRest) is not { } maxRect || RoundOut(maxRect) is not { } maxBbox)
        {
            return;
        }
        FilterRect region = filters[0].Region;
        foreach (FilterGraph f in filters)
        {
            region = region.Union(f.Region);
        }
        if (TransformRect(region, t) is not { } bbox)
        {
            return;
        }
        // Not expanded like other layers: the filter region acts as a clip.
        if (FromXywh(MathF.Floor(bbox.X), MathF.Floor(bbox.Y), MathF.Max(MathF.Ceiling(bbox.Width), 1), MathF.Max(MathF.Ceiling(bbox.Height), 1)) is not { } ibbox0
            || FitToRect(ibbox0, maxBbox) is not { } ibbox)
        {
            return;
        }
        int w = ibbox.Width, h = ibbox.Height;
        if ((long)w * h > 1L << 26)
        {
            return;
        }
        SvgTransform layerTransform = SvgTransform.Translate(-ibbox.X0, -ibbox.Y0).Then(t);
        var childMax = new IntRect(maxBbox.X0 - ibbox.X0, maxBbox.Y0 - ibbox.Y0, maxBbox.X1 - ibbox.X0, maxBbox.Y1 - ibbox.Y0);
        byte[] rgba;
        using (var child = new SvgRenderer(this, w, h, childMax))
        {
            using var content = new Layer(w, h, 4);
            child.RenderContent(node, layerTransform, state, content, useDepth, useSite);
            rgba = ToRgba8(content);
            var filterTransform = new FilterTransform(
                MathF.Sqrt((layerTransform.A * layerTransform.A) + (layerTransform.C * layerTransform.C)),
                MathF.Sqrt((layerTransform.B * layerTransform.B) + (layerTransform.D * layerTransform.D)),
                layerTransform.E, layerTransform.F);
            foreach (FilterGraph filter in filters)
            {
                FilterExecutor.Apply(filter, rgba, w, h, filterTransform, (image, subregion, dst) => child.RenderFeImage(image, subregion, filterTransform, dst));
            }
        }
        using var layer = new Layer(_width, _height, target.Channels);
        DrawPixmap(rgba, ibbox, rest, layer);
        if (clip is not null)
        {
            ApplyClip(layer, clip, node, ctm);
        }
        if (mask is not null)
        {
            ApplyMask(layer, mask, node, ctm, state);
        }
        CompositeLayer(layer, target, opacity);
    }

    /// <summary>Renders an feImage's content into <paramref name="dst"/>, placed relative to the subregion's top-left corner.</summary>
    private void RenderFeImage(FeImageContent image, FilterRect subregion, FilterTransform transform, PixelImage dst)
    {
        IntRect rect = dst.Rect;
        var ts = new SvgTransform(transform.Sx, 0, 0, transform.Sy,
            (subregion.X * transform.Sx) + transform.Tx - rect.X0, (subregion.Y * transform.Sy) + transform.Ty - rect.Y0);
        using var renderer = new SvgRenderer(this, rect.Width, rect.Height, new IntRect(0, 0, rect.Width, rect.Height));
        using var layer = new Layer(rect.Width, rect.Height, 4);
        if (image.Element is { } element)
        {
            renderer.RenderNode(element, ts, StateOf(element.Parent), layer, 0);
        }
        else if (image.Image is { } content
            && SvgImageContent.Place(content, 0, 0, image.Width, image.Height, image.PreserveAspectRatio) is { } place)
        {
            renderer.DrawImageContent(content, ts, place, image.Smooth, layer, clipNested: false);
        }
        byte[] rgba = ToRgba8(layer);
        Array.Copy(rgba, dst.Data, rgba.Length);
    }

    /// <summary>The cascaded state of <paramref name="node"/> (the root's when null).</summary>
    private RenderState StateOf(SvgNode? node)
    {
        var chain = new List<SvgNode>();
        for (SvgNode? n = node; n is not null; n = n.Parent)
        {
            chain.Add(n);
        }
        RenderState s = RenderState.Initial;
        for (int i = chain.Count - 1; i >= 0; i--)
        {
            s = s.Derive(chain[i], _viewportDiagonal);
        }
        return s;
    }

    /// <summary>Quantizes a float layer to premultiplied RGBA8, as resvg's pixmaps hold it.</summary>
    private static byte[] ToRgba8(Layer layer)
    {
        int n = layer.Width * layer.Height;
        byte[] bytes = new byte[n * 4];
        float[] d = layer.Data;
        for (int i = 0; i < n; i++)
        {
            float a = Math.Clamp(d[(i * 4) + 3], 0, 1);
            bytes[i * 4] = (byte)((Math.Clamp(d[i * 4], 0, a) * 255) + 0.5f);
            bytes[(i * 4) + 1] = (byte)((Math.Clamp(d[(i * 4) + 1], 0, a) * 255) + 0.5f);
            bytes[(i * 4) + 2] = (byte)((Math.Clamp(d[(i * 4) + 2], 0, a) * 255) + 0.5f);
            bytes[(i * 4) + 3] = (byte)((a * 255) + 0.5f);
        }
        return bytes;
    }

    /// <summary>Draws a pixmap placed at <paramref name="at"/> through <paramref name="rest"/> (a rotation or skew), sampled bilinearly.</summary>
    private void DrawPixmap(byte[] rgba, IntRect at, SvgTransform rest, Layer layer)
    {
        int w = at.Width, h = at.Height;
        float[] d = layer.Data;
        bool identity = rest == SvgTransform.Identity;
        if (identity)
        {
            for (int y = Math.Max(0, at.Y0); y < Math.Min(_height, at.Y1); y++)
            {
                for (int x = Math.Max(0, at.X0); x < Math.Min(_width, at.X1); x++)
                {
                    int s = (((y - at.Y0) * w) + (x - at.X0)) * 4;
                    Store(d, layer.Channels, (y * _width) + x, rgba[s] / 255f, rgba[s + 1] / 255f, rgba[s + 2] / 255f, rgba[s + 3] / 255f);
                }
            }
            return;
        }
        // The layer's rect, transformed, gives the coverage; pixels sample the layer with padding.
        var rect = new SvgPath();
        rect.MoveTo(new Vector2(at.X0, at.Y0));
        rect.LineTo(new Vector2(at.X1, at.Y0));
        rect.LineTo(new Vector2(at.X1, at.Y1));
        rect.LineTo(new Vector2(at.X0, at.Y1));
        rect.Close();
        foreach (Polyline line in rect.Flatten(rest, Tolerance))
        {
            _raster.AddPolygon(line.Points, SvgTransform.Identity);
        }
        (int minY, int maxY) = _raster.Resolve(SvgFillRule.NonZero, _coverage);
        SvgTransform inverse = rest.Invert();
        for (int y = Math.Max(0, minY); y <= maxY; y++)
        {
            for (int x = 0; x < _width; x++)
            {
                float c = _coverage[(y * _width) + x];
                if (c <= 0)
                {
                    continue;
                }
                Vector2 p = inverse.Apply(new Vector2(x + 0.5f, y + 0.5f)) - new Vector2(at.X0, at.Y0) - new Vector2(0.5f, 0.5f);
                int x0 = (int)MathF.Floor(p.X), y0 = (int)MathF.Floor(p.Y);
                float fx = p.X - x0, fy = p.Y - y0;
                Vector4 sum = Vector4.Zero;
                for (int j = 0; j < 2; j++)
                {
                    for (int i = 0; i < 2; i++)
                    {
                        int sx = Math.Clamp(x0 + i, 0, w - 1), sy = Math.Clamp(y0 + j, 0, h - 1);
                        int s = ((sy * w) + sx) * 4;
                        float weight = (i == 0 ? 1 - fx : fx) * (j == 0 ? 1 - fy : fy);
                        sum += new Vector4(rgba[s], rgba[s + 1], rgba[s + 2], rgba[s + 3]) * weight;
                    }
                }
                sum *= c / 255f;
                Store(d, layer.Channels, (y * _width) + x, sum.X, sum.Y, sum.Z, sum.W);
            }
        }
    }

    private static void Store(float[] d, int channels, int i, float r, float g, float b, float a)
    {
        if (channels == 1)
        {
            d[i] = a;
            return;
        }
        d[i * 4] = r;
        d[(i * 4) + 1] = g;
        d[(i * 4) + 2] = b;
        d[(i * 4) + 3] = a;
    }

    private static FilterRect ToRect(IntRect r) => new(r.X0, r.Y0, (float)r.X1 - r.X0, (float)r.Y1 - r.Y0);

    /// <summary>The bounding box of a transformed rectangle; null when it is empty or not finite.</summary>
    private static FilterRect? TransformRect(FilterRect r, SvgTransform t)
    {
        Vector2[] corners = [t.Apply(new Vector2(r.X, r.Y)), t.Apply(new Vector2(r.Right, r.Y)), t.Apply(new Vector2(r.Right, r.Bottom)), t.Apply(new Vector2(r.X, r.Bottom))];
        float minX = corners.Min(c => c.X), maxX = corners.Max(c => c.X), minY = corners.Min(c => c.Y), maxY = corners.Max(c => c.Y);
        if (!float.IsFinite(minX + maxX + minY + maxY) || !(maxX > minX) || !(maxY > minY))
        {
            return null;
        }
        return new FilterRect(minX, minY, maxX - minX, maxY - minY);
    }

    private static IntRect? RoundOut(FilterRect r) =>
        FromXywh(MathF.Floor(r.X), MathF.Floor(r.Y), MathF.Max(MathF.Ceiling(r.Width), 1), MathF.Max(MathF.Ceiling(r.Height), 1));

    /// <summary>tiny-skia's <c>IntRect::from_xywh</c> after saturating float-to-int conversions.</summary>
    private static IntRect? FromXywh(float x, float y, float w, float h)
    {
        int ix = FilterTransform.SatInt(x), iy = FilterTransform.SatInt(y);
        long iw = w >= uint.MaxValue ? uint.MaxValue : w > 0 ? (long)w : 0, ih = h >= uint.MaxValue ? uint.MaxValue : h > 0 ? (long)h : 0;
        if (iw == 0 || ih == 0 || ix + iw > int.MaxValue || iy + ih > int.MaxValue)
        {
            return null;
        }
        return new IntRect(ix, iy, (int)(ix + iw), (int)(iy + ih));
    }

    private static IntRect? FitToRect(IntRect r, IntRect bounds)
    {
        var fitted = new IntRect(Math.Max(r.X0, bounds.X0), Math.Max(r.Y0, bounds.Y0), Math.Min(r.X1, bounds.X1), Math.Min(r.Y1, bounds.Y1));
        return fitted.IsEmpty ? null : fitted;
    }
}

/// <summary>One entry of a <c>filter</c> property value: a reference or a filter function (svgtypes' FilterValueListParser).</summary>
internal readonly record struct FilterValue(string? Url, FilterFunctionKind Kind, float Amount, string? Length1, string? Length2, string? Length3, SvgColor? Color)
{
    public FilterFunction Function(SvgNode node, (float W, float H) viewport)
    {
        float diag = MathF.Sqrt(((viewport.W * viewport.W) + (viewport.H * viewport.H)) / 2);
        float L(string? text, float reference) => text is not null && Lengths.TryParse(text, reference, out float v) ? v : 0;
        switch (Kind)
        {
            case FilterFunctionKind.Blur:
                return new FilterFunction(Kind, L(Length1, viewport.W));
            case FilterFunctionKind.DropShadow:
            {
                SvgColor color = Color ?? (node.FindProp("color") is { } c && SvgColor.TryParse(c, out SvgColor parsed) ? parsed : SvgColor.Black);
                return new FilterFunction(Kind, L(Length3, viewport.W), L(Length1, viewport.W), L(Length2, viewport.H),
                    new FilterColor(color.R, color.G, color.B, color.A));
            }
            case FilterFunctionKind.Brightness or FilterFunctionKind.Contrast or FilterFunctionKind.Grayscale or FilterFunctionKind.HueRotate
                or FilterFunctionKind.Invert or FilterFunctionKind.Opacity or FilterFunctionKind.Saturate or FilterFunctionKind.Sepia:
                _ = diag;
                return new FilterFunction(Kind, Amount);
        }
        throw new InvalidOperationException();
    }
}

internal static class FilterValues
{
    public static bool TryParse(string text, out List<FilterValue> values)
    {
        values = [];
        var s = new Scanner(text);
        while (true)
        {
            s.SkipSpaces();
            if (s.AtEnd)
            {
                return true;
            }
            if (s.Rest.StartsWith("none"))
            {
                s.Advance(4);
                s.SkipSpaces();
                return s.AtEnd;
            }
            if (!TryParseOne(ref s, out FilterValue value))
            {
                values.Clear();
                return false;
            }
            values.Add(value);
        }
    }

    private static bool TryParseOne(ref Scanner s, out FilterValue value)
    {
        value = default;
        int start = s.Position;
        while (!s.AtEnd && (char.IsAsciiLetterOrDigit(s.Peek) || s.Peek is '-' or '_'))
        {
            s.Advance();
        }
        string name = s.Slice(start, s.Position);
        s.SkipSpaces();
        if (s.AtEnd || s.Peek != '(')
        {
            return false;
        }
        s.Advance();
        s.SkipSpaces();
        switch (name)
        {
            case "blur":
                if (s.Peek == ')')
                {
                    value = new FilterValue(null, FilterFunctionKind.Blur, 0, "0", null, null, null);
                }
                else if (TryLength(ref s, positive: true, out string? length))
                {
                    value = new FilterValue(null, FilterFunctionKind.Blur, 0, length, null, null, null);
                }
                else
                {
                    return false;
                }
                break;
            case "drop-shadow":
            {
                if (s.Peek == ')')
                {
                    return false;
                }
                SvgColor? color = TryColor(ref s, out bool current);
                s.SkipSpaces();
                if (!TryLength(ref s, positive: false, out string? dx))
                {
                    return false;
                }
                s.SkipSpaces();
                if (!TryLength(ref s, positive: false, out string? dy))
                {
                    return false;
                }
                s.SkipSpaces();
                string stdDev = "0";
                Scanner save = s;
                if (TryLength(ref s, positive: true, out string? sd))
                {
                    stdDev = sd!;
                    s.SkipSpaces();
                }
                else
                {
                    s = save;
                }
                if (color is null && !current)
                {
                    color = TryColor(ref s, out _);
                    s.SkipSpaces();
                }
                value = new FilterValue(null, FilterFunctionKind.DropShadow, 0, dx, dy, stdDev, color);
                break;
            }
            case "hue-rotate":
            {
                float degrees = 0;
                if (s.Peek != ')')
                {
                    if (!s.TryNumber(out float n))
                    {
                        return false;
                    }
                    if (s.Rest.StartsWith("deg"))
                    {
                        s.Advance(3);
                        degrees = n;
                    }
                    else if (s.Rest.StartsWith("grad"))
                    {
                        s.Advance(4);
                        degrees = n * 180 / 200;
                    }
                    else if (s.Rest.StartsWith("rad"))
                    {
                        s.Advance(3);
                        degrees = n * 180 / MathF.PI;
                    }
                    else if (s.Rest.StartsWith("turn"))
                    {
                        s.Advance(4);
                        degrees = n * 360;
                    }
                    else if (n == 0)
                    {
                        degrees = 0;
                    }
                    else
                    {
                        return false;
                    }
                }
                value = new FilterValue(null, FilterFunctionKind.HueRotate, degrees, null, null, null, null);
                break;
            }
            case "brightness" or "contrast" or "grayscale" or "invert" or "opacity" or "saturate" or "sepia":
            {
                float amount = 1;
                if (s.Peek != ')')
                {
                    if (!s.TryNumber(out amount))
                    {
                        return false;
                    }
                    if (!s.AtEnd && s.Peek == '%')
                    {
                        s.Advance();
                        amount /= 100;
                    }
                    if (float.IsNegative(amount))
                    {
                        return false;
                    }
                }
                FilterFunctionKind kind = name switch
                {
                    "brightness" => FilterFunctionKind.Brightness,
                    "contrast" => FilterFunctionKind.Contrast,
                    "grayscale" => FilterFunctionKind.Grayscale,
                    "invert" => FilterFunctionKind.Invert,
                    "opacity" => FilterFunctionKind.Opacity,
                    "saturate" => FilterFunctionKind.Saturate,
                    _ => FilterFunctionKind.Sepia,
                };
                value = new FilterValue(null, kind, amount, null, null, null, null);
                break;
            }
            case "url":
            {
                if (s.AtEnd || s.Peek != '#')
                {
                    return false;
                }
                s.Advance();
                int linkStart = s.Position;
                while (!s.AtEnd && s.Peek is not (' ' or ')'))
                {
                    s.Advance();
                }
                string link = s.Slice(linkStart, s.Position);
                if (link.Length == 0)
                {
                    return false;
                }
                value = new FilterValue(link, default, 0, null, null, null, null);
                break;
            }
            default:
                return false;
        }
        s.SkipSpaces();
        if (s.AtEnd || s.Peek != ')')
        {
            return false;
        }
        s.Advance();
        s.SkipSpaces();
        return true;
    }

    private static bool TryLength(ref Scanner s, bool positive, out string? text)
    {
        text = null;
        int start = s.Position;
        if (!s.TryNumber(out float n))
        {
            return false;
        }
        while (!s.AtEnd && (char.IsAsciiLetter(s.Peek) || s.Peek == '%'))
        {
            s.Advance();
        }
        text = s.Slice(start, s.Position);
        if (text.EndsWith('%') || (positive && float.IsNegative(n)))
        {
            return false;
        }
        return Lengths.TryParse(text, 0, out _);
    }

    private static SvgColor? TryColor(ref Scanner s, out bool currentColor)
    {
        currentColor = false;
        if (s.Rest.StartsWith("currentColor"))
        {
            s.Advance(12);
            currentColor = true;
            return null;
        }
        int start = s.Position;
        if (!s.AtEnd && (s.Peek == '#' || char.IsAsciiLetter(s.Peek)))
        {
            int depth = 0;
            while (!s.AtEnd && (depth > 0 || (s.Peek != ' ' && s.Peek != ')')))
            {
                depth += s.Peek == '(' ? 1 : s.Peek == ')' ? -1 : 0;
                s.Advance();
            }
            if (SvgColor.TryParse(s.Slice(start, s.Position), out SvgColor color))
            {
                return color;
            }
            s.Position = start;
        }
        return null;
    }
}
