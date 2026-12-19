namespace Gpui.Svg;

// A port of simplecss 0.2.2, the CSS parser and selector matcher usvg 0.51 uses: rule sets with
// type, universal, class, id and attribute selectors (=, ~=, |=, presence), :first-child (other
// pseudo-classes parse but never match a static document; unknown ones drop the selector),
// descendant, child and adjacent-sibling combinators, !important, and at-rules (@media, @import,
// @font-face, ...) skipped as a whole.

internal readonly record struct CssDeclaration(string Name, string Value, bool Important);

internal enum CssAttributeOperator : byte
{
    Exists,
    Matches,
    Contains,
    StartsWith,
}

internal enum CssPseudoClass : byte
{
    FirstChild,
    Link,
    Visited,
    Hover,
    Active,
    Focus,
    Lang,
}

internal enum CssCombinator : byte
{
    None,
    Descendant,
    Child,
    AdjacentSibling,
}

internal readonly record struct CssSubSelector(string? AttributeName, CssAttributeOperator Operator, string Value, CssPseudoClass? PseudoClass)
{
    public static CssSubSelector Attribute(string name, CssAttributeOperator op, string value) => new(name, op, value, null);

    public static CssSubSelector Pseudo(CssPseudoClass pseudo, string value = "") => new(null, CssAttributeOperator.Exists, value, pseudo);

    public bool Matches(SvgNode node)
    {
        if (PseudoClass is { } pseudo)
        {
            return pseudo switch
            {
                CssPseudoClass.FirstChild => PreviousSiblingElement(node) is null,
                // A static document has no links, hover or focus; usvg doesn't match :lang either.
                CssPseudoClass.Link or CssPseudoClass.Visited or CssPseudoClass.Hover or CssPseudoClass.Active
                    or CssPseudoClass.Focus or CssPseudoClass.Lang => false,
            };
        }
        if (node.Attr(AttributeName!) is not { } value)
        {
            return false;
        }
        return Operator switch
        {
            CssAttributeOperator.Exists => true,
            CssAttributeOperator.Matches => value == Value,
            CssAttributeOperator.Contains => value.Split(' ').Contains(Value),
            CssAttributeOperator.StartsWith => value == Value || (value.StartsWith(Value, StringComparison.Ordinal) && value.Length > Value.Length && value[Value.Length] == '-'),
        };
    }

    internal static SvgNode? PreviousSiblingElement(SvgNode node)
    {
        if (node.Parent is not { } parent)
        {
            return null;
        }
        SvgNode? previous = null;
        foreach (SvgNode child in parent.Children)
        {
            if (ReferenceEquals(child, node))
            {
                return previous;
            }
            if (!child.IsTextNode)
            {
                previous = child;
            }
        }
        return null;
    }
}

internal sealed record CssComponent(CssCombinator Combinator, string? Type, List<CssSubSelector> SubSelectors)
{
    public bool MatchesSimple(SvgNode node) => (Type is null || node.Name == Type) && SubSelectors.All(s => s.Matches(node));
}

internal sealed class CssSelector(List<CssComponent> components)
{
    public List<CssComponent> Components { get; } = components;

    /// <summary>(ids, classes/attributes/pseudo-classes, types), each saturating at 255.</summary>
    public (int Ids, int Classes, int Types) Specificity
    {
        get
        {
            int ids = 0, classes = 0, types = 0;
            foreach (CssComponent c in Components)
            {
                if (c.Type is not null)
                {
                    types = Math.Min(types + 1, 255);
                }
                foreach (CssSubSelector sub in c.SubSelectors)
                {
                    if (sub.AttributeName == "id" && sub.PseudoClass is null)
                    {
                        ids = Math.Min(ids + 1, 255);
                    }
                    else
                    {
                        classes = Math.Min(classes + 1, 255);
                    }
                }
            }
            return (ids, classes, types);
        }
    }

    public bool Matches(SvgNode node) => Matches(Components.Count - 1, node);

    private bool Matches(int index, SvgNode node)
    {
        CssComponent component = Components[index];
        if (!component.MatchesSimple(node))
        {
            return false;
        }
        switch (component.Combinator)
        {
            case CssCombinator.Descendant:
                for (SvgNode? p = node.Parent; p is not null; p = p.Parent)
                {
                    if (Matches(index - 1, p))
                    {
                        return true;
                    }
                }
                return false;
            case CssCombinator.Child:
                return node.Parent is { } parent && Matches(index - 1, parent);
            case CssCombinator.AdjacentSibling:
                return CssSubSelector.PreviousSiblingElement(node) is { } previous && Matches(index - 1, previous);
            case CssCombinator.None:
                return true;
        }
        return false;
    }
}

