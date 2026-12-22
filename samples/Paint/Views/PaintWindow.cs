using System.Numerics;
using GpuiImageFormat = Gpui.ImageFormat;

namespace Gpui.Samples.Paint;

/// <summary>The paint window: titlebar toolbar, tool rail, options and palette bar, canvas and status bar.</summary>
public sealed partial class PaintWindow : IRender<PaintWindow>
{
    private readonly CanvasRenderer _renderer = new();
    private readonly SliderDrag _widthDrag = new();
    private readonly SliderDrag _toleranceDrag = new();
    private readonly SliderDrag _fontDrag = new();
    private readonly List<Subscription> _subscriptions = [];
    /// <summary>Pixels copied in this app, for platforms whose clipboard doesn't carry images.</summary>
    private Bitmap? _clipboard;
    private bool _fitPending = true;
    private string? _notice;
    private int _noticeGeneration;
    private readonly WeakEntity<PaintWindow>? _self;
    private bool _spaceHeld;

    public PaintWindow(Window window, Context<PaintWindow> cx, PaintState? state = null)
    {
        _self = cx.WeakEntity;
        State = state ?? new PaintState();
        State.TextRasterizer ??= new GpuiTextRasterizer(cx.App.TextSystem);
        FocusHandle = cx.FocusHandle();
        TextInput = cx.New<TextField>(_ => new TextField { FocusHandle = cx.FocusHandle(), Placeholder = "Type, then press Return", MaxLength = 120 });
        WidthField = cx.New<TextField>(_ => new TextField { FocusHandle = cx.FocusHandle(), Accepts = char.IsAsciiDigit, MaxLength = 4 });
        HeightField = cx.New<TextField>(_ => new TextField { FocusHandle = cx.FocusHandle(), Accepts = char.IsAsciiDigit, MaxLength = 4 });
        HexField = cx.New<TextField>(_ => new TextField { FocusHandle = cx.FocusHandle(), Accepts = c => char.IsAsciiHexDigit(c) || c == '#', MaxLength = 9 });
        _subscriptions.Add(cx.SubscribeIn<TextField, TextFieldEvent>(HexField, window, (v, field, e, w, c) => v.OnHexField(field, e, w, c)));
        _subscriptions.Add(cx.SubscribeIn<TextField, TextFieldEvent>(TextInput, window, (v, field, e, w, c) => v.OnTextInput(field, e, w, c)));
        _subscriptions.Add(cx.SubscribeIn<TextField, TextFieldEvent>(WidthField, window, (v, _, e, w, c) => v.OnSizeField(e, w, c)));
        _subscriptions.Add(cx.SubscribeIn<TextField, TextFieldEvent>(HeightField, window, (v, _, e, w, c) => v.OnSizeField(e, w, c)));
        _subscriptions.Add(cx.ObserveWindowAppearance(window, (_, _, c) => c.Notify()));
    }

    public PaintState State { get; }

    public FocusHandle FocusHandle { get; }

    public Entity<TextField> TextInput { get; }

    public Entity<TextField> WidthField { get; }

    public Entity<TextField> HeightField { get; }

    public Entity<TextField> HexField { get; }

    public CanvasRenderer Renderer => _renderer;

    /// <summary>A zoom to show the canvas at once it's laid out (<c>--zoom</c> on the command line), around its center.</summary>
    public float? StartZoom { get; set; }

    /// <summary>Whether the canvas size popover is open.</summary>
    public bool SizePopoverOpen { get; private set; }

    /// <summary>The canvas size shown while a resize handle is dragged.</summary>
    public (int Width, int Height)? ResizePreview { get; private set; }

    /// <summary>A short message in the status bar (saved, failed to open, ...).</summary>
    public string? Notice => _notice;

    public static Entity<PaintWindow> Build(Window window, App cx) => Build(window, cx, null);

    public static Entity<PaintWindow> Build(Window window, App cx, PaintState? state) =>
        cx.New<PaintWindow>(c => new PaintWindow(window, c, state));

    // ---- Notices ------------------------------------------------------------------------------

