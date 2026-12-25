using System.Globalization;
using System.Text;
using System.Text.Json;
using Gpui.Text;

namespace Gpui.Tests;

/// <summary>
/// Port-only <see cref="LineBreakRules.Css"/>: the opportunities Chromium takes, from the corpus in
/// <c>Data/Chromium</c> (regenerate with <c>scripts/chromium-line-breaks.js</c>).
/// </summary>
public sealed class CssLineBreakTests
{
    /// <summary>
    /// Chromium's line breaker doesn't take every opportunity its iterator reports between emoji modifiers without a base
    /// (U+1F3FB..U+1F3FF following anything but an emoji base and followed by another modifier: only the last one is
    /// split off, which depends on how the emoji font shapes the run). Not modelled.
    /// </summary>
    private static bool IsKnownDifference(string text)
    {
        for (int i = 0; i + 3 < text.Length; i++)
        {
            if (char.IsSurrogatePair(text, i) && char.ConvertToUtf32(text, i) is >= 0x1F3FB and <= 0x1F3FF
                && char.IsSurrogatePair(text, i + 2) && char.ConvertToUtf32(text, i + 2) is >= 0x1F3FB and <= 0x1F3FF)
            {
                return true;
            }
        }
        return false;
    }

    private static string DataPath(string name) => Path.Combine(AppContext.BaseDirectory, "Data", "Chromium", name);

    internal static List<int> CssBreaks(string text)
    {
        byte[] result = new byte[text.Length + 1];
        CssLineBreaks.Compute(text, result);
        var breaks = new List<int>();
        for (int i = 1; i < text.Length; i++)
        {
            if (result[i] != CssLineBreaks.NoBreak)
            {
                breaks.Add(i);
            }
        }
        return breaks;
    }

    private static int[] Columns(string line) =>
        [.. line["# columns: ".Length..].Split(' ').Select(h => int.Parse(h, NumberStyles.HexNumber, CultureInfo.InvariantCulture))];

    private static string Describe(string text)
    {
        var sb = new StringBuilder();
        foreach (Rune rune in text.EnumerateRunes())
        {
            sb.Append(rune.Value is > 0x20 and < 0x7F ? rune.ToString() : $"U+{rune.Value:X4}").Append(' ');
        }
        return sb.ToString().TrimEnd();
    }

    // Every UTF-16 unit is a 10 px cluster.
    private static LineLayout Monospace(string text) => new()
    {
        FontSize = new Pixels(10),
        Width = new Pixels(text.Length * 10),
        Ascent = new Pixels(8),
        Descent = new Pixels(2),
        Length = text.Length,
        Runs = [new ShapedRun(new FontId(0), [.. Enumerable.Range(0, text.Length).Select(i => new ShapedGlyph(new GlyphId(1), new Point<Pixels>(new Pixels(i * 10), Pixels.Zero), i, false))])],
    };

    private static int[] Wraps(string text, string fittingPrefix, LineBreakRules rules) =>
        TextSystem.ComputeWraps(text, Monospace(text), new Pixels(fittingPrefix.Length * 10), OverflowWrap.Normal, rules);

    // Tesserae's cases: Chromium keeps "mount/removal" whole and breaks "5-|10"; UAX #14 (GPUI's default) does the opposite.
    [Theory]
    [InlineData("aaa mount/removal", "aaa mount/", LineBreakRules.Unicode, 10)]
    [InlineData("aaa mount/removal", "aaa mount/", LineBreakRules.Css, 4)]
    [InlineData("random 5-10 seconds", "random 5-1", LineBreakRules.Unicode, 7)]
    [InlineData("random 5-10 seconds", "random 5-1", LineBreakRules.Css, 9)]
    [InlineData("aaa x(y)", "aaa x(", LineBreakRules.Unicode, 4)]
    [InlineData("aaa x(y)", "aaa x(", LineBreakRules.Css, 4)]
    [InlineData("aaa wow!yes", "aaa wow!y", LineBreakRules.Unicode, 8)]
    [InlineData("aaa wow!yes", "aaa wow!y", LineBreakRules.Css, 4)]
    public void WrapsAtTheRulesOpportunities(string text, string fittingPrefix, LineBreakRules rules, int expected) =>
        Assert.Equal(expected, Wraps(text, fittingPrefix, rules)[0]);

    [Fact]
    public void TextElementsWrapWithTheirLineBreakRules()
    {
        int Rows(LineBreakRules rules)
        {
            var cx = new TestAppContext(0);
            var window = cx.OpenWindow((_, app) => app.New(() => new RenderFn(() =>
                Div().W(Px(60)).TextSize(Px(10)).OverflowWrap(OverflowWrap.Normal).LineBreakRules(rules).Child("back/forward"))));
            return window.Scene.MonochromeSprites.AsSpan().ToArray().Select(s => s.Bounds.Origin.Y.Value).Distinct().Count();
        }
        Assert.Equal(2, Rows(LineBreakRules.Unicode));
        Assert.Equal(1, Rows(LineBreakRules.Css));
    }

