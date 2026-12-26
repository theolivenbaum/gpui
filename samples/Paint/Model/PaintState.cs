using System.Numerics;

namespace Gpui.Samples.Paint;

/// <summary>A rectangular selection, and the pixels lifted out of the canvas while they're moved or pasted.</summary>
public sealed class Selection
{
    public required PixelRect Rect { get; set; }

    /// <summary>Pixels floating above the canvas at <see cref="Rect"/>, not yet dropped into it.</summary>
    public Bitmap? Floating { get; set; }

    /// <summary>Where <see cref="Floating"/> was cut from (cleared to transparency), or empty for a copy or a paste.</summary>
    public PixelRect CutFrom { get; set; }

    /// <summary>The undo step's name when the floating pixels are dropped.</summary>
    public string Label { get; set; } = "Move";

    public bool IsFloating => Floating is not null;
}

/// <summary>Text being typed onto the canvas, previewed in place until it's committed.</summary>
public sealed class TextEdit
{
    /// <summary>The top-left of the text's line box, in canvas pixels.</summary>
    public required (int X, int Y) Anchor { get; init; }

    public string Text { get; set; } = "";
}

/// <summary>An alpha mask of rasterized text, placed relative to the line box's top-left.</summary>
public readonly record struct TextMask(int OffsetX, int OffsetY, int Width, int Height, byte[] Alpha);

/// <summary>Rasterizes a line of text (the view implements it with GPUI's text system).</summary>
public interface ITextRasterizer
{
    TextMask? Rasterize(string text, float fontSize);

    /// <summary>The height of a line box at <paramref name="fontSize"/>.</summary>
    float LineHeight(float fontSize);
}

/// <summary>
/// Everything the paint app edits, independent of the UI: the document, the tool and its options, colors, the
/// viewport, the selection and the text being typed. Pointer input arrives in canvas coordinates
/// (<see cref="PointerDown"/>, <see cref="PointerMove"/>, <see cref="PointerUp"/>).
/// </summary>
public sealed class PaintState
{
    public const int DefaultWidth = 960;
    public const int DefaultHeight = 640;
    public const int MaxRecentColors = 10;
    public const float MinStrokeWidth = 1;
    public const float MaxStrokeWidth = 64;
    public const float MinFontSize = 8;
    public const float MaxFontSize = 144;

    /// <summary>The palette (a softened take on the classic 20-color Paint palette).</summary>
    public static readonly PaintColor[] Palette =
    [
        PaintColor.FromRgb(0x000000), PaintColor.FromRgb(0x5b5b60), PaintColor.FromRgb(0x8e2a2a), PaintColor.FromRgb(0xe5483b),
        PaintColor.FromRgb(0xf38b2f), PaintColor.FromRgb(0xf7cf3d), PaintColor.FromRgb(0x3fa34d), PaintColor.FromRgb(0x2f9ed8),
        PaintColor.FromRgb(0x3d55c9), PaintColor.FromRgb(0x9b4fc1),
        PaintColor.FromRgb(0xffffff), PaintColor.FromRgb(0xb9b9be), PaintColor.FromRgb(0xa9744f), PaintColor.FromRgb(0xf7a8c4),
        PaintColor.FromRgb(0xf9e08b), PaintColor.FromRgb(0xeee4c4), PaintColor.FromRgb(0xb3df5a), PaintColor.FromRgb(0x9fd8ec),
        PaintColor.FromRgb(0x7f9ccc), PaintColor.FromRgb(0xcbbfe6),
    ];

    private readonly float[] _widths = new float[ToolInfo.All.Length];
    private readonly BrushTip[] _edges = new BrushTip[ToolInfo.All.Length];
    private Drag _drag;

    public PaintState(Document? document = null)
    {
        Document = document ?? new Document(DefaultWidth, DefaultHeight);
        foreach (Tool tool in ToolInfo.All)
        {
            _widths[(int)tool] = tool.DefaultWidth();
            _edges[(int)tool] = BrushTip.Hard;
        }
        _edges[(int)Tool.Brush] = BrushTip.Soft;
    }

    public Document Document { get; private set; }

    /// <summary>The file the document was opened from or saved to.</summary>
    public string? FilePath { get; set; }

