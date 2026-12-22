using System.Globalization;

namespace Gpui.Samples.Paint;

/// <summary>A dropdown menu of the window: the Windows menu bar's menus and the rotate/flip menu.</summary>
public enum PaintMenu : byte
{
    File,
    Edit,
    View,
    Rotate,
}

public sealed partial class PaintWindow
{
    private const float RailWidth = 52;
    private const float OptionsHeight = 44;
    private const float HandleSize = 7;

    private static string Num(float value) => value.ToString("0", CultureInfo.InvariantCulture);

    private static string ZoomLabel(float zoom) => (zoom * 100).ToString(zoom * 100 < 10 ? "0.#" : "0", CultureInfo.InvariantCulture) + "%";

    /// <summary>The menu that's open, if any.</summary>
    public PaintMenu? OpenMenu { get; private set; }

    public void ToggleMenu(PaintMenu menu, Context<PaintWindow> cx)
    {
        OpenMenu = OpenMenu == menu ? null : menu;
        if (OpenMenu is not null)
        {
            SizePopoverOpen = false;
            PickerSlot = null;
        }
        cx.Notify();
    }

    private void CloseMenu(Context<PaintWindow> cx)
    {
        if (OpenMenu is not null)
        {
            OpenMenu = null;
            cx.Notify();
        }
    }

    public IIntoElement Render(Window window, Context<PaintWindow> cx)
    {
        Theme theme = Theme.For(window);
        Div body;
        IIntoElement toolbar;
        if (theme.IsWindows)
        {
            toolbar = WindowsChrome(window, theme, cx);
            body = Div()
                .Flex()
                .FlexCol()
                .SizeFull()
                .Child(WindowChrome.ContentLayer(theme, CanvasArea(window, theme, cx)))
                .Child(StatusBar(theme, cx));
        }
        else
        {
            toolbar = MacToolbar(window, theme, cx);
            body = Div()
                .Flex()
                .FlexRow()
                .SizeFull()
                .Child(ToolRail(theme, cx))
                .Child(
                    Div()
                        .Flex()
                        .FlexCol()
                        .Flex1()
                        .MinW0()
                        .Child(OptionsBar(theme, cx))
                        .Child(CanvasArea(window, theme, cx))
                        .Child(StatusBar(theme, cx)));
        }

        Div root = WindowChrome.Frame(window, cx.App, theme, body, toolbar);
        return root
            .KeyContext(PaintKeys.Context)
            .TrackFocus(FocusHandle)
            .OnAction(cx.Listener<Undo>((v, _, w, c) => v.UndoStep(w, c)))
            .OnAction(cx.Listener<Redo>((v, _, w, c) => v.RedoStep(w, c)))
            .OnAction(cx.Listener<NewImage>((v, _, w, c) => v.NewImage(w, c)))
            .OnAction(cx.Listener<OpenImage>((v, _, w, c) => v.Open(w, c)))
            .OnAction(cx.Listener<Save>((v, _, w, c) => v.Save(false, w, c)))
            .OnAction(cx.Listener<SaveAs>((v, _, w, c) => v.Save(true, w, c)))
            .OnAction(cx.Listener<CopySelection>((v, _, w, c) => v.Copy(false, w, c)))
            .OnAction(cx.Listener<CutSelection>((v, _, w, c) => v.Copy(true, w, c)))
            .OnAction(cx.Listener<PasteImage>((v, _, w, c) => v.Paste(w, c)))
            .OnAction(cx.Listener<DeleteSelection>((v, _, w, c) => v.DeleteSelected(w, c)))
            .OnAction(cx.Listener<SelectAll>((v, _, w, c) => v.SelectEverything(w, c)))
            .OnAction(cx.Listener<Deselect>((v, _, w, c) =>
            {
                v.State.Deselect();
                v.AfterEdit(w, c);
            }))
            .OnAction(cx.Listener<CropToSelection>((v, _, w, c) => v.Crop(w, c)))
            .OnAction(cx.Listener<TransformImage>((v, a, w, c) => v.TransformImage(a.Transform, w, c)))
            .OnAction(cx.Listener<EscapeAction>((v, _, w, c) => v.Escape(w, c)))
            .OnAction(cx.Listener<ZoomIn>((v, _, _, c) => v.ZoomStep(1, c)))
            .OnAction(cx.Listener<ZoomOut>((v, _, _, c) => v.ZoomStep(-1, c)))
            .OnAction(cx.Listener<ZoomToFit>((v, _, _, c) => v.ZoomFit(c)))
            .OnAction(cx.Listener<ActualSize>((v, _, _, c) => v.ZoomActual(c)))
            .OnAction(cx.Listener<SwapColors>((v, _, _, c) =>
            {
                v.State.SwapColors();
                c.Notify();
            }))
            .OnAction(cx.Listener<ResetColors>((v, _, _, c) =>
            {
                v.State.Primary = PaintColor.FromRgb(0x1d1d1f);
                v.State.Secondary = PaintColor.White;
                c.Notify();
            }))
            .OnAction(cx.Listener<Thinner>((v, _, _, c) =>
            {
                v.State.Width -= v.State.Width > 10 ? 2 : 1;
                c.Notify();
            }))
            .OnAction(cx.Listener<Thicker>((v, _, _, c) =>
            {
                v.State.Width += v.State.Width >= 10 ? 2 : 1;
                c.Notify();
            }))
            .OnAction(cx.Listener<TogglePixelGrid>((v, _, _, c) => v.TogglePixelGrid(c)))
            .OnAction(cx.Listener<PickTool>((v, a, w, c) => v.SelectTool(a.Tool, w, c)))
            .OnAction(cx.Listener<Nudge>((v, a, w, c) =>
            {
                if (v.State.Selection is not null)
                {
                    v.State.NudgeSelection(a.Dx, a.Dy);
                    c.Notify();
                }
            }))
            .OnKeyDown(cx.Listener<KeyDownEvent>((v, e, _, c) =>
            {
                if (e.Keystroke.Key == "space" && e.Keystroke.Modifiers == Modifiers.None && !v._spaceHeld)
                {
                    v._spaceHeld = true;
                    c.Notify();
                }
            }))
            .OnKeyUp(cx.Listener<KeyUpEvent>((v, e, _, c) =>
            {
                if (e.Keystroke.Key == "space")
                {
                    v._spaceHeld = false;
                    c.Notify();
                }
            }));
    }

