using Gpui.Platform.Android.Ime;

namespace Gpui.Platform.Android.Tests;

/// <summary>A text field with GPUI's input handler semantics (those of examples/Input's TextInput).</summary>
internal sealed class FakeInputHandler(string text = "") : IPlatformInputHandler
{
    public string Text { get; set; } = text;

    public Range Selection { get; set; } = new(text.Length, text.Length);

    public Range? Marked { get; set; }

    public List<string> Calls { get; } = [];

    private Range Clamp(Range r) => new(Math.Clamp(r.Start.Value, 0, Text.Length), Math.Clamp(r.End.Value, 0, Text.Length));

    public void ReplaceTextInRange(Range? range, string text)
    {
        Calls.Add($"replace {range} '{text}'");
        Range r = range is { } given ? Clamp(given) : Marked ?? Selection;
        Text = string.Concat(Text.AsSpan(0, r.Start.Value), text, Text.AsSpan(r.End.Value));
        int caret = r.Start.Value + text.Length;
        Selection = new Range(caret, caret);
        Marked = null;
    }

    public void ReplaceAndMarkTextInRange(Range? range, string text, Range? newSelectedRange)
    {
        Calls.Add($"mark {range} '{text}' {newSelectedRange}");
        Range r = range is { } given ? Clamp(given) : Marked ?? Selection;
        int start = r.Start.Value;
        Text = string.Concat(Text.AsSpan(0, start), text, Text.AsSpan(r.End.Value));
        Marked = text.Length > 0 ? new Range(start, start + text.Length) : null;
        Selection = newSelectedRange is { } s
            ? new Range(start + Math.Min(s.Start.Value, text.Length), start + Math.Min(s.End.Value, text.Length))
            : new Range(start + text.Length, start + text.Length);
    }

    public void UnmarkText()
    {
        Calls.Add("unmark");
        Marked = null;
    }

    public Bounds<Pixels>? BoundsForRange(Range range) => null;

    public Utf16Selection? SelectedTextRange() => new Utf16Selection(Selection, false);

    public Range? MarkedTextRange() => Marked;

    public string? TextForRange(Range range) => Text[Clamp(range)];

    public string? TextForRange(Range range, out Range adjustedRange)
    {
        adjustedRange = Clamp(range);
        return Text[adjustedRange];
    }

    public int? CharacterIndexForPoint(Point<Pixels> point) => null;

    public void SetSelectedTextRange(Range range)
    {
        Calls.Add($"select {range}");
        Selection = Clamp(range);
    }

    public bool Accepts { get; set; } = true;

    public bool QueryAcceptsFocusedTextInput() => Accepts;

    public Range? Editable { get; set; }

    public Range? TextInputEditableRange() => Editable;
}

public sealed class ImeSessionTests
{
    private readonly ImeSession _session = new();
    private readonly List<string> _typed = [];
    private int _queued;

    public ImeSessionTests() => _session.EditsQueued += () => _queued++;

    private FakeInputHandler Start(string text, int selectionStart, int? selectionEnd = null)
    {
        var handler = new FakeInputHandler(text) { Selection = new Range(selectionStart, selectionEnd ?? selectionStart) };
        _session.Reset(handler);
        return handler;
    }

    private void Apply(FakeInputHandler? handler) => _session.Apply(handler, _typed.Add);

    [Fact]
    public void CommitInsertsAtTheCaretAndTheMirrorAnswersAtOnce()
    {
        FakeInputHandler handler = Start("hello world", 5);
        _session.CommitText(",", 1);
        // Before the edit reaches GPUI, the input method already reads it back.
        Assert.Equal("hello,", _session.TextBeforeCursor(100));
        Assert.Equal(" world", _session.TextAfterCursor(100));
        Assert.Equal(1, _queued);

        Apply(handler);
        Assert.Equal("hello, world", handler.Text);
        Assert.Equal(new Range(6, 6), handler.Selection);
        Assert.Equal(ImeSyncResult.SelectionChanged, _session.Sync(handler));
        Assert.Equal(ImeSyncResult.None, _session.Sync(handler));
    }

    [Fact]
    public void CompositionIsMarkedThenCommitted()
    {
        FakeInputHandler handler = Start("I ", 2);
        _session.SetComposingText("wo", 1);
        _session.SetComposingText("wor", 1);
        Assert.Equal((2, 5), (_session.ComposingStart, _session.ComposingEnd));
        Apply(handler);
        Assert.Equal("I wor", handler.Text);
        Assert.Equal(new Range(2, 5), handler.Marked);
        Assert.Equal(new Range(5, 5), handler.Selection);

        _session.CommitText("world", 1);
        Apply(handler);
        Assert.Equal("I world", handler.Text);
        Assert.Null(handler.Marked);
        Assert.Equal(-1, _session.ComposingStart);
        Assert.Equal(new Range(7, 7), handler.Selection);
    }

