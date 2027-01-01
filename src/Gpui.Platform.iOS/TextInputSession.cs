using System.Globalization;

namespace Gpui.Platform.iOS;

/// <summary>A range of UTF-16 code units, the unit UIKit's text input protocols use.</summary>
internal readonly record struct Utf16Range(int Start, int End)
{
    public int Length => End - Start;

    public bool IsEmpty => Start == End;

    public static Utf16Range From(Range range) => new(range.Start.Value, range.End.Value);

    public Range ToRange() => new(Start, End);

    /// <summary>Whether <paramref name="inner"/> is a well-formed range inside this one (Rust's <c>contains_range</c>).</summary>
    public bool Contains(Utf16Range inner) => Start <= inner.Start && inner.Start <= inner.End && inner.End <= End;
}

/// <summary>A text position or range UIKit holds, with the session it was made in (stale ones are rejected).</summary>
internal readonly record struct SessionOffset(int Offset, ulong Session);

/// <summary>The native side of <see cref="TextInputSession"/>: the hidden <c>UIView</c> that takes first responder.</summary>
internal interface ITextInputResponder
{
    bool IsFirstResponder { get; }

    /// <summary><c>becomeFirstResponder</c>; UIKit asks <see cref="TextInputSession.CanBecomeFirstResponder"/>.</summary>
    void BecomeFirstResponder();

    /// <summary><c>resignFirstResponder</c>, which reaches <see cref="TextInputSession.DidResignFirstResponder"/>.</summary>
    void ResignFirstResponder();

    void ReloadInputViews();

    /// <summary>Runs <see cref="TextInputSession.Reconcile"/> on a later turn of the run loop (<c>performSelector:afterDelay:0</c>).</summary>
    void ScheduleReconcile();

    /// <summary>Calls the input delegate's <c>textWillChange:</c> and friends, if UIKit set one.</summary>
    void NotifyInputDelegate(bool textWillChange, bool selectionWillChange, bool selectionDidChange, bool textDidChange);
}

/// <summary>
/// The state behind iOS's native text input view (Rust's <c>TextInputView</c> ivars and logic in <c>text_input.rs</c>):
/// whether the keyboard is wanted and allowed, the session that makes old <c>UITextPosition</c>s stale when the focused
/// field changes, the configuration's keyboard traits, and every <c>UITextInput</c>/<c>UIKeyInput</c> request mapped onto
/// GPUI's input handler in UTF-16 offsets. Kept off UIKit so it runs in tests; <see cref="IosTextInputView"/> forwards to it.
/// </summary>
internal sealed class TextInputSession(ITextInputResponder responder, Func<IPlatformInputHandler?> handler)
{
    private static ulong s_lastSession;

    private FocusId? _inputField;
    private bool _keyboardDesired;
    private bool _keyboardEligible;
    private bool _reconcilingResponder;
    private bool _updatePending;
    private bool _configurationChanged;
    private bool _selectionChanged;
    private bool _contentChanged;
    private bool _nativeEdit;

    /// <summary>
    /// Identifies the field positions were made for. Positions and ranges retain it, so a fresh one never matches an old
    /// object, even after returning to a field (Rust's <c>Rc&lt;()&gt;</c> session token).
    /// </summary>
    public ulong Session { get; private set; } = NewSession();

    public TextInputConfiguration Configuration { get; private set; }

    public FocusId? InputField => _inputField;

    public bool KeyboardDesired => _keyboardDesired;

    /// <summary>For tests and fixtures without a GPUI handler: lets the responder activate directly.</summary>
    internal bool KeyboardEligible
    {
        get => _keyboardEligible;
        set => _keyboardEligible = value;
    }

    private static ulong NewSession() => Interlocked.Increment(ref s_lastSession);

    public bool CanBecomeFirstResponder => _keyboardDesired && _keyboardEligible;

    /// <summary>
    /// After <c>resignFirstResponder</c>: UIKit can end native editing or hand it to another view without GPUI focus
    /// changing, and a repaint must not take it back, so a resignation we didn't ask for cancels the keyboard request.
    /// </summary>
    public void DidResignFirstResponder(bool wasFirstResponder, bool resigned)
    {
        if (resigned && wasFirstResponder && !_reconcilingResponder)
        {
            _keyboardDesired = false;
            _keyboardEligible = false;
        }
    }

