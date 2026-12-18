using System.Globalization;
using System.Text;
using Gpui.Text.OpenType.Shaping;

namespace Gpui.Text.OpenType.Tests;

/// <summary>
/// Compares the shaper with HarfBuzz output recorded in <c>HarfBuzzReference.txt</c> for the
/// bundled fonts (Latin, Cyrillic, Greek, Vietnamese, combining marks, ligatures, emoji sequences).
/// </summary>
public sealed class HarfBuzzReferenceTests
{
    public static TheoryData<string, string, string> Cases()
    {
        var data = new TheoryData<string, string, string>();
        foreach (var line in File.ReadLines(Path.Combine(AppContext.BaseDirectory, "HarfBuzzReference.txt")))
        {
            if (line.StartsWith('#') || line.Length == 0)
            {
                continue;
            }
            var parts = line.Split(" | ");
            data.Add(parts[0], parts[1], parts[2]);
        }
        return data;
    }

    private static string Unescape(string text)
    {
        var sb = new StringBuilder();
        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] == '\\' && i + 1 < text.Length && text[i + 1] is 'u' or 'U')
            {
                int digits = text[i + 1] == 'u' ? 4 : 8;
                int cp = int.Parse(text.AsSpan(i + 2, digits), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                sb.Append(char.ConvertFromUtf32(cp));
                i += 1 + digits;
            }
            else
            {
                sb.Append(text[i]);
            }
        }
        return sb.ToString();
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void MatchesHarfBuzz(string font, string escapedText, string expected)
    {
        var face = TestFonts.Load(font);
        var glyphs = TextShaper.Shared.Shape(Unescape(escapedText), face, face.UnitsPerEm);
        var actual = string.Join(' ', glyphs.ToArray().Select(g => string.Create(CultureInfo.InvariantCulture,
            $"{g.Glyph.Value}@{g.Cluster}:{MathF.Round(g.XAdvance)},{MathF.Round(g.XOffset)},{MathF.Round(g.YOffset)}")));
        Assert.Equal(expected, actual);
    }
}