    /// <summary><see cref="Document.Version"/> when last opened or saved.</summary>
    public long SavedVersion { get; set; }

    public bool IsModified => Document.Version != SavedVersion || Selection?.IsFloating == true || Text is not null;

    public string DocumentName => FilePath is { } path ? Path.GetFileName(path) : "Untitled";

    public Tool Tool { get; private set; } = Tool.Brush;

    /// <summary>The tool the eyedropper returns to after picking a color.</summary>
    public Tool PreviousTool { get; private set; } = Tool.Brush;

    public PaintColor Primary { get; set; } = PaintColor.FromRgb(0x1d1d1f);

    public PaintColor Secondary { get; set; } = PaintColor.White;

    public List<PaintColor> RecentColors { get; } = [];

    public ShapeStyle ShapeStyle { get; set; } = ShapeStyle.Outline;

    /// <summary>How different (0–255 per channel) a pixel may be and still be filled.</summary>
    public int FillTolerance { get; set; } = 32;

    public float FontSize { get; set; } = 32;

    public bool PixelGrid { get; set; } = true;

    public Viewport Viewport { get; } = new();

    public Selection? Selection { get; private set; }

    public TextEdit? Text { get; private set; }

    public ITextRasterizer? TextRasterizer { get; set; }

    /// <summary>The canvas pixel under the pointer, for the status bar.</summary>
    public (int X, int Y)? HoverPixel { get; set; }

    /// <summary>The canvas point under the pointer, for the brush outline.</summary>
    public Vector2? HoverPoint { get; set; }

    /// <summary>Whether a drag is in progress on the canvas.</summary>
    public bool IsDragging => _drag.Kind != DragKind.None;

    public float Width
    {
        get => _widths[(int)Tool];
        set => _widths[(int)Tool] = Math.Clamp(MathF.Round(value), MinStrokeWidth, MaxStrokeWidth);
    }

    public float WidthOf(Tool tool) => _widths[(int)tool];

    public BrushTip Edge
    {
        get => _edges[(int)Tool];
        set => _edges[(int)Tool] = value;
    }

    public PaintColor ColorFor(ColorSlot slot) => slot switch
    {
        ColorSlot.Primary => Primary,
        ColorSlot.Secondary => Secondary,
    };

    public void SetColor(ColorSlot slot, PaintColor color)
    {
        switch (slot)
        {
            case ColorSlot.Primary:
                Primary = color;
                break;
            case ColorSlot.Secondary:
                Secondary = color;
                break;
        }
    }

    public void SwapColors() => (Primary, Secondary) = (Secondary, Primary);

    public void SelectTool(Tool tool)
    {
        if (tool == Tool)
        {
            return;
        }
        CommitPending();
        if (tool != Tool.Select)
        {
            Selection = null;
        }
        if (tool == Tool.Eyedropper)
        {
            PreviousTool = Tool;
        }
        Tool = tool;
    }

    // ---- Pointer input ------------------------------------------------------------------------

    private enum DragKind : byte
    {
        None,
        Stroke,
        Shape,
        Marquee,
        MoveSelection,
        Pick,
    }

    private record struct Drag(DragKind Kind, Vector2 Start, Vector2 Last, ColorSlot Slot, (int X, int Y) Origin);

