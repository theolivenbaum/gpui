using Gpui.Imaging;
using Gpui.Renderer.Software;
using Gpui.Svg;
using Gpui.Text;

namespace Gpui.Tests;

/// <summary>
/// Port-only CSS features compared with Chromium: each case renders the same boxes as <c>Chromium/&lt;name&gt;.html</c>
/// with GPUI's software renderer and compares the pixels with Chromium's screenshot <c>Chromium/&lt;name&gt;.png</c>
/// (regenerate with <c>node tests/Gpui.Tests/Chromium/capture.mjs</c>). A case fails when more than its share of
/// pixels differ by more than its channel tolerance. Set <c>GPUI_CHROMIUM_OUTPUT=dir</c> to write GPUI's renders there.
/// </summary>
public sealed class ChromiumParityTests(ITestOutputHelper output)
{
    internal static RenderImage Svg(string svg) => ImageLoading.RenderSvg(SvgDocument.Parse(svg), ImageLoading.SvgImageScale);

    private static readonly string Checker =
        "<svg xmlns='http://www.w3.org/2000/svg' width='20' height='20'><rect width='10' height='10' fill='#e33'/><rect x='10' y='10' width='10' height='10' fill='#36c'/><rect x='10' width='10' height='10' fill='#fc3'/></svg>";

    private static readonly string Dot = "<svg xmlns='http://www.w3.org/2000/svg' width='16' height='12'><circle cx='8' cy='6' r='5' fill='#2a8'/></svg>";

    private static Div Box(float x, float y, float w, float h) => Div().Absolute().Left(Px(x)).Top(Px(y)).W(Px(w)).H(Px(h));

    private static IIntoElement BackgroundImages()
    {
        RenderImage checker = Svg(Checker), dot = Svg(Dot);
        BackgroundLayer checkerLayer = BackgroundLayer.FromImage(checker);
        return Div().Size(Px(430)).Bg(Rgb(0xffffff)).Children(
            Box(10, 10, 120, 80).BorderW(Px(6)).BorderColor(Rgba(0x00000040)).Rounded(Px(18)).Bg(Rgb(0xeeeeee)).BackgroundLayers(checkerLayer),
            Box(150, 10, 120, 80).Bg(Rgb(0xeeeeee)).BackgroundLayers(checkerLayer with
            {
                Size = BackgroundSize.Of(Px(24), Px(18)),
                RepeatX = BackgroundRepeatStyle.Space,
                RepeatY = BackgroundRepeatStyle.Round,
            }),
            Box(290, 10, 130, 80).P(Px(10)).BorderW(Px(4)).BorderColor(Rgb(0x888888)).Bg(Rgb(0xdddddd)).BackgroundLayers(BackgroundLayer.FromImage(dot) with
            {
                Size = BackgroundSize.Contain,
                RepeatX = BackgroundRepeatStyle.NoRepeat,
                RepeatY = BackgroundRepeatStyle.NoRepeat,
                PositionX = DefiniteLength.Calc(1, Px(-8)),
                PositionY = DefiniteLength.Fraction(0.5f),
                Origin = BackgroundBox.ContentBox,
                Clip = BackgroundBox.PaddingBox,
            }),
            Box(10, 105, 120, 85).RoundedTl(Px(40)).RoundedBr(Px(40)).RoundedTr(Px(8)).RoundedBl(Px(8)).Bg(Rgb(0xeeeeee)).BackgroundLayers(checkerLayer with
            {
                Size = BackgroundSize.Cover,
                PositionX = DefiniteLength.Fraction(0.5f),
                PositionY = DefiniteLength.Fraction(0.5f),
                RepeatX = BackgroundRepeatStyle.NoRepeat,
                RepeatY = BackgroundRepeatStyle.NoRepeat,
            }),
            Box(150, 105, 120, 85).Bg(Rgb(0xffffff)).BackgroundLayers(
                BackgroundLayer.FromFill(Background.LinearGradient(90, [new LinearColorStop(Rgba(0xffffff00), 0), new LinearColorStop(Rgba(0xffffffff), 1)])),
                BackgroundLayer.FromImage(dot) with { RepeatY = BackgroundRepeatStyle.NoRepeat, PositionY = DefiniteLength.Fraction(0.5f) }),
            Box(290, 105, 130, 85).Bg(Rgb(0xeeeeee)).BackgroundLayers(checkerLayer with
            {
                Size = BackgroundSize.Of(Px(30), Length.Auto),
                RepeatX = BackgroundRepeatStyle.Round,
                PositionX = Px(5),
                PositionY = Px(7),
            }));
    }

