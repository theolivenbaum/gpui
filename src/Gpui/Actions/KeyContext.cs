using System.Diagnostics.CodeAnalysis;

namespace Gpui;

/// <summary>
/// The key context of an element: identifiers (<c>Editor</c>) and key/value pairs
/// (<c>mode=full</c>) that key binding predicates match against. Parsed from strings such as
/// <c>"Editor mode=full"</c>.
/// </summary>
public sealed class KeyContext
{
    private readonly List<(string Key, string? Value)> _entries = [];

    public static implicit operator KeyContext(string source) => Parse(source);

    public static KeyContext Parse(string source)
    {
        var context = new KeyContext();
        ReadOnlySpan<char> s = source.AsSpan().Trim();
        while (!s.IsEmpty)
        {
            int keyLength = IdentifierLength(s);
            if (keyLength == 0)
            {
                throw new FormatException($"Invalid key context '{source}'.");
            }
            string key = s[..keyLength].ToString();
            s = s[keyLength..].TrimStart();
            if (!s.IsEmpty && s[0] == '=')
            {
                s = s[1..].TrimStart();
                int valueLength = IdentifierLength(s);
                context.Set(key, s[..valueLength].ToString());
                s = s[valueLength..].TrimStart();
            }
            else
            {
                context.Add(key);
            }
        }
        return context;
    }

    internal static bool IsIdentifierChar(char c) => char.IsLetterOrDigit(c) || c is '_' or '-';

    private static int IdentifierLength(ReadOnlySpan<char> s)
    {
        int n = 0;
        while (n < s.Length && IsIdentifierChar(s[n]))
        {
            n++;
        }
        return n;
    }

    public bool IsEmpty => _entries.Count == 0;

    public void Add(string identifier)
    {
        if (!Contains(identifier))
        {
            _entries.Add((identifier, null));
        }
    }

    public void Set(string key, string value)
    {
        if (!Contains(key))
        {
            _entries.Add((key, value));
        }
    }

    public bool Contains(string key)
    {
        foreach ((string k, _) in _entries)
        {
            if (k == key)
            {
                return true;
            }
        }
        return false;
    }

    public bool TryGet(string key, [NotNullWhen(true)] out string? value)
    {
        foreach ((string k, string? v) in _entries)
        {
            if (k == key && v is not null)
            {
                value = v;
                return true;
            }
        }
        value = null;
        return false;
    }

    public override string ToString() => string.Join(' ', _entries.Select(e => e.Value is null ? e.Key : $"{e.Key}={e.Value}"));
}

/// <summary>
/// A key binding's context predicate, e.g. <c>Editor &amp;&amp; mode == full</c>,
/// <c>Workspace &gt; !Terminal</c>, <c>(a || b) &amp;&amp; !c</c>. Grammar and semantics follow
/// GPUI's <c>KeyBindingContextPredicate</c>.
/// </summary>
public abstract record KeyBindingContextPredicate
{
    public sealed record Identifier(string Name) : KeyBindingContextPredicate;
    public sealed record Equal(string Key, string Value) : KeyBindingContextPredicate;
    public sealed record NotEqual(string Key, string Value) : KeyBindingContextPredicate;
    public sealed record Descendant(KeyBindingContextPredicate Parent, KeyBindingContextPredicate Child) : KeyBindingContextPredicate;
    public sealed record Not(KeyBindingContextPredicate Inner) : KeyBindingContextPredicate;
    public sealed record And(KeyBindingContextPredicate Left, KeyBindingContextPredicate Right) : KeyBindingContextPredicate;
    public sealed record Or(KeyBindingContextPredicate Left, KeyBindingContextPredicate Right) : KeyBindingContextPredicate;

    private const int PrecedenceChild = 1, PrecedenceOr = 2, PrecedenceAnd = 3, PrecedenceEq = 4, PrecedenceNot = 5;

