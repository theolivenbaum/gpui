using System.Globalization;
using System.Numerics;

namespace Gpui.Samples.Paint;

public sealed partial class PaintWindow
{
    private const float RailWidth = 52;
    private const float OptionsHeight = 44;
    private const float StatusHeight = 26;
    private const float SwatchSize = 15;
    private const float HandleSize = 7;

    private static string Num(float value) => value.ToString("0", CultureInfo.InvariantCulture);

    private static string ZoomLabel(float zoom) => (zoom * 100).ToString(zoom * 100 < 10 ? "0.#" : "0", CultureInfo.InvariantCulture) + "%";

    public IIntoElement Render(Window window, Context<PaintWindow> cx)
    {
        Theme theme = Theme.For(window);
        Div body = Div()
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

        Div root = WindowChrome.Frame(window, cx.App, theme, body, WindowChrome.Titlebar(window, cx.App, theme, TitlebarContent(theme, cx)));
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
            .OnAction(cx.Listener<DeleteSelection>((v, _, w, c) =>
            {
                v.State.DeleteSelection();
                v.AfterEdit(w, c);
            }))
            .OnAction(cx.Listener<SelectAll>((v, _, w, c) =>
            {
                v.State.SelectAll();
                v.AfterEdit(w, c);
            }))
            .OnAction(cx.Listener<Deselect>((v, _, w, c) =>
            {
                v.State.Deselect();
                v.AfterEdit(w, c);
            }))
            .OnAction(cx.Listener<CropToSelection>((v, _, w, c) =>
            {
                v.State.CropToSelection();
                v.AfterEdit(w, c);
            }))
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
            .OnAction(cx.Listener<TogglePixelGrid>((v, _, _, c) =>
            {
                v.State.PixelGrid = !v.State.PixelGrid;
                c.Notify();
            }))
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

    // ---- Titlebar -----------------------------------------------------------------------------------

    private Div TitlebarContent(Theme theme, Context<PaintWindow> cx)
    {
        bool hasSelection = State.Selection is not null;
        Div left = Div()
            .Flex()
            .ItemsCenter()
            .Gap(Px(2))
            .Flex1()
            .Child(Controls.ToolbarButton("new", Icons.NewImage, theme, true, (w, a) => Update(a, (v, c) => v.NewImage(w, c)), "New Image", "Ctrl+N"))
            .Child(Controls.ToolbarButton("open", Icons.Open, theme, true, (w, a) => Update(a, (v, c) => v.Open(w, c)), "Open…", "Ctrl+O"))
            .Child(Controls.ToolbarButton("save", Icons.Save, theme, true, (w, a) => Update(a, (v, c) => v.Save(false, w, c)), "Save as PNG", "Ctrl+S"))
            .Child(Div().W(Px(8)))
            .Child(Controls.ToolbarButton("undo", Icons.Undo, theme, State.CanUndo, (w, a) => Update(a, (v, c) => v.UndoStep(w, c)),
                State.Document.History.UndoLabel is { } undo ? $"Undo {undo}" : "Undo", "Ctrl+Z"))
            .Child(Controls.ToolbarButton("redo", Icons.Redo, theme, State.CanRedo, (w, a) => Update(a, (v, c) => v.RedoStep(w, c)),
                State.Document.History.RedoLabel is { } redo ? $"Redo {redo}" : "Redo", "Ctrl+Shift+Z"));

        Div title = Div()
            .Flex()
            .ItemsBaseline()
            .Gap(Px(6))
            .FlexShrink0()
            .Child(Div().FontWeight(FontWeight.Semibold).TextColor(theme.Text).Child(State.DocumentName))
            .When(State.IsModified, d => d.Child(Div().TextSize(Px(Theme.TextSmall)).TextColor(theme.TertiaryText).Child("Edited")));

        Div right = Div()
            .Flex()
            .ItemsCenter()
            .JustifyEnd()
            .Gap(Px(6))
            .Flex1()
            .Child(Controls.ToolbarButton("crop", Icons.Crop, theme, hasSelection, (w, a) => Update(a, (v, c) =>
            {
                v.State.CropToSelection();
                v.AfterEdit(w, c);
            }), "Crop to Selection", "Ctrl+Shift+X"))
            .Child(
                Div()
                    .Relative()
                    .Child(
                        Div()
                            .WithId("canvas-size")
                            .Flex()
                            .ItemsCenter()
                            .Gap(Px(4))
                            .H(Px(24))
                            .Pl(Px(9))
                            .Pr(Px(5))
                            .Rounded(Px(Theme.RadiusSmall + 1))
                            .Border1()
                            .BorderColor(theme.Border)
                            .Bg(SizePopoverOpen ? theme.ControlPressed : theme.Control)
                            .Shadow(theme.ControlShadow)
                            .Hover(s => s.Bg(theme.ControlHover))
                            .TextSize(Px(Theme.TextSmall + 1))
                            .TextColor(theme.Text)
                            .Child($"{State.Document.Width} × {State.Document.Height}")
                            .Child(Icons.Icon(Icons.Chevron, 12, theme.SecondaryText))
                            .OnClick((_, w, a) => Update(a, (v, c) => v.ToggleSizePopover(w, c)))
                            .Tooltip((_, _) => Controls.Tooltip(theme, "Canvas Size…")))
                    .When(SizePopoverOpen, d => d.Child(
                        Div().Absolute().Top(Px(30)).Right(Px(0)).Child(
                            Deferred(Anchored().WithAnchor(Anchor.TopRight).SnapToWindowWithMargin(Edges<Pixels>.All(Px(8))).Child(SizePopover(theme, cx)))))));
        return Div().Flex().ItemsCenter().WFull().Gap(Px(8)).Child(left).Child(title).Child(right);
    }

    private Div SizePopover(Theme theme, Context<PaintWindow> cx)
    {
        Div Row(string label, Entity<TextField> field) =>
            Div()
                .Flex()
                .ItemsCenter()
                .Gap(Px(8))
                .Child(Div().W(Px(48)).TextColor(theme.SecondaryText).Child(label))
                .Child(Div().W(Px(84)).Child(field.AsView()))
                .Child(Div().TextColor(theme.SecondaryText).Child("px"));

        return Div()
            .WithId("size-popover")
            .Occlude()
            .Flex()
            .FlexCol()
            .Gap(Px(10))
            .W(Px(236))
            .P(Px(14))
            .Rounded(Px(Theme.RadiusLarge))
            .Bg(theme.Surface)
            .Border1()
            .BorderColor(theme.Separator)
            .Shadow(theme.PopoverShadow)
            .FontFamily(Theme.FontFamily)
            .TextSize(Px(Theme.TextBody))
            .TextColor(theme.Text)
            .OnMouseDownOut(cx.Listener<MouseDownEvent>((v, _, w, c) =>
            {
                if (v.SizePopoverOpen)
                {
                    v.SizePopoverOpen = false;
                    c.Notify();
                }
            }))
            .Child(Div().FontWeight(FontWeight.Semibold).Child("Canvas Size"))
            .Child(Row("Width", WidthField))
            .Child(Row("Height", HeightField))
            .Child(Div().TextSize(Px(Theme.TextSmall)).TextColor(theme.SecondaryText).Child($"Keeps the top-left corner · up to {Document.MaxSide} px"))
            .Child(
                Div()
                    .Flex()
                    .JustifyEnd()
                    .Gap(Px(8))
                    .Pt(Px(2))
                    .Child(Controls.Button("size-cancel", theme, "Cancel", false, (w, a) => Update(a, (v, c) => v.ToggleSizePopover(w, c))))
                    .Child(Controls.Button("size-apply", theme, "Resize", true, (w, a) => Update(a, (v, c) => v.ApplyCanvasSize(w, c)))));
    }

    // ---- Tool rail ---------------------------------------------------------------------------------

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
            rail = rail.Child(Controls.RailButton($"tool-{tool}", Icons.For(tool), theme, State.Tool == tool,
                (w, a) => Update(a, (v, c) => v.SelectTool(t, w, c)), tool.Label(), tool.Key()));
            if (tool is Tool.Select or Tool.Eraser or Tool.Ellipse)
            {
                rail = rail.Child(Div().W(Px(22)).H(Px(1)).My(Px(4)).Bg(theme.Separator));
            }
        }
        return rail.Child(Div().Flex1()).Child(ColorWells(theme, cx));
    }

    private Div ColorWells(Theme theme, Context<PaintWindow> cx)
    {
        Div Well(string id, PaintColor color, ColorSlot slot) =>
            Div()
                .WithId(id)
                .Absolute()
                .Size(Px(22))
                .Rounded(Px(5))
                .Bg(color.ToHsla())
                .Border1()
                .BorderColor(PickerSlot == slot ? theme.Accent : theme.Border)
                .Shadow(PickerSlot == slot ? [new BoxShadow(theme.FocusRing, new Point<Pixels>(Px(0), Px(0)), Px(0), Px(3), false)] : theme.ControlShadow)
                .OnClick((_, w, a) => Update(a, (v, c) => v.OpenColorPicker(slot, w, c)))
                .Tooltip((_, _) => Controls.Tooltip(theme, slot == ColorSlot.Primary ? $"Primary color {color.Hex}" : $"Secondary color {color.Hex}", "Click to edit · X swaps"));

        return Div()
            .Relative()
            .Size(Px(38))
            .FlexShrink0()
            .Child(Well("secondary", State.Secondary, ColorSlot.Secondary).Left(Px(14)).Top(Px(14)))
            .Child(Well("primary", State.Primary, ColorSlot.Primary).Left(Px(2)).Top(Px(2)))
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
                    .Tooltip((_, _) => Controls.Tooltip(theme, "Swap colors", "X")))
            .When(PickerSlot is not null, d => d.Child(
                Div().Absolute().Left(Px(50)).Bottom(Px(4)).Child(
                    Deferred(Anchored().WithAnchor(Anchor.BottomLeft).SnapToWindowWithMargin(Edges<Pixels>.All(Px(8))).Child(ColorPickerPopover(theme, PickerSlot!.Value, cx))))));
    }

    // ---- Options and palette bar -------------------------------------------------------------------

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
            options = options
                .Child(Label("Size"))
                .Child(Controls.Slider("width", theme, 132, State.Width, PaintState.MinStrokeWidth, PaintState.MaxStrokeWidth, _widthDrag,
                    (value, _, a) => Update(a, (v, c) =>
                    {
                        v.State.Width = value;
                        c.Notify();
                    })))
                .Child(Value($"{Num(State.Width)} px"));
        }
        if (tool.HasEdge())
        {
            options = options.Child(Controls.Segmented("edge", theme, ["Soft", "Hard"], State.Edge == BrushTip.Soft ? 0 : 1, (i, _, a) => Update(a, (v, c) =>
            {
                v.State.Edge = i == 0 ? BrushTip.Soft : BrushTip.Hard;
                c.Notify();
            })));
        }
        switch (tool)
        {
            case Tool.Rectangle or Tool.Ellipse:
                options = options.Child(Controls.Segmented("shape-style", theme, ["Outline", "Filled"], State.ShapeStyle == ShapeStyle.Outline ? 0 : 1, (i, _, a) => Update(a, (v, c) =>
                {
                    v.State.ShapeStyle = i == 0 ? ShapeStyle.Outline : ShapeStyle.Filled;
                    c.Notify();
                }))).Child(Hint(theme, "Shift for a square or circle"));
                break;
            case Tool.Line:
                options = options.Child(Hint(theme, "Shift snaps to 45°"));
                break;
            case Tool.Pencil or Tool.Brush or Tool.Eraser:
                options = options.Child(Hint(theme, "[ and ] change the size"));
                break;
            case Tool.Fill:
                options = options
                    .Child(Label("Tolerance"))
                    .Child(Controls.Slider("tolerance", theme, 132, State.FillTolerance, 0, 128, _toleranceDrag, (value, _, a) => Update(a, (v, c) =>
                    {
                        v.State.FillTolerance = (int)MathF.Round(value);
                        c.Notify();
                    })))
                    .Child(Value(State.FillTolerance.ToString(CultureInfo.InvariantCulture)));
                break;
            case Tool.Text:
                options = options
                    .Child(Label("Size"))
                    .Child(Controls.Slider("font-size", theme, 132, State.FontSize, PaintState.MinFontSize, PaintState.MaxFontSize, _fontDrag, (value, _, a) => Update(a, (v, c) =>
                    {
                        v.State.FontSize = MathF.Round(value);
                        v.State.RenderText();
                        c.Notify();
                    })))
                    .Child(Value($"{Num(State.FontSize)} px"))
                    .Child(Hint(theme, State.Text is null ? "Click the canvas to type" : "Return places the text · Esc cancels"));
                break;
            case Tool.Select:
                options = State.Selection is { } selection
                    ? options
                        .Child(Div().TextColor(theme.SecondaryText).Child($"{selection.Rect.Width} × {selection.Rect.Height} px"))
                        .Child(Controls.ToolbarButton("sel-crop", Icons.Crop, theme, true, (w, a) => Update(a, (v, c) =>
                        {
                            v.State.CropToSelection();
                            v.AfterEdit(w, c);
                        }), "Crop to Selection", "Ctrl+Shift+X"))
                        .Child(Controls.ToolbarButton("sel-delete", Icons.Trash, theme, true, (w, a) => Update(a, (v, c) =>
                        {
                            v.State.DeleteSelection();
                            v.AfterEdit(w, c);
                        }), "Delete", "Delete"))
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
            .Child(Palette(theme, cx));
    }

    private static Div Hint(Theme theme, string text) =>
        Div().TextSize(Px(Theme.TextSmall)).TextColor(theme.TertiaryText).MinW0().Truncate().Child(Controls.Shortcut(text));

    private Div Palette(Theme theme, Context<PaintWindow> cx)
    {
        Div Grid(ushort columns) => Div().Grid().GridCols(columns).Gap(Px(3)).FlexShrink0();

        Div palette = Grid(10);
        for (int i = 0; i < PaintState.Palette.Length; i++)
        {
            PaintColor color = PaintState.Palette[i];
            palette = palette.Child(Controls.Swatch($"palette-{i}", color, SwatchSize, theme, (slot, w, a) => Update(a, (v, c) => v.PickColor(slot, color, w, c)), color.Hex));
        }
        Div recent = Grid(5);
        for (int i = 0; i < PaintState.MaxRecentColors; i++)
        {
            if (i < State.RecentColors.Count)
            {
                PaintColor color = State.RecentColors[i];
                recent = recent.Child(Controls.Swatch($"recent-{i}", color, SwatchSize, theme, (slot, w, a) => Update(a, (v, c) => v.PickColor(slot, color, w, c)), color.Hex));
            }
            else
            {
                recent = recent.Child(Controls.EmptySwatch(SwatchSize, theme));
            }
        }
        return Div()
            .Flex()
            .ItemsCenter()
            .Gap(Px(10))
            .FlexShrink0()
            .Child(palette)
            .Child(Controls.VerticalSeparator(theme, 28))
            .Child(Div().WithId("recent").Child(recent).Tooltip((_, _) => Controls.Tooltip(theme, "Recent colors")));
    }

    // ---- Status bar ----------------------------------------------------------------------------------

    private Div StatusBar(Theme theme, Context<PaintWindow> cx)
    {
        Document doc = State.Document;
        (int w, int h) = ResizePreview ?? (doc.Width, doc.Height);
        Div Item(string text) => Div().FlexShrink0().Child(text);
        Div status = Div()
            .Flex()
            .ItemsCenter()
            .H(Px(StatusHeight))
            .FlexShrink0()
            .Px(Px(12))
            .Gap(Px(16))
            .Bg(theme.WindowBackground)
            .BorderT1()
            .BorderColor(theme.Separator)
            .TextSize(Px(Theme.TextSmall))
            .TextColor(theme.SecondaryText)
            .Child(Item($"{w} × {h} px"))
            .Child(Item(State.HoverPixel is var (x, y) ? $"{x}, {y}" : "—").W(Px(64)))
            .When(State.Selection is not null, d => d.Child(Item($"Selection {State.Selection!.Rect.Width} × {State.Selection.Rect.Height}")))
            .When(_notice is not null, d => d.Child(Div().TextColor(theme.Text).Truncate().MinW0().Child(_notice!)))
            .Child(Div().Flex1());

        float zoom = State.Viewport.Zoom;
        return status
            .Child(Controls.Checkbox("pixel-grid", theme, "Pixel grid", State.PixelGrid, (_, a) => Update(a, (v, c) =>
            {
                v.State.PixelGrid = !v.State.PixelGrid;
                c.Notify();
            })).Tooltip((_, _) => Controls.Tooltip(theme, $"Lines between pixels from {Num(Viewport.PixelGridZoom * 100)}% zoom", Controls.Shortcut("Ctrl+'"))))
            .Child(
                Div()
                    .Flex()
                    .ItemsCenter()
                    .Gap(Px(2))
                    .Child(SmallButton("zoom-out", Icons.Minus, theme, (_, a) => Update(a, (v, c) => v.ZoomStep(-1, c)), "Zoom Out", "Ctrl+-"))
                    .Child(Div().W(Px(44)).TextCenter().TextColor(theme.Text).Child(ZoomLabel(zoom)))
                    .Child(SmallButton("zoom-in", Icons.Plus, theme, (_, a) => Update(a, (v, c) => v.ZoomStep(1, c)), "Zoom In", "Ctrl+="))
                    .Child(SmallButton("zoom-fit", Icons.Fit, theme, (_, a) => Update(a, (v, c) => v.ZoomFit(c)), "Zoom to Fit", "Ctrl+0"))
                    .Child(
                        Div()
                            .WithId("zoom-100")
                            .Px(Px(6))
                            .H(Px(18))
                            .Flex()
                            .ItemsCenter()
                            .Rounded(Px(4))
                            .TextColor(theme.SecondaryText)
                            .Hover(s => s.Bg(theme.RowHover.Opacity(1.6f)).TextColor(theme.Text))
                            .Child("1:1")
                            .OnClick((_, _, a) => Update(a, (v, c) => v.ZoomActual(c)))
                            .Tooltip((_, _) => Controls.Tooltip(theme, "Actual Size", Controls.Shortcut("Ctrl+1")))));
    }

    private static Div SmallButton(string id, byte[] icon, Theme theme, Action<Window, App> onClick, string tooltip, string shortcut) =>
        Div()
            .WithId(id)
            .Flex()
            .ItemsCenter()
            .JustifyCenter()
            .Size(Px(20))
            .Rounded(Px(4))
            .Hover(s => s.Bg(theme.RowHover.Opacity(1.6f)))
            .Child(Icons.Icon(icon, 13, theme.SecondaryText))
            .OnClick((_, w, a) => onClick(w, a))
            .Tooltip((_, _) => Controls.Tooltip(theme, tooltip, Controls.Shortcut(shortcut)));

    /// <summary>Updates this view from a control's handler.</summary>
    private void Update(App app, Action<PaintWindow, Context<PaintWindow>> update) => _self?.Update(app, update);
}
