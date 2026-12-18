namespace Gpui.Text.OpenType;

/// <summary>A glyph index inside one font face.</summary>
public readonly record struct GlyphId(ushort Value)
{
    /// <summary>The <c>.notdef</c> glyph, used for characters the font cannot display.</summary>
    public static GlyphId NotDef => default;

    public bool IsNotDef => Value == 0;

    public override string ToString() => Value.ToString(System.Globalization.CultureInfo.InvariantCulture);
}

/// <summary>Font weight on the CSS / OS/2 scale (100 = thin, 400 = regular, 700 = bold, 900 = black).</summary>
public readonly record struct FontWeight(ushort Value) : IComparable<FontWeight>
{
    public static FontWeight Thin => new(100);
    public static FontWeight ExtraLight => new(200);
    public static FontWeight Light => new(300);
    public static FontWeight Normal => new(400);
    public static FontWeight Medium => new(500);
    public static FontWeight SemiBold => new(600);
    public static FontWeight Bold => new(700);
    public static FontWeight ExtraBold => new(800);
    public static FontWeight Black => new(900);

    public int CompareTo(FontWeight other) => Value.CompareTo(other.Value);

    public static bool operator <(FontWeight left, FontWeight right) => left.Value < right.Value;
    public static bool operator >(FontWeight left, FontWeight right) => left.Value > right.Value;
    public static bool operator <=(FontWeight left, FontWeight right) => left.Value <= right.Value;
    public static bool operator >=(FontWeight left, FontWeight right) => left.Value >= right.Value;
}

/// <summary>The slant of a face.</summary>
public enum FontStyle : byte
{
    Normal,
    Italic,
    Oblique,
}

/// <summary>The width of a face (OS/2 <c>usWidthClass</c>, 1 = ultra-condensed, 5 = normal, 9 = ultra-expanded).</summary>
public readonly record struct FontStretch(byte Value) : IComparable<FontStretch>
{
    public static FontStretch UltraCondensed => new(1);
    public static FontStretch Condensed => new(3);
    public static FontStretch Normal => new(5);
    public static FontStretch Expanded => new(7);
    public static FontStretch UltraExpanded => new(9);

    public int CompareTo(FontStretch other) => Value.CompareTo(other.Value);
}

/// <summary>Which outline table a face draws its glyphs from.</summary>
public enum OutlineFormat : byte
{
    /// <summary>No supported outlines (bitmap-only or CFF2 fonts).</summary>
    None,
    /// <summary>Quadratic outlines in <c>glyf</c>/<c>loca</c>.</summary>
    TrueType,
    /// <summary>Cubic Type 2 charstrings in <c>CFF </c>.</summary>
    Cff,
}

/// <summary>An axis-aligned rectangle in font units, y up.</summary>
public readonly record struct GlyphBounds(float XMin, float YMin, float XMax, float YMax)
{
    public float Width => XMax - XMin;
    public float Height => YMax - YMin;
    public bool IsEmpty => XMax <= XMin || YMax <= YMin;
}

/// <summary>
/// Vertical and decorative metrics of a face, in font units (y up). <see cref="Descent"/> is
/// negative for descenders below the baseline, as in <c>hhea</c>.
/// </summary>
public readonly record struct FontMetrics(
    int UnitsPerEm,
    float Ascent,
    float Descent,
    float LineGap,
    float UnderlinePosition,
    float UnderlineThickness,
    float StrikeoutPosition,
    float StrikeoutThickness,
    float CapHeight,
    float XHeight,
    GlyphBounds BoundingBox)
{
    /// <summary>Scales a value in font units to pixels at <paramref name="fontSize"/>.</summary>
    public float Scale(float fontUnits, float fontSize) => fontUnits * fontSize / UnitsPerEm;
}
