using System.Runtime.Versioning;
using Gpui.Platform.Linux.X11;

namespace Gpui.Platform.Linux.Tests;

/// <summary>X11 keysyms → keystrokes (<see cref="X11Keys"/>); needs no X server.</summary>
[SupportedOSPlatform("linux")]
public sealed class X11KeysTests
{
    // X keycode of the US semicolon key (evdev 39 + 8), "ö" on a German layout.
    private const uint SemicolonKeycode = 47;
    private const nuint Odiaeresis = 0xF6;

    // Port of Rust's control_shortcuts_report_non_ascii_characters_unless_alt_is_held (53ff7df), for X11.
    [Theory]
    [InlineData(Modifiers.Control, "ö")]
    [InlineData(Modifiers.Alt, "ö")]
    [InlineData(Modifiers.Control | Modifiers.Alt, null)]
    public void ControlShortcutsReportNonAsciiCharactersUnlessAltIsHeld(Modifiers modifiers, string? keyChar)
    {
        Keystroke keystroke = X11Keys.Keystroke(Odiaeresis, "ö", SemicolonKeycode, modifiers);
        Assert.Equal(";", keystroke.Key);
        Assert.Equal(modifiers, keystroke.Modifiers);
        Assert.Equal(keyChar, keystroke.KeyChar);
    }

    // 19c545e: on a Russian layout shift+comma types Б and shift+period Ю; shortcuts see the US characters.
    [Theory]
    [InlineData(59, 0x6E2, "Б", "<")]
    [InlineData(60, 0x6E0, "Ю", ">")]
    public void NonLatinLayoutMapsShiftedCommaAndPeriodToAngleBrackets(uint keycode, uint keysym, string text, string key)
    {
        Assert.Equal(new Keystroke(Modifiers.None, key, text), X11Keys.Keystroke(keysym, text, keycode, Modifiers.Shift));
    }
}

/// <summary>How an XIM preedit reaches the input handler (<see cref="X11Window.ApplyPreedit"/>); needs no X server.</summary>
[SupportedOSPlatform("linux")]
public sealed class X11PreeditTests
{
    /// <summary>An ASCII field, so that string indices and UTF-16 units agree (Rust's test <c>Field</c>).</summary>
    private sealed class Field : IPlatformInputHandler
    {
        public string Text = "";
        public Range Selected;
        public Range? Marked;
        public readonly List<string> Edits = [];

        private void Replace(Range? range, string text, bool mark)
        {
            Range target = range ?? Marked ?? Selected;
            (int start, int length) = target.GetOffsetAndLength(Text.Length);
            Text = Text.Remove(start, length).Insert(start, text);
            Selected = new Range(start + text.Length, start + text.Length);
            Marked = mark && text.Length > 0 ? new Range(start, start + text.Length) : null;
        }

        public void ReplaceTextInRange(Range? range, string text)
        {
            Edits.Add("replace");
            Replace(range, text, mark: false);
        }

        public void ReplaceAndMarkTextInRange(Range? range, string text, Range? newSelectedRange)
        {
            Edits.Add("replace-and-mark");
            Replace(range, text, mark: true);
        }

        public void UnmarkText() => Marked = null;

        public Bounds<Pixels>? BoundsForRange(Range range) => null;

        public Utf16Selection? SelectedTextRange() => new Utf16Selection(Selected, false);

        public Range? MarkedTextRange() => Marked;

        public string? TextForRange(Range range) => Text[range];

        public int? CharacterIndexForPoint(Point<Pixels> point) => null;
    }

    // Port of Rust's empty XIM preedit tests (e73b3fa): a late empty preedit keeps the selection a click made.
    [Fact]
    public void LateEmptyPreeditKeepsTheSelection()
    {
        var field = new Field { Text = "XYABCDE", Selected = new Range(2, 7) };
        X11Window.ApplyPreedit(field, "", 0);
        Assert.Equal("XYABCDE", field.Text);
        Assert.Equal(new Range(2, 7), field.Selected);
        Assert.Empty(field.Edits);
    }

    [Fact]
    public void EmptyPreeditEmptiesTheCompositionWithoutAnEdit()
    {
        var field = new Field { Text = "ABCDE", Selected = new Range(0, 0) };
        X11Window.ApplyPreedit(field, "akasaka", 7);
        Assert.Equal("akasakaABCDE", field.Text);
        Assert.Equal(new Range(0, 7), field.Marked);

        // Escape cancels the composition: the marked text goes, through the same call as before (not a replace,
        // which some fields report as an edit).
        X11Window.ApplyPreedit(field, "", 0);
        Assert.Equal("ABCDE", field.Text);
        Assert.Null(field.Marked);
        Assert.Equal(["replace-and-mark", "replace-and-mark"], field.Edits);
    }
}
