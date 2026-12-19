using Gpui.Text;

namespace Gpui.Tests;

/// <summary>UAX #14 break opportunities, matching the unicode-linebreak crate that cosmic-text splits words with.</summary>
public class LineBreakTests
{
    private static (int Index, bool Mandatory)[] Breaks(string text)
    {
        var breaks = new List<(int, bool)>();
        LineBreaks.Enumerator e = LineBreaks.Opportunities(text);
        while (e.MoveNext())
        {
            breaks.Add((e.Current, e.IsMandatory));
        }
        return [.. breaks];
    }

    [Fact]
    public void BreaksAfterSpacesAndHardBreaksAndAtTheEnd()
    {
        // The crate's own examples (byte indices equal UTF-16 indices for ASCII).
        Assert.Equal([(2, false), (5, true), (6, true)], Breaks("a b \nc"));
        Assert.Equal([(6, false), (12, true)], Breaks("Hello world!"));
    }

    [Fact]
    public void BreaksFollowTheClassesOfTheCharacters()
    {
        Assert.Equal([(2, false), (3, true)], Breaks("f\u2026v")); // after an ellipsis (IN), before a letter
        Assert.Equal([(2, false), (3, true)], Breaks("a-b")); // after a hyphen
        Assert.Equal([(3, true)], Breaks("1-2")); // not after a hyphen before a digit
        Assert.Equal([(1, false), (3, true)], Breaks("你好。")); // between ideographs, not before 。
        Assert.Equal([(1, false), (3, true)], Breaks("a\U0001F600")); // a surrogate pair is one character, an ideograph
        Assert.Equal(29, LineBreaks.Class('a')); // Alphabetic
        Assert.Equal(42, LineBreaks.Class(0x10FFFF)); // Unknown
    }
}
