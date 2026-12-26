namespace Gpui.Samples.Ui;

public sealed record SheetConfirm : IAction;
public sealed record SheetCancel : IAction;

public enum MenuEntryKind : byte
{
    Normal,
    /// <summary>A destructive command, in red.</summary>
    Destructive,
    Separator,
    /// <summary>A small non-interactive heading.</summary>
    Header,
}

/// <summary>One row of <see cref="Controls.Menu"/>.</summary>
public sealed record MenuEntry(string Id, string Label, Action<Window, App>? Action = null)
{
    public IconSource? Icon { get; init; }
    /// <summary>A shortcut hint shown at the right (already platform-formatted, see <see cref="Controls.Shortcut"/>).</summary>
    public string? Shortcut { get; init; }
    public bool Enabled { get; init; } = true;
    /// <summary>Draws a check mark (a toggled option).</summary>
    public bool Checked { get; init; }
    public MenuEntryKind Kind { get; init; }

    public static MenuEntry Separator { get; } = new("separator", "") { Kind = MenuEntryKind.Separator };

    public static MenuEntry Header(string label) => new("header", label) { Kind = MenuEntryKind.Header };
}

/// <summary>How <see cref="Controls.Dialog"/> lays out its card.</summary>
public enum DialogLayout : byte
{
    /// <summary>A confirmation: macOS's centered alert, Fluent's ContentDialog.</summary>
    Alert,
    /// <summary>A left-aligned title and description over a content slot (a form), the buttons in the footer.</summary>
    Form,
}

public enum SheetTone : byte
{
    Normal,
    /// <summary>The confirm button is a destructive action.</summary>
    Destructive,
}

/// <summary>What a confirmation sheet says and the labels of its buttons.</summary>
public sealed record SheetSpec(string Title, string ConfirmLabel)
{
    public string? Message { get; init; }
    /// <summary>The icon above the title on macOS (Windows dialogs have none).</summary>
    public IconSource? Icon { get; init; }
    /// <summary>The dismiss button; null for a sheet with only the confirm button.</summary>
    public string? CancelLabel { get; init; } = "Cancel";
    public SheetTone Tone { get; init; }
}

public static partial class Controls
{
    /// <summary>The key context of a sheet; <see cref="BindKeys"/> binds Return to <see cref="SheetConfirm"/> and Escape to <see cref="SheetCancel"/> in it.</summary>
    public const string SheetContext = "UiSheet";

    /// <summary>A tooltip bubble: the label and, dimmer, a shortcut.</summary>
    public static Div Tooltip(Theme theme, string text, string? shortcut = null) =>
        Div()
            .Flex()
            .FlexRow()
            .ItemsCenter()
            .Gap(Px(6))
            .Px(Px(8))
            .Py(Px(theme.IsWindows ? 5 : 4))
            .Rounded(Px(theme.IsWindows ? 4 : theme.Metrics.SmallRadius + 1))
            .Bg(theme.Popover)
            .Border1()
            .BorderColor(theme.IsWindows ? (theme.IsDark ? Theme.FromHex(0x000000, 0.25f) : Theme.FromHex(0x000000, 0.06f)) : theme.Separator)
            .Shadow(theme.TooltipShadow)
            .FontFamily(theme.Font)
            .TextSize(Px(theme.IsWindows ? 12 : theme.Metrics.CaptionText + 1))
            .TextColor(theme.Text)
            .WhitespaceNowrap()
            .Child(text)
            .When(shortcut is not null, d => d.Child(Div().TextColor(theme.SecondaryText).Child(shortcut!)));

    /// <summary>A popover / flyout surface: the popover fill, a hairline, the card radius and the flyout shadow. Add content.</summary>
    public static Div Popover(Theme theme) =>
        Div()
            .Flex()
            .FlexCol()
            .Rounded(Px(theme.Metrics.CardRadius))
            .Bg(theme.Popover)
            .Border1()
            .BorderColor(theme.IsWindows ? (theme.IsDark ? Theme.FromHex(0x000000, 0.3f) : Theme.FromHex(0x000000, 0.08f)) : theme.Separator)
            .Shadow(theme.PopoverShadow)
            .FontFamily(theme.Font)
            .TextSize(Px(theme.Metrics.BodyText))
            .TextColor(theme.Text);

