namespace Gpui.VisualTests;

/// <summary>
/// For each original render (<c>Original/</c>), the percentage of pixels in which the port's
/// software render differs from it by more than 32 in some channel, as last measured. Rounded up to
/// 0.01%. <see cref="OriginalParityTests"/> fails when a scene drifts further than 0.1% beyond its
/// entry; lower an entry when a change brings the port closer to the original. Glyphs are hinted like swash
/// (HarfBuzz.Net's <c>GlyphHinting.Smooth</c>), so text matches wherever the outlines do; comments name what remains.
/// </summary>
public static class OriginalBudgets
{
    public static IReadOnlyDictionary<string, double> Shares { get; } = new Dictionary<string, double>
    {
        ["content_masks@1x-light"] = 0.00,
        ["draw_order@1x-light"] = 0.00,
        ["gradients@1x-light"] = 0.01, // pixel centers exactly on a hard stop of the diagonal gradient (float ties)
        ["image_fit@1x-light"] = 0.00,
        ["kitchen_sink.editor@1x-light"] = 0.00,
        ["kitchen_sink.modal@1x-light"] = 0.00,
        ["layout@1x-light"] = 0.00,
        ["lists_scrolled@1x-light"] = 0.00,
        ["opacity_blend@1x-light"] = 0.00,
        ["path_geometry@1x-light"] = 0.00,
        ["paths@1x-light"] = 0.03, // edge antialiasing: wgpu's ray-weighted path coverage (fs_path_tile) vs exact area coverage, single pixels ≤ 60 levels
        ["patterns@1x-light"] = 0.00,
        ["quad_borders@1x-light"] = 0.00,
        ["quad_corners@1x-light"] = 0.00,
        ["shadows@1x-light"] = 0.00,
        ["sprites@1x-light"] = 0.00,
        ["states.active@1x-light"] = 0.00,
        ["states.focus_visible@1x-light"] = 0.00,
        ["states.hover@1x-light"] = 0.00,
        ["states.normal@1x-light"] = 0.00,
        ["subpixel_position@1x-light"] = 0.00,
        ["text_baselines@1x-light"] = 0.00,
        ["text_contrast@1x-light"] = 0.00,
        ["text_decorations@1x-light"] = 0.00,
        ["text_scripts@1x-light"] = 0.57, // 0.52: Rust wraps right-to-left paragraphs at visual positions (rows read last to first, a UAX #9 bug kept deliberately unported); 0.04: the Rust originals used the system's older Noto Sans Devanagari, not the bundled font
        ["text_shaping@1x-light"] = 0.07, // Rust multiplies swash's premultiplied color glyphs by alpha again (fs_poly_sprite), darkening their edges
        ["text_sizes@1x-light"] = 0.00,
        ["text_subpixel@1x-light"] = 0.00,
        ["text_wrap@1x-light"] = 0.00,
        ["underlines@1x-light"] = 0.00,
    };
}
