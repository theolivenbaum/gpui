namespace Gpui.Platform.iOS.Tests;

/// <summary>
/// iOS's native text input state machine and UTF-16 range handling, ported from Rust's <c>text_input.rs</c> unit tests and
/// its UIKit protocol smoke test (the parts that don't need UIKit), with a fake responder and a fake GPUI handler.
/// </summary>
public sealed class TextInputSessionTests
{
    private sealed class FakeResponder : ITextInputResponder
    {
        public TextInputSession? Session;
        public bool HasDelegate = true;
        public int Reloads;
        public int ScheduledReconciles;
        public readonly List<string> DelegateCalls = [];

        public bool IsFirstResponder { get; private set; }

        public void BecomeFirstResponder()
        {
            if (Session!.CanBecomeFirstResponder)
            {
                IsFirstResponder = true;
            }
        }

        public void ResignFirstResponder()
        {
            bool was = IsFirstResponder;
            IsFirstResponder = false;
            Session!.DidResignFirstResponder(was, true);
        }

        /// <summary>Another view takes first responder (UIKit resigns ours without GPUI asking).</summary>
        public void LoseToAnotherView() => ResignFirstResponder();

        public void ReloadInputViews() => Reloads++;

        public void ScheduleReconcile() => ScheduledReconciles++;

        public void NotifyInputDelegate(bool textWillChange, bool selectionWillChange, bool selectionDidChange, bool textDidChange)
        {
            if (!HasDelegate)
            {
                return;
            }
            if (textWillChange) DelegateCalls.Add("text-will");
            if (selectionWillChange) DelegateCalls.Add("selection-will");
            if (selectionDidChange) DelegateCalls.Add("selection-did");
            if (textDidChange) DelegateCalls.Add("text-did");
        }
    }

    /// <summary>A GPUI input handler over a string, with a selection, marked text and an optional editable range.</summary>
    private sealed class FakeHandler : IPlatformInputHandler
    {
        public string Text = "";
        public Utf16Range Selection;
        public Utf16Range? Marked;
        public Utf16Range? Editable;
        public bool Accepts = true;
        public Func<Range, Range>? AdjustRange;
        public readonly List<string> Edits = [];

        public FocusId? FocusId => new FocusId(1);

        public bool QueryAcceptsFocusedTextInput() => Accepts;

        public void ReplaceTextInRange(Range? range, string text)
        {
            Utf16Range r = range is { } given ? Utf16Range.From(given) : Marked ?? Selection;
            Text = Text[..r.Start] + text + Text[r.End..];
            Selection = new Utf16Range(r.Start + text.Length, r.Start + text.Length);
            Marked = null;
            Edits.Add($"replace {r.Start}..{r.End} '{text}'");
        }

        public void ReplaceAndMarkTextInRange(Range? range, string text, Range? newSelectedRange)
        {
            Utf16Range r = range is { } given ? Utf16Range.From(given) : Marked ?? Selection;
            Text = Text[..r.Start] + text + Text[r.End..];
            Marked = new Utf16Range(r.Start, r.Start + text.Length);
            Edits.Add($"mark '{text}' {(newSelectedRange is { } s ? $"{s.Start.Value}..{s.End.Value}" : "none")}");
        }

        public void UnmarkText()
        {
            Marked = null;
            Edits.Add("unmark");
        }

        public Bounds<Pixels>? BoundsForRange(Range range) => new Bounds<Pixels>(new Point<Pixels>(range.Start.Value * 10, 0), new Size<Pixels>((range.End.Value - range.Start.Value) * 10, 20));

        public Utf16Selection? SelectedTextRange() => new(Selection.ToRange(), false);

        public Range? MarkedTextRange() => Marked?.ToRange();

        public string? TextForRange(Range range) => TextForRange(range, out _);