    /// <summary>
    /// A menu (context menu, dropdown): rows with an icon, label and shortcut, separators and headers. macOS rows
    /// highlight with the accent; Fluent rows (32 px) with a subtle fill. A click runs the item's action, then
    /// <paramref name="dismiss"/>; a press outside the menu calls <paramref name="dismiss"/> too. <paramref name="header"/>
    /// goes above the rows with a full-width separator under it: Windows 11's row of common commands
    /// (<see cref="MenuIconRow"/>), a search field, a title.
    /// </summary>
    public static Div Menu(ElementId id, Theme theme, IReadOnlyList<MenuEntry> items, Action<Window, App> dismiss, float minWidth = 200,
        int highlighted = -1, IIntoElement? header = null)
    {
        bool win = theme.IsWindows;
        bool anyIcon = false, anyCheck = false;
        foreach (MenuEntry item in items)
        {
            anyIcon |= item.Icon is not null;
            anyCheck |= item.Checked;
        }
        Div menu = Popover(theme)
            .WithId(id)
            .MinW(Px(minWidth))
            .P(Px(win ? 4 : 5))
            .OnMouseDownOut((_, w, cx) => dismiss(w, cx));
        if (header is not null)
        {
            menu = menu
                .Child(header)
                .Child(Div().H(Px(1)).Mx(Px(win ? -4 : -5)).My(Px(win ? 2 : 4)).Bg(theme.Separator));
        }
        for (int i = 0; i < items.Count; i++)
        {
            MenuEntry item = items[i];
            switch (item.Kind)
            {
                case MenuEntryKind.Separator:
                    menu = menu.Child(Div().H(Px(1)).Mx(Px(win ? -4 : 6)).My(Px(win ? 2 : 4)).Bg(theme.Separator));
                    continue;
                case MenuEntryKind.Header:
                    menu = menu.Child(Div().Px(Px(win ? 12 : 8)).Pt(Px(6)).Pb(Px(3)).TextSize(Px(win ? 12 : 11)).FontWeight(FontWeight.Semibold)
                        .TextColor(theme.SecondaryText).Child(item.Label));
                    continue;
                case MenuEntryKind.Normal or MenuEntryKind.Destructive:
                    break;
            }
            bool enabled = item.Enabled && item.Action is not null;
            Hsla fg = !enabled ? theme.DisabledText : item.Kind == MenuEntryKind.Destructive ? theme.Red : theme.Text;
            Hsla iconColor = !enabled ? theme.DisabledText : item.Kind == MenuEntryKind.Destructive ? theme.Red : win ? theme.Text : theme.SecondaryText;
            Action<StyleRefinement> hover = win
                ? s => s.Bg(theme.RowHover)
                : s => s.Bg(theme.Accent).TextColor(theme.OnAccent);
            Div row = Div()
                .WithId(ElementId.Named(item.Id, (ulong)i))
                .Group("ui-menu-item")
                .Flex()
                .FlexRow()
                .ItemsCenter()
                .Gap(Px(win ? 12 : 8))
                .H(Px(win ? 32 : 24))
                .Px(Px(win ? 12 : 8))
                .Rounded(Px(win ? 4 : 4))
                .TextColor(fg)
                .WhitespaceNowrap()
                .When(enabled, d => d.Interactive(i == highlighted ? ControlState.Hovered : ControlState.Normal, hover, s => s.Bg(win ? theme.RowHover.Opacity(0.65f) : theme.AccentPressed)));
            if (anyCheck)
            {
                row = row.Child(Div().Size(Px(14)).FlexShrink0().When(item.Checked, d => d.Child(Icon(Symbol.Check, fg, 14)
                    .When(!win && enabled, s => s.GroupHover("ui-menu-item", h => h.TextColor(theme.OnAccent))))));
            }
            if (anyIcon)
            {
                float glyphSize = win ? 16 : 14;
                Hsla glyphColor = item.Icon is null ? Hsla.TransparentBlack : !win && enabled && i == highlighted ? theme.OnAccent : iconColor;
                SvgElement glyph = Icon(item.Icon ?? Symbol.Plus, glyphColor, glyphSize);
                row = row.Child(!win && enabled && item.Icon is not null ? glyph.GroupHover("ui-menu-item", h => h.TextColor(theme.OnAccent)) : glyph);
            }
            row = row.Child(Div().Flex1().Child(item.Label));
            if (item.Shortcut is { } shortcut)
            {
                row = row.Child(Div().Pl(Px(16)).TextSize(Px(win ? 12 : theme.Metrics.BodyText)).TextColor(enabled ? theme.SecondaryText : theme.DisabledText)
                    .When(!win && enabled, d => d.GroupHover("ui-menu-item", h => h.TextColor(theme.OnAccent.Opacity(0.85f))))
                    .Child(shortcut));
            }
            if (enabled)
            {
                Action<Window, App> action = item.Action!;
                row = row.OnClick((_, w, cx) =>
                {
                    dismiss(w, cx);
                    action(w, cx);
                });
            }
            menu = menu.Child(row);
        }
        return menu;
    }

