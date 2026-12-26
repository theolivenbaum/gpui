#version 450
#extension GL_GOOGLE_include_directive : require
#include "common.glsl"

layout(set = 1, binding = 0) uniform sampler2D atlas;

layout(location = 0) flat in uint v_instance;
layout(location = 1) in vec2 v_tile_uv;
// Dual-source blending (GPUI's fs_subpixel_sprite): color × SRC1 + dst × (1 − SRC1), per channel.
layout(location = 0, index = 0) out vec4 out_color;
layout(location = 0, index = 1) out vec4 out_blend;

// GPUI's per-channel contrast and gamma correction of subpixel coverage (`apply_contrast_and_gamma_correction3`,
// gamma 1.8, subpixel enhanced contrast 0.5), on whole coverage levels like the software renderer's table.
vec3 corrected_coverage(vec3 texel_coverage, vec3 color) {
    const float NORM13 = 65536.0 / (255.0 * 255.0) * 4.0;
    const float NORM24 = 256.0 / 255.0 * 4.0;
    const vec4 ratios = vec4(0.1469 / 4.0 * NORM13, -0.8911 / 4.0 * NORM24, 1.4644 / 4.0 * NORM13, -0.3234 / 4.0 * NORM24);
    float brightness = dot(color, vec3(0.30, 0.59, 0.11));
    float k = 0.5 * saturate(4.0 * (0.75 - brightness));
    vec3 a = round(texel_coverage * 255.0) / 255.0;
    vec3 contrasted = a * (k + 1.0) / (a * k + 1.0);
    vec3 correction = (ratios.x * color + ratios.y) * contrasted + (ratios.z * color + ratios.w);
    vec3 corrected = contrasted + contrasted * (1.0 - contrasted) * correction;
    return round(clamp(corrected, 0.0, 1.0) * 255.0) / 255.0;
}

void main() {
    MonoSprite sprite = mono_sprites[v_instance];
    vec2 pixel = floor(gl_FragCoord.xy);
    // The atlas is BGRA, so .rgb is the red, green and blue coverage.
    vec3 texel;
    if (sprite.translation.z != 0.0) {
        texel = texelFetch(atlas, ivec2(sprite.tile.xy) + ivec2(pixel) - ivec2(floor(sprite.bounds.xy)), 0).rgb;
    } else {
        texel = texture(atlas, v_tile_uv).rgb;
    }
    if (globals.subpixel_bgr != 0.0) {
        texel = texel.bgr;
    }
    vec3 color = clamp(sprite.color.rgb, 0.0, 1.0);
    vec3 coverage = corrected_coverage(texel, color) * saturate(sprite.color.a);
    if (sprite.translation.z == 0.0) {
        coverage *= mask_coverage(sprite.clip, pixel);
    }
    out_color = vec4(color, 1.0);
    out_blend = vec4(coverage, 1.0);
}
