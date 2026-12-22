using System.Buffers;
using Gpui.Samples.VideoEditor.Model;

namespace Gpui.Samples.VideoEditor.Media;

/// <summary>
/// Procedural media: resolution-independent animations rendered straight into a frame of any size, and tone beds for
/// audio clips. They stand in for camera footage when ffmpeg isn't installed, so the demo project always has real frames.
/// </summary>
public static class Generators
{
    /// <summary>Renders generator <paramref name="kind"/> at <paramref name="time"/> seconds into the whole of <paramref name="frame"/>.</summary>
    public static void Render(GeneratorKind kind, double time, VideoFrame frame)
    {
        float t = (float)time;
        switch (kind)
        {
            case GeneratorKind.Aurora:
                Aurora(t, frame);
                break;
            case GeneratorKind.Orbits:
                Orbits(t, frame);
                break;
            case GeneratorKind.Waves:
                Waves(t, frame);
                break;
            case GeneratorKind.Sunset:
                Sunset(t, frame);
                break;
            case GeneratorKind.Pulse:
            case GeneratorKind.Ambient:
                // Audio: a quiet spectrum-like card, in case it's ever shown.
                Raster.LinearGradient(frame, 0x1d2b3a, 0x0f1720, 180);
                break;
        }
    }

    private static float Smooth(float edge0, float edge1, float x)
    {
        float k = Math.Clamp((x - edge0) / (edge1 - edge0), 0, 1);
        return k * k * (3 - (2 * k));
    }

    private static float Hash(int x, int y)
    {
        uint h = (uint)((x * 374761393) + (y * 668265263));
        h = (h ^ (h >> 13)) * 1274126177;
        return (h ^ (h >> 16)) / (float)uint.MaxValue;
    }

    private static void Sky(VideoFrame frame, int y, (float R, float G, float B) top, (float R, float G, float B) bottom, float horizon, Span<uint> row)
    {
        float k = Math.Clamp(y / horizon, 0, 1);
        uint color = Raster.Opaque(top.R + ((bottom.R - top.R) * k), top.G + ((bottom.G - top.G) * k), top.B + ((bottom.B - top.B) * k));
        row.Fill(color);
    }

    private static void Sunset(float t, VideoFrame frame)
    {
        int w = frame.Width, h = frame.Height;
        float s = h / 360f;
        float horizon = h * 0.64f;
        float sunX = w * (0.42f + (0.01f * t)), sunY = h * (0.42f + (0.018f * t)), sunR = 30 * s;
        float drift = t * 6 * s;
        for (int y = 0; y < h; y++)
        {
            Span<uint> row = frame.Row(y);
            Sky(frame, y, (0.20f, 0.16f, 0.42f), (1.0f, 0.55f, 0.32f), horizon, row);
            for (int x = 0; x < w; x++)
            {
                float fx = x + drift;
                float hill1 = horizon + (MathF.Sin(fx / (90 * s)) * 16 * s) + (MathF.Sin(fx / (37 * s)) * 6 * s);
                float hill2 = horizon + (40 * s) + (MathF.Sin((x + (drift * 2)) / (60 * s)) * 12 * s);
                float py = y + 0.5f;
                if (py > hill2)
                {
                    row[x] = Raster.Opaque(0.16f, 0.08f, 0.20f);
                    continue;
                }
                if (py > hill1)
                {
                    float k = (py - hill1) / (60 * s);
                    row[x] = Raster.Opaque(0.36f - (0.1f * k), 0.17f - (0.05f * k), 0.33f - (0.06f * k));
                    continue;
                }
                float dx = x + 0.5f - sunX, dy = py - sunY;
                float d = MathF.Sqrt((dx * dx) + (dy * dy));
                float glow = MathF.Max(0, 1 - (d / (sunR * 5)));
                glow *= glow * 0.55f;
                float disc = Math.Clamp(sunR - d + 0.5f, 0, 1);
                uint sky = row[x];
                float r = (((sky >> 16) & 0xFF) / 255f) + glow, g = (((sky >> 8) & 0xFF) / 255f) + (glow * 0.75f), b = ((sky & 0xFF) / 255f) + (glow * 0.4f);
                r += (1.0f - r) * disc;
                g += (0.93f - g) * disc;
                b += (0.70f - b) * disc;
                row[x] = Raster.Opaque(r, g, b);
            }
        }
    }