internal sealed record CssRule(CssSelector Selector, List<CssDeclaration> Declarations);

internal static class Css
{
    /// <summary>Thrown inside the parser for simplecss' <c>Err</c> results.</summary>
    private sealed class CssError : Exception
    {
    }

    private sealed class Stream(string text)
    {
        public string Text { get; } = text;

        public int Pos { get; set; }

        public bool AtEnd => Pos >= Text.Length;

        public char Curr => AtEnd ? throw new CssError() : Text[Pos];

        public bool CurrIs(char c) => !AtEnd && Text[Pos] == c;

        public bool NextIs(char c) => Pos + 1 < Text.Length && Text[Pos + 1] == c;

        public void Advance(int n) => Pos += n;

        public void ConsumeByte(char c)
        {
            if (Curr != c)
            {
                throw new CssError();
            }
            Pos++;
        }

        public void TryConsumeByte(char c)
        {
            if (CurrIs(c))
            {
                Pos++;
            }
        }

        public void SkipWhile(Func<char, bool> f)
        {
            while (!AtEnd && f(Text[Pos]))
            {
                Pos++;
            }
        }

        public string ConsumeWhile(Func<char, bool> f)
        {
            int start = Pos;
            SkipWhile(f);
            return Text[start..Pos];
        }

        public static bool IsSpace(char c) => c is ' ' or '\t' or '\n' or '\r' or '\f';

        public void SkipSpaces() => SkipWhile(IsSpace);

        public void SkipSpacesAndComments()
        {
            SkipSpaces();
            while (CurrIs('/') && NextIs('*'))
            {
                SkipComment();
                SkipSpaces();
            }
        }

        public void SkipComment()
        {
            ConsumeByte('/');
            ConsumeByte('*');
            while (!AtEnd)
            {
                if (Text[Pos] == '*' && NextIs('/'))
                {
                    break;
                }
                Pos++;
            }
            ConsumeByte('*');
            ConsumeByte('/');
        }

        private static bool IsNonAscii(char c) => c > 237;

        private static bool IsNameStart(char c) => c is '_' or (>= 'a' and <= 'z') or (>= 'A' and <= 'Z') || IsNonAscii(c);

        private static bool IsNameChar(char c) => c is '_' or '-' or (>= 'a' and <= 'z') or (>= 'A' and <= 'Z') or (>= '0' and <= '9') || IsNonAscii(c);

        public string ConsumeIdent()
        {
            int start = Pos;
            if (CurrIs('-'))
            {
                Pos++;
            }
            if (!AtEnd)
            {
                if (!IsNameStart(Text[Pos]))
                {
                    throw new CssError();
                }
                Pos++;
            }
            SkipWhile(IsNameChar);
            if (start == Pos)
            {
                throw new CssError();
            }
            return Text[start..Pos];
        }

        public string ConsumeString()
        {
            char quote = Curr;
            if (quote is not ('\'' or '"'))
            {
                return ConsumeIdent();
            }
            char prev = quote;
            Pos++;
            int start = Pos;
            while (!AtEnd)
            {
                char c = Text[Pos];
                if (c == quote && prev != '\\')
                {
                    break;
                }
                prev = c;
                Pos++;
            }
            string value = Text[start..Pos];
            ConsumeByte(quote);
            return value;
        }
    }

    /// <summary>Parses a style sheet, appending its rule sets (with declarations) to <paramref name="rules"/>.</summary>
    public static void ParseSheet(string text, List<CssRule> rules)
    {
        var s = new Stream(text);
        try
        {
            s.SkipSpacesAndComments();
        }
        catch (CssError)
        {
            return;
        }
        while (!s.AtEnd)
        {
            int before = s.Pos;
            try
            {
                s.SkipSpacesAndComments();
                if (s.AtEnd)
                {
                    break;
                }
                if (s.CurrIs('@'))
                {
                    s.Advance(1);
                    ConsumeAtRule(s);
                }
                else
                {
                    ConsumeRuleSet(s, rules);
                }
            }
            catch (CssError)
            {
                // The statement is dropped; parsing goes on from where it stopped.
            }
            if (s.Pos == before)
            {
                break;
            }
        }
        rules.RemoveAll(r => r.Declarations.Count == 0);
    }

