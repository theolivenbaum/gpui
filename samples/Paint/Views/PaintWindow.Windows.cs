namespace Gpui.Samples.Paint;

/// <summary>
/// The Windows 11 style, after Windows 11 Paint: a 48 px caption row with the app icon, the File / Edit / View menus,
/// Save / Undo / Redo and the title before the caption buttons, then a command bar of labelled groups (Selection,
/// Image, Tools, Brushes, Shapes, Size, Colors) in place of macOS's tool rail and options bar.
/// </summary>
public sealed partial class PaintWindow
{
    private const float CaptionHeight = 48;
    private const float RibbonHeight = 100;
    private const float RibbonButtonSize = 30;

    private readonly SliderDrag _zoomDrag = new();

    private Div WindowsChrome(Window window, Theme theme, Context<PaintWindow> cx) =>
        Div()
            .Flex()
            .FlexCol()
            .WFull()
            .FlexShrink0()
            .Child(CaptionRow(window, theme))
            .Child(Ribbon(theme, cx));

    // ---- Caption row --------------------------------------------------------------------------------

    private Div CaptionRow(Window window, Theme theme)
    {
        bool active = window.IsActive;
        Div MenuButton(PaintMenu menu, string label) =>
            WithMenu(Controls.Button($"menu-{menu}", theme, label, (_, _, a) => Update(a, (v, c) => v.ToggleMenu(menu, c)), kind: ButtonKind.Toolbar,
                state: OpenMenu == menu ? ControlState.Pressed : ControlState.Normal).Px(Px(10)).Occlude(), menu, theme);
        Div Quick(string id, IconSource icon, Action<ClickEvent, Window, App> onClick, bool enabled, string tooltip) =>
            Controls.IconButton(id, theme, icon, onClick, state: Enabled(enabled), tooltip: tooltip).Occlude();

        Div title = Div()
            .Ml(Px(16))
            .MinW0()
            .Truncate()
            .TextSize(Px(12))
            .TextColor(active ? theme.Text : theme.TertiaryText)
            .Child($"{(State.IsModified ? "*" : "")}{Path.GetFileNameWithoutExtension(State.DocumentName)} - Paint");

        return Div()
            .WithId("titlebar")
            .WindowControlArea(WindowControlArea.Drag)
            .OnMouseDown(MouseButton.Left, (e, w, _) =>
            {
                if (e.ClickCount == 2)
                {
                    w.Zoom();
                }
            })
            .Flex()
            .FlexRow()
            .ItemsCenter()
            .H(Px(CaptionHeight))
            .WFull()
            .FlexShrink0()
            .Pl(Px(14))
            .Child(Div().Flex().ItemsCenter().JustifyCenter().Size(Px(20)).Mr(Px(10)).FlexShrink0()
                .Child(Controls.Icon(Symbol.Palette, active ? theme.Accent : theme.TertiaryText, 20)))
            .Child(MenuButton(PaintMenu.File, "File"))
            .Child(MenuButton(PaintMenu.Edit, "Edit"))
            .Child(MenuButton(PaintMenu.View, "View"))
            .Child(Controls.Separator(theme, Gpui.Orientation.Vertical, 20).Mx(Px(8)))
            .Child(Quick("save", Icons.Floppy, On((v, w, c) => v.Save(false, w, c)), true, $"Save ({Controls.Shortcut("Ctrl+S")})"))
            .Child(Quick("undo", Symbol.Undo, On((v, w, c) => v.UndoStep(w, c)), State.CanUndo, $"{UndoTooltip} ({Controls.Shortcut("Ctrl+Z")})"))
            .Child(Quick("redo", Symbol.Redo, On((v, w, c) => v.RedoStep(w, c)), State.CanRedo, $"{RedoTooltip} ({Controls.Shortcut("Ctrl+Y")})"))
            .Child(title)
            .Child(Div().Flex1())
            .Child(WindowChrome.CaptionButtons(window, theme).SelfStart());
    }

    // ---- Command bar -----------------------------------------------------------------------------------