        public string? TextForRange(Range range, out Range adjustedRange)
        {
            adjustedRange = AdjustRange?.Invoke(range) ?? range;
            Utf16Range r = Utf16Range.From(adjustedRange);
            return r.End <= Text.Length ? Text[r.Start..r.End] : null;
        }

        public int? CharacterIndexForPoint(Point<Pixels> point) => Math.Clamp((int)(point.X.Value / 10), 0, Text.Length);

        public void SetSelectedTextRange(Range range)
        {
            Selection = Utf16Range.From(range);
            Edits.Add($"select {Selection.Start}..{Selection.End}");
        }

        public IReadOnlyList<Bounds<Pixels>> SelectionBoundsForRange(Range range) => [BoundsForRange(range)!.Value, BoundsForRange(range)!.Value];

        public int? TextLengthUtf16() => Text.Length;

        public Range? TextInputEditableRange() => Editable?.ToRange();
    }

    private static (TextInputSession Session, FakeResponder Responder) New(FakeHandler? handler = null)
    {
        var responder = new FakeResponder();
        var session = new TextInputSession(responder, () => handler);
        responder.Session = session;
        return (session, responder);
    }

    // ---- Rust's unit tests ----------------------------------------------------------------------------------

    [Fact]
    public void InsertionGeometryHasAVisibleCaretWidth()
    {
        CGRect rect = TextInputSession.NonEmptyCaretRect(new CGRect(12, 20, 0, 30));
        Assert.Equal((12d, 20d, 1d, 30d), (rect.Origin.X, rect.Origin.Y, rect.Size.Width, rect.Size.Height));
    }

    [Fact]
    public void Utf16RangesAndOffsets()
    {
        Assert.True(new Utf16Range(4, 8).Contains(new Utf16Range(4, 4)));
        Assert.True(new Utf16Range(4, 8).Contains(new Utf16Range(8, 8)));
        Assert.False(new Utf16Range(4, 8).Contains(new Utf16Range(3, 5)));
        Assert.False(new Utf16Range(4, 8).Contains(new Utf16Range(7, 9)));
        Assert.False(new Utf16Range(4, 8).Contains(new Utf16Range(6, 5)));
        int length = "a😀e\u0301".Length;
        Assert.Equal(5, length);
        Assert.Equal(new Utf16Range(1, 3), TextInputSession.CheckedRange(1, 2, length));
        Assert.Equal(new Utf16Range(length, length), TextInputSession.CheckedRange((nuint)length, 0, length));
        Assert.Null(TextInputSession.CheckedRange(nuint.MaxValue, 1, length));
        Assert.Null(TextInputSession.CheckedRange(4, 2, length));
        Assert.Equal(1, TextInputSession.CheckedOffset(3, -2, length));
        Assert.Null(TextInputSession.CheckedOffset(0, -1, length));
        Assert.Null(TextInputSession.CheckedOffset(length, 1, length));
        Assert.Null(TextInputSession.CheckedOffset(0, long.MinValue, length));
    }

    [Fact]
    public void ComposedCharacterRangesKeepSurrogatesMarksAndEmojiSequencesTogether()
    {
        const string text = "a😀e\u0301👨‍👩‍👧‍👦";
        Assert.Equal(new Utf16Range(1, 3), TextInputSession.ComposedCharacterRange(text, 1));
        Assert.Equal(new Utf16Range(1, 3), TextInputSession.ComposedCharacterRange(text, 2));
        Assert.Equal(new Utf16Range(3, 5), TextInputSession.ComposedCharacterRange(text, 4));
        Assert.Equal(new Utf16Range(5, 16), TextInputSession.ComposedCharacterRange(text, 6));
        Assert.Null(TextInputSession.ComposedCharacterRange(text, 16));
    }

    // ---- The smoke test's state machine ---------------------------------------------------------------------

