namespace Gpui.Samples.Paint.Tests;

public class StateTests
{
    private static readonly PaintColor Green = PaintColor.FromRgb(0x00ff00);

    private static PaintState New(int w = 60, int h = 40) => new(new Document(w, h));

    private static Vector2 P(float x, float y) => new(x, y);

    [Fact]
    public void ABrushStrokeIsOneUndoStepAndBecomesARecentColor()
    {
        PaintState state = New();
        state.SelectTool(Tool.Brush);
        state.Edge = BrushTip.Hard;
        state.Primary = Green;
        state.PointerDown(P(5, 5));
        state.PointerMove(P(20, 5));
        state.PointerMove(P(20, 20));
        state.PointerUp(P(30, 20));
        Assert.Equal(Green.Premultiplied, state.Document.Pixels[20, 12]);
        Assert.Equal(1, state.Document.History.UndoCount);
        Assert.Equal("Brush Stroke", state.Document.History.UndoLabel);
        Assert.Equal(Green, state.RecentColors[0]);
        Assert.True(state.IsModified);
        state.Undo();
        Assert.Equal(0u, state.Document.Pixels[20, 12]);
    }

    [Fact]
    public void TheRightButtonPaintsTheSecondaryColor()
    {
        PaintState state = New();
        state.SelectTool(Tool.Pencil);
        state.Secondary = Green;
        state.PointerDown(P(3.5f, 3.5f), ColorSlot.Secondary);
        state.PointerUp(P(3.5f, 3.5f));
        Assert.Equal(Green.Premultiplied, state.Document.Pixels[3, 3]);
    }

    [Fact]
    public void DraggingAShapeRedrawsItFromScratch()
    {
        PaintState state = New();
        state.SelectTool(Tool.Rectangle);
        state.ShapeStyle = ShapeStyle.Filled;
        state.PointerDown(P(2, 2));
        state.PointerMove(P(50, 30));
        state.PointerMove(P(10, 10));
        state.PointerUp(P(10, 10));
        Assert.NotEqual(0u, state.Document.Pixels[5, 5]);
        Assert.Equal(0u, state.Document.Pixels[40, 25]);
        Assert.Equal(1, state.Document.History.UndoCount);
    }

    [Fact]
    public void ShiftMakesSquaresAndSnapsLines()
    {
        PaintState state = New();
        state.SelectTool(Tool.Rectangle);
        state.ShapeStyle = ShapeStyle.Filled;
        state.PointerDown(P(0, 0));
        state.PointerUp(P(20, 5), shift: true);
        Assert.NotEqual(0u, state.Document.Pixels[10, 18]);
        Vector2 snapped = PaintState.SnapAngle(P(0, 0), P(10, 1));
        Assert.Equal(0, snapped.Y, 3);
        Vector2 diagonal = PaintState.SnapAngle(P(0, 0), P(10, 9));
        Assert.Equal(diagonal.X, diagonal.Y, 3);
    }

    [Fact]
    public void FillAndEyedropperRoundTripAColor()
    {
        PaintState state = New();
        state.SelectTool(Tool.Fill);
        state.Primary = Green;
        state.PointerDown(P(10, 10));
        state.PointerUp(P(10, 10));
        Assert.All(state.Document.Pixels.Pixels, p => Assert.Equal(Green.Premultiplied, p));
        state.Primary = PaintColor.Black;
        state.SelectTool(Tool.Eyedropper);
        state.PointerDown(P(1, 1));
        state.PointerUp(P(1, 1));
        Assert.Equal(Green, state.Primary);
        // The eyedropper goes back to the tool before it.
        Assert.Equal(Tool.Fill, state.Tool);
    }

    [Fact]
    public void MovingASelectionIsOneUndoStep()
    {
        PaintState state = New();
        state.Document.Pixels.Fill(new PixelRect(0, 0, 10, 10), Green.Premultiplied);
        state.SelectTool(Tool.Select);
        state.PointerDown(P(0, 0));
        state.PointerUp(P(9.5f, 9.5f));
        Assert.Equal(new PixelRect(0, 0, 10, 10), state.Selection!.Rect);
        state.PointerDown(P(5, 5));
        state.PointerMove(P(25, 15));
        state.PointerUp(P(25, 15));
        Assert.True(state.Selection!.IsFloating);
        Assert.Equal(new PixelRect(20, 10, 10, 10), state.Selection.Rect);
        Assert.Equal(0u, state.Document.Pixels[2, 2]);
        Assert.Equal(Green.Premultiplied, state.Document.Pixels[22, 12]);
        state.Deselect();
        Assert.Equal("Move", state.Document.History.UndoLabel);
        Assert.Equal(1, state.Document.History.UndoCount);
        state.Undo();
        Assert.Equal(Green.Premultiplied, state.Document.Pixels[2, 2]);
        Assert.Equal(0u, state.Document.Pixels[22, 12]);
    }

    [Fact]
    public void AltDragDuplicatesTheSelection()
    {
        PaintState state = New();
        state.Document.Pixels.Fill(new PixelRect(0, 0, 10, 10), Green.Premultiplied);
        state.SelectTool(Tool.Select);
        state.PointerDown(P(0, 0));
        state.PointerUp(P(9.5f, 9.5f));
        state.PointerDown(P(5, 5), alt: true);
        state.PointerUp(P(35, 5));
        state.Deselect();
        Assert.Equal(Green.Premultiplied, state.Document.Pixels[2, 2]);
        Assert.Equal(Green.Premultiplied, state.Document.Pixels[32, 2]);
        Assert.Equal("Duplicate", state.Document.History.UndoLabel);
    }

