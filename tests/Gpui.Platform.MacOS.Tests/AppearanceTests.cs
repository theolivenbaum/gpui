namespace Gpui.Platform.MacOS.Tests;

public sealed class AppearanceTests
{
    // Stands in for AppKit: each constant's value is "value of <symbol>".
    private static string? Constant(string symbol) => "value of " + symbol;

    // Port of Rust's e173ff5 test: with Increase Contrast on, each appearance keeps its light or dark side.
    [Theory]
    [InlineData("NSAppearanceNameAqua", WindowAppearance.Light)]
    [InlineData("NSAppearanceNameDarkAqua", WindowAppearance.Dark)]
    [InlineData("NSAppearanceNameVibrantLight", WindowAppearance.VibrantLight)]
    [InlineData("NSAppearanceNameVibrantDark", WindowAppearance.VibrantDark)]
    [InlineData("NSAppearanceNameAccessibilityHighContrastAqua", WindowAppearance.Light)]
    [InlineData("NSAppearanceNameAccessibilityHighContrastDarkAqua", WindowAppearance.Dark)]
    [InlineData("NSAppearanceNameAccessibilityHighContrastVibrantLight", WindowAppearance.VibrantLight)]
    [InlineData("NSAppearanceNameAccessibilityHighContrastVibrantDark", WindowAppearance.VibrantDark)]
    public void HighContrastAppearancesStayLightOrDark(string symbol, WindowAppearance expected) =>
        Assert.Equal(expected, MacAppearance.FromName("value of " + symbol, Constant));

    [Fact]
    public void UnlistedNamesAreLeftToAppKit() => Assert.Null(MacAppearance.FromName("SomeCustomAppearance", Constant));
}