    /// <summary>
    /// The deferred reconciliation (Rust's <c>reconcileTextInput</c>): becomes or resigns first responder to match the
    /// request and the focused handler, reloads input views for a new configuration, and tells the input delegate about
    /// changes GPUI reported. Deferred so it sees the handler after the draw that took it, never mid-update.
    /// </summary>
    public void Reconcile()
    {
        _updatePending = false;
        bool eligible = _keyboardDesired && WithHandler(h =>
        {
            if (!h.QueryAcceptsFocusedTextInput() || DocumentRange(h) is not { } document)
            {
                return false;
            }
            return h.SelectedTextRange() is { } selection && document.Contains(Utf16Range.From(selection.Range));
        }, false);
        _keyboardEligible = eligible;
        if (CanBecomeFirstResponder)
        {
            if (!responder.IsFirstResponder)
            {
                responder.BecomeFirstResponder();
            }
        }
        else if (responder.IsFirstResponder)
        {
            bool previous = _reconcilingResponder;
            _reconcilingResponder = true;
            responder.ResignFirstResponder();
            _reconcilingResponder = previous;
        }
        bool configurationChanged = _configurationChanged;
        _configurationChanged = false;
        if (configurationChanged && responder.IsFirstResponder)
        {
            responder.ReloadInputViews();
        }
        bool contentChanged = _contentChanged, selectionChanged = _selectionChanged;
        _contentChanged = false;
        _selectionChanged = false;
        if (contentChanged || selectionChanged)
        {
            // GPUI reports edits only after they happen; UIKit wants will/did pairs around them.
            responder.NotifyInputDelegate(contentChanged, true, true, contentChanged);
        }
    }

    public void SetKeyboardVisible(bool visible)
    {
        _keyboardDesired = visible;
        RefreshKeyboard();
    }

    /// <summary>
    /// The window's handler now belongs to <paramref name="field"/>. Taking the handler while drawing doesn't clear it: a
    /// new adapter can stand for the same field. A different field starts a new session and asks for the keyboard.
    /// </summary>
    public void SetInputField(FocusId? field)
    {
        if (_inputField == field)
        {
            return;
        }
        _inputField = field;
        Session = NewSession();
        if (field is not null)
        {
            _contentChanged = true;
            _selectionChanged = true;
            SetKeyboardVisible(true);
        }
    }

    /// <summary>Schedules one reconciliation; requests before it runs are covered by it.</summary>
    public void RefreshKeyboard()
    {
        if (_updatePending)
        {
            return;
        }
        _updatePending = true;
        responder.ScheduleReconcile();
    }

    public void SetConfiguration(TextInputConfiguration configuration)
    {
        if (Configuration == configuration)
        {
            return;
        }
        Configuration = configuration;
        _configurationChanged = true;
        RefreshKeyboard();
    }

    /// <summary>GPUI's report of a text input change (Rust's <c>state_changed</c>); edits UIKit itself made are not echoed back.</summary>
    public void StateChanged(TextInputStateChange change)
    {
        switch (change)
        {
            case TextInputStateChange.FocusGained:
                _contentChanged = true;
                _selectionChanged = true;
                SetKeyboardVisible(true);
                break;
            case TextInputStateChange.FocusLost:
                Session = NewSession();
                _inputField = null;
                SetKeyboardVisible(false);
                break;
            case TextInputStateChange.SelectionChanged or TextInputStateChange.ContentChanged:
                if (_nativeEdit)
                {
                    return;
                }
                _selectionChanged = true;
                if (change == TextInputStateChange.ContentChanged)
                {
                    _contentChanged = true;
                }
                RefreshKeyboard();
                break;
        }
    }

    // ---- UITextInputTraits -------------------------------------------------------------------------------------

    public long AutocorrectionType => Configuration.Autocorrect ? UIKit.UITextAutocorrectionTypeYes : UIKit.UITextAutocorrectionTypeNo;