    /// <summary>simplecss' rule order: by specificity, stable.</summary>
    public static List<CssRule> Sort(List<CssRule> rules) =>
        [.. rules.Select((r, i) => (r, i)).OrderBy(p => p.r.Selector.Specificity).ThenBy(p => p.i).Select(p => p.r)];

    private static void ConsumeAtRule(Stream s)
    {
        s.ConsumeIdent();
        s.SkipWhile(c => c is not (';' or '{'));
        switch (s.Curr)
        {
            case ';':
                s.Advance(1);
                break;
            case '{':
                s.TryConsumeByte('{');
                ConsumeUntilBlockEnd(s);
                break;
            default:
                break;
        }
    }

    private static void ConsumeUntilBlockEnd(Stream s)
    {
        int braces = 0;
        while (!s.AtEnd)
        {
            char c = s.Text[s.Pos];
            if (c == '{')
            {
                braces++;
            }
            else if (c == '}')
            {
                if (braces == 0)
                {
                    break;
                }
                braces--;
            }
            s.Advance(1);
        }
        s.TryConsumeByte('}');
    }

    private static void ConsumeRuleSet(Stream s, List<CssRule> rules)
    {
        var selectors = new List<CssSelector>();
        while (s.Curr == ',' || selectors.Count == 0)
        {
            if (s.Curr == ',')
            {
                s.Advance(1);
            }
            (CssSelector? selector, int offset) = ParseSelector(s.Text, s.Pos);
            s.Pos = offset;
            s.SkipSpaces();
            if (selector is not null)
            {
                selectors.Add(selector);
            }
            char c = s.Curr;
            if (c == '{')
            {
                break;
            }
            if (c != ',')
            {
                s.SkipWhile(ch => ch != '{');
                break;
            }
        }
        s.TryConsumeByte('{');
        List<CssDeclaration> declarations = ConsumeDeclarations(s);
        foreach (CssSelector selector in selectors)
        {
            rules.Add(new CssRule(selector, declarations));
        }
        s.TryConsumeByte('}');
    }

    private static List<CssDeclaration> ConsumeDeclarations(Stream s)
    {
        var declarations = new List<CssDeclaration>();
        while (!s.AtEnd && !s.CurrIs('}'))
        {
            try
            {
                declarations.Add(ConsumeDeclaration(s));
            }
            catch (CssError)
            {
                ConsumeUntilBlockEnd(s);
                break;
            }
        }
        return declarations;
    }

    /// <summary>The declarations of a <c>style</c> attribute (simplecss' DeclarationTokenizer: parsing stops at the first error).</summary>
    public static List<CssDeclaration> ParseDeclarations(string text)
    {
        var result = new List<CssDeclaration>();
        var s = new Stream(text);
        try
        {
            while (true)
            {
                s.SkipSpacesAndComments();
                if (s.AtEnd)
                {
                    break;
                }
                result.Add(ConsumeDeclaration(s));
            }
        }
        catch (CssError)
        {
        }
        return result;
    }

    private static CssDeclaration ConsumeDeclaration(Stream s)
    {
        s.SkipSpacesAndComments();
        if (s.CurrIs('*'))
        {
            s.Advance(1);
        }
        string name = s.ConsumeIdent();
        s.SkipSpacesAndComments();
        s.ConsumeByte(':');
        s.SkipSpacesAndComments();
        int start = s.Pos, end = s.Pos;
        while (TryConsumeTerm(s))
        {
            end = s.Pos;
            s.SkipSpacesAndComments();
        }
        string value = s.Text[start..end].Trim();
        s.SkipSpacesAndComments();
        bool important = false;
        if (s.CurrIs('!'))
        {
            s.Advance(1);
            s.SkipSpacesAndComments();
            if (s.Text.AsSpan(s.Pos).StartsWith("important"))
            {
                s.Advance(9);
                important = true;
            }
        }
        s.SkipSpacesAndComments();
        while (s.CurrIs(';'))
        {
            s.Advance(1);
            s.SkipSpacesAndComments();
        }
        s.SkipSpacesAndComments();
        if (value.Length == 0)
        {
            throw new CssError();
        }
        return new CssDeclaration(name, value, important);
    }

