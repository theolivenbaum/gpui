using System.Globalization;

namespace Gpui.Samples.VideoEditor.Model;

/// <summary>Maps timeline seconds to pixels for a zoom level (pixels per second) and a horizontal scroll (seconds).</summary>
public readonly record struct TimelineScale(double PixelsPerSecond, double ScrollSeconds)
{
    public const double MinZoom = 8;
    public const double MaxZoom = 480;

    public double ToX(double seconds) => (seconds - ScrollSeconds) * PixelsPerSecond;

    public double ToSeconds(double x) => (x / PixelsPerSecond) + ScrollSeconds;

    public double ToDuration(double width) => width / PixelsPerSecond;

    /// <summary>Zoom as 0..1 on a logarithmic slider.</summary>
    public static double ZoomToSlider(double pixelsPerSecond) =>
        Math.Log(pixelsPerSecond / MinZoom) / Math.Log(MaxZoom / MinZoom);

    public static double SliderToZoom(double value) =>
        MinZoom * Math.Pow(MaxZoom / MinZoom, Math.Clamp(value, 0, 1));

    /// <summary>The ruler's labelled step: the smallest "nice" interval at least <paramref name="minPixels"/> wide.</summary>
    public double RulerStep(double minPixels = 72)
    {
        ReadOnlySpan<double> steps = [0.1, 0.2, 0.5, 1, 2, 5, 10, 15, 30, 60, 120, 300];
        foreach (double step in steps)
        {
            if (step * PixelsPerSecond >= minPixels)
            {
                return step;
            }
        }
        return 600;
    }
}

/// <summary>Snapping during drags (Cut snaps to clip edges, the playhead and markers).</summary>
public static class Snapping
{
    /// <summary>Snap distance on screen.</summary>
    public const double ThresholdPixels = 8;

    /// <summary>Times other edits snap to: 0, the playhead, and every clip edge except <paramref name="exclude"/>'s.</summary>
    public static List<double> Targets(Project project, double playhead, ClipId? exclude)
    {
        List<double> targets = [0, playhead];
        foreach (Track track in project.Tracks)
        {
            foreach (Clip clip in track.Clips)
            {
                if (clip.Id != exclude)
                {
                    targets.Add(clip.Start);
                    targets.Add(clip.End);
                }
            }
        }
        return targets;
    }

    /// <summary>The nearest target within <paramref name="threshold"/> seconds of <paramref name="time"/>, if any.</summary>
    public static double? Nearest(double time, IReadOnlyList<double> targets, double threshold)
    {
        double? best = null;
        double bestDistance = threshold;
        foreach (double target in targets)
        {
            double distance = Math.Abs(target - time);
            if (distance <= bestDistance)
            {
                bestDistance = distance;
                best = target;
            }
        }
        return best;
    }

    /// <summary>
    /// Snaps a moving range [start, start+duration): whichever edge is closer to a target wins. Returns the snapped start
    /// and the target time snapped to (for the guide line), or the input and null.
    /// </summary>
    public static (double Start, double? Guide) SnapRange(double start, double duration, IReadOnlyList<double> targets, double threshold)
    {
        double? startSnap = Nearest(start, targets, threshold);
        double? endSnap = Nearest(start + duration, targets, threshold);
        if (startSnap is { } s && (endSnap is not { } e0 || Math.Abs(s - start) <= Math.Abs(e0 - (start + duration))))
        {
            return (s, s);
        }
        if (endSnap is { } e)
        {
            return (e - duration, e);
        }
        return (start, null);
    }
}

public static class Timecode
{
    /// <summary>Formats seconds as <c>m:ss.ff</c> (frames at <paramref name="frameRate"/>), like an editor's transport.</summary>
    public static string Format(double seconds, double frameRate = 30)
    {
        seconds = Math.Max(0, seconds);
        long totalFrames = (long)Math.Floor((seconds * frameRate) + 1e-6);
        long fps = (long)Math.Round(frameRate);
        long frames = totalFrames % fps;
        long totalSeconds = totalFrames / fps;
        return string.Create(CultureInfo.InvariantCulture, $"{totalSeconds / 60}:{totalSeconds % 60:00}.{frames:00}");
    }

    /// <summary>A ruler label: <c>0s</c>, <c>1:30</c>, <c>2.5s</c>.</summary>
    public static string RulerLabel(double seconds)
    {
        if (seconds >= 60)
        {
            int s = (int)Math.Round(seconds);
            return string.Create(CultureInfo.InvariantCulture, $"{s / 60}:{s % 60:00}");
        }
        return Math.Abs(seconds - Math.Round(seconds)) < 1e-6
            ? string.Create(CultureInfo.InvariantCulture, $"{(int)Math.Round(seconds)}s")
            : string.Create(CultureInfo.InvariantCulture, $"{seconds:0.#}s");
    }

    /// <summary>Snaps <paramref name="seconds"/> to the nearest frame boundary.</summary>
    public static double ToFrame(double seconds, double frameRate) => Math.Round(seconds * frameRate) / frameRate;
}