    public long AutocapitalizationType => Configuration.Autocapitalize switch
    {
        Autocapitalize.None => UIKit.UITextAutocapitalizationTypeNone,
        Autocapitalize.Words => UIKit.UITextAutocapitalizationTypeWords,
        Autocapitalize.Sentences => UIKit.UITextAutocapitalizationTypeSentences,
        Autocapitalize.Characters => UIKit.UITextAutocapitalizationTypeAllCharacters,
    };

    public long SpellCheckingType => Configuration.Suggestions ? UIKit.UITextSpellCheckingTypeYes : UIKit.UITextSpellCheckingTypeNo;

    public long InlinePredictionType => Configuration.Suggestions ? UIKit.UITextInlinePredictionTypeYes : UIKit.UITextInlinePredictionTypeNo;

    public long ReturnKeyType => Configuration.InputAction switch
    {
        TextInputAction.Unspecified or TextInputAction.Enter or TextInputAction.Previous => UIKit.UIReturnKeyDefault,
        TextInputAction.Done => UIKit.UIReturnKeyDone,
        TextInputAction.Go => UIKit.UIReturnKeyGo,
        TextInputAction.Next => UIKit.UIReturnKeyNext,
        TextInputAction.Search => UIKit.UIReturnKeySearch,
        TextInputAction.Send => UIKit.UIReturnKeySend,
    };

    // ---- Positions and ranges ----------------------------------------------------------------------------------

    /// <summary>The offset of a position made in the current session; null for a stale or foreign one.</summary>
    public int? Validate(SessionOffset position) => position.Session == Session ? position.Offset : null;

    /// <summary>The range made in the current session; null for a stale or foreign one.</summary>
    public Utf16Range? Validate(Utf16Range range, ulong session) => session == Session ? range : null;

    public SessionOffset NewPosition(int offset) => new(offset, Session);

    // ---- UIKeyInput ---------------------------------------------------------------------------------------------

    public bool HasText => DocumentRangeOfHandler() is { IsEmpty: false };

    public void InsertText(string text) => Edit(h => h.ReplaceTextInRange(null, text));

    public void DeleteBackward() => Edit(h =>
    {
        if (h.SelectedTextRange() is not { } selection)
        {
            return;
        }
        Utf16Range range = Utf16Range.From(selection.Range);
        if (range.IsEmpty)
        {
            int start = h.TextInputEditableRange() is { } editable ? editable.Start.Value : 0;
            if (range.Start <= start || ReadText(h, new Utf16Range(start, range.Start)) is not { } text
                || ComposedCharacterRange(text, text.Length - 1) is not { } character)
            {
                return;
            }
            range = new Utf16Range(start + character.Start, range.End);
        }
        if (AllowedRange(h, range))
        {
            h.ReplaceTextInRange(range.ToRange(), "");
        }
    });

    // ---- UITextInput ---------------------------------------------------------------------------------------------

    public string? TextInRange(Utf16Range range) => WithHandler(h => ReadText(h, range), null);

    public void ReplaceRange(Utf16Range range, string text) => Edit(h =>
    {
        if (AllowedRange(h, range))
        {
            h.ReplaceTextInRange(range.ToRange(), text);
        }
    });

    public Utf16Range? SelectedRange() => WithHandler<Utf16Range?>(h =>
        h.SelectedTextRange() is { } selection && AllowedRange(h, Utf16Range.From(selection.Range)) ? Utf16Range.From(selection.Range) : null, null);

    public void SetSelectedRange(Utf16Range range) => Edit(h =>
    {
        if (AllowedRange(h, range))
        {
            h.SetSelectedTextRange(range.ToRange());
        }
    });

    public Utf16Range? MarkedRange() => WithHandler<Utf16Range?>(h =>
        h.MarkedTextRange() is { } marked && AllowedRange(h, Utf16Range.From(marked)) ? Utf16Range.From(marked) : null, null);

    /// <summary><c>setMarkedText:selectedRange:</c>; the selection is relative to the marked text and dropped when it doesn't fit.</summary>
    public void SetMarkedText(string? text, nuint selectionLocation, nuint selectionLength)
    {
        text ??= "";
        Utf16Range? selection = CheckedRange(selectionLocation, selectionLength, text.Length);
        Edit(h => h.ReplaceAndMarkTextInRange(null, text, selection?.ToRange()));
    }

