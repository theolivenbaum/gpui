#version 450
#extension GL_GOOGLE_include_directive : require
#include "common.glsl"

layout(set = 1, binding = 0) uniform sampler2D atlas;

layout(location = 0) flat in uint v_instance;
layout(location = 0) out vec4 out_color;

void main() {
    PolySprite sprite = poly_sprites[v_instance];
    bool transformed = sprite.params.w != 0.0;
    vec2 p = transformed ? rigid_inverse(sprite.transform, gl_FragCoord.xy) : gl_FragCoord.xy;
    vec2 pixel = floor(gl_FragCoord.xy);
    // Bilinear sampling at the pixel center, clamped to the tile's outermost texel centers (the
    // original's linear sampler in `fs_poly_sprite`), with the software renderer's math.
    ivec2 tile_size = ivec2(sprite.tile.zw);
    vec2 f = clamp((p - sprite.bounds.xy) * sprite.tile.zw / sprite.bounds.zw - 0.5, vec2(0.0), vec2(tile_size - 1));
    ivec2 t0 = ivec2(f);
    ivec2 t1 = min(t0 + 1, tile_size - 1);
    vec2 w = f - vec2(t0);
    ivec2 origin = ivec2(sprite.tile.xy);
    // Premultiplied texels.
    vec4 c00 = round(texelFetch(atlas, origin + t0, 0) * 255.0);
    vec4 c10 = round(texelFetch(atlas, origin + ivec2(t1.x, t0.y), 0) * 255.0);
    vec4 c01 = round(texelFetch(atlas, origin + ivec2(t0.x, t1.y), 0) * 255.0);
    vec4 c11 = round(texelFetch(atlas, origin + t1, 0) * 255.0);
    vec4 top = c00 + (c10 - c00) * w.x;
    vec4 bottom = c01 + (c11 - c01) * w.x;
    uvec4 src = uvec4(clamp(round(top + (bottom - top) * w.y), 0.0, 255.0));
    float factor = sprite.params.x * mask_coverage(sprite.clip, pixel);
    if (sprite.params.z != 0.0 || transformed) {
        factor *= saturate(0.5 - quad_sdf(p, sprite.bounds, sprite.radii));
    }
    if (sprite.params.y != 0.0) {
        uint l = (src.r * 54u + src.g * 183u + src.b * 19u) >> 8;
        src = uvec4(l, l, l, src.a);
    }
    if (factor < 1.0) {
        uint f = uint(saturate(factor) * 256.0);
        src = (src * f) >> 8;
    }
    out_color = vec4(src) / 255.0;
}
