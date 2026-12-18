namespace Gpui.Text.OpenType.Tests;

/// <summary>Measures outlines: signed area (finely flattened shoelace), contours and segment kinds.</summary>
internal struct MeasuringSink : IGlyphOutlineSink
{
    private const int Steps = 64;
    private double _x, _y, _startX, _startY;
    public double Area;
    public int Contours, Lines, Quads, Cubics, Closes;
    public bool OpenAtClose;

    private void Segment(double x, double y)
    {
        Area += (_x * y - x * _y) / 2;
        _x = x;
        _y = y;
    }

    public void MoveTo(float x, float y)
    {
        Contours++;
        _x = _startX = x;
        _y = _startY = y;
    }

    public void LineTo(float x, float y)
    {
        Lines++;
        Segment(x, y);
    }

    public void QuadraticTo(float cx, float cy, float x, float y)
    {
        Quads++;
        double x0 = _x, y0 = _y;
        for (int i = 1; i <= Steps; i++)
        {
            double t = (double)i / Steps, mt = 1 - t;
            Segment(mt * mt * x0 + 2 * mt * t * cx + t * t * x, mt * mt * y0 + 2 * mt * t * cy + t * t * y);
        }
    }

    public void CubicTo(float c1x, float c1y, float c2x, float c2y, float x, float y)
    {
        Cubics++;
        double x0 = _x, y0 = _y;
        for (int i = 1; i <= Steps; i++)
        {
            double t = (double)i / Steps, mt = 1 - t;
            Segment(
                mt * mt * mt * x0 + 3 * mt * mt * t * c1x + 3 * mt * t * t * c2x + t * t * t * x,
                mt * mt * mt * y0 + 3 * mt * mt * t * c1y + 3 * mt * t * t * c2y + t * t * t * y);
        }
    }

    public void Close()
    {
        Closes++;
        OpenAtClose |= Math.Abs(_x - _startX) > 1e-3 || Math.Abs(_y - _startY) > 1e-3;
    }
}

public sealed class OutlineTests
{
    private static MeasuringSink Measure(FontFace face, GlyphId glyph)
    {
        var sink = new MeasuringSink();
        Assert.True(face.GetGlyphOutline(glyph, ref sink));
        Assert.Equal(sink.Contours, sink.Closes);
        Assert.False(sink.OpenAtClose, "Every contour must end where it started.");
        return sink;
    }

    // Areas from fontTools AreaPen; TrueType outer contours run clockwise, so areas are negative.
    [Theory]
    [InlineData('A', -130666.0, 2)]
    [InlineData('o', -102958.208, 2)]
    [InlineData('e', -110319.542, 2)]
    public void PlexSimpleGlyphs(char c, double area, int contours)
    {
        var face = TestFonts.PlexRegular;
        var m = Measure(face, face.Glyph(c));
        Assert.Equal(contours, m.Contours);
        Assert.Equal(area, m.Area, tolerance: Math.Abs(area) * 1e-4);
        Assert.Equal(0, m.Cubics);
    }

    [Fact]
    public void CompositeGlyphs()
    {
        var lilex = TestFonts.LilexRegular;
        // Aacute = A + acute.case (glyph 1363), both at offset (0, 0).
        var aacute = new GlyphId(2);
        Assert.True(lilex.IsCompositeGlyph(aacute));
        Assert.False(lilex.IsCompositeGlyph(lilex.Glyph('A')));
        var m = Measure(lilex, aacute);
        Assert.Equal(3, m.Contours);
        Assert.Equal(-143393.5, m.Area, tolerance: 15);
        Assert.Equal(-130295.0 - 13098.5, m.Area, tolerance: 15);
        Assert.True(lilex.TryGetGlyphBounds(aacute, out var b));
        Assert.Equal(new GlyphBounds(31, 0, 570, 949), b);

        // Plex uni2010 reuses the hyphen through a component.
        var plex = TestFonts.PlexRegular;
        Assert.True(plex.IsCompositeGlyph(new GlyphId(86)));
        Assert.Equal(-22446.0, Measure(plex, new GlyphId(86)).Area, tolerance: 5);
    }

    [Fact]
    public void CompositeWithOffsets()
    {
        var dejavu = TestFonts.TryLoadSystem("/usr/share/fonts/truetype/dejavu/DejaVuSans.ttf");
        Assert.SkipWhen(dejavu is null, "DejaVu Sans is not installed.");
        // onequarter: onesuperior + uni2074 at (1163, -668) + fraction at (821, 0).
        var glyph = new GlyphId(126);
        Assert.True(dejavu.IsCompositeGlyph(glyph));
        var m = Measure(dejavu, glyph);
        Assert.Equal(-673996.0, m.Area, tolerance: 70);
        var bounds = new BoundsSink();
        dejavu.GetGlyphOutline(glyph, ref bounds);
        Assert.Equal(new GlyphBounds(137, -29, 1919, 1520), bounds.Bounds);
    }