    public void UnmarkText() => Edit(h => h.UnmarkText());

    public int BeginningOfDocument => DocumentRangeOfHandler()?.Start ?? 0;

    public int EndOfDocument => DocumentRangeOfHandler()?.End ?? 0;

    /// <summary><c>positionFromPosition:offset:</c>: null outside the document.</summary>
    public int? PositionFromOffset(int position, long offset)
    {
        if (DocumentRangeOfHandler() is not { } document || CheckedOffset(position, offset, document.End) is not { } moved)
        {
            return null;
        }
        return moved >= document.Start ? moved : null;
    }

    public static long Compare(int position, int other) =>
        position < other ? UIKit.NSOrderedAscending : position > other ? UIKit.NSOrderedDescending : UIKit.NSOrderedSame;

    public static int Farthest(Utf16Range range, long direction) =>
        direction is UIKit.UITextLayoutDirectionLeft or UIKit.UITextLayoutDirectionUp ? range.Start : range.End;

    /// <summary><c>characterRangeByExtendingPosition:inDirection:</c>: the composed character before or after the offset.</summary>
    public Utf16Range? CharacterRangeByExtending(int offset, long direction)
    {
        bool backwards = direction is UIKit.UITextLayoutDirectionLeft or UIKit.UITextLayoutDirectionUp;
        if (backwards && offset == 0)
        {
            return null;
        }
        return CharacterRange(backwards ? offset - 1 : offset);
    }

    /// <summary>The composed character sequence at <paramref name="offset"/> in the document.</summary>
    public Utf16Range? CharacterRange(int offset) => WithHandler<Utf16Range?>(h =>
    {
        if (DocumentRange(h) is not { } document || ReadText(h, document) is not { } text || offset < document.Start)
        {
            return null;
        }
        return ComposedCharacterRange(text, offset - document.Start) is { } character
            ? new Utf16Range(document.Start + character.Start, document.Start + character.End)
            : null;
    }, null);

    public CGRect FirstRect(Utf16Range range) => Bounds(range) ?? default;

    public CGRect CaretRect(int offset) => Bounds(new Utf16Range(offset, offset)) is { } rect ? NonEmptyCaretRect(rect) : default;

    /// <summary><c>selectionRectsForRange:</c>: one rect per visual line, with whether each holds the start or end.</summary>
    public IReadOnlyList<Bounds<Pixels>> SelectionRects(Utf16Range range) =>
        WithHandler<IReadOnlyList<Bounds<Pixels>>>(h => AllowedRange(h, range) ? h.SelectionBoundsForRange(range.ToRange()) : [], []);

    public int? ClosestPosition(CGPoint point) => WithHandler<int?>(h =>
        h.CharacterIndexForPoint(new Point<Pixels>((float)point.X, (float)point.Y)) is { } offset
            && AllowedRange(h, new Utf16Range(offset, offset)) ? offset : null, null);

    public int? ClosestPositionWithinRange(CGPoint point, Utf16Range range) =>
        ClosestPosition(point) is { } offset ? Math.Clamp(offset, range.Start, range.End) : null;

    public Utf16Range? CharacterRangeAtPoint(CGPoint point) => ClosestPosition(point) is { } offset ? CharacterRange(offset) : null;

    // ---- Helpers (Rust's free functions) -----------------------------------------------------------------------

    private T WithHandler<T>(Func<IPlatformInputHandler, T> callback, T fallback) =>
        handler() is { } h ? callback(h) : fallback;

    /// <summary>
    /// Runs an edit UIKit asked for, only while the field is focused and accepts text and its selection and marked text
    /// lie in the editable range; GPUI's change reports during it are not echoed back to UIKit.
    /// </summary>
    private void Edit(Action<IPlatformInputHandler> callback)
    {
        bool previous = _nativeEdit;
        _nativeEdit = true;
        try
        {
            if (handler() is not { } h)
            {
                return;
            }
            bool selectionAllowed = h.SelectedTextRange() is { } selection && AllowedRange(h, Utf16Range.From(selection.Range));
            bool markedAllowed = h.MarkedTextRange() is not { } marked || AllowedRange(h, Utf16Range.From(marked));
            if (h.QueryAcceptsFocusedTextInput() && selectionAllowed && markedAllowed)
            {
                callback(h);
            }
        }
        finally
        {
            _nativeEdit = previous;
        }
    }