    internal const string Chalk =
        "<svg xmlns='http://www.w3.org/2000/svg' width='180' height='180'><filter id='n'><feTurbulence type='fractalNoise' baseFrequency='0.85' numOctaves='2' stitchTiles='stitch'/><feColorMatrix values='0 0 0 0 0.16 0 0 0 0 0.3 0 0 0 0 0.62 0.5 0 0 0 -0.22'/></filter><rect width='100%' height='100%' filter='url(#n)' opacity='0.22'/></svg>";

    internal const string Frost =
        "<svg xmlns='http://www.w3.org/2000/svg' width='180' height='180'><filter id='f'><feTurbulence type='fractalNoise' baseFrequency='0.9' numOctaves='2' stitchTiles='stitch'/><feColorMatrix values='0 0 0 0 1 0 0 0 0 1 0 0 0 0 1 0 0 0 0.6 0'/></filter><rect width='100%' height='100%' filter='url(#f)'/></svg>";

    private static IIntoElement NoiseTextures() => Div().Size(Px(400)).Bg(Rgb(0xffffff)).Children(
        Box(0, 0, 200, 200).Bg(Rgb(0xe8eef8)).BackgroundImage(Svg(Chalk)),
        Box(200, 0, 200, 200).Bg(Rgb(0x333344)).BackgroundLayers(BackgroundLayer.FromImage(Svg(Frost)) with { Size = BackgroundSize.Of(Px(180), Px(180)) }));

    internal const string GraustufeEdge =
        "<svg xmlns='http://www.w3.org/2000/svg' width='12' height='12' shape-rendering='crispEdges'><path fill='#161513' d='M0 0h1v1h-1zM1 0h1v1h-1zM2 0h1v1h-1zM3 0h1v1h-1zM4 0h1v1h-1zM5 0h1v1h-1zM6 0h1v1h-1zM7 0h1v1h-1zM8 0h1v1h-1zM0 1h1v1h-1zM8 1h1v1h-1zM0 2h1v1h-1zM8 2h1v1h-1zM0 3h1v1h-1zM8 3h1v1h-1zM0 4h1v1h-1zM8 4h1v1h-1zM0 5h1v1h-1zM8 5h1v1h-1zM0 6h1v1h-1zM8 6h1v1h-1zM0 7h1v1h-1zM8 7h1v1h-1zM0 8h1v1h-1zM1 8h1v1h-1zM2 8h1v1h-1zM3 8h1v1h-1zM4 8h1v1h-1zM5 8h1v1h-1zM6 8h1v1h-1zM7 8h1v1h-1zM8 8h1v1h-1z'/><path fill='#161513' d='M9 3h1v1h-1zM10 4h1v1h-1zM9 5h1v1h-1zM10 6h1v1h-1zM9 7h1v1h-1zM10 8h1v1h-1zM3 9h1v1h-1zM5 9h1v1h-1zM7 9h1v1h-1zM9 9h1v1h-1zM4 10h1v1h-1zM6 10h1v1h-1zM8 10h1v1h-1zM10 10h1v1h-1z'/></svg>";

    internal const string NinePart =
        "<svg xmlns='http://www.w3.org/2000/svg' width='30' height='30'><rect width='30' height='30' fill='#fc3'/><rect width='10' height='10' fill='#e33'/><rect x='20' width='10' height='10' fill='#36c'/><rect y='20' width='10' height='10' fill='#2a8'/><rect x='20' y='20' width='10' height='10' fill='#a3c'/><rect x='13' width='4' height='10' fill='#333'/><rect y='13' width='10' height='4' fill='#333'/><rect x='20' y='13' width='10' height='4' fill='#333'/><rect x='13' y='20' width='4' height='10' fill='#333'/><circle cx='15' cy='15' r='4' fill='#fff'/></svg>";

