namespace Gpui.Samples.DatabaseExplorer;

/// <summary>
/// Paints a <see cref="CodeEditor"/>: the line-number gutter, the current-line highlight, the selection, the
/// highlighted text of the visible lines and the caret, clipped to its bounds; and registers the input handler.
/// Lines are shaped once per text version and theme, and only when they scroll into view.
/// </summary>
internal sealed class CodeEditorElement(Entity<CodeEditor> editor, Theme theme) : Element
{
    public const float FontSize = 13;
    public const float LineHeight = 20;
    private const float Padding = 10;

    protected override LayoutId RequestLayout(GlobalElementId? id, Window window, App cx)
    {
        Style style = Style.Default;
        bool single = editor.Read(cx).Mode == EditorMode.SingleLine;
        style.Size = new SizeOf<Length>(Relative(1), single ? Px(LineHeight) : Relative(1));
        style.FlexGrow = single ? 0 : 1;
        return window.RequestLayout(style, []);
    }

    protected override void Prepaint(GlobalElementId? id, Bounds<Pixels> bounds, Window window, App cx)
    {
    }

    protected override void Paint(GlobalElementId? id, Bounds<Pixels> bounds, Window window, App cx)
    {
        CodeEditor state = editor.Read(cx);
        window.HandleInput(state.FocusHandle, new ElementInputHandler<CodeEditor>(editor, bounds));
        bool focused = state.FocusHandle.IsFocused(window);
        bool sql = state.Mode == EditorMode.Sql;
        TextBuffer buffer = state.Buffer;
        EditorFonts fonts = EditorFonts.Get(cx);
        Font font = sql ? fonts.Mono : fonts.Ui;

        // Gutter wide enough for the largest line number.
        int digits = Math.Max(2, buffer.LineCount.ToString(System.Globalization.CultureInfo.InvariantCulture).Length);
        float gutter = sql ? (digits * fonts.MonoDigitWidth) + 28 : 0;
        float top = bounds.Top.Value + (sql ? Padding - 2 : 0);
        var textBounds = Bounds<Pixels>.FromCorners(
            new Point<Pixels>(Px(bounds.Left.Value + gutter + (sql ? 4 : 0)), Px(top)),
            new Point<Pixels>(bounds.Right, bounds.Bottom));
        state.TextBounds = textBounds;
        state.LineHeightPx = LineHeight;
        state.EnsureLayoutCache(theme);

        float viewportHeight = (bounds.Bottom.Value - top);
        float viewportWidth = textBounds.Size.Width.Value;
        (int caretLine, int caretColumn) = buffer.Position(buffer.Head);
        ShapedLine caretShaped = state.ShapedLine(caretLine, font, theme, cx);
        float caretX = caretShaped.Layout.XForIndex(caretColumn).Value;
        if (state.ScrollToCaret && viewportHeight > 0)
        {
            state.RevealCaret(viewportWidth, viewportHeight, caretX);
        }

        int firstLine = Math.Max(0, (int)(state.ScrollY / LineHeight));
        int lastLine = Math.Min(buffer.LineCount - 1, (int)((state.ScrollY + viewportHeight) / LineHeight) + 1);
        float originX = textBounds.Left.Value - state.ScrollX;
        float LineTop(int line) => top + (line * LineHeight) - state.ScrollY;

        window.WithContentMask(new ContentMask<Pixels>(bounds), () =>
        {
            int selectionStart = buffer.SelectionStart, selectionEnd = buffer.SelectionEnd;
            bool hasSelection = buffer.HasSelection;
            if (sql && focused && !hasSelection)
            {
                window.PaintQuad(PaintQuad.Fill(Rect(bounds.Left.Value, LineTop(caretLine), bounds.Size.Width.Value, LineHeight), theme.RowHover));
            }

            // Gutter numbers.
            if (sql)
            {
                for (int line = firstLine; line <= lastLine; line++)
                {
                    ShapedLine number = state.LineNumber(line, font, theme, line == caretLine && focused ? theme.SecondaryText : theme.TertiaryText, cx);
                    float x = bounds.Left.Value + gutter - 14 - number.Width.Value;
                    number.Paint(new Point<Pixels>(Px(x), Px(LineTop(line))), Px(LineHeight), window);
                }
            }

            window.WithContentMask(new ContentMask<Pixels>(textBounds with { Origin = new Point<Pixels>(textBounds.Left, bounds.Top), Size = new Size<Pixels>(textBounds.Size.Width, bounds.Size.Height) }), () =>
            {
                if (buffer.Text.Length == 0 && state.Placeholder.Length > 0)
                {
                    ShapedLine placeholder = state.PlaceholderLine(font, theme, cx);
                    placeholder.Paint(new Point<Pixels>(Px(originX), Px(LineTop(0))), Px(LineHeight), window);
                }

                for (int line = firstLine; line <= lastLine; line++)
                {
                    ShapedLine shaped = state.ShapedLine(line, font, theme, cx);
                    float y = LineTop(line);
                    int lineStart = buffer.LineStart(line), lineEnd = buffer.LineEnd(line);
                    if (hasSelection && selectionStart <= lineEnd && selectionEnd >= lineStart)
                    {
                        int from = Math.Max(selectionStart, lineStart) - lineStart;
                        int to = Math.Min(selectionEnd, lineEnd) - lineStart;
                        float x0 = shaped.Layout.XForIndex(from).Value;
                        float x1 = shaped.Layout.XForIndex(to).Value;
                        if (selectionEnd > lineEnd)
                        {
                            x1 += 6; // the selected newline
                        }
                        if (x1 > x0)
                        {
                            Hsla fill = focused ? theme.Accent with { A = theme.IsDark ? 0.38f : 0.22f } : theme.SecondaryText with { A = 0.18f };
                            window.PaintQuad(PaintQuad.Fill(Rect(originX + x0, y + 1, x1 - x0, LineHeight - 2), fill)
                                .WithCornerRadii(Corners<Pixels>.All(Px(3))));
                        }
                    }
                    shaped.Paint(new Point<Pixels>(Px(originX), Px(y)), Px(LineHeight), window);
                }

                if (focused)
                {
                    float caretHeight = sql ? LineHeight - 4 : 16;
                    float caretTop = LineTop(caretLine) + ((LineHeight - caretHeight) / 2);
                    window.PaintQuad(PaintQuad.Fill(Rect(originX + caretX - 0.5f, caretTop, 1.5f, caretHeight), theme.Accent));
                }
            });
        });
    }