    // ---- Commands shared by both styles ---------------------------------------------------------------

    private void DeleteSelected(Window window, Context<PaintWindow> cx)
    {
        State.DeleteSelection();
        AfterEdit(window, cx);
    }

    private void SelectEverything(Window window, Context<PaintWindow> cx)
    {
        State.SelectAll();
        AfterEdit(window, cx);
    }

    private void Crop(Window window, Context<PaintWindow> cx)
    {
        State.CropToSelection();
        AfterEdit(window, cx);
    }

    /// <summary>Rotates or flips the selection, or the whole canvas without one.</summary>
    public void TransformImage(ImageTransform transform, Window window, Context<PaintWindow> cx)
    {
        bool canvas = State.Selection is null;
        State.Transform(transform);
        if (canvas && transform.SwapsSides())
        {
            _fitPending = true;
        }
        AfterEdit(window, cx);
    }

    private void TogglePixelGrid(Context<PaintWindow> cx)
    {
        State.PixelGrid = !State.PixelGrid;
        cx.Notify();
    }

    private string UndoTooltip => State.Document.History.UndoLabel is { } undo ? $"Undo {undo}" : "Undo";

    private string RedoTooltip => State.Document.History.RedoLabel is { } redo ? $"Redo {redo}" : "Redo";

    /// <summary>Calls a view method from a control's click handler.</summary>
    private Action<ClickEvent, Window, App> On(Action<PaintWindow, Window, Context<PaintWindow>> action) =>
        (_, w, a) => Update(a, (v, c) => action(v, w, c));

    private static ControlState Enabled(bool enabled) => enabled ? ControlState.Normal : ControlState.Disabled;