    [Fact]
    public void WithoutAHandlerTheKeyboardStaysDownAndTheDocumentIsEmpty()
    {
        (TextInputSession session, FakeResponder responder) = New();
        Assert.False(session.CanBecomeFirstResponder);
        session.SetKeyboardVisible(true);
        session.Reconcile();
        Assert.False(session.CanBecomeFirstResponder);
        Assert.False(responder.IsFirstResponder);
        Assert.False(session.HasText);
        Assert.Null(session.SelectedRange());
        Assert.Null(session.MarkedRange());
        Assert.Equal(0, session.BeginningOfDocument);
        Assert.Equal(0, session.EndOfDocument);
        Assert.Equal(UIKit.NSOrderedAscending, TextInputSession.Compare(1, 3));
        Assert.Equal(UIKit.NSOrderedSame, TextInputSession.Compare(2, 2));
    }

    [Fact]
    public void ReportedChangesReachTheInputDelegateOnlyAtReconciliation()
    {
        (TextInputSession session, FakeResponder responder) = New();
        session.StateChanged(TextInputStateChange.ContentChanged);
        session.StateChanged(TextInputStateChange.SelectionChanged);
        Assert.Empty(responder.DelegateCalls);
        // One reconciliation covers both requests.
        Assert.Equal(1, responder.ScheduledReconciles);
        session.Reconcile();
        Assert.Equal(["text-will", "selection-will", "selection-did", "text-did"], responder.DelegateCalls);
        responder.DelegateCalls.Clear();
        session.StateChanged(TextInputStateChange.SelectionChanged);
        session.Reconcile();
        Assert.Equal(["selection-will", "selection-did"], responder.DelegateCalls);
    }

    [Fact]
    public void FieldChangesRefreshTheDelegateAndAskForTheKeyboard()
    {
        var handler = new FakeHandler { Text = "hello", Selection = new Utf16Range(5, 5) };
        (TextInputSession session, FakeResponder responder) = New(handler);
        var first = new FocusId(1);
        var second = new FocusId(2);
        session.SetInputField(first);
        Assert.True(session.KeyboardDesired);
        session.Reconcile();
        Assert.True(responder.IsFirstResponder);
        Assert.Equal(["text-will", "selection-will", "selection-did", "text-did"], responder.DelegateCalls);

        // Hiding the keyboard keeps the field; giving the same field again changes nothing.
        session.SetKeyboardVisible(false);
        session.Reconcile();
        Assert.False(responder.IsFirstResponder);
        Assert.Equal(first, session.InputField);
        responder.DelegateCalls.Clear();
        session.SetInputField(first);
        session.RefreshKeyboard();
        session.Reconcile();
        Assert.False(session.KeyboardDesired);
        Assert.Empty(responder.DelegateCalls);

        session.SetKeyboardVisible(true);
        Assert.Equal(first, session.InputField);
        session.SetInputField(second);
        Assert.True(session.KeyboardDesired);
        session.Reconcile();
        Assert.Equal(["text-will", "selection-will", "selection-did", "text-did"], responder.DelegateCalls);
        session.StateChanged(TextInputStateChange.FocusLost);
        Assert.Null(session.InputField);
        Assert.False(session.KeyboardDesired);
    }

    [Fact]
    public void ANativeResignationCancelsTheKeyboardRequest()
    {
        var handler = new FakeHandler { Text = "hi", Selection = new Utf16Range(2, 2) };
        (TextInputSession session, FakeResponder responder) = New(handler);
        session.SetKeyboardVisible(true);
        session.Reconcile();
        Assert.True(responder.IsFirstResponder);
        responder.LoseToAnotherView();
        Assert.False(session.KeyboardDesired);
        // A repaint must not reclaim it.
        session.RefreshKeyboard();
        session.Reconcile();
        Assert.False(responder.IsFirstResponder);

        // GPUI's own reconciliation resigning (no eligible handler) keeps the request pending.
        session.SetKeyboardVisible(true);
        session.Reconcile();
        Assert.True(responder.IsFirstResponder);
        handler.Accepts = false;
        session.Reconcile();
        Assert.False(responder.IsFirstResponder);
        Assert.True(session.KeyboardDesired);
        // Resigning an inactive view doesn't cancel it either.
        responder.ResignFirstResponder();
        Assert.True(session.KeyboardDesired);
        handler.Accepts = true;
        session.Reconcile();
        Assert.True(responder.IsFirstResponder);
    }