    private static Edges<BorderImageLength> AllSides(BorderImageLength length) => new(length, length, length, length);

    private static IIntoElement BorderImages()
    {
        RenderImage edge = Svg(GraustufeEdge), nine = Svg(NinePart);
        BorderImage nineImage = BorderImage.FromImage(nine, 10) with { Fill = true };
        return Div().Size(Px(420)).Bg(Rgb(0xffffff)).Children(
            Box(10, 10, 120, 60).Bg(Rgb(0xf4f2ec)).BorderW(Px(1)).BorderColor(Rgb(0x000000)).BorderImage(BorderImage.FromImage(edge, 4, BorderImageRepeat.Repeat) with
            {
                Width = AllSides(Px(4)),
                Outset = new(Px(0), Px(3), Px(3), Px(0)),
            }),
            Box(150, 10, 110, 70).BorderW(Px(10)).BorderColor(Rgb(0x000000)).BorderImage(nineImage),
            Box(280, 10, 125, 70).BorderW(Px(10)).BorderColor(Rgb(0x000000)).BorderImage(nineImage with { RepeatX = BorderImageRepeat.Round, RepeatY = BorderImageRepeat.Round }),
            Box(10, 100, 125, 83).BorderW(Px(10)).BorderColor(Rgb(0x000000)).BorderImage(nineImage with
            {
                Width = AllSides(Px(10)),
                RepeatX = BorderImageRepeat.Space,
                RepeatY = BorderImageRepeat.Space,
            }),
            Box(155, 100, 115, 85).BorderW(Px(6)).BorderColor(Rgb(0x000000)).BorderImage(nineImage with
            {
                Fill = false,
                Width = AllSides(BorderImageLength.Number(2)),
                Outset = AllSides(Px(4)),
                RepeatX = BorderImageRepeat.Repeat,
                RepeatY = BorderImageRepeat.Repeat,
            }),
            Box(290, 100, 115, 85).BorderW(Px(8)).BorderColor(Rgb(0x000000)).Bg(Rgb(0xddeeff)).BorderImage(nineImage with
            {
                Fill = false,
                Slice = new(0.33334f, 0.33334f, 0.33334f, 0.33334f),
                SliceInFractions = true,
                Width = AllSides(BorderImageLength.Auto),
                RepeatX = BorderImageRepeat.Round,
                RepeatY = BorderImageRepeat.Stretch,
            }));
    }

    private static readonly Background Rainbow = Background.LinearGradient(90,
        [new LinearColorStop(Rgb(0xee3333), 0), new LinearColorStop(Rgb(0xffcc33), 0.5f), new LinearColorStop(Rgb(0x3366cc), 1)]);

    private static IIntoElement Filters()
    {
        FilterFunction[][] cells =
        [
            [FilterFunction.Blur(Px(4))], [FilterFunction.Grayscale(1)], [FilterFunction.Sepia(0.8f)], [FilterFunction.Saturate(3)],
            [FilterFunction.HueRotate(90)], [FilterFunction.Invert(0.75f)], [FilterFunction.Brightness(1.6f)], [FilterFunction.Contrast(0.4f)],
            [FilterFunction.Opacity(0.5f)], [FilterFunction.DropShadow(new Point<Pixels>(4, 5), Px(3), Rgba(0x00002899))],
            [FilterFunction.Grayscale(0.5f), FilterFunction.Blur(Px(2)), FilterFunction.Brightness(1.2f)],
            [FilterFunction.DropShadow(default, Px(0), Rgb(0x000000)), FilterFunction.Blur(Px(1))],
        ];
        return Div().Size(Px(410)).Bg(Rgb(0xffffff)).Children(cells.Select((functions, i) => (IIntoElement)Box(10 + ((i % 4) * 100), 10 + ((i / 4) * 90), 70, 60)
            .Rounded(Px(12)).BorderW(Px(3)).BorderColor(Rgb(0x11aa55)).Bg(Rainbow).Filter(ElementFilter.Of(functions))
            .Child(Box(14, 12, 36, 26).Rounded(Px(13)).Bg(Rgba(0x7828c8b3)))));
    }

