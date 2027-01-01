using Gpui.Platform.Android.Accessibility;
using Gpui.Platform.Android.Ime;
using Gpui.Platform.Android.Storage;

namespace Gpui.Platform.Android;

/// <summary>The device's display as the activity sees it.</summary>
/// <param name="WidthPixels">The window's width in physical pixels.</param>
/// <param name="HeightPixels">The window's height in physical pixels.</param>
/// <param name="Density">Physical pixels per logical pixel (<c>DisplayMetrics.density</c>: 1 at 160 dpi).</param>
/// <param name="RefreshRate">Frames per second (<c>Display.getRefreshRate</c>).</param>
public readonly record struct AndroidDisplayMetrics(int WidthPixels, int HeightPixels, float Density, float RefreshRate);

/// <summary>A display Android knows (<c>DisplayManager.getDisplays</c>), in physical pixels.</summary>
/// <param name="Id">The display's id (<c>Display.getDisplayId</c>; 0 is the built-in screen).</param>
public readonly record struct AndroidDisplayInfo(int Id, string? Name, int WidthPixels, int HeightPixels, float Density, float RefreshRate);

/// <summary>Insets in physical pixels, as <c>android.graphics.Insets</c> reports them.</summary>
public readonly record struct AndroidInsets(int Left, int Top, int Right, int Bottom)
{
    /// <summary>In logical pixels for a window of <paramref name="density"/>.</summary>
    public Edges<Pixels> ToLogical(float density)
    {
        float scale = density > 0 ? 1 / density : 1;
        return new Edges<Pixels>(Top * scale, Right * scale, Bottom * scale, Left * scale);
    }
}

/// <summary>
/// The display's rounded corners where they touch the window, as radii in physical pixels
/// (<c>WindowInsets.getRoundedCorner</c>, API 31; 0 for a square corner or one the window doesn't reach).
/// </summary>
public readonly record struct AndroidCornerRadii(int TopLeft, int TopRight, int BottomRight, int BottomLeft)
{
    /// <summary>In logical pixels for a window of <paramref name="density"/>.</summary>
    public Corners<Pixels> ToLogical(float density)
    {
        float scale = density > 0 ? 1 / density : 1;
        return new Corners<Pixels>(TopLeft * scale, TopRight * scale, BottomRight * scale, BottomLeft * scale);
    }
}

/// <summary>The primary clip (<c>ClipboardManager.getPrimaryClip</c>): its first item's text and URI, and the description's MIME types.</summary>
public sealed record AndroidClip(string? Text, string? Uri, IReadOnlyList<string> MimeTypes);

/// <summary>
/// What the backend needs from the Android activity that hosts it: the Java side, implemented by
/// <c>Gpui.Platform.Android.Host</c> (the .NET for Android workload) and by a fake in tests. Every member is called on the
/// activity's UI thread, which is GPUI's foreground thread.
/// </summary>
public interface IAndroidHost
{
    /// <summary>Android's API level (<c>Build.VERSION.SDK_INT</c>).</summary>
    int ApiLevel { get; }

    AndroidDisplayMetrics DisplayMetrics { get; }

    /// <summary>The id of the display the activity is on (<c>Activity.getDisplay</c>).</summary>
    int DisplayId => 0;

    /// <summary>Every connected display, the activity's included (<c>DisplayManager.getDisplays</c>).</summary>
    IReadOnlyList<AndroidDisplayInfo> Displays => [];

    /// <summary>Whether the system is in dark mode (<c>Configuration.uiMode</c>).</summary>
    bool IsNightMode { get; }

    /// <summary>The user's font scale (<c>Configuration.fontScale</c>).</summary>
    float FontScale { get; }

    /// <summary>
    /// The device's gesture thresholds (<c>ViewConfiguration</c>: touch slop, double-tap timeout and slop, long-press
    /// timeout, minimum fling velocity) in logical pixels, with <see cref="ScrollPhysics.Android"/>.
    /// </summary>
    GestureTuning GestureTuning { get; }

    /// <summary>Runs <paramref name="callback"/> on the UI thread soon, outside the current callback (<c>Handler.post</c>). Callable from any thread.</summary>
    void Post(Action callback);

    /// <summary>Calls back <see cref="AndroidPlatform.OnVsync"/> at the next vsync (<c>Choreographer.postFrameCallback</c>); repeated calls before it fires coalesce.</summary>
    void RequestVsync();

