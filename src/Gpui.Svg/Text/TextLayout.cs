using System.Buffers.Binary;
using System.Globalization;
using System.Numerics;
using System.Text;
using HarfBuzz;
using HarfBuzz.Shaping;
using HarfBuzz.Unicode;

namespace Gpui.Svg;

/// <summary>A text element converted to paths: glyph outlines and decorations, each with the element whose style paints it.</summary>
internal sealed record TextPathPart(SvgPath Path, SvgNode StyleNode, bool Visible);

/// <summary>A laid out <c>text</c> element, in the element's user space.</summary>
internal sealed record LaidOutText(List<TextPathPart> Parts, (Vector2 Min, Vector2 Max)? Bounds);

/// <summary>A font with the metrics usvg's text layout uses, in font units (usvg's <c>ResolvedFont</c>).</summary>
internal sealed class ResolvedFont
{
    public required SvgFontKey Key { get; init; }
    public required FontFace Face { get; init; }
    public int UnitsPerEm { get; init; }
    public short Ascent { get; init; }
    public short Descent { get; init; }
    public ushort XHeight { get; init; }
    public short UnderlinePosition { get; init; }
    public ushort UnderlineThickness { get; init; }
    public short LineThroughPosition { get; init; }
    public short SubscriptOffset { get; init; }
    public short SuperscriptOffset { get; init; }

    public float Scale(float fontSize) => fontSize / UnitsPerEm;

    public float AscentFor(float fontSize) => Ascent * Scale(fontSize);

    public float DescentFor(float fontSize) => Descent * Scale(fontSize);

    public float Height(float fontSize) => AscentFor(fontSize) - DescentFor(fontSize);
}

/// <summary>
/// SVG text to paths, ported from usvg 0.51 (<c>parser/text.rs</c>, <c>text/layout.rs</c>,
/// <c>text/flatten.rs</c>): text chunks from absolute positions, spans from styled content,
/// HarfBuzz shaping of each chunk with per-span fonts and fallback fonts, bidi runs, glyph
/// clusters, <c>dx</c>/<c>dy</c>/<c>rotate</c>, <c>text-anchor</c>, letter and word spacing,
/// baselines and decorations, <c>textPath</c> (kurbo's arc lengths) and <c>textLength</c>/<c>lengthAdjust</c>.
/// Not ported: vertical writing modes (laid out horizontally), color/bitmap glyphs.
/// </summary>
internal sealed class TextLayout
{
    private readonly SvgDocument _doc;
    private readonly ISvgFontResolver _resolver;
    private readonly Dictionary<SvgFont, ResolvedFont?> _resolved = [];
    private readonly Dictionary<SvgFontKey, ResolvedFont?> _byKey = [];
    private readonly (float W, float H) _viewport;

    private TextLayout(SvgDocument doc, ISvgFontResolver resolver, (float W, float H) viewport)
    {
        _doc = doc;
        _resolver = resolver;
        _viewport = viewport;
    }

    private sealed class Span
    {
        public int Start;
        public int End;
        public required SvgNode StyleNode;
        public required SvgFont Font;
        public float FontSize;
        public bool SmallCaps;
        public bool ApplyKerning;
        public bool Visible;
        public SvgNode? Underline, Overline, LineThrough;
        public required string DominantBaseline;
        public required string AlignmentBaseline;
        public required List<float?> BaselineShift; // null = sub/super markers encoded below
        public required List<int> BaselineShiftKinds; // 0 number, 1 sub, 2 super
        public float LetterSpacing;
        public float WordSpacing;
        public float? TextLength;
        public bool SpacingAndGlyphs;

        public bool Contains(int index) => index >= Start && index < End;
    }

    /// <summary>A <c>textPath</c>'s path (in the text's user space) and start offset along it.</summary>
    private sealed record TextFlowPath(SvgPath Path, float StartOffset);

    private sealed class Chunk
    {
        public float? X, Y;
        public required string Anchor;
        public TextFlowPath? Path;
        public List<Span> Spans { get; } = [];
        public StringBuilder Text { get; } = new();
    }

    private struct Glyph
    {
        public GlyphId Id;
        public int Index;
        public int ClusterLength;
        public float Dx, Dy, Width; // font units
        public ResolvedFont Font;

        public readonly bool IsMissing => Id.IsNotDef;
    }

    private sealed class Cluster
    {
        public int Index;
        public int Codepoint;
        public float Width;
        public float Advance;
        public bool HasRelativeShift;
        public float TextLengthSpacing;
        public bool Visible = true;
        public SvgTransform Transform = SvgTransform.Identity;
        public List<(SvgTransform GlyphTs, ResolvedFont Font, GlyphId Id, float FontSize)> Glyphs = [];
    }

    private struct Position
    {
        public float? X, Y, Dx, Dy;
    }

    /// <summary>Lays out <paramref name="text"/>, or returns null when it draws nothing.</summary>
    public static LaidOutText? Layout(SvgDocument doc, SvgNode text, ISvgFontResolver resolver, (float W, float H) viewport)
    {
        var layout = doc.TextLayoutFor(resolver, () => new TextLayout(doc, resolver, viewport));
        return layout.LayoutText(text);
    }