    private Utf16Range? DocumentRangeOfHandler() => WithHandler(DocumentRange, null);

    private CGRect? Bounds(Utf16Range range) => WithHandler<CGRect?>(h =>
        AllowedRange(h, range) && h.BoundsForRange(range.ToRange()) is { } bounds ? NativeRect(bounds) : null, null);

    /// <summary>The editable range, else the whole document, if well-formed (Rust's <c>document_range</c>).</summary>
    internal static Utf16Range? DocumentRange(IPlatformInputHandler h)
    {
        Utf16Range? range = h.TextInputEditableRange() is { } editable
            ? Utf16Range.From(editable)
            : h.TextLengthUtf16() is { } length ? new Utf16Range(0, length) : null;
        return range is { } r && r.Start <= r.End ? r : null;
    }

    /// <summary>Whether <paramref name="range"/> lies in the document range (Rust's <c>allowed_range</c>).</summary>
    internal static bool AllowedRange(IPlatformInputHandler h, Utf16Range range) => DocumentRange(h) is { } editable && editable.Contains(range);

    /// <summary>
    /// The text of <paramref name="range"/>, or null when it isn't allowed, or the handler adjusted the range or returned
    /// text of another length: UIKit can't represent an adjusted range alongside the string (Rust's <c>read_text</c>).
    /// </summary>
    internal static string? ReadText(IPlatformInputHandler h, Utf16Range range)
    {
        if (!AllowedRange(h, range) || h.TextForRange(range.ToRange(), out Range adjusted) is not { } text)
        {
            return null;
        }
        if (Utf16Range.From(adjusted) != range || text.Length != range.Length)
        {
            return null;
        }
        return text;
    }

    /// <summary>A range of <paramref name="length"/> at <paramref name="location"/> if it fits in the document (Rust's <c>checked_range</c>).</summary>
    internal static Utf16Range? CheckedRange(nuint location, nuint length, int documentLength)
    {
        ulong end = (ulong)location + length;
        if (end < location || end > (ulong)documentLength)
        {
            return null;
        }
        return new Utf16Range((int)location, (int)end);
    }

    /// <summary><paramref name="position"/> moved by <paramref name="offset"/>, if still in 0..length (Rust's <c>checked_offset</c>).</summary>
    internal static int? CheckedOffset(int position, long offset, int documentLength)
    {
        long moved = position + offset;
        if (offset == long.MinValue || moved < 0 || moved > documentLength)
        {
            return null;
        }
        return (int)moved;
    }

    /// <summary>
    /// The extended grapheme cluster (UIKit's composed character sequence) holding UTF-16 index
    /// <paramref name="offset"/>: surrogate pairs, combining marks and emoji sequences stay together. Null out of range.
    /// Rust asks <c>NSString.rangeOfComposedCharacterSequenceAtIndex:</c>; .NET's UAX #29 segmentation agrees and runs in tests.
    /// </summary>
    internal static Utf16Range? ComposedCharacterRange(string text, int offset)
    {
        if (offset < 0 || offset >= text.Length)
        {
            return null;
        }
        int start = 0;
        while (start < text.Length)
        {
            int length = StringInfo.GetNextTextElementLength(text, start);
            if (offset < start + length)
            {
                return new Utf16Range(start, start + length);
            }
            start += length;
        }
        return null;
    }

    internal static CGRect NativeRect(Bounds<Pixels> bounds) =>
        new(bounds.Origin.X.Value, bounds.Origin.Y.Value, bounds.Size.Width.Value, bounds.Size.Height.Value);

    /// <summary>GPUI may report a zero-width insertion point; UIKit needs a visible caret (Rust's <c>nonempty_caret_rect</c>).</summary>
    internal static CGRect NonEmptyCaretRect(CGRect rect)
    {
        rect.Size.Width = Math.Max(rect.Size.Width, 1);
        return rect;
    }
}
