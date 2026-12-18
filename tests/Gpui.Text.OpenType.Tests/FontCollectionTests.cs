using Gpui.Text.OpenType.Collection;

namespace Gpui.Text.OpenType.Tests;

public sealed class FontCollectionTests
{
    private static FontCollection TestCollection()
    {
        var collection = new FontCollection();
        collection.AddDirectory(TestFonts.Directory);
        return collection;
    }

    [Fact]
    public void IndexesDirectoryLazily()
    {
        var collection = TestCollection();
        var families = collection.FamilyNames;
        Assert.Equal(["IBM Plex Sans", "Inter", "Lilex"], families);
        Assert.Equal(5, collection.Descriptors.Count);
        var bold = Assert.Single(collection.Descriptors, d => d.FamilyName == "Lilex" && d.Weight == FontWeight.Bold);
        Assert.Equal(FontStyle.Normal, bold.Style);
        Assert.True(bold.IsMonospace);
        Assert.EndsWith("Lilex-Bold.ttf", bold.Path, StringComparison.Ordinal);
        Assert.Equal("Lilex-Bold", bold.PostScriptName);
    }

    [Theory]
    [InlineData("Lilex", 700, FontStyle.Normal, "Lilex-Bold")]
    [InlineData("lilex", 600, FontStyle.Normal, "Lilex-Bold")] // > 500: heavier first.
    [InlineData("Lilex", 450, FontStyle.Normal, "Lilex-Regular")] // 400–500: then lighter.
    [InlineData("Lilex", 300, FontStyle.Normal, "Lilex-Regular")] // < 400: lighter, then heavier.
    [InlineData("Lilex", 400, FontStyle.Italic, "Lilex-Regular")] // No italic: falls back to normal.
    [InlineData("IBM Plex Sans", 400, FontStyle.Italic, "IBMPlexSans-Italic")]
    [InlineData("IBM Plex Sans", 400, FontStyle.Oblique, "IBMPlexSans-Italic")]
    [InlineData("IBM Plex Sans", 700, FontStyle.Normal, "IBMPlexSans")]
    public void MatchesLikeCss(string family, int weight, FontStyle style, string postScriptName)
    {
        var collection = TestCollection();
        var match = collection.Match(new FontQuery(family, new FontWeight((ushort)weight), style, FontStretch.Normal));
        Assert.NotNull(match);
        Assert.Equal(postScriptName, match.PostScriptName);
    }

    [Fact]
    public void UnknownFamilyDoesNotMatch()
    {
        Assert.Null(TestCollection().Match(new FontQuery("No Such Family")));
        Assert.Null(TestCollection().MatchFace(new FontQuery("No Such Family")));
    }

    private static FontDescriptor Synthetic(int weight, FontStyle style = FontStyle.Normal, int stretch = 5) =>
        new(null, 0, "F", "F", "", "", $"{weight}-{style}-{stretch}", new FontWeight((ushort)weight), style, new FontStretch((byte)stretch), false);

    [Fact]
    public void CssWeightAndStretchRules()
    {
        FontDescriptor[] faces = [Synthetic(100), Synthetic(300), Synthetic(500), Synthetic(600), Synthetic(900)];
        int Pick(int w) => FontCollection.MatchIndex(faces, new FontQuery("F", new FontWeight((ushort)w), FontStyle.Normal, FontStretch.Normal));
        Assert.Equal(2, Pick(400)); // 400 → 500 first.
        Assert.Equal(2, Pick(500));
        Assert.Equal(3, Pick(550)); // > 500 → heavier first.
        Assert.Equal(1, Pick(350)); // < 400 → lighter first.
        Assert.Equal(0, Pick(200)); // lighter: 100.
        Assert.Equal(4, Pick(800));
        Assert.Equal(4, Pick(1000)); // Nothing heavier: the heaviest lighter one.

        FontDescriptor[] widths = [Synthetic(400, stretch: 3), Synthetic(400, stretch: 7)];
        Assert.Equal(0, FontCollection.MatchIndex(widths, new FontQuery("F", FontWeight.Normal, FontStyle.Normal, FontStretch.Normal)));
        Assert.Equal(1, FontCollection.MatchIndex(widths, new FontQuery("F", FontWeight.Normal, FontStyle.Normal, new FontStretch(6))));

        FontDescriptor[] styles = [Synthetic(400, FontStyle.Oblique), Synthetic(700, FontStyle.Italic)];
        Assert.Equal(1, FontCollection.MatchIndex(styles, new FontQuery("F", FontWeight.Normal, FontStyle.Italic, FontStretch.Normal)));
        Assert.Equal(0, FontCollection.MatchIndex(styles, new FontQuery("F", FontWeight.Bold, FontStyle.Normal, FontStretch.Normal)));
    }