    /// <summary>
    /// A row of icon buttons for <see cref="Menu"/>'s header: Windows 11's cut / copy / rename / share / delete strip at
    /// the top of a context menu. Each entry shows its <see cref="MenuEntry.Icon"/> with its label as the tooltip; a
    /// click calls <paramref name="dismiss"/>, then the entry's action. Disabled entries are dimmed.
    /// </summary>
    public static Div MenuIconRow(ElementId id, Theme theme, IReadOnlyList<MenuEntry> commands, Action<Window, App> dismiss)
    {
        Div row = Div().WithId(id).Flex().FlexRow().ItemsCenter().JustifyBetween().Gap(Px(4)).Px(Px(theme.IsWindows ? 4 : 2)).Py(Px(2));
        for (int i = 0; i < commands.Count; i++)
        {
            MenuEntry command = commands[i];
            if (command.Kind is MenuEntryKind.Separator or MenuEntryKind.Header)
            {
                continue;
            }
            bool enabled = command.Enabled && command.Action is not null;
            Action<Window, App>? action = command.Action;
            row = row.Child(IconButton(ElementId.Named(command.Id, (ulong)i), theme, command.Icon ?? Symbol.More,
                enabled ? (_, w, cx) =>
                {
                    dismiss(w, cx);
                    action!(w, cx);
                } : null,
                state: enabled ? ControlState.Normal : ControlState.Disabled, tooltip: command.Shortcut is { } keys ? $"{command.Label} ({keys})" : command.Label,
                color: command.Kind == MenuEntryKind.Destructive && enabled ? theme.Red : null));
        }
        return row;
    }

    /// <summary>Shows <paramref name="menu"/> at a window position (a context menu at the pointer), kept inside the window, above other content.</summary>
    public static IIntoElement ContextMenu(Point<Pixels> position, Div menu) =>
        Deferred(Anchored().Position(position).SnapToWindowWithMargin(Edges<Pixels>.All(Px(8))).Child(menu)).WithPriority(1);

    /// <summary>
    /// Shows <paramref name="popover"/> attached to its parent element: place it as the last child of a
    /// <c>.Relative()</c> trigger. <paramref name="anchor"/> is the popover's corner that meets the trigger's matching
    /// bottom corner: <see cref="Anchor.TopLeft"/> hangs it below the trigger, left edges aligned;
    /// <see cref="Anchor.TopRight"/> below, right edges aligned; <see cref="Anchor.TopCenter"/> below, centered; the
    /// bottom anchors put it above the trigger instead.
    /// <paramref name="gap"/> separates the two. Kept inside the window (8 px margin), above other content.
    /// </summary>
    public static IIntoElement Attached(Div popover, Anchor anchor = Anchor.TopLeft, float gap = 4)
    {
        // Anchored places its child at its own layout origin, which for an absolute child without insets is the
        // trigger's top-left; a zero-size corner box puts that origin at the right corner of the trigger.
        bool below = anchor is Anchor.TopLeft or Anchor.TopRight or Anchor.TopCenter;
        Div corner = Div().Absolute().Size(Px(0));
        corner = below ? corner.TopFull() : corner.Top0();
        corner = anchor switch
        {
            Anchor.TopRight or Anchor.BottomRight or Anchor.RightCenter => corner.Right0(),
            Anchor.TopCenter or Anchor.BottomCenter or Anchor.Center => corner.Left1_2(),
            Anchor.TopLeft or Anchor.BottomLeft or Anchor.LeftCenter => corner.Left0(),
        };
        Div spaced = below ? Div().Pt(Px(gap)).Child(popover) : Div().Pb(Px(gap)).Child(popover);
        return corner.Child(Deferred(Anchored().WithAnchor(anchor).SnapToWindowWithMargin(Edges<Pixels>.All(Px(8))).Child(spaced)).WithPriority(1));
    }