    private List<MenuEntry> MenuItems(PaintMenu menu, Theme theme)
    {
        Action<Window, App> Run(Action<PaintWindow, Window, Context<PaintWindow>> action) => (w, a) => Update(a, (v, c) => action(v, w, c));
        bool selection = State.Selection is not null;
        bool win = theme.IsWindows;
        switch (menu)
        {
            case PaintMenu.File:
                return
                [
                    new MenuEntry("new", "New", Run((v, w, c) => v.NewImage(w, c))) { Icon = Icons.NewImage, Shortcut = Controls.Shortcut("Ctrl+N") },
                    new MenuEntry("open", win ? "Open" : "Open…", Run((v, w, c) => v.Open(w, c))) { Icon = Symbol.Folder, Shortcut = Controls.Shortcut("Ctrl+O") },
                    MenuEntry.Separator,
                    new MenuEntry("save", "Save", Run((v, w, c) => v.Save(false, w, c))) { Icon = win ? Icons.Floppy : Icons.Save, Shortcut = Controls.Shortcut("Ctrl+S") },
                    new MenuEntry("save-as", win ? "Save as" : "Save As…", Run((v, w, c) => v.Save(true, w, c))) { Shortcut = Controls.Shortcut("Ctrl+Shift+S") },
                ];
            case PaintMenu.Edit:
                return
                [
                    new MenuEntry("undo", "Undo", Run((v, w, c) => v.UndoStep(w, c))) { Icon = Symbol.Undo, Shortcut = Controls.Shortcut("Ctrl+Z"), Enabled = State.CanUndo },
                    new MenuEntry("redo", "Redo", Run((v, w, c) => v.RedoStep(w, c))) { Icon = Symbol.Redo, Shortcut = Controls.Shortcut("Ctrl+Y"), Enabled = State.CanRedo },
                    MenuEntry.Separator,
                    new MenuEntry("cut", "Cut", Run((v, w, c) => v.Copy(true, w, c))) { Shortcut = Controls.Shortcut("Ctrl+X"), Enabled = selection },
                    new MenuEntry("copy", "Copy", Run((v, w, c) => v.Copy(false, w, c))) { Icon = Symbol.Copy, Shortcut = Controls.Shortcut("Ctrl+C"), Enabled = selection },
                    new MenuEntry("paste", "Paste", Run((v, w, c) => v.Paste(w, c))) { Shortcut = Controls.Shortcut("Ctrl+V") },
                    MenuEntry.Separator,
                    new MenuEntry("select-all", win ? "Select all" : "Select All", Run((v, w, c) => v.SelectEverything(w, c))) { Shortcut = Controls.Shortcut("Ctrl+A") },
                    new MenuEntry("delete", win ? "Delete selection" : "Delete Selection", Run((v, w, c) => v.DeleteSelected(w, c))) { Icon = Symbol.Trash, Shortcut = win ? "Del" : "⌫", Enabled = selection },
                    new MenuEntry("crop", win ? "Crop to selection" : "Crop to Selection", Run((v, w, c) => v.Crop(w, c))) { Icon = Icons.Crop, Shortcut = Controls.Shortcut("Ctrl+Shift+X"), Enabled = selection },
                ];
            case PaintMenu.View:
                return
                [
                    new MenuEntry("zoom-in", "Zoom in", Run((v, _, c) => v.ZoomStep(1, c))) { Icon = Symbol.Plus, Shortcut = Controls.Shortcut("Ctrl+=") },
                    new MenuEntry("zoom-out", "Zoom out", Run((v, _, c) => v.ZoomStep(-1, c))) { Icon = Symbol.Minus, Shortcut = Controls.Shortcut("Ctrl+-") },
                    new MenuEntry("fit", "Fit to window", Run((v, _, c) => v.ZoomFit(c))) { Icon = Icons.Fit, Shortcut = Controls.Shortcut("Ctrl+0") },
                    new MenuEntry("actual", "Actual size", Run((v, _, c) => v.ZoomActual(c))) { Shortcut = Controls.Shortcut("Ctrl+1") },
                    MenuEntry.Separator,
                    new MenuEntry("grid", "Gridlines", Run((v, _, c) => v.TogglePixelGrid(c))) { Checked = State.PixelGrid, Shortcut = Controls.Shortcut("Ctrl+'") },
                ];
            case PaintMenu.Rotate:
                List<MenuEntry> items = [MenuEntry.Header(selection ? "Selection" : win ? "Image" : "Canvas")];
                foreach (ImageTransform transform in ImageTransforms.All)
                {
                    ImageTransform t = transform;
                    if (t == ImageTransform.FlipHorizontal)
                    {
                        items.Add(MenuEntry.Separator);
                    }
                    items.Add(new MenuEntry($"transform-{t}", win ? t.Label().ToLowerInvariant().CapitalizeFirst() : t.Label(), Run((v, w, c) => v.TransformImage(t, w, c)))
                    {
                        Icon = Icons.For(t),
                        Shortcut = PaintKeys.TransformShortcut(t) is { } keys ? Controls.Shortcut(keys) : null,
                    });
                }
                return items;
        }
        return [];
    }

    /// <summary>A trigger with its dropdown menu attached below it while open.</summary>
    private Div WithMenu(Div trigger, PaintMenu menu, Theme theme, Anchor anchor = Anchor.TopLeft)
    {
        if (OpenMenu != menu)
        {
            return Div().FlexShrink0().Child(trigger);
        }
        Div list = Controls.Menu($"menu-{menu}", theme, MenuItems(menu, theme), (_, a) => Update(a, (v, c) => v.CloseMenu(c)), minWidth: theme.IsWindows ? 240 : 220);
        return Below(trigger, Controls.Attached(list, anchor), anchor);
    }

    /// <summary>
    /// <paramref name="trigger"/> with <paramref name="popover"/> (an <see cref="Controls.Attached"/> overlay) placed at
    /// its bottom-left, or bottom-right for a right anchor.
    /// </summary>
    private static Div Below(Div trigger, IIntoElement popover, Anchor anchor)
    {
        Div corner = Div().Absolute().TopFull();
        corner = anchor is Anchor.TopRight or Anchor.BottomRight ? corner.Right0() : corner.Left0();
        return Div().Relative().FlexShrink0().Child(trigger).Child(corner.Child(popover));
    }

    // ---- macOS: unified toolbar ------------------------------------------------------------------------