    private Div Ribbon(Theme theme, Context<PaintWindow> cx)
    {
        Div Separator() => Div().W(Px(1)).My(Px(14)).FlexShrink0().Bg(theme.Separator);
        return Div()
            .WithId("command-bar")
            .Flex()
            .FlexRow()
            .H(Px(RibbonHeight))
            .WFull()
            .FlexShrink0()
            .Px(Px(6))
            .OverflowHidden()
            .Child(Group(theme, "Selection", SelectionGroup(theme)))
            .Child(Separator())
            .Child(Group(theme, "Image", ImageGroup(theme, cx)))
            .Child(Separator())
            .Child(Group(theme, "Tools", ToolsGroup(theme)))
            .Child(Separator())
            .Child(Group(theme, "Brushes", LargeTool(theme, Tool.Brush, Icons.Brush)))
            .Child(Separator())
            .Child(Group(theme, "Shapes", ShapesGroup(theme)))
            .Child(Separator())
            .Child(Group(theme, SizeGroupLabel(State.Tool), SizeGroup(theme)))
            .Child(Separator())
            .Child(Group(theme, "Colors", ColorsGroup(theme, cx)));
    }

    /// <summary>A labelled group of the command bar: its controls, and the name below them.</summary>
    private static Div Group(Theme theme, string label, Div content) =>
        Div()
            .Flex()
            .FlexCol()
            .ItemsCenter()
            .FlexShrink0()
            .Px(Px(10))
            .Pt(Px(8))
            .Pb(Px(6))
            .Child(Div().Flex().FlexRow().ItemsCenter().Flex1().Child(content))
            .Child(Div().TextSize(Px(12)).TextColor(theme.SecondaryText).WhitespaceNowrap().Child(label));

    /// <summary>
    /// A tool button of the command bar: a subtle button that, while its tool is selected, keeps a subtle fill and an
    /// accent glyph (Paint's selected tool).
    /// </summary>
    private Div RibbonButton(string id, Theme theme, IconSource icon, bool selected, Action<ClickEvent, Window, App> onClick, string tooltip,
        float width = RibbonButtonSize, float height = RibbonButtonSize, float glyph = 18, ControlState state = ControlState.Normal)
    {
        bool disabled = state == ControlState.Disabled;
        Div button = Div()
            .WithId(id)
            .Flex()
            .ItemsCenter()
            .JustifyCenter()
            .W(Px(width))
            .H(Px(height))
            .FlexShrink0()
            .Rounded(Px(theme.Metrics.ControlRadius))
            .When(selected, d => d.Bg(theme.Selection).Border1().BorderColor(theme.Border))
            .Interactive(state, s => s.Bg(selected ? theme.Selection : theme.RowHover), s => s.Bg(theme.RowHover.Opacity(0.65f)))
            .Child(Controls.Icon(icon, disabled ? theme.DisabledText : selected ? theme.Accent : theme.Text, glyph))
            .WithTooltip(theme, tooltip);
        return disabled ? button : button.OnMouseDown(MouseButton.Left, (_, w, _) => w.PreventDefault()).OnClick(onClick);
    }

    private Div ToolButton(Theme theme, Tool tool, float width = RibbonButtonSize, float height = RibbonButtonSize, float glyph = 18) =>
        RibbonButton($"tool-{tool}", theme, Icons.For(tool), State.Tool == tool, On((v, w, c) => v.SelectTool(tool, w, c)),
            $"{tool.Label()} ({tool.Key().ToUpperInvariant()})", width, height, glyph);

    /// <summary>A tall button: the tool's glyph with a chevron under it, like Paint's Selection and Brushes buttons.</summary>
    private Div LargeTool(Theme theme, Tool tool, byte[] icon)
    {
        bool selected = State.Tool == tool;
        return Div()
            .WithId($"tool-{tool}")
            .Flex()
            .FlexCol()
            .ItemsCenter()
            .JustifyCenter()
            .Gap(Px(4))
            .W(Px(48))
            .H(Px(64))
            .Rounded(Px(theme.Metrics.ControlRadius))
            .When(selected, d => d.Bg(theme.Selection).Border1().BorderColor(theme.Border))
            .Interactive(ControlState.Normal, s => s.Bg(selected ? theme.Selection : theme.RowHover), s => s.Bg(theme.RowHover.Opacity(0.65f)))
            .Child(Icons.Icon(icon, 24, selected ? theme.Accent : theme.Text))
            .Child(Controls.Icon(Symbol.ChevronDown, theme.SecondaryText, 12))
            .WithTooltip(theme, $"{tool.Label()} ({tool.Key().ToUpperInvariant()})")
            .OnMouseDown(MouseButton.Left, (_, w, _) => w.PreventDefault())
            .OnClick(On((v, w, c) => v.SelectTool(tool, w, c)));
    }