    private static void Aurora(float t, VideoFrame frame)
    {
        int w = frame.Width, h = frame.Height;
        float s = h / 360f;
        float[] center = ArrayPool<float>.Shared.Rent(w);
        float[] strength = ArrayPool<float>.Shared.Rent(w);
        float[] ridge = ArrayPool<float>.Shared.Rent(w);
        try
        {
            for (int x = 0; x < w; x++)
            {
                float fx = x / s;
                center[x] = h * 0.38f + (MathF.Sin((fx * 0.009f) + (t * 0.5f)) * 34 * s) + (MathF.Sin((fx * 0.023f) - (t * 0.9f)) * 14 * s);
                strength[x] = 0.55f + (0.45f * MathF.Sin((fx * 0.031f) + (t * 1.3f)) * MathF.Sin((fx * 0.007f) - (t * 0.4f)));
                ridge[x] = h * 0.80f + (MathF.Sin(fx * 0.013f) * 18 * s) + (MathF.Sin(fx * 0.041f) * 7 * s);
            }
            for (int y = 0; y < h; y++)
            {
                Span<uint> row = frame.Row(y);
                float k = (float)y / h;
                float br = 0.02f + (0.03f * k), bg = 0.04f + (0.08f * k), bb = 0.12f + (0.12f * k);
                for (int x = 0; x < w; x++)
                {
                    float py = y + 0.5f;
                    if (py > ridge[x])
                    {
                        row[x] = Raster.Opaque(0.01f, 0.02f, 0.04f);
                        continue;
                    }
                    float d = (py - center[x]) / s;
                    // A curtain: a sharp lower edge and a long glow upward.
                    float curtain = d > 0 ? MathF.Max(0, 1 - (d / 12)) : MathF.Max(0, 1 + (d / 85));
                    curtain = curtain * curtain * strength[x];
                    float r = br + (curtain * 0.10f), g = bg + (curtain * 0.85f), b = bb + (curtain * 0.55f);
                    // A faint magenta crown above.
                    float crown = MathF.Max(0, 1 - (MathF.Abs(d + 70) / 40)) * strength[x] * 0.35f;
                    r += crown * 0.6f;
                    b += crown * 0.5f;
                    if (Hash(x / Math.Max(1, (int)s), y / Math.Max(1, (int)s)) > 0.9985f && py < ridge[x] - (10 * s))
                    {
                        float twinkle = 0.6f + (0.4f * MathF.Sin((t * 3) + x));
                        r += twinkle;
                        g += twinkle;
                        b += twinkle;
                    }
                    row[x] = Raster.Opaque(r, g, b);
                }
            }
        }
        finally
        {
            ArrayPool<float>.Shared.Return(center);
            ArrayPool<float>.Shared.Return(strength);
            ArrayPool<float>.Shared.Return(ridge);
        }
    }

    private static void Waves(float t, VideoFrame frame)
    {
        int w = frame.Width, h = frame.Height;
        float s = h / 360f;
        float horizon = h * 0.42f;
        const int Layers = 6;
        Span<float> amp = stackalloc float[Layers];
        Span<float> freq = stackalloc float[Layers];
        Span<float> speed = stackalloc float[Layers];
        for (int k = 0; k < Layers; k++)
        {
            amp[k] = (3 + (k * 2.6f)) * s;
            freq[k] = 0.045f / (1 + (k * 0.45f)) / s;
            speed[k] = 0.8f + (k * 0.35f);
        }
        float sunX = w * 0.68f;
        for (int y = 0; y < h; y++)
        {
            Span<uint> row = frame.Row(y);
            float py = y + 0.5f;
            if (py < horizon)
            {
                Sky(frame, y, (0.38f, 0.62f, 0.92f), (0.93f, 0.95f, 0.97f), horizon, row);
                continue;
            }
            for (int x = 0; x < w; x++)
            {
                float depth = (py - horizon) / (h - horizon);
                float r = 0.15f - (0.1f * depth), g = 0.48f - (0.2f * depth), b = 0.66f - (0.22f * depth);
                for (int k = 0; k < Layers; k++)
                {
                    float baseY = horizon + ((h - horizon) * (k + 1) / (Layers + 0.6f));
                    float crest = baseY + (MathF.Sin((x * freq[k]) + (t * speed[k]) + (k * 1.7f)) * amp[k]);
                    float foam = 1 - Math.Clamp(MathF.Abs(py - crest) / (1.4f * s), 0, 1);
                    if (py > crest)
                    {
                        float shade = 1 - (Math.Clamp((py - crest) / (26 * s), 0, 1) * 0.25f);
                        r = (0.10f - (k * 0.012f)) * shade;
                        g = (0.42f - (k * 0.035f)) * shade;
                        b = (0.62f - (k * 0.03f)) * shade;
                    }
                    r += foam * 0.5f;
                    g += foam * 0.5f;
                    b += foam * 0.45f;
                }
                // Sun glint on the water.
                float glint = MathF.Max(0, 1 - (MathF.Abs(x - sunX) / (70 * s * (1 + depth)))) * (1 - depth) * 0.35f;
                glint *= 0.6f + (0.4f * MathF.Sin((x * 0.3f / s) + (t * 4) + (y * 0.7f / s)));
                row[x] = Raster.Opaque(r + glint, g + glint, b + (glint * 0.9f));
            }
        }
    }

