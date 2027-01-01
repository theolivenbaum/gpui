using Android.App;
using Android.Content;
using Android.Content.Res;
using Android.OS;
using Android.Views;
using Android.Views.InputMethods;

namespace Gpui.Platform.Android.Host;

/// <summary>
/// <see cref="IAndroidHost"/> for a <see cref="GpuiActivity"/>: its looper (a <see cref="Handler"/>), the
/// <see cref="Choreographer"/>, the input method manager, the clipboard and intents.
/// </summary>
internal sealed class ActivityHost : Java.Lang.Object, IAndroidHost, Choreographer.IFrameCallback, global::Android.Hardware.Display.DisplayManager.IDisplayListener
{
    private readonly Activity _activity;
    private readonly GpuiSurfaceView _view;
    private readonly Handler _handler = new(Looper.MainLooper!);
    // One Java runnable per callback, reused: the platform posts the same few callbacks every frame.
    private readonly Dictionary<Action, Java.Lang.IRunnable> _runnables = new(ReferenceEqualityComparer.Instance);
    private readonly Lock _runnablesLock = new();
    private bool _frameCallbackPosted;

    public ActivityHost(Activity activity, GpuiSurfaceView view)
    {
        _activity = activity;
        _view = view;
        DisplayManager?.RegisterDisplayListener(this, _handler);
    }

    /// <summary>The activity is being destroyed: stop listening.</summary>
    public void Detach() => DisplayManager?.UnregisterDisplayListener(this);

    // ---- Displays -----------------------------------------------------------------------------------------------

    private global::Android.Hardware.Display.DisplayManager? DisplayManager =>
        (global::Android.Hardware.Display.DisplayManager?)_activity.GetSystemService(Context.DisplayService);

    private global::Android.Views.Display? ActivityDisplay => OperatingSystem.IsAndroidVersionAtLeast(30)
        ? _activity.Display
#pragma warning disable CA1422 // The pre-API 30 way, used only there.
        : _activity.WindowManager?.DefaultDisplay;
#pragma warning restore CA1422

    public int DisplayId => ActivityDisplay?.DisplayId ?? 0;

    public IReadOnlyList<AndroidDisplayInfo> Displays
    {
        get
        {
            global::Android.Views.Display[] displays = DisplayManager?.GetDisplays() ?? [];
            var infos = new List<AndroidDisplayInfo>(displays.Length);
            foreach (global::Android.Views.Display display in displays)
            {
                var metrics = new global::Android.Util.DisplayMetrics();
#pragma warning disable CA1422 // getRealMetrics is deprecated on API 31+ for the activity's own display; other displays have no window metrics.
                display.GetRealMetrics(metrics);
#pragma warning restore CA1422
                infos.Add(new AndroidDisplayInfo(display.DisplayId, display.Name, metrics.WidthPixels, metrics.HeightPixels, metrics.Density, display.RefreshRate));
            }
            return infos;
        }
    }

    public void OnDisplayAdded(int displayId) => AndroidPlatform.Current?.OnDisplaysChanged();

    public void OnDisplayChanged(int displayId) => AndroidPlatform.Current?.OnDisplaysChanged();

    public void OnDisplayRemoved(int displayId) => AndroidPlatform.Current?.OnDisplaysChanged();

    public int ApiLevel => (int)Build.VERSION.SdkInt;

    public AndroidDisplayMetrics DisplayMetrics
    {
        get
        {
            global::Android.Util.DisplayMetrics metrics = _activity.Resources!.DisplayMetrics!;
            int width = _view.Width > 0 ? _view.Width : metrics.WidthPixels;
            int height = _view.Height > 0 ? _view.Height : metrics.HeightPixels;
            float refresh = (OperatingSystem.IsAndroidVersionAtLeast(30) ? _activity.Display?.RefreshRate : null) ?? 60f;
            return new AndroidDisplayMetrics(width, height, metrics.Density, refresh);
        }
    }

    public bool IsNightMode => (_activity.Resources!.Configuration!.UiMode & UiMode.NightMask) == UiMode.NightYes;

    public float FontScale => _activity.Resources!.Configuration!.FontScale;

    public GestureTuning GestureTuning
    {
        get
        {
            ViewConfiguration configuration = ViewConfiguration.Get(_activity)!;
            float density = _activity.Resources!.DisplayMetrics!.Density;
            return new GestureTuning(
                configuration.ScaledTouchSlop / density,
                TimeSpan.FromMilliseconds(ViewConfiguration.DoubleTapTimeout),
                configuration.ScaledDoubleTapSlop / density,
                TimeSpan.FromMilliseconds(ViewConfiguration.LongPressTimeout),
                ScrollPhysics.Android,
                configuration.ScaledMinimumFlingVelocity / density);
        }
    }

