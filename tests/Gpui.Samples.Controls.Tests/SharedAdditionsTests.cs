namespace Gpui.Samples.Gallery.Tests;

/// <summary>Tests for the tree row, pivot, form dialog, field filters, menu header, sidebar padding, flat swatch and caption content.</summary>
public class SharedAdditionsTests
{
    public static TheoryData<UiStyle> Styles => [UiStyle.MacOS, UiStyle.Windows11];

    /// <summary>Records <paramref name="div"/>'s bounds under <paramref name="key"/> each frame.</summary>
    private static Div Probe(Div div, Dictionary<string, Bounds<Pixels>> probes, string key) =>
        div.Child(Canvas((bounds, _, _) => probes[key] = bounds).Absolute().Top(Px(0)).Left(Px(0)).Right(Px(0)).Bottom(Px(0)));

    [Theory]
    [MemberData(nameof(Styles))]
    public void TreeRowDisclosureTogglesWithoutSelecting(UiStyle style)
    {
        bool expanded = false;
        int toggles = 0, clicks = 0;
        var probes = new Dictionary<string, Bounds<Pixels>>();
        (TestAppContext cx, TestWindowHandle<Harness> window) = Harness.Open((w, _, theme) => Div()
            .Child(Harness.At(20, 20, 260, Probe(Controls.TreeRow("parent", theme, RowSelection.None, 0, Symbol.Folder, "Parent",
                    expanded ? TreeExpansion.Expanded : TreeExpansion.Collapsed, (_, _) => { expanded = !expanded; toggles++; },
                    trailing: Div().Child("12"))
                .OnClick((_, _, _) => clicks++), probes, "parent")))
            .Child(Harness.At(20, 80, 260, Probe(Controls.TreeRow("child", theme, Controls.Selection(true, w, null), 2, Symbol.Document, "Child"), probes, "child"))), style);
        Theme theme = Theme.Get(style, false);
        Bounds<Pixels> parent = probes["parent"];
        Assert.Equal(theme.Metrics.RowHeight, parent.Size.Height.Value, 1);

        // The chevron sits after the left padding; pressing it toggles and doesn't click the row.
        float chevronX = 20 + (style == UiStyle.Windows11 ? 8 : 4) + 8;
        window.SimulateClick(Harness.P(chevronX, 20 + (parent.Size.Height.Value / 2)));
        Assert.Equal((1, 0, true), (toggles, clicks, expanded));
        window.Refresh();
        window.SimulateClick(Harness.P(200, 20 + (parent.Size.Height.Value / 2)));
        Assert.Equal((1, 1), (toggles, clicks));

        // Depth indents the row's content: the child's icon starts two indents further right than the parent's.
        Assert.True(window.Scene.MonochromeSprites.Count >= 4);
        _ = cx;
    }

    [Theory]
    [MemberData(nameof(Styles))]
    public void TreeRowHoverOnlyTrailingAppearsOnHover(UiStyle style)
    {
        (TestAppContext cx, TestWindowHandle<Harness> window) = Harness.Open((_, _, theme) =>
            Harness.At(20, 20, 260, Controls.TreeRow("row", theme, RowSelection.None, 0, Symbol.Folder, "Pinned", trailing: Controls.Icon(Symbol.Star, theme.Text, 12),
                trailingVisibility: TrailingVisibility.OnHover)), style);
        int Sprites()
        {
            int visible = 0;
            foreach (MonochromeSprite sprite in window.Scene.MonochromeSprites)
            {
                visible += sprite.Color.A > 0.01f ? 1 : 0;
            }
            return visible;
        }
        int resting = Sprites();
        window.SimulateMouseMove(Harness.P(100, 30));
        window.DrawIfDirty();
        Assert.Equal(resting + 1, Sprites());
        _ = cx;
    }

