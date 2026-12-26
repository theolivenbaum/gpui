namespace Gpui.Samples.Paint.Tests;

public class TransformTests
{
    /// <summary>A 3 × 2 bitmap whose pixels are their own index (1-based), so moves are easy to read.</summary>
    private static Bitmap Numbered() => new(3, 2, [1, 2, 3, 4, 5, 6]);

    [Theory]
    [InlineData(ImageTransform.RotateRight, 2, 3, new uint[] { 4, 1, 5, 2, 6, 3 })]
    [InlineData(ImageTransform.RotateLeft, 2, 3, new uint[] { 3, 6, 2, 5, 1, 4 })]
    [InlineData(ImageTransform.Rotate180, 3, 2, new uint[] { 6, 5, 4, 3, 2, 1 })]
    [InlineData(ImageTransform.FlipHorizontal, 3, 2, new uint[] { 3, 2, 1, 6, 5, 4 })]
    [InlineData(ImageTransform.FlipVertical, 3, 2, new uint[] { 4, 5, 6, 1, 2, 3 })]
    public void TransformsMovePixelsAsExpected(ImageTransform transform, int width, int height, uint[] expected)
    {
        Bitmap result = transform.Apply(Numbered());
        Assert.Equal((width, height), (result.Width, result.Height));
        Assert.Equal(expected, result.Pixels);
    }

    [Fact]
    public void FourRightTurnsAndTwoFlipsGiveTheOriginalBack()
    {
        Bitmap b = Numbered();
        Bitmap turned = b;
        for (int i = 0; i < 4; i++)
        {
            turned = ImageTransform.RotateRight.Apply(turned);
        }
        Assert.True(turned.SameAs(b));
        Assert.True(ImageTransform.RotateLeft.Apply(ImageTransform.RotateRight.Apply(b)).SameAs(b));
        Assert.True(ImageTransform.FlipHorizontal.Apply(ImageTransform.FlipHorizontal.Apply(b)).SameAs(b));
    }

    [Fact]
    public void RotatingTheCanvasSwapsItsSidesAsOneUndoStep()
    {
        PaintState state = new(new Document(60, 40));
        state.Document.Pixels[0, 0] = PaintColor.Black.Premultiplied;
        state.Transform(ImageTransform.RotateRight);
        Assert.Equal((40, 60), (state.Document.Width, state.Document.Height));
        // The top-left pixel is now at the top-right.
        Assert.Equal(PaintColor.Black.Premultiplied, state.Document.Pixels[39, 0]);
        Assert.Equal("Rotate", state.Document.History.UndoLabel);
        Assert.True(state.IsModified);
        state.Undo();
        Assert.Equal((60, 40), (state.Document.Width, state.Document.Height));
        Assert.Equal(PaintColor.Black.Premultiplied, state.Document.Pixels[0, 0]);
        state.Redo();
        Assert.Equal((40, 60), (state.Document.Width, state.Document.Height));

        state.Transform(ImageTransform.FlipVertical);
        Assert.Equal(PaintColor.Black.Premultiplied, state.Document.Pixels[39, 59]);
        Assert.Equal("Flip", state.Document.History.UndoLabel);
        Assert.Equal(2, state.Document.History.UndoCount);
    }

    [Fact]
    public void WithASelectionOnlyTheSelectedPixelsTurnAroundTheirCenter()
    {
        PaintState state = new(new Document(60, 40));
        // A 10 × 4 bar with a marked left end.
        state.Document.Pixels.Fill(new PixelRect(10, 10, 10, 4), PaintColor.Black.Premultiplied);
        state.Document.Pixels[10, 10] = PaintColor.White.Premultiplied;
        state.SelectTool(Tool.Select);
        state.PointerDown(new Vector2(10, 10));
        state.PointerMove(new Vector2(19.5f, 13.5f));
        state.PointerUp(new Vector2(19.5f, 13.5f));
        Assert.Equal(new PixelRect(10, 10, 10, 4), state.Selection?.Rect);

        state.Transform(ImageTransform.RotateRight);
        Assert.Equal((60, 40), (state.Document.Width, state.Document.Height));
        Assert.True(state.Selection!.IsFloating);
        // 4 × 10 now, around the same center (15, 12).
        Assert.Equal(new PixelRect(13, 7, 4, 10), state.Selection.Rect);
        Assert.Equal(0u, state.Document.Pixels[11, 11]);
        Assert.Equal(PaintColor.Black.Premultiplied, state.Document.Pixels[14, 15]);
        Assert.Equal(PaintColor.White.Premultiplied, state.Document.Pixels[16, 7]);
        state.Deselect();
        Assert.Equal("Rotate", state.Document.History.UndoLabel);
        state.Undo();
        Assert.Equal(PaintColor.White.Premultiplied, state.Document.Pixels[10, 10]);
        Assert.Equal(0u, state.Document.Pixels[14, 16]);
    }

    [Fact]
    public void ASelectionOfTheWholeCanvasTurnsTheCanvas()
    {
        PaintState state = new(new Document(60, 40));
        state.SelectAll();
        state.Transform(ImageTransform.RotateLeft);
        Assert.Equal((40, 60), (state.Document.Width, state.Document.Height));
        Assert.Null(state.Selection);
    }

    [Fact]
    public void ShortcutsAndTheMenuRotateAndFlipInTheWindow()
    {
        (TestAppContext cx, TestWindowHandle<PaintWindow> window, PaintState state) = WindowTests.Open();
        state.Document.Pixels[0, 0] = PaintColor.Black.Premultiplied;
        window.SimulateKeystrokes("secondary-shift-r");
        Assert.Equal((200, 300), (state.Document.Width, state.Document.Height));
        Assert.Equal(PaintColor.Black.Premultiplied, state.Document.Pixels[199, 0]);
        window.SimulateKeystrokes("secondary-shift-h");
        Assert.Equal(PaintColor.Black.Premultiplied, state.Document.Pixels[0, 0]);
        window.SimulateKeystrokes("secondary-z");
        window.SimulateKeystrokes("secondary-z");
        Assert.Equal((300, 200), (state.Document.Width, state.Document.Height));
        // The menu (macOS: the toolbar's rotate button) runs the same commands.
        cx.Update(app => window.RootView.Update(app, (v, c) => v.ToggleMenu(PaintMenu.Rotate, c)));
        window.DrawIfDirty();
        Assert.Equal(PaintMenu.Rotate, WindowTests.View(cx, window).OpenMenu);
        cx.Update(app => window.RootView.Update(app, (v, c) => v.TransformImage(ImageTransform.Rotate180, window.Window, c)));
        window.DrawIfDirty();
        Assert.Equal(PaintColor.Black.Premultiplied, state.Document.Pixels[299, 199]);
        // A drawn frame shows the rotated canvas (the tiles are rendered again at the new size).
        Assert.True(WindowTests.View(cx, window).Renderer.TileCount > 0);
    }
}
