using HarfBuzz;

namespace Gpui.Svg.Tests;

/// <summary>
/// The fonts gen_resvg.sh gives resvg (IBM Plex Sans, Lilex), matched the way fontdb matches them:
/// family by name, then the nearest weight and the requested style; generic families map as there.
/// </summary>
public sealed class TestFonts : ISvgFontResolver
{
    public static TestFonts Instance { get; } = new();

    public static SvgOptions Options { get; } = new() { FontResolver = Instance, FontFamily = "IBM Plex Sans" };

    private readonly List<(byte[] Data, FontFace Face)> _faces = [];

    private TestFonts()
    {
        foreach (string path in Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "Fonts"), "*.ttf").Order(StringComparer.Ordinal))
        {
            byte[] data = File.ReadAllBytes(path);
            _faces.Add((data, FontFace.Load(data)));
        }
    }

    public SvgFontKey? SelectFont(SvgFont font)
    {
        foreach (SvgFontFamily family in font.Families)
        {
            string name = family.Name ?? (family.Generic == SvgGenericFamily.Monospace ? "Lilex" : "IBM Plex Sans");
            int best = -1;
            int bestScore = int.MaxValue;
            for (int i = 0; i < _faces.Count; i++)
            {
                FontFace face = _faces[i].Face;
                if (!string.Equals(face.FamilyName, name, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                bool italic = face.Style != FontStyle.Normal;
                int score = (italic == (font.Style != SvgFontStyle.Normal) ? 0 : 10_000) + Math.Abs(face.Weight.Value - font.Weight);
                if (score < bestScore)
                {
                    (best, bestScore) = (i, score);
                }
            }
            if (best >= 0)
            {
                return new SvgFontKey((ulong)best);
            }
        }
        return null;
    }

    public SvgFontKey? SelectFallback(int codepoint, SvgFont font, IReadOnlyList<SvgFontKey> used)
    {
        int best = -1;
        int bestScore = int.MaxValue;
        for (int i = 0; i < _faces.Count; i++)
        {
            FontFace face = _faces[i].Face;
            if (used.Contains(new SvgFontKey((ulong)i)) || !face.HasGlyph(codepoint))
            {
                continue;
            }
            int score = ((face.Style != FontStyle.Normal) == (font.Style != SvgFontStyle.Normal) ? 0 : 10_000) + Math.Abs(face.Weight.Value - font.Weight);
            if (score < bestScore)
            {
                (best, bestScore) = (i, score);
            }
        }
        return best >= 0 ? new SvgFontKey((ulong)best) : null;
    }

    public SvgFontData? Load(SvgFontKey key) => new SvgFontData(_faces[(int)key.Value].Data, 0);
}
