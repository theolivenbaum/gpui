namespace Gpui.Samples.Paint.Tests;

public class DemoTests
{
    [Fact]
    public void TheDemoDrawsALandscape()
    {
        PaintState state = new();
        DemoDrawing.Draw(state);
        Bitmap pixels = state.Document.Pixels;
        PaintColor At(int x, int y) => PaintColor.FromPremultiplied(pixels[x, y]);
        // Sky at the top, snow on a peak, mountain below it, sun, lake.
        Assert.Equal(PaintColor.FromRgb(0xa4d8f3), At(100, 150));
        Assert.Equal(PaintColor.FromRgb(0xf4f7fb), At(330, 195));
        Assert.Equal(PaintColor.FromRgb(0x8394bb), At(330, 300));
        Assert.Equal(PaintColor.FromRgb(0xf8cf45), At(745, 129));
        Assert.Equal(PaintColor.FromRgb(0x5fb0de), At(250, 533));
        Assert.True(state.Document.History.UndoCount > 20);
        Assert.Equal(Tool.Brush, state.Tool);
        Assert.Null(state.HoverPoint);
    }
}

public class FillTests
{
    [Fact]
    public void FillStopsAtALine()
    {
        PaintState state = new(new Document(200, 100));
        state.SelectTool(Tool.Fill);
        state.Primary = PaintColor.FromRgb(0xa4d8f3);
        state.PointerDown(new Vector2(5, 5));
        state.PointerUp(new Vector2(5, 5));
        state.SelectTool(Tool.Line);
        state.Width = 3;
        state.Primary = PaintColor.FromRgb(0x5d6f99);
        state.PointerDown(new Vector2(-4, 50));
        state.PointerMove(new Vector2(204, 50));
        state.PointerUp(new Vector2(204, 50));
        Assert.Equal(PaintColor.FromRgb(0x5d6f99), PaintColor.FromPremultiplied(state.Document.Pixels[100, 50]));
        state.SelectTool(Tool.Fill);
        state.FillTolerance = 40;
        state.Primary = PaintColor.FromRgb(0x8394bb);
        state.PointerDown(new Vector2(100, 80));
        state.PointerUp(new Vector2(100, 80));
        Assert.Equal(PaintColor.FromRgb(0x8394bb), PaintColor.FromPremultiplied(state.Document.Pixels[100, 80]));
        Assert.Equal(PaintColor.FromRgb(0x5d6f99), PaintColor.FromPremultiplied(state.Document.Pixels[100, 50]));
        Assert.Equal(PaintColor.FromRgb(0xa4d8f3), PaintColor.FromPremultiplied(state.Document.Pixels[100, 20]));
    }
}
