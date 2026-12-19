namespace Gpui.VisualTests;

/// <summary>
/// For each original render (<c>Original/</c>), the percentage of pixels in which the port's
/// software render differs from it by more than 32 in some channel, as last measured. Rounded up to
/// 0.01%. <see cref="OriginalParityTests"/> fails when a scene drifts further than 0.1% beyond its
/// entry; lower an entry when a change brings the port closer to the original. Most of what remains is
/// glyph rasterization (swash and wgpu vs HarfBuzz.Net and the software renderer); comments name the rest.
/// </summary>
public static class OriginalBudgets
{
    public static IReadOnlyDictionary<string, double> Shares { get; } = new Dictionary<string, double>
    {
        ["content_masks@1x-light"] = 0.25,
        ["draw_order@1x-light"] = 0.49, // glyph and image edge antialiasing
        ["gradients@1x-light"] = 0.11,
        ["image_fit@1x-light"] = 0.08,
        ["kitchen_sink.editor@1x-light"] = 0.45,
        ["kitchen_sink.modal@1x-light"] = 0.14,
        ["layout@1x-light"] = 0.26,
        ["lists_scrolled@1x-light"] = 0.49, // glyph rasterization
        ["opacity_blend@1x-light"] = 0.26,
        ["path_geometry@1x-light"] = 0.24,
        ["paths@1x-light"] = 0.54, // path antialiasing (wgpu MSAA vs coverage accumulation)
        ["patterns@1x-light"] = 0.14,
        ["quad_borders@1x-light"] = 0.14,
        ["quad_corners@1x-light"] = 0.64, // MiterClip joins and radius clamping
        ["shadows@1x-light"] = 0.09,
        ["sprites@1x-light"] = 1.11, // SVG <text> isn't rendered; icon rasterization
        ["states.active@1x-light"] = 0.58,
        ["states.focus_visible@1x-light"] = 0.16,
        ["states.hover@1x-light"] = 0.58,
        ["states.normal@1x-light"] = 0.16,
        ["subpixel_position@1x-light"] = 0.21,
        ["text_baselines@1x-light"] = 0.83,
        ["text_contrast@1x-light"] = 1.05, // glyph rasterization
        ["text_decorations@1x-light"] = 0.85,
        ["text_scripts@1x-light"] = 1.88, // Rust wraps right-to-left paragraphs at visual positions; glyph rasterization
        ["text_shaping@1x-light"] = 1.52, // glyph rasterization (swash vs HarfBuzz.Net)
        ["text_sizes@1x-light"] = 0.88,
        ["text_subpixel@1x-light"] = 0.33,
        ["text_wrap@1x-light"] = 0.71,
        ["underlines@1x-light"] = 0.15,
    };
}
