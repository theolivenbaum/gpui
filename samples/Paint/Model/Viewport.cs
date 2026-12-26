using System.Numerics;

namespace Gpui.Samples.Paint;

/// <summary>
/// Where the canvas sits in the window's canvas area: its zoom and its top-left corner's offset from the area's
/// top-left, in logical pixels. Keeps the canvas centered along an axis where it fits, and otherwise lets it scroll
/// until its edge is <see cref="Margin"/> inside the area.
/// </summary>
public sealed class Viewport
{
    /// <summary>The zoom steps the zoom buttons, shortcuts and wheel move between.</summary>
    public static ReadOnlySpan<float> Levels => [1 / 8f, 1 / 6f, 1 / 4f, 1 / 3f, 1 / 2f, 2 / 3f, 3 / 4f, 1, 1.5f, 2, 3, 4, 6, 8, 12, 16, 24, 32];

    public const float MinZoom = 1 / 8f;
    public const float MaxZoom = 32;
    public const float Margin = 24;
    /// <summary>The pixel grid shows from this zoom up.</summary>
    public const float PixelGridZoom = 8;

    public float Zoom { get; private set; } = 1;

    /// <summary>The canvas's top-left corner, relative to the area's top-left.</summary>
    public Vector2 Offset { get; private set; }

    /// <summary>The area's size, set by the view each frame.</summary>
    public Vector2 Size { get; private set; }

    public bool HasSize => Size.X > 0 && Size.Y > 0;

    /// <summary>The canvas point under <paramref name="viewPoint"/> (relative to the area).</summary>
    public Vector2 ToCanvas(Vector2 viewPoint) => (viewPoint - Offset) / Zoom;

    /// <summary>Where a canvas point is shown, relative to the area.</summary>
    public Vector2 FromCanvas(Vector2 canvasPoint) => Offset + (canvasPoint * Zoom);

    /// <summary>Records the area's size and keeps the canvas in view.</summary>
    public void SetSize(Vector2 size, int canvasWidth, int canvasHeight)
    {
        Size = size;
        Clamp(canvasWidth, canvasHeight);
    }

    /// <summary>Zooms to <paramref name="zoom"/> keeping the canvas point under <paramref name="anchor"/> in place.</summary>
    public void ZoomTo(float zoom, Vector2 anchor, int canvasWidth, int canvasHeight)
    {
        zoom = Math.Clamp(zoom, MinZoom, MaxZoom);
        Vector2 canvasPoint = ToCanvas(anchor);
        Zoom = zoom;
        Offset = anchor - (canvasPoint * zoom);
        Clamp(canvasWidth, canvasHeight);
    }

    /// <summary>The next zoom level above (<paramref name="steps"/> &gt; 0) or below the current zoom.</summary>
    public float Step(int steps)
    {
        ReadOnlySpan<float> levels = Levels;
        float zoom = Zoom;
        for (int n = 0; n < Math.Abs(steps); n++)
        {
            float next = zoom;
            if (steps > 0)
            {
                foreach (float level in levels)
                {
                    if (level > zoom * 1.001f)
                    {
                        next = level;
                        break;
                    }
                }
            }
            else
            {
                for (int i = levels.Length - 1; i >= 0; i--)
                {
                    if (levels[i] < zoom * 0.999f)
                    {
                        next = levels[i];
                        break;
                    }
                }
            }
            zoom = next;
        }
        return zoom;
    }

    public Vector2 Center => Size / 2;

    /// <summary>The largest zoom (at most 100%) that shows the whole canvas, centered.</summary>
    public void Fit(int canvasWidth, int canvasHeight)
    {
        if (!HasSize)
        {
            return;
        }
        float zoom = MathF.Min((Size.X - (2 * Margin)) / canvasWidth, (Size.Y - (2 * Margin)) / canvasHeight);
        Zoom = Math.Clamp(MathF.Min(zoom, 1), MinZoom, MaxZoom);
        Offset = (Size - (new Vector2(canvasWidth, canvasHeight) * Zoom)) / 2;
        Clamp(canvasWidth, canvasHeight);
    }

    /// <summary>Shows the canvas at 100%, centered.</summary>
    public void ActualSize(int canvasWidth, int canvasHeight)
    {
        Zoom = 1;
        Offset = (Size - new Vector2(canvasWidth, canvasHeight)) / 2;
        Clamp(canvasWidth, canvasHeight);
    }

    public void ScrollBy(Vector2 delta, int canvasWidth, int canvasHeight)
    {
        Offset += delta;
        Clamp(canvasWidth, canvasHeight);
    }

    public void Clamp(int canvasWidth, int canvasHeight)
    {
        if (!HasSize)
        {
            return;
        }
        Offset = new Vector2(ClampAxis(Offset.X, canvasWidth * Zoom, Size.X), ClampAxis(Offset.Y, canvasHeight * Zoom, Size.Y));
    }

    private static float ClampAxis(float offset, float extent, float size)
    {
        if (extent + (2 * Margin) <= size)
        {
            // Centered, on whole pixels so the canvas doesn't blur.
            return MathF.Round((size - extent) / 2);
        }
        return Math.Clamp(offset, size - Margin - extent, Margin);
    }
}
