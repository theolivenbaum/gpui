using System.Xml;

namespace Gpui.Svg;

/// <summary>A parsed SVG element with its attributes and cascaded presentation properties.</summary>
internal sealed class SvgNode(string name, SvgNode? parent)
{
    public string Name { get; } = name;

    public SvgNode? Parent { get; } = parent;

    public Dictionary<string, string> Attributes { get; } = new(StringComparer.Ordinal);

    /// <summary>Presentation properties after the cascade (attributes, then style sheets, then <c>style</c>).</summary>
    public Dictionary<string, string> Properties { get; } = new(StringComparer.Ordinal);

    public List<SvgNode> Children { get; } = [];

    public string Text { get; set; } = "";

    /// <summary>Character data inside a <c>text</c> element, kept in document order as a child node.</summary>
    public const string TextNodeName = "#text";

    public bool IsTextNode => Name == TextNodeName;

    /// <summary>
    /// The element's value of a presentation property, or an ancestor's when it inherits; a
    /// non-inherited property can still come from the direct parent (usvg's <c>find_attribute</c>).
    /// </summary>
    public string? FindProp(string name, bool inherited = true)
    {
        if (!inherited)
        {
            return OwnProp(this, name) ?? (Parent is { } parent ? OwnProp(parent, name) : null);
        }
        for (SvgNode? n = this; n is not null; n = n.Parent)
        {
            if (OwnProp(n, name) is { } value)
            {
                return value;
            }
        }
        return null;
    }

    private static string? OwnProp(SvgNode node, string name) =>
        node.Properties.TryGetValue(name, out string? value) && value != "inherit" ? value : null;

    /// <summary>The nearest element (this one or an ancestor) that sets <paramref name="name"/>.</summary>
    public SvgNode? FindPropNode(string name)
    {
        for (SvgNode? n = this; n is not null; n = n.Parent)
        {
            if (n.Properties.TryGetValue(name, out string? value) && value != "inherit")
            {
                return n;
            }
        }
        return null;
    }

    public string? Id => Attributes.GetValueOrDefault("id");

    public string? Attr(string name) => Attributes.GetValueOrDefault(name);

    public string? Prop(string name) => Properties.GetValueOrDefault(name);

    public bool HasClass(string className)
    {
        if (Attributes.GetValueOrDefault("class") is not { } classes)
        {
            return false;
        }
        foreach (Range r in classes.AsSpan().SplitAny(" \t\n\r"))
        {
            if (classes.AsSpan()[r].SequenceEqual(className))
            {
                return true;
            }
        }
        return false;
    }
}

internal static class SvgParser
{
    private const string SvgNamespace = "http://www.w3.org/2000/svg";
    private const string XlinkNamespace = "http://www.w3.org/1999/xlink";
    private const int MaxElements = 200_000;
    private const int MaxDepth = 256;

    /// <summary>Properties that may be given as presentation attributes.</summary>
    internal static readonly HashSet<string> PresentationProperties =
    [
        "fill", "fill-opacity", "fill-rule", "stroke", "stroke-width", "stroke-opacity", "stroke-linecap",
        "stroke-linejoin", "stroke-miterlimit", "stroke-dasharray", "stroke-dashoffset", "opacity", "color",
        "display", "visibility", "clip-path", "clip-rule", "mask", "stop-color", "stop-opacity", "mask-type",
        "font-family", "font-size", "font-weight", "font-style", "font-stretch", "font-variant", "font-kerning", "kerning",
        "text-anchor", "letter-spacing", "word-spacing", "text-decoration", "dominant-baseline", "alignment-baseline",
        "baseline-shift", "writing-mode", "direction", "unicode-bidi", "paint-order", "text-rendering", "font-optical-sizing",
        "filter", "flood-color", "flood-opacity", "lighting-color", "color-interpolation-filters", "marker-start", "marker-mid",
        "marker-end", "overflow", "image-rendering", "shape-rendering", "mix-blend-mode", "isolation",
    ];

