namespace Gpui.Text.OpenType.Tests;

public sealed class FontFaceTests
{
    // Expected values come from fontTools (ttx) dumps of the same files.

    [Fact]
    public void PlexRegularTables()
    {
        var face = TestFonts.PlexRegular;
        Assert.Equal(1000, face.UnitsPerEm);
        Assert.Equal(1019, face.GlyphCount);
        Assert.Equal("IBM Plex Sans", face.FamilyName);
        Assert.Equal("Regular", face.SubfamilyName);
        Assert.Equal(FontWeight.Normal, face.Weight);
        Assert.Equal(FontStyle.Normal, face.Style);
        Assert.Equal(FontStretch.Normal, face.Stretch);
        Assert.False(face.IsMonospace);
        Assert.Equal(OutlineFormat.TrueType, face.OutlineFormat);

        var m = face.Metrics;
        // fsSelection = 320 does not set USE_TYPO_METRICS (bit 7), so hhea applies, not typo (780/-220/300).
        Assert.Equal(1025, m.Ascent);
        Assert.Equal(-275, m.Descent);
        Assert.Equal(0, m.LineGap);
        Assert.Equal(-95, m.UnderlinePosition);
        Assert.Equal(60, m.UnderlineThickness);
        Assert.Equal(698, m.CapHeight);
        Assert.Equal(516, m.XHeight);
        Assert.Equal(new GlyphBounds(-260, -245, 1241, 1119), m.BoundingBox);
    }

    [Fact]
    public void ItalicAndMonospaceFlags()
    {
        Assert.Equal(FontStyle.Italic, TestFonts.PlexItalic.Style);
        Assert.True(TestFonts.PlexItalic.IsItalic);

        var lilex = TestFonts.LilexRegular;
        Assert.Equal("Lilex", lilex.FamilyName);
        Assert.True(lilex.IsMonospace);
        // fsSelection = 192 sets USE_TYPO_METRICS; typo metrics equal hhea here.
        Assert.Equal(1025, lilex.Metrics.Ascent);
        Assert.Equal(-275, lilex.Metrics.Descent);
        Assert.Equal(FontWeight.Bold, TestFonts.LilexBold.Weight);
    }

    [Fact]
    public void CmapLookups()
    {
        var plex = TestFonts.PlexRegular;
        Assert.Equal(33, plex.Glyph('A').Value);
        Assert.Equal(54, plex.Glyph('V').Value);
        Assert.Equal(21, plex.Glyph('o').Value);
        Assert.Equal(173, plex.Glyph('€').Value);
        Assert.Equal(255, plex.Glyph('é').Value);
        Assert.True(plex.GetGlyphIndex(0x1F600).IsNotDef);
        Assert.False(plex.HasGlyph(0x1F600));
        Assert.True(plex.GetGlyphIndex(-1).IsNotDef);
        Assert.True(plex.GetGlyphIndex(0x10FFFF).IsNotDef);

        var lilex = TestFonts.LilexRegular;
        Assert.Equal(1, lilex.Glyph('A').Value);
        Assert.Equal(169, lilex.Glyph('V').Value);
        Assert.Equal(1058, lilex.Glyph('€').Value);
    }

    [Fact]
    public void AdvancesAndSideBearings()
    {
        var plex = TestFonts.PlexRegular;
        Assert.Equal(641, plex.GetAdvanceWidth(plex.Glyph('A')));
        Assert.Equal(23, plex.GetLeftSideBearing(plex.Glyph('A')));
        Assert.Equal(560, plex.GetAdvanceWidth(plex.Glyph('o')));
        Assert.Equal(47, plex.GetLeftSideBearing(plex.Glyph('o')));

        var lilex = TestFonts.LilexRegular;
        Assert.Equal(600, lilex.GetAdvanceWidth(lilex.Glyph('A')));
        // Lilex has fewer hmetrics (1346) than glyphs (1416): later glyphs reuse the last advance.
        Assert.Equal(600, lilex.GetAdvanceWidth(new GlyphId(1400)));
    }

    [Fact]
    public void GlyphBoundsFromGlyf()
    {
        var plex = TestFonts.PlexRegular;
        Assert.True(plex.TryGetGlyphBounds(plex.Glyph('A'), out var a));
        Assert.Equal(new GlyphBounds(23, 0, 618, 698), a);
        Assert.True(plex.TryGetGlyphBounds(plex.Glyph('o'), out var o));
        Assert.Equal(new GlyphBounds(47, -12, 513, 528), o);
        Assert.True(plex.TryGetGlyphBounds(plex.Glyph(' '), out var space));
        Assert.True(space.IsEmpty);
        Assert.False(plex.TryGetGlyphBounds(new GlyphId(5000), out _));
    }

