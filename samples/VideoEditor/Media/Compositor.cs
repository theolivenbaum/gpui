using Gpui.Samples.VideoEditor.Model;

namespace Gpui.Samples.VideoEditor.Media;

/// <summary>Where the compositor gets pixels it can't generate itself.</summary>
public interface IMediaFrames
{
    /// <summary>
    /// A frame of a file-backed visual asset at <paramref name="sourceTime"/>, ideally <paramref name="width"/>×
    /// <paramref name="height"/> (it's scaled to fit), or null when none is available (yet).
    /// </summary>
    VideoFrame? FileFrame(Clip clip, MediaAsset asset, double sourceTime, int width, int height);

    /// <summary>A rasterized line of title text <paramref name="pixelSize"/> pixels tall, or null.</summary>
    AlphaMask? TextMask(string text, float pixelSize);
}

/// <summary>
/// Composites a project at a point in time into a frame, after Cut's <c>compositor.rs</c> (bottom track first, then
/// overlays and titles), with a Cap-style canvas: a solid or gradient background behind an inset, rounded video area.
/// The preview renders at the preview's pixel size and export at the output size: the same code, so what you see is
/// what you export. Reuses its scratch frames, so steady-state playback doesn't allocate.
/// </summary>
public sealed class Compositor
{
    private readonly List<VideoFrame?> _scratch = [];

    /// <summary>Seconds titles take to fade in and out.</summary>
    public const double TitleFade = 0.3;

    /// <summary>The inset video area of a <paramref name="width"/>×<paramref name="height"/> canvas.</summary>
    public static RectF ContentRect(CanvasSettings canvas, int width, int height)
    {
        float pad = (float)(canvas.Padding * Math.Min(width, height));
        return new RectF(pad, pad, width - (2 * pad), height - (2 * pad));
    }

    /// <summary>Where a visual clip's layer lands on the canvas: fitted into the content area, then scaled and moved.</summary>
    public static RectF LayerRect(CanvasSettings canvas, MediaAsset asset, Clip clip, int width, int height)
    {
        RectF content = ContentRect(canvas, width, height);
        double aspect = asset.Height > 0 ? (double)asset.Width / asset.Height : 16.0 / 9;
        double w = content.Width, h = content.Height;
        if (w / h > aspect)
        {
            w = h * aspect;
        }
        else
        {
            h = w / aspect;
        }
        w *= clip.Scale;
        h *= clip.Scale;
        double cx = content.X + (content.Width / 2) + (clip.X * width);
        double cy = content.Y + (content.Height / 2) + (clip.Y * height);
        return new RectF((float)(cx - (w / 2)), (float)(cy - (h / 2)), (float)w, (float)h);
    }

    /// <summary>A title's opacity at <paramref name="time"/>, with short fades at its ends.</summary>
    public static double TitleOpacity(Clip clip, double time) =>
        clip.Opacity * Math.Clamp(Math.Min((time - clip.Start) / TitleFade, (clip.End - time) / TitleFade), 0, 1);

    /// <summary>Text clips' font size in pixels on a canvas <paramref name="height"/> pixels tall.</summary>
    public static float TitlePixelSize(Clip clip, int height) => (float)Math.Max(4, clip.TextSize * clip.Scale * height);

    public void Compose(Project project, double time, VideoFrame target, IMediaFrames media)
    {
        CanvasSettings canvas = project.Canvas;
        int width = target.Width, height = target.Height;
        switch (canvas.Background)
        {
            case BackgroundKind.Solid:
                target.Clear(Raster.Argb(canvas.ColorA));
                break;
            case BackgroundKind.Gradient:
                Raster.LinearGradient(target, canvas.ColorA, canvas.ColorB, canvas.GradientAngle);
                break;
        }
        RectF content = ContentRect(canvas, width, height);
        float contentRadius = (float)(canvas.Rounding * Math.Min(content.Width, content.Height));
        int slot = 0;
        for (int i = project.Tracks.Length - 1; i >= 0; i--)
        {
            Track track = project.Tracks[i];
            if (track.Hidden || track.Kind == TrackKind.Audio || track.ClipAt(time) is not { } clip || project.Asset(clip.Asset) is not { } asset)
            {
                continue;
            }
            if (track.Kind == TrackKind.Text)
            {
                DrawTitle(target, clip, time, media);
                continue;
            }
            RectF rect = LayerRect(canvas, asset, clip, width, height);
            float radius = (float)(canvas.Rounding * Math.Min(rect.Width, rect.Height));
            if (track.Kind == TrackKind.Overlay || canvas.Padding > 0.005)
            {
                Raster.Shadow(target, rect, radius, Math.Max(2, Math.Min(rect.Width, rect.Height) * 0.03f), (float)(0.22 * clip.Opacity));
            }
            if (track.Kind == TrackKind.Video && canvas.Padding <= 0.005 && clip.Scale >= 1)
            {
                radius = contentRadius;
            }
            DrawLayer(target, clip, asset, clip.SourceTimeAt(time), rect, radius, media, slot++);
        }
    }

    private void DrawLayer(VideoFrame target, Clip clip, MediaAsset asset, double sourceTime, RectF rect, float radius, IMediaFrames media, int slot)
    {
        int w = Math.Max(1, (int)MathF.Round(rect.Width)), h = Math.Max(1, (int)MathF.Round(rect.Height));
        if (asset.Generator is { } generator)
        {
            // Generated media renders at exactly the layer's size, so it's sharp at any scale.
            VideoFrame scratch = Scratch(slot, w, h);
            Generators.Render(generator, sourceTime, scratch);
            Raster.Composite(target, scratch, new RectF(MathF.Round(rect.X), MathF.Round(rect.Y), w, h), (float)clip.Opacity, radius);
        }
        else if (media.FileFrame(clip, asset, sourceTime, w, h) is { } frame)
        {
            Raster.Composite(target, frame, rect, (float)clip.Opacity, radius);
        }
        else
        {
            // Not decoded yet (or no decoder): a dark placeholder keeps the layout readable.
            Raster.FillRounded(target, rect, radius, Raster.Argb(0x1c1c1e, (float)clip.Opacity));
        }
    }

    private static void DrawTitle(VideoFrame target, Clip clip, double time, IMediaFrames media)
    {
        if (string.IsNullOrWhiteSpace(clip.Text) || media.TextMask(clip.Text, TitlePixelSize(clip, target.Height)) is not { } mask)
        {
            return;
        }
        float opacity = (float)TitleOpacity(clip, time);
        if (opacity <= 0)
        {
            return;
        }
        int cx = (int)MathF.Round((target.Width / 2f) + (float)(clip.X * target.Width));
        int cy = (int)MathF.Round((target.Height / 2f) + (float)(clip.Y * target.Height));
        int x = cx - (mask.Width / 2), y = cy - (mask.Height / 2);
        int shadow = Math.Max(1, target.Height / 270);
        Raster.DrawMask(target, mask, x, y + shadow, Raster.Argb(0x000000, 0.35f * opacity));
        Raster.DrawMask(target, mask, x, y, Raster.Argb(clip.TextColor, opacity));
    }

    private VideoFrame Scratch(int slot, int width, int height)
    {
        while (_scratch.Count <= slot)
        {
            _scratch.Add(null);
        }
        if (_scratch[slot] is not { } frame || frame.Width != width || frame.Height != height)
        {
            frame = new VideoFrame(width, height);
            _scratch[slot] = frame;
        }
        return frame;
    }
}