    private Div SelectionGroup(Theme theme) => LargeTool(theme, Tool.Select, Icons.Select);

    private Div ImageGroup(Theme theme, Context<PaintWindow> cx)
    {
        bool hasSelection = State.Selection is not null;
        Div rotate = Div()
            .WithId("rotate")
            .Flex()
            .ItemsCenter()
            .JustifyCenter()
            .Gap(Px(2))
            .W(Px(64))
            .H(Px(RibbonButtonSize))
            .Rounded(Px(theme.Metrics.ControlRadius))
            .When(OpenMenu == PaintMenu.Rotate, d => d.Bg(theme.RowHover))
            .Interactive(ControlState.Normal, s => s.Bg(theme.RowHover), s => s.Bg(theme.RowHover.Opacity(0.65f)))
            .Child(Icons.Icon(Icons.RotateRight, 18, theme.Text))
            .Child(Controls.Icon(Symbol.ChevronDown, theme.SecondaryText, 12))
            .WithTooltip(theme, hasSelection ? "Rotate or flip the selection" : "Rotate or flip the image")
            .OnMouseDown(MouseButton.Left, (_, w, _) => w.PreventDefault())
            .OnClick((_, _, a) => Update(a, (v, c) => v.ToggleMenu(PaintMenu.Rotate, c)));
        Div resize = RibbonButton("canvas-size", theme, Icons.Resize, SizePopoverOpen, On((v, w, c) => v.ToggleSizePopover(w, c)), "Resize canvas");
        return Div()
            .Flex()
            .FlexCol()
            .Gap(Px(4))
            .Child(Div().Flex().FlexRow().Gap(Px(4))
                .Child(RibbonButton("crop", theme, Icons.Crop, false, On((v, w, c) => v.Crop(w, c)), $"Crop to selection ({Controls.Shortcut("Ctrl+Shift+X")})",
                    state: Enabled(hasSelection)))
                .Child(WithSizePopover(resize, theme, cx, Anchor.TopLeft)))
            .Child(WithMenu(rotate, PaintMenu.Rotate, theme));
    }

    private Div ToolsGroup(Theme theme) =>
        Div()
            .Grid()
            .GridCols(3)
            .Gap(Px(4))
            .Child(ToolButton(theme, Tool.Pencil))
            .Child(ToolButton(theme, Tool.Fill))
            .Child(ToolButton(theme, Tool.Text))
            .Child(ToolButton(theme, Tool.Eraser))
            .Child(ToolButton(theme, Tool.Eyedropper))
            .Child(RibbonButton("magnifier", theme, Symbol.Search, false, (_, _, a) => Update(a, (v, c) => v.ZoomStep(1, c)), $"Zoom in ({Controls.Shortcut("Ctrl+=")})"));

    private Div ShapesGroup(Theme theme)
    {
        bool shape = State.Tool is Tool.Rectangle or Tool.Ellipse;
        return Div()
            .Flex()
            .FlexCol()
            .ItemsCenter()
            .Gap(Px(6))
            .Child(
                Div()
                    .Flex()
                    .FlexRow()
                    .Gap(Px(2))
                    .P(Px(2))
                    .Rounded(Px(theme.Metrics.ControlRadius))
                    .Bg(theme.Recess)
                    .Border1()
                    .BorderColor(theme.Separator)
                    .Child(ToolButton(theme, Tool.Line, 28, 26, 17))
                    .Child(ToolButton(theme, Tool.Rectangle, 28, 26, 17))
                    .Child(ToolButton(theme, Tool.Ellipse, 28, 26, 17)))
            .Child(Controls.Segmented<ShapeStyle>("shape-style", theme, [new(ShapeStyle.Outline, "Outline"), new(ShapeStyle.Filled, "Fill")], State.ShapeStyle,
                (style, _, a) => Update(a, (v, c) =>
                {
                    v.State.ShapeStyle = style;
                    c.Notify();
                }), state: Enabled(shape), size: ControlSize.Small));
    }

    private static string SizeGroupLabel(Tool tool) => tool switch
    {
        Tool.Fill => "Tolerance",
        Tool.Text => "Font size",
        Tool.Select or Tool.Eyedropper => "Size",
        Tool.Pencil or Tool.Brush or Tool.Eraser or Tool.Line or Tool.Rectangle or Tool.Ellipse => "Size",
    };