    /// <summary>Elements whose character data is kept (as <see cref="SvgNode.TextNodeName"/> children).</summary>
    private static bool KeepsText(SvgNode? node) => node is { Name: "text" or "tspan" or "textPath" or "tref" or "a" } && InText(node);

    private static bool InText(SvgNode node)
    {
        for (SvgNode? n = node; n is not null; n = n.Parent)
        {
            if (n.Name == "text")
            {
                return true;
            }
        }
        return false;
    }

    public static SvgNode Parse(TextReader text)
    {
        var settings = new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Ignore,
            XmlResolver = null,
            IgnoreComments = true,
            IgnoreProcessingInstructions = true,
            MaxCharactersFromEntities = 1024,
        };
        SvgNode? root = null;
        SvgNode? current = null;
        var styleSheets = new List<string>();
        int count = 0;
        int depth = 0;
        int skipDepth = -1; // inside a foreign element we don't render
        try
        {
            using var reader = XmlReader.Create(text, settings);
            while (reader.Read())
            {
                switch (reader.NodeType)
                {
                    case XmlNodeType.Element:
                    {
                        bool empty = reader.IsEmptyElement;
                        if (skipDepth >= 0 || (reader.NamespaceURI.Length > 0 && reader.NamespaceURI != SvgNamespace))
                        {
                            if (skipDepth < 0 && !empty)
                            {
                                skipDepth = depth;
                            }
                            if (!empty)
                            {
                                depth++;
                            }
                            break;
                        }
                        if (++count > MaxElements || depth > MaxDepth)
                        {
                            throw new SvgFormatException("SVG is too complex.");
                        }
                        var node = new SvgNode(reader.LocalName, current);
                        if (reader.MoveToFirstAttribute())
                        {
                            do
                            {
                                string ns = reader.NamespaceURI;
                                string local = reader.LocalName;
                                if (ns.Length == 0)
                                {
                                    node.Attributes[local] = reader.Value;
                                }
                                else if (ns == XlinkNamespace && local == "href")
                                {
                                    // href wins over xlink:href when both are present.
                                    node.Attributes.TryAdd("href", reader.Value);
                                }
                                else if (ns == "http://www.w3.org/XML/1998/namespace" && local == "space")
                                {
                                    node.Attributes["xml:space"] = reader.Value;
                                }
                            }
                            while (reader.MoveToNextAttribute());
                            reader.MoveToElement();
                        }
                        if (root is null)
                        {
                            if (node.Name != "svg")
                            {
                                throw new SvgFormatException($"The root element is <{node.Name}>, not <svg>.");
                            }
                            root = node;
                        }
                        else
                        {
                            current!.Children.Add(node);
                        }
                        if (!empty)
                        {
                            current = node;
                            depth++;
                        }
                        break;
                    }
                    case XmlNodeType.EndElement:
                        depth--;
                        if (skipDepth >= 0)
                        {
                            if (depth == skipDepth)
                            {
                                skipDepth = -1;
                            }
                            break;
                        }
                        // Only CSS style sheets: no type, an empty one or text/css.
                        if (current is { Name: "style" } && (current.Attr("type") is not { Length: > 0 } type || type.Equals("text/css", StringComparison.OrdinalIgnoreCase)))
                        {
                            styleSheets.Add(current.Text);
                        }
                        current = current?.Parent;
                        break;
                    case XmlNodeType.Text:
                    case XmlNodeType.CDATA:
                    case XmlNodeType.Whitespace:
                    case XmlNodeType.SignificantWhitespace:
                        if (skipDepth < 0 && current is { Name: "style" })
                        {
                            current.Text += reader.Value;
                        }
                        else if (skipDepth < 0 && KeepsText(current))
                        {
                            if (current!.Children.Count > 0 && current.Children[^1].IsTextNode)
                            {
                                current.Children[^1].Text += reader.Value;
                            }
                            else
                            {
                                current.Children.Add(new SvgNode(SvgNode.TextNodeName, current) { Text = reader.Value });
                            }
                        }
                        break;
                    default:
                        break;
                }
            }
        }
        catch (XmlException e)
        {
            throw new SvgFormatException($"Invalid SVG XML: {e.Message}", e);
        }
        if (root is null)
        {
            throw new SvgFormatException("No <svg> element.");
        }
        List<CssRule> rules = [];
        foreach (string sheet in styleSheets)
        {
            Css.ParseSheet(sheet, rules);
        }
        Cascade(root, Css.Sort(rules));
        TextWhitespace.Process(root);
        return root;
    }

    /// <summary>The properties a style sheet or <c>style</c> attribute may set (usvg's <c>is_presentation</c>).</summary>
    internal static readonly HashSet<string> CssProperties =
    [
        "alignment-baseline", "baseline-shift", "background-color", "clip-path", "clip-rule", "color", "color-interpolation",
        "color-interpolation-filters", "color-rendering", "direction", "display", "dominant-baseline", "fill", "fill-opacity",
        "fill-rule", "filter", "flood-color", "flood-opacity", "font-family", "font-kerning", "font-optical-sizing", "font-size",
        "font-size-adjust", "font-stretch", "font-style", "font-variant", "font-weight", "font-variation-settings",
        "glyph-orientation-horizontal", "glyph-orientation-vertical", "image-rendering", "isolation", "letter-spacing",
        "lighting-color", "marker-end", "marker-mid", "marker-start", "mask", "mask-type", "mix-blend-mode", "opacity", "overflow",
        "paint-order", "shape-rendering", "stop-color", "stop-opacity", "stroke", "stroke-dasharray", "stroke-dashoffset",
        "stroke-linecap", "stroke-linejoin", "stroke-miterlimit", "stroke-opacity", "stroke-width", "text-anchor",
        "text-decoration", "text-overflow", "text-rendering", "transform", "transform-origin", "unicode-bidi", "vector-effect",
        "visibility", "white-space", "word-spacing", "writing-mode", "kerning",
    ];

    /// <summary>
    /// usvg's cascade: presentation attributes, then the style sheet rules in specificity order, then
    /// the <c>style</c> attribute; a later declaration replaces an earlier one unless that one is
    /// <c>!important</c>.
    /// </summary>
    private static void Cascade(SvgNode node, List<CssRule> rules)
    {
        foreach ((string key, string value) in node.Attributes)
        {
            if (PresentationProperties.Contains(key))
            {
                node.Properties[key] = value.Trim();
            }
        }
        HashSet<string>? important = null;
        void Insert(CssDeclaration d)
        {
            if (d.Name == "marker")
            {
                // The shorthand sets all three markers (usvg's write_declaration).
                Insert(d with { Name = "marker-start" });
                Insert(d with { Name = "marker-mid" });
                Insert(d with { Name = "marker-end" });
                return;
            }
            if (!CssProperties.Contains(d.Name) || important?.Contains(d.Name) == true)
            {
                return;
            }
            if (d.Name == "transform")
            {
                node.Attributes["transform"] = d.Value; // Read as an attribute by the renderer.
            }
            else
            {
                node.Properties[d.Name] = d.Value;
            }
            if (d.Important)
            {
                (important ??= []).Add(d.Name);
            }
        }
        foreach (CssRule rule in rules)
        {
            if (rule.Selector.Matches(node))
            {
                foreach (CssDeclaration d in rule.Declarations)
                {
                    Insert(d);
                }
            }
        }
        if (node.Attr("style") is { } style)
        {
            foreach (CssDeclaration d in Css.ParseDeclarations(style))
            {
                Insert(d);
            }
        }
        foreach (SvgNode child in node.Children)
        {
            if (!child.IsTextNode)
            {
                Cascade(child, rules);
            }
        }
    }
}