    public void PointerDown(Vector2 point, ColorSlot slot = ColorSlot.Primary, bool shift = false, bool alt = false)
    {
        if (IsDragging)
        {
            return;
        }
        if (Tool != Tool.Text)
        {
            CommitText();
        }
        PaintColor color = ColorFor(slot);
        switch (Tool)
        {
            case Tool.Pencil or Tool.Brush or Tool.Eraser:
                Document.Begin(color, Tool == Tool.Eraser ? CoverageMode.Erase : CoverageMode.Paint);
                Raster.Segment(Document, point, point, Width, StrokeTip);
                _drag = new Drag(DragKind.Stroke, point, point, slot, default);
                break;
            case Tool.Line or Tool.Rectangle or Tool.Ellipse:
                Document.Begin(color);
                _drag = new Drag(DragKind.Shape, point, point, slot, default);
                DrawShape(point, point, shift);
                break;
            case Tool.Fill:
                Document.Begin(color);
                Raster.FloodFill(Document, (int)MathF.Floor(point.X), (int)MathF.Floor(point.Y), FillTolerance);
                if (Document.Commit(Tool.UndoLabel()))
                {
                    AddRecent(color);
                }
                break;
            case Tool.Eyedropper:
                Pick(point, slot);
                _drag = new Drag(DragKind.Pick, point, point, slot, default);
                break;
            case Tool.Select:
                (int X, int Y) pixel = ((int)MathF.Floor(point.X), (int)MathF.Floor(point.Y));
                if (Selection is { } selection && selection.Rect.Contains(pixel.X, pixel.Y))
                {
                    if (!selection.IsFloating)
                    {
                        Lift(selection, copy: alt);
                    }
                    _drag = new Drag(DragKind.MoveSelection, point, point, slot, (selection.Rect.X, selection.Rect.Y));
                }
                else
                {
                    CommitSelection();
                    Selection = null;
                    _drag = new Drag(DragKind.Marquee, point, point, slot, ClampToCanvas(pixel));
                }
                break;
            case Tool.Text:
                CommitText();
                if (Document.Bounds.Contains((int)MathF.Floor(point.X), (int)MathF.Floor(point.Y)))
                {
                    float lineHeight = TextRasterizer?.LineHeight(FontSize) ?? FontSize;
                    Text = new TextEdit { Anchor = ((int)MathF.Floor(point.X), (int)MathF.Round(point.Y - (lineHeight / 2))) };
                    _textColor = color;
                }
                break;
        }
    }

    public void PointerMove(Vector2 point, bool shift = false)
    {
        HoverPoint = point;
        switch (_drag.Kind)
        {
            case DragKind.None:
                break;
            case DragKind.Stroke:
                if (shift)
                {
                    // A straight line from where the stroke started.
                    Document.Revert();
                    Raster.Segment(Document, _drag.Start, point, Width, StrokeTip);
                }
                else
                {
                    Raster.Segment(Document, _drag.Last, point, Width, StrokeTip);
                }
                break;
            case DragKind.Shape:
                Document.Revert();
                DrawShape(_drag.Start, point, shift);
                break;
            case DragKind.Marquee:
                (int X, int Y) end = ClampToCanvas(((int)MathF.Floor(point.X), (int)MathF.Floor(point.Y)));
                PixelRect rect = PixelRect.FromPoints(_drag.Origin.X, _drag.Origin.Y, end.X, end.Y);
                Selection = new Selection { Rect = rect };
                break;
            case DragKind.MoveSelection:
                if (Selection is { } selection)
                {
                    Vector2 delta = point - _drag.Start;
                    PlaceFloating(selection, _drag.Origin.X + (int)MathF.Round(delta.X), _drag.Origin.Y + (int)MathF.Round(delta.Y));
                }
                break;
            case DragKind.Pick:
                Pick(point, _drag.Slot);
                break;
        }
        _drag.Last = point;
    }

    public void PointerUp(Vector2 point, bool shift = false)
    {
        if (!IsDragging)
        {
            return;
        }
        PointerMove(point, shift);
        Drag drag = _drag;
        _drag = default;
        switch (drag.Kind)
        {
            case DragKind.Stroke or DragKind.Shape:
                if (Document.Commit(Tool.UndoLabel()) && Tool != Tool.Eraser)
                {
                    AddRecent(ColorFor(drag.Slot));
                }
                break;
            case DragKind.Marquee:
                if (Selection is { } selection && selection.Rect.Width <= 1 && selection.Rect.Height <= 1
                    && Vector2.Distance(drag.Start, point) < 1)
                {
                    Selection = null;
                }
                break;
            case DragKind.Pick:
                AddRecent(ColorFor(drag.Slot));
                SelectTool(PreviousTool);
                break;
            case DragKind.MoveSelection or DragKind.None:
                break;
        }
    }

    /// <summary>Abandons a drag in progress (Escape): strokes and shapes are taken back.</summary>
    public void CancelDrag()
    {
        if (_drag.Kind is DragKind.Stroke or DragKind.Shape)
        {
            Document.Cancel();
        }
        _drag = default;
    }

    private BrushTip StrokeTip => Tool switch
    {
        Tool.Pencil => BrushTip.Pixel,
        Tool.Brush or Tool.Eraser => Edge,
        Tool.Select or Tool.Line or Tool.Rectangle or Tool.Ellipse or Tool.Fill or Tool.Eyedropper or Tool.Text => BrushTip.Hard,
    };