    [Fact]
    public void KerningFromGpos()
    {
        var plex = TestFonts.PlexRegular;
        // HarfBuzz shapes "AV" with an advance of 600 for A (641 - 41).
        Assert.Equal(-41, plex.GetKerning(plex.Glyph('A'), plex.Glyph('V')));
        Assert.Equal(0, plex.GetKerning(plex.Glyph('o'), plex.Glyph('o')));
        Assert.Equal(0, TestFonts.LilexRegular.GetKerning(TestFonts.LilexRegular.Glyph('A'), TestFonts.LilexRegular.Glyph('V')));
    }

    [Fact]
    public void KerningFromLegacyKernTable()
    {
        var dejavu = TestFonts.TryLoadSystem("/usr/share/fonts/truetype/dejavu/DejaVuSans.ttf");
        Assert.SkipWhen(dejavu is null, "DejaVu Sans is not installed.");
        // DejaVu Sans has both GPOS kern and a kern table; both give -131 for A/V (fontTools).
        Assert.Equal(-131, dejavu.GetKerning(dejavu.Glyph('A'), dejavu.Glyph('V')));
        Assert.Equal(-131, dejavu.GetLegacyKerning(dejavu.Glyph('A').Value, dejavu.Glyph('V').Value));
    }

    [Fact]
    public void MalformedDataIsRejected()
    {
        Assert.False(FontFace.TryLoad(new byte[] { 0, 1, 0, 0, 0, 0 }, 0, out _));
        Assert.False(FontFace.TryLoad(new byte[64], 0, out _));
        var data = File.ReadAllBytes(TestFonts.PathOf("ibm-plex-sans/IBMPlexSans-Regular.ttf"));
        Assert.False(FontFace.TryLoad(data.AsMemory(0, 400), 0, out _));
        Assert.False(FontFace.TryLoad(data, 1, out _));
        Assert.Throws<FontFormatException>(() => FontFace.Load(new byte[16]));
        Assert.Equal(1, FontFace.GetFaceCount(data));
        Assert.Equal(0, FontFace.GetFaceCount(new byte[16]));
    }

    [Fact]
    public void TrueTypeCollection()
    {
        const string path = "/usr/share/fonts/truetype/wqy/wqy-zenhei.ttc";
        Assert.SkipUnless(File.Exists(path), "WenQuanYi Zen Hei is not installed.");
        var data = FontData.Open(path, FontDataLoading.MemoryMap);
        int count = FontFace.GetFaceCount(data.Span);
        Assert.True(count >= 2);
        var faces = FontFace.LoadAll(data);
        Assert.Equal(count, faces.Length);
        Assert.All(faces, f => Assert.Contains("WenQuanYi", f.FamilyName, StringComparison.Ordinal));
        Assert.False(faces[0].GetGlyphIndex('中').IsNotDef);
        Assert.Equal(1, faces[1].FaceIndex);
    }

    [Fact]
    public async Task LoadAsyncReadsFile()
    {
        var face = await FontFace.LoadAsync(TestFonts.PathOf("inter/Inter-Regular-subset.otf"), 0, TestContext.Current.CancellationToken);
        Assert.Equal(OutlineFormat.Cff, face.OutlineFormat);
    }

    [Fact]
    public void BitmapOnlyColorFont()
    {
        var emoji = TestFonts.TryLoadSystem("/usr/share/fonts/truetype/noto/NotoColorEmoji.ttf");
        Assert.SkipWhen(emoji is null, "Noto Color Emoji is not installed.");
        Assert.True(emoji.HasColorGlyphs);
        Assert.Equal(OutlineFormat.None, emoji.OutlineFormat);
        Assert.True(emoji.HasGlyph(0x1F600));
        var sink = new BoundsSink();
        Assert.False(emoji.GetGlyphOutline(emoji.GetGlyphIndex(0x1F600), ref sink));
        Assert.True(Gpui.Text.OpenType.Raster.GlyphRasterizer.Shared.GetRasterBounds(emoji, emoji.GetGlyphIndex(0x1F600), 16, default).IsEmpty);
    }

    [Fact]
    public void MemoryMappedLoading()
    {
        var face = FontFace.Load(TestFonts.PathOf("lilex/Lilex-Regular.ttf"), 0, FontDataLoading.MemoryMap);
        Assert.Equal("Lilex", face.FamilyName);
        Assert.Equal(1, face.Glyph('A').Value);
    }
}