    private static bool TryConsumeTerm(Stream s)
    {
        try
        {
            ConsumeTerm(s);
            return true;
        }
        catch (CssError)
        {
            return false; // A failed term leaves the stream where it stopped, as in Rust.
        }
    }

    private static void ConsumeTerm(Stream s)
    {
        static void Digits(Stream s) => s.SkipWhile(char.IsAsciiDigit);
        char c = s.Curr;
        switch (c)
        {
            case '#':
                s.Advance(1);
                try
                {
                    s.ConsumeIdent();
                }
                catch (CssError)
                {
                    s.SkipWhile(char.IsAsciiHexDigit);
                }
                break;
            case '+' or '-' or (>= '0' and <= '9') or '.':
                s.Advance(1);
                Digits(s);
                if (s.CurrIs('.'))
                {
                    s.Advance(1);
                    Digits(s);
                }
                if (s.CurrIs('%'))
                {
                    s.Advance(1);
                }
                else
                {
                    try
                    {
                        s.ConsumeIdent();
                    }
                    catch (CssError)
                    {
                        // An optional suffix.
                    }
                }
                break;
            case '\'' or '"':
                s.ConsumeString();
                break;
            case ',':
                s.Advance(1);
                break;
            default:
                s.ConsumeIdent();
                if (s.CurrIs('('))
                {
                    s.SkipWhile(ch => ch != ')');
                    s.ConsumeByte(')');
                }
                break;
        }
    }

    // ---- Selectors -------------------------------------------------------------------------

    private enum TokenKind : byte
    {
        Universal,
        Type,
        Class,
        Id,
        Attribute,
        PseudoClass,
        LangPseudoClass,
        Descendant,
        Child,
        Adjacent,
    }

    private readonly record struct Token(TokenKind Kind, string Text = "", CssAttributeOperator Op = CssAttributeOperator.Exists, string Value = "");

    private sealed class SelectorTokenizer(Stream stream)
    {
        private bool _afterCombinator = true;
        private bool _finished;

        public Stream Stream { get; } = stream;

        /// <summary>The next token; null at the end; throws on an error.</summary>
        public Token? Next()
        {
            if (_finished || Stream.AtEnd)
            {
                if (_afterCombinator)
                {
                    _afterCombinator = false;
                    throw new CssError(); // SelectorMissing
                }
                return null;
            }
            try
            {
                return NextInner();
            }
            catch (CssError)
            {
                _finished = true;
                throw;
            }
        }

        private Token? NextInner()
        {
            Stream s = Stream;
            char c = s.Text[s.Pos];
            switch (c)
            {
                case '*':
                    if (!_afterCombinator)
                    {
                        throw new CssError();
                    }
                    _afterCombinator = false;
                    s.Advance(1);
                    return new Token(TokenKind.Universal);
                case '#':
                    _afterCombinator = false;
                    s.Advance(1);
                    return new Token(TokenKind.Id, s.ConsumeIdent());
                case '.':
                    _afterCombinator = false;
                    s.Advance(1);
                    return new Token(TokenKind.Class, s.ConsumeIdent());
                case '[':
                {
                    _afterCombinator = false;
                    s.Advance(1);
                    string ident = s.ConsumeIdent();
                    (CssAttributeOperator op, string value) = s.Curr switch
                    {
                        ']' => (CssAttributeOperator.Exists, ""),
                        '=' => Advance(s, 1, CssAttributeOperator.Matches),
                        '~' => Advance(s, 2, CssAttributeOperator.Contains),
                        '|' => Advance(s, 2, CssAttributeOperator.StartsWith),
                        _ => throw new CssError(),
                    };
                    s.ConsumeByte(']');
                    return new Token(TokenKind.Attribute, ident, op, value);
                }
                case ':':
                {
                    _afterCombinator = false;
                    s.Advance(1);
                    string ident = s.ConsumeIdent();
                    if (ident == "lang")
                    {
                        s.ConsumeByte('(');
                        string lang = s.ConsumeWhile(ch => ch != ')').Trim();
                        s.ConsumeByte(')');
                        if (lang.Length == 0)
                        {
                            throw new CssError();
                        }
                        return new Token(TokenKind.LangPseudoClass, lang);
                    }
                    return new Token(TokenKind.PseudoClass, ident);
                }
                case '>' or '+':
                    if (_afterCombinator)
                    {
                        _afterCombinator = false;
                        throw new CssError();
                    }
                    s.Advance(1);
                    _afterCombinator = true;
                    return new Token(c == '>' ? TokenKind.Child : TokenKind.Adjacent);
                case ' ' or '\t' or '\n' or '\r' or '\f':
                    s.SkipSpaces();
                    if (_afterCombinator)
                    {
                        return Next();
                    }
                    while (s.CurrIs('/'))
                    {
                        s.SkipComment();
                        s.SkipSpaces();
                    }
                    if (s.AtEnd || s.Text[s.Pos] is '>' or '+' or ',' or '{')
                    {
                        return Next();
                    }
                    _afterCombinator = true;
                    return new Token(TokenKind.Descendant);
                case '/':
                    if (s.NextIs('*'))
                    {
                        s.SkipComment();
                    }
                    else
                    {
                        _finished = true;
                    }
                    return Next();
                case ',' or '{':
                    _finished = true;
                    return Next();
                default:
                {
                    string ident = s.ConsumeIdent();
                    if (!_afterCombinator)
                    {
                        throw new CssError();
                    }
                    _afterCombinator = false;
                    return new Token(TokenKind.Type, ident);
                }
            }
        }

