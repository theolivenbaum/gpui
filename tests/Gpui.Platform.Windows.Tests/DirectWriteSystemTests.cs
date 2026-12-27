using Gpui.Platform.Windows.DirectWrite;

namespace Gpui.Platform.Windows.Tests;

/// <summary>
/// The DirectWrite text system against the real DirectWrite (Windows only; skips elsewhere). Also run under Wine
/// (scripts/wine-test.sh), whose DirectWrite lacks <c>IDWriteFontCollection1::GetFontSet</c>.
/// </summary>
public sealed class DirectWriteSystemTests
{
    private static DirectWriteTextSystem Create()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "DirectWrite needs Windows");
        return new DirectWriteTextSystem();
    }

    [Fact]
    public void EveryListedFamilyIsFound()
    {
        DirectWriteTextSystem text = Create();
        IReadOnlyList<string> names = text.AllFontNames();
        Assert.NotEmpty(names);
        string[] missing = [.. names.Where(name => text.FindFontId(Font.Create(name)) is null)];
        Assert.Empty(missing);
    }

    [Fact]
    public void TheSystemUiFontShapesText()
    {
        DirectWriteTextSystem text = Create();
        FontId font = text.FontId(Font.Create(TextStyle.SystemUiFont));
        LineLayout line = text.LayoutLine("Hello", new Pixels(16), [new FontRun(5, font)]);
        Assert.True(line.Width.Value > 0);
        Assert.Equal(5, line.Runs.Sum(run => run.Glyphs.Length));
        Assert.True(text.FontMetrics(font).UnitsPerEm > 0);
    }

    [Fact]
    public void AMissingFamilyIsNotFoundButFallsBack()
    {
        DirectWriteTextSystem text = Create();
        Font missing = Font.Create("No Such Family 4c1d");
        Assert.Null(text.FindFontId(missing));
        // The same face as the system UI font (possibly under another id, as in Rust: ids are cached per Font).
        Assert.Equal(text.FontMetrics(text.FontId(Font.Create(TextStyle.SystemUiFont))), text.FontMetrics(text.FontId(missing)));
    }
}
