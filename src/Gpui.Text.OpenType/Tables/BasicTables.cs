using static Gpui.Text.OpenType.BigEndian;

namespace Gpui.Text.OpenType.Tables;

/// <summary>The <c>head</c> table.</summary>
internal readonly record struct HeadTable(
    ushort UnitsPerEm,
    short XMin,
    short YMin,
    short XMax,
    short YMax,
    ushort MacStyle,
    short IndexToLocFormat)
{
    public static HeadTable Parse(ReadOnlySpan<byte> t)
    {
        if (t.Length < 54)
        {
            throw new FontFormatException("head table is too short.");
        }
        if (U32(t, 12) != 0x5F0F3CF5)
        {
            throw new FontFormatException("head table has a bad magic number.");
        }
        ushort upem = U16(t, 18);
        if (upem is < 16 or > 16384)
        {
            throw new FontFormatException("head.unitsPerEm is out of range.");
        }
        return new HeadTable(upem, I16(t, 36), I16(t, 38), I16(t, 40), I16(t, 42), U16(t, 44), I16(t, 50));
    }
}

/// <summary>The <c>hhea</c> table.</summary>
internal readonly record struct HheaTable(short Ascender, short Descender, short LineGap, ushort AdvanceWidthMax, ushort NumberOfHMetrics)
{
    public static HheaTable Parse(ReadOnlySpan<byte> t)
    {
        if (t.Length < 36)
        {
            throw new FontFormatException("hhea table is too short.");
        }
        return new HheaTable(I16(t, 4), I16(t, 6), I16(t, 8), U16(t, 10), U16(t, 34));
    }
}

/// <summary>The <c>OS/2</c> table (the parts the text system needs).</summary>
internal readonly record struct Os2Table(
    ushort Version,
    short XAvgCharWidth,
    ushort WeightClass,
    ushort WidthClass,
    short StrikeoutSize,
    short StrikeoutPosition,
    byte PanoseFamilyType,
    byte PanoseProportion,
    ushort FsSelection,
    short TypoAscender,
    short TypoDescender,
    short TypoLineGap,
    ushort WinAscent,
    ushort WinDescent,
    short XHeight,
    short CapHeight)
{
    public const ushort FsSelectionItalic = 1 << 0;
    public const ushort FsSelectionBold = 1 << 5;
    public const ushort FsSelectionRegular = 1 << 6;
    public const ushort FsSelectionUseTypoMetrics = 1 << 7;
    public const ushort FsSelectionOblique = 1 << 9;

    public bool HasTypoMetricsFlag => (FsSelection & FsSelectionUseTypoMetrics) != 0;

    public static Os2Table? TryParse(ReadOnlySpan<byte> t)
    {
        if (t.Length < 78)
        {
            return null;
        }
        ushort version = U16(t, 0);
        short xHeight = 0, capHeight = 0;
        if (version >= 2 && t.Length >= 90)
        {
            xHeight = I16(t, 86);
            capHeight = I16(t, 88);
        }
        return new Os2Table(
            version, I16(t, 2), U16(t, 4), U16(t, 6), I16(t, 26), I16(t, 28), U8(t, 32), U8(t, 35),
            U16(t, 62), I16(t, 68), I16(t, 70), I16(t, 72), U16(t, 74), U16(t, 76), xHeight, capHeight);
    }
}

/// <summary>The <c>post</c> table header.</summary>
internal readonly record struct PostTable(float ItalicAngle, short UnderlinePosition, short UnderlineThickness, bool IsFixedPitch)
{
    public static PostTable? TryParse(ReadOnlySpan<byte> t)
    {
        if (t.Length < 32)
        {
            return null;
        }
        return new PostTable(Fixed(t, 4), I16(t, 8), I16(t, 10), U32(t, 12) != 0);
    }
}

/// <summary>The <c>maxp</c> table.</summary>
internal static class MaxpTable
{
    public static ushort NumGlyphs(ReadOnlySpan<byte> t)
    {
        if (t.Length < 6)
        {
            throw new FontFormatException("maxp table is too short.");
        }
        return U16(t, 4);
    }
}
