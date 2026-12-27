using Gpui.Platform.Android.Fonts;
using HarfBuzz.Collection;
using HbStretch = HarfBuzz.FontStretch;
using HbStyle = HarfBuzz.FontStyle;
using HbWeight = HarfBuzz.FontWeight;

namespace Gpui.Platform.Android.Tests;

public sealed class FontConfigTests
{
    // The shape of Android's /system/etc/fonts.xml (abridged, with the elements and attributes the parser reads).
    private const string FontsXml = """
        <?xml version="1.0" encoding="utf-8"?>
        <!-- a comment -->
        <familyset version="23">
            <!-- first font is default -->
            <family name="sans-serif">
                <font weight="100" style="normal">Roboto-Thin.ttf</font>
                <font weight="400" style="normal">Roboto-Regular.ttf</font>
                <font weight="400" style="italic">Roboto-Italic.ttf</font>
                <font weight="700" style="normal">Roboto-Bold.ttf</font>
            </family>
            <alias name="sans-serif-thin" to="sans-serif" weight="100" />
            <alias name="arial" to="sans-serif" />
            <alias name="helvetica" to="arial" />
            <family name="serif">
                <font weight="400" style="normal" postScriptName="NotoSerif">NotoSerif-Regular.ttf</font>
            </family>
            <family name="monospace">
                <font weight="400" style="normal">DroidSansMono.ttf</font>
            </family>
            <family lang="und-Arab" variant="elegant">
                <font weight="400" style="normal">NotoNaskhArabic-Regular.ttf</font>
            </family>
            <family lang="und-Arab" variant="compact">
                <font weight="400" style="normal">NotoNaskhArabicUI-Regular.ttf</font>
            </family>
            <family lang="und-Thai">
                <font weight="400" style="normal">NotoSansThai-VF.ttf
                    <axis tag="wght" stylevalue="400" />
                </font>
            </family>
            <family lang="zh-Hans">
                <font weight="400" style="normal" index="2">NotoSansCJK-Regular.ttc</font>
            </family>
            <family lang="und-Zsye">
                <font weight="400" style="normal">NotoColorEmoji.ttf</font>
            </family>
            <family-list name="cursive">
                <family><font weight="400" style="normal">DancingScript-Regular.ttf</font></family>
            </family-list>
        </familyset>
        """;

    private static readonly AndroidFontConfig Config = AndroidFontConfig.Parse(FontsXml);

    [Fact]
    public void ParsesFamiliesFontsAndAliases()
    {
        AndroidFontFamily sans = Config.Families[0];
        Assert.Equal("sans-serif", sans.Name);
        Assert.Equal(
            [new("Roboto-Thin.ttf", 100, false, 0), new("Roboto-Regular.ttf", 400, false, 0), new("Roboto-Italic.ttf", 400, true, 0), new AndroidFontFile("Roboto-Bold.ttf", 700, false, 0)],
            sans.Fonts);
        Assert.Equal(new AndroidFontAlias("sans-serif-thin", "sans-serif", 100), Config.Aliases[0]);
        // The text before an <axis> child is the file name; index selects a face of a collection.
        Assert.Equal("NotoSansThai-VF.ttf", Config.Families.Single(f => f.Lang == "und-Thai").Fonts[0].FileName);
        Assert.Equal(2, Config.Families.Single(f => f.Lang == "zh-Hans").Fonts[0].Index);
        Assert.Equal("elegant", Config.Families.First(f => f.Lang == "und-Arab").Variant);
        // A <family-list> names the families inside it.
        Assert.Equal("cursive", Config.Families[^1].Name);
    }

    [Fact]
    public void ResolvesNamesThroughAliases()
    {
        Assert.Same(Config.Families[0], Config.Resolve("helvetica"));
        Assert.Same(Config.Families[0], Config.Resolve("SANS-SERIF"));
        Assert.Equal("serif", Config.Resolve("serif")?.Name);
        Assert.Null(Config.Resolve("fantasy"));
        Assert.Null(AndroidFontConfig.Parse("""<familyset><alias name="a" to="b"/><alias name="b" to="a"/></familyset>""").Resolve("a"));
    }

    [Fact]
    public void FallbackFamiliesKeepTheirOrder() =>
        Assert.Equal(["und-Arab", "und-Arab", "und-Thai", "zh-Hans", "und-Zsye"], Config.FallbackFamilies.Select(f => f.Lang));

    [Fact]
    public void SettingsUseTheFamilyNamesTheFontsDeclare()
    {
        FontDescriptor Face(string file, string family, int index = 0, ushort weight = 400) =>
            new($"/system/fonts/{file}", index, family, family, "Regular", family, family, new HbWeight(weight), HbStyle.Normal, HbStretch.Normal, false);
        FontDescriptor[] installed =
        [
            Face("Roboto-Bold.ttf", "Roboto Bold", weight: 700),
            Face("Roboto-Regular.ttf", "Roboto"),
            Face("NotoSerif-Regular.ttf", "Noto Serif"),
            Face("DroidSansMono.ttf", "Droid Sans Mono"),
            Face("NotoNaskhArabic-Regular.ttf", "Noto Naskh Arabic"),
            Face("NotoNaskhArabicUI-Regular.ttf", "Noto Naskh Arabic UI"),
            Face("NotoSansCJK-Regular.ttc", "Noto Sans CJK JP", 0),
            Face("NotoSansCJK-Regular.ttc", "Noto Sans CJK SC", 2),
            Face("NotoColorEmoji.ttf", "Noto Color Emoji"),
        ];

        Gpui.Text.SystemFontSettings settings = AndroidFonts.Settings(Config, installed);

        Assert.Equal("Roboto", settings.SystemUi);
        Assert.Equal("Roboto", settings.SansSerif);
        Assert.Equal("Noto Serif", settings.Serif);
        Assert.Equal("Droid Sans Mono", settings.Monospace);
        // The default family first, then the fallback families in fonts.xml's order (missing files skipped, the
        // collection face its index names).
        Assert.Equal(["Roboto", "Noto Naskh Arabic", "Noto Naskh Arabic UI", "Noto Sans CJK SC", "Noto Color Emoji"], settings.Fallbacks);
    }
}
