using static Gpui.Text.OpenType.BigEndian;

namespace Gpui.Text.OpenType.Tables;

/// <summary>Well-known <c>name</c> table identifiers.</summary>
internal enum NameId : ushort
{
    Copyright = 0,
    FamilyName = 1,
    SubfamilyName = 2,
    UniqueId = 3,
    FullName = 4,
    Version = 5,
    PostScriptName = 6,
    TypographicFamilyName = 16,
    TypographicSubfamilyName = 17,
}

/// <summary>Reads strings from the <c>name</c> table.</summary>
internal static class NameTable
{
    /// <summary>Returns the best English string for <paramref name="id"/>, or null.</summary>
    public static string? Get(ReadOnlySpan<byte> table, NameId id)
    {
        if (table.Length < 6)
        {
            return null;
        }
        int count = U16(table, 2);
        int storage = U16(table, 4);
        int bestScore = -1;
        int bestOffset = 0, bestLength = 0;
        bool bestIsUtf16 = false;
        for (int i = 0; i < count; i++)
        {
            int rec = 6 + i * 12;
            if (rec + 12 > table.Length)
            {
                break;
            }
            if (U16(table, rec + 6) != (ushort)id)
            {
                continue;
            }
            ushort platform = U16(table, rec);
            ushort encoding = U16(table, rec + 2);
            ushort language = U16(table, rec + 4);
            int score;
            bool utf16;
            switch (platform)
            {
                case 3 when encoding is 1 or 10:
                    score = language == 0x409 ? 100 : (language & 0xFF) == 0x09 ? 90 : 50;
                    utf16 = true;
                    break;
                case 0:
                    score = 80;
                    utf16 = true;
                    break;
                case 1 when encoding == 0:
                    score = language == 0 ? 60 : 10;
                    utf16 = false;
                    break;
                default:
                    continue;
            }
            if (score > bestScore)
            {
                bestScore = score;
                bestLength = U16(table, rec + 8);
                bestOffset = storage + U16(table, rec + 10);
                bestIsUtf16 = utf16;
            }
        }
        if (bestScore < 0 || bestOffset + bestLength > table.Length)
        {
            return null;
        }
        var bytes = table.Slice(bestOffset, bestLength);
        if (bestIsUtf16)
        {
            int n = bytes.Length / 2;
            return string.Create(n, bytes, static (span, b) =>
            {
                for (int i = 0; i < span.Length; i++)
                {
                    span[i] = (char)(b[2 * i] << 8 | b[2 * i + 1]);
                }
            });
        }
        // Mac Roman: ASCII is identical; map the rest through Latin-1 as an approximation.
        return string.Create(bytes.Length, bytes, static (span, b) =>
        {
            for (int i = 0; i < span.Length; i++)
            {
                span[i] = (char)b[i];
            }
        });
    }
}
