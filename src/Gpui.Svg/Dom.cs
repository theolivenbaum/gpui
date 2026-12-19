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
                        if (current is { Name: "style" })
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
        // Stable sort: specificity, then source order.
        rules = [.. rules.Select((r, i) => (r, i)).OrderBy(p => p.r.Specificity).ThenBy(p => p.i).Select(p => p.r)];
        Cascade(root, rules);
        TextWhitespace.Process(root);
        return root;
    }

    private static void Cascade(SvgNode node, List<CssRule> rules)
    {
        foreach ((string key, string value) in node.Attributes)
        {
            if (PresentationProperties.Contains(key))
            {
                node.Properties[key] = value.Trim();
            }
        }
        List<KeyValuePair<string, string>>? important = null;
        foreach (CssRule rule in rules)
        {
            if (rule.Selector.Matches(node))
            {
                foreach (CssDeclaration d in rule.Declarations)
                {
                    if (d.Important)
                    {
                        (important ??= []).Add(new(d.Name, d.Value));
                    }
                    else
                    {
                        node.Properties[d.Name] = d.Value;
                    }
                }
            }
        }
        if (node.Attr("style") is { } style)
        {
            foreach (CssDeclaration d in Css.ParseDeclarations(style))
            {
                node.Properties[d.Name] = d.Value;
            }
        }
        if (important is not null)
        {
            foreach ((string key, string value) in important)
            {
                node.Properties[key] = value;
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

internal readonly record struct CssDeclaration(string Name, string Value, bool Important);

internal sealed record CssRule(CssSelector Selector, int Specificity, List<CssDeclaration> Declarations);

/// <summary>A compound selector part: optional tag, ids and classes.</summary>
internal sealed record CssCompound(string? Tag, string[] Ids, string[] Classes, bool Unsupported)
{
    public bool Matches(SvgNode node) =>
        !Unsupported
        && (Tag is null || Tag == node.Name)
        && Ids.All(id => node.Id == id)
        && Classes.All(node.HasClass);
}

internal enum CssCombinator : byte
{
    Descendant,
    Child,
}

/// <summary>A selector: compounds joined by descendant/child combinators, matched right to left.</summary>
internal sealed record CssSelector(CssCompound[] Parts, CssCombinator[] Combinators)
{
    public bool Matches(SvgNode node) => Match(node, Parts.Length - 1);

    private bool Match(SvgNode? node, int index)
    {
        if (node is null || !Parts[index].Matches(node))
        {
            return false;
        }
        if (index == 0)
        {
            return true;
        }
        switch (Combinators[index - 1])
        {
            case CssCombinator.Child:
                return Match(node.Parent, index - 1);
            case CssCombinator.Descendant:
                for (SvgNode? a = node.Parent; a is not null; a = a.Parent)
                {
                    if (Match(a, index - 1))
                    {
                        return true;
                    }
                }
                return false;
        }
        return false;
    }
}

internal static class Css
{
    public static void ParseSheet(string text, List<CssRule> rules)
    {
        text = StripComments(text);
        int pos = 0;
        while (pos < text.Length)
        {
            int open = text.IndexOf('{', pos);
            if (open < 0)
            {
                break;
            }
            string prelude = text[pos..open].Trim();
            // Find the matching close brace (nested blocks belong to at-rules).
            int depth = 1, close = open + 1;
            for (; close < text.Length && depth > 0; close++)
            {
                if (text[close] == '{')
                {
                    depth++;
                }
                else if (text[close] == '}')
                {
                    depth--;
                }
            }
            string body = text[(open + 1)..Math.Max(open + 1, close - 1)];
            pos = close;
            if (prelude.StartsWith('@'))
            {
                continue; // @media, @font-face, ... aren't applied.
            }
            List<CssDeclaration> declarations = ParseDeclarations(body);
            foreach (string selectorText in prelude.Split(','))
            {
                if (ParseSelector(selectorText.Trim(), out CssSelector? selector, out int specificity))
                {
                    rules.Add(new CssRule(selector, specificity, declarations));
                }
            }
        }
    }

    private static string StripComments(string text)
    {
        int start;
        while ((start = text.IndexOf("/*", StringComparison.Ordinal)) >= 0)
        {
            int end = text.IndexOf("*/", start + 2, StringComparison.Ordinal);
            text = end < 0 ? text[..start] : text[..start] + text[(end + 2)..];
        }
        return text;
    }

    public static List<CssDeclaration> ParseDeclarations(string text)
    {
        var result = new List<CssDeclaration>();
        foreach (string part in StripComments(text).Split(';'))
        {
            int colon = part.IndexOf(':');
            if (colon <= 0)
            {
                continue;
            }
            string name = part[..colon].Trim().ToLowerInvariant();
            string value = part[(colon + 1)..].Trim();
            bool important = false;
            int bang = value.IndexOf("!important", StringComparison.OrdinalIgnoreCase);
            if (bang >= 0)
            {
                important = true;
                value = value[..bang].Trim();
            }
            if (name == "marker")
            {
                // The shorthand sets all three markers (usvg's write_declaration).
                result.Add(new CssDeclaration("marker-start", value, important));
                result.Add(new CssDeclaration("marker-mid", value, important));
                result.Add(new CssDeclaration("marker-end", value, important));
            }
            else if (name.Length > 0 && value.Length > 0)
            {
                result.Add(new CssDeclaration(name, value, important));
            }
        }
        return result;
    }

    private static bool ParseSelector(string text, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out CssSelector? selector, out int specificity)
    {
        selector = null;
        specificity = 0;
        if (text.Length == 0)
        {
            return false;
        }
        var parts = new List<CssCompound>();
        var combinators = new List<CssCombinator>();
        CssCombinator pending = CssCombinator.Descendant;
        foreach (string token in text.Replace(">", " > ", StringComparison.Ordinal).Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            if (token == ">")
            {
                pending = CssCombinator.Child;
                continue;
            }
            if (parts.Count > 0)
            {
                combinators.Add(pending);
            }
            pending = CssCombinator.Descendant;
            parts.Add(ParseCompound(token, ref specificity));
        }
        if (parts.Count == 0 || combinators.Count != parts.Count - 1)
        {
            return false;
        }
        selector = new CssSelector([.. parts], [.. combinators]);
        return true;
    }

    private static CssCompound ParseCompound(string token, ref int specificity)
    {
        string? tag = null;
        var ids = new List<string>();
        var classes = new List<string>();
        bool unsupported = false;
        int i = 0;
        int Ident(int start)
        {
            int e = start;
            while (e < token.Length && (char.IsAsciiLetterOrDigit(token[e]) || token[e] is '-' or '_'))
            {
                e++;
            }
            return e;
        }
        if (i < token.Length && token[i] == '*')
        {
            i++;
        }
        else if (i < token.Length && char.IsAsciiLetter(token[i]))
        {
            int e = Ident(i);
            tag = token[i..e];
            specificity += 1;
            i = e;
        }
        while (i < token.Length)
        {
            char c = token[i];
            if (c is '.' or '#')
            {
                int e = Ident(i + 1);
                string name = token[(i + 1)..e];
                if (c == '.')
                {
                    classes.Add(name);
                    specificity += 1 << 8;
                }
                else
                {
                    ids.Add(name);
                    specificity += 1 << 16;
                }
                i = Math.Max(e, i + 1);
            }
            else
            {
                unsupported = true; // pseudo-classes, attribute selectors, ...
                break;
            }
        }
        return new CssCompound(tag, [.. ids], [.. classes], unsupported);
    }
}