    private LaidOutText? LayoutText(SvgNode textNode)
    {
        Position[] positions = ResolvePositions(textNode);
        float[] rotate = ResolveRotate(textNode);
        List<Chunk> chunks = CollectChunks(textNode, positions);
        var parts = new List<TextPathPart>();
        (Vector2 Min, Vector2 Max)? bbox = null;
        void Expand(SvgPath path)
        {
            if (path.Bounds() is { } b)
            {
                bbox = bbox is { } acc ? (Vector2.Min(acc.Min, b.Min), Vector2.Max(acc.Max, b.Max)) : b;
            }
        }
        int charOffset = 0;
        float lastX = 0, lastY = 0;
        foreach (Chunk chunk in chunks)
        {
            string chunkText = chunk.Text.ToString();
            (float x, float y) = chunk.Path is null ? (chunk.X ?? lastX, chunk.Y ?? lastY) : (0f, 0f);
            List<Cluster> clusters = ProcessChunk(chunk, chunkText);
            if (clusters.Count == 0)
            {
                charOffset += CodepointCount(chunkText);
                continue;
            }
            ApplyLetterSpacing(chunk, clusters);
            ApplyWordSpacing(chunk, clusters);
            ApplyLengthAdjust(chunk, clusters);
            (float endX, float endY) = chunk.Path is { } flowPath
                ? ResolvePositionsPath(chunk, chunkText, charOffset, positions, rotate, flowPath, clusters, TextScale(textNode))
                : ResolvePositionsHorizontal(chunk, chunkText, charOffset, positions, rotate, clusters);
            foreach (Span span in chunk.Spans)
            {
                if (Resolve(span.Font) is not { } font)
                {
                    continue;
                }
                List<(float Width, SvgTransform Transform)> decorationSpans = CollectDecorationSpans(span, clusters);
                // On a path, the baseline shifts each cluster instead (they can be rotated).
                SvgTransform spanTs = chunk.Path is null
                    ? SvgTransform.Translate(x, y).Then(SvgTransform.Translate(0, ResolveBaseline(span, font)))
                    : SvgTransform.Translate(x, y);
                SvgPath? underline = null, overline = null, lineThrough = null;
                if (span.Underline is { } u && decorationSpans.Count > 0)
                {
                    underline = Decoration(-font.UnderlinePosition * font.Scale(span.FontSize), span, font, decorationSpans, spanTs);
                }
                if (span.Overline is { } o && decorationSpans.Count > 0)
                {
                    overline = Decoration(-font.AscentFor(span.FontSize), span, font, decorationSpans, spanTs);
                }
                if (span.LineThrough is { } l && decorationSpans.Count > 0)
                {
                    lineThrough = Decoration(-font.LineThroughPosition * font.Scale(span.FontSize), span, font, decorationSpans, spanTs);
                }
                var glyphs = new SvgPath();
                foreach (Cluster cluster in clusters)
                {
                    if (!cluster.Visible || !span.Contains(cluster.Index))
                    {
                        continue;
                    }
                    foreach ((SvgTransform glyphTs, ResolvedFont glyphFont, GlyphId id, float fontSize) in cluster.Glyphs)
                    {
                        float sx = glyphFont.Scale(fontSize);
                        SvgTransform t = spanTs.Then(cluster.Transform).Then(SvgTransform.Scale(sx, sx)).Then(glyphTs).Then(SvgTransform.Scale(1, -1));
                        var sink = new PathSink(glyphs);
                        glyphFont.Face.GetGlyphOutline(id, ref sink, new OutlineTransform(t.A, t.B, t.C, t.D, t.E, t.F));
                    }
                }
                // Draw order of usvg's flatten: overline, underline, glyphs, line-through.
                if (overline is not null)
                {
                    parts.Add(new TextPathPart(overline, span.Overline!, span.Visible));
                    Expand(overline);
                }
                if (underline is not null)
                {
                    parts.Add(new TextPathPart(underline, span.Underline!, span.Visible));
                    Expand(underline);
                }
                if (!glyphs.IsEmpty)
                {
                    parts.Add(new TextPathPart(glyphs, span.StyleNode, span.Visible));
                    Expand(glyphs);
                }
                if (lineThrough is not null)
                {
                    parts.Add(new TextPathPart(lineThrough, span.LineThrough!, span.Visible));
                    Expand(lineThrough);
                }
            }
            charOffset += CodepointCount(chunkText);
            lastX = x + endX;
            lastY = y + endY;
        }
        return parts.Count == 0 ? null : new LaidOutText(parts, bbox);
    }

    private struct PathSink(SvgPath path) : IGlyphOutlineSink
    {
        private bool _open;

        public void MoveTo(float x, float y)
        {
            if (_open)
            {
                path.Close();
            }
            path.MoveTo(new Vector2(x, y));
            _open = true;
        }

        public readonly void LineTo(float x, float y) => path.LineTo(new Vector2(x, y));

        public readonly void QuadraticTo(float cx, float cy, float x, float y) => path.QuadTo(new Vector2(cx, cy), new Vector2(x, y));

        public readonly void CubicTo(float c1x, float c1y, float c2x, float c2y, float x, float y) =>
            path.CubicTo(new Vector2(c1x, c1y), new Vector2(c2x, c2y), new Vector2(x, y));

        public void Close()
        {
            if (_open)
            {
                path.Close();
                _open = false;
            }
        }
    }

    // ---- Chunks and spans (parser/text.rs) ---------------------------------------------------

    private static bool IsTextContainer(SvgNode node) => node.Name is "text" or "tspan" or "tref" or "a";

    private static int CountChars(SvgNode node)
    {
        int count = 0;
        foreach (SvgNode child in node.Children)
        {
            count += child.IsTextNode ? CodepointCount(child.Text) : CountChars(child);
        }
        return count;
    }

    private static int CodepointCount(string text)
    {
        int count = 0;
        for (int i = 0; i < text.Length; i++)
        {
            if (!char.IsLowSurrogate(text[i]) || i == 0 || !char.IsHighSurrogate(text[i - 1]))
            {
                count++;
            }
        }
        return count;
    }

    private List<Chunk> CollectChunks(SvgNode textNode, Position[] positions)
    {
        var chunks = new List<Chunk>();
        int charsCount = 0;
        bool splitChunk = false;
        int chunkLength = 0;
        TextFlowPath? textFlow = null;
        void Walk(SvgNode parent)
        {
            foreach (SvgNode child in parent.Children)
            {
                if (!child.IsTextNode)
                {
                    if (child.Name == "textPath")
                    {
                        // A text path is only valid as a direct child of `text`; invalid ones and their content are skipped.
                        if (parent.Name != "text" || ResolveTextFlow(child) is not { } flow)
                        {
                            charsCount += CountChars(child);
                            continue;
                        }
                        textFlow = flow;
                        splitChunk = true;
                    }
                    Walk(child);
                    textFlow = null;
                    // The next character after a text path starts a new chunk too.
                    if (child.Name == "textPath")
                    {
                        splitChunk = true;
                    }
                    continue;
                }
                string content = child.Text;
                int chars = CodepointCount(content);
                if (!IsVisibleElement(parent))
                {
                    charsCount += chars;
                    continue;
                }
                float fontSize = ResolveFontSize(parent);
                if (!(fontSize > 0) || !float.IsFinite(fontSize))
                {
                    charsCount += chars;
                    continue;
                }
                Span template = MakeSpan(parent, fontSize);
                bool newSpan = true;
                for (int i = 0; i < content.Length; i++)
                {
                    int len = char.IsHighSurrogate(content[i]) && i + 1 < content.Length && char.IsLowSurrogate(content[i + 1]) ? 2 : 1;
                    ReadOnlySpan<char> c = content.AsSpan(i, len);
                    Position p = charsCount < positions.Length ? positions[charsCount] : default;
                    bool newChunk = p.X is not null || p.Y is not null || splitChunk || chunks.Count == 0;
                    splitChunk = false;
                    if (newChunk)
                    {
                        chunkLength = 0;
                        var chunk = new Chunk { X = p.X, Y = p.Y, Anchor = parent.FindProp("text-anchor") ?? "start", Path = textFlow };
                        Span s = Clone(template);
                        s.Start = 0;
                        s.End = len;
                        chunk.Spans.Add(s);
                        chunk.Text.Append(c);
                        chunks.Add(chunk);
                    }
                    else if (newSpan)
                    {
                        Span s = Clone(template);
                        s.Start = chunkLength;
                        s.End = chunkLength + len;
                        chunks[^1].Text.Append(c);
                        chunks[^1].Spans.Add(s);
                    }
                    else
                    {
                        chunks[^1].Text.Append(c);
                        chunks[^1].Spans[^1].End += len;
                    }
                    newSpan = false;
                    charsCount++;
                    chunkLength += len;
                    i += len - 1;
                }
            }
        }
        Walk(textNode);
        return chunks;
    }

    private static Span Clone(Span s) => new()
    {
        StyleNode = s.StyleNode,
        Font = s.Font,
        FontSize = s.FontSize,
        SmallCaps = s.SmallCaps,
        ApplyKerning = s.ApplyKerning,
        Visible = s.Visible,
        Underline = s.Underline,
        Overline = s.Overline,
        LineThrough = s.LineThrough,
        DominantBaseline = s.DominantBaseline,
        AlignmentBaseline = s.AlignmentBaseline,
        BaselineShift = s.BaselineShift,
        BaselineShiftKinds = s.BaselineShiftKinds,
        LetterSpacing = s.LetterSpacing,
        WordSpacing = s.WordSpacing,
        TextLength = s.TextLength,
        SpacingAndGlyphs = s.SpacingAndGlyphs,
    };