    private static void Orbits(float t, VideoFrame frame)
    {
        int w = frame.Width, h = frame.Height;
        float s = h / 360f;
        float cx = w * 0.5f, cy = h * 0.5f;
        for (int y = 0; y < h; y++)
        {
            Span<uint> row = frame.Row(y);
            for (int x = 0; x < w; x++)
            {
                float dx = (x + 0.5f - cx) / s, dy = (y + 0.5f - cy) / s;
                float d = MathF.Sqrt((dx * dx) + (dy * dy));
                float v = MathF.Max(0, 1 - (d / 260));
                float r = 0.05f + (0.10f * v), g = 0.05f + (0.06f * v), b = 0.12f + (0.20f * v);
                // Orbit rings.
                for (int ring = 1; ring <= 3; ring++)
                {
                    float rr = 42 * ring;
                    float line = MathF.Max(0, 1 - MathF.Abs(d - rr));
                    r += line * 0.10f;
                    g += line * 0.12f;
                    b += line * 0.18f;
                }
                // The star.
                float glow = MathF.Max(0, 1 - (d / 40));
                glow *= glow;
                float core = Math.Clamp(16 - d, 0, 1);
                r += (glow * 0.9f) + core;
                g += (glow * 0.7f) + core;
                b += (glow * 0.3f) + (core * 0.8f);
                row[x] = Raster.Opaque(r, g, b);
            }
        }
        ReadOnlySpan<uint> colors = [0x5ac8fa, 0xff9f0a, 0x30d158];
        for (int ring = 1; ring <= 3; ring++)
        {
            float angle = (t * (1.2f / ring)) + (ring * 2.1f);
            float px = cx + (MathF.Cos(angle) * 42 * ring * s), py = cy + (MathF.Sin(angle) * 42 * ring * s);
            float radius = (5 + (ring * 2)) * s;
            Raster.FillRounded(frame, new RectF(px - radius, py - radius, radius * 2, radius * 2), radius, Raster.Argb(colors[ring - 1]));
        }
    }

    /// <summary>The audio generator's signal at <paramref name="time"/> (-1..1), for export.</summary>
    public static float Sample(GeneratorKind kind, double time)
    {
        switch (kind)
        {
            case GeneratorKind.Pulse:
            {
                double beat = time % 0.5;
                double kick = Math.Sin(2 * Math.PI * (55 + (90 * Math.Exp(-beat * 30))) * beat) * Math.Exp(-beat * 9);
                double pad = Math.Sin(2 * Math.PI * 220 * time) * 0.08;
                return (float)((kick * 0.7) + pad);
            }
            case GeneratorKind.Ambient:
            {
                double lfo = 0.6 + (0.4 * Math.Sin(2 * Math.PI * 0.12 * time));
                double chord = Math.Sin(2 * Math.PI * 220 * time) + (0.7 * Math.Sin(2 * Math.PI * 261.63 * time)) + (0.6 * Math.Sin(2 * Math.PI * 329.63 * time));
                return (float)(chord * 0.18 * lfo);
            }
            case GeneratorKind.Aurora:
            case GeneratorKind.Orbits:
            case GeneratorKind.Waves:
            case GeneratorKind.Sunset:
                return 0;
        }
        return 0;
    }

    /// <summary>The loudness envelope (0..1) at <paramref name="time"/>, for timeline waveforms.</summary>
    public static float Envelope(GeneratorKind kind, double time) => kind switch
    {
        GeneratorKind.Pulse => (float)(0.25 + (0.7 * Math.Exp(-(time % 0.5) * 9))),
        GeneratorKind.Ambient => (float)(0.35 + (0.25 * Math.Sin(2 * Math.PI * 0.12 * time)) + (0.12 * Math.Sin(time * 2.3)) + (0.06 * Math.Sin(time * 7.1))),
        GeneratorKind.Aurora or GeneratorKind.Orbits or GeneratorKind.Waves or GeneratorKind.Sunset => 0,
    };
}