    /// <summary>The ICU stand-in passes the Unicode 17 conformance test (default rules, CJ as NS).</summary>
    [Fact]
    public void UnicodeRulesPassTheUnicodeLineBreakTest()
    {
        using var file = File.OpenRead(Path.Combine(AppContext.BaseDirectory, "Data", "Unicode", "LineBreakTest-17.0.0.txt.gz"));
        using var gzip = new System.IO.Compression.GZipStream(file, System.IO.Compression.CompressionMode.Decompress);
        using var reader = new StreamReader(gzip);
        var failures = new List<string>();
        int count = 0;
        while (reader.ReadLine() is { } line)
        {
            // "× 0023 ÷ 0020 × 0023 ÷"
            var text = new StringBuilder();
            var expected = new List<int>();
            foreach (string token in line.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                if (token == "÷")
                {
                    expected.Add(text.Length);
                }
                else if (token != "×")
                {
                    text.Append(char.ConvertFromUtf32(int.Parse(token, NumberStyles.HexNumber, CultureInfo.InvariantCulture)));
                }
            }
            string s = text.ToString();
            byte[] result = new byte[s.Length + 1];
            CssLineBreaks.UnicodeBreaks(s, result, cjAsIdeographic: false);
            List<int> actual = [.. Enumerable.Range(1, s.Length).Where(i => result[i] != CssLineBreaks.NoBreak)];
            count++;
            if (!actual.SequenceEqual(expected))
            {
                failures.Add($"{line}\n  ours {string.Join(',', actual)}");
            }
        }
        Assert.True(count > 19_000);
        Assert.True(failures.Count == 0, $"{failures.Count} of {count} failed:\n" + string.Join('\n', failures.Take(40)));
    }

    [Fact]
    public void PairsMatchChromium()
    {
        string[] lines = File.ReadAllLines(DataPath("line-breaks-pairs.txt"));
        int[] columns = Columns(lines[1]);
        var mismatches = new List<string>();
        int checkedPairs = 0;
        foreach (string line in lines.Skip(2))
        {
            string[] parts = line.Split('\t');
            int first = int.Parse(parts[0], NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            for (int j = 0; j < columns.Length; j++)
            {
                string text = char.ConvertFromUtf32(first) + char.ConvertFromUtf32(columns[j]);
                bool expected = parts[1][j] == '1';
                bool actual = CssBreaks(text).Contains(1);
                checkedPairs++;
                if (expected != actual)
                {
                    mismatches.Add($"{Describe(text)}: Chromium {(expected ? "breaks" : "doesn't break")}");
                }
            }
        }
        Assert.Equal(190 * 190, checkedPairs);
        Assert.True(mismatches.Count == 0, $"{mismatches.Count} mismatches:\n" + string.Join('\n', mismatches.Take(60)));
    }

    [Fact]
    public void PairsInContextMatchChromium()
    {
        string[] lines = File.ReadAllLines(DataPath("line-breaks-context.txt"));
        int[] columns = Columns(lines[1]);
        var mismatches = new List<string>();
        string context = "";
        int checkedPairs = 0;
        foreach (string line in lines.Skip(2))
        {
            if (line.StartsWith("context ", StringComparison.Ordinal))
            {
                context = char.ConvertFromUtf32(int.Parse(line["context ".Length..], NumberStyles.HexNumber, CultureInfo.InvariantCulture));
                continue;
            }
            string[] parts = line.Split('\t');
            string a = char.ConvertFromUtf32(int.Parse(parts[0], NumberStyles.HexNumber, CultureInfo.InvariantCulture));
            for (int j = 0; j < columns.Length; j++)
            {
                string b = char.ConvertFromUtf32(columns[j]);
                string text = context + a + b + context;
                if (IsKnownDifference(text))
                {
                    continue;
                }
                int bits = Convert.ToInt32(parts[1][j].ToString(), 16);
                List<int> actualBreaks = CssBreaks(text);
                int[] positions = [context.Length, context.Length + a.Length, context.Length + a.Length + b.Length];
                int actual = 0;
                for (int k = 0; k < 3; k++)
                {
                    actual |= actualBreaks.Contains(positions[k]) ? 1 << k : 0;
                }
                checkedPairs++;
                if (actual != bits)
                {
                    mismatches.Add($"{Describe(text)}: Chromium {bits:X} ours {actual:X}");
                }
            }
        }
        Assert.True(checkedPairs > 60_000);
        Assert.True(mismatches.Count == 0, $"{mismatches.Count} mismatches:\n" + string.Join('\n', mismatches.Take(80)));
    }

    [Theory]
    [InlineData("line-breaks-sentences.jsonl")]
    [InlineData("line-breaks-random.jsonl")]
    public void StringsMatchChromium(string file)
    {
        var mismatches = new List<string>();
        foreach (string line in File.ReadAllLines(DataPath(file)))
        {
            using JsonDocument doc = JsonDocument.Parse(line);
            string text = doc.RootElement[0].GetString()!;
            int[] expected = [.. doc.RootElement[1].EnumerateArray().Select(e => e.GetInt32())];
            List<int> actual = CssBreaks(text);
            if (!IsKnownDifference(text) && !actual.SequenceEqual(expected))
            {
                mismatches.Add($"{Describe(text)}\n  Chromium {string.Join(',', expected)}\n  ours     {string.Join(',', actual)}");
            }
        }
        Assert.True(mismatches.Count == 0, $"{mismatches.Count} mismatches:\n" + string.Join('\n', mismatches.Take(40)));
    }
}