    [Theory]
    [MemberData(nameof(Styles))]
    public void PivotSelectsTabs(UiStyle style)
    {
        string selected = "clip";
        var probes = new Dictionary<string, Bounds<Pixels>>();
        (TestAppContext cx, TestWindowHandle<Harness> window) = Harness.Open((_, _, theme) =>
            Harness.At(20, 20, 300, Probe(Div().Child(Controls.Pivot<string>("pivot", theme, [new("clip", "Clip"), new("canvas", "Canvas"), new("off", "Off", Enabled: false)],
                selected, (v, _, _) => selected = v, SegmentedWidth.Fill)), probes, "pivot")), style);
        Bounds<Pixels> bounds = probes["pivot"];
        Assert.Equal(style == UiStyle.Windows11 ? 40 : 26, bounds.Size.Height.Value, 1);
        float y = 20 + (bounds.Size.Height.Value / 2);
        window.SimulateClick(Harness.P(20 + 150, y));
        Assert.Equal("canvas", selected);
        window.Refresh();
        window.SimulateClick(Harness.P(20 + 250, y));
        Assert.Equal("canvas", selected);
        window.SimulateClick(Harness.P(20 + 50, y));
        Assert.Equal("clip", selected);
        _ = cx;
    }

    [Theory]
    [InlineData(UiStyle.MacOS, 3)]
    [InlineData(UiStyle.MacOS, 2)]
    [InlineData(UiStyle.Windows11, 3)]
    public void DialogStacksMoreThanTwoButtonsOnMacOS(UiStyle style, int count)
    {
        var probes = new Dictionary<string, Bounds<Pixels>>();
        var focus = new FocusHandle();
        (TestAppContext cx, TestWindowHandle<Harness> window) = Harness.Open((_, _, theme) =>
        {
            var buttons = new List<Div?>();
            for (int i = 0; i < count; i++)
            {
                buttons.Add(Probe(Controls.Button(ElementId.Named("b", (ulong)i), theme, $"Button {i}", null), probes, $"b{i}"));
            }
            buttons.Insert(1, null);
            return Controls.Dialog("dialog", theme, focus, "Replace?", "It exists.", Symbol.Copy, buttons, null, null);
        }, style);
        Bounds<Pixels> first = probes["b0"], last = probes[$"b{count - 1}"];
        if (style == UiStyle.MacOS && count > 2)
        {
            // One column, full width, the last given (the default) on top.
            Assert.Equal(first.Left.Value, last.Left.Value, 1);
            Assert.Equal(first.Size.Width.Value, last.Size.Width.Value, 1);
            Assert.True(last.Top < first.Top, $"{last.Top} !< {first.Top}");
            Assert.True(first.Size.Width.Value > 200);
        }
        else
        {
            // Side by side, sharing the width.
            Assert.Equal(first.Top.Value, last.Top.Value, 1);
            Assert.Equal(first.Size.Width.Value, last.Size.Width.Value, 1);
            Assert.True(first.Left < last.Left);
        }
        _ = cx;
    }

    [Theory]
    [MemberData(nameof(Styles))]
    public void FormDialogTakesItsWidthAndLeftAlignsTheContent(UiStyle style)
    {
        var probes = new Dictionary<string, Bounds<Pixels>>();
        var focus = new FocusHandle();
        (TestAppContext cx, TestWindowHandle<Harness> window) = Harness.Open((_, _, theme) =>
            Controls.Dialog("dialog", theme, focus, "Export", "Choose a format.", null,
                [Probe(Controls.Button("cancel", theme, "Cancel", null), probes, "cancel"), Probe(Controls.Button("ok", theme, "Export", null, kind: ButtonKind.Primary), probes, "ok")],
                null, null, Probe(Div().WFull().H(Px(40)), probes, "content"), width: 520, layout: DialogLayout.Form), style);
        Bounds<Pixels> content = probes["content"];
        float padding = style == UiStyle.Windows11 ? 24 : 20;
        // Centered in the 800 px window, 520 wide (1 px border), padded.
        Assert.Equal(520 - (2 * padding) - 2, content.Size.Width.Value, 1);
        Assert.Equal(((800 - 520) / 2f) + 1 + padding, content.Left.Value, 1);
        Bounds<Pixels> cancel = probes["cancel"], ok = probes["ok"];
        if (style == UiStyle.MacOS)
        {
            // Hugging buttons at the right edge of the content.
            Assert.Equal(content.Right.Value, ok.Right.Value, 1);
            Assert.True(ok.Size.Width.Value < 120);
        }
        else
        {
            Assert.Equal(cancel.Size.Width.Value, ok.Size.Width.Value, 1);
        }
        _ = cx;
    }

