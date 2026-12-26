using System.Collections.Frozen;

namespace Gpui.Samples.DatabaseExplorer;

/// <summary>What a span of SQL is, for highlighting.</summary>
public enum SqlTokenKind : byte
{
    Whitespace,
    Keyword,
    Function,
    Identifier,
    QuotedIdentifier,
    String,
    Number,
    Comment,
    Operator,
    Punctuation,
    Parameter,
}

/// <summary>A token: <see cref="Length"/> UTF-16 code units of <see cref="Kind"/> starting at <see cref="Start"/>.</summary>
public readonly record struct SqlToken(int Start, int Length, SqlTokenKind Kind)
{
    public int End => Start + Length;
}

/// <summary>
/// A small SQLite lexer for syntax highlighting: keywords, built-in functions, strings, quoted identifiers, numbers,
/// comments (line and block), operators and parameters. Unterminated strings and comments run to the end of the text,
/// as SQLite would read them. Lexing never allocates beyond the caller's token list.
/// </summary>
public static class SqlTokenizer
{
    private static readonly FrozenSet<string> s_keywords = FrozenSet.Create(StringComparer.OrdinalIgnoreCase,
    [
        "ABORT", "ACTION", "ADD", "AFTER", "ALL", "ALTER", "ALWAYS", "ANALYZE", "AND", "AS", "ASC", "ATTACH", "AUTOINCREMENT",
        "BEFORE", "BEGIN", "BETWEEN", "BY", "CASCADE", "CASE", "CAST", "CHECK", "COLLATE", "COLUMN", "COMMIT", "CONFLICT",
        "CONSTRAINT", "CREATE", "CROSS", "CURRENT", "CURRENT_DATE", "CURRENT_TIME", "CURRENT_TIMESTAMP", "DATABASE",
        "DEFAULT", "DEFERRED", "DELETE", "DESC", "DETACH", "DISTINCT", "DO", "DROP", "EACH", "ELSE", "END", "ESCAPE",
        "EXCEPT", "EXCLUSIVE", "EXISTS", "EXPLAIN", "FALSE", "FILTER", "FIRST", "FOLLOWING", "FOR", "FOREIGN", "FROM", "FULL",
        "GENERATED", "GLOB", "GROUP", "GROUPS", "HAVING", "IF", "IGNORE", "IMMEDIATE", "IN", "INDEX", "INDEXED", "INNER",
        "INSERT", "INSTEAD", "INTERSECT", "INTO", "IS", "ISNULL", "JOIN", "KEY", "LAST", "LEFT", "LIKE", "LIMIT", "MATCH",
        "MATERIALIZED", "NATURAL", "NO", "NOT", "NOTHING", "NOTNULL", "NULL", "NULLS", "OF", "OFFSET", "ON", "OR", "ORDER",
        "OTHERS", "OUTER", "OVER", "PARTITION", "PLAN", "PRAGMA", "PRECEDING", "PRIMARY", "QUERY", "RAISE", "RANGE",
        "RECURSIVE", "REFERENCES", "REGEXP", "REINDEX", "RELEASE", "RENAME", "REPLACE", "RESTRICT", "RETURNING", "RIGHT",
        "ROLLBACK", "ROW", "ROWS", "SAVEPOINT", "SELECT", "SET", "TABLE", "TEMP", "TEMPORARY", "THEN", "TIES", "TO",
        "TRANSACTION", "TRIGGER", "TRUE", "UNBOUNDED", "UNION", "UNIQUE", "UPDATE", "USING", "VACUUM", "VALUES", "VIEW",
        "VIRTUAL", "WHEN", "WHERE", "WINDOW", "WITH", "WITHOUT",
        // Type names read like keywords in DDL.
        "INTEGER", "INT", "REAL", "TEXT", "BLOB", "NUMERIC", "BOOLEAN", "DATE", "DATETIME", "VARCHAR", "FLOAT", "DOUBLE",
    ]);

    private static readonly FrozenSet<string>.AlternateLookup<ReadOnlySpan<char>> s_keywordLookup = s_keywords.GetAlternateLookup<ReadOnlySpan<char>>();

    /// <summary>Whether <paramref name="word"/> is an SQL keyword (case-insensitive).</summary>
    public static bool IsKeyword(ReadOnlySpan<char> word) => s_keywordLookup.Contains(word);

