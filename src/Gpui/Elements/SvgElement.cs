namespace Gpui;

/// <summary>
/// A transformation of a painted SVG around its center (Rust's <c>Transformation</c>). It
/// affects only rendering, not layout or hit testing.
/// </summary>
public readonly record struct Transformation(float ScaleX, float ScaleY, Point<Pixels> Translate, Radians Rotate, float Alpha)
{
    public static Transformation Identity => new(1, 1, default, default, 1);

    public static Transformation Scale(float x, float y) => Identity with { ScaleX = x, ScaleY = y };

    public static Transformation Translation(Point<Pixels> offset) => Identity with { Translate = offset };

    public static Transformation Rotation(Radians angle) => Identity with { Rotate = angle };

    public Transformation WithAlpha(float alpha) => this with { Alpha = alpha };

    /// <summary>The device-space matrix for an SVG centered at <paramref name="center"/>.</summary>
    public TransformationMatrix ToMatrix(Point<Pixels> center, float scaleFactor)
    {
        float cx = center.X.Value * scaleFactor, cy = center.Y.Value * scaleFactor;
        // Read bottom-up: move the center to the origin, scale, rotate, move back and translate.
        return TransformationMatrix.Translation(cx + (Translate.X.Value * scaleFactor), cy + (Translate.Y.Value * scaleFactor))
            .Compose(TransformationMatrix.Rotation(Rotate))
            .Compose(TransformationMatrix.Scaling(ScaleX, ScaleY))
            .Compose(TransformationMatrix.Translation(-cx, -cy));
    }
}

/// <summary>
/// An SVG icon (Rust's <c>svg()</c>): rendered as a monochrome mask tinted with the element's
/// text color (<c>.TextColor(...)</c>), from an asset path or raw bytes.
/// </summary>
public sealed class SvgElement : Div
{
    private string? _path;
    private string? _externalPath;
    private byte[]? _data;
    private string? _dataPath;
    private Transformation? _transformation;

    /// <summary>The asset path of the SVG in the app's <see cref="IAssetSource"/>.</summary>
    public SvgElement Path(string path)
    {
        _path = path;
        return this;
    }

    /// <summary>A file system path to the SVG, loaded asynchronously.</summary>
    public SvgElement ExternalPath(string path)
    {
        _externalPath = path;
        return this;
    }

    /// <summary>Raw SVG bytes; cached by their content hash.</summary>
    public SvgElement Data(byte[] data)
    {
        _data = data;
        _dataPath = SvgRenderer.DataPath(data);
        return this;
    }

    public SvgElement WithTransformation(Transformation transformation)
    {
        _transformation = transformation;
        return this;
    }

    public new SvgElement WithId(ElementId id)
    {
        base.WithId(id);
        return this;
    }

    protected override void PaintContent(Bounds<Pixels> bounds, in Style style, Window window, App cx)
    {
        if (style.Text?.Color is not { } color)
        {
            return;
        }
        Transformation? t = _transformation;
        TransformationMatrix matrix = t is { } tt ? tt.ToMatrix(bounds.Center, window.ScaleFactor) : TransformationMatrix.Unit;
        Hsla tinted = color.Opacity(t?.Alpha ?? 1);
        if (_data is not null && _dataPath is not null)
        {
            window.PaintSvg(bounds, _dataPath, _data, matrix, tinted);
        }
        else if (_externalPath is not null)
        {
            if (window.UseAsset<ExternalSvgLoader, string, byte[]?>(_externalPath) is { } bytes)
            {
                window.PaintSvg(bounds, "__external_svg__" + _externalPath, bytes, matrix, tinted);
            }
        }
        else if (_path is not null)
        {
            window.PaintSvg(bounds, _path, null, matrix, tinted);
        }
    }
}

/// <summary>Reads SVG files from disk on the background executor.</summary>
public sealed class ExternalSvgLoader : IAsset<string, byte[]?>
{
    public static Task<byte[]?> Load(string source, App cx) =>
        cx.BackgroundExecutor.Run(() =>
        {
            try
            {
                return File.Exists(source) ? File.ReadAllBytes(source) : null;
            }
            catch (IOException)
            {
                return null;
            }
            catch (UnauthorizedAccessException)
            {
                return null;
            }
        });
}