    // ---- Sheets and dialogs ------------------------------------------------------------------------------------

    /// <summary>
    /// A modal confirmation over the window: a scrim, then a macOS sheet (icon, centered title and message, Cancel and
    /// the confirm button side by side, near the top) or a Fluent ContentDialog (centered; title, message, and a footer
    /// band with the confirm button first). Takes focus via <paramref name="focus"/> (focus it when you show the
    /// sheet): Return confirms, Escape cancels. <paramref name="extra"/> goes between the message and the buttons.
    /// </summary>
    public static IIntoElement Sheet(ElementId id, Theme theme, FocusHandle focus, SheetSpec spec, Action<Window, App> onConfirm,
        Action<Window, App>? onCancel, IIntoElement? extra = null)
    {
        bool destructive = spec.Tone == SheetTone.Destructive;
        Div confirm = Button("sheet-confirm", theme, spec.ConfirmLabel, (_, w, cx) => onConfirm(w, cx),
            kind: destructive ? (theme.IsWindows ? ButtonKind.Primary : ButtonKind.DestructivePrimary) : ButtonKind.Primary,
            size: ControlSize.Large).Flex1();
        Div? cancel = spec.CancelLabel is { } cancelLabel && onCancel is not null
            ? Button("sheet-cancel", theme, cancelLabel, (_, w, cx) => onCancel(w, cx), size: ControlSize.Large).Flex1()
            : null;
        return Deferred(Dialog(id, theme, focus, spec.Title, spec.Message, spec.Icon, theme.IsWindows ? [confirm, cancel] : [cancel, confirm],
            onConfirm, onCancel, extra)).WithPriority(2);
    }