    /// <summary>Splits <paramref name="text"/> into tokens that cover it end to end, appended to <paramref name="tokens"/>.</summary>
    public static void Tokenize(ReadOnlySpan<char> text, List<SqlToken> tokens)
    {
        int i = 0;
        while (i < text.Length)
        {
            int start = i;
            char c = text[i];
            SqlTokenKind kind;
            if (char.IsWhiteSpace(c))
            {
                while (i < text.Length && char.IsWhiteSpace(text[i]))
                {
                    i++;
                }
                kind = SqlTokenKind.Whitespace;
            }
            else if (c == '-' && Peek(text, i + 1) == '-')
            {
                int newline = text[i..].IndexOf('\n');
                i = newline < 0 ? text.Length : i + newline;
                kind = SqlTokenKind.Comment;
            }
            else if (c == '/' && Peek(text, i + 1) == '*')
            {
                int close = text[(i + 2)..].IndexOf("*/");
                i = close < 0 ? text.Length : i + 2 + close + 2;
                kind = SqlTokenKind.Comment;
            }
            else if (c is '\'' or '"' or '`' or '[')
            {
                char closer = c == '[' ? ']' : c;
                i = SkipQuoted(text, i + 1, closer);
                kind = c == '\'' ? SqlTokenKind.String : SqlTokenKind.QuotedIdentifier;
            }
            else if (char.IsAsciiDigit(c) || (c == '.' && char.IsAsciiDigit(Peek(text, i + 1))))
            {
                i = SkipNumber(text, i);
                kind = SqlTokenKind.Number;
            }
            else if (c is '?' or ':' or '@' or '$' && (c == '?' || IsWordChar(Peek(text, i + 1))))
            {
                i++;
                while (i < text.Length && IsWordChar(text[i]))
                {
                    i++;
                }
                kind = SqlTokenKind.Parameter;
            }
            else if (IsWordStart(c))
            {
                while (i < text.Length && IsWordChar(text[i]))
                {
                    i++;
                }
                ReadOnlySpan<char> word = text[start..i];
                kind = IsKeyword(word) ? SqlTokenKind.Keyword
                    : NextNonSpace(text, i) == '(' ? SqlTokenKind.Function
                    : SqlTokenKind.Identifier;
            }
            else if (c is '(' or ')' or ',' or ';' or '.')
            {
                i++;
                kind = SqlTokenKind.Punctuation;
            }
            else
            {
                i++;
                kind = SqlTokenKind.Operator;
            }
            tokens.Add(new SqlToken(start, i - start, kind));
        }
    }

    /// <summary>How many statements <paramref name="sql"/> holds: semicolon-separated parts with code (not just comments).</summary>
    public static int CountStatements(string sql)
    {
        List<SqlToken> tokens = [];
        Tokenize(sql, tokens);
        int count = 0;
        bool pending = false;
        foreach (SqlToken token in tokens)
        {
            if (token.Kind == SqlTokenKind.Punctuation && sql[token.Start] == ';')
            {
                count += pending ? 1 : 0;
                pending = false;
            }
            else if (token.Kind is not (SqlTokenKind.Whitespace or SqlTokenKind.Comment))
            {
                pending = true;
            }
        }
        return count + (pending ? 1 : 0);
    }

    private static char Peek(ReadOnlySpan<char> text, int index) => index < text.Length ? text[index] : '\0';

    private static char NextNonSpace(ReadOnlySpan<char> text, int index)
    {
        while (index < text.Length && text[index] is ' ' or '\t')
        {
            index++;
        }
        return Peek(text, index);
    }

    private static bool IsWordStart(char c) => char.IsLetter(c) || c == '_';

    private static bool IsWordChar(char c) => char.IsLetterOrDigit(c) || c is '_' or '$';

    /// <summary>Past the closing quote; a doubled quote (<c>''</c>) is an escaped one.</summary>
    private static int SkipQuoted(ReadOnlySpan<char> text, int i, char closer)
    {
        while (i < text.Length)
        {
            if (text[i] == closer)
            {
                if (closer != ']' && Peek(text, i + 1) == closer)
                {
                    i += 2;
                    continue;
                }
                return i + 1;
            }
            i++;
        }
        return text.Length;
    }

    private static int SkipNumber(ReadOnlySpan<char> text, int i)
    {
        if (text[i] == '0' && Peek(text, i + 1) is 'x' or 'X')
        {
            i += 2;
            while (i < text.Length && char.IsAsciiHexDigit(text[i]))
            {
                i++;
            }
            return i;
        }
        while (i < text.Length && (char.IsAsciiDigit(text[i]) || text[i] == '.'))
        {
            i++;
        }
        if (i < text.Length && text[i] is 'e' or 'E' && (char.IsAsciiDigit(Peek(text, i + 1)) || (Peek(text, i + 1) is '+' or '-' && char.IsAsciiDigit(Peek(text, i + 2)))))
        {
            i += 2;
            while (i < text.Length && char.IsAsciiDigit(text[i]))
            {
                i++;
            }
        }
        return i;
    }
}