    private void DrawShape(Vector2 start, Vector2 end, bool constrain)
    {
        switch (Tool)
        {
            case Tool.Line:
                if (constrain)
                {
                    end = SnapAngle(start, end);
                }
                Raster.Segment(Document, start, end, Width, BrushTip.Hard);
                break;
            case Tool.Rectangle or Tool.Ellipse:
                (int x0, int y0) = ((int)MathF.Floor(start.X), (int)MathF.Floor(start.Y));
                (int x1, int y1) = ((int)MathF.Floor(end.X), (int)MathF.Floor(end.Y));
                if (constrain)
                {
                    // A square or circle: the shorter side follows the longer.
                    int side = Math.Max(Math.Abs(x1 - x0), Math.Abs(y1 - y0));
                    x1 = x0 + (x1 >= x0 ? side : -side);
                    y1 = y0 + (y1 >= y0 ? side : -side);
                }
                PixelRect rect = PixelRect.FromPoints(x0, y0, x1, y1);
                bool filled = ShapeStyle == ShapeStyle.Filled;
                if (Tool == Tool.Rectangle)
                {
                    Raster.Rectangle(Document, rect, Width, filled);
                }
                else
                {
                    Raster.Ellipse(Document, rect, Width, filled);
                }
                break;
            case Tool.Select or Tool.Pencil or Tool.Brush or Tool.Eraser or Tool.Fill or Tool.Eyedropper or Tool.Text:
                break;
        }
    }

    /// <summary>Snaps the line from <paramref name="start"/> to <paramref name="end"/> to the nearest multiple of 45°.</summary>
    public static Vector2 SnapAngle(Vector2 start, Vector2 end)
    {
        Vector2 d = end - start;
        float length = d.Length();
        if (length < 1e-3f)
        {
            return end;
        }
        float angle = MathF.Round(MathF.Atan2(d.Y, d.X) / (MathF.PI / 4)) * (MathF.PI / 4);
        // Diagonals keep their extent along the axes so they land on pixel diagonals.
        float reach = MathF.Abs(MathF.Cos(angle)) > 0.1f && MathF.Abs(MathF.Sin(angle)) > 0.1f
            ? MathF.Max(MathF.Abs(d.X), MathF.Abs(d.Y)) * MathF.Sqrt(2)
            : length;
        return start + (new Vector2(MathF.Cos(angle), MathF.Sin(angle)) * reach);
    }

    private void Pick(Vector2 point, ColorSlot slot)
    {
        (int x, int y) = ((int)MathF.Floor(point.X), (int)MathF.Floor(point.Y));
        if (Document.Bounds.Contains(x, y))
        {
            SetColor(slot, PaintColor.FromPremultiplied(Document.Pixels[x, y]));
        }
    }

    public void AddRecent(PaintColor color)
    {
        RecentColors.Remove(color);
        RecentColors.Insert(0, color);
        if (RecentColors.Count > MaxRecentColors)
        {
            RecentColors.RemoveAt(RecentColors.Count - 1);
        }
    }

    private (int X, int Y) ClampToCanvas((int X, int Y) pixel) =>
        (Math.Clamp(pixel.X, 0, Document.Width - 1), Math.Clamp(pixel.Y, 0, Document.Height - 1));

    // ---- Selection ----------------------------------------------------------------------------

    /// <summary>Lifts the selected pixels to move them; with <paramref name="copy"/> the canvas keeps them too.</summary>
    private void Lift(Selection selection, bool copy)
    {
        PixelRect rect = selection.Rect.Intersect(Document.Bounds);
        if (rect.IsEmpty)
        {
            return;
        }
        Document.Begin();
        selection.Rect = rect;
        selection.Floating = Document.Pixels.Crop(rect);
        selection.CutFrom = copy ? PixelRect.Empty : rect;
        selection.Label = copy ? "Duplicate" : "Move";
        PlaceFloating(selection, rect.X, rect.Y);
    }

