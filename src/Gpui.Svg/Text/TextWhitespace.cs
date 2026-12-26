using System.Text;

namespace Gpui.Svg;

/// <summary>
/// White space handling of <c>text</c> content, ported from usvg's <c>svgtree/text.rs</c>
/// (<c>trim_text</c>, <c>trim_text_nodes</c>, which mimic Chrome): tabs and newlines become
/// spaces, runs of spaces collapse unless <c>xml:space="preserve"</c>, and spaces at the edges and
/// between adjacent text nodes are dropped. <c>tref</c> becomes a <c>tspan</c> holding the
/// referenced element's text, <c>a</c> inside text acts as a <c>tspan</c>, and other elements
/// inside text are removed.
/// </summary>
internal static class TextWhitespace
{
    private enum XmlSpace : byte
    {
        Default,
        Preserve,
    }

    public static void Process(SvgNode root)
    {
        Dictionary<string, SvgNode>? ids = null;
        Visit(root, root, ref ids);
    }

    private static void Visit(SvgNode node, SvgNode root, ref Dictionary<string, SvgNode>? ids)
    {
        foreach (SvgNode child in node.Children)
        {
            if (child.Name == "text")
            {
                ProcessText(child, root, ref ids);
            }
            else if (!child.IsTextNode)
            {
                Visit(child, root, ref ids);
            }
        }
    }

    private static void ProcessText(SvgNode text, SvgNode root, ref Dictionary<string, SvgNode>? ids)
    {
        XmlSpace space = XmlSpace.Default;
        for (SvgNode? n = text; n is not null; n = n.Parent)
        {
            if (n.Attr("xml:space") is { } value)
            {
                space = value == "preserve" ? XmlSpace.Preserve : XmlSpace.Default;
                break;
            }
        }
        Prepare(text, space, root, ref ids);
        TrimNodes(text, space);
    }

    /// <summary>usvg's <c>parse_svg_text_element_impl</c>: keeps text, tspan, tref, textPath and a children only.</summary>
    private static void Prepare(SvgNode parent, XmlSpace space, SvgNode root, ref Dictionary<string, SvgNode>? ids)
    {
        for (int i = 0; i < parent.Children.Count; i++)
        {
            SvgNode child = parent.Children[i];
            if (child.IsTextNode)
            {
                child.Text = Trim(child.Text, space);
                continue;
            }
            bool keep = child.Name switch
            {
                "tspan" or "tref" or "a" => true,
                "textPath" => parent.Name == "text",
                _ => false,
            };
            if (!keep)
            {
                parent.Children.RemoveAt(i--);
                continue;
            }
            XmlSpace childSpace = XmlSpaceOf(child, space);
            if (child.Name == "tref")
            {
                child.Children.Clear();
                if (child.Attr("href") is { } href && href.StartsWith('#'))
                {
                    ids ??= IndexIds(root);
                    if (ids.TryGetValue(href[1..], out SvgNode? referenced))
                    {
                        string content = Trim(AllText(referenced), childSpace);
                        child.Children.Add(new SvgNode(SvgNode.TextNodeName, child) { Text = content });
                    }
                }
                continue;
            }
            Prepare(child, childSpace, root, ref ids);
        }
    }

    private static Dictionary<string, SvgNode> IndexIds(SvgNode root)
    {
        var ids = new Dictionary<string, SvgNode>(StringComparer.Ordinal);
        var stack = new Stack<SvgNode>();
        stack.Push(root);
        while (stack.Count > 0)
        {
            SvgNode n = stack.Pop();
            if (n.Id is { Length: > 0 } id)
            {
                ids.TryAdd(id, n);
            }
            foreach (SvgNode c in n.Children)
            {
                stack.Push(c);
            }
        }
        return ids;
    }

    /// <summary>usvg's <c>resolve_tref_text</c>: the referenced element's character data, in order.</summary>
    private static string AllText(SvgNode node)
    {
        var sb = new StringBuilder();
        void Walk(SvgNode n)
        {
            foreach (SvgNode c in n.Children)
            {
                if (c.IsTextNode)
                {
                    sb.Append(c.Text);
                }
                else
                {
                    Walk(c);
                }
            }
        }
        Walk(node);
        return sb.ToString();
    }