    [Fact]
    public void ASelectionOutsideTheEditableRangeMakesTheFieldIneligible()
    {
        var handler = new FakeHandler { Text = "hello world", Selection = new Utf16Range(1, 1), Editable = new Utf16Range(6, 11) };
        (TextInputSession session, FakeResponder responder) = New(handler);
        session.SetKeyboardVisible(true);
        session.Reconcile();
        Assert.False(responder.IsFirstResponder);
        handler.Selection = new Utf16Range(8, 8);
        session.Reconcile();
        Assert.True(responder.IsFirstResponder);
    }

    [Fact]
    public void ANewConfigurationReloadsTheKeyboardOnlyWhenItChanged()
    {
        var handler = new FakeHandler { Text = "", Selection = default };
        (TextInputSession session, FakeResponder responder) = New(handler);
        session.SetKeyboardVisible(true);
        session.Reconcile();
        var configuration = new TextInputConfiguration(Autocorrect: true, Autocapitalize.Sentences, Suggestions: true, TextInputAction.Search);
        session.SetConfiguration(configuration);
        session.Reconcile();
        Assert.Equal(1, responder.Reloads);
        session.SetConfiguration(configuration);
        session.Reconcile();
        Assert.Equal(1, responder.Reloads);
        Assert.Equal(UIKit.UITextAutocorrectionTypeYes, session.AutocorrectionType);
        Assert.Equal(UIKit.UITextAutocapitalizationTypeSentences, session.AutocapitalizationType);
        Assert.Equal(UIKit.UITextSpellCheckingTypeYes, session.SpellCheckingType);
        Assert.Equal(UIKit.UITextInlinePredictionTypeYes, session.InlinePredictionType);
        Assert.Equal(UIKit.UIReturnKeySearch, session.ReturnKeyType);
    }

    [Theory]
    [InlineData(TextInputAction.Unspecified, UIKit.UIReturnKeyDefault)]
    [InlineData(TextInputAction.Enter, UIKit.UIReturnKeyDefault)]
    [InlineData(TextInputAction.Previous, UIKit.UIReturnKeyDefault)]
    [InlineData(TextInputAction.Done, UIKit.UIReturnKeyDone)]
    [InlineData(TextInputAction.Go, UIKit.UIReturnKeyGo)]
    [InlineData(TextInputAction.Next, UIKit.UIReturnKeyNext)]
    [InlineData(TextInputAction.Send, UIKit.UIReturnKeySend)]
    public void InputActionsMapToReturnKeys(TextInputAction action, long returnKey)
    {
        (TextInputSession session, _) = New();
        session.SetConfiguration(new TextInputConfiguration(InputAction: action));
        Assert.Equal(returnKey, session.ReturnKeyType);
    }

    // ---- Stale native objects ---------------------------------------------------------------------------------

    [Fact]
    public void PositionsFromAnotherFieldOrSessionAreRejected()
    {
        (TextInputSession session, _) = New();
        session.SetInputField(new FocusId(1));
        SessionOffset oldStart = session.NewPosition(0);
        ulong oldSession = session.Session;
        Assert.Equal(new Utf16Range(1, 3), session.Validate(new Utf16Range(1, 3), oldSession));
        // Both documents could have the same extent: only the session tells them apart.
        session.SetInputField(new FocusId(2));
        Assert.Null(session.Validate(new Utf16Range(1, 3), oldSession));
        Assert.Null(session.Validate(oldStart));
        SessionOffset fresh = session.NewPosition(0);
        Assert.Equal(0, session.Validate(fresh));
        // Returning to the first field doesn't revive its old objects.
        session.SetInputField(new FocusId(1));
        Assert.Null(session.Validate(oldStart));
        SessionOffset returned = session.NewPosition(0);
        session.SetInputField(new FocusId(1));
        session.StateChanged(TextInputStateChange.ContentChanged);
        Assert.Equal(0, session.Validate(returned));
        session.StateChanged(TextInputStateChange.FocusLost);
        Assert.Null(session.Validate(returned));
        // A position from another view's session never validates.
        (TextInputSession foreign, _) = New();
        Assert.Null(foreign.Validate(session.NewPosition(0)));
    }