    /// <summary>Redraws the session with the floating pixels at (<paramref name="x"/>, <paramref name="y"/>).</summary>
    private void PlaceFloating(Selection selection, int x, int y)
    {
        if (selection.Floating is not { } floating)
        {
            return;
        }
        Document.Revert();
        if (!selection.CutFrom.IsEmpty)
        {
            Document.Pixels.Fill(selection.CutFrom, 0);
            Document.Touch(selection.CutFrom);
        }
        selection.Rect = new PixelRect(x, y, floating.Width, floating.Height);
        Document.Touch(Document.Pixels.Stamp(floating, x, y));
    }

    /// <summary>Drops floating pixels into the canvas (one undo step); the selection stays.</summary>
    public void CommitSelection()
    {
        if (Selection is not { Floating: not null } selection)
        {
            return;
        }
        Document.Commit(selection.Label);
        selection.Floating = null;
        selection.CutFrom = PixelRect.Empty;
        selection.Rect = selection.Rect.Intersect(Document.Bounds);
        if (selection.Rect.IsEmpty)
        {
            Selection = null;
        }
    }

    public void SelectAll()
    {
        CommitPending();
        SelectTool(Tool.Select);
        Selection = new Selection { Rect = Document.Bounds };
    }

    public void Deselect()
    {
        CommitPending();
        Selection = null;
    }

    /// <summary>The selected pixels (floating or in the canvas), or null without a selection.</summary>
    public Bitmap? CopySelection()
    {
        if (Selection is not { } selection)
        {
            return null;
        }
        if (selection.Floating is { } floating)
        {
            return floating.Clone();
        }
        PixelRect rect = selection.Rect.Intersect(Document.Bounds);
        return rect.IsEmpty ? null : Document.Pixels.Crop(rect);
    }

    /// <summary>Clears the selected pixels to transparency (one undo step) and drops the selection.</summary>
    public void DeleteSelection(string label = "Delete")
    {
        if (Selection is not { } selection)
        {
            return;
        }
        if (selection.IsFloating)
        {
            // Put back what the move changed, keeping only the cut.
            Document.Revert();
            if (!selection.CutFrom.IsEmpty)
            {
                Document.Pixels.Fill(selection.CutFrom, 0);
                Document.Touch(selection.CutFrom);
            }
            Document.Commit(label);
        }
        else
        {
            PixelRect rect = selection.Rect.Intersect(Document.Bounds);
            Document.Begin();
            Document.Pixels.Fill(rect, 0);
            Document.Touch(rect);
            Document.Commit(label);
        }
        Selection = null;
    }

    public Bitmap? CutSelection()
    {
        Bitmap? pixels = CopySelection();
        DeleteSelection("Cut");
        return pixels;
    }

    /// <summary>Pastes <paramref name="pixels"/> as a floating selection with its top-left at <paramref name="at"/>.</summary>
    public void Paste(Bitmap pixels, (int X, int Y) at)
    {
        CommitPending();
        SelectTool(Tool.Select);
        Selection selection = new() { Rect = new PixelRect(at.X, at.Y, pixels.Width, pixels.Height), Floating = pixels, Label = "Paste" };
        Selection = selection;
        Document.Begin();
        PlaceFloating(selection, at.X, at.Y);
    }

    /// <summary>Crops the canvas to the selection (one undo step).</summary>
    public void CropToSelection()
    {
        CommitPending();
        if (Selection is not { } selection)
        {
            return;
        }
        PixelRect rect = selection.Rect.Intersect(Document.Bounds);
        if (!rect.IsEmpty)
        {
            Document.Replace(Document.Pixels.Crop(rect), "Crop");
        }
        Selection = null;
    }

    /// <summary>
    /// Rotates or flips the selection, or, without one (or when it covers the whole canvas), the canvas (one undo
    /// step). A rotated selection keeps its center and floats until it's dropped, like a moved one.
    /// </summary>
    public void Transform(ImageTransform transform)
    {
        if (IsDragging)
        {
            PointerUp(_drag.Last);
        }
        CommitText();
        if (Selection is { } selection && (selection.IsFloating || selection.Rect.Intersect(Document.Bounds) != Document.Bounds))
        {
            if (!selection.IsFloating)
            {
                Lift(selection, copy: false);
            }
            if (selection.Floating is not { } floating)
            {
                return;
            }
            PixelRect before = selection.Rect;
            Bitmap turned = transform.Apply(floating);
            selection.Floating = turned;
            selection.Label = transform.UndoLabel();
            int x = before.X + ((before.Width - turned.Width) / 2), y = before.Y + ((before.Height - turned.Height) / 2);
            PlaceFloating(selection, x, y);
            return;
        }
        CommitSelection();
        Selection = null;
        Document.Replace(transform.Apply(Document.Pixels), transform.UndoLabel());
        Viewport.Clamp(Document.Width, Document.Height);
    }