    [Fact]
    public void ComposingRegionMarksExistingTextAndFinishKeepsIt()
    {
        FakeInputHandler handler = Start("say helo", 8);
        _session.SetComposingRegion(8, 4);
        Apply(handler);
        Assert.Equal(new Range(4, 8), handler.Marked);
        Assert.Equal("say helo", handler.Text);
        Assert.Equal(new Range(8, 8), handler.Selection);

        _session.SetComposingText("hello", 1);
        _session.FinishComposingText();
        Apply(handler);
        Assert.Equal("say hello", handler.Text);
        Assert.Null(handler.Marked);
    }

    [Fact]
    public void DeleteSurroundingTextAroundTheSelection()
    {
        FakeInputHandler handler = Start("abcdef", 3);
        _session.DeleteSurroundingText(2, 1);
        Assert.Equal("a", _session.TextBeforeCursor(10));
        Assert.Equal("ef", _session.TextAfterCursor(10));
        Apply(handler);
        Assert.Equal("aef", handler.Text);
        Assert.Equal(new Range(1, 1), handler.Selection);
    }

    [Fact]
    public void DeleteInCodePointsTakesWholeSurrogatePairs()
    {
        FakeInputHandler handler = Start("a😀b", 3);
        _session.DeleteSurroundingTextInCodePoints(1, 0);
        Apply(handler);
        Assert.Equal("ab", handler.Text);
    }

    [Fact]
    public void SetSelectionSelectsWithoutChangingText()
    {
        FakeInputHandler handler = Start("hello world", 11);
        _session.SetSelection(6, 0);
        Assert.Equal("hello ", _session.SelectedText());
        Apply(handler);
        Assert.Equal("hello world", handler.Text);
        Assert.Equal(new Range(0, 6), handler.Selection);
        Assert.Equal(["select 0..6"], handler.Calls);

        _session.SetSelection(3, 3);
        Apply(handler);
        Assert.Equal(new Range(3, 3), handler.Selection);
        Assert.Equal("hello world", handler.Text);
    }

    [Fact]
    public void CursorPositionsFollowAndroidRules()
    {
        FakeInputHandler handler = Start("ab", 1);
        // newCursorPosition 0: before the committed text.
        _session.CommitText("XY", 0);
        Assert.Equal(1, _session.SelectionStart);
        Apply(handler);
        Assert.Equal("aXYb", handler.Text);
        Assert.Equal(new Range(1, 1), handler.Selection);

        // 2: one past the end of the text.
        _session.CommitText("Z", 2);
        Apply(handler);
        Assert.Equal("aZXYb", handler.Text);
        Assert.Equal(new Range(3, 3), handler.Selection);
    }

    [Fact]
    public void BatchEditsQueueOnceAtTheEnd()
    {
        FakeInputHandler handler = Start("", 0);
        _session.BeginBatchEdit();
        _session.CommitText("a", 1);
        _session.CommitText("b", 1);
        Assert.Equal(0, _queued);
        _session.EndBatchEdit();
        Assert.Equal(1, _queued);
        Apply(handler);
        Assert.Equal("ab", handler.Text);
    }

    [Fact]
    public void ChangesTheInputMethodDidNotMakeRestartIt()
    {
        FakeInputHandler handler = Start("abc", 3);
        handler.Text = "abcd"; // typed with a hardware key
        handler.Selection = new Range(4, 4);
        Assert.Equal(ImeSyncResult.TextChanged, _session.Sync(handler));
        Assert.Equal("abcd", _session.TextBeforeCursor(10));
        Assert.Equal(ImeSyncResult.None, _session.Sync(handler));

        handler.Selection = new Range(1, 1);
        Assert.Equal(ImeSyncResult.SelectionChanged, _session.Sync(handler));
    }

    [Fact]
    public void LongDocumentsAreMirroredAroundTheSelection()
    {
        string text = new('x', 10_000);
        FakeInputHandler handler = Start(text, 6000);
        (string window, int offset) = _session.Window;
        Assert.Equal(6000 - ImeSession.WindowRadius, offset);
        Assert.Equal(2 * ImeSession.WindowRadius, window.Length);
        _session.CommitText("y", 1);
        Apply(handler);
        Assert.Equal('y', handler.Text[6000]);
        Assert.Equal(ImeSyncResult.SelectionChanged, _session.Sync(handler));
    }

    [Fact]
    public void EditsSkipAHandlerThatNoLongerAcceptsText()
    {
        FakeInputHandler handler = Start("abc", 3);
        handler.Accepts = false;
        _session.CommitText("d", 1);
        Apply(handler);
        Assert.Equal("abc", handler.Text);
    }

    [Fact]
    public void TheMirrorStaysInsideTheEditableRange()
    {
        var handler = new FakeInputHandler("prompt> cmd") { Selection = new Range(11, 11), Editable = new Range(8, 11) };
        _session.Reset(handler);
        Assert.Equal(("cmd", 8), _session.Window);
        _session.DeleteSurroundingText(100, 0);
        Apply(handler);
        Assert.Equal("prompt> ", handler.Text);
    }

    [Fact]
    public void WithoutAFocusedInputCommittedTextIsTyped()
    {
        _session.Reset(null);
        Assert.False(_session.IsActive);
        _session.CommitText("hi", 1);
        _session.SetComposingText("ignored", 1);
        Apply(null);
        Assert.Equal(["hi"], _typed);
    }
}
