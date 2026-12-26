using Gpui.Imaging;

namespace Gpui.Svg.Tests;

/// <summary>Renders the fixtures and compares them with resvg's output (Fixtures/generate.py).</summary>
public class RenderTests
{
    private static string Dir => Path.Combine(AppContext.BaseDirectory, "Fixtures");

    public static TheoryData<string> Fixtures() =>
        [.. Directory.EnumerateFiles(Dir, "*.svg").Select(f => Path.GetFileNameWithoutExtension(f)!).Order()];

    private static (ImageFrame Reference, SvgDocument Document) Load(string name)
    {
        ImageFrame reference = ImageDecoder.Decode(File.ReadAllBytes(Path.Combine(Dir, name + ".ref.png"))).Frames[0];
        SvgDocument document = SvgDocument.Parse(File.ReadAllBytes(Path.Combine(Dir, name + ".svg")), TestFonts.Options);
        return (reference, document);
    }

    internal static (double Mean, double BadFraction) Compare(ReadOnlySpan<byte> expected, ReadOnlySpan<byte> actual, int stride, int offset)
    {
        long sum = 0;
        int bad = 0, n = 0;
        for (int i = offset; i < expected.Length; i += stride)
        {
            int d = Math.Abs(expected[i] - actual[i]);
            sum += d;
            bad += d > 64 ? 1 : 0;
            n++;
        }
        return ((double)sum / n, (double)bad / n);
    }

    [Theory]
    [MemberData(nameof(Fixtures))]
    public void AlphaMaskMatchesResvg(string name)
    {
        (ImageFrame reference, SvgDocument document) = Load(name);
        byte[] mask = document.RenderAlphaMask(reference.Width, reference.Height);
        byte[] expected = new byte[reference.Width * reference.Height];
        for (int i = 0; i < expected.Length; i++)
        {
            expected[i] = reference.Pixels[(i * 4) + 3];
        }
        if (Environment.GetEnvironmentVariable("GPUI_SVG_DUMP") is { } dump)
        {
            File.WriteAllBytes(Path.Combine(dump, $"{name}.{reference.Width}x{reference.Height}.alpha"), mask);
        }
        (double mean, double badFraction) = Compare(expected, mask, 1, 0);
        Assert.True(mean < 0.75 && badFraction < 0.0025, $"{name}: mean |Δα| {mean:F3}, {badFraction:P2} pixels off by > 64");
    }

    [Theory]
    [MemberData(nameof(Fixtures))]
    public void ColorRenderMatchesResvg(string name)
    {
        (ImageFrame reference, SvgDocument document) = Load(name);
        byte[] bgra = document.RenderBgra(reference.Width, reference.Height);
        for (int channel = 0; channel < 4; channel++)
        {
            (double mean, double badFraction) = Compare(reference.Pixels, bgra, 4, channel);
            Assert.True(mean < 0.75 && badFraction < 0.0025, $"{name} channel {channel}: mean {mean:F3}, {badFraction:P2} pixels off by > 64");
        }
    }

    [Fact]
    public void IntrinsicSizeComesFromWidthHeightOrViewBox()
    {
        Assert.Equal((24f, 24f), Size("<svg xmlns='http://www.w3.org/2000/svg' viewBox='0 0 24 24'/>"));
        Assert.Equal((48f, 24f), Size("<svg xmlns='http://www.w3.org/2000/svg' width='48' viewBox='0 0 24 12'/>"));
        Assert.Equal((10f, 20f), Size("<svg xmlns='http://www.w3.org/2000/svg' width='10' height='20'/>"));
        Assert.Equal((100f, 100f), Size("<svg xmlns='http://www.w3.org/2000/svg'/>"));
        Assert.Equal((96f, 48f), Size("<svg xmlns='http://www.w3.org/2000/svg' width='1in' height='0.5in'/>"));

        static (float, float) Size(string svg)
        {
            SvgDocument d = SvgDocument.Parse(svg);
            return (d.Width, d.Height);
        }
    }

    [Fact]
    public void SizeForWidthKeepsAspectRatio()
    {
        SvgDocument d = SvgDocument.Parse("<svg xmlns='http://www.w3.org/2000/svg' width='20' height='10'/>");
        Assert.Equal((64, 32), d.SizeForWidth(64));
    }

    [Fact]
    public void FullyCoveredSquareIsOpaqueAndOutsideIsClear()
    {
        SvgDocument d = SvgDocument.Parse("<svg xmlns='http://www.w3.org/2000/svg' viewBox='0 0 8 8'><rect x='2' y='2' width='4' height='4'/></svg>");
        byte[] mask = d.RenderAlphaMask(8, 8);
        for (int y = 0; y < 8; y++)
        {
            for (int x = 0; x < 8; x++)
            {
                bool inside = x is >= 2 and < 6 && y is >= 2 and < 6;
                Assert.Equal(inside ? 255 : 0, mask[(y * 8) + x]);
            }
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData("not xml")]
    [InlineData("<html/>")]
    [InlineData("<svg xmlns='http://www.w3.org/2000/svg'><g>")]
    [InlineData("<svg xmlns='http://www.w3.org/2000/svg' width='0' height='10'/>")]
    public void MalformedDocumentsThrowSvgFormatException(string text) =>
        Assert.Throws<SvgFormatException>(() => SvgDocument.Parse(text));

    [Fact]
    public void MalformedContentRendersWhatItCan()
    {
        // Bad path data stops at the error; unknown elements and broken references are ignored.
        SvgDocument d = SvgDocument.Parse("""
            <svg xmlns='http://www.w3.org/2000/svg' viewBox='0 0 10 10'>
              <path d='M0 0 H5 V5 H0 Z M 1 x 2'/><unknown><rect width='10' height='10'/></unknown>
              <use href='#nothing'/><rect fill='url(#none)' width='10' height='10'/>
              <rect width='1e40' height='nan'/><circle r='-3'/><path d='M0 0 A 0 0 0 0 0 5 5'/>
            </svg>
            """);
        byte[] mask = d.RenderAlphaMask(10, 10);
        Assert.Equal(255, mask[(2 * 10) + 2]);
    }

    [Fact]
    public void UseCyclesTerminate()
    {
        SvgDocument d = SvgDocument.Parse("""
            <svg xmlns='http://www.w3.org/2000/svg' viewBox='0 0 10 10'>
              <g id='a'><use href='#b'/><rect width='2' height='2'/></g>
              <g id='b'><use href='#a'/></g>
            </svg>
            """);
        _ = d.RenderAlphaMask(10, 10);
    }

    [Fact]
    public void RandomMutationsNeverCrash()
    {
        string[] sources = [.. Directory.EnumerateFiles(Dir, "*.svg").Select(File.ReadAllText)];
        var random = new Random(99);
        const string alphabet = "<>/=\"' -.0123456789MmLlCcAaZz#()%,eE";
        for (int i = 0; i < 400; i++)
        {
            char[] text = sources[random.Next(sources.Length)].ToCharArray();
            for (int k = 0; k < 1 + random.Next(6); k++)
            {
                text[random.Next(text.Length)] = alphabet[random.Next(alphabet.Length)];
            }
            try
            {
                SvgDocument d = SvgDocument.Parse(new string(text));
                _ = d.RenderAlphaMask(32, 32);
            }
            catch (SvgFormatException)
            {
            }
        }
    }
}