    public static KeyBindingContextPredicate Parse(string source)
    {
        ReadOnlySpan<char> rest = source.AsSpan().TrimStart();
        KeyBindingContextPredicate predicate = ParseExpr(ref rest, 0);
        if (!rest.IsEmpty)
        {
            throw new FormatException($"Unexpected '{rest[0]}' in key context predicate '{source}'.");
        }
        return predicate;
    }

    private static KeyBindingContextPredicate ParseExpr(ref ReadOnlySpan<char> source, int minPrecedence)
    {
        KeyBindingContextPredicate predicate = ParsePrimary(ref source);
        while (true)
        {
            (string Op, int Precedence)? op = source switch
            {
                _ when source.StartsWith(">") => (">", PrecedenceChild),
                _ when source.StartsWith("&&") => ("&&", PrecedenceAnd),
                _ when source.StartsWith("||") => ("||", PrecedenceOr),
                _ when source.StartsWith("==") => ("==", PrecedenceEq),
                _ when source.StartsWith("!=") => ("!=", PrecedenceEq),
                _ => null,
            };
            if (op is not { } o || o.Precedence < minPrecedence)
            {
                return predicate;
            }
            source = source[o.Op.Length..].TrimStart();
            KeyBindingContextPredicate right = ParseExpr(ref source, o.Precedence + 1);
            predicate = o.Op switch
            {
                ">" => new Descendant(predicate, right),
                "&&" => new And(predicate, right),
                "||" => new Or(predicate, right),
                "==" => predicate is Identifier l && right is Identifier r ? new Equal(l.Name, r.Name) : throw new FormatException("Operands of == must be identifiers."),
                _ => predicate is Identifier l2 && right is Identifier r2 ? new NotEqual(l2.Name, r2.Name) : throw new FormatException("Operands of != must be identifiers."),
            };
        }
    }

    private static bool IsVimOperatorChar(char c) => c is '>' or '<' or '~' or '"' or '?';

    private static KeyBindingContextPredicate ParsePrimary(ref ReadOnlySpan<char> source)
    {
        if (source.IsEmpty)
        {
            throw new FormatException("Unexpected end of key context predicate.");
        }
        char next = source[0];
        if (next == '(')
        {
            source = source[1..].TrimStart();
            KeyBindingContextPredicate inner = ParseExpr(ref source, 0);
            if (source.IsEmpty || source[0] != ')')
            {
                throw new FormatException("Expected ')'.");
            }
            source = source[1..].TrimStart();
            return inner;
        }
        if (next == '!')
        {
            source = source[1..].TrimStart();
            return new Not(ParseExpr(ref source, PrecedenceNot));
        }
        if (KeyContext.IsIdentifierChar(next))
        {
            int length = 0;
            while (length < source.Length && (KeyContext.IsIdentifierChar(source[length]) || IsVimOperatorChar(source[length])))
            {
                length++;
            }
            var identifier = new Identifier(source[..length].ToString());
            source = source[length..].TrimStart();
            return identifier;
        }
        if (IsVimOperatorChar(next))
        {
            var identifier = new Identifier(next.ToString());
            source = source[1..].TrimStart();
            return identifier;
        }
        throw new FormatException($"Unexpected '{next}' in key context predicate.");
    }

    /// <summary>
    /// The predicate in keymap syntax, parenthesized so that it parses back to the same predicate (Rust's
    /// <c>Display</c>).
    /// </summary>
    public sealed override string ToString()
    {
        var builder = new System.Text.StringBuilder();
        Format(builder);
        return builder.ToString();
    }

    private void Format(System.Text.StringBuilder f)
    {
        switch (this)
        {
            case Identifier id:
                f.Append(id.Name);
                break;
            case Equal eq:
                f.Append(eq.Key).Append(" == ").Append(eq.Value);
                break;
            case NotEqual ne:
                f.Append(ne.Key).Append(" != ").Append(ne.Value);
                break;
            case Descendant d:
                // `>` groups to the left, so only a nested child needs parentheses.
                d.Parent.Format(f);
                f.Append(" > ");
                d.Child.FormatParenthesized(f, d.Child is Descendant);
                break;
            case Not not:
                f.Append('!');
                not.Inner.FormatParenthesized(f, not.Inner is not Identifier);
                break;
            case And:
            {
                bool first = true;
                FormatJoined(f, " && ", isAnd: true, ref first);
                break;
            }
            case Or:
            {
                bool first = true;
                FormatJoined(f, " || ", isAnd: false, ref first);
                break;
            }
            default:
                throw new InvalidOperationException($"Unknown predicate {GetType().Name}.");
        }
    }

