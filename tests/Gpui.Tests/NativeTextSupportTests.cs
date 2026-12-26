namespace Gpui.Tests;

/// <summary>The helpers the DirectWrite and CoreText text systems share.</summary>
public class NativeTextSupportTests
{
    [Theory]
    [InlineData("abc", TextDirection.LeftToRight)]
    [InlineData("שלום", TextDirection.RightToLeft)]
    [InlineData("سمك abc", TextDirection.RightToLeft)]
    [InlineData("123 שלום", TextDirection.RightToLeft)] // digits are weak
    [InlineData("١٢٣ abc", TextDirection.LeftToRight)] // Arabic-Indic digits are weak (AN)
    [InlineData("  ", TextDirection.LeftToRight)]
    [InlineData("", TextDirection.LeftToRight)]
    [InlineData("\u2067שלום\u2069 abc", TextDirection.LeftToRight)] // isolates are skipped
    [InlineData("\u200Fabc", TextDirection.RightToLeft)] // RLM
    [InlineData("😀 𐤀", TextDirection.RightToLeft)] // Phoenician, outside the BMP
    public void ParagraphDirectionIsThatOfTheFirstStrongCharacter(string text, TextDirection expected) =>
        Assert.Equal(expected, NativeTextSupport.ParagraphDirection(text));

    [Fact]
    public void LineSeparatorsAreTheMandatoryBreaksOtherThanLineFeed()
    {
        foreach (char c in "\r\u000B\u000C\u0085\u2028\u2029")
        {
            Assert.True(NativeTextSupport.IsLineSeparator(c));
        }
        Assert.False(NativeTextSupport.IsLineSeparator('\n'));
        Assert.False(NativeTextSupport.IsLineSeparator(' '));
    }

    [Fact]
    public void FontKeysCompareFontsByValue()
    {
        Font a = Font.Create("Inter") with { Features = new FontFeatures([("calt", 0)]), Fallbacks = ["Noto Sans"] };
        Font b = Font.Create("Inter") with { Features = new FontFeatures([("calt", 0)]), Fallbacks = ["Noto Sans"] };
        Assert.Equal(NativeTextSupport.FontKey(a), NativeTextSupport.FontKey(b));
        Assert.NotEqual(NativeTextSupport.FontKey(a), NativeTextSupport.FontKey(a.Bold()));
        Assert.NotEqual(NativeTextSupport.FontKey(a), NativeTextSupport.FontKey(a.Italic()));
        Assert.NotEqual(NativeTextSupport.FontKey(a), NativeTextSupport.FontKey(a with { Features = FontFeatures.Default }));
        Assert.NotEqual(NativeTextSupport.FontKey(a), NativeTextSupport.FontKey(a with { Fallbacks = null }));
        Assert.NotEqual(NativeTextSupport.FontKey(a), NativeTextSupport.FontKey(a with { Fallbacks = [] }));
        // A family name can't run into the next field.
        Assert.NotEqual(NativeTextSupport.FontKey(Font.Create("A") with { Fallbacks = ["B"] }), NativeTextSupport.FontKey(Font.Create("A\0|\0B")));
    }
}