    private static XmlSpace XmlSpaceOf(SvgNode node, XmlSpace inherited) => node.Attr("xml:space") switch
    {
        "preserve" => XmlSpace.Preserve,
        null => inherited,
        _ => XmlSpace.Default,
    };

    /// <summary>usvg's <c>trim_text</c>.</summary>
    private static string Trim(string text, XmlSpace space)
    {
        var sb = new StringBuilder(text.Length);
        char prev = '0';
        foreach (char raw in text)
        {
            char c = raw is '\r' or '\n' or '\t' ? ' ' : raw;
            if (space == XmlSpace.Default && c == ' ' && c == prev)
            {
                continue;
            }
            prev = c;
            sb.Append(c);
        }
        return sb.ToString();
    }

    private static void Collect(SvgNode parent, int depth, List<(SvgNode Node, int Depth)> nodes)
    {
        foreach (SvgNode child in parent.Children)
        {
            if (child.IsTextNode)
            {
                nodes.Add((child, depth));
            }
            else
            {
                Collect(child, depth + 1, nodes);
            }
        }
    }

    /// <summary>usvg's <c>trim_text_nodes</c>.</summary>
    private static void TrimNodes(SvgNode text, XmlSpace xmlspace)
    {
        var nodes = new List<(SvgNode Node, int Depth)>();
        Collect(text, 0, nodes);
        if (nodes.Count == 1)
        {
            if (xmlspace == XmlSpace.Default)
            {
                SvgNode node = nodes[0].Node;
                string t = node.Text;
                if (t.Length == 1)
                {
                    if (t[0] == ' ')
                    {
                        node.Text = "";
                    }
                }
                else if (t.Length > 1)
                {
                    if (t[^1] == ' ')
                    {
                        t = t[..^1];
                    }
                    if (t[0] == ' ')
                    {
                        t = t[1..];
                    }
                    node.Text = t;
                }
            }
            return;
        }
        int len = nodes.Count - 1;
        SvgNode? lastNonEmpty = null;
        for (int i = 0; i < len; i++)
        {
            (SvgNode node1, int depth1) = nodes[i];
            (SvgNode node2, int depth2) = nodes[i + 1];
            if (node1.Text.Length == 0 && lastNonEmpty is not null)
            {
                node1 = lastNonEmpty;
            }
            XmlSpace space1 = SpaceOfParent(node1, xmlspace);
            XmlSpace space2 = SpaceOfParent(node2, xmlspace);
            char? c1 = node1.Text.Length > 0 ? node1.Text[0] : null;
            char? c2 = node1.Text.Length > 0 ? node1.Text[^1] : null;
            char? c3 = node2.Text.Length > 0 ? node2.Text[0] : null;
            char? c4 = node2.Text.Length > 0 ? node2.Text[^1] : null;
            if (depth1 < depth2)
            {
                if (c3 == ' ' && space2 == XmlSpace.Default)
                {
                    node2.Text = node2.Text[1..];
                }
            }
            else if (c2 == ' ' && c2 == c3)
            {
                if (space1 == XmlSpace.Default && space2 == XmlSpace.Default)
                {
                    node1.Text = node1.Text[..^1];
                }
                else if (space1 == XmlSpace.Preserve && space2 == XmlSpace.Default)
                {
                    node2.Text = node2.Text[1..];
                }
            }
            bool isFirst = i == 0;
            bool isLast = i == len - 1;
            if (isFirst && c1 == ' ' && space1 == XmlSpace.Default && node1.Text.Length > 0)
            {
                node1.Text = node1.Text[1..];
            }
            else if (isLast && c4 == ' ' && node2.Text.Length > 0 && space2 == XmlSpace.Default)
            {
                node2.Text = node2.Text[..^1];
            }
            if (isLast && c2 == ' ' && node1.Text.Length > 0 && node2.Text.Length == 0 && node1.Text.EndsWith(' '))
            {
                node1.Text = node1.Text[..^1];
            }
            if (node1.Text.Trim().Length > 0)
            {
                lastNonEmpty = node1;
            }
        }
    }

    private static XmlSpace SpaceOfParent(SvgNode textNode, XmlSpace fallback) =>
        textNode.Parent is { } parent ? XmlSpaceOf(parent, fallback) : fallback;
}