    private void ShowNotice(string message, Context<PaintWindow> cx)
    {
        _notice = message;
        int generation = ++_noticeGeneration;
        cx.Notify();
        _ = cx.Spawn(async (weak, acx) =>
        {
            await acx.Timer(TimeSpan.FromSeconds(4));
            acx.Update(weak, (v, c) =>
            {
                if (v._noticeGeneration == generation)
                {
                    v._notice = null;
                    c.Notify();
                }
            });
        });
    }

    // ---- Tools and colors ---------------------------------------------------------------------

    public void SelectTool(Tool tool, Window window, Context<PaintWindow> cx)
    {
        State.SelectTool(tool);
        AfterEdit(window, cx);
    }

    public void PickColor(ColorSlot slot, PaintColor color, Window window, Context<PaintWindow> cx)
    {
        State.SetColor(slot, color);
        if (State.Text is not null && slot == ColorSlot.Primary)
        {
            State.TextColor = color;
        }
        cx.Notify();
    }

    /// <summary>Keeps focus and the text field in step with the state after an edit.</summary>
    private void AfterEdit(Window window, Context<PaintWindow> cx)
    {
        if (State.Text is null && TextInput.Read(cx.App).FocusHandle.IsFocused(window))
        {
            window.Focus(FocusHandle);
        }
        cx.Notify();
    }

    // ---- Text tool ----------------------------------------------------------------------------

    private void OnTextInput(Entity<TextField> field, TextFieldEvent e, Window window, Context<PaintWindow> cx)
    {
        switch (e)
        {
            case TextFieldEvent.Changed:
                State.SetText(field.Read(cx.App).Content);
                break;
            case TextFieldEvent.Submitted:
                State.CommitText();
                window.Focus(FocusHandle);
                break;
            case TextFieldEvent.Cancelled:
                State.CancelText();
                window.Focus(FocusHandle);
                break;
        }
        cx.Notify();
    }

    /// <summary>A text edit just began: empty the field and give it focus.</summary>
    private void StartTextEdit(Window window, Context<PaintWindow> cx)
    {
        TextInput.Update(cx.App, (field, fcx) => field.SetContent("", fcx));
        window.Focus(TextInput.Read(cx.App).FocusHandle);
    }

    // ---- Canvas size ----------------------------------------------------------------------------

    public void ToggleSizePopover(Window window, Context<PaintWindow> cx)
    {
        SizePopoverOpen = !SizePopoverOpen;
        if (SizePopoverOpen)
        {
            State.CommitPending();
            string w = State.Document.Width.ToString(System.Globalization.CultureInfo.InvariantCulture);
            string h = State.Document.Height.ToString(System.Globalization.CultureInfo.InvariantCulture);
            WidthField.Update(cx.App, (f, c) => f.SetContent(w, c));
            HeightField.Update(cx.App, (f, c) => f.SetContent(h, c));
            window.Focus(WidthField.Read(cx.App).FocusHandle);
        }
        else
        {
            window.Focus(FocusHandle);
        }
        cx.Notify();
    }

    private void OnSizeField(TextFieldEvent e, Window window, Context<PaintWindow> cx)
    {
        switch (e)
        {
            case TextFieldEvent.Submitted:
                ApplyCanvasSize(window, cx);
                break;
            case TextFieldEvent.Cancelled:
                SizePopoverOpen = false;
                window.Focus(FocusHandle);
                cx.Notify();
                break;
            case TextFieldEvent.Changed:
                break;
        }
    }

    public void ApplyCanvasSize(Window window, Context<PaintWindow> cx)
    {
        if (int.TryParse(WidthField.Read(cx.App).Content, out int w) && int.TryParse(HeightField.Read(cx.App).Content, out int h)
            && w is > 0 and <= Document.MaxSide && h is > 0 and <= Document.MaxSide)
        {
            State.ResizeCanvas(w, h);
            SizePopoverOpen = false;
            window.Focus(FocusHandle);
            cx.Notify();
        }
        else
        {
            ShowNotice($"Width and height must be 1–{Document.MaxSide} pixels", cx);
        }
    }

    // ---- Zoom -----------------------------------------------------------------------------------

    private void ZoomAround(float zoom, Vector2 anchor)
    {
        Document doc = State.Document;
        State.Viewport.ZoomTo(zoom, anchor, doc.Width, doc.Height);
    }