    // ---- Edits ------------------------------------------------------------------------------------------------

    [Fact]
    public void DeleteBackwardRemovesAWholeComposedCharacter()
    {
        var handler = new FakeHandler { Text = "a😀e\u0301", Selection = new Utf16Range(5, 5) };
        (TextInputSession session, _) = New(handler);
        session.DeleteBackward();
        Assert.Equal("a😀", handler.Text);
        session.DeleteBackward();
        Assert.Equal("a", handler.Text);
        // A selection is deleted as is.
        handler.Text = "hello";
        handler.Selection = new Utf16Range(1, 3);
        session.DeleteBackward();
        Assert.Equal("hlo", handler.Text);
        // Nothing before the start of the editable range is deleted.
        handler.Text = "keep|edit";
        handler.Editable = new Utf16Range(5, 9);
        handler.Selection = new Utf16Range(5, 5);
        session.DeleteBackward();
        Assert.Equal("keep|edit", handler.Text);
    }

    [Fact]
    public void EditsNeedAFocusedFieldThatAcceptsTextAndAnAllowedSelection()
    {
        var handler = new FakeHandler { Text = "abc", Selection = new Utf16Range(3, 3) };
        (TextInputSession session, _) = New(handler);
        session.InsertText("d");
        Assert.Equal("abcd", handler.Text);
        handler.Accepts = false;
        session.InsertText("e");
        Assert.Equal("abcd", handler.Text);
        handler.Accepts = true;
        handler.Editable = new Utf16Range(0, 2);
        session.InsertText("f");
        session.ReplaceRange(new Utf16Range(0, 1), "z");
        Assert.Equal("abcd", handler.Text);
        handler.Selection = new Utf16Range(1, 1);
        session.ReplaceRange(new Utf16Range(0, 1), "z");
        Assert.Equal("zbcd", handler.Text);
        session.ReplaceRange(new Utf16Range(1, 3), "!");
        Assert.Equal("zbcd", handler.Text);
    }

    [Fact]
    public void EditsUIKitMakesAreNotEchoedBackAsChanges()
    {
        var handler = new FakeHandler { Text = "", Selection = default };
        FakeResponder? responder = null;
        TextInputSession? session = null;
        handler.Edits.Clear();
        var echoing = new FakeHandlerWithEcho(handler, () => session!.StateChanged(TextInputStateChange.ContentChanged));
        responder = new FakeResponder();
        session = new TextInputSession(responder, () => echoing);
        responder.Session = session;
        session.InsertText("x");
        Assert.Equal("x", handler.Text);
        Assert.Equal(0, responder.ScheduledReconciles);
        // An app edit is reported.
        session.StateChanged(TextInputStateChange.ContentChanged);
        Assert.Equal(1, responder.ScheduledReconciles);
    }

    private sealed class FakeHandlerWithEcho(FakeHandler inner, Action echo) : IPlatformInputHandler
    {
        public void ReplaceTextInRange(Range? range, string text)
        {
            inner.ReplaceTextInRange(range, text);
            echo();
        }