    /// <summary>
    /// The overlay of a sheet or dialog with any buttons: a scrim covering its parent (make the parent
    /// <c>.Relative()</c>, or wrap it in <c>Deferred</c> as <see cref="Sheet"/> does) and the card.
    /// <para><paramref name="buttons"/> (null entries skipped) are given in the style's reading order (Windows: the
    /// primary first; macOS: the default last, rightmost); the dialog sizes them: a Fluent ContentDialog footer shares
    /// its width between them; a macOS alert puts two side by side and stacks more than two vertically, full width,
    /// the default on top (the order reversed); a macOS form right-aligns them at their own width.</para>
    /// <para><see cref="DialogLayout.Alert"/>: macOS's centered alert (icon, title, message), Fluent's ContentDialog.
    /// <see cref="DialogLayout.Form"/>: a left-aligned title, the optional <paramref name="message"/> as a description,
    /// then <paramref name="extra"/> (the form) — for settings and export dialogs. <paramref name="width"/> defaults
    /// to the style's (macOS alert 300, form 480; Windows 420, form 500).</para>
    /// </summary>
    public static Div Dialog(ElementId id, Theme theme, FocusHandle focus, string title, string? message, IconSource? icon,
        IReadOnlyList<Div?> buttons, Action<Window, App>? onConfirm, Action<Window, App>? onCancel, IIntoElement? extra = null,
        float? width = null, DialogLayout layout = DialogLayout.Alert)
    {
        bool win = theme.IsWindows;
        bool form = layout == DialogLayout.Form;
        int count = 0;
        foreach (Div? button in buttons)
        {
            count += button is null ? 0 : 1;
        }
        bool stacked = !win && !form && count > 2;
        Div row = stacked ? Div().Flex().FlexCol().Gap(Px(8)).WFull() : Div().Flex().FlexRow().Gap(Px(8)).WFull().When(!win && form, d => d.JustifyEnd());
        for (int i = 0; i < buttons.Count; i++)
        {
            if ((stacked ? buttons[buttons.Count - 1 - i] : buttons[i]) is { } button)
            {
                row = row.Child(stacked ? button.WFull() : win || !form ? button.Flex1() : button.FlexNone());
            }
        }
        Div card;
        if (win)
        {
            card = Div()
                .Flex()
                .FlexCol()
                .W(Px(width ?? (form ? 500 : 420)))
                .Rounded(Px(theme.Metrics.CardRadius))
                .Bg(theme.IsDark ? Theme.FromHex(0x2b2b2b) : Theme.FromHex(0xffffff))
                .Border1()
                .BorderColor(theme.IsDark ? Theme.FromHex(0xffffff, 0.08f) : Theme.FromHex(0x000000, 0.06f))
                .Shadow(theme.DialogShadow)
                .OverflowHidden()
                .Child(Div()
                    .Flex()
                    .FlexCol()
                    .Gap(Px(form ? 16 : 12))
                    .P(Px(24))
                    .Child(Div().Flex().FlexCol().Gap(Px(form ? 4 : 12))
                        .Child(Div().TextSize(Px(theme.Metrics.SubtitleText)).LineHeight(Px(28)).FontWeight(FontWeight.Semibold).Child(title))
                        .When(message is not null, d => d.Child(Div().TextColor(form ? theme.SecondaryText : theme.Text).Child(message!))))
                    .When(extra is not null, d => d.Child(extra!)))
                .Child(Div()
                    .P(Px(24))
                    .BorderT1()
                    .BorderColor(theme.IsDark ? Theme.FromHex(0x000000, 0.3f) : Theme.FromHex(0x000000, 0.06f))
                    .Bg(theme.WindowBackground)
                    .Child(row));
        }
        else if (form)
        {
            card = Div()
                .Flex()
                .FlexCol()
                .Gap(Px(16))
                .W(Px(width ?? 480))
                .P(Px(20))
                .Rounded(Px(theme.Metrics.CardRadius + 2))
                .Bg(theme.Popover)
                .Border1()
                .BorderColor(theme.Separator)
                .Shadow(theme.DialogShadow)
                .Child(Div().Flex().FlexCol().Gap(Px(2))
                    .Child(Div().TextSize(Px(theme.Metrics.HeadlineText)).FontWeight(FontWeight.Semibold).Child(title))
                    .When(message is not null, d => d.Child(Div().TextSize(Px(12)).TextColor(theme.SecondaryText).Child(message!))))
                .When(extra is not null, d => d.Child(Div().WFull().Child(extra!)))
                .Child(row);
        }
        else
        {
            card = Div()
                .Flex()
                .FlexCol()
                .ItemsCenter()
                .Gap(Px(8))
                .W(Px(width ?? 300))
                .P(Px(18))
                .Rounded(Px(theme.Metrics.CardRadius + 2))
                .Bg(theme.Popover)
                .Border1()
                .BorderColor(theme.Separator)
                .Shadow(theme.DialogShadow)
                .When(icon is not null, d => d.Child(Icon(icon!.Value, theme.SecondaryText, 36).Mb(Px(2))))
                .Child(Div().TextCenter().FontWeight(FontWeight.Semibold).Child(title))
                .When(message is not null, d => d.Child(Div().TextCenter().TextSize(Px(theme.Metrics.CaptionText)).TextColor(theme.SecondaryText).Child(message!)))
                .When(extra is not null, d => d.Child(Div().WFull().Child(extra!)))
                .Child(row.Mt(Px(8)));
        }
        Div overlay = Div()
            .WithId(id)
            .KeyContext(SheetContext)
            .TrackFocus(focus)
            .Absolute()
            .Inset0()
            .Flex()
            .FlexCol()
            .ItemsCenter()
            .When(theme.IsWindows, d => d.JustifyCenter())
            .When(!theme.IsWindows, d => d.Pt(Px(theme.Metrics.ToolbarHeight + 12)))
            .Bg(theme.Scrim)
            .Occlude()
            .FontFamily(theme.Font)
            .TextSize(Px(theme.Metrics.BodyText))
            .TextColor(theme.Text)
            .OnMouseDown(MouseButton.Left, (_, w, _) => w.StopPropagation())
            .Child(card);
        if (onConfirm is not null)
        {
            overlay = overlay.OnAction<SheetConfirm>((_, w, cx) => onConfirm(w, cx));
        }
        if (onCancel is not null)
        {
            overlay = overlay.OnAction<SheetCancel>((_, w, cx) => onCancel(w, cx));
        }
        return overlay;
    }
}

