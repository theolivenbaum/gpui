using Android.Text;
using Android.Views;
using Android.Views.InputMethods;
using Gpui.Platform.Android.Ime;
using Gpui.Platform.Android.Input;

namespace Gpui.Platform.Android.Host;

/// <summary>
/// The input method's connection to a focused GPUI text input. Every call works on the platform's
/// <see cref="ImeSession"/>: queries read its mirror of the text around the selection, edits change the mirror at once and
/// are queued for GPUI's input handler (see <see cref="ImeSession"/> for why).
/// </summary>
internal sealed class GpuiInputConnection(GpuiSurfaceView view, ImeSession session) : BaseInputConnection(view, true), IInputConnection
{
    public override bool BeginBatchEdit()
    {
        session.BeginBatchEdit();
        return true;
    }

    public override bool EndBatchEdit()
    {
        session.EndBatchEdit();
        return true;
    }

    public override bool CommitText(Java.Lang.ICharSequence? text, int newCursorPosition)
    {
        session.CommitText(text?.ToString() ?? "", newCursorPosition);
        return true;
    }

    public override bool SetComposingText(Java.Lang.ICharSequence? text, int newCursorPosition)
    {
        session.SetComposingText(text?.ToString() ?? "", newCursorPosition);
        return true;
    }

    public override bool SetComposingRegion(int start, int end)
    {
        session.SetComposingRegion(start, end);
        return true;
    }

    public override bool FinishComposingText()
    {
        session.FinishComposingText();
        return true;
    }

    public override bool DeleteSurroundingText(int beforeLength, int afterLength)
    {
        session.DeleteSurroundingText(beforeLength, afterLength);
        return true;
    }

    public override bool DeleteSurroundingTextInCodePoints(int beforeLength, int afterLength)
    {
        session.DeleteSurroundingTextInCodePoints(beforeLength, afterLength);
        return true;
    }

    public override bool SetSelection(int start, int end)
    {
        session.SetSelection(start, end);
        return true;
    }

    public override Java.Lang.ICharSequence? GetTextBeforeCursorFormatted(int n, [global::Android.Runtime.GeneratedEnum] GetTextFlags flags) =>
        new Java.Lang.String(session.TextBeforeCursor(n));

    public override Java.Lang.ICharSequence? GetTextAfterCursorFormatted(int n, [global::Android.Runtime.GeneratedEnum] GetTextFlags flags) =>
        new Java.Lang.String(session.TextAfterCursor(n));

    public override Java.Lang.ICharSequence? GetSelectedTextFormatted([global::Android.Runtime.GeneratedEnum] GetTextFlags flags) =>
        session.SelectedText() is { } selected ? new Java.Lang.String(selected) : null;

    public override ExtractedText? GetExtractedText(ExtractedTextRequest? request, [global::Android.Runtime.GeneratedEnum] GetTextFlags flags)
    {
        // GET_EXTRACTED_TEXT_MONITOR shares its bit with GET_TEXT_WITH_STYLES, which the binding's enum names.
        bool monitor = ((int)flags & (int)TextExtractFlags.Monitor) != 0;
        return ToJava(session.GetExtractedText(request?.Token ?? 0, monitor), IsMultiLine);
    }

    /// <summary>Whether the focused field takes several lines (its <c>EditorInfo</c> says so).</summary>
    internal static bool IsMultiLine => AndroidPlatform.Current is { } platform
        && (EditorAttributes.For(platform.TextInputConfiguration).InputType & EditorAttributes.FlagMultiLine) != 0;

    internal static ExtractedText ToJava(ImeExtractedText text, bool multiLine) => new()
    {
        Text = new Java.Lang.String(text.Text),
        StartOffset = text.StartOffset,
        SelectionStart = text.SelectionStart,
        SelectionEnd = text.SelectionEnd,
        PartialStartOffset = -1,
        PartialEndOffset = -1,
        Flags = multiLine ? 0 : ExtractedTextFlags.SingleLine,
    };

    /// <summary>Immediate and monitored cursor anchors (<c>updateCursorAnchorInfo</c>) for floating keyboards and handwriting.</summary>
    public override bool RequestCursorUpdates(int cursorUpdateMode) =>
        session.RequestCursorUpdates((ImeCursorUpdates)(cursorUpdateMode & (int)(ImeCursorUpdates.Immediate | ImeCursorUpdates.Monitor)));

    /// <summary>API 33's form with filters (whose interface default answers false): every part is sent whatever the filter.</summary>
    [global::System.Runtime.Versioning.SupportedOSPlatform("android33.0")]
    public bool RequestCursorUpdates(int cursorUpdateMode, int cursorUpdateFilter) => RequestCursorUpdates(cursorUpdateMode);

    public override CapitalizationMode GetCursorCapsMode([global::Android.Runtime.GeneratedEnum] CapitalizationMode reqModes)
    {
        string before = session.TextBeforeCursor(ImeSession.WindowRadius);
        return (CapitalizationMode)TextUtils.GetCapsMode(before, before.Length, reqModes);
    }

    public override bool SendKeyEvent(KeyEvent? e)
    {
        if (e is null)
        {
            return false;
        }
        bool down = e.Action == KeyEventActions.Down;
        if (e.Action is not (KeyEventActions.Down or KeyEventActions.Up))
        {
            return false;
        }
        return GpuiSurfaceView.Forward(e, down);
    }

    /// <summary>The input method's action key (done, go, search, …): enter, until the core says what the field wants.</summary>
    public override bool PerformEditorAction([global::Android.Runtime.GeneratedEnum] ImeAction actionCode)
    {
        if (AndroidPlatform.Current is not { } platform)
        {
            return false;
        }
        platform.OnKey(true, AndroidKeyCode.Enter, AndroidMetaState.None, '\n', '\n', 0);
        platform.OnKey(false, AndroidKeyCode.Enter, AndroidMetaState.None, '\n', '\n', 0);
        return true;
    }

    /// <summary>The input method's select all, cut, copy and paste: the shortcuts GPUI binds for them.</summary>
    public override bool PerformContextMenuAction(int id)
    {
        if (AndroidPlatform.Current is not { } platform)
        {
            return false;
        }
        int key = id switch
        {
            global::Android.Resource.Id.SelectAll => 'a',
            global::Android.Resource.Id.Cut => 'x',
            global::Android.Resource.Id.Copy => 'c',
            global::Android.Resource.Id.Paste => 'v',
            _ => 0,
        };
        if (key == 0)
        {
            return false;
        }
        int keyCode = AndroidKeyCode.A + (key - 'a');
        platform.OnKey(true, keyCode, AndroidMetaState.Ctrl, 0, key, 0);
        platform.OnKey(false, keyCode, AndroidMetaState.Ctrl, 0, key, 0);
        return true;
    }
}