    private static bool IsVisibleElement(SvgNode node)
    {
        for (SvgNode? n = node; n is not null && n.Name != "text"; n = n.Parent)
        {
            if (n.Prop("display") == "none")
            {
                return false;
            }
        }
        return node.Prop("display") != "none";
    }

    private Span MakeSpan(SvgNode parent, float fontSize)
    {
        string dominant = parent.FindProp("dominant-baseline") ?? "auto";
        if (dominant == "no-change")
        {
            dominant = parent.Parent?.FindProp("dominant-baseline") ?? "auto";
        }
        bool kerning = !(parent.FindProp("kerning") is { } k && Lengths.TryParse(k, 0, out float kv) && kv == 0)
            && parent.FindProp("font-kerning") != "none";
        var shifts = new List<float?>();
        var kinds = new List<int>();
        ConvertBaselineShift(parent, shifts, kinds);
        return new Span
        {
            StyleNode = parent,
            Font = ConvertFont(parent),
            FontSize = fontSize,
            SmallCaps = parent.FindProp("font-variant") == "small-caps",
            ApplyKerning = kerning,
            Visible = parent.FindProp("visibility") is null or "visible",
            Underline = DecorationNode(parent, "underline"),
            Overline = DecorationNode(parent, "overline"),
            LineThrough = DecorationNode(parent, "line-through"),
            DominantBaseline = dominant,
            AlignmentBaseline = parent.FindProp("alignment-baseline", inherited: false) ?? "auto",
            BaselineShift = shifts,
            BaselineShiftKinds = kinds,
            LetterSpacing = ResolveLength(parent, "letter-spacing", fontSize),
            WordSpacing = ResolveLength(parent, "word-spacing", fontSize),
            // Negative lengths are ignored.
            TextLength = parent.Attr("textLength") is { } tl && TryParseLength(tl, fontSize, _viewport.W, out float length) && length >= 0 ? length : null,
            // Not inherited: the element's own attribute or its parent's (usvg's find_attribute).
            SpacingAndGlyphs = (parent.Attr("lengthAdjust") ?? parent.Parent?.Attr("lengthAdjust")) == "spacingAndGlyphs",
        };
    }

    private float ResolveLength(SvgNode node, string property, float fontSize)
    {
        if (node.FindPropNode(property) is not { } source || source.Prop(property) is not { } value)
        {
            return 0;
        }
        return TryParseLength(value, ResolveFontSize(source), _viewport.W, out float v) ? v : 0;
    }

    /// <summary>A length with em/ex relative to <paramref name="fontSize"/> (usvg's units at 96 dpi).</summary>
    private static bool TryParseLength(string text, float fontSize, float percentOf, out float value)
    {
        ReadOnlySpan<char> t = text.AsSpan().Trim();
        if (t.EndsWith("em", StringComparison.Ordinal) && float.TryParse(t[..^2], NumberStyles.Float, CultureInfo.InvariantCulture, out float em))
        {
            value = em * fontSize;
            return true;
        }
        if (t.EndsWith("ex", StringComparison.Ordinal) && float.TryParse(t[..^2], NumberStyles.Float, CultureInfo.InvariantCulture, out float ex))
        {
            value = ex * fontSize / 2;
            return true;
        }
        return Lengths.TryParse(t, percentOf, out value);
    }

    /// <summary>usvg's <c>resolve_decoration</c>: the element whose fill and stroke paint a decoration, if any.</summary>
    private static SvgNode? DecorationNode(SvgNode tspan, string decoration)
    {
        static bool Has(SvgNode n, string value) =>
            n.Prop("text-decoration") is { } v && v.Split(' ', StringSplitOptions.RemoveEmptyEntries).Contains(value);
        bool any = false;
        for (SvgNode? n = tspan; n is not null; n = n.Parent)
        {
            if (Has(n, decoration))
            {
                any = true;
                break;
            }
        }
        if (!any)
        {
            return null;
        }
        for (SvgNode? n = tspan; n is not null; n = n.Parent)
        {
            if (Has(n, decoration) || n.Name == "text")
            {
                return n;
            }
        }
        return null;
    }

    private void ConvertBaselineShift(SvgNode node, List<float?> shifts, List<int> kinds)
    {
        for (SvgNode? n = node; n is not null && n.Name != "text"; n = n.Parent)
        {
            if (n.Prop("baseline-shift") is not { } value)
            {
                continue;
            }
            string v = value.Trim();
            if (v.EndsWith('%') && float.TryParse(v[..^1], NumberStyles.Float, CultureInfo.InvariantCulture, out float pct))
            {
                shifts.Add(ResolveFontSize(n) * pct / 100);
                kinds.Add(0);
            }
            else if (TryParseLength(v, ResolveFontSize(n), 0, out float len))
            {
                shifts.Add(len);
                kinds.Add(0);
            }
            else
            {
                shifts.Add(null);
                kinds.Add(v switch { "sub" => 1, "super" => 2, _ => 3 });
            }
        }
        if (kinds.TrueForAll(k => k == 3))
        {
            shifts.Clear();
            kinds.Clear();
        }
    }

    private float ResolveFontSize(SvgNode node)
    {
        var chain = new List<SvgNode>();
        for (SvgNode? n = node; n is not null; n = n.Parent)
        {
            chain.Add(n);
        }
        float size = _doc.Options.FontSize;
        for (int i = chain.Count - 1; i >= 0; i--)
        {
            if (chain[i].Prop("font-size") is not { } value)
            {
                continue;
            }
            string v = value.Trim();
            if (v.EndsWith('%') && float.TryParse(v[..^1], NumberStyles.Float, CultureInfo.InvariantCulture, out float pct))
            {
                size = pct * size * 0.01f;
            }
            else if (TryParseLength(v, size, 0, out float len))
            {
                size = len;
            }
            else
            {
                int factor = v switch
                {
                    "xx-small" => -3,
                    "x-small" => -2,
                    "small" or "smaller" => -1,
                    "large" or "larger" => 1,
                    "x-large" => 2,
                    "xx-large" => 3,
                    _ => 0,
                };
                size *= MathF.Pow(1.2f, factor);
            }
        }
        return size;
    }

    private SvgFont ConvertFont(SvgNode node)
    {
        SvgFontStyle style = node.FindProp("font-style") switch
        {
            "italic" => SvgFontStyle.Italic,
            "oblique" => SvgFontStyle.Oblique,
            _ => SvgFontStyle.Normal,
        };
        SvgFontStretch stretch = node.FindProp("font-stretch") switch
        {
            "narrower" or "condensed" => SvgFontStretch.Condensed,
            "ultra-condensed" => SvgFontStretch.UltraCondensed,
            "extra-condensed" => SvgFontStretch.ExtraCondensed,
            "semi-condensed" => SvgFontStretch.SemiCondensed,
            "semi-expanded" => SvgFontStretch.SemiExpanded,
            "wider" or "expanded" => SvgFontStretch.Expanded,
            "extra-expanded" => SvgFontStretch.ExtraExpanded,
            "ultra-expanded" => SvgFontStretch.UltraExpanded,
            _ => SvgFontStretch.Normal,
        };
        float weight = ResolveFontWeight(node);
        List<SvgFontFamily> families = ParseFontFamilies(node.FindProp("font-family") ?? "");
        if (families.Count == 0)
        {
            families.Add(SvgFontFamily.Named(_doc.Options.FontFamily));
        }
        return new SvgFont(families, (ushort)MathF.Round(weight), style, stretch);
    }