    private Div MacToolbar(Window window, Theme theme, Context<PaintWindow> cx)
    {
        bool hasSelection = State.Selection is not null;
        Div leading = Div()
            .Flex()
            .ItemsCenter()
            .Gap(Px(2))
            .Child(Controls.IconButton("new", theme, Icons.NewImage, On((v, w, c) => v.NewImage(w, c)), tooltip: $"New Image  {Controls.Shortcut("Ctrl+N")}"))
            .Child(Controls.IconButton("open", theme, Symbol.Folder, On((v, w, c) => v.Open(w, c)), tooltip: $"Open…  {Controls.Shortcut("Ctrl+O")}"))
            .Child(Controls.IconButton("save", theme, Icons.Save, On((v, w, c) => v.Save(false, w, c)), tooltip: $"Save as PNG  {Controls.Shortcut("Ctrl+S")}"))
            .Child(Div().W(Px(8)))
            .Child(Controls.IconButton("undo", theme, Symbol.Undo, On((v, w, c) => v.UndoStep(w, c)), state: Enabled(State.CanUndo),
                tooltip: $"{UndoTooltip}  {Controls.Shortcut("Ctrl+Z")}"))
            .Child(Controls.IconButton("redo", theme, Symbol.Redo, On((v, w, c) => v.RedoStep(w, c)), state: Enabled(State.CanRedo),
                tooltip: $"{RedoTooltip}  {Controls.Shortcut("Ctrl+Shift+Z")}"));

        Div title = Div()
            .Flex()
            .ItemsBaseline()
            .Gap(Px(6))
            .MinW0()
            .Child(Div().FontWeight(FontWeight.Semibold).TextColor(window.IsActive ? theme.Text : theme.TertiaryText).Truncate().Child(State.DocumentName))
            .When(State.IsModified, d => d.Child(Div().TextSize(Px(theme.Metrics.CaptionText)).TextColor(theme.TertiaryText).Child("Edited")));

        Div sizeButton = Controls.Button("canvas-size", theme, $"{State.Document.Width} × {State.Document.Height}",
            On((v, w, c) => v.ToggleSizePopover(w, c)), Icons.CanvasSize, ButtonKind.Bordered, ControlSize.Small,
            SizePopoverOpen ? ControlState.Pressed : ControlState.Normal, tooltip: "Canvas Size…");
        Div trailing = Div()
            .Flex()
            .ItemsCenter()
            .Gap(Px(4))
            .Child(WithMenu(Controls.IconButton("rotate", theme, Icons.RotateRight, (_, _, a) => Update(a, (v, c) => v.ToggleMenu(PaintMenu.Rotate, c)),
                toggled: OpenMenu == PaintMenu.Rotate, tooltip: hasSelection ? "Rotate or Flip Selection" : "Rotate or Flip Image"), PaintMenu.Rotate, theme, Anchor.TopRight))
            .Child(Controls.IconButton("crop", theme, Icons.Crop, On((v, w, c) => v.Crop(w, c)), state: Enabled(hasSelection),
                tooltip: $"Crop to Selection  {Controls.Shortcut("Ctrl+Shift+X")}"))
            .Child(Div().W(Px(4)))
            .Child(WithSizePopover(sizeButton, theme, cx, Anchor.TopRight));
        return WindowChrome.Toolbar(window, cx.App, theme, State.DocumentName, leading: leading, center: title, trailing: trailing, appIcon: Symbol.Palette);
    }

    /// <summary>The canvas size popover attached below <paramref name="trigger"/> while open.</summary>
    private Div WithSizePopover(Div trigger, Theme theme, Context<PaintWindow> cx, Anchor anchor)
    {
        return SizePopoverOpen ? Below(trigger, Controls.Attached(SizePopover(theme, cx), anchor, 6), anchor) : Div().FlexShrink0().Child(trigger);
    }

    private Div SizePopover(Theme theme, Context<PaintWindow> cx)
    {
        bool win = theme.IsWindows;
        Div Row(string label, Entity<TextField> field) =>
            Div()
                .Flex()
                .ItemsCenter()
                .Gap(Px(8))
                .Child(Div().W(Px(win ? 56 : 48)).TextColor(theme.SecondaryText).Child(label))
                .Child(Div().W(Px(win ? 96 : 84)).Child(field.AsView()))
                .Child(Div().TextColor(theme.SecondaryText).Child(win ? "pixels" : "px"));

        return Controls.Popover(theme)
            .WithId("size-popover")
            .Occlude()
            .Gap(Px(win ? 12 : 10))
            .W(Px(win ? 280 : 236))
            .P(Px(win ? 16 : 14))
            .OnMouseDownOut(cx.Listener<MouseDownEvent>((v, _, w, c) =>
            {
                if (v.SizePopoverOpen)
                {
                    v.SizePopoverOpen = false;
                    c.Notify();
                }
            }))
            .Child(Div().FontWeight(FontWeight.Semibold).Child(win ? "Resize canvas" : "Canvas Size"))
            .Child(Row("Width", WidthField))
            .Child(Row("Height", HeightField))
            .Child(Div().TextSize(Px(theme.Metrics.CaptionText)).TextColor(theme.SecondaryText).Child($"Keeps the top-left corner · up to {Document.MaxSide} px"))
            .Child(
                Div()
                    .Flex()
                    .JustifyEnd()
                    .Gap(Px(8))
                    .Pt(Px(2))
                    .When(win, d => d
                        .Child(Controls.Button("size-apply", theme, "Resize", On((v, w, c) => v.ApplyCanvasSize(w, c)), kind: ButtonKind.Primary).Flex1())
                        .Child(Controls.Button("size-cancel", theme, "Cancel", On((v, w, c) => v.ToggleSizePopover(w, c))).Flex1()))
                    .When(!win, d => d
                        .Child(Controls.Button("size-cancel", theme, "Cancel", On((v, w, c) => v.ToggleSizePopover(w, c))))
                        .Child(Controls.Button("size-apply", theme, "Resize", On((v, w, c) => v.ApplyCanvasSize(w, c)), kind: ButtonKind.Primary))));
    }