/// <summary>
/// <c>window.Prompt(...)</c> drawn as a themed sheet (<see cref="Controls.Dialog"/>) instead of GPUI's unthemed fallback;
/// <see cref="SampleApp"/> installs it with <c>cx.SetPromptBuilder(PromptSheet.Build)</c>. The first
/// <see cref="PromptButtonKind.Ok"/> answer (else the first) is the primary button and Return; the
/// <see cref="PromptButtonKind.Cancel"/> answer is Escape.
/// </summary>
public sealed class PromptSheet : IPrompt<PromptSheet>
{
    private readonly PromptLevel _level;
    private readonly string _message;
    private readonly string? _detail;
    private readonly IReadOnlyList<PromptButton> _answers;

    private PromptSheet(PromptLevel level, string message, string? detail, IReadOnlyList<PromptButton> answers)
    {
        _level = level;
        _message = message;
        _detail = detail;
        _answers = answers;
    }

    public FocusHandle FocusHandle { get; } = new();

    public static RenderablePromptHandle Build(PromptLevel level, string message, string? detail, IReadOnlyList<PromptButton> answers,
        PromptHandle handle, Window window, App cx)
    {
        Entity<PromptSheet> view = cx.New(() => new PromptSheet(level, message, detail, answers));
        return handle.WithView(view, window, cx);
    }

    private int DefaultIndex()
    {
        for (int i = 0; i < _answers.Count; i++)
        {
            if (_answers[i].Kind == PromptButtonKind.Ok)
            {
                return i;
            }
        }
        return 0;
    }

    private int CancelIndex()
    {
        for (int i = 0; i < _answers.Count; i++)
        {
            if (_answers[i].Kind == PromptButtonKind.Cancel)
            {
                return i;
            }
        }
        return -1;
    }

    public IIntoElement Render(Window window, Context<PromptSheet> cx)
    {
        Theme theme = Theme.For(window);
        int primary = DefaultIndex(), cancel = CancelIndex();
        var buttons = new List<Div?>(_answers.Count);
        for (int i = 0; i < _answers.Count; i++)
        {
            int index = i;
            ButtonKind kind = i == primary ? (_level == PromptLevel.Critical && !theme.IsWindows ? ButtonKind.DestructivePrimary : ButtonKind.Primary) : ButtonKind.Bordered;
            buttons.Add(Controls.Button(ElementId.Named("prompt-answer", (ulong)i), theme, _answers[i].Label,
                cx.Listener<ClickEvent>((_, _, _, c) => c.Emit(new PromptResponse(index))), kind: kind, size: ControlSize.Large).Flex1());
        }
        if (!theme.IsWindows)
        {
            // macOS puts the default button last (rightmost); Windows first.
            Div? first = buttons[primary];
            buttons.RemoveAt(primary);
            buttons.Add(first);
        }
        IconSource icon = _level switch
        {
            PromptLevel.Info => Symbol.Info,
            PromptLevel.Warning or PromptLevel.Critical => Symbol.Warning,
        };
        return Div().SizeFull().Relative().Child(Controls.Dialog("prompt-sheet", theme, FocusHandle, _message, _detail, icon, buttons,
            (_, app) => cx.Entity.Update(app, (_, c) => c.Emit(new PromptResponse(primary))),
            cancel < 0 ? null : (_, app) => cx.Entity.Update(app, (_, c) => c.Emit(new PromptResponse(cancel)))));
    }
}