    private static float ResolveFontWeight(SvgNode node)
    {
        var chain = new List<SvgNode>();
        for (SvgNode? n = node; n is not null; n = n.Parent)
        {
            chain.Add(n);
        }
        float weight = 400;
        for (int i = chain.Count - 1; i >= 0; i--)
        {
            weight = chain[i].Prop("font-weight") switch
            {
                null => weight,
                "normal" => 400,
                "bold" => 700,
                "bolder" => weight < 350 ? 400 : weight < 550 ? 700 : weight < 900 ? 900 : weight,
                "lighter" => weight < 550 ? MathF.Min(weight, 100) : weight < 750 ? 400 : 700,
                { } v => float.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out float w) && w >= 1 && w <= 1000 ? w : weight,
            };
        }
        return weight;
    }

    /// <summary>svgtypes' <c>parse_font_families</c>: quoted names, unquoted identifier sequences and generic keywords.</summary>
    internal static List<SvgFontFamily> ParseFontFamilies(string value)
    {
        var families = new List<SvgFontFamily>();
        foreach (string raw in value.Split(','))
        {
            string item = raw.Trim();
            if (item.Length == 0)
            {
                continue;
            }
            if (item.Length >= 2 && (item[0] == '"' || item[0] == '\'') && item[^1] == item[0])
            {
                families.Add(SvgFontFamily.Named(item[1..^1]));
                continue;
            }
            families.Add(item switch
            {
                "serif" => SvgFontFamily.Of(SvgGenericFamily.Serif),
                "sans-serif" => SvgFontFamily.Of(SvgGenericFamily.SansSerif),
                "cursive" => SvgFontFamily.Of(SvgGenericFamily.Cursive),
                "fantasy" => SvgFontFamily.Of(SvgGenericFamily.Fantasy),
                "monospace" => SvgFontFamily.Of(SvgGenericFamily.Monospace),
                _ => SvgFontFamily.Named(string.Join(' ', item.Split(' ', StringSplitOptions.RemoveEmptyEntries))),
            });
        }
        return families;
    }

    private Position[] ResolvePositions(SvgNode textNode)
    {
        var list = new Position[CountChars(textNode)];
        int offset = 0;
        void Walk(SvgNode node)
        {
            if (node.IsTextNode)
            {
                offset += CodepointCount(node.Text);
                return;
            }
            if (node.Name is "text" or "tspan")
            {
                int chars = CountChars(node);
                float fontSize = ResolveFontSize(node);
                Push(node.Attr("x"), chars, fontSize, _viewport.W, (ref Position p, float v) => p.X = v);
                Push(node.Attr("y"), chars, fontSize, _viewport.H, (ref Position p, float v) => p.Y = v);
                Push(node.Attr("dx"), chars, fontSize, _viewport.W, (ref Position p, float v) => p.Dx = v);
                Push(node.Attr("dy"), chars, fontSize, _viewport.H, (ref Position p, float v) => p.Dy = v);
            }
            foreach (SvgNode child in node.Children)
            {
                Walk(child);
            }
        }
        void Push(string? attr, int chars, float fontSize, float percentOf, Setter set)
        {
            if (attr is null)
            {
                return;
            }
            List<float> values = ParseLengthList(attr, fontSize, percentOf);
            int len = Math.Min(values.Count, chars);
            for (int i = 0; i < len && offset + i < list.Length; i++)
            {
                set(ref list[offset + i], values[i]);
            }
        }
        Walk(textNode);
        return list;
    }

    private delegate void Setter(ref Position p, float value);

    private static List<float> ParseLengthList(string text, float fontSize, float percentOf)
    {
        var values = new List<float>();
        foreach (string item in text.Split([' ', ',', '\t', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries))
        {
            if (!TryParseLength(item, fontSize, percentOf, out float v))
            {
                return [];
            }
            values.Add(v);
        }
        return values;
    }

    private static float[] ResolveRotate(SvgNode textNode)
    {
        var list = new float[CountChars(textNode)];
        float last = 0;
        int offset = 0;
        void Walk(SvgNode node)
        {
            if (node.IsTextNode)
            {
                offset += CodepointCount(node.Text);
                return;
            }
            if (node.Attr("rotate") is { } r)
            {
                List<float> angles = Lengths.ParseList(r);
                int chars = CountChars(node);
                for (int i = 0; i < chars && offset + i < list.Length; i++)
                {
                    if (i < angles.Count)
                    {
                        last = angles[i];
                    }
                    list[offset + i] = last;
                }
            }
            foreach (SvgNode child in node.Children)
            {
                Walk(child);
            }
        }
        Walk(textNode);
        return list;
    }

    // ---- Fonts --------------------------------------------------------------------------------

    private ResolvedFont? Resolve(SvgFont font)
    {
        if (_resolved.TryGetValue(font, out ResolvedFont? cached))
        {
            return cached;
        }
        ResolvedFont? resolved = _resolver.SelectFont(font) is { } key ? Load(key, font) : null;
        _resolved[font] = resolved;
        return resolved;
    }

    private ResolvedFont? Load(SvgFontKey key, SvgFont request)
    {
        if (_byKey.TryGetValue(key, out ResolvedFont? cached))
        {
            return cached;
        }
        ResolvedFont? resolved = null;
        if (_resolver.Load(key) is { } data && FontFace.TryLoad(data.Data, data.Index, out FontFace? face))
        {
            resolved = Metrics(key, Instance(face, request));
        }
        _byKey[key] = resolved;
        return resolved;
    }

    /// <summary>usvg maps font-weight (and italic/oblique) onto a variable font's axes.</summary>
    private static FontFace Instance(FontFace face, SvgFont request)
    {
        if (!face.IsVariable)
        {
            return face;
        }
        var variations = new List<Variation> { new("wght", request.Weight) };
        if (request.Style == SvgFontStyle.Italic)
        {
            variations.Add(new Variation("ital", 1));
        }
        else if (request.Style == SvgFontStyle.Oblique)
        {
            variations.Add(new Variation("slnt", -12));
        }
        return face.WithVariations(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(variations));
    }

    /// <summary>usvg's <c>resolve_font</c>.</summary>
    private static ResolvedFont? Metrics(SvgFontKey key, FontFace face)
    {
        int upem = face.UnitsPerEm;
        if (upem < 16 || upem > 16384)
        {
            return null;
        }
        FontMetrics m = face.Metrics;
        float ascent = m.Ascent, descent = -MathF.Abs(m.Descent);
        int xHeight = m.XHeight > 0 ? (int)MathF.Round(m.XHeight) : (int)MathF.Round((ascent - descent) * 0.45f);
        if (xHeight <= 0 || xHeight > ushort.MaxValue)
        {
            return null;
        }
        short lineThrough = m.StrikeoutPosition != 0 ? (short)MathF.Round(m.StrikeoutPosition) : (short)(xHeight / 2);
        (short underlinePosition, ushort underlineThickness) = m.UnderlineThickness != 0 || m.UnderlinePosition != 0
            ? ((short)MathF.Round(m.UnderlinePosition), m.UnderlineThickness > 0 ? (ushort)MathF.Round(m.UnderlineThickness) : (ushort)(upem / 12))
            : ((short)(-upem / 9), (ushort)(upem / 12));
        (short sub, short super) = SubSuperscript(face) ?? ((short)MathF.Round(upem / 5f), (short)MathF.Round(upem / 3f));
        return new ResolvedFont
        {
            Key = key,
            Face = face,
            UnitsPerEm = upem,
            Ascent = (short)MathF.Round(ascent),
            Descent = (short)MathF.Round(descent),
            XHeight = (ushort)xHeight,
            UnderlinePosition = underlinePosition,
            UnderlineThickness = underlineThickness,
            LineThroughPosition = lineThrough,
            SubscriptOffset = sub,
            SuperscriptOffset = super,
        };
    }

    /// <summary>OS/2 ySubscriptYOffset and ySuperscriptYOffset.</summary>
    private static (short Sub, short Super)? SubSuperscript(FontFace face)
    {
        ReadOnlySpan<byte> data = face.Data.Span;
        try
        {
            int start = 0;
            if (data.Length >= 16 && data[..4].SequenceEqual("ttcf"u8))
            {
                start = (int)BinaryPrimitives.ReadUInt32BigEndian(data[(12 + (4 * face.FaceIndex))..]);
            }
            int tables = BinaryPrimitives.ReadUInt16BigEndian(data[(start + 4)..]);
            for (int i = 0; i < tables; i++)
            {
                ReadOnlySpan<byte> record = data.Slice(start + 12 + (16 * i), 16);
                if (record[..4].SequenceEqual("OS/2"u8))
                {
                    int offset = (int)BinaryPrimitives.ReadUInt32BigEndian(record[8..]);
                    return (BinaryPrimitives.ReadInt16BigEndian(data[(offset + 16)..]), BinaryPrimitives.ReadInt16BigEndian(data[(offset + 24)..]));
                }
            }
        }
        catch (ArgumentOutOfRangeException)
        {
        }
        return null;
    }

    // ---- Shaping (text/layout.rs) ---------------------------------------------------------------

    private List<Cluster> ProcessChunk(Chunk chunk, string text)
    {
        var positions = new HashSet<int>();
        List<Glyph> glyphs = [];
        foreach (Span span in chunk.Spans)
        {
            if (Resolve(span.Font) is not { } font)
            {
                continue;
            }
            List<Glyph> tmp = ShapeText(text, font, span);
            if (glyphs.Count == 0)
            {
                glyphs = tmp;
                continue;
            }
            positions.Clear();
            for (int t = 0; t < tmp.Count; t++)
            {
                Glyph newGlyph = tmp[t];
                if (!span.Contains(newGlyph.Index))
                {
                    continue;
                }
                int idx = glyphs.FindIndex(g => g.Index == newGlyph.Index);
                if (idx < 0 || positions.Contains(idx))
                {
                    continue;
                }
                positions.Add(idx);
                int prevLength = glyphs[idx].ClusterLength;
                if (prevLength < newGlyph.ClusterLength)
                {
                    for (int j = 1; j < newGlyph.ClusterLength && idx + 1 < glyphs.Count; j++)
                    {
                        glyphs.RemoveAt(idx + 1);
                    }
                }
                else if (prevLength > newGlyph.ClusterLength)
                {
                    for (int j = 1; j < prevLength; j++)
                    {
                        if (t + 1 < tmp.Count)
                        {
                            glyphs.Insert(idx + j, tmp[++t]);
                        }
                    }
                }
                glyphs[idx] = newGlyph;
            }
        }
        var clusters = new List<Cluster>();
        int start = 0;
        while (start < glyphs.Count)
        {
            int end = start + 1;
            while (end < glyphs.Count && glyphs[end].Index == glyphs[start].Index)
            {
                end++;
            }
            int index = glyphs[start].Index;
            if (chunk.Spans.Find(s => s.Contains(index)) is { } span)
            {
                clusters.Add(FormCluster(glyphs, start, end, text, span.FontSize));
            }
            start = end;
        }
        return clusters;
    }

    private static Cluster FormCluster(List<Glyph> glyphs, int start, int end, string text, float fontSize)
    {
        var cluster = new Cluster { Index = glyphs[start].Index };
        cluster.Codepoint = char.IsHighSurrogate(text[cluster.Index]) && cluster.Index + 1 < text.Length
            ? char.ConvertToUtf32(text[cluster.Index], text[cluster.Index + 1])
            : text[cluster.Index];
        float x = 0;
        for (int i = start; i < end; i++)
        {
            Glyph g = glyphs[i];
            float sx = g.Font.Scale(fontSize);
            cluster.Glyphs.Add((SvgTransform.Translate(x + g.Dx, -g.Dy), g.Font, g.Id, fontSize));
            x += g.Width;
            float width = g.Width * sx;
            cluster.Advance += width;
            cluster.Width = MathF.Max(cluster.Width, width);
        }
        return cluster;
    }

    /// <summary>usvg's <c>shape_text</c>: shaping with fallback fonts for missing glyphs.</summary>
    private List<Glyph> ShapeText(string text, ResolvedFont font, Span span)
    {
        List<Glyph> glyphs = ShapeWithFont(text, font, span);
        var used = new List<SvgFontKey> { font.Key };
        while (true)
        {
            int missing = glyphs.FindIndex(g => g.IsMissing);
            if (missing < 0)
            {
                break;
            }
            int index = glyphs[missing].Index;
            int c = char.IsHighSurrogate(text[index]) && index + 1 < text.Length ? char.ConvertToUtf32(text[index], text[index + 1]) : text[index];
            if (_resolver.SelectFallback(c, span.Font, used) is not { } key || used.Contains(key) || Load(key, span.Font) is not { } fallback)
            {
                break;
            }
            List<Glyph> fallbackGlyphs = ShapeWithFont(text, fallback, span);
            if (fallbackGlyphs.TrueForAll(g => !g.IsMissing))
            {
                glyphs = fallbackGlyphs;
                break;
            }
            if (glyphs.Count != fallbackGlyphs.Count)
            {
                break;
            }
            for (int i = 0; i < glyphs.Count; i++)
            {
                if (glyphs[i].IsMissing && !fallbackGlyphs[i].IsMissing)
                {
                    glyphs[i] = fallbackGlyphs[i];
                }
            }
            used.Add(fallback.Key);
        }
        return glyphs;
    }

    /// <summary>usvg's <c>shape_text_with_font</c>: bidi visual runs, each shaped on its own.</summary>
    private static List<Glyph> ShapeWithFont(string text, ResolvedFont font, Span span)
    {
        var glyphs = new List<Glyph>();
        if (text.Length == 0)
        {
            return glyphs;
        }
        BidiParagraph bidi = BidiParagraph.Shared;
        bidi.Compute(text, BidiDirection.LeftToRight);
        byte[] levels = bidi.Utf16Levels.ToArray();
        Span<FontFeature> features = stackalloc FontFeature[2];
        int featureCount = 0;
        if (span.SmallCaps)
        {
            features[featureCount++] = FontFeature.On("smcp");
        }
        if (!span.ApplyKerning)
        {
            features[featureCount++] = FontFeature.Off("kern");
        }
        foreach ((int runStart, int runEnd) in VisualRuns(levels))
        {
            string sub = text[runStart..runEnd];
            bool ltr = (levels[runStart] & 1) == 0;
            ReadOnlySpan<ShapedGlyph> shaped = TextShaper.Shared.Shape(sub, font.Face, font.UnitsPerEm,
                ltr ? Direction.LeftToRight : Direction.RightToLeft, Script.Invalid, Language.Invalid, features[..featureCount]);
            for (int i = 0; i < shaped.Length; i++)
            {
                ShapedGlyph g = shaped[i];
                int clusterStart = g.Cluster;
                int next = ltr ? i + 1 : i - 1;
                int clusterEnd = next >= 0 && next < shaped.Length ? shaped[next].Cluster : sub.Length;
                glyphs.Add(new Glyph
                {
                    Id = g.Glyph,
                    Index = runStart + clusterStart,
                    ClusterLength = Math.Max(0, clusterEnd - clusterStart),
                    Dx = g.XOffset,
                    Dy = g.YOffset,
                    Width = g.XAdvance,
                    Font = font,
                });
            }
        }
        return glyphs;
    }

    /// <summary>unicode-bidi's <c>visual_runs</c> for one line: level runs reordered by rule L2.</summary>
    internal static List<(int Start, int End)> VisualRuns(ReadOnlySpan<byte> levels)
    {
        var runs = new List<(int Start, int End, byte Level)>();
        int start = 0;
        for (int i = 1; i <= levels.Length; i++)
        {
            if (i == levels.Length || levels[i] != levels[start])
            {
                runs.Add((start, i, levels[start]));
                start = i;
            }
        }
        byte max = 0, minOdd = byte.MaxValue;
        foreach ((_, _, byte level) in runs)
        {
            max = Math.Max(max, level);
            if ((level & 1) == 1)
            {
                minOdd = Math.Min(minOdd, level);
            }
        }
        for (int level = max; level >= minOdd && level > 0; level--)
        {
            int i = 0;
            while (i < runs.Count)
            {
                if (runs[i].Level < level)
                {
                    i++;
                    continue;
                }
                int j = i;
                while (j < runs.Count && runs[j].Level >= level)
                {
                    j++;
                }
                runs.Reverse(i, j - i);
                i = j;
            }
        }
        return runs.ConvertAll(r => (r.Start, r.End));
    }

    // ---- Spacing and positions ---------------------------------------------------------------------

    private static readonly HashSet<uint> NoLetterSpacingScripts =
    [
        Iso("Arab"), Iso("Syrc"), Iso("Nkoo"), Iso("Mani"), Iso("Phlp"), Iso("Mand"), Iso("Mong"), Iso("Phag"),
        Iso("Deva"), Iso("Beng"), Iso("Guru"), Iso("Modi"), Iso("Shrd"), Iso("Sylo"), Iso("Tirh"), Iso("Ogam"),
    ];

    private static uint Iso(string tag) => ((uint)tag[0] << 24) | ((uint)tag[1] << 16) | ((uint)tag[2] << 8) | tag[3];

    private static void ApplyLetterSpacing(Chunk chunk, List<Cluster> clusters)
    {
        if (chunk.Spans.TrueForAll(s => s.LetterSpacing == 0))
        {
            return;
        }
        for (int i = 0; i < clusters.Count; i++)
        {
            Cluster cluster = clusters[i];
            uint script = UnicodeScripts.GetIsoTag(UnicodeProperties.GetScript(cluster.Codepoint));
            if (NoLetterSpacingScripts.Contains(script) || chunk.Spans.Find(s => s.Contains(cluster.Index)) is not { } span)
            {
                continue;
            }
            if (i != clusters.Count - 1)
            {
                cluster.Advance += span.LetterSpacing;
            }
            if (!(cluster.Advance > 0) || !float.IsFinite(cluster.Advance))
            {
                cluster.Width = 0;
                cluster.Advance = 0;
                cluster.Glyphs = [];
            }
        }
    }

    private static void ApplyWordSpacing(Chunk chunk, List<Cluster> clusters)
    {
        if (chunk.Spans.TrueForAll(s => s.WordSpacing == 0))
        {
            return;
        }
        foreach (Cluster cluster in clusters)
        {
            if (cluster.Codepoint is 0x20 or 0xA0 or 0x1361 or 0x10100 or 0x10101 or 0x1039F or 0x1091F
                && chunk.Spans.Find(s => s.Contains(cluster.Index)) is { } span)
            {
                cluster.Advance += span.WordSpacing;
            }
        }
    }

    private static int CodepointIndex(string text, int utf16Index) => CodepointCount(text[..utf16Index]);

    /// <summary>usvg's <c>resolve_clusters_positions_horizontal</c>; returns the pen position after the chunk.</summary>
    private static (float X, float Y) ResolvePositionsHorizontal(Chunk chunk, string text, int offset, Position[] positions, float[] rotate, List<Cluster> clusters)
    {
        int n = clusters.Count;
        int[] logical = [.. Enumerable.Range(0, n).OrderBy(i => clusters[i].Index)];
        var shifts = new (float X, float Y)[n];
        float sx = 0, sy = 0;
        foreach (int i in logical)
        {
            int cp = offset + CodepointIndex(text, clusters[i].Index);
            if (cp < positions.Length)
            {
                sx += positions[cp].Dx ?? 0;
                sy += positions[cp].Dy ?? 0;
            }
            shifts[i] = (sx, sy);
        }
        int first = logical[0], last = logical[^1];
        for (int i = 1; i < n; i++)
        {
            if (shifts[i] != shifts[i - 1])
            {
                clusters[i].HasRelativeShift = true;
            }
        }
        float left = float.PositiveInfinity, right = float.NegativeInfinity, advance = 0;
        for (int i = 0; i < n; i++)
        {
            float start = advance + shifts[i].X;
            float end = start + clusters[i].Advance - clusters[i].TextLengthSpacing;
            left = MathF.Min(left, MathF.Min(start, end));
            right = MathF.Max(right, MathF.Max(start, end));
            advance += clusters[i].Advance;
        }
        float width = right - left;
        float x = shifts[first].X - left + chunk.Anchor switch
        {
            "middle" => -width / 2,
            "end" => -width,
            _ => 0,
        };
        for (int i = 0; i < n; i++)
        {
            Cluster cluster = clusters[i];
            int cp = offset + CodepointIndex(text, cluster.Index);
            cluster.Transform = cluster.Transform.Then(SvgTransform.Translate(x + shifts[i].X, shifts[i].Y));
            if (cp < rotate.Length && MathF.Abs(rotate[cp]) > 1e-6f)
            {
                cluster.Transform = cluster.Transform.Then(SvgTransform.Rotate(rotate[cp]));
                cluster.HasRelativeShift = true;
            }
            x += cluster.Advance;
        }
        return (x + shifts[last].X, shifts[last].Y);
    }

    /// <summary>usvg's <c>apply_length_adjust</c>: <c>textLength</c> by spacing or by scaling the glyphs.</summary>
    private static void ApplyLengthAdjust(Chunk chunk, List<Cluster> clusters)
    {
        bool horizontal = chunk.Path is null;
        foreach (Span span in chunk.Spans)
        {
            if (span.TextLength is not { } target)
            {
                continue;
            }
            var indexes = new SortedSet<int>();
            for (int i = 0; i < clusters.Count; i++)
            {
                if (span.Contains(clusters[i].Index))
                {
                    indexes.Add(i);
                }
            }
            if (indexes.Count == 0)
            {
                continue;
            }
            // The original widths: letter and word spacing are discarded.
            float width = 0;
            foreach (int i in indexes)
            {
                width += clusters[i].Width;
            }
            if (!span.SpacingAndGlyphs)
            {
                float factor = indexes.Count > 1 ? (target - width) / (indexes.Count - 1) : 0;
                foreach (int i in indexes)
                {
                    clusters[i].Advance = clusters[i].Width + factor;
                    clusters[i].TextLengthSpacing = factor;
                }
            }
            else
            {
                float factor = target / width;
                if (factor < 0.001f)
                {
                    continue; // Prevents scaling to nothing.
                }
                foreach (int i in indexes)
                {
                    clusters[i].Transform = clusters[i].Transform.Then(SvgTransform.Scale(factor, 1));
                    if (!horizontal)
                    {
                        clusters[i].Advance *= factor;
                        clusters[i].Width *= factor;
                    }
                }
            }
        }
    }

    /// <summary>The scale of the text element's user space on the canvas, which sets the arc length accuracy.</summary>
    private float TextScale(SvgNode textNode)
    {
        SvgTransform t = SvgTransform.Identity;
        for (SvgNode? n = textNode; n is not null; n = n.Parent)
        {
            if (n.Parent is not null && n.Attr("transform") is { } transform)
            {
                t = TransformParser.Parse(transform).Then(t);
            }
        }
        if (_doc.ViewBox is { } vb)
        {
            t = SvgTransform.Scale(_doc.Width / vb.W, _doc.Height / vb.H).Then(t);
        }
        float sx = MathF.Sqrt((t.A * t.A) + (t.C * t.C)), sy = MathF.Sqrt((t.B * t.B) + (t.D * t.D));
        return MathF.Sqrt(sx * sy);
    }

    /// <summary>usvg's <c>resolve_text_flow</c>: the path of a <c>textPath</c> and its start offset; null when invalid.</summary>
    private TextFlowPath? ResolveTextFlow(SvgNode node)
    {
        SvgPath? path = null;
        float? authorLength = null;
        // `path` takes precedence over `href`, unless it yields no path data.
        if (node.Attr("path") is { } data && PathDataParser.Parse(data) is { IsEmpty: false } inline && inline.VerbCount >= 2)
        {
            path = inline;
        }
        else if (node.Attr("href") is { } href && href.StartsWith('#') && _doc.Ids.TryGetValue(href[1..], out SvgNode? linked)
            && Shapes.Build(linked, _viewport) is { IsEmpty: false } shape && linked.Id is { Length: > 0 })
        {
            path = shape;
            if (linked.Attr("transform") is { } transform)
            {
                path = Transformed(shape, TransformParser.Parse(transform));
            }
            if (linked.Attr("pathLength") is { } pl && float.TryParse(pl, NumberStyles.Float, CultureInfo.InvariantCulture, out float length)
                && float.IsFinite(length) && length >= 0)
            {
                authorLength = length;
            }
        }
        if (path is null)
        {
            return null;
        }
        float startOffset;
        string? offsetText = node.Attr("startOffset")?.Trim();
        if (offsetText is not null && offsetText.EndsWith('%') && float.TryParse(offsetText[..^1], NumberStyles.Float, CultureInfo.InvariantCulture, out float percent))
        {
            // A percentage of the whole path.
            startOffset = (float)(PathLength(path) * (percent / 100.0));
        }
        else
        {
            float offset = offsetText is not null && TryParseLength(offsetText, ResolveFontSize(node), _viewport.W, out float o) ? o : 0;
            startOffset = authorLength switch
            {
                { } a when a > 0 => (float)(offset * PathLength(path) / a),
                // A zero pathLength makes any non-zero offset infinite.
                { } when offset != 0 => MathF.CopySign(float.MaxValue, offset),
                _ => offset,
            };
        }
        return new TextFlowPath(path, startOffset);
    }

    private static SvgPath Transformed(SvgPath path, SvgTransform t)
    {
        var result = new SvgPath();
        int pi = 0;
        foreach (PathVerb verb in path.Verbs)
        {
            switch (verb)
            {
                case PathVerb.MoveTo:
                    result.MoveTo(t.Apply(path.Points[pi++]));
                    break;
                case PathVerb.LineTo:
                    result.LineTo(t.Apply(path.Points[pi++]));
                    break;
                case PathVerb.QuadTo:
                    result.QuadTo(t.Apply(path.Points[pi]), t.Apply(path.Points[pi + 1]));
                    pi += 2;
                    break;
                case PathVerb.CubicTo:
                    result.CubicTo(t.Apply(path.Points[pi]), t.Apply(path.Points[pi + 1]), t.Apply(path.Points[pi + 2]));
                    pi += 3;
                    break;
                case PathVerb.Close:
                    result.Close();
                    break;
            }
        }
        return result;
    }

    /// <summary>The path's segments as kurbo cubics (lines and closes as straight cubics, quadratics raised).</summary>
    private static List<CubicBez> Curves(SvgPath path)
    {
        var curves = new List<CubicBez>();
        int pi = 0;
        double mx = 0, my = 0, px = 0, py = 0;
        foreach (PathVerb verb in path.Verbs)
        {
            switch (verb)
            {
                case PathVerb.MoveTo:
                    mx = px = path.Points[pi].X;
                    my = py = path.Points[pi].Y;
                    pi++;
                    curves.Add(default); // a marker for MoveTo; skipped
                    continue;
                case PathVerb.LineTo:
                    curves.Add(CubicBez.FromLine(px, py, path.Points[pi].X, path.Points[pi].Y));
                    pi++;
                    break;
                case PathVerb.QuadTo:
                    curves.Add(CubicBez.FromQuad(px, py, path.Points[pi].X, path.Points[pi].Y, path.Points[pi + 1].X, path.Points[pi + 1].Y));
                    pi += 2;
                    break;
                case PathVerb.CubicTo:
                    curves.Add(new CubicBez(px, py, path.Points[pi].X, path.Points[pi].Y, path.Points[pi + 1].X, path.Points[pi + 1].Y, path.Points[pi + 2].X, path.Points[pi + 2].Y));
                    pi += 3;
                    break;
                case PathVerb.Close:
                    curves.Add(CubicBez.FromLine(px, py, (float)mx, (float)my));
                    break;
            }
            // usvg keeps the end point in f32.
            px = (float)curves[^1].X3;
            py = (float)curves[^1].Y3;
        }
        return curves;
    }

    private static bool IsMoveMarker(CubicBez c) => c == default;

    private static double PathLength(SvgPath path)
    {
        double length = 0;
        foreach (CubicBez c in Curves(path))
        {
            if (!IsMoveMarker(c))
            {
                length += c.Arclen(0.5);
            }
        }
        return length;
    }

    /// <summary>usvg's <c>resolve_clusters_positions_path</c>.</summary>
    private (float X, float Y) ResolvePositionsPath(Chunk chunk, string text, int offset, Position[] positions, float[] rotate, TextFlowPath flow,
        List<Cluster> clusters, float textScale)
    {
        int n = clusters.Count;
        int[] logical = [.. Enumerable.Range(0, n).OrderBy(i => clusters[i].Index)];
        var shifts = new (float X, float Y)[n];
        float sx = 0, sy = 0;
        foreach (int i in logical)
        {
            int cp = offset + CodepointIndex(text, clusters[i].Index);
            if (cp < positions.Length)
            {
                sx += positions[cp].Dx ?? 0;
                sy += positions[cp].Dy ?? 0;
            }
            shifts[i] = (sx, sy);
        }
        // The chunk's x is an additional offset along the path.
        float length = 0;
        foreach (Cluster c in clusters)
        {
            length += c.Advance;
        }
        float anchor = chunk.Anchor switch
        {
            "middle" => -length / 2,
            "end" => -length,
            _ => 0,
        };
        float startOffset = (chunk.X ?? 0) + flow.StartOffset + anchor;
        (float X, float Y, float Angle)?[] normals = CollectNormals(clusters, shifts, flow.Path, startOffset, textScale);
        float lastX = 0, lastY = 0;
        for (int i = 0; i < n; i++)
        {
            Cluster cluster = clusters[i];
            if (normals[i] is not { } normal)
            {
                cluster.Visible = false; // Outside the path.
                continue;
            }
            // Decorations break at every cluster on a path.
            cluster.HasRelativeShift = true;
            SvgTransform original = cluster.Transform;
            // Clusters are rotated around their x-midpoint on the baseline.
            float halfWidth = cluster.Width / 2;
            SvgTransform t = SvgTransform.Translate(normal.X - halfWidth, normal.Y)
                .Then(SvgTransform.Translate(halfWidth, 0)).Then(SvgTransform.Rotate(normal.Angle)).Then(SvgTransform.Translate(-halfWidth, 0));
            int cp = offset + CodepointIndex(text, cluster.Index);
            float baselineShift = chunk.Spans.Find(s => s.Contains(cluster.Index)) is { } span && Resolve(span.Font) is { } font
                ? -ResolveBaseline(span, font)
                : 0;
            // Only dy: dx was applied with the offset along the path.
            float dy = shifts[i].Y;
            if (MathF.Abs(dy) > 4 * float.Epsilon || MathF.Abs(baselineShift) > 4 * float.Epsilon)
            {
                t = t.Then(SvgTransform.Translate(0, dy - baselineShift));
            }
            if (cp < rotate.Length && MathF.Abs(rotate[cp]) > 4 * float.Epsilon)
            {
                t = t.Then(SvgTransform.Rotate(rotate[cp]));
            }
            // A lengthAdjust scale applies after the positioning on the path.
            cluster.Transform = t.Then(original);
            lastX = normal.X + cluster.Advance;
            lastY = normal.Y;
        }
        return (lastX, lastY);
    }

    private static (float X, float Y, float Angle)?[] CollectNormals(List<Cluster> clusters, (float X, float Y)[] shifts, SvgPath path, float offset, float textScale)
    {
        int n = clusters.Count;
        var normals = new List<(float X, float Y, float Angle)?>(n);
        var offsets = new double[n];
        float advance = offset;
        for (int i = 0; i < n; i++)
        {
            float halfWidth = clusters[i].Width / 2;
            float o = advance + shifts[i].X + halfWidth;
            if (o < 0)
            {
                normals.Add(null); // Before the start of the path.
            }
            offsets[i] = o;
            advance += clusters[i].Advance;
        }
        // Accuracy depends on the scale: tiny paths scaled up need more.
        double accuracy = 0.5f / MathF.Max(textScale, 1);
        double length = 0;
        foreach (CubicBez curve in Curves(path))
        {
            if (IsMoveMarker(curve))
            {
                continue;
            }
            double curveLength = curve.Arclen(accuracy);
            for (int k = normals.Count; k < n; k++)
            {
                double o = offsets[k];
                if (o >= length && o <= length + curveLength)
                {
                    double t = Math.Clamp(curve.InvArclen(o - length, accuracy), 0, 1);
                    (double x, double y) = curve.Eval(t);
                    (double dx, double dy) = curve.Deriv(t);
                    double angle = (Math.Atan2(dx, -dy) * (180 / Math.PI)) - 90;
                    normals.Add(((float)x, (float)y, (float)angle));
                    if (normals.Count == n)
                    {
                        break;
                    }
                }
            }
            length += curveLength;
        }
        while (normals.Count < n)
        {
            normals.Add(null); // Past the end of the path.
        }
        return [.. normals];
    }

    // ---- Baselines and decorations -------------------------------------------------------------------

    private static float ResolveBaseline(Span span, ResolvedFont font)
    {
        float baselineShift = 0;
        for (int i = span.BaselineShiftKinds.Count - 1; i >= 0; i--)
        {
            baselineShift += span.BaselineShiftKinds[i] switch
            {
                0 => span.BaselineShift[i] ?? 0,
                1 => -font.SubscriptOffset * font.Scale(span.FontSize),
                2 => font.SuperscriptOffset * font.Scale(span.FontSize),
                _ => 0,
            };
        }
        float shift = -baselineShift;
        string alignment = span.AlignmentBaseline;
        if (alignment is "auto" or "baseline")
        {
            alignment = span.DominantBaseline switch
            {
                "ideographic" or "alphabetic" or "hanging" or "mathematical" or "central" or "middle" or "text-after-edge" or "text-before-edge" => span.DominantBaseline,
                _ => "auto",
            };
        }
        float fs = span.FontSize;
        shift += alignment switch
        {
            "before-edge" or "text-before-edge" => font.AscentFor(fs),
            "middle" => font.XHeight * font.Scale(fs) * 0.5f,
            "central" => font.AscentFor(fs) - (font.Height(fs) * 0.5f),
            "after-edge" or "text-after-edge" => font.DescentFor(fs),
            "ideographic" => font.DescentFor(fs),
            "hanging" => font.AscentFor(fs) * 0.8f,
            "mathematical" => font.AscentFor(fs) * 0.5f,
            _ => 0,
        };
        return shift;
    }

    private static List<(float Width, SvgTransform Transform)> CollectDecorationSpans(Span span, List<Cluster> clusters)
    {
        var spans = new List<(float, SvgTransform)>();
        bool started = false;
        float width = 0;
        SvgTransform transform = SvgTransform.Identity;
        foreach (Cluster cluster in clusters)
        {
            if (span.Contains(cluster.Index))
            {
                if (started && cluster.HasRelativeShift)
                {
                    started = false;
                    spans.Add((width, transform));
                }
                if (!started)
                {
                    width = cluster.Advance;
                    started = true;
                    transform = cluster.Transform;
                }
                else
                {
                    width += cluster.Advance;
                }
            }
            else if (started)
            {
                spans.Add((width, transform));
                started = false;
            }
        }
        if (started)
        {
            spans.Add((width, transform));
        }
        return spans;
    }

    private static SvgPath? Decoration(float dy, Span span, ResolvedFont font, List<(float Width, SvgTransform Transform)> spans, SvgTransform spanTs)
    {
        float thickness = font.UnderlineThickness * font.Scale(span.FontSize);
        var path = new SvgPath();
        foreach ((float width, SvgTransform transform) in spans)
        {
            if (!(width > 0) || !(thickness > 0))
            {
                continue;
            }
            SvgTransform t = spanTs.Then(transform).Then(SvgTransform.Translate(0, dy));
            path.MoveTo(t.Apply(new Vector2(0, -thickness / 2)));
            path.LineTo(t.Apply(new Vector2(width, -thickness / 2)));
            path.LineTo(t.Apply(new Vector2(width, thickness / 2)));
            path.LineTo(t.Apply(new Vector2(0, thickness / 2)));
            path.Close();
        }
        return path.IsEmpty ? null : path;
    }
}