    [Fact]
    public void CopyPasteDeleteAndCrop()
    {
        PaintState state = New();
        state.Document.Pixels.Fill(new PixelRect(0, 0, 4, 4), Green.Premultiplied);
        state.SelectAll();
        Bitmap? copied = state.CopySelection();
        Assert.NotNull(copied);
        Assert.Equal((60, 40), (copied.Width, copied.Height));

        state.Selection!.Rect = new PixelRect(0, 0, 4, 4);
        Bitmap small = state.CopySelection()!;
        state.Paste(small, (50, 30));
        Assert.True(state.Selection!.IsFloating);
        Assert.Equal(Green.Premultiplied, state.Document.Pixels[51, 31]);
        state.Undo(); // drops the paste in progress
        Assert.Null(state.Selection);
        Assert.Equal(0u, state.Document.Pixels[51, 31]);

        state.Paste(small, (50, 30));
        state.Deselect();
        Assert.Equal("Paste", state.Document.History.UndoLabel);

        state.SelectAll();
        state.Selection!.Rect = new PixelRect(0, 0, 4, 4);
        state.DeleteSelection();
        Assert.Equal(0u, state.Document.Pixels[1, 1]);
        Assert.Equal("Delete", state.Document.History.UndoLabel);

        state.SelectAll();
        state.Selection!.Rect = new PixelRect(48, 28, 8, 8);
        state.CropToSelection();
        Assert.Equal((8, 8), (state.Document.Width, state.Document.Height));
        Assert.Equal(Green.Premultiplied, state.Document.Pixels[3, 3]);
        state.Undo();
        Assert.Equal((60, 40), (state.Document.Width, state.Document.Height));
    }

    [Fact]
    public void ArrowKeysNudgeTheSelection()
    {
        PaintState state = New();
        state.Document.Pixels[5, 5] = Green.Premultiplied;
        state.SelectAll();
        state.Selection!.Rect = new PixelRect(5, 5, 1, 1);
        state.NudgeSelection(1, 0);
        state.NudgeSelection(1, 0);
        state.Deselect();
        Assert.Equal(Green.Premultiplied, state.Document.Pixels[7, 5]);
        Assert.Equal(0u, state.Document.Pixels[5, 5]);
    }

    private sealed class BlockText : ITextRasterizer
    {
        // Each character is a solid 4×6 block.
        public TextMask? Rasterize(string text, float fontSize)
        {
            int w = text.Length * 4;
            byte[] alpha = new byte[w * 6];
            alpha.AsSpan().Fill(255);
            return new TextMask(0, 2, w, 6, alpha);
        }

        public float LineHeight(float fontSize) => 10;
    }

    [Fact]
    public void TextPreviewsThenCommitsAsOneStep()
    {
        PaintState state = New();
        state.TextRasterizer = new BlockText();
        state.SelectTool(Tool.Text);
        state.Primary = Green;
        state.PointerDown(P(10, 15));
        state.PointerUp(P(10, 15));
        Assert.NotNull(state.Text);
        Assert.Equal((10, 10), state.Text.Anchor);
        state.SetText("ab");
        Assert.Equal(Green.Premultiplied, state.Document.Pixels[17, 12]);
        state.SetText("a");
        Assert.Equal(0u, state.Document.Pixels[17, 12]);
        state.TextColor = PaintColor.Black;
        Assert.Equal(PaintColor.Black.Premultiplied, state.Document.Pixels[11, 12]);
        state.CommitText();
        Assert.Null(state.Text);
        Assert.Equal("Text", state.Document.History.UndoLabel);
        Assert.Equal(1, state.Document.History.UndoCount);

        // Escape takes the text back.
        state.PointerDown(P(30, 30));
        state.SetText("zz");
        state.CancelText();
        Assert.Equal(0u, state.Document.Pixels[31, 27]);
        Assert.Equal(1, state.Document.History.UndoCount);
    }

    [Fact]
    public void ResizeAndLoad()
    {
        PaintState state = New();
        state.ResizeCanvas(100, 20);
        Assert.Equal((100, 20), (state.Document.Width, state.Document.Height));
        Assert.Equal("Resize Canvas", state.Document.History.UndoLabel);
        state.Load(new Bitmap(5, 6), "/tmp/x.png");
        Assert.Equal("x.png", state.DocumentName);
        Assert.False(state.IsModified);
        Assert.False(state.Document.History.CanUndo);
    }

    [Fact]
    public void RecentColorsAreDistinctNewestFirstAndBounded()
    {
        PaintState state = New();
        for (int i = 0; i < 15; i++)
        {
            state.AddRecent(PaintColor.FromRgb((uint)i));
        }
        state.AddRecent(PaintColor.FromRgb(10));
        Assert.Equal(PaintState.MaxRecentColors, state.RecentColors.Count);
        Assert.Equal(PaintColor.FromRgb(10), state.RecentColors[0]);
        Assert.Single(state.RecentColors, c => c == PaintColor.FromRgb(10));
    }

    [Fact]
    public void WidthIsPerToolAndClamped()
    {
        PaintState state = New();
        state.SelectTool(Tool.Brush);
        state.Width = 500;
        Assert.Equal(PaintState.MaxStrokeWidth, state.Width);
        state.SelectTool(Tool.Pencil);
        Assert.Equal(1, state.Width);
    }
}