    private void FormatParenthesized(System.Text.StringBuilder f, bool parenthesize)
    {
        if (parenthesize)
        {
            f.Append('(');
            Format(f);
            f.Append(')');
        }
        else
        {
            Format(f);
        }
    }

    // Rust's `fmt_joined`: flattens a chain of the same operator; `||` inside `&&` (and the reverse) and `>` inside
    // either get parentheses, since `>` binds looser than both.
    private void FormatJoined(System.Text.StringBuilder f, string separator, bool isAnd, ref bool first)
    {
        switch (this)
        {
            case And both when isAnd:
                both.Left.FormatJoined(f, separator, isAnd, ref first);
                both.Right.FormatJoined(f, separator, isAnd, ref first);
                return;
            case Or either when !isAnd:
                either.Left.FormatJoined(f, separator, isAnd, ref first);
                either.Right.FormatJoined(f, separator, isAnd, ref first);
                return;
        }
        if (!first)
        {
            f.Append(separator);
        }
        first = false;
        bool nested = isAnd ? this is Or : (this is And);
        FormatParenthesized(f, nested || this is Descendant);
    }

    /// <summary>True if the predicate matches the context stack (root first).</summary>
    public bool Eval(IReadOnlyList<KeyContext> contexts) => EvalInner(contexts, contexts.Count, contexts, 0, contexts.Count);

    /// <summary>The deepest prefix length of <paramref name="contexts"/> the predicate matches, or null.</summary>
    public int? DepthOf(IReadOnlyList<KeyContext> contexts)
    {
        for (int depth = contexts.Count; depth >= 0; depth--)
        {
            if (EvalInner(contexts, depth, contexts, 0, contexts.Count))
            {
                return depth;
            }
        }
        return null;
    }

    // Slices are represented as (list, start, end) to avoid allocations: `contexts` is
    // list[start..end] and `all` is all[allStart..allEnd].
    private bool EvalInner(IReadOnlyList<KeyContext> list, int end, IReadOnlyList<KeyContext> all, int start, int allEnd) =>
        EvalSlice(list, start, end, all, start, allEnd);

    private bool EvalSlice(IReadOnlyList<KeyContext> list, int start, int end, IReadOnlyList<KeyContext> all, int allStart, int allEnd)
    {
        if (end <= start)
        {
            return false;
        }
        KeyContext context = list[end - 1];
        switch (this)
        {
            case Identifier id:
                return context.Contains(id.Name);
            case Equal eq:
                return context.TryGet(eq.Key, out string? v1) && v1 == eq.Value;
            case NotEqual ne:
                return !context.TryGet(ne.Key, out string? v2) || v2 != ne.Value;
            case Not not:
                for (int i = allStart; i < allEnd; i++)
                {
                    if (not.Inner.EvalSlice(all, allStart, i + 1, all, allStart, allEnd))
                    {
                        return false;
                    }
                }
                return true;
            case Descendant d:
                for (int i = start; i < end - 1; i++)
                {
                    if (d.Parent.EvalSlice(list, start, i + 1, all, allStart, allEnd))
                    {
                        return d.Child.EvalSlice(list, i + 1, end, list, i + 1, end);
                    }
                }
                return false;
            case And and:
                return and.Left.EvalSlice(list, start, end, all, allStart, allEnd) && and.Right.EvalSlice(list, start, end, all, allStart, allEnd);
            case Or or:
                return or.Left.EvalSlice(list, start, end, all, allStart, allEnd) || or.Right.EvalSlice(list, start, end, all, allStart, allEnd);
            default:
                throw new InvalidOperationException($"Unknown predicate {this}.");
        }
    }
}
