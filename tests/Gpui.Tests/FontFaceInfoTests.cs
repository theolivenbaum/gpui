using Gpui.Text;
using HarfBuzz.Collection;

namespace Gpui.Tests;

/// <summary>Port of the tests of Rust's <c>font_face_info.rs</c>: which glyphs the native text systems draw in color.</summary>
public class FontFaceInfoTests
{
    private static readonly ColorGlyphSupport Layers = new(ColrSupport.Layers, ColorBitmapSupport.Drawn);
    private static readonly ColorGlyphSupport PaintGraphs = new(ColrSupport.LayersAndPaintGraphs, ColorBitmapSupport.Drawn);

    private static byte[] Font(string name) => File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fonts", name));

    private static GlyphId Glyph(byte[] font, string family, char character)
    {
        var text = new OpenTypeTextSystem(new FontCollection());
        text.AddFonts([font]);
        return text.GlyphForChar(text.FontId(Gpui.Font.Create(family)), character) ?? throw new InvalidOperationException($"no glyph for {character}");
    }

    private static FontFaceInfo FromTables(byte[] font, ColorGlyphSupport support, Func<uint, byte[]?, byte[]?>? replace = null) =>
        FontFaceInfo.FromTables(tag =>
        {
            byte[]? table = FontFaceInfo.ReadTable(font, 0, tag);
            return replace is null ? table : replace(tag, table);
        }, support);

    [Fact]
    public void ColrLayerGlyphsAreColorGlyphs()
    {
        byte[] font = Font("GpuiTestColor.ttf");
        foreach (FontFaceInfo info in new[] { FontFaceInfo.FromFontData(font, 0, Layers), FromTables(font, Layers) })
        {
            Assert.True(info.IsColorGlyph(Glyph(font, "GpuiTestColor", 'A')));
            Assert.False(info.IsColorGlyph(Glyph(font, "GpuiTestColor", 'm')));
        }
    }

    [Fact]
    public void ColrPaintGraphsAreColorGlyphsOnlyWhereDrawn()
    {
        byte[] font = Font("GpuiTestColorV1.ttf");
        GlyphId paintGraph = Glyph(font, "GpuiTestColorV1", 'A');
        foreach ((ColorGlyphSupport support, bool isColor) in new[] { (Layers, false), (PaintGraphs, true) })
        {
            Assert.Equal(isColor, FontFaceInfo.FromFontData(font, 0, support).IsColorGlyph(paintGraph));
            Assert.Equal(isColor, FromTables(font, support).IsColorGlyph(paintGraph));
        }
    }

    [Fact]
    public void MissingPaletteAndDisabledBitmapsDoNotMarkColorGlyphs()
    {
        byte[] font = Font("GpuiTestColor.ttf");
        FontFaceInfo info = FromTables(font, Layers with { Bitmaps = ColorBitmapSupport.NotDrawn }, (tag, table) =>
        {
            if (tag == FontFaceInfo.Tag("CBDT") || tag == FontFaceInfo.Tag("CBLC") || tag == FontFaceInfo.Tag("sbix"))
            {
                throw new InvalidOperationException("bitmap lookup is disabled");
            }
            return tag == FontFaceInfo.Tag("CPAL") ? null : table;
        });
        Assert.False(info.IsColorGlyph(Glyph(font, "GpuiTestColor", 'A')));
    }

    [Fact]
    public void UnusablePalettesDoNotMarkColorGlyphs()
    {
        byte[] font = Font("GpuiTestColor.ttf");
        byte[] palette = FontFaceInfo.ReadTable(font, 0, FontFaceInfo.Tag("CPAL"))!;
        Assert.True(FontFaceInfo.HasPalettes(palette));
        byte[] empty = [.. palette];
        empty[2] = empty[3] = 0; // numPaletteEntries
        byte[] invalidIndex = [.. palette];
        int palettes = (palette[4] << 8) | palette[5];
        invalidIndex.AsSpan(12, palettes * 2).Fill(0xFF); // colorRecordIndices
        GlyphId a = Glyph(font, "GpuiTestColor", 'A');
        foreach ((string name, byte[] data) in new[]
        {
            ("no palettes", new byte[12]),
            ("empty palette", empty),
            ("out-of-range index", invalidIndex),
            ("missing indices", palette[..12]),
            ("truncated records", palette[..^1]),
        })
        {
            FontFaceInfo info = FromTables(font, Layers, (tag, table) => tag == FontFaceInfo.Tag("CPAL") ? data : table);
            Assert.False(info.IsColorGlyph(a), name);
        }
    }

    private static readonly byte[] PngHeader = [0x89, (byte)'P', (byte)'N', (byte)'G', 13, 10, 0x1A, 10, 0, 0, 0, 13, (byte)'I', (byte)'H', (byte)'D', (byte)'R', 0, 0, 0, 1, 0, 0, 0, 1];

    private static void BigEndian(List<byte> bytes, uint value) => bytes.AddRange([(byte)(value >> 24), (byte)(value >> 16), (byte)(value >> 8), (byte)value]);

    [Fact]
    public void EmptyBitmapDoesNotBorrowTheNextGlyphsImage()
    {
        // One CBLC size with a format 1 index. Glyphs 1 and 2 start at the same offset, so only glyph 2 owns the
        // format 17 PNG in CBDT.
        var locations = new List<byte>();
        foreach (uint value in new uint[] { 0x00030000, 1, 56, 28, 1 })
        {
            BigEndian(locations, value);
        }
        while (locations.Count < 48)
        {
            locations.Add(0);
        }
        locations.AddRange([0, 1, 0, 2, 16, 16, 32, 1]);
        locations.AddRange([0, 1, 0, 2, 0, 0, 0, 8]);
        locations.AddRange([0, 1, 0, 17, 0, 0, 0, 4]);
        locations.AddRange([0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 33]);
        var data = new List<byte> { 0, 3, 0, 0, 1, 1, 0, 0, 1, 0, 0, 0, 24 };
        data.AddRange(PngHeader);
        Assert.False(FontFaceInfo.HasCbdtImage([.. data], [.. locations], 1));
        Assert.True(FontFaceInfo.HasCbdtImage([.. data], [.. locations], 2));
    }

    [Fact]
    public void SbixFollowsDuplicateImagesButStopsOnCycles()
    {
        // A strike of three glyphs: a PNG header, a duplicate of it and a self-reference.
        var strike = new List<byte> { 0, 16, 0, 72 };
        foreach (uint offset in new uint[] { 20, 52, 62, 72 })
        {
            BigEndian(strike, offset);
        }
        strike.AddRange("\0\0\0\0png "u8.ToArray());
        strike.AddRange(PngHeader);
        strike.AddRange("\0\0\0\0dupe\0\0"u8.ToArray());
        strike.AddRange("\0\0\0\0dupe\0\x02"u8.ToArray());
        byte[] bytes = [.. strike];
        Assert.True(FontFaceInfo.HasSbixImage(bytes, 0, 3, 0));
        Assert.True(FontFaceInfo.HasSbixImage(bytes, 0, 3, 1));
        Assert.False(FontFaceInfo.HasSbixImage(bytes, 0, 3, 2));
    }

    [Fact]
    public void FacesWithoutColorTablesHaveNoColorGlyphs()
    {
        byte[] font = Font("Lilex-Regular.ttf");
        Assert.True(FontFaceInfo.FromFontData(font, 0, PaintGraphs).ColorGlyphs.IsEmpty);
        Assert.True(FontFaceInfo.FromTables(_ => null, PaintGraphs).ColorGlyphs.IsEmpty);
    }
}
