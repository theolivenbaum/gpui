using System.Numerics;

namespace Gpui.Samples.Paint;

/// <summary>
/// Paints a small landscape through the app's own tools (fill, brush, line, ellipse, text), so a screenshot or a
/// first run shows the app working. Every step is an ordinary undoable edit.
/// </summary>
public static class DemoDrawing
{
    private static Vector2 P(float x, float y) => new(x, y);

    public static void Draw(PaintState state)
    {
        Tool tool = state.Tool;
        PaintColor primary = state.Primary;

        // Sky, deeper toward the top.
        Fill(state, 0xa4d8f3, P(10, 10));
        Stroke(state, Tool.Brush, 0x8cc8ec, 64, BrushTip.Soft, [P(-40, 4), P(1000, 4)]);
        Stroke(state, Tool.Brush, 0x96cfef, 64, BrushTip.Soft, [P(-40, 40), P(1000, 40)]);

        // Sun with a soft glow.
        Stroke(state, Tool.Brush, 0xfbe7a1, 64, BrushTip.Soft, [P(745, 128), P(746, 129)]);
        Shape(state, Tool.Ellipse, 0xf8cf45, ShapeStyle.Filled, 1, P(712, 96), P(778, 162));

        // Clouds.
        foreach ((float x, float y, float s) in (ReadOnlySpan<(float, float, float)>)[(170, 110, 1f), (430, 70, 0.75f)])
        {
            Shape(state, Tool.Ellipse, 0xffffff, ShapeStyle.Filled, 1, P(x, y + (14 * s)), P(x + (70 * s), y + (50 * s)));
            Shape(state, Tool.Ellipse, 0xffffff, ShapeStyle.Filled, 1, P(x + (34 * s), y), P(x + (112 * s), y + (56 * s)));
            Shape(state, Tool.Ellipse, 0xffffff, ShapeStyle.Filled, 1, P(x + (80 * s), y + (18 * s)), P(x + (150 * s), y + (54 * s)));
        }

        // Mountains: a ridge line closed off along the bottom, then filled.
        Vector2[] ridge = [P(-4, 352), P(120, 250), P(205, 300), P(330, 178), P(450, 290), P(560, 225), P(690, 330), P(820, 240), P(964, 330)];
        for (int i = 0; i + 1 < ridge.Length; i++)
        {
            Shape(state, Tool.Line, 0x5d6f99, ShapeStyle.Outline, 3, ridge[i], ridge[i + 1]);
        }
        Shape(state, Tool.Line, 0x5d6f99, ShapeStyle.Outline, 3, P(-4, 600), P(964, 600));
        state.FillTolerance = 40;
        Fill(state, 0x8394bb, P(330, 300));
        state.FillTolerance = 32;
        // Snow on the two highest peaks: a jagged edge below each, filled.
        foreach (Vector2[] edge in (ReadOnlySpan<Vector2[]>)[
            [P(298, 210), P(310, 201), P(320, 213), P(334, 202), P(347, 213), P(363, 208)],
            [P(790, 261), P(802, 254), P(812, 265), P(826, 255), P(838, 265), P(853, 261)]])
        {
            for (int i = 0; i + 1 < edge.Length; i++)
            {
                Shape(state, Tool.Line, 0xf4f7fb, ShapeStyle.Outline, 2, edge[i], edge[i + 1]);
            }
        }
        Fill(state, 0xf4f7fb, P(330, 192));
        Fill(state, 0xf4f7fb, P(820, 250));

        // Hills and a lake.
        Shape(state, Tool.Ellipse, 0x86c06a, ShapeStyle.Filled, 1, P(-260, 360), P(640, 820));
        Shape(state, Tool.Ellipse, 0x62a85a, ShapeStyle.Filled, 1, P(380, 392), P(1240, 860));
        Shape(state, Tool.Ellipse, 0x5fb0de, ShapeStyle.Filled, 1, P(110, 500), P(470, 566));
        Stroke(state, Tool.Brush, 0xa9daf3, 4, BrushTip.Hard, [P(170, 522), P(240, 522)]);
        Stroke(state, Tool.Brush, 0xa9daf3, 4, BrushTip.Hard, [P(300, 542), P(390, 542)]);

        // A winding path.
        Stroke(state, Tool.Brush, 0xe9d7a8, 22, BrushTip.Soft, [P(700, 640), P(690, 590), P(650, 545), P(668, 500), P(640, 452)]);

        // Trees.
        foreach ((float x, float y, float s) in (ReadOnlySpan<(float, float, float)>)[(560, 470, 1f), (600, 500, 1.25f), (820, 450, 1.1f), (868, 480, 0.9f), (60, 450, 1f)])
        {
            Shape(state, Tool.Line, 0x7a5236, ShapeStyle.Outline, 6 * s, P(x, y), P(x, y + (46 * s)));
            Shape(state, Tool.Ellipse, 0x2f7d45, ShapeStyle.Filled, 1, P(x - (24 * s), y - (46 * s)), P(x + (24 * s), y + (14 * s)));
            Stroke(state, Tool.Brush, 0x4c9c5c, 10 * s, BrushTip.Soft, [P(x - (8 * s), y - (24 * s)), P(x - (4 * s), y - (30 * s))]);
        }

        // A signature in the corner.
        if (state.TextRasterizer is not null)
        {
            state.SelectTool(Tool.Text);
            state.FontSize = 30;
            state.Primary = PaintColor.White;
            state.PointerDown(P(36, 600));
            state.PointerUp(P(36, 600));
            state.SetText("Hello from GPUI");
            state.CommitText();
            state.FontSize = 32;
        }

        state.HoverPoint = null;
        state.HoverPixel = null;
        state.SelectTool(Tool.Brush);
        state.Edge = BrushTip.Soft;
        state.Primary = primary;
        state.Secondary = PaintColor.White;
        if (tool != Tool.Brush)
        {
            state.SelectTool(tool);
        }
    }

    private static void Fill(PaintState state, uint rgb, Vector2 at)
    {
        state.SelectTool(Tool.Fill);
        state.Primary = PaintColor.FromRgb(rgb);
        state.PointerDown(at);
        state.PointerUp(at);
    }

    private static void Stroke(PaintState state, Tool tool, uint rgb, float width, BrushTip edge, ReadOnlySpan<Vector2> points)
    {
        state.SelectTool(tool);
        state.Width = width;
        state.Edge = edge;
        state.Primary = PaintColor.FromRgb(rgb);
        state.PointerDown(points[0]);
        for (int i = 1; i < points.Length; i++)
        {
            // Through the points in small steps, as a mouse would move.
            Vector2 from = points[i - 1], to = points[i];
            int steps = Math.Max(1, (int)(Vector2.Distance(from, to) / 6));
            for (int s = 1; s <= steps; s++)
            {
                state.PointerMove(Vector2.Lerp(from, to, s / (float)steps));
            }
        }
        state.PointerUp(points[^1]);
    }

    private static void Shape(PaintState state, Tool tool, uint rgb, ShapeStyle style, float width, Vector2 from, Vector2 to)
    {
        state.SelectTool(tool);
        state.ShapeStyle = style;
        state.Width = width;
        state.Primary = PaintColor.FromRgb(rgb);
        state.PointerDown(from);
        state.PointerMove(to);
        state.PointerUp(to);
    }
}
