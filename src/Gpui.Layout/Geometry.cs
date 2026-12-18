namespace Gpui.Layout;

/// <summary>A width and a height. Port of <c>taffy::geometry::Size</c>.</summary>
public readonly record struct Size<T>(T Width, T Height);

/// <summary>A value for each edge of a box. Port of <c>taffy::geometry::Rect</c>.</summary>
public readonly record struct Rect<T>(T Left, T Right, T Top, T Bottom);

/// <summary>An x and a y. Port of <c>taffy::geometry::Point</c>.</summary>
public readonly record struct Point<T>(T X, T Y);

/// <summary>A start and an end value along one axis. Port of <c>taffy::geometry::Line</c>.</summary>
public readonly record struct Line<T>(T Start, T End);

/// <summary>Constants for the common instantiations of the geometry types.</summary>
public static class LayoutSize
{
    /// <summary>A size with both dimensions zero.</summary>
    public static Size<float> Zero => default;

    /// <summary>A size with neither dimension known.</summary>
    public static Size<float?> None => default;

    /// <summary>Max-content available space in both axes.</summary>
    public static Size<AvailableSpace> MaxContent => new(AvailableSpace.MaxContent, AvailableSpace.MaxContent);

    /// <summary>Min-content available space in both axes.</summary>
    public static Size<AvailableSpace> MinContent => new(AvailableSpace.MinContent, AvailableSpace.MinContent);

    /// <summary>Definite available space in both axes.</summary>
    public static Size<AvailableSpace> Definite(float width, float height) =>
        new(AvailableSpace.Definite(width), AvailableSpace.Definite(height));
}