    private void ZoomStep(int steps, Context<PaintWindow> cx)
    {
        ZoomAround(State.Viewport.Step(steps), State.Viewport.Center);
        cx.Notify();
    }

    public void ZoomFit(Context<PaintWindow> cx)
    {
        State.Viewport.Fit(State.Document.Width, State.Document.Height);
        cx.Notify();
    }

    public void ZoomActual(Context<PaintWindow> cx)
    {
        State.Viewport.ActualSize(State.Document.Width, State.Document.Height);
        cx.Notify();
    }

    // ---- Clipboard --------------------------------------------------------------------------------

    public void Copy(bool cut, Window window, Context<PaintWindow> cx)
    {
        Bitmap? pixels = cut ? State.CutSelection() : State.CopySelection();
        if (pixels is null)
        {
            return;
        }
        _clipboard = pixels;
        cx.App.WriteToClipboard(ClipboardItem.FromImage(new Image(GpuiImageFormat.Png, ImageCodec.EncodePng(pixels))));
        ShowNotice($"{(cut ? "Cut" : "Copied")} {pixels.Width} × {pixels.Height} px", cx);
        AfterEdit(window, cx);
    }

    public void Paste(Window window, Context<PaintWindow> cx)
    {
        Bitmap? pixels = null;
        ClipboardItem? item = cx.App.ReadFromClipboard();
        if (item?.Image is { } image)
        {
            pixels = ImageCodec.Decode(image.Bytes);
        }
        else if (item is null || item.Text.Length == 0)
        {
            pixels = _clipboard?.Clone();
        }
        if (pixels is null)
        {
            ShowNotice("Nothing to paste: copy an image first", cx);
            return;
        }
        // Paste at the top-left of what's visible.
        Vector2 topLeft = State.Viewport.ToCanvas(Vector2.Zero);
        int x = Math.Clamp((int)MathF.Ceiling(topLeft.X), 0, Math.Max(0, State.Document.Width - 1));
        int y = Math.Clamp((int)MathF.Ceiling(topLeft.Y), 0, Math.Max(0, State.Document.Height - 1));
        State.Paste(pixels, (x, y));
        AfterEdit(window, cx);
    }

    // ---- Files ----------------------------------------------------------------------------------

    /// <summary>Asks before throwing away unsaved changes; completes with whether to go ahead.</summary>
    private async Task<bool> ConfirmDiscard(WeakEntity<PaintWindow> weak, AsyncApp acx, WindowId handle)
    {
        bool modified = false;
        acx.Update(weak, (v, _) => modified = v.State.IsModified);
        if (!modified)
        {
            return true;
        }
        Task<int>? prompt = null;
        acx.Update(app =>
        {
            prompt = app.GetWindow(handle)?.Prompt(
                PromptLevel.Warning, "Discard unsaved changes?", "Your changes to this image will be lost.", [PromptButton.Ok("Discard"), PromptButton.Cancel()]);
        });
        return prompt is not null && await prompt == 0;
    }

    public void NewImage(Window window, Context<PaintWindow> cx)
    {
        WindowId handle = window.Id;
        _ = cx.Spawn(async (weak, acx) =>
        {
            if (!await ConfirmDiscard(weak, acx, handle))
            {
                return;
            }
            acx.Update(weak, (v, c) =>
            {
                v.State.Load(null, null);
                v._fitPending = true;
                c.Notify();
            });
        });
    }

    public void Open(Window window, Context<PaintWindow> cx)
    {
        WindowId handle = window.Id;
        _ = cx.Spawn(async (weak, acx) =>
        {
            if (!await ConfirmDiscard(weak, acx, handle))
            {
                return;
            }
            IReadOnlyList<string>? paths;
            try
            {
                paths = await acx.Update(app => app.PromptForPaths(new PathPromptOptions(Files: true, Directories: false, Multiple: false, Prompt: "Open")));
            }
            catch (Exception ex) when (ex is NotSupportedException or InvalidOperationException or PlatformNotSupportedException)
            {
                acx.Update(weak, (v, c) => v.ShowNotice("No file dialog on this system: pass an image path on the command line", c));
                return;
            }
            if (paths is { Count: > 0 })
            {
                await LoadFile(weak, acx, paths[0]);
            }
        });
    }