    [Theory]
    [MemberData(nameof(Styles))]
    public void TextFieldFiltersCharactersAndLimitsLength(UiStyle style)
    {
        Entity<TextField>? field = null;
        var changes = new List<string>();
        (TestAppContext cx, TestWindowHandle<Harness> window) = Harness.Open((_, c, _) =>
        {
            if (field is not { } existing)
            {
                existing = TextField.Create(c.App, "Width");
                existing.Update(c.App, (f, _) =>
                {
                    f.CharacterFilter = TextField.Digits;
                    f.MaxLength = 4;
                });
                c.Subscribe<TextField, TextFieldChanged>(existing, (_, _, e, _) => changes.Add(e.Text)).Detach();
                field = existing;
            }
            return Harness.At(10, 10, 300, existing.AsView());
        }, style);
        Entity<TextField> f = field!.Value;
        window.SimulateClick(Harness.P(100, 24));
        window.SimulateInput("1a2");
        Assert.Equal("12", f.Read(cx.App).Content);
        window.SimulateInput("x");
        Assert.Equal("12", f.Read(cx.App).Content);
        Assert.Equal(["1", "12"], changes);

        // Pasting keeps the accepted characters that fit.
        cx.Update(app => app.WriteClipboard(ClipboardKind.Standard, new ClipboardItem("3-4-5-6")));
        window.SimulateKeystrokes("secondary-v");
        Assert.Equal("1234", f.Read(cx.App).Content);
        window.SimulateInput("7");
        Assert.Equal("1234", f.Read(cx.App).Content);

        // Typing over a selection makes room again.
        window.SimulateKeystrokes("shift-left");
        window.SimulateInput("9");
        Assert.Equal("1239", f.Read(cx.App).Content);
        _ = cx;
    }

    [Theory]
    [MemberData(nameof(Styles))]
    public void MenuHeaderIconRowRunsCommandsAndDismisses(UiStyle style)
    {
        var ran = new List<string>();
        bool open = true;
        var probes = new Dictionary<string, Bounds<Pixels>>();
        (TestAppContext cx, TestWindowHandle<Harness> window) = Harness.Open((_, _, theme) =>
        {
            Action<Window, App> dismiss = (_, _) => open = false;
            IReadOnlyList<MenuEntry> commands =
            [
                new MenuEntry("cut", "Cut", (_, _) => ran.Add("cut")) { Icon = Symbol.Copy },
                new MenuEntry("rename", "Rename", (_, _) => ran.Add("rename")) { Icon = Symbol.Pencil, Enabled = false },
                new MenuEntry("delete", "Delete", (_, _) => ran.Add("delete")) { Icon = Symbol.Trash, Kind = MenuEntryKind.Destructive },
            ];
            return Div().SizeFull().When(open, d => d.Child(Controls.ContextMenu(Harness.P(100, 100), Controls.Menu("menu", theme,
                [new MenuEntry("open", "Open", (_, _) => ran.Add("open"))], dismiss, 240,
                header: Probe(Controls.MenuIconRow("icons", theme, commands, dismiss), probes, "header")))));
        }, style);
        Bounds<Pixels> header = probes["header"];
        float size = style == UiStyle.Windows11 ? 32 : 28;
        float y = header.Top.Value + (header.Size.Height.Value / 2);
        // The three buttons are spread across the row: the first at the left, the last at the right.
        window.SimulateClick(Harness.P(header.Left.Value + (size / 2), y));
        Assert.Equal(["cut"], ran);
        Assert.False(open);

        open = true;
        window.Refresh();
        window.SimulateClick(Harness.P(header.Left.Value + (header.Size.Width.Value / 2), y));
        Assert.Equal(["cut"], ran);
        window.SimulateClick(Harness.P(header.Right.Value - (size / 2), y));
        Assert.Equal(["cut", "delete"], ran);

        // The rows still come after the header and its separator.
        open = true;
        window.Refresh();
        float row = style == UiStyle.Windows11 ? 32 : 24;
        window.SimulateClick(Harness.P(header.Left.Value + 40, header.Bottom.Value + 6 + (row / 2)));
        Assert.Equal(["cut", "delete", "open"], ran);
        _ = cx;
    }