    private static Bounds<Pixels> Rect(float x, float y, float width, float height) =>
        new(new Point<Pixels>(Px(x), Px(y)), new Size<Pixels>(Px(width), Px(height)));
}

/// <summary>The editor's fonts: Inter for fields, the platform's monospace family for SQL.</summary>
internal sealed class EditorFonts : IGlobal
{
    public required Font Ui { get; init; }
    public required Font Mono { get; init; }
    public required float MonoDigitWidth { get; init; }

    public static EditorFonts Get(App cx)
    {
        if (cx.TryGlobal<EditorFonts>() is { } fonts)
        {
            return fonts;
        }
        string family = cx.TextSystem.Platform.GenericFontFamily(GenericFontFamily.Monospace)
            ?? (OperatingSystem.IsMacOS() ? "Menlo" : OperatingSystem.IsWindows() ? "Consolas" : "DejaVu Sans Mono");
        Font mono = Font.Create(family);
        ShapedLine digits = cx.TextSystem.ShapeLine("0000000000", Px(CodeEditorElement.FontSize), [new TextRun(10, mono, default, null, null, null)]);
        fonts = new EditorFonts { Ui = Font.Create(Theme.FontFamily), Mono = mono, MonoDigitWidth = digits.Width.Value / 10 };
        cx.SetGlobal(fonts);
        return fonts;
    }
}