    [Fact]
    public void BlankGlyphHasNoContours()
    {
        var face = TestFonts.PlexRegular;
        var m = Measure(face, face.Glyph(' '));
        Assert.Equal(0, m.Contours);
        var sink = new MeasuringSink();
        Assert.False(face.GetGlyphOutline(new GlyphId(60000), ref sink));
    }

    [Fact]
    public void TransformIsApplied()
    {
        var face = TestFonts.PlexRegular;
        var sink = new BoundsSink();
        face.GetGlyphOutline(face.Glyph('A'), ref sink, new OutlineTransform(2, 0, 0, -1, 10, 5));
        Assert.Equal(new GlyphBounds(56, -693, 1246, 5), sink.Bounds);
    }

    [Theory]
    [InlineData('A', 642421.2, 2)]
    [InlineData('o', 507319.5, 2)]
    [InlineData('e', 556711.45, 2)]
    public void CffGlyphs(char c, double area, int contours)
    {
        var face = TestFonts.InterCff;
        Assert.Equal(OutlineFormat.Cff, face.OutlineFormat);
        var m = Measure(face, face.Glyph(c));
        Assert.Equal(contours, m.Contours);
        Assert.Equal(area, m.Area, tolerance: Math.Abs(area) * 1e-4);
        Assert.Equal(0, m.Quads);
    }

    [Fact]
    public void CffFaceProperties()
    {
        var face = TestFonts.InterCff;
        Assert.Equal("Inter", face.FamilyName);
        Assert.Equal(2048, face.UnitsPerEm);
        Assert.Equal(216, face.GlyphCount);
        Assert.Equal(1, face.Glyph('A').Value);
        Assert.Equal(1413, face.GetAdvanceWidth(face.Glyph('A')));
        Assert.Equal(1490, face.Metrics.CapHeight);
        Assert.Equal(1118, face.Metrics.XHeight);
        Assert.True(face.TryGetGlyphBounds(face.Glyph('o'), out var o));
        Assert.Equal(new GlyphBounds(104, -24, 1124, 1132), o);
        // Aacute uses a subroutine-heavy charstring with three contours.
        var m = Measure(face, face.Glyph('Á'));
        Assert.Equal(3, m.Contours);
        Assert.Equal(693577.2, m.Area, tolerance: 70);
    }

    [Fact]
    public void CidKeyedCff()
    {
        var unifont = TestFonts.TryLoadSystem("/usr/share/fonts/opentype/unifont/unifont.otf");
        Assert.SkipWhen(unifont is null, "GNU Unifont is not installed.");
        Assert.Equal(OutlineFormat.Cff, unifont.OutlineFormat);
        // CID-keyed with FDSelect format 3; areas from fontTools AreaPen.
        var a = Measure(unifont, unifont.Glyph('A'));
        Assert.Equal(384.0, a.Area, tolerance: 0.01);
        var zhong = Measure(unifont, unifont.Glyph('中'));
        Assert.Equal(3, zhong.Contours);
        Assert.Equal(768.0, zhong.Area, tolerance: 0.01);
        Assert.True(unifont.TryGetGlyphBounds(unifont.Glyph('中'), out var b));
        Assert.Equal(new GlyphBounds(8, -8, 52, 56), b);
    }

    [Fact]
    public void AllGlyphsDecode()
    {
        foreach (var face in new[] { TestFonts.PlexRegular, TestFonts.LilexRegular, TestFonts.InterCff })
        {
            for (int g = 0; g < face.GlyphCount; g++)
            {
                var sink = new MeasuringSink();
                Assert.True(face.GetGlyphOutline(new GlyphId((ushort)g), ref sink), $"{face.FamilyName} glyph {g}");
                Assert.Equal(sink.Contours, sink.Closes);
            }
        }
    }

    [Fact]
    public void SystemCffFontsDecode()
    {
        const string dir = "/usr/share/fonts/opentype";
        Assert.SkipUnless(Directory.Exists(dir), "No system OpenType fonts.");
        int checkedFaces = 0;
        foreach (var path in Directory.EnumerateFiles(dir, "*.otf", SearchOption.AllDirectories).Take(12))
        {
            if (!FontFace.TryLoad(File.ReadAllBytes(path), 0, out var face) || face.OutlineFormat != OutlineFormat.Cff)
            {
                continue;
            }
            checkedFaces++;
            for (int g = 0; g < Math.Min(face.GlyphCount, 3000); g++)
            {
                var sink = new MeasuringSink();
                Assert.True(face.GetGlyphOutline(new GlyphId((ushort)g), ref sink), $"{path} glyph {g}");
            }
        }
        Assert.SkipWhen(checkedFaces == 0, "No CFF fonts found.");
    }
}
