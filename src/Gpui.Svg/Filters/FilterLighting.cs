namespace Gpui.Svg.Filters;

/// <summary><c>feDiffuseLighting</c> and <c>feSpecularLighting</c> (filtra_kernels 0.1.1 <c>lighting.rs</c>).</summary>
internal static class FilterLighting
{
    private static float Fma(float a, float b, float c) => FilterKernels.Fma(a, b, c);

    public static void Lighting(PixelImage src, PixelImage dst, LightingParams lighting)
    {
        IntRect rect = dst.Rect;
        if (rect.IsEmpty)
        {
            return;
        }
        int width = rect.Width, height = rect.Height;
        // The rows above, at and below the current one, with a pixel of padding on each side.
        float[][] rows = [new float[width + 2], new float[width + 2], new float[width + 2]];
        float[] slopeX = new float[width], slopeY = new float[width];
        AlphaRow(src, rect, 0, rows[1]);
        if (height > 1)
        {
            AlphaRow(src, rect, 1, rows[2]);
        }
        for (int y = 0; y < height; y++)
        {
            if (y > 0)
            {
                (rows[0], rows[1], rows[2]) = (rows[1], rows[2], rows[0]);
                if (y + 1 < height)
                {
                    AlphaRow(src, rect, y + 1, rows[2]);
                }
            }
            float[]? above = y > 0 ? rows[0] : null;
            float[]? below = y + 1 < height ? rows[2] : null;
            Gradient(above, rows[1], below, width, slopeX, slopeY);
            Shade(dst, lighting, rect, y, rows[1], slopeX, slopeY);
        }
    }

    private static void AlphaRow(PixelImage src, IntRect rect, int y, float[] row)
    {
        int width = rect.Width;
        for (int i = 0; i < width; i++)
        {
            row[i + 1] = src.Get(rect.X0 + i, rect.Y0 + y).A * (1f / 255);
        }
        if (width > 1)
        {
            row[0] = (2 * row[1]) - row[2];
            row[width + 1] = (2 * row[width]) - row[width - 1];
        }
        else
        {
            row[0] = row[1];
            row[2] = row[1];
        }
    }

    // The slopes of the alpha with the Sobel kernels of §9.10; at the edges the padding
    // extrapolates each row linearly, and missing rows drop out of the weights.
    private static void Gradient(float[]? above, float[] center, float[]? below, int width, float[] slopeX, float[] slopeY)
    {
        float aboveWeight = above is null ? 0 : 1, belowWeight = below is null ? 0 : 1;
        float rowsScale = 1f / (aboveWeight + 2 + belowWeight);
        float span = aboveWeight + belowWeight;
        float differenceScale = span > 0 ? 2f / span : 0;
        float[] a = above ?? center, b = below ?? center;
        float ColumnDifference(int x) => differenceScale * (b[x + 1] - a[x + 1]);
        for (int x = 0; x < width; x++)
        {
            float Horizontal(float[] row) => row[x + 2] - row[x];
            float Vertical(int offset) => (b[x + offset] - a[x + offset]) * differenceScale;
            float xSum = (Horizontal(a) * aboveWeight) + (Horizontal(center) * 2f) + (Horizontal(b) * belowWeight);
            slopeX[x] = xSum * rowsScale;
            float ySum = Vertical(0) + (Vertical(1) * 2f) + Vertical(2);
            slopeY[x] = ySum * 0.25f;
        }
        if (width == 1)
        {
            slopeY[0] = ColumnDifference(0);
        }
        else
        {
            slopeY[0] = ((2f * ColumnDifference(0)) + ColumnDifference(1)) / 3f;
            slopeY[width - 1] = ((2f * ColumnDifference(width - 1)) + ColumnDifference(width - 2)) / 3f;
        }
    }