    private Div SizeGroup(Theme theme)
    {
        Tool tool = State.Tool;
        (Div slider, string value) = tool switch
        {
            Tool.Fill => (ToleranceSlider(theme, 132), State.FillTolerance.ToString(System.Globalization.CultureInfo.InvariantCulture)),
            Tool.Text => (FontSizeSlider(theme, 132), $"{Num(State.FontSize)} px"),
            Tool.Select or Tool.Eyedropper or Tool.Pencil or Tool.Brush or Tool.Eraser or Tool.Line or Tool.Rectangle or Tool.Ellipse =>
                (WidthSlider(theme, 132), tool.HasWidth() ? $"{Num(State.Width)} px" : "—"),
        };
        Div below = tool.HasEdge()
            ? EdgeChoice(theme, ControlSize.Small)
            : Div().H(Px(theme.Metrics.SmallControlHeight)).Flex().ItemsCenter().TextSize(Px(12)).TextColor(theme.TertiaryText).Child(tool switch
            {
                Tool.Select => "Drag to select",
                Tool.Text => State.Text is null ? "Click to type" : "Enter places it",
                Tool.Fill => "How alike colors fill",
                Tool.Eyedropper => "Click a color",
                Tool.Line => "Shift snaps to 45°",
                Tool.Rectangle or Tool.Ellipse => "Shift keeps it square",
                Tool.Pencil or Tool.Brush or Tool.Eraser => "",
            });
        return Div()
            .Flex()
            .FlexCol()
            .ItemsCenter()
            .Gap(Px(2))
            .Child(Div().Flex().FlexRow().ItemsCenter().Gap(Px(6))
                .Child(Icons.Icon(Icons.Thickness, 18, tool.HasWidth() || tool is Tool.Fill or Tool.Text ? theme.Text : theme.DisabledText))
                .Child(slider)
                .Child(Div().W(Px(40)).TextSize(Px(12)).TextColor(theme.SecondaryText).Child(value)))
            .Child(below);
    }

    private Div ColorsGroup(Theme theme, Context<PaintWindow> cx)
    {
        const float size = 18;
        Div palette = Div().Grid().GridCols(10).Gap(Px(4)).FlexShrink0();
        for (int i = 0; i < PaintState.Palette.Length; i++)
        {
            palette = palette.Child(PaletteSwatch($"palette-{i}", theme, PaintState.Palette[i], size, SwatchShape.Circle));
        }
        for (int i = 0; i < PaintState.MaxRecentColors; i++)
        {
            palette = palette.Child(i < State.RecentColors.Count
                ? PaletteSwatch($"recent-{i}", theme, State.RecentColors[i], size, SwatchShape.Circle)
                : EmptySwatch(theme, size, SwatchShape.Circle));
        }

        // Color 1 (larger, ringed) and Color 2, as in Paint.
        Div Well(ColorSlot slot, float diameter) =>
            Div()
                .Flex()
                .ItemsCenter()
                .JustifyCenter()
                .Size(Px(40))
                .Rounded(Px(20))
                .When(slot == ColorSlot.Primary, d => d.Border2().BorderColor(theme.Accent))
                .Child(ColorWell(slot == ColorSlot.Primary ? "primary" : "secondary", theme, State.ColorFor(slot), slot, diameter, SwatchShape.Circle));

        Div wells = Div()
            .Flex()
            .FlexRow()
            .ItemsCenter()
            .Gap(Px(4))
            .Child(Well(ColorSlot.Primary, 30))
            .Child(Well(ColorSlot.Secondary, 24))
            .Child(RibbonButton("swap-colors", theme, Icons.Swap, false, (_, _, a) => Update(a, (v, c) =>
            {
                v.State.SwapColors();
                c.Notify();
            }), "Swap colors (X)", 24, 24, 14));
        Div edit = RibbonButton("edit-colors", theme, Symbol.Palette, PickerSlot is not null, On((v, w, c) => v.OpenColorPicker(ColorSlot.Primary, w, c)),
            "Edit colors", 44, 64, 22);
        Div picker = Div().Flex().FlexCol().FlexShrink0().Child(edit);
        if (PickerSlot is { } slot)
        {
            picker = picker.Child(Controls.Attached(ColorPickerPopover(theme, slot, cx), Anchor.TopRight, 6));
        }
        return Div()
            .Flex()
            .FlexRow()
            .ItemsCenter()
            .Gap(Px(12))
            .Child(wells)
            .Child(palette)
            .Child(picker);
    }
}
