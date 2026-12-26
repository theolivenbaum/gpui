using System.Globalization;
using System.Text.Json;
using Gpui.Text;
using HarfBuzz.Collection;

namespace Gpui.Tests;

/// <summary>
/// Port-only <see cref="BaselineMetrics.Css"/>: baselines where Chromium puts them, from <c>Data/Chromium/baselines.json</c>
/// (regenerate with <c>scripts/chromium-text-metrics.js</c>): five fonts, sixteen sizes, ten line heights, three lines each.
/// </summary>
public sealed class CssBaselineTests
{
    private static readonly string[] FontFiles =
        ["IBMPlexSans-Regular.ttf", "Literata-VF.ascii.ttf", "inter-latin-wght-normal.woff2", "NotoSansCJKsc.subset.otf", "ZeitungSerif-opsz.ascii.ttf"];

    private static readonly Lazy<OpenTypeTextSystem> s_fonts = new(() =>
    {
        var system = new OpenTypeTextSystem(new FontCollection());
        system.AddFonts(FontFiles.Select(f => (ReadOnlyMemory<byte>)File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fonts", f))));
        return system;
    });

    internal sealed record Case(string Family, float Size, string LineHeight, float[] Baselines, float Height);

    internal static IEnumerable<Case> Cases()
    {
        using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Data", "Chromium", "baselines.json")));
        foreach (JsonElement c in doc.RootElement.GetProperty("cases").EnumerateArray())
        {
            yield return new Case(c.GetProperty("family").GetString()!, c.GetProperty("size").GetSingle(), c.GetProperty("lineHeight").GetString()!,
                [.. c.GetProperty("baselines").EnumerateArray().Select(b => b.GetSingle())], c.GetProperty("height").GetSingle());
        }
    }

    internal static DefiniteLength LineHeightOf(string css) => css.EndsWith("px", StringComparison.Ordinal)
        ? Px(float.Parse(css[..^2], CultureInfo.InvariantCulture))
        : DefiniteLength.Fraction(float.Parse(css, CultureInfo.InvariantCulture));

    /// <summary>The bottoms of the H glyphs (flat on the baseline) of three lines, and the text's height.</summary>
    private static (float[] Bottoms, float Height) Render(TestAppContext cx, Case c, BaselineMetrics metrics)
    {
        var window = cx.OpenWindow((_, app) => app.New(() => new RenderFn(() =>
            Div().Flex().FlexCol().ItemsStart().Child(
                Div().Bg(Rgb(0xeeeeee)).FontFamily(c.Family).TextSize(Px(c.Size)).LineHeight(LineHeightOf(c.LineHeight)).FractionalLineHeight()
                    .BaselineMetrics(metrics).Child("H\nH\nH")))), new Size<Pixels>(400, 400));
        float[] bottoms = [.. window.Scene.MonochromeSprites.AsSpan().ToArray().Select(s => s.Bounds.Origin.Y.Value + s.Bounds.Size.Height.Value).Order()];
        float height = window.Scene.Quads.AsSpan().ToArray().Single().Bounds.Size.Height.Value;
        return (bottoms, height);
    }

    /// <summary>Line heights, baselines and block heights to the layout unit.</summary>
    [Fact]
    public void MetricsMatchChromium()
    {
        var text = new TextSystem(s_fonts.Value);
        var mismatches = new List<string>();
        int count = 0;
        foreach (Case c in Cases())
        {
            count++;
            Pixels lineHeight = TextSystem.CssLineHeight(LineHeightOf(c.LineHeight), Px(c.Size), Px(16));
            CssFontMetrics metrics = text.CssFontMetrics(text.ResolveFont(Font.Create(c.Family)), Px(c.Size));
            float baseline = TextSystem.CssBaselineOffset(lineHeight, metrics).Value;
            float[] baselines = [.. Enumerable.Range(0, 3).Select(i => MathF.Floor(baseline) + (i * lineHeight.Value))];
            if (!baselines.SequenceEqual(c.Baselines) || lineHeight.Value * 3 != c.Height)
            {
                mismatches.Add($"{c.Family} {c.Size}px / {c.LineHeight}: Chromium {string.Join(", ", c.Baselines)} (height {c.Height}), ours {string.Join(", ", baselines)} (height {lineHeight.Value * 3})");
            }
        }
        Assert.Equal(800, count);
        Assert.True(mismatches.Count == 0, $"{mismatches.Count} mismatches:\n" + string.Join('\n', mismatches.Take(40)));
    }

    /// <summary>Painted glyphs sit on those baselines, rounded half up to device pixels like Skia's.</summary>
    [Fact]
    public void GlyphsArePaintedOnChromiumsBaselines()
    {
        var cx = new TestAppContext(0, s_fonts.Value);
        var mismatches = new List<string>();
        foreach (Case c in Cases())
        {
            float[] bottoms = Render(cx, c, BaselineMetrics.Css).Bottoms;
            float[] expected = [.. c.Baselines.Select(b => MathF.Floor(b + 0.5f))];
            if (!bottoms.SequenceEqual(expected))
            {
                mismatches.Add($"{c.Family} {c.Size}px / {c.LineHeight}: Chromium {string.Join(", ", c.Baselines)}, ours {string.Join(", ", bottoms)}");
            }
        }
        Assert.True(mismatches.Count == 0, $"{mismatches.Count} mismatches:\n" + string.Join('\n', mismatches.Take(40)));
    }

    /// <summary>A text whose measurement is reused in a later frame keeps its baseline.</summary>
    [Fact]
    public void BaselinesSurviveReusedMeasurements()
    {
        var cx = new TestAppContext(0, s_fonts.Value);
        var window = cx.OpenWindow((_, app) => app.New(() => new RenderFn(() =>
            Div().FontFamily("Literata").TextSize(Px(14)).LineHeight(DefiniteLength.Fraction(1.4f)).FractionalLineHeight()
                .BaselineMetrics(BaselineMetrics.Css).Child("H\nH\nH"))), new Size<Pixels>(400, 400));
        float[] Bottoms() => [.. window.Scene.MonochromeSprites.AsSpan().ToArray().Select(s => s.Bounds.Origin.Y.Value + s.Bounds.Size.Height.Value).Order()];
        // Chromium: 15, 34.59375, 54.1875.
        Assert.Equal([15f, 35f, 54f], Bottoms());
        window.Refresh();
        Assert.Equal([15f, 35f, 54f], Bottoms());
    }

    /// <summary>GPUI's centred fractional metrics (the default) put about half of these a pixel away from Chromium.</summary>
    [Fact]
    public void ExactMetricsDifferFromChromium()
    {
        var cx = new TestAppContext(0, s_fonts.Value);
        int differing = Cases().Count(c => !Render(cx, c, BaselineMetrics.Exact).Bottoms.SequenceEqual(c.Baselines.Select(b => MathF.Floor(b + 0.5f))));
        // 391 of the 800 cases at the time of writing.
        Assert.InRange(differing, 300, 500);
    }

    [Fact]
    public void CssFontMetricsRoundAscentDescentAndLineGap()
    {
        var text = new TextSystem(s_fonts.Value);
        // Literata: typo metrics (USE_TYPO_METRICS) 1177 / -308 / 0 per 1000; at 16 px 18.832 and 4.928 round to 19 and 5.
        CssFontMetrics literata = text.CssFontMetrics(text.ResolveFont(Font.Create("Literata")), Px(16));
        Assert.Equal(new CssFontMetrics(Px(19), Px(5), Px(0), Px(24)), literata);
        // IBM Plex Sans: hhea 1025 / -275 / 0 (its typo metrics aren't used); at 13 px 13.325 and 3.575 round to 13 and 4.
        Assert.Equal(new CssFontMetrics(Px(13), Px(4), Px(0), Px(17)), text.CssFontMetrics(text.ResolveFont(Font.Create("IBM Plex Sans")), Px(13)));
    }
}