    /// <summary>Shows or hides the soft keyboard for the GPUI view (<c>InputMethodManager.showSoftInput</c>/<c>hideSoftInputFromWindow</c>).</summary>
    void SetSoftKeyboardVisible(bool visible);

    /// <summary>The text changed under the input method: <c>InputMethodManager.restartInput</c>.</summary>
    void RestartInput();

    /// <summary><c>InputMethodManager.updateSelection</c>; -1 composing offsets for none.</summary>
    void UpdateSelection(int selectionStart, int selectionEnd, int composingStart, int composingEnd);

    /// <summary><c>InputMethodManager.updateExtractedText</c> for a monitoring input method's request <paramref name="token"/>.</summary>
    void UpdateExtractedText(int token, ImeExtractedText text)
    {
    }

    /// <summary><c>InputMethodManager.updateCursorAnchorInfo</c>: where the caret, composition and selected lines are.</summary>
    void UpdateCursorAnchorInfo(ImeCursorAnchor anchor)
    {
    }

    string? ReadClipboardText();

    void WriteClipboardText(string text);

    /// <summary>
/// The display's rounded corners where they touch the window, as radii in physical pixels
/// (<c>WindowInsets.getRoundedCorner</c>, API 31; 0 for a square corner or one the window doesn't reach).
/// </summary>
public readonly record struct AndroidCornerRadii(int TopLeft, int TopRight, int BottomRight, int BottomLeft)
{
    /// <summary>In logical pixels for a window of <paramref name="density"/>.</summary>
    public Corners<Pixels> ToLogical(float density)
    {
        float scale = density > 0 ? 1 / density : 1;
        return new Corners<Pixels>(TopLeft * scale, TopRight * scale, BottomRight * scale, BottomLeft * scale);
    }
}

/// <summary>The primary clip with its URI and MIME types, for images (a <c>content://</c> URI another app offers).</summary>
    AndroidClip? ReadClipboard() => ReadClipboardText() is { } text ? new AndroidClip(text, null, ["text/plain"]) : null;

    /// <summary>
    /// Puts an image on the clipboard: the host keeps <paramref name="bytes"/> in a file its content provider serves and
    /// sets a clip with that URI (and <paramref name="text"/> as the same item's text, if any).
    /// </summary>
    void WriteClipboardImage(byte[] bytes, string mimeType, string? text)
    {
        if (text is not null)
        {
            WriteClipboardText(text);
        }
    }

    /// <summary>Opens a URL with an <c>ACTION_VIEW</c> intent.</summary>
    void OpenUrl(string url);

    /// <summary>Sends the task to the background, as the system's back gesture does for a root activity (<c>moveTaskToBack</c>).</summary>
    void MoveToBack();

    /// <summary>Ends the activity (<c>finish</c>): the app quit.</summary>
    void Finish();

    /// <summary>The GPUI view's top-left corner on the screen in physical pixels (<c>View.getLocationOnScreen</c>).</summary>
    (int X, int Y) ViewLocationOnScreen => (0, 0);

    /// <summary>
    /// Sends an accessibility event sourced at a virtual view of the GPUI view (<c>ViewParent.requestSendAccessibilityEvent</c>),
    /// if an accessibility service is listening.
    /// </summary>
    void SendAccessibilityEvent(AndroidA11yEvent e)
    {
    }

    /// <summary>
    /// Starts the system's document picker for <paramref name="request"/> (<c>startActivityForResult</c> with
    /// <c>ACTION_OPEN_DOCUMENT</c> or <c>ACTION_CREATE_DOCUMENT</c>); the activity hands the result to
    /// <see cref="AndroidPlatform.OnActivityResult"/>. False if nothing handles the intent.
    /// </summary>
    bool StartDocumentRequest(AndroidDocumentRequest request) => false;

    /// <summary>Opens a <c>content://</c> URI for reading, or for writing from the start (<c>ContentResolver</c>, mode <c>"wt"</c>); callable from any thread.</summary>
    Stream? OpenDocument(string uri, bool write) => null;

    /// <summary>A document's display name (<c>OpenableColumns.DISPLAY_NAME</c>); callable from any thread.</summary>
    string? DocumentName(string uri) => null;

    /// <summary>The app's cache directory (<c>Context.getCacheDir</c>).</summary>
    string CacheDirectory => Path.GetTempPath();
}