    /// <summary>Nudges the selection by whole pixels (arrow keys), lifting it first.</summary>
    public void NudgeSelection(int dx, int dy)
    {
        if (Selection is not { } selection)
        {
            return;
        }
        if (!selection.IsFloating)
        {
            Lift(selection, copy: false);
        }
        PlaceFloating(selection, selection.Rect.X + dx, selection.Rect.Y + dy);
    }

    // ---- Text -------------------------------------------------------------------------------

    private PaintColor _textColor;

    /// <summary>Replaces the text being typed and redraws its preview.</summary>
    public void SetText(string text)
    {
        if (Text is not { } edit)
        {
            return;
        }
        edit.Text = text;
        RenderText();
    }

    /// <summary>Redraws the text preview (after its text, size or color changed).</summary>
    public void RenderText()
    {
        if (Text is not { } edit)
        {
            return;
        }
        if (!Document.InSession)
        {
            Document.Begin(_textColor);
        }
        Document.Revert();
        if (edit.Text.Length > 0 && TextRasterizer?.Rasterize(edit.Text, FontSize) is { } mask && mask.Width > 0 && mask.Height > 0)
        {
            Raster.AlphaMask(Document, edit.Anchor.X + mask.OffsetX, edit.Anchor.Y + mask.OffsetY, mask.Width, mask.Height, mask.Alpha);
        }
    }

    /// <summary>The text's color; changing it recolors the preview.</summary>
    public PaintColor TextColor
    {
        get => _textColor;
        set
        {
            _textColor = value;
            if (Text is not null && Document.InSession)
            {
                // A session's color is fixed when it begins: start over with the new one.
                Document.Cancel();
            }
            RenderText();
        }
    }

    /// <summary>Burns the text into the canvas (one undo step).</summary>
    public void CommitText()
    {
        if (Text is null)
        {
            return;
        }
        Text = null;
        if (Document.InSession)
        {
            if (Document.Commit(Tool.Text.UndoLabel()))
            {
                AddRecent(_textColor);
            }
        }
    }

    public void CancelText()
    {
        if (Text is null)
        {
            return;
        }
        Text = null;
        if (Document.InSession)
        {
            Document.Cancel();
        }
    }

    /// <summary>Finishes whatever is in progress: drags, floating pixels, text.</summary>
    public void CommitPending()
    {
        if (IsDragging)
        {
            PointerUp(_drag.Last);
        }
        CommitSelection();
        CommitText();
    }

    // ---- Document -----------------------------------------------------------------------------

    public bool Undo()
    {
        if (Text is not null)
        {
            CancelText();
            return true;
        }
        if (Selection is { IsFloating: true })
        {
            // Undoing a move in progress puts the pixels back.
            Document.Cancel();
            Selection = null;
            return true;
        }
        CommitPending();
        return Document.Undo();
    }

    public bool Redo()
    {
        CommitPending();
        return Document.Redo();
    }

    public bool CanUndo => Document.History.CanUndo || Selection?.IsFloating == true || Text is not null;

    public bool CanRedo => Document.History.CanRedo && !IsDragging;

    public void ResizeCanvas(int width, int height)
    {
        CommitPending();
        Selection = null;
        Document.Resize(width, height);
        Viewport.Clamp(Document.Width, Document.Height);
    }

    /// <summary>Starts over with a blank canvas (or <paramref name="pixels"/>), with no history.</summary>
    public void Load(Bitmap? pixels, string? path, int width = DefaultWidth, int height = DefaultHeight)
    {
        CancelDrag();
        Text = null;
        Selection = null;
        Document = pixels is null ? new Document(width, height) : new Document(pixels);
        FilePath = path;
        SavedVersion = Document.Version;
        Viewport.Fit(Document.Width, Document.Height);
    }

    public void MarkSaved(string path)
    {
        FilePath = path;
        SavedVersion = Document.Version;
    }
}
