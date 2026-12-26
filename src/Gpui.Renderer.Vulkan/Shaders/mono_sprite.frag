#version 450
#extension GL_GOOGLE_include_directive : require
#include "common.glsl"

layout(set = 1, binding = 0) uniform sampler2D atlas;

layout(location = 0) flat in uint v_instance;
layout(location = 1) in vec2 v_tile_uv;
layout(location = 0) out vec4 out_color;

// GPUI's contrast and gamma correction of glyph coverage (`apply_contrast_and_gamma_correction`,
// gamma 1.8, grayscale enhanced contrast 1), on whole coverage levels like the software renderer's table.
float corrected_coverage(float texel_coverage, vec3 color) {
    const float NORM13 = 65536.0 / (255.0 * 255.0) * 4.0;
    const float NORM24 = 256.0 / 255.0 * 4.0;
    const vec4 ratios = vec4(0.1469 / 4.0 * NORM13, -0.8911 / 4.0 * NORM24, 1.4644 / 4.0 * NORM13, -0.3234 / 4.0 * NORM24);
    float brightness = dot(color, vec3(0.30, 0.59, 0.11));
    float k = saturate(4.0 * (0.75 - brightness));
    float a = round(texel_coverage * 255.0) / 255.0;
    float contrasted = a * (k + 1.0) / (a * k + 1.0);
    float correction = (ratios.x * brightness + ratios.y) * contrasted + (ratios.z * brightness + ratios.w);
    float corrected = contrasted + contrasted * (1.0 - contrasted) * correction;
    return round(clamp(corrected, 0.0, 1.0) * 255.0) / 255.0;
}

void main() {
    MonoSprite sprite = mono_sprites[v_instance];
    vec2 pixel = floor(gl_FragCoord.xy);
    float coverage;
    if (sprite.translation.z != 0.0) {
        ivec2 texel = ivec2(sprite.tile.xy) + ivec2(pixel) - ivec2(floor(sprite.bounds.xy));
        coverage = corrected_coverage(texelFetch(atlas, texel, 0).r, sprite.color.rgb);
    } else {
        coverage = corrected_coverage(texture(atlas, v_tile_uv).r, sprite.color.rgb) * mask_coverage(sprite.clip, pixel);
    }
    if (sprite.translation.w != 0.0) {
        // Port-only sprite fill (GpuConvert.AppendSpriteFill): the glyph shows a background spanning its text element.
        uint r = uint(sprite.translation.w) - 1u;
        vec4 f = gradient_stops[r + 4u];
        vec4 fill = background_color(gradient_stops[r + 1u], gradient_stops[r + 2u], gradient_stops[r + 3u], uint(f.x), uint(f.y),
            gradient_stops[r], gl_FragCoord.xy, uvec2(uint(f.z), uint(f.w)));
        out_color = premultiplied(fill, coverage);
        return;
    }
    out_color = premultiplied(sprite.color, coverage);
}