    private static IIntoElement BackdropFilters()
    {
        Background stripes = Background.RepeatingLinearGradient(90,
            [new LinearColorStop(Rgb(0xee3333), 0), new LinearColorStop(Rgb(0xee3333), 10), new LinearColorStop(Rgb(0xffcc33), 10), new LinearColorStop(Rgb(0xffcc33), 20),
                new LinearColorStop(Rgb(0x3366cc), 20), new LinearColorStop(Rgb(0x3366cc), 30)], GradientStopUnits.Pixels);
        ElementFilter[] filters =
        [
            ElementFilter.Of(FilterFunction.Blur(Px(6))), ElementFilter.Of(FilterFunction.Grayscale(1)),
            ElementFilter.Of(FilterFunction.Blur(Px(4)), FilterFunction.Saturate(1.9f), FilterFunction.Brightness(1.04f)), ElementFilter.Of(FilterFunction.Invert(1)),
        ];
        return Div().Size(Px(420)).Bg(Rgb(0xffffff))
            .Child(Box(0, 0, 420, 130).Bg(stripes))
            .Child(Box(0, 55, 420, 20).Bg(Rgb(0x111111)))
            .Children(filters.Select((filter, i) => (IIntoElement)Box(20 + (i * 100), 25, 80, 80).Rounded(Px(16)).BorderW(Px(1)).BorderColor(Rgba(0xffffff99))
                .Bg(Rgba(0xffffff26)).BackdropFilter(filter)));
    }

    private static LinearColorStop Stop(uint rgb, float position = float.NaN) => new(Rgb(rgb), position);

    private static IIntoElement ConicGradients() => Div().Size(Px(430)).Bg(Rgb(0xffffff)).Children(
        Box(10, 10, 120, 80).Bg(Background.ConicGradient(0, [Stop(0xee3333), Stop(0xffcc33), Stop(0x22aa88), Stop(0x3366cc), Stop(0xaa33cc), Stop(0xee3333)])),
        Box(150, 10, 120, 80).Bg(Background.ConicGradient(45, [Stop(0x3366cc), Stop(0xffcc33, 0.4f), Stop(0xee3333)], 0.3f, 0.7f)),
        Box(290, 10, 80, 80).RoundedFull().Bg(Background.ConicGradient(0,
            [Stop(0xee3333, 0), Stop(0xee3333, 0.3f), Stop(0xffcc33, 0.3f), Stop(0xffcc33, 0.55f), Stop(0x22aa88, 0.55f), Stop(0x22aa88, 0.8f), Stop(0x3366cc, 0.8f)])),
        Box(10, 105, 120, 85).Bg(Background.ConicGradient(-90, [Stop(0x222222, 0.25f), Stop(0xdddddd, 0.25f), Stop(0xdddddd, 0.5f), Stop(0x3366cc, 0.5f)])),
        Box(150, 105, 120, 85).Bg(Background.RepeatingConicGradient(0, [Stop(0x333333, 0), Stop(0x333333, 0.25f), Stop(0xeeeeee, 0.25f), Stop(0xeeeeee, 0.5f)])
            .WithTile(new GradientTile(Px(20), Px(20)))),
        Box(290, 105, 130, 85).Bg(Background.RepeatingConicGradient(10, [Stop(0xee3333, 0), Stop(0xffcc33, 15 / 360f), Stop(0xee3333, 30 / 360f)], 0.6f, 0.4f)));

    internal const string Star = "<svg xmlns='http://www.w3.org/2000/svg' width='20' height='20'><path d='M10 1 L12.6 7.2 L19.5 7.6 L14.2 12 L15.9 18.7 L10 15 L4.1 18.7 L5.8 12 L0.5 7.6 L7.4 7.2 Z' fill='#000'/></svg>";