    // ---- macOS: tool rail ------------------------------------------------------------------------------

    private Div ToolRail(Theme theme, Context<PaintWindow> cx)
    {
        Div rail = Div()
            .Flex()
            .FlexCol()
            .ItemsCenter()
            .W(Px(RailWidth))
            .FlexShrink0()
            .Pt(Px(8))
            .Pb(Px(12))
            .Gap(Px(2))
            .Bg(theme.WindowBackground)
            .BorderR1()
            .BorderColor(theme.Separator);
        foreach (Tool tool in ToolInfo.All)
        {
            Tool t = tool;
            rail = rail.Child(Controls.IconButton($"tool-{tool}", theme, Icons.For(tool), On((v, w, c) => v.SelectTool(t, w, c)),
                toggled: State.Tool == tool, color: theme.Text.Opacity(0.78f), tooltip: $"{tool.Label()}  {tool.Key().ToUpperInvariant()}"));
            if (tool is Tool.Select or Tool.Eraser or Tool.Ellipse)
            {
                rail = rail.Child(Div().W(Px(22)).H(Px(1)).My(Px(4)).Bg(theme.Separator));
            }
        }
        return rail.Child(Div().Flex1()).Child(MacColorWells(theme, cx));
    }

    private Div MacColorWells(Theme theme, Context<PaintWindow> cx)
    {
        return Div()
            .Relative()
            .Size(Px(38))
            .FlexShrink0()
            .Child(ColorWell("secondary", theme, State.Secondary, ColorSlot.Secondary, 22, SwatchShape.Square).Absolute().Left(Px(14)).Top(Px(14)))
            .Child(ColorWell("primary", theme, State.Primary, ColorSlot.Primary, 22, SwatchShape.Square).Absolute().Left(Px(2)).Top(Px(2)))
            .Child(
                Div()
                    .WithId("swap-colors")
                    .Absolute()
                    .Left(Px(26))
                    .Top(Px(-2))
                    .Size(Px(14))
                    .Rounded(Px(3))
                    .Hover(s => s.Bg(theme.RowHover))
                    .Child(Icons.Icon(Icons.Swap, 13, theme.SecondaryText))
                    .OnClick((_, _, a) => Update(a, (v, c) =>
                    {
                        v.State.SwapColors();
                        c.Notify();
                    }))
                    .WithTooltip(theme, "Swap colors", "X"))
            .When(PickerSlot is not null, d => d.Child(
                Div().Absolute().Left(Px(50)).Bottom(Px(4)).Child(
                    Deferred(Anchored().WithAnchor(Anchor.BottomLeft).SnapToWindowWithMargin(Edges<Pixels>.All(Px(8))).Child(ColorPickerPopover(theme, PickerSlot!.Value, cx))))));
    }

    /// <summary>A color well: the color in a hairline frame, ringed with the accent while its picker is open.</summary>
    private Div ColorWell(string id, Theme theme, PaintColor color, ColorSlot slot, float size, SwatchShape shape)
    {
        float radius = shape == SwatchShape.Circle ? size / 2 : theme.Metrics.SmallRadius;
        bool editing = PickerSlot == slot;
        string name = theme.IsWindows ? (slot == ColorSlot.Primary ? "Color 1" : "Color 2") : slot == ColorSlot.Primary ? "Primary color" : "Secondary color";
        return Div()
            .WithId(id)
            .Size(Px(size))
            .FlexShrink0()
            .Rounded(Px(radius))
            .Bg(color.ToHsla())
            .Border1()
            .BorderColor(editing ? theme.Accent : theme.IsDark ? Theme.FromHex(0xffffff, 0.25f) : Theme.FromHex(0x000000, 0.18f))
            .Shadow(editing ? Controls.FocusShadow(theme) : theme.ControlShadow)
            .OnClick((_, w, a) => Update(a, (v, c) => v.OpenColorPicker(slot, w, c)))
            .WithTooltip(theme, $"{name} {color.Hex}", "Click to edit · X swaps");
    }

