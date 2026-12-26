using Gpui.Imaging;

namespace Gpui.Svg.Tests;

/// <summary>
/// Fixtures/exact (filters, patterns, markers, …) rendered at their own size and compared pixel for pixel with
/// resvg 0.51 (gen_resvg.sh): their shapes are pixel-aligned, so the source graphic is exact and
/// any difference comes from filter kernels, pattern sampling and the like.
/// </summary>
public class ExactRenderTests
{
    private static string Dir => Path.Combine(AppContext.BaseDirectory, "Fixtures", "exact");

    public static TheoryData<string> Fixtures() =>
        [.. Directory.EnumerateFiles(Dir, "*.svg").Select(f => Path.GetFileNameWithoutExtension(f)!).Order()];

    internal static (int MaxDelta, double OffFraction, string Where) Diff(ImageFrame reference, byte[] bgra)
    {
        int max = 0, off = 0;
        string where = "";
        for (int i = 0; i < reference.Width * reference.Height; i++)
        {
            for (int c = 0; c < 4; c++)
            {
                // The reference decodes to premultiplied BGRA like the renderer's output.
                int d = Math.Abs(reference.Pixels[(i * 4) + c] - bgra[(i * 4) + c]);
                if (d > max)
                {
                    max = d;
                    where = $"({i % reference.Width}, {i / reference.Width}) channel {c}: {reference.Pixels[(i * 4) + c]} vs {bgra[(i * 4) + c]}";
                }
                off += d > 1 ? 1 : 0;
            }
        }
        return (max, off / (4.0 * reference.Width * reference.Height), where);
    }

    [Theory]
    [MemberData(nameof(Fixtures))]
    public void MatchesResvgPixelForPixel(string name)
    {
        ImageFrame reference = ImageDecoder.Decode(File.ReadAllBytes(Path.Combine(Dir, name + ".ref.png"))).Frames[0];
        SvgDocument document = SvgDocument.Parse(File.ReadAllBytes(Path.Combine(Dir, name + ".svg")), TestFonts.Options);
        byte[] bgra = document.RenderBgra(reference.Width, reference.Height);
        if (Environment.GetEnvironmentVariable("GPUI_SVG_DUMP") is { } dump)
        {
            File.WriteAllBytes(Path.Combine(dump, $"{name}.{reference.Width}x{reference.Height}.bgra"), bgra);
        }
        (int max, double off, string where) = Diff(reference, bgra);
        // The kernels are bit-exact; f_transform's group opacity and the markers' layers composite
        // with a different rounding (float here, tiny-skia's 8-bit pipeline there).
        int tolerance = name == "f_transform" || name.StartsWith("m_", StringComparison.Ordinal) ? 1 : 0;
        Assert.True(max <= tolerance, $"{name}: max |Δ| {max} at {where}, {off:P3} of channels off by > 1");
    }
}