    private static IIntoElement Masks()
    {
        Background stripes = Background.RepeatingLinearGradient(90,
            [Stop(0xee3333, 0), Stop(0xee3333, 10), Stop(0x3366cc, 10), Stop(0x3366cc, 20)], GradientStopUnits.Pixels);
        LinearColorStop Alpha(float a, float p) => new(Rgba(0x00000000u | (uint)MathF.Round(a * 255)), p);
        float r = MathF.Sqrt((60 * 60) + (40 * 40));
        RenderImage star = Svg(Star);
        return Div().Size(Px(430)).Bg(Rgb(0xffffff)).Children(
            Box(10, 10, 120, 80).Bg(stripes).MaskImage(Background.LinearGradient(90, [Alpha(1, 0.6f), Alpha(0, 1)])),
            Box(150, 10, 120, 80).Bg(stripes).MaskImage(Background.RadialGradient(RadialGradientShape.Circle, RadialGradientExtent.FarthestCorner,
                [Alpha(1, 20 / r), Alpha(0.3f, 35 / r), Alpha(0, 45 / r)])),
            Box(290, 10, 130, 80).Bg(stripes).MaskLayers(BackgroundLayer.MaskFromImage(star) with { Size = BackgroundSize.Of(Px(26), Px(26)), PositionX = Px(5), PositionY = Px(3) }),
            Box(10, 110, 120, 80).Bg(stripes).Filter(ElementFilter.Of(FilterFunction.Blur(Px(2)))).MaskImage(Background.LinearGradient(180, [Alpha(0, 0), Alpha(1, 0.5f)])),
            Box(150, 110, 120, 80).Rounded(Px(16)).Bg(Rgb(0x22aa88)).MaskImage(Background.LinearGradient(45, [Alpha(1, 0.4f), Alpha(0.25f, 1)]))
                .Child(Box(20, 20, 60, 40).Bg(Rgb(0xffcc33))),
            Box(290, 110, 130, 80).Bg(stripes).MaskLayers(BackgroundLayer.MaskFromImage(star) with
            {
                Size = BackgroundSize.Of(Px(40), Px(40)),
                RepeatX = BackgroundRepeatStyle.NoRepeat,
                RepeatY = BackgroundRepeatStyle.NoRepeat,
                PositionX = DefiniteLength.Fraction(0.5f),
                PositionY = DefiniteLength.Fraction(0.5f),
            }));
    }

    public static TheoryData<string> Cases => [.. s_cases.Keys];

    private static readonly Dictionary<string, (Func<IIntoElement> Build, int Tolerance, double MaxShare)> s_cases = new()
    {
        ["bg-images"] = (BackgroundImages, 24, 0.01),
        // `space` with sub-pixel gaps (the bottom left box) places its tiles differently from Chromium: ~3% of the page.
        ["border-image"] = (BorderImages, 24, 0.045),
        ["filters"] = (Filters, 24, 0.01),
        ["conic-gradients"] = (ConicGradients, 24, 0.01),
        ["masks"] = (Masks, 24, 0.01),
        ["backdrop-filters"] = (BackdropFilters, 24, 0.01),
    };

    [Theory]
    [MemberData(nameof(Cases))]
    public void MatchesChromium(string name)
    {
        (Func<IIntoElement> build, int tolerance, double maxShare) = s_cases[name];
        string dir = Path.Combine(AppContext.BaseDirectory, "Chromium");
        string html = File.ReadAllText(Path.Combine(dir, name + ".html"));
        System.Text.RegularExpressions.Match m = System.Text.RegularExpressions.Regex.Match(html, @"size:\s*(\d+)x(\d+)(?:\s+scale:\s*([\d.]+))?");
        int width = int.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
        int height = int.Parse(m.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture);
        float scale = m.Groups[3].Success ? float.Parse(m.Groups[3].Value, System.Globalization.CultureInfo.InvariantCulture) : 1;
        ImageFrame expected = PngDecoder.Decode(File.ReadAllBytes(Path.Combine(dir, name + ".png")), ImageDecodeLimits.Default);

        var snapshots = new SnapshotRenderer(new OpenTypeTextSystem());
        Framebuffer actual = snapshots.Render((_, _) => build(), new Size<Pixels>(width, height), new SnapshotOptions(scale));
        if (Environment.GetEnvironmentVariable("GPUI_CHROMIUM_OUTPUT") is { Length: > 0 } outDir)
        {
            Directory.CreateDirectory(outDir);
            actual.SavePng(Path.Combine(outDir, name + ".gpui.png"));
        }
        Assert.Equal(expected.Width, actual.Width);
        Assert.Equal(expected.Height, actual.Height);
        (double share, double mean, int worst) = Compare(expected, actual, tolerance);
        output.WriteLine($"{name}: {share:P3} of pixels beyond ±{tolerance}, mean channel difference {mean:F3}, worst {worst}");
        Assert.True(share <= maxShare, $"{name}: {share:P3} of pixels differ by more than {tolerance} (allowed {maxShare:P3}); mean {mean:F3}, worst {worst}");
    }