    /// <summary>A palette color: left-click picks the primary color, right-click the secondary.</summary>
    private Div PaletteSwatch(string id, Theme theme, PaintColor color, float size, SwatchShape shape) =>
        Div()
            .WithId(id)
            .Size(Px(size))
            .FlexShrink0()
            .Rounded(Px(shape == SwatchShape.Circle ? size / 2 : 3))
            .Bg(color.ToHsla())
            .Border1()
            .BorderColor(theme.IsDark ? Theme.FromHex(0xffffff, 0.18f) : Theme.FromHex(0x000000, 0.14f))
            .Hover(s => s.BorderColor(theme.Text.Opacity(0.6f)))
            .OnMouseDown(MouseButton.Left, (_, w, a) => Update(a, (v, c) => v.PickColor(ColorSlot.Primary, color, w, c)))
            .OnMouseDown(MouseButton.Right, (_, w, a) => Update(a, (v, c) => v.PickColor(ColorSlot.Secondary, color, w, c)))
            .WithTooltip(theme, color.Hex, "Right-click: secondary");

    private static Div EmptySwatch(Theme theme, float size, SwatchShape shape) =>
        Div().Size(Px(size)).FlexShrink0().Rounded(Px(shape == SwatchShape.Circle ? size / 2 : 3)).Border1().BorderColor(theme.Separator).BorderDashed();

    // ---- macOS: options and palette bar ----------------------------------------------------------------

    private Div OptionsBar(Theme theme, Context<PaintWindow> cx)
    {
        Tool tool = State.Tool;
        Div options = Div()
            .Flex()
            .ItemsCenter()
            .Gap(Px(12))
            .Flex1()
            .MinW0()
            .Child(Div().FontWeight(FontWeight.Semibold).W(Px(76)).FlexShrink0().Child(tool.Label()));

        Div Label(string text) => Div().TextColor(theme.SecondaryText).FlexShrink0().Child(text);
        Div Value(string text) => Div().W(Px(44)).FlexShrink0().TextColor(theme.Text).Child(text);

        if (tool.HasWidth())
        {
            options = options.Child(Label("Size")).Child(WidthSlider(theme, 132)).Child(Value($"{Num(State.Width)} px"));
        }
        if (tool.HasEdge())
        {
            options = options.Child(EdgeChoice(theme, ControlSize.Small));
        }
        switch (tool)
        {
            case Tool.Rectangle or Tool.Ellipse:
                options = options.Child(ShapeStyleChoice(theme, ControlSize.Small)).Child(Hint(theme, "Shift for a square or circle"));
                break;
            case Tool.Line:
                options = options.Child(Hint(theme, "Shift snaps to 45°"));
                break;
            case Tool.Pencil or Tool.Brush or Tool.Eraser:
                options = options.Child(Hint(theme, "[ and ] change the size"));
                break;
            case Tool.Fill:
                options = options.Child(Label("Tolerance")).Child(ToleranceSlider(theme, 132)).Child(Value(State.FillTolerance.ToString(CultureInfo.InvariantCulture)));
                break;
            case Tool.Text:
                options = options
                    .Child(Label("Size"))
                    .Child(FontSizeSlider(theme, 132))
                    .Child(Value($"{Num(State.FontSize)} px"))
                    .Child(Hint(theme, State.Text is null ? "Click the canvas to type" : "Return places the text · Esc cancels"));
                break;
            case Tool.Select:
                options = State.Selection is { } selection
                    ? options
                        .Child(Div().TextColor(theme.SecondaryText).Child($"{selection.Rect.Width} × {selection.Rect.Height} px"))
                        .Child(Controls.IconButton("sel-crop", theme, Icons.Crop, On((v, w, c) => v.Crop(w, c)), ControlSize.Small, tooltip: "Crop to Selection"))
                        .Child(Controls.IconButton("sel-delete", theme, Symbol.Trash, On((v, w, c) => v.DeleteSelected(w, c)), ControlSize.Small, tooltip: "Delete"))
                        .Child(Hint(theme, OperatingSystem.IsMacOS() ? "Drag to move · ⌥-drag duplicates" : "Drag to move · Alt-drag duplicates"))
                    : options.Child(Hint(theme, "Drag to select · Ctrl+A selects all · Ctrl+V pastes"));
                break;
            case Tool.Eyedropper:
                options = options.Child(Hint(theme, "Click to pick the primary color · right-click for the secondary"));
                break;
        }

        return Div()
            .Flex()
            .ItemsCenter()
            .H(Px(OptionsHeight))
            .FlexShrink0()
            .Px(Px(14))
            .Gap(Px(16))
            .Bg(theme.WindowBackground)
            .BorderB1()
            .BorderColor(theme.Separator)
            .Child(options)
            .Child(MacPalette(theme));
    }