    [Fact]
    public void LoadsFacesOnceAndCachesThem()
    {
        var collection = TestCollection();
        var a = collection.MatchFace(new FontQuery("Lilex"));
        var b = collection.MatchFace(new FontQuery("Lilex"));
        Assert.NotNull(a);
        Assert.Same(a, b);
        var descriptor = collection.Match(new FontQuery("Lilex"))!;
        Assert.Same(a, collection.LoadFace(descriptor));
        Assert.Equal("Lilex", a.FamilyName);
    }

    [Fact]
    public void InMemoryFonts()
    {
        var collection = new FontCollection();
        var faces = collection.AddFontData(File.ReadAllBytes(TestFonts.PathOf("inter/Inter-Regular-subset.otf")));
        var face = Assert.Single(faces);
        Assert.Same(face, collection.MatchFace(new FontQuery("Inter")));
    }

    [Fact]
    public void FallbackFindsFontWithGlyph()
    {
        var collection = TestCollection();
        var boxDrawing = collection.FindFallback(0x2500, FontWeight.Normal, FontStyle.Normal);
        Assert.NotNull(boxDrawing);
        Assert.Equal("Lilex", boxDrawing.FamilyName);
        Assert.Equal(FontWeight.Normal, boxDrawing.Weight);
        Assert.Same(boxDrawing, collection.FindFallback(0x2500, FontWeight.Normal, FontStyle.Normal));

        var bold = collection.FindFallback(0x2500, FontWeight.Bold, FontStyle.Normal);
        Assert.Equal(FontWeight.Bold, bold!.Weight);

        Assert.Null(collection.FindFallback(0x1F600, FontWeight.Normal, FontStyle.Normal));
        var excluded = collection.FindFallback(0x2500, FontWeight.Normal, FontStyle.Normal, [boxDrawing, bold]);
        Assert.Null(excluded);
    }

    [Fact]
    public async Task ScanAsyncIndexesInTheBackground()
    {
        var collection = TestCollection();
        await collection.ScanAsync(TestContext.Current.CancellationToken);
        Assert.Equal(5, collection.Descriptors.Count);
    }

    [Fact]
    public void SkipsJunkFiles()
    {
        string dir = Path.Combine(Path.GetTempPath(), "gpui-ot-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            File.WriteAllBytes(Path.Combine(dir, "junk.ttf"), new byte[100]);
            File.WriteAllText(Path.Combine(dir, "readme.txt"), "not a font");
            File.Copy(TestFonts.PathOf("lilex/Lilex-Regular.ttf"), Path.Combine(dir, "Lilex.ttf"));
            var collection = new FontCollection(FontDataLoading.ReadAll);
            collection.AddDirectory(dir);
            collection.AddDirectory(Path.Combine(dir, "missing"));
            Assert.Equal(["Lilex"], collection.FamilyNames);
            Assert.Equal(0, collection.AddFile(Path.Combine(dir, "junk.ttf")));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void SystemFonts()
    {
        var dirs = FontCollection.GetSystemFontDirectories();
        Assert.SkipWhen(dirs.Count == 0, "No system font directories.");
        var collection = FontCollection.CreateSystem();
        Assert.SkipWhen(collection.Descriptors.Count == 0, "No system fonts installed.");
        var sans = collection.ResolveGenericFamily(GenericFontFamily.SansSerif);
        var mono = collection.ResolveGenericFamily(GenericFontFamily.Monospace);
        if (OperatingSystem.IsLinux() && File.Exists("/usr/share/fonts/truetype/dejavu/DejaVuSans.ttf"))
        {
            Assert.Equal("DejaVu Sans", sans);
            Assert.Equal("DejaVu Sans Mono", mono);
            var bold = collection.MatchFace(new FontQuery("DejaVu Sans", FontWeight.Bold, FontStyle.Normal, FontStretch.Normal));
            Assert.Equal("DejaVu Sans Bold", bold!.FullName);
        }
        if (sans is not null)
        {
            var face = collection.MatchFace(new FontQuery(sans));
            Assert.NotNull(face);
            Assert.False(face.GetGlyphIndex('A').IsNotDef);
        }
    }
}