    /// <summary>
    /// SVG <c>feTurbulence</c> noise isn't the same pixel for pixel as Chromium's (Skia samples the lattice differently),
    /// so noise textures compare by their statistics: per channel and texture, the mean within one level and the
    /// standard deviation within 5%.
    /// </summary>
    [Fact]
    public void NoiseTexturesMatchChromiumStatistically()
    {
        string dir = Path.Combine(AppContext.BaseDirectory, "Chromium");
        ImageFrame expected = PngDecoder.Decode(File.ReadAllBytes(Path.Combine(dir, "bg-noise.png")), ImageDecodeLimits.Default);
        Framebuffer actual = new SnapshotRenderer(new OpenTypeTextSystem()).Render((_, _) => NoiseTextures(), new Size<Pixels>(400, 200));
        foreach (int x0 in (int[])[0, 200])
        {
            for (int channel = 0; channel < 3; channel++)
            {
                (double em, double es) = Statistics(x0, channel, (x, y, c) => expected.Pixels[(((y * expected.Width) + x) * 4) + c]);
                (double am, double @as) = Statistics(x0, channel, (x, y, c) => (int)((actual.GetPixel(x, y) >> (8 * c)) & 0xff));
                output.WriteLine($"texture at {x0}, channel {channel}: mean {em:F2} / {am:F2}, deviation {es:F2} / {@as:F2}");
                Assert.True(Math.Abs(em - am) <= 1, $"mean {em} vs {am}");
                Assert.True(Math.Abs(es - @as) <= (es * 0.05) + 0.1, $"deviation {es} vs {@as}");
            }
        }
    }

    private static (double Mean, double Deviation) Statistics(int x0, int channel, Func<int, int, int, int> pixel)
    {
        double sum = 0, squares = 0;
        int n = 0;
        for (int y = 0; y < 180; y++)
        {
            for (int x = x0; x < x0 + 180; x++)
            {
                int v = pixel(x, y, channel);
                sum += v;
                squares += v * v;
                n++;
            }
        }
        double mean = sum / n;
        return (mean, Math.Sqrt(Math.Max(0, (squares / n) - (mean * mean))));
    }

    /// <summary>The share of pixels with a channel beyond <paramref name="tolerance"/>, the mean channel difference and the largest.</summary>
    internal static (double Share, double Mean, int Worst) Compare(ImageFrame expected, Framebuffer actual, int tolerance)
    {
        long beyond = 0, total = 0, sum = 0;
        int worst = 0;
        byte[] e = expected.Pixels;
        for (int y = 0; y < actual.Height; y++)
        {
            for (int x = 0; x < actual.Width; x++)
            {
                uint a = actual.GetPixel(x, y);
                int i = ((y * expected.Width) + x) * 4;
                int db = Math.Abs(e[i] - (int)(a & 0xff)), dg = Math.Abs(e[i + 1] - (int)((a >> 8) & 0xff)), dr = Math.Abs(e[i + 2] - (int)((a >> 16) & 0xff));
                int d = Math.Max(db, Math.Max(dg, dr));
                worst = Math.Max(worst, d);
                sum += db + dg + dr;
                total++;
                if (d > tolerance)
                {
                    beyond++;
                }
            }
        }
        return ((double)beyond / total, (double)sum / (total * 3), worst);
    }
}