        public void ReplaceAndMarkTextInRange(Range? range, string text, Range? newSelectedRange) => inner.ReplaceAndMarkTextInRange(range, text, newSelectedRange);
        public void UnmarkText() => inner.UnmarkText();
        public Bounds<Pixels>? BoundsForRange(Range range) => inner.BoundsForRange(range);
        public Utf16Selection? SelectedTextRange() => inner.SelectedTextRange();
        public Range? MarkedTextRange() => inner.MarkedTextRange();
        public string? TextForRange(Range range) => inner.TextForRange(range);
        public int? CharacterIndexForPoint(Point<Pixels> point) => inner.CharacterIndexForPoint(point);
        public int? TextLengthUtf16() => inner.TextLengthUtf16();
        public bool QueryAcceptsFocusedTextInput() => true;
    }

    [Fact]
    public void MarkedTextKeepsAFittingSelectionAndDropsAnotherOne()
    {
        var handler = new FakeHandler { Text = "", Selection = default };
        (TextInputSession session, _) = New(handler);
        session.SetMarkedText("にほ", 1, 1);
        session.SetMarkedText("にほん", 2, 5);
        session.UnmarkText();
        Assert.Equal(["mark 'にほ' 1..2", "mark 'にほん' none", "unmark"], handler.Edits);
        Assert.Null(session.MarkedRange());
    }

    [Fact]
    public void TextIsReadOnlyWhenTheHandlerReturnsExactlyTheRange()
    {
        var handler = new FakeHandler { Text = "hello", Selection = new Utf16Range(5, 5) };
        (TextInputSession session, _) = New(handler);
        Assert.Equal("ell", session.TextInRange(new Utf16Range(1, 4)));
        Assert.Null(session.TextInRange(new Utf16Range(3, 9)));
        handler.AdjustRange = range => new Range(range.Start.Value, range.End.Value - 1);
        Assert.Null(session.TextInRange(new Utf16Range(1, 4)));
    }

    [Fact]
    public void GeometryAndPositionsComeFromTheHandler()
    {
        var handler = new FakeHandler { Text = "hello", Selection = new Utf16Range(2, 2) };
        (TextInputSession session, _) = New(handler);
        CGRect caret = session.CaretRect(2);
        Assert.Equal((20d, 1d), (caret.Origin.X, caret.Size.Width));
        Assert.Equal(30d, session.FirstRect(new Utf16Range(1, 4)).Size.Width);
        Assert.Equal(2, session.SelectionRects(new Utf16Range(1, 4)).Count);
        Assert.Equal(3, session.ClosestPosition(new CGPoint(35, 5)));
        Assert.Equal(2, session.ClosestPositionWithinRange(new CGPoint(45, 5), new Utf16Range(0, 2)));
        Assert.Equal(new Utf16Range(3, 4), session.CharacterRangeAtPoint(new CGPoint(35, 5)));
        Assert.Equal(new Utf16Range(1, 2), session.CharacterRangeByExtending(2, UIKit.UITextLayoutDirectionLeft));
        Assert.Equal(new Utf16Range(2, 3), session.CharacterRangeByExtending(2, UIKit.UITextLayoutDirectionRight));
        Assert.Null(session.CharacterRangeByExtending(0, UIKit.UITextLayoutDirectionLeft));
        Assert.Equal(4, session.PositionFromOffset(2, 2));
        Assert.Null(session.PositionFromOffset(2, 4));
        Assert.Equal(1, TextInputSession.Farthest(new Utf16Range(1, 4), UIKit.UITextLayoutDirectionUp));
        Assert.Equal(4, TextInputSession.Farthest(new Utf16Range(1, 4), UIKit.UITextLayoutDirectionDown));
        session.SetSelectedRange(new Utf16Range(1, 3));
        Assert.Equal(new Utf16Range(1, 3), session.SelectedRange());
        // Positions outside the editable range are refused.
        handler.Editable = new Utf16Range(2, 5);
        handler.Selection = new Utf16Range(3, 3);
        Assert.Null(session.PositionFromOffset(3, -2));
        Assert.Null(session.ClosestPosition(new CGPoint(5, 5)));
        Assert.Equal(default, session.CaretRect(1));
        Assert.Equal(2, session.BeginningOfDocument);
    }
}
