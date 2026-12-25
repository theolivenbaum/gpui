using Gpui.Renderer.Software;
using Gpui.Text;
using HarfBuzz.Collection;

namespace Gpui.Tests;

/// <summary>
/// Soft hyphens (U+00AD) are break opportunities (UAX #14 BA) and invisible, as in Rust GPUI. Port-only
/// <see cref="SoftHyphens.ShownAtBreaks"/> shows a hyphen where a row breaks at one, as CSS <c>hyphens: manual</c>.
/// </summary>
public sealed class SoftHyphenTests
{
    private const string Text = "aaaa\u00adbbbb";

    private static OpenTypeTextSystem Plex()
    {
        var fonts = new FontCollection();
        fonts.AddFile(Path.Combine(AppContext.BaseDirectory, "Fonts", "IBMPlexSans-Regular.ttf"));
        return new OpenTypeTextSystem(fonts);
    }

    private static WrappedLine[] Shape(SoftHyphens hyphens, float? wrap)
    {
        var system = new TextSystem(Plex());
        TextRun run = (TextStyle.Default with { FontFamily = "IBM Plex Sans" }).ToRun(Text.Length);
        return system.ShapeText(Text, Px(20), [run], wrap is { } w ? Px(w) : null, softHyphens: hyphens);
    }

    [Fact]
    public void SoftHyphensAreInvisibleBreakOpportunities()
    {
        WrappedLine unwrapped = Assert.Single(Shape(SoftHyphens.Invisible, null));
        float half = unwrapped.Width.Value / 2;
        WrappedLine line = Assert.Single(Shape(SoftHyphens.Invisible, half + 4));
        Assert.Equal([5], line.WrapIndices);
        // The first row is as wide as "aaaa": the soft hyphen has no advance.
        Assert.Equal(unwrapped.Layout.XForIndex(4), line.Rows[0].Width);
    }

    [Fact]
    public void ShownAtBreaksDrawsAHyphenWhereTheRowBreaks()
    {
        float half = Assert.Single(Shape(SoftHyphens.Invisible, null)).Width.Value / 2;
        WrappedLine hidden = Assert.Single(Shape(SoftHyphens.Invisible, half + 12));
        WrappedLine shown = Assert.Single(Shape(SoftHyphens.ShownAtBreaks, half + 12));
        Assert.Equal([5], shown.WrapIndices);
        Assert.Equal(Text, shown.Text);
        // The first row grew by a hyphen; the second is unchanged.
        Assert.True(shown.Rows[0].Width.Value > hidden.Rows[0].Width.Value + 3, $"{shown.Rows[0].Width} vs {hidden.Rows[0].Width}");
        Assert.Equal(hidden.Rows[1].Width, shown.Rows[1].Width);
        // Unbroken, it stays invisible.
        Assert.Equal(Assert.Single(Shape(SoftHyphens.Invisible, null)).Width, Assert.Single(Shape(SoftHyphens.ShownAtBreaks, null)).Width);
    }
}
