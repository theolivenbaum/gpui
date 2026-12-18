namespace Gpui;

public static partial class Elements
{
    /// <summary>An image element showing <paramref name="source"/>: an asset path, file, URI, <see cref="RenderImage"/> or <see cref="Image"/>.</summary>
    public static Img Img(ImageSource source) => new(source);

    /// <summary>An SVG icon element; set <c>.Path(...)</c> and <c>.TextColor(...)</c>.</summary>
    public static SvgElement Svg() => new();
}