    private Div WidthSlider(Theme theme, float width) =>
        Controls.Slider("width", theme, _widthDrag, State.Width, PaintState.MinStrokeWidth, PaintState.MaxStrokeWidth,
            (value, _, a) => Update(a, (v, c) =>
            {
                v.State.Width = (float)value;
                c.Notify();
            }), width: width, state: Enabled(State.Tool.HasWidth()));

    private Div ToleranceSlider(Theme theme, float width) =>
        Controls.Slider("tolerance", theme, _toleranceDrag, State.FillTolerance, 0, 128, (value, _, a) => Update(a, (v, c) =>
        {
            v.State.FillTolerance = (int)Math.Round(value);
            c.Notify();
        }), width: width);

    private Div FontSizeSlider(Theme theme, float width) =>
        Controls.Slider("font-size", theme, _fontDrag, State.FontSize, PaintState.MinFontSize, PaintState.MaxFontSize, (value, _, a) => Update(a, (v, c) =>
        {
            v.State.FontSize = MathF.Round((float)value);
            v.State.RenderText();
            c.Notify();
        }), width: width);

    private Div EdgeChoice(Theme theme, ControlSize size) =>
        Controls.Segmented<BrushTip>("edge", theme, [new(BrushTip.Soft, "Soft"), new(BrushTip.Hard, "Hard")], State.Edge, (tip, _, a) => Update(a, (v, c) =>
        {
            v.State.Edge = tip;
            c.Notify();
        }), size: size);

    private Div ShapeStyleChoice(Theme theme, ControlSize size) =>
        Controls.Segmented<ShapeStyle>("shape-style", theme, [new(ShapeStyle.Outline, "Outline"), new(ShapeStyle.Filled, theme.IsWindows ? "Fill" : "Filled")], State.ShapeStyle,
            (style, _, a) => Update(a, (v, c) =>
            {
                v.State.ShapeStyle = style;
                c.Notify();
            }), size: size);

    private static Div Hint(Theme theme, string text) =>
        Div().TextSize(Px(theme.Metrics.CaptionText)).TextColor(theme.TertiaryText).MinW0().Truncate().Child(Controls.Shortcut(text));

    private Div MacPalette(Theme theme)
    {
        const float size = 15;
        Div Grid(ushort columns) => Div().Grid().GridCols(columns).Gap(Px(3)).FlexShrink0();

        Div palette = Grid(10);
        for (int i = 0; i < PaintState.Palette.Length; i++)
        {
            palette = palette.Child(PaletteSwatch($"palette-{i}", theme, PaintState.Palette[i], size, SwatchShape.Square));
        }
        Div recent = Grid(5);
        for (int i = 0; i < PaintState.MaxRecentColors; i++)
        {
            recent = recent.Child(i < State.RecentColors.Count
                ? PaletteSwatch($"recent-{i}", theme, State.RecentColors[i], size, SwatchShape.Square)
                : EmptySwatch(theme, size, SwatchShape.Square));
        }
        return Div()
            .Flex()
            .ItemsCenter()
            .Gap(Px(10))
            .FlexShrink0()
            .Child(palette)
            .Child(Controls.Separator(theme, Gpui.Orientation.Vertical, 28))
            .Child(Div().WithId("recent").Child(recent).WithTooltip(theme, "Recent colors"));
    }

    // ---- Status bar --------------------------------------------------------------------------------------