    public void Post(Action callback) => _handler.Post(Runnable(callback));

    public void RequestVsync()
    {
        if (!_frameCallbackPosted)
        {
            _frameCallbackPosted = true;
            Choreographer.Instance!.PostFrameCallback(this);
        }
    }

    public void DoFrame(long frameTimeNanos)
    {
        _frameCallbackPosted = false;
        AndroidPlatform.Current?.OnVsync();
    }

    private InputMethodManager? InputMethods => (InputMethodManager?)_activity.GetSystemService(Context.InputMethodService);

    public void SetSoftKeyboardVisible(bool visible)
    {
        if (visible)
        {
            _view.RequestFocus();
            InputMethods?.ShowSoftInput(_view, ShowFlags.Implicit);
        }
        else
        {
            InputMethods?.HideSoftInputFromWindow(_view.WindowToken, HideSoftInputFlags.None);
        }
    }

    public void RestartInput() => InputMethods?.RestartInput(_view);

    public void UpdateSelection(int selectionStart, int selectionEnd, int composingStart, int composingEnd) =>
        InputMethods?.UpdateSelection(_view, selectionStart, selectionEnd, composingStart, composingEnd);

    public void UpdateExtractedText(int token, Gpui.Platform.Android.Ime.ImeExtractedText text) =>
        InputMethods?.UpdateExtractedText(_view, token, GpuiInputConnection.ToJava(text, GpuiInputConnection.IsMultiLine));

    private readonly global::Android.Graphics.Matrix _anchorMatrix = new();

    public void UpdateCursorAnchorInfo(Gpui.Platform.Android.Ime.ImeCursorAnchor anchor)
    {
        if (InputMethods is not { } inputMethods)
        {
            return;
        }
        var builder = new CursorAnchorInfo.Builder();
        builder.SetSelectionRange(anchor.SelectionStart, anchor.SelectionEnd);
        if (anchor.ComposingText is { } composing)
        {
            builder.SetComposingText(anchor.ComposingStart, composing);
        }
        if (anchor.InsertionMarker is { } marker)
        {
            builder.SetInsertionMarkerLocation(marker.X, marker.Top, marker.Baseline, marker.Bottom, CursorAnchorFlags.HasVisibleRegion);
        }
        foreach ((int index, Gpui.Platform.Android.Ime.AndroidRectF bounds) in anchor.Characters)
        {
            builder.AddCharacterBounds(index, bounds.Left, bounds.Top, bounds.Right, bounds.Bottom, CursorAnchorFlags.HasVisibleRegion);
        }
        if (OperatingSystem.IsAndroidVersionAtLeast(34))
        {
            foreach (Gpui.Platform.Android.Ime.AndroidRectF line in anchor.VisibleLines)
            {
                builder.AddVisibleLineBounds(line.Left, line.Top, line.Right, line.Bottom);
            }
        }
        _anchorMatrix.SetTranslate(anchor.ViewOrigin.X, anchor.ViewOrigin.Y);
        builder.SetMatrix(_anchorMatrix);
        inputMethods.UpdateCursorAnchorInfo(_view, builder.Build());
    }

    private ClipboardManager? Clipboard => (ClipboardManager?)_activity.GetSystemService(Context.ClipboardService);

    public string? ReadClipboardText() => ReadClipboard()?.Text;

    public AndroidClip? ReadClipboard()
    {
        ClipData? clip = Clipboard?.PrimaryClip;
        if (clip is null || clip.ItemCount == 0 || clip.GetItemAt(0) is not { } item)
        {
            return null;
        }
        var mimeTypes = new List<string>();
        if (clip.Description is { } description)
        {
            for (int i = 0; i < description.MimeTypeCount; i++)
            {
                if (description.GetMimeType(i) is { } mime)
                {
                    mimeTypes.Add(mime);
                }
            }
        }
        string? uri = item.Uri?.ToString();
        if (item.Uri is { } contentUri && _activity.ContentResolver?.GetType(contentUri) is { } resolved && !mimeTypes.Contains(resolved))
        {
            // The provider's own type is the most precise (descriptions may say image/*).
            mimeTypes.Insert(0, resolved);
        }
        bool image = mimeTypes.Any(m => m.StartsWith("image/", StringComparison.OrdinalIgnoreCase));
        // A URI-only item that isn't an image reads as the URI (as TextView pastes it).
        string? text = item.Text?.ToString() ?? (image ? null : item.CoerceToText(_activity)?.ToString());
        return new AndroidClip(text, uri, mimeTypes);
    }