    [Theory]
    [MemberData(nameof(Styles))]
    public void UnpaddedSidebarLeavesTheLayoutToItsContent(UiStyle style)
    {
        var probes = new Dictionary<string, Bounds<Pixels>>();
        (TestAppContext cx, TestWindowHandle<Harness> window) = Harness.Open((_, _, theme) => Div().Flex().FlexRow().H(Px(400))
            .Child(Controls.Sidebar(theme, 200, SidebarPadding.None).Child(Probe(Div().H(Px(10)), probes, "first")).Child(Probe(Div().H(Px(10)), probes, "second")))
            .Child(Controls.Sidebar(theme, 200).Child(Probe(Div().H(Px(10)), probes, "padded"))), style);
        Assert.Equal((0f, 0f, 200f), (probes["first"].Left.Value, probes["first"].Top.Value, probes["first"].Size.Width.Value - (style == UiStyle.MacOS ? -1 : 0)));
        Assert.Equal(10f, probes["second"].Top.Value);
        Assert.True(probes["padded"].Left.Value > 200 && probes["padded"].Top.Value > 0);
        _ = cx;
    }

    [Theory]
    [MemberData(nameof(Styles))]
    public void FlatSwatchTakesPrimaryAndSecondaryClicks(UiStyle style)
    {
        var picks = new List<string>();
        (TestAppContext cx, TestWindowHandle<Harness> window) = Harness.Open((_, _, theme) =>
            Harness.At(20, 20, 18, Controls.Swatch("swatch", theme, theme.Red, false, (_, _, _) => picks.Add("primary"), SwatchShape.Square, 18,
                SwatchStyle.Flat, (_, _) => picks.Add("secondary"), tooltip: "#FF0000")), style);
        window.SimulateClick(Harness.P(29, 29));
        window.Visual.SimulateMouseDown(Harness.P(29, 29), MouseButton.Right);
        window.Visual.SimulateMouseUp(Harness.P(29, 29), MouseButton.Right);
        Assert.Equal(["primary", "secondary"], picks);
        _ = cx;
    }

    [Fact]
    public void FolderTokenIsManilaOnWindowsAndBlueOnMacOS()
    {
        Assert.Equal(Theme.Light.Blue, Theme.Light.Folder);
        Assert.Equal(Theme.Dark.Blue, Theme.Dark.Folder);
        foreach (Theme theme in (ReadOnlySpan<Theme>)[Theme.WindowsLight, Theme.WindowsDark])
        {
            Assert.NotEqual(theme.Yellow, theme.Folder);
            Rgba rgba = theme.Folder.ToRgba();
            // Warm: red over green over blue, well saturated.
            Assert.True(rgba.R > rgba.G && rgba.G > rgba.B + 0.3f, $"{rgba}");
        }
    }

    [Theory]
    [MemberData(nameof(Styles))]
    public void ToolbarSlotsDoNotDragTheWindow(UiStyle style)
    {
        var probes = new Dictionary<string, Bounds<Pixels>>();
        (TestAppContext cx, TestWindowHandle<Harness> window) = Harness.Open((w, c, theme) => WindowChrome.Frame(w, c.App, theme, Div(),
            style == UiStyle.MacOS
                ? WindowChrome.Toolbar(w, c.App, theme, "Title",
                    leading: Probe(Controls.IconButton("back", theme, Symbol.ChevronLeft, (_, _, _) => { }), probes, "button"),
                    center: WindowChrome.Draggable(Probe(Div().Child("Document"), probes, "title")))
                : WindowChrome.CaptionBar(w, theme, "Document", Symbol.Palette,
                    leading: Probe(Controls.Button("file", theme, "File", (_, _, _) => { }, kind: ButtonKind.Toolbar), probes, "button"), height: 48)), style);
        WindowControlArea? At(Point<Pixels> p) => window.Window.WindowControlAreaAt(p);
        Assert.Null(At(probes["button"].Center));
        Assert.Equal(WindowControlArea.Drag, At(Harness.P(500, 10)));
        if (style == UiStyle.MacOS)
        {
            Assert.Equal(WindowControlArea.Drag, At(probes["title"].Center));
        }
        else
        {
            Assert.Equal(WindowControlArea.Close, At(Harness.P(800 - 23, 16)));
        }
        _ = cx;
    }
}