        private static (CssAttributeOperator, string) Advance(Stream s, int count, CssAttributeOperator op)
        {
            s.Advance(1);
            if (count == 2)
            {
                s.ConsumeByte('=');
            }
            return (op, s.ConsumeString());
        }
    }

    /// <summary>Parses a selector at <paramref name="start"/>; returns it (null when invalid) and where parsing stopped.</summary>
    internal static (CssSelector? Selector, int Offset) ParseSelector(string text, int start)
    {
        var components = new List<CssComponent>();
        CssCombinator combinator = CssCombinator.None;
        var tokenizer = new SelectorTokenizer(new Stream(text) { Pos = start });
        void AddSub(CssSubSelector sub)
        {
            if (combinator == CssCombinator.None && components.Count > 0)
            {
                components[^1].SubSelectors.Add(sub);
            }
            else
            {
                components.Add(new CssComponent(combinator, null, [sub]));
                combinator = CssCombinator.None;
            }
        }
        while (true)
        {
            Token? next;
            try
            {
                next = tokenizer.Next();
            }
            catch (CssError)
            {
                return (null, tokenizer.Stream.Pos);
            }
            if (next is not { } token)
            {
                break;
            }
            switch (token.Kind)
            {
                case TokenKind.Universal:
                    components.Add(new CssComponent(combinator, null, []));
                    combinator = CssCombinator.None;
                    break;
                case TokenKind.Type:
                    components.Add(new CssComponent(combinator, token.Text, []));
                    combinator = CssCombinator.None;
                    break;
                case TokenKind.Class:
                    AddSub(CssSubSelector.Attribute("class", CssAttributeOperator.Contains, token.Text));
                    break;
                case TokenKind.Id:
                    AddSub(CssSubSelector.Attribute("id", CssAttributeOperator.Matches, token.Text));
                    break;
                case TokenKind.Attribute:
                    AddSub(CssSubSelector.Attribute(token.Text, token.Op, token.Value));
                    break;
                case TokenKind.PseudoClass:
                {
                    CssPseudoClass? pseudo = token.Text switch
                    {
                        "first-child" => CssPseudoClass.FirstChild,
                        "link" => CssPseudoClass.Link,
                        "visited" => CssPseudoClass.Visited,
                        "hover" => CssPseudoClass.Hover,
                        "active" => CssPseudoClass.Active,
                        "focus" => CssPseudoClass.Focus,
                        _ => null,
                    };
                    if (pseudo is not { } p)
                    {
                        return (null, tokenizer.Stream.Pos); // An unsupported pseudo-class drops the selector.
                    }
                    AddSub(CssSubSelector.Pseudo(p));
                    break;
                }
                case TokenKind.LangPseudoClass:
                    AddSub(CssSubSelector.Pseudo(CssPseudoClass.Lang, token.Text));
                    break;
                case TokenKind.Descendant:
                    combinator = CssCombinator.Descendant;
                    break;
                case TokenKind.Child:
                    combinator = CssCombinator.Child;
                    break;
                case TokenKind.Adjacent:
                    combinator = CssCombinator.AdjacentSibling;
                    break;
            }
        }
        if (components.Count == 0 || components[0].Combinator != CssCombinator.None)
        {
            return (null, tokenizer.Stream.Pos);
        }
        return (new CssSelector(components), tokenizer.Stream.Pos);
    }
}