    /// <summary>Reads and decodes an image file in the background and opens it.</summary>
    public static async Task LoadFile(WeakEntity<PaintWindow> weak, AsyncApp acx, string path)
    {
        Bitmap? bitmap = null;
        string? error = null;
        await acx.BackgroundExecutor.Spawn(() =>
        {
            try
            {
                byte[] data = File.ReadAllBytes(path);
                bitmap = ImageCodec.Decode(data);
                error = bitmap is null ? $"Couldn't open {Path.GetFileName(path)}: not a supported image (or over {Document.MaxSide} px)" : null;
            }
            catch (IOException ex)
            {
                error = $"Couldn't open {Path.GetFileName(path)}: {ex.Message}";
            }
            catch (UnauthorizedAccessException ex)
            {
                error = $"Couldn't open {Path.GetFileName(path)}: {ex.Message}";
            }
            return Task.CompletedTask;
        });
        acx.Update(weak, (v, c) =>
        {
            if (bitmap is not null)
            {
                bool png = Path.GetExtension(path).Equals(".png", StringComparison.OrdinalIgnoreCase);
                v.State.Load(bitmap, png ? path : Path.ChangeExtension(path, ".png"));
                if (!png)
                {
                    // Saving writes PNG next to the original rather than over it.
                    v.State.SavedVersion = -1;
                }
                v._fitPending = true;
                c.Notify();
            }
            else if (error is not null)
            {
                v.ShowNotice(error, c);
            }
        });
    }

    public void Save(bool saveAs, Window window, Context<PaintWindow> cx)
    {
        State.CommitPending();
        string? path = saveAs ? null : State.FilePath;
        Bitmap snapshot = State.Document.Pixels.Clone();
        long version = State.Document.Version;
        string suggested = State.FilePath is { } current ? Path.GetFileName(current) : "Untitled.png";
        string directory = State.FilePath is { } existing ? Path.GetDirectoryName(existing) ?? "." : Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);
        if (string.IsNullOrEmpty(directory) || !Directory.Exists(directory))
        {
            directory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        }
        cx.Notify();
        _ = cx.Spawn(async (weak, acx) =>
        {
            if (path is null)
            {
                try
                {
                    path = await acx.Update(app => app.PromptForNewPath(directory, suggested));
                }
                catch (Exception ex) when (ex is NotSupportedException or InvalidOperationException or PlatformNotSupportedException)
                {
                    acx.Update(weak, (v, c) => v.ShowNotice("No file dialog on this system", c));
                    return;
                }
                if (path is null)
                {
                    return;
                }
                if (!Path.HasExtension(path))
                {
                    path += ".png";
                }
            }
            string target = path;
            string? error = null;
            await acx.BackgroundExecutor.Spawn(() =>
            {
                try
                {
                    File.WriteAllBytes(target, ImageCodec.EncodePng(snapshot));
                }
                catch (IOException ex)
                {
                    error = ex.Message;
                }
                catch (UnauthorizedAccessException ex)
                {
                    error = ex.Message;
                }
                return Task.CompletedTask;
            });
            acx.Update(weak, (v, c) =>
            {
                if (error is null)
                {
                    v.State.FilePath = target;
                    v.State.SavedVersion = version;
                    v.ShowNotice($"Saved {Path.GetFileName(target)}", c);
                }
                else
                {
                    v.ShowNotice($"Couldn't save: {error}", c);
                }
            });
        });
    }

    // ---- Undo, escape ------------------------------------------------------------------------------

    public void UndoStep(Window window, Context<PaintWindow> cx)
    {
        State.Undo();
        AfterEdit(window, cx);
    }

    public void RedoStep(Window window, Context<PaintWindow> cx)
    {
        State.Redo();
        AfterEdit(window, cx);
    }

    private void Escape(Window window, Context<PaintWindow> cx)
    {
        if (SizePopoverOpen)
        {
            SizePopoverOpen = false;
        }
        else if (State.IsDragging)
        {
            State.CancelDrag();
        }
        else if (State.Text is not null)
        {
            State.CancelText();
        }
        else
        {
            State.Deselect();
        }
        AfterEdit(window, cx);
    }
}