    private static void Shade(PixelImage dst, LightingParams lighting, IntRect rect, int y, float[] alpha, float[] slopeX, float[] slopeY)
    {
        float scaleX = lighting.ScaleX, scaleY = lighting.ScaleY;
        float surfaceScale = lighting.SurfaceScale;
        float normalX = -surfaceScale * scaleX;
        float normalY = -surfaceScale * scaleY;
        // Each pixel is lit at its corner with the smallest user-space coordinates.
        float originX = lighting.OriginX - (scaleX < 0 ? 1 : 0);
        float originY = lighting.OriginY - (scaleY < 0 ? 1 : 0);
        float userY = ((rect.Y0 + (float)y) - originY) / scaleY;
        Light light = lighting.Light;
        for (int x = 0; x < rect.Width; x++)
        {
            float nx = slopeX[x] * normalX;
            float ny = slopeY[x] * normalY;
            float length = 1f / MathF.Sqrt(Fma(nx, nx, Fma(ny, ny, 1)));
            float nnx = nx * length, nny = ny * length, nnz = length;
            int chunk = x & ~7;
            float lane = x - chunk;
            float userX = (lane + ((rect.X0 + (float)chunk) - originX)) / scaleX;
            float pz = alpha[x + 1] * surfaceScale;
            float lx, ly, lz, intensity;
            switch (light.Model)
            {
                case LightModel.Distant:
                    (lx, ly, lz, intensity) = (light.DirX, light.DirY, light.DirZ, 1);
                    break;
                case LightModel.Point:
                    (lx, ly, lz, _) = Towards(light, userX, userY, pz);
                    intensity = 1;
                    break;
                case LightModel.Spot:
                {
                    float inverse;
                    (lx, ly, lz, inverse) = Towards(light, userX, userY, pz);
                    float cosine = -((lx * light.DirX) + (ly * light.DirY) + (lz * light.DirZ));
                    float lit = cosine > 0 ? FilterKernels.Pow(cosine, light.Exponent) : 0;
                    if (light.Cone is { } limit)
                    {
                        // Anti-aliases the cone's edge over one pixel.
                        float dx = Fma(cosine, lx, light.DirX) * inverse * (1f / scaleX);
                        float dy = Fma(cosine, ly, light.DirY) * inverse * (1f / scaleY);
                        float change = MathF.Sqrt(Fma(dx, dx, dy * dy));
                        float coverage = FilterKernels.Min(FilterKernels.Max(((cosine - limit) / change) + 0.5f, 0), 1);
                        intensity = lit * coverage;
                    }
                    else
                    {
                        intensity = lit;
                    }
                    break;
                }
                default:
                    throw new InvalidOperationException();
            }
            float r, g, b, a;
            if (!lighting.Specular)
            {
                float factor = Fma(nnx, lx, Fma(nny, ly, nnz * lz)) * intensity * lighting.Constant;
                float Channel(float color) => FilterKernels.Min(FilterKernels.Max(factor * color, 0), 1) * 255;
                (r, g, b, a) = (Channel(lighting.R), Channel(lighting.G), Channel(lighting.B), 255);
            }
            else
            {
                // The halfway vector between the light and the eye at (0, 0, 1).
                float hz = lz + 1;
                float hl = 1f / MathF.Sqrt(Fma(lx, lx, Fma(ly, ly, hz * hz)));
                float cosine = Fma(nnx, lx, Fma(nny, ly, nnz * hz)) * hl;
                float factor = FilterKernels.Pow(FilterKernels.Max(cosine, 0), lighting.Exponent) * intensity * lighting.Constant;
                float Channel(float color) => FilterKernels.Min(FilterKernels.Max(factor * color, 0), 1);
                (r, g, b) = (Channel(lighting.R), Channel(lighting.G), Channel(lighting.B));
                a = FilterKernels.Max(FilterKernels.Max(r, g), b);
                (r, g, b, a) = (r * 255, g * 255, b * 255, a * 255);
            }
            dst.Set(rect.X0 + x, rect.Y0 + y, FilterKernels.Pack(r), FilterKernels.Pack(g), FilterKernels.Pack(b), FilterKernels.Pack(a));
        }
    }

    private static (float, float, float, float) Towards(Light light, float px, float py, float pz)
    {
        float dx = light.X - px, dy = light.Y - py, dz = light.Z - pz;
        float distance = MathF.Sqrt(Fma(dx, dx, Fma(dy, dy, dz * dz)));
        float inverse = 1f / distance;
        return (dx * inverse, dy * inverse, dz * inverse, inverse);
    }
}
