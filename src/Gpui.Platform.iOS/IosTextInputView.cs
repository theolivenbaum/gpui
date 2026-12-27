using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Gpui.Platform.iOS;

/// <summary>
/// The hidden 1×1 <c>UIView</c> that takes first responder for text input (Rust's <c>GPUITextInputView</c>): it
/// implements <c>UIKeyInput</c>, <c>UITextInputTraits</c> and <c>UITextInput</c> over GPUI's input handler, through
/// <see cref="TextInputSession"/>. Positions and ranges are <c>GPUITextPosition</c>/<c>GPUITextRange</c> objects whose
/// indexed ivars hold the offsets and the session they were made in, so stale ones are rejected without a lookup.
/// </summary>
[SupportedOSPlatform("ios")]
internal sealed unsafe class IosTextInputView : ITextInputResponder, IDisposable
{
    private static readonly Dictionary<nint, IosTextInputView> s_byHandle = [];
    private static nint s_viewClass, s_positionClass, s_rangeClass, s_selectionRectClass;

    private nint _view;
    private readonly nint* _inputDelegate;
    private nint _markedTextStyle;
    private nint _tokenizer;

    [StructLayout(LayoutKind.Sequential)]
    internal struct PositionIvars
    {
        public long Offset;
        public ulong Session;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct RangeIvars
    {
        public long Start;
        public long End;
        public ulong Session;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct SelectionRectIvars
    {
        public CGRect Rect;
        public byte ContainsStart;
        public byte ContainsEnd;
    }

    public IosTextInputView(Func<IPlatformInputHandler?> handler)
    {
        RegisterClasses();
        Session = new TextInputSession(this, handler);
        _view = UIKit.SendInitWithFrame(ObjC.Send(s_viewClass, "alloc"), new CGRect(0, 0, 1, 1));
        // The delegate is weak, as UIKit's own text views hold it.
        _inputDelegate = (nint*)NativeMemory.AllocZeroed((nuint)sizeof(nint));
        ObjC.SendDouble(_view, "setAlpha:", 0.01);
        ObjC.SendBool(_view, "setUserInteractionEnabled:", true);
        s_byHandle[_view] = this;
    }

    public TextInputSession Session { get; }

    public nint Handle => _view;

    // ---- ITextInputResponder ------------------------------------------------------------------------------------

    public bool IsFirstResponder => ObjC.SendReturnBool(_view, "isFirstResponder");

    public void BecomeFirstResponder() => ObjC.SendReturnBool(_view, "becomeFirstResponder");

    public void ResignFirstResponder() => ObjC.SendReturnBool(_view, "resignFirstResponder");

    public void ReloadInputViews() => ObjC.Send(_view, "reloadInputViews");

    public void ScheduleReconcile() => UIKit.PerformSelectorAfterDelay(_view, "reconcileTextInput", 0, 0);

    public void NotifyInputDelegate(bool textWillChange, bool selectionWillChange, bool selectionDidChange, bool textDidChange)
    {
        nint inputDelegate = ObjCWeak.objc_loadWeakRetained(_inputDelegate);
        if (inputDelegate == 0)
        {
            return;
        }
        try
        {
            if (textWillChange)
            {
                ObjC.Send(inputDelegate, "textWillChange:", _view);
            }
            if (selectionWillChange)
            {
                ObjC.Send(inputDelegate, "selectionWillChange:", _view);
            }
            if (selectionDidChange)
            {
                ObjC.Send(inputDelegate, "selectionDidChange:", _view);
            }
            if (textDidChange)
            {
                ObjC.Send(inputDelegate, "textDidChange:", _view);
            }
        }
        finally
        {
            ObjC.Send(inputDelegate, "release");
        }
    }

    public void Dispose()
    {
        if (_view == 0)
        {
            return;
        }
        s_byHandle.Remove(_view);
        ObjC.Send(_view, "removeFromSuperview");
        ObjCWeak.objc_destroyWeak(_inputDelegate);
        NativeMemory.Free(_inputDelegate);
        ReleaseIfSet(ref _markedTextStyle);
        ReleaseIfSet(ref _tokenizer);
        ObjC.Send(_view, "release");
        _view = 0;
    }

    private static void ReleaseIfSet(ref nint obj)
    {
        if (obj != 0)
        {
            ObjC.Send(obj, "release");
            obj = 0;
        }
    }

    // ---- Native objects -----------------------------------------------------------------------------------------

    private nint NewPosition(int offset) => NewPosition(offset, Session.Session);

    private static nint NewPosition(long offset, ulong session)
    {
        nint position = UIKit.class_createInstance(s_positionClass, (nuint)sizeof(PositionIvars));
        var ivars = (PositionIvars*)UIKit.object_getIndexedIvars(position);
        ivars->Offset = offset;
        ivars->Session = session;
        return ObjC.Send(ObjC.Send(position, "init"), "autorelease");
    }

    private nint NewRange(Utf16Range range)
    {
        nint obj = UIKit.class_createInstance(s_rangeClass, (nuint)sizeof(RangeIvars));
        var ivars = (RangeIvars*)UIKit.object_getIndexedIvars(obj);
        ivars->Start = range.Start;
        ivars->End = range.End;
        ivars->Session = Session.Session;
        return ObjC.Send(ObjC.Send(obj, "init"), "autorelease");
    }

    private nint NewRange(Utf16Range? range) => range is { } r ? NewRange(r) : 0;

    private nint NewPosition(int? offset) => offset is { } o ? NewPosition(o) : 0;

    private int? ValidatedOffset(nint position)
    {
        if (position == 0 || ObjC.object_getClass(position) != s_positionClass)
        {
            return null;
        }
        var ivars = (PositionIvars*)UIKit.object_getIndexedIvars(position);
        return Session.Validate(new SessionOffset((int)ivars->Offset, ivars->Session));
    }

    private Utf16Range? ValidatedRange(nint range)
    {
        if (range == 0 || ObjC.object_getClass(range) != s_rangeClass)
        {
            return null;
        }
        var ivars = (RangeIvars*)UIKit.object_getIndexedIvars(range);
        return Session.Validate(new Utf16Range((int)ivars->Start, (int)ivars->End), ivars->Session);
    }

    private static IosTextInputView? Of(nint self) => s_byHandle.TryGetValue(self, out IosTextInputView? view) ? view : null;

    private static byte Bool(bool value) => value ? (byte)1 : (byte)0;

    // ---- Classes ------------------------------------------------------------------------------------------------

    private static void RegisterClasses()
    {
        if (s_viewClass != 0)
        {
            return;
        }
        string b = UIKit.BoolEncoding;
        nint position = ObjC.AllocateClass("UITextPosition", "GPUITextPosition");
        ObjC.objc_registerClassPair(position);
        s_positionClass = position;

        nint range = ObjC.AllocateClass("UITextRange", "GPUITextRange");
        ObjC.AddMethod(range, "start", (delegate* unmanaged<nint, nint, nint>)&RangeStart, "@@:");
        ObjC.AddMethod(range, "end", (delegate* unmanaged<nint, nint, nint>)&RangeEnd, "@@:");
        ObjC.AddMethod(range, "isEmpty", (delegate* unmanaged<nint, nint, byte>)&RangeIsEmpty, b + "@:");
        ObjC.objc_registerClassPair(range);
        s_rangeClass = range;

        nint rect = ObjC.AllocateClass("UITextSelectionRect", "GPUITextSelectionRect");
        ObjC.AddMethod(rect, "rect", (delegate* unmanaged<nint, nint, CGRect>)&SelectionRect, UIKit.CGRectEncoding + "@:");
        ObjC.AddMethod(rect, "containsStart", (delegate* unmanaged<nint, nint, byte>)&SelectionContainsStart, b + "@:");
        ObjC.AddMethod(rect, "containsEnd", (delegate* unmanaged<nint, nint, byte>)&SelectionContainsEnd, b + "@:");
        ObjC.AddMethod(rect, "isVertical", (delegate* unmanaged<nint, nint, byte>)&SelectionIsVertical, b + "@:");
        ObjC.AddMethod(rect, "writingDirection", (delegate* unmanaged<nint, nint, long>)&SelectionWritingDirection, "q@:");
        ObjC.objc_registerClassPair(rect);
        s_selectionRectClass = rect;

        nint view = ObjC.AllocateClass("UIView", "GPUITextInputView");
        ObjC.AddProtocol(view, "UIKeyInput");
        ObjC.AddProtocol(view, "UITextInputTraits");
        ObjC.AddProtocol(view, "UITextInput");
        ObjC.AddMethod(view, "canBecomeFirstResponder", (delegate* unmanaged<nint, nint, byte>)&CanBecomeFirstResponder, b + "@:");
        ObjC.AddMethod(view, "resignFirstResponder", (delegate* unmanaged<nint, nint, byte>)&ResignFirstResponderImpl, b + "@:");
        ObjC.AddMethod(view, "reconcileTextInput", (delegate* unmanaged<nint, nint, void>)&ReconcileTextInput, "v@:");
        // UIKeyInput
        ObjC.AddMethod(view, "hasText", (delegate* unmanaged<nint, nint, byte>)&HasText, b + "@:");
        ObjC.AddMethod(view, "insertText:", (delegate* unmanaged<nint, nint, nint, void>)&InsertText, "v@:@");
        ObjC.AddMethod(view, "deleteBackward", (delegate* unmanaged<nint, nint, void>)&DeleteBackward, "v@:");
        // UITextInputTraits
        ObjC.AddMethod(view, "keyboardType", (delegate* unmanaged<nint, nint, long>)&KeyboardType, "q@:");
        ObjC.AddMethod(view, "autocorrectionType", (delegate* unmanaged<nint, nint, long>)&AutocorrectionType, "q@:");
        ObjC.AddMethod(view, "autocapitalizationType", (delegate* unmanaged<nint, nint, long>)&AutocapitalizationType, "q@:");
        ObjC.AddMethod(view, "spellCheckingType", (delegate* unmanaged<nint, nint, long>)&SpellCheckingType, "q@:");
        ObjC.AddMethod(view, "inlinePredictionType", (delegate* unmanaged<nint, nint, long>)&InlinePredictionType, "q@:");
        ObjC.AddMethod(view, "returnKeyType", (delegate* unmanaged<nint, nint, long>)&ReturnKeyType, "q@:");
        // UITextInput
        ObjC.AddMethod(view, "textInRange:", (delegate* unmanaged<nint, nint, nint, nint>)&TextInRange, "@@:@");
        ObjC.AddMethod(view, "replaceRange:withText:", (delegate* unmanaged<nint, nint, nint, nint, void>)&ReplaceRange, "v@:@@");
        ObjC.AddMethod(view, "selectedTextRange", (delegate* unmanaged<nint, nint, nint>)&SelectedTextRange, "@@:");
        ObjC.AddMethod(view, "setSelectedTextRange:", (delegate* unmanaged<nint, nint, nint, void>)&SetSelectedTextRange, "v@:@");
        ObjC.AddMethod(view, "markedTextRange", (delegate* unmanaged<nint, nint, nint>)&MarkedTextRange, "@@:");
        ObjC.AddMethod(view, "markedTextStyle", (delegate* unmanaged<nint, nint, nint>)&MarkedTextStyle, "@@:");
        ObjC.AddMethod(view, "setMarkedTextStyle:", (delegate* unmanaged<nint, nint, nint, void>)&SetMarkedTextStyle, "v@:@");
        ObjC.AddMethod(view, "setMarkedText:selectedRange:", (delegate* unmanaged<nint, nint, nint, NSRange, void>)&SetMarkedText, "v@:@" + UIKit.NSRangeEncoding);
        ObjC.AddMethod(view, "unmarkText", (delegate* unmanaged<nint, nint, void>)&UnmarkText, "v@:");
        ObjC.AddMethod(view, "beginningOfDocument", (delegate* unmanaged<nint, nint, nint>)&BeginningOfDocument, "@@:");
        ObjC.AddMethod(view, "endOfDocument", (delegate* unmanaged<nint, nint, nint>)&EndOfDocument, "@@:");
        ObjC.AddMethod(view, "textRangeFromPosition:toPosition:", (delegate* unmanaged<nint, nint, nint, nint, nint>)&TextRangeFromPositions, "@@:@@");
        ObjC.AddMethod(view, "positionFromPosition:offset:", (delegate* unmanaged<nint, nint, nint, long, nint>)&PositionFromPositionOffset, "@@:@q");
        ObjC.AddMethod(view, "positionFromPosition:inDirection:offset:", (delegate* unmanaged<nint, nint, nint, long, long, nint>)&PositionFromPositionInDirection, "@@:@qq");
        ObjC.AddMethod(view, "comparePosition:toPosition:", (delegate* unmanaged<nint, nint, nint, nint, long>)&ComparePositions, "q@:@@");
        ObjC.AddMethod(view, "offsetFromPosition:toPosition:", (delegate* unmanaged<nint, nint, nint, nint, long>)&OffsetFromPosition, "q@:@@");
        ObjC.AddMethod(view, "inputDelegate", (delegate* unmanaged<nint, nint, nint>)&InputDelegate, "@@:");
        ObjC.AddMethod(view, "setInputDelegate:", (delegate* unmanaged<nint, nint, nint, void>)&SetInputDelegate, "v@:@");
        ObjC.AddMethod(view, "tokenizer", (delegate* unmanaged<nint, nint, nint>)&Tokenizer, "@@:");
        ObjC.AddMethod(view, "positionWithinRange:farthestInDirection:", (delegate* unmanaged<nint, nint, nint, long, nint>)&PositionWithinRange, "@@:@q");
        ObjC.AddMethod(view, "characterRangeByExtendingPosition:inDirection:", (delegate* unmanaged<nint, nint, nint, long, nint>)&CharacterRangeByExtending, "@@:@q");
        ObjC.AddMethod(view, "baseWritingDirectionForPosition:inDirection:", (delegate* unmanaged<nint, nint, nint, long, long>)&BaseWritingDirection, "q@:@q");
        ObjC.AddMethod(view, "setBaseWritingDirection:forRange:", (delegate* unmanaged<nint, nint, long, nint, void>)&SetBaseWritingDirection, "v@:q@");
        ObjC.AddMethod(view, "firstRectForRange:", (delegate* unmanaged<nint, nint, nint, CGRect>)&FirstRectForRange, UIKit.CGRectEncoding + "@:@");
        ObjC.AddMethod(view, "caretRectForPosition:", (delegate* unmanaged<nint, nint, nint, CGRect>)&CaretRectForPosition, UIKit.CGRectEncoding + "@:@");
        ObjC.AddMethod(view, "selectionRectsForRange:", (delegate* unmanaged<nint, nint, nint, nint>)&SelectionRectsForRange, "@@:@");
        ObjC.AddMethod(view, "closestPositionToPoint:", (delegate* unmanaged<nint, nint, CGPoint, nint>)&ClosestPositionToPoint, "@@:" + UIKit.CGPointEncoding);
        ObjC.AddMethod(view, "closestPositionToPoint:withinRange:", (delegate* unmanaged<nint, nint, CGPoint, nint, nint>)&ClosestPositionWithinRange, "@@:" + UIKit.CGPointEncoding + "@");
        ObjC.AddMethod(view, "characterRangeAtPoint:", (delegate* unmanaged<nint, nint, CGPoint, nint>)&CharacterRangeAtPoint, "@@:" + UIKit.CGPointEncoding);
        ObjC.AddMethod(view, "textInputView", (delegate* unmanaged<nint, nint, nint>)&TextInputViewImpl, "@@:");
        ObjC.objc_registerClassPair(view);
        s_viewClass = view;
    }

    // ---- GPUITextRange and GPUITextSelectionRect --------------------------------------------------------------

    [UnmanagedCallersOnly]
    private static nint RangeStart(nint self, nint sel)
    {
        var ivars = (RangeIvars*)UIKit.object_getIndexedIvars(self);
        return NewPosition(ivars->Start, ivars->Session);
    }

    [UnmanagedCallersOnly]
    private static nint RangeEnd(nint self, nint sel)
    {
        var ivars = (RangeIvars*)UIKit.object_getIndexedIvars(self);
        return NewPosition(ivars->End, ivars->Session);
    }

    [UnmanagedCallersOnly]
    private static byte RangeIsEmpty(nint self, nint sel)
    {
        var ivars = (RangeIvars*)UIKit.object_getIndexedIvars(self);
        return Bool(ivars->Start == ivars->End);
    }

    [UnmanagedCallersOnly]
    private static CGRect SelectionRect(nint self, nint sel) => ((SelectionRectIvars*)UIKit.object_getIndexedIvars(self))->Rect;

    [UnmanagedCallersOnly]
    private static byte SelectionContainsStart(nint self, nint sel) => ((SelectionRectIvars*)UIKit.object_getIndexedIvars(self))->ContainsStart;

    [UnmanagedCallersOnly]
    private static byte SelectionContainsEnd(nint self, nint sel) => ((SelectionRectIvars*)UIKit.object_getIndexedIvars(self))->ContainsEnd;

    [UnmanagedCallersOnly]
    private static byte SelectionIsVertical(nint self, nint sel) => 0;

    [UnmanagedCallersOnly]
    private static long SelectionWritingDirection(nint self, nint sel) => UIKit.NSWritingDirectionNatural;

    // ---- GPUITextInputView ---------------------------------------------------------------------------------------

    [UnmanagedCallersOnly]
    private static byte CanBecomeFirstResponder(nint self, nint sel) => Bool(Of(self)?.Session.CanBecomeFirstResponder ?? false);

    [UnmanagedCallersOnly]
    private static byte ResignFirstResponderImpl(nint self, nint sel)
    {
        bool wasFirstResponder = ObjC.SendReturnBool(self, "isFirstResponder");
        bool resigned = ObjC.SendSuperReturnBool(self, ObjC.Class("UIView"), "resignFirstResponder");
        Of(self)?.Session.DidResignFirstResponder(wasFirstResponder, resigned);
        return Bool(resigned);
    }

    [UnmanagedCallersOnly]
    private static void ReconcileTextInput(nint self, nint sel) => Of(self)?.Session.Reconcile();

    [UnmanagedCallersOnly]
    private static byte HasText(nint self, nint sel) => Bool(Of(self)?.Session.HasText ?? false);

    [UnmanagedCallersOnly]
    private static void InsertText(nint self, nint sel, nint text)
    {
        if (Of(self) is { } view && UIKit.ManagedString(text) is { } value)
        {
            view.Session.InsertText(value);
        }
    }

    [UnmanagedCallersOnly]
    private static void DeleteBackward(nint self, nint sel) => Of(self)?.Session.DeleteBackward();

    [UnmanagedCallersOnly]
    private static long KeyboardType(nint self, nint sel) => UIKit.UIKeyboardTypeDefault;

    [UnmanagedCallersOnly]
    private static long AutocorrectionType(nint self, nint sel) => Of(self)?.Session.AutocorrectionType ?? UIKit.UITextAutocorrectionTypeNo;

    [UnmanagedCallersOnly]
    private static long AutocapitalizationType(nint self, nint sel) => Of(self)?.Session.AutocapitalizationType ?? UIKit.UITextAutocapitalizationTypeNone;

    [UnmanagedCallersOnly]
    private static long SpellCheckingType(nint self, nint sel) => Of(self)?.Session.SpellCheckingType ?? UIKit.UITextSpellCheckingTypeNo;

    [UnmanagedCallersOnly]
    private static long InlinePredictionType(nint self, nint sel) => Of(self)?.Session.InlinePredictionType ?? UIKit.UITextInlinePredictionTypeNo;

    [UnmanagedCallersOnly]
    private static long ReturnKeyType(nint self, nint sel) => Of(self)?.Session.ReturnKeyType ?? UIKit.UIReturnKeyDefault;

    [UnmanagedCallersOnly]
    private static nint TextInRange(nint self, nint sel, nint range)
    {
        if (Of(self) is not { } view || view.ValidatedRange(range) is not { } r || view.Session.TextInRange(r) is not { } text)
        {
            return 0;
        }
        return UIKit.NSStringFromUtf16(text);
    }

    [UnmanagedCallersOnly]
    private static void ReplaceRange(nint self, nint sel, nint range, nint text)
    {
        if (Of(self) is { } view && view.ValidatedRange(range) is { } r)
        {
            view.Session.ReplaceRange(r, UIKit.ManagedString(text) ?? "");
        }
    }

    [UnmanagedCallersOnly]
    private static nint SelectedTextRange(nint self, nint sel) => Of(self) is { } view ? view.NewRange(view.Session.SelectedRange()) : 0;

    [UnmanagedCallersOnly]
    private static void SetSelectedTextRange(nint self, nint sel, nint range)
    {
        if (Of(self) is { } view && view.ValidatedRange(range) is { } r)
        {
            view.Session.SetSelectedRange(r);
        }
    }

    [UnmanagedCallersOnly]
    private static nint MarkedTextRange(nint self, nint sel) => Of(self) is { } view ? view.NewRange(view.Session.MarkedRange()) : 0;

    [UnmanagedCallersOnly]
    private static nint MarkedTextStyle(nint self, nint sel) => Of(self)?._markedTextStyle ?? 0;

    [UnmanagedCallersOnly]
    private static void SetMarkedTextStyle(nint self, nint sel, nint style)
    {
        if (Of(self) is { } view)
        {
            nint copy = style == 0 ? 0 : ObjC.Send(style, "copy");
            ReleaseIfSet(ref view._markedTextStyle);
            view._markedTextStyle = copy;
        }
    }

    [UnmanagedCallersOnly]
    private static void SetMarkedText(nint self, nint sel, nint text, NSRange selection) =>
        Of(self)?.Session.SetMarkedText(UIKit.ManagedString(text), selection.Location, selection.Length);

    [UnmanagedCallersOnly]
    private static void UnmarkText(nint self, nint sel) => Of(self)?.Session.UnmarkText();

    [UnmanagedCallersOnly]
    private static nint BeginningOfDocument(nint self, nint sel) => Of(self) is { } view ? view.NewPosition(view.Session.BeginningOfDocument) : 0;

    [UnmanagedCallersOnly]
    private static nint EndOfDocument(nint self, nint sel) => Of(self) is { } view ? view.NewPosition(view.Session.EndOfDocument) : 0;

    [UnmanagedCallersOnly]
    private static nint TextRangeFromPositions(nint self, nint sel, nint from, nint to)
    {
        if (Of(self) is not { } view || view.ValidatedOffset(from) is not { } start || view.ValidatedOffset(to) is not { } end)
        {
            return 0;
        }
        return view.NewRange(new Utf16Range(Math.Min(start, end), Math.Max(start, end)));
    }

    [UnmanagedCallersOnly]
    private static nint PositionFromPositionOffset(nint self, nint sel, nint position, long offset) =>
        Of(self) is { } view ? view.PositionFromOffset(position, offset) : 0;

    private nint PositionFromOffset(nint position, long offset) =>
        ValidatedOffset(position) is { } start ? NewPosition(Session.PositionFromOffset(start, offset)) : 0;

    [UnmanagedCallersOnly]
    private static nint PositionFromPositionInDirection(nint self, nint sel, nint position, long direction, long offset)
    {
        if (Of(self) is not { } view || view.ValidatedOffset(position) is not { } start)
        {
            return 0;
        }
        switch (direction)
        {
            case UIKit.UITextLayoutDirectionLeft:
                return offset == long.MinValue ? 0 : view.PositionFromOffset(position, -offset);
            case UIKit.UITextLayoutDirectionRight:
                return view.PositionFromOffset(position, offset);
        }
        // Up and down move by lines from the caret, as Rust does.
        CGRect caret = view.Session.CaretRect(start);
        double sign = direction == UIKit.UITextLayoutDirectionUp ? -1 : 1;
        var target = new CGPoint(caret.Origin.X, caret.Origin.Y + (caret.Size.Height * (0.5 + (sign * offset))));
        return view.NewPosition(view.Session.ClosestPosition(target));
    }

    [UnmanagedCallersOnly]
    private static long ComparePositions(nint self, nint sel, nint position, nint other)
    {
        if (Of(self) is not { } view || view.ValidatedOffset(position) is not { } a || view.ValidatedOffset(other) is not { } b)
        {
            return UIKit.NSOrderedSame;
        }
        return TextInputSession.Compare(a, b);
    }

    [UnmanagedCallersOnly]
    private static long OffsetFromPosition(nint self, nint sel, nint from, nint to)
    {
        if (Of(self) is not { } view || view.ValidatedOffset(from) is not { } start || view.ValidatedOffset(to) is not { } end)
        {
            return 0;
        }
        return (long)end - start;
    }

    [UnmanagedCallersOnly]
    private static nint InputDelegate(nint self, nint sel)
    {
        if (Of(self) is not { } view)
        {
            return 0;
        }
        nint inputDelegate = ObjCWeak.objc_loadWeakRetained(view._inputDelegate);
        return inputDelegate == 0 ? 0 : ObjC.Send(inputDelegate, "autorelease");
    }

    [UnmanagedCallersOnly]
    private static void SetInputDelegate(nint self, nint sel, nint inputDelegate)
    {
        if (Of(self) is { } view)
        {
            ObjCWeak.objc_storeWeak(view._inputDelegate, inputDelegate);
        }
    }

    [UnmanagedCallersOnly]
    private static nint Tokenizer(nint self, nint sel)
    {
        if (Of(self) is not { } view)
        {
            return 0;
        }
        if (view._tokenizer == 0)
        {
            view._tokenizer = ObjC.Send(ObjC.Send(ObjC.Class("UITextInputStringTokenizer"), "alloc"), "initWithTextInput:", self);
        }
        return view._tokenizer;
    }

    [UnmanagedCallersOnly]
    private static nint PositionWithinRange(nint self, nint sel, nint range, long direction) =>
        Of(self) is { } view && view.ValidatedRange(range) is { } r ? view.NewPosition(TextInputSession.Farthest(r, direction)) : 0;

    [UnmanagedCallersOnly]
    private static nint CharacterRangeByExtending(nint self, nint sel, nint position, long direction) =>
        Of(self) is { } view && view.ValidatedOffset(position) is { } offset ? view.NewRange(view.Session.CharacterRangeByExtending(offset, direction)) : 0;

    [UnmanagedCallersOnly]
    private static long BaseWritingDirection(nint self, nint sel, nint position, long direction) => UIKit.NSWritingDirectionNatural;

    [UnmanagedCallersOnly]
    private static void SetBaseWritingDirection(nint self, nint sel, long direction, nint range)
    {
        // GPUI's input handlers can't override a paragraph's writing direction (Rust logs and ignores it).
    }

    [UnmanagedCallersOnly]
    private static CGRect FirstRectForRange(nint self, nint sel, nint range) =>
        Of(self) is { } view && view.ValidatedRange(range) is { } r ? view.Session.FirstRect(r) : default;

    [UnmanagedCallersOnly]
    private static CGRect CaretRectForPosition(nint self, nint sel, nint position) =>
        Of(self) is { } view && view.ValidatedOffset(position) is { } offset ? view.Session.CaretRect(offset) : default;

    [UnmanagedCallersOnly]
    private static nint SelectionRectsForRange(nint self, nint sel, nint range)
    {
        if (Of(self) is not { } view || view.ValidatedRange(range) is not { } r)
        {
            return ObjC.NSArray([]);
        }
        IReadOnlyList<Bounds<Pixels>> bounds = view.Session.SelectionRects(r);
        nint[] rects = new nint[bounds.Count];
        for (int i = 0; i < bounds.Count; i++)
        {
            nint rect = UIKit.class_createInstance(s_selectionRectClass, (nuint)sizeof(SelectionRectIvars));
            var ivars = (SelectionRectIvars*)UIKit.object_getIndexedIvars(rect);
            ivars->Rect = TextInputSession.NativeRect(bounds[i]);
            ivars->ContainsStart = Bool(i == 0);
            ivars->ContainsEnd = Bool(i + 1 == bounds.Count);
            rects[i] = ObjC.Send(rect, "init");
        }
        nint array = ObjC.NSArray(rects);
        foreach (nint rect in rects)
        {
            ObjC.Send(rect, "release");
        }
        return array;
    }

    [UnmanagedCallersOnly]
    private static nint ClosestPositionToPoint(nint self, nint sel, CGPoint point) =>
        Of(self) is { } view ? view.NewPosition(view.Session.ClosestPosition(point)) : 0;

    [UnmanagedCallersOnly]
    private static nint ClosestPositionWithinRange(nint self, nint sel, CGPoint point, nint range) =>
        Of(self) is { } view && view.ValidatedRange(range) is { } r ? view.NewPosition(view.Session.ClosestPositionWithinRange(point, r)) : 0;

    [UnmanagedCallersOnly]
    private static nint CharacterRangeAtPoint(nint self, nint sel, CGPoint point) =>
        Of(self) is { } view ? view.NewRange(view.Session.CharacterRangeAtPoint(point)) : 0;

    /// <summary>GPUI's bounds and hit testing use the rendering view's coordinates, not the hidden responder's 1-point frame.</summary>
    [UnmanagedCallersOnly]
    private static nint TextInputViewImpl(nint self, nint sel)
    {
        nint superview = ObjC.Send(self, "superview");
        return superview != 0 ? superview : self;
    }
}

/// <summary>The Objective-C runtime's weak references (<c>__weak</c>).</summary>
[SupportedOSPlatform("ios")]
internal static unsafe partial class ObjCWeak
{
    private const string Lib = "/usr/lib/libobjc.A.dylib";

    [LibraryImport(Lib)] public static partial nint objc_loadWeakRetained(nint* location);
    [LibraryImport(Lib)] public static partial nint objc_storeWeak(nint* location, nint obj);
    [LibraryImport(Lib)] public static partial void objc_destroyWeak(nint* location);
}