    public void WriteClipboardText(string text)
    {
        if (Clipboard is { } clipboard)
        {
            clipboard.PrimaryClip = ClipData.NewPlainText("text", text);
        }
    }

    private int _clipboardImages;

    public void WriteClipboardImage(byte[] bytes, string mimeType, string? text)
    {
        if (Clipboard is not { } clipboard)
        {
            return;
        }
        string directory = GpuiClipboardProvider.Directory(_activity);
        System.IO.Directory.CreateDirectory(directory);
        foreach (string old in System.IO.Directory.EnumerateFiles(directory))
        {
            File.Delete(old);
        }
        // A new name each time: apps that read the previous clip see it gone, not replaced.
        string name = $"clip-{System.Environment.ProcessId}-{++_clipboardImages}.{GpuiClipboardProvider.ExtensionFor(mimeType)}";
        File.WriteAllBytes(Path.Combine(directory, name), bytes);
        global::Android.Net.Uri uri = global::Android.Net.Uri.Parse($"content://{GpuiClipboardProvider.Authority(_activity)}/{name}")!;
        string[] types = text is null ? [mimeType] : [mimeType, ClipDescription.MimetypeTextPlain];
        var item = new ClipData.Item(text is null ? null : new Java.Lang.String(text), null, uri);
        clipboard.PrimaryClip = new ClipData(new ClipDescription("image", types), item);
    }

    public void OpenUrl(string url)
    {
        try
        {
            _activity.StartActivity(new Intent(Intent.ActionView, global::Android.Net.Uri.Parse(url)));
        }
        catch (ActivityNotFoundException e)
        {
            Console.Error.WriteLine($"gpui: nothing opens {url}: {e.Message}");
        }
    }

    public void MoveToBack() => _activity.MoveTaskToBack(true);

    public void Finish() => _activity.Finish();

    private readonly int[] _location = new int[2];

    public (int X, int Y) ViewLocationOnScreen
    {
        get
        {
            _view.GetLocationOnScreen(_location);
            return (_location[0], _location[1]);
        }
    }

    public void SendAccessibilityEvent(Accessibility.AndroidA11yEvent e) => GpuiAccessibilityNodeProvider.Send(_view, e);

    // ---- Documents (Storage Access Framework) -------------------------------------------------------------------

    public bool StartDocumentRequest(Storage.AndroidDocumentRequest request)
    {
        var intent = new Intent(request.Create ? Intent.ActionCreateDocument : Intent.ActionOpenDocument);
        intent.AddCategory(Intent.CategoryOpenable);
        intent.SetType(request.MimeType);
        if (request.Create && request.SuggestedName is { } name)
        {
            intent.PutExtra(Intent.ExtraTitle, name);
        }
        if (request.Multiple)
        {
            intent.PutExtra(Intent.ExtraAllowMultiple, true);
        }
        try
        {
            _activity.StartActivityForResult(intent, request.RequestCode);
            return true;
        }
        catch (ActivityNotFoundException e)
        {
            Console.Error.WriteLine($"gpui: no document picker: {e.Message}");
            return false;
        }
    }

    public Stream? OpenDocument(string uri, bool write)
    {
        ContentResolver resolver = _activity.ContentResolver!;
        global::Android.Net.Uri parsed = global::Android.Net.Uri.Parse(uri)!;
        try
        {
            return write ? resolver.OpenOutputStream(parsed, "wt") : resolver.OpenInputStream(parsed);
        }
        catch (Java.IO.FileNotFoundException e)
        {
            Console.Error.WriteLine($"gpui: can't open {uri}: {e.Message}");
            return null;
        }
        catch (Java.Lang.SecurityException e)
        {
            Console.Error.WriteLine($"gpui: not allowed to open {uri}: {e.Message}");
            return null;
        }
    }

    public string? DocumentName(string uri)
    {
        try
        {
            using global::Android.Database.ICursor? cursor = _activity.ContentResolver!.Query(global::Android.Net.Uri.Parse(uri)!,
                [global::Android.Provider.IOpenableColumns.DisplayName], null, null, null);
            return cursor is not null && cursor.MoveToFirst() && !cursor.IsNull(0) ? cursor.GetString(0) : null;
        }
        catch (Java.Lang.Exception e)
        {
            Console.Error.WriteLine($"gpui: no name for {uri}: {e.Message}");
            return null;
        }
    }

    public string CacheDirectory => _activity.CacheDir!.AbsolutePath;

    private Java.Lang.IRunnable Runnable(Action callback)
    {
        lock (_runnablesLock)
        {
            if (!_runnables.TryGetValue(callback, out Java.Lang.IRunnable? runnable))
            {
                _runnables[callback] = runnable = new Java.Lang.Runnable(callback);
            }
            return runnable;
        }
    }
}
