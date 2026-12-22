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
        TextInput = TextField.Create(cx.App, "Type, then press Return", chrome: TextFieldChrome.Box);
        WidthField = TextField.Create(cx.App);
        HeightField = TextField.Create(cx.App);
        HexField = TextField.Create(cx.App);
        _subscriptions.Add(cx.SubscribeIn<TextField, TextFieldChanged>(HexField, window, (v, field, _, w, c) => v.OnHexChanged(field, w, c)));
        _subscriptions.Add(cx.SubscribeIn<TextField, TextFieldSubmitted>(HexField, window, (v, field, _, w, c) =>
        {
            v.OnHexChanged(field, w, c);
            v.ClosePicker(w, c);
        }));
        _subscriptions.Add(cx.SubscribeIn<TextField, TextFieldCancelled>(HexField, window, (v, _, _, w, c) => v.ClosePicker(w, c)));
        _subscriptions.Add(cx.SubscribeIn<TextField, TextFieldChanged>(TextInput, window, (v, field, e, w, c) =>
        {
            if (e.Text.Length > MaxTextLength)
            {
                field.Update(c.App, (f, fc) => f.SetText(e.Text[..MaxTextLength], fc));
            }
            v.State.SetText(field.Read(c.App).Content);
            c.Notify();
        }));
        _subscriptions.Add(cx.SubscribeIn<TextField, TextFieldSubmitted>(TextInput, window, (v, _, _, w, c) =>
        {
            v.State.CommitText();
            w.Focus(v.FocusHandle);
            c.Notify();
        }));
        _subscriptions.Add(cx.SubscribeIn<TextField, TextFieldCancelled>(TextInput, window, (v, _, _, w, c) =>
        {
            v.State.CancelText();
            w.Focus(v.FocusHandle);
            c.Notify();
        }));
        foreach (Entity<TextField> sizeField in (ReadOnlySpan<Entity<TextField>>)[WidthField, HeightField])
        {
            _subscriptions.Add(cx.SubscribeIn<TextField, TextFieldChanged>(sizeField, window, (_, field, e, _, c) => KeepOnly(field, e.Text, char.IsAsciiDigit, 4, c.App)));
            _subscriptions.Add(cx.SubscribeIn<TextField, TextFieldSubmitted>(sizeField, window, (v, _, _, w, c) => v.ApplyCanvasSize(w, c)));
            _subscriptions.Add(cx.SubscribeIn<TextField, TextFieldCancelled>(sizeField, window, (v, _, _, w, c) =>
            {
                v.SizePopoverOpen = false;
                w.Focus(v.FocusHandle);
                c.Notify();
            }));
        }
        _subscriptions.Add(cx.ObserveWindowAppearance(window, (_, _, c) => c.Notify()));
        _subscriptions.Add(cx.ObserveWindowActivation(window, (_, _, c) => c.Notify()));
        WeakEntity<PaintWindow> weak = cx.WeakEntity;
        window.OnWindowShouldClose((w, app) =>
        {
            bool close = true;
            weak.Update(app, (v, c) => close = v.ShouldClose(w, c));
            return close;
        });
    }

    private const int MaxTextLength = 120;

    /// <summary>Drops characters a numeric or hex field doesn't take (the shared field accepts any text).</summary>
    private static void KeepOnly(Entity<TextField> field, string text, Func<char, bool> accepts, int maxLength, App app)
    {
        string kept = new([.. text.Where(accepts).Take(maxLength)]);
        if (kept != text)
        {
            field.Update(app, (f, fc) => f.SetText(kept, fc));
        }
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

    /// <summary>A text edit just began: empty the field and give it focus.</summary>
    private void StartTextEdit(Window window, Context<PaintWindow> cx)
    {
        TextInput.Update(cx.App, (field, fcx) => field.SetText("", fcx));
        window.Focus(TextInput.Read(cx.App).FocusHandle);
    }

    // ---- Canvas size ----------------------------------------------------------------------------

    public void ToggleSizePopover(Window window, Context<PaintWindow> cx)
    {
        SizePopoverOpen = !SizePopoverOpen;
        if (SizePopoverOpen)
        {
            OpenMenu = null;
            PickerSlot = null;
            State.CommitPending();
            string w = State.Document.Width.ToString(System.Globalization.CultureInfo.InvariantCulture);
            string h = State.Document.Height.ToString(System.Globalization.CultureInfo.InvariantCulture);
            WidthField.Update(cx.App, (f, c) => f.SetText(w, null, c));
            HeightField.Update(cx.App, (f, c) => f.SetText(h, null, c));
            window.Focus(WidthField.Read(cx.App).FocusHandle);
        }
        else
        {
            window.Focus(FocusHandle);
        }
        cx.Notify();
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

    public void Save(bool saveAs, Window window, Context<PaintWindow> cx) => _ = cx.Spawn((weak, acx) => SaveAsync(weak, acx, saveAs));

    /// <summary>
    /// Saves as PNG: to the document's file, or (Save As, or untitled) where the save dialog says. Completes with
    /// whether it was saved (false when the dialog was cancelled or writing failed).
    /// </summary>
    public static async Task<bool> SaveAsync(WeakEntity<PaintWindow> weak, AsyncApp acx, bool saveAs)
    {
        string? path = null;
        Bitmap? snapshot = null;
        long version = 0;
        string suggested = "Untitled.png";
        string directory = "";
        acx.Update(weak, (v, c) =>
        {
            v.State.CommitPending();
            path = saveAs ? null : v.State.FilePath;
            snapshot = v.State.Document.Pixels.Clone();
            version = v.State.Document.Version;
            suggested = v.State.FilePath is { } current ? Path.GetFileName(current) : "Untitled.png";
            directory = v.State.FilePath is { } existing ? Path.GetDirectoryName(existing) ?? "." : Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);
            if (string.IsNullOrEmpty(directory) || !Directory.Exists(directory))
            {
                directory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            }
            c.Notify();
        });
        if (snapshot is null)
        {
            return false;
        }
        if (path is null)
        {
            try
            {
                path = await acx.Update(app => app.PromptForNewPath(directory, suggested));
            }
            catch (Exception ex) when (ex is NotSupportedException or InvalidOperationException or PlatformNotSupportedException)
            {
                acx.Update(weak, (v, c) => v.ShowNotice("No file dialog on this system", c));
                return false;
            }
            if (path is null)
            {
                return false;
            }
            if (!Path.HasExtension(path))
            {
                path += ".png";
            }
        }
        string target = path;
        Bitmap pixels = snapshot;
        string? error = null;
        await acx.BackgroundExecutor.Spawn(() =>
        {
            try
            {
                File.WriteAllBytes(target, ImageCodec.EncodePng(pixels));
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
        return error is null;
    }

    /// <summary>Shows a state for screenshots (<c>--state</c>).</summary>
    public void ShowState(string state, Window window, Context<PaintWindow> cx)
    {
        switch (state)
        {
            case "picker":
                OpenColorPicker(ColorSlot.Primary, window, cx);
                break;
            case "size":
                ToggleSizePopover(window, cx);
                break;
            case "menu":
                ToggleMenu(Theme.For(window).IsWindows ? PaintMenu.File : PaintMenu.Rotate, cx);
                break;
            case "rotate":
                ToggleMenu(PaintMenu.Rotate, cx);
                break;
            case "close":
                RequestClose(window, cx);
                break;
        }
    }

    /// <summary>Closes the window as its close button would: asking to save unsaved changes first.</summary>
    public void RequestClose(Window window, Context<PaintWindow> cx)
    {
        if (ShouldClose(window, cx))
        {
            window.Close();
        }
    }

    // ---- Closing ---------------------------------------------------------------------------------

    private bool _closeConfirmed;

    /// <summary>Whether the save-changes prompt shown on close is waiting for an answer.</summary>
    public bool ClosePromptOpen { get; private set; }

    /// <summary>
    /// The window's should-close callback: closes at once without unsaved changes; otherwise asks to save them first
    /// (Save / Don't Save / Cancel) and keeps the window open until the answer, then closes it unless cancelled (or the
    /// save didn't happen).
    /// </summary>
    private bool ShouldClose(Window window, Context<PaintWindow> cx)
    {
        if (_closeConfirmed || !State.IsModified)
        {
            return true;
        }
        if (!ClosePromptOpen)
        {
            ClosePromptOpen = true;
            PromptToSaveBeforeClosing(window, cx);
        }
        return false;
    }

    private void PromptToSaveBeforeClosing(Window window, Context<PaintWindow> cx)
    {
        WindowId handle = window.Id;
        bool win = Theme.For(window).IsWindows;
        string name = State.DocumentName;
        Task<int> answer = window.Prompt(PromptLevel.Warning,
            win ? $"Do you want to save changes to {name}?" : $"Do you want to save the changes made to “{name}”?",
            win ? null : "Your changes will be lost if you don't save them.",
            [PromptButton.Ok("Save"), win ? "Don't save" : "Don't Save", PromptButton.Cancel()]);
        cx.Notify();
        _ = cx.Spawn(async (weak, acx) =>
        {
            int choice = await answer;
            bool close = choice switch
            {
                0 => await SaveAsync(weak, acx, saveAs: false),
                1 => true,
                _ => false,
            };
            acx.Update(weak, (v, c) =>
            {
                v.ClosePromptOpen = false;
                v._closeConfirmed = close;
                c.Notify();
            });
            if (close)
            {
                acx.Update(app => app.GetWindow(handle)?.Close());
            }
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
        if (OpenMenu is not null)
        {
            OpenMenu = null;
        }
        else if (PickerSlot is not null)
        {
            PickerSlot = null;
        }
        else if (SizePopoverOpen)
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