    private Div StatusBar(Theme theme, Context<PaintWindow> cx)
    {
        bool win = theme.IsWindows;
        Document doc = State.Document;
        (int w, int h) = ResizePreview ?? (doc.Width, doc.Height);
        Div Item(byte[] icon, string text, float minWidth = 0) =>
            Div().Flex().ItemsCenter().Gap(Px(6)).FlexShrink0().MinW(Px(minWidth))
                .When(win, d => d.Child(Icons.Icon(icon, 16, theme.SecondaryText)))
                .Child(text);
        string unit = win ? "px" : " px";
        Div status = Div()
            .Flex()
            .ItemsCenter()
            .H(Px(win ? 36 : 26))
            .FlexShrink0()
            .Px(Px(win ? 16 : 12))
            .Gap(Px(win ? 24 : 16))
            .Bg(theme.WindowBackground)
            .When(!win, d => d.BorderT1().BorderColor(theme.Separator))
            .TextSize(Px(theme.Metrics.CaptionText))
            .TextColor(win ? theme.Text : theme.SecondaryText)
            .Child(Item(Icons.Pointer, State.HoverPixel is var (x, y) ? $"{x}, {y}{unit}" : win ? "" : "—", win ? 96 : 64))
            .When(State.Selection is not null, d => d.Child(Item(Icons.Select,
                win ? $"{State.Selection!.Rect.Width} × {State.Selection.Rect.Height}{unit}" : $"Selection {State.Selection!.Rect.Width} × {State.Selection.Rect.Height}", win ? 96 : 0)))
            .Child(Item(Icons.CanvasSize, $"{w} × {h}{unit}"))
            .When(_notice is not null, d => d.Child(Div().TextColor(theme.Text).Truncate().MinW0().Child(_notice!)))
            .Child(Div().Flex1());

        float zoom = State.Viewport.Zoom;
        if (win)
        {
            // Fluent: the zoom as a percentage, then − slider + (the slider is logarithmic, 12.5%–3200%).
            return status
                .Child(Div().W(Px(48)).TextRight().Child(ZoomLabel(zoom)))
                .Child(
                    Div()
                        .Flex()
                        .ItemsCenter()
                        .Gap(Px(4))
                        .Child(Controls.IconButton("zoom-out", theme, Symbol.Minus, (_, _, a) => Update(a, (v, c) => v.ZoomStep(-1, c)), ControlSize.Small, tooltip: "Zoom out"))
                        .Child(Controls.Slider("zoom", theme, _zoomDrag, MathF.Log2(zoom), MathF.Log2(Viewport.MinZoom), MathF.Log2(Viewport.MaxZoom),
                            (value, _, a) => Update(a, (v, c) =>
                            {
                                v.ZoomAround(MathF.Pow(2, (float)value), v.State.Viewport.Center);
                                c.Notify();
                            }), width: 140))
                        .Child(Controls.IconButton("zoom-in", theme, Symbol.Plus, (_, _, a) => Update(a, (v, c) => v.ZoomStep(1, c)), ControlSize.Small, tooltip: "Zoom in"))
                        .Child(Controls.IconButton("zoom-fit", theme, Icons.Fit, (_, _, a) => Update(a, (v, c) => v.ZoomFit(c)), ControlSize.Small, tooltip: "Fit to window")));
        }
        return status
            .Child(Controls.Checkbox("pixel-grid", theme, State.PixelGrid ? CheckState.Checked : CheckState.Unchecked, "Pixel grid", (_, a) => Update(a, (v, c) => v.TogglePixelGrid(c)))
                .WithTooltip(theme, $"Lines between pixels from {Num(Viewport.PixelGridZoom * 100)}% zoom", Controls.Shortcut("Ctrl+'")))
            .Child(
                Div()
                    .Flex()
                    .ItemsCenter()
                    .Gap(Px(2))
                    .Child(SmallButton("zoom-out", Symbol.Minus, theme, (_, a) => Update(a, (v, c) => v.ZoomStep(-1, c)), "Zoom Out", "Ctrl+-"))
                    .Child(Div().W(Px(44)).TextCenter().TextColor(theme.Text).Child(ZoomLabel(zoom)))
                    .Child(SmallButton("zoom-in", Symbol.Plus, theme, (_, a) => Update(a, (v, c) => v.ZoomStep(1, c)), "Zoom In", "Ctrl+="))
                    .Child(SmallButton("zoom-fit", Icons.Fit, theme, (_, a) => Update(a, (v, c) => v.ZoomFit(c)), "Zoom to Fit", "Ctrl+0"))
                    .Child(
                        Div()
                            .WithId("zoom-100")
                            .Px(Px(6))
                            .H(Px(18))
                            .Flex()
                            .ItemsCenter()
                            .Rounded(Px(theme.Metrics.SmallRadius))
                            .TextColor(theme.SecondaryText)
                            .Hover(s => s.Bg(theme.RowHover).TextColor(theme.Text))
                            .Child("1:1")
                            .OnClick((_, _, a) => Update(a, (v, c) => v.ZoomActual(c)))
                            .WithTooltip(theme, "Actual Size", Controls.Shortcut("Ctrl+1"))));
    }

    /// <summary>The status bar's small borderless buttons (macOS).</summary>
    private static Div SmallButton(string id, IconSource icon, Theme theme, Action<Window, App> onClick, string tooltip, string shortcut) =>
        Div()
            .WithId(id)
            .Flex()
            .ItemsCenter()
            .JustifyCenter()
            .Size(Px(20))
            .Rounded(Px(theme.Metrics.SmallRadius))
            .Hover(s => s.Bg(theme.RowHover))
            .Child(Controls.Icon(icon, theme.SecondaryText, 13))
            .OnClick((_, w, a) => onClick(w, a))
            .WithTooltip(theme, tooltip, Controls.Shortcut(shortcut));

    /// <summary>Updates this view from a control's handler.</summary>
    private void Update(App app, Action<PaintWindow, Context<PaintWindow>> update) => _self?.Update(app, update);
}

internal static class StringExtensions
{
    /// <summary>"rotate right 90°" → "Rotate right 90°" (Windows menus use sentence case).</summary>
    public static string CapitalizeFirst(this string text) => text.Length == 0 ? text : char.ToUpperInvariant(text[0]) + text[1..];
}
