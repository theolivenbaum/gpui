#version 450
#extension GL_GOOGLE_include_directive : require
#include "common.glsl"

layout(set = 1, binding = 0) uniform sampler2D atlas;

layout(location = 0) flat in uint v_instance;
layout(location = 0) out vec4 out_color;

// SpriteTiling.Cover.
float tiling_cover(float p, float origin, float tile, float step, bool repeat, out float local) {
    local = p - origin;
    if (repeat) {
        local -= floor(local / step) * step;
        if (step == tile) {
            return 1.0;
        }
    }
    float coverage = clamp(min(local + 0.5, tile) - max(local - 0.5, 0.0), 0.0, 1.0);
    if (repeat) {
        coverage += clamp(min(local + 0.5, tile - step) - (local - 0.5), 0.0, 1.0);
        coverage += clamp((local + 0.5) - max(local - 0.5, step), 0.0, 1.0);
        if (local >= tile) {
            local = local - tile < step - local ? tile - 1e-3 : 0.0;
        }
    } else {
        local = clamp(local, 0.0, tile - 1e-3);
    }
    return min(coverage, 1.0);
}

void main() {
    PolySprite sprite = poly_sprites[v_instance];
    bool transformed = sprite.params.w != 0.0;
    vec2 p = transformed ? rigid_inverse(sprite.transform, gl_FragCoord.xy) : gl_FragCoord.xy;
    vec2 pixel = floor(gl_FragCoord.xy);
    // Bilinear sampling at the pixel center, clamped to the tile's outermost texel centers (the
    // original's linear sampler in `fs_poly_sprite`), with the software renderer's math.
    ivec2 tile_size = ivec2(sprite.tile.zw);
    vec2 f;
    vec2 g = vec2(0.0);
    float cover = 1.0;
    bool tiled = sprite.tiling.z > 0.0 && sprite.tiling.w > 0.0;
    if (tiled) {
        // Port-only CSS background tiling (SpriteTiling.Cover): how much copies cover the pixel, and where to sample.
        vec2 local;
        cover = tiling_cover(p.x, sprite.tiling.x, sprite.tiling.z, sprite.tiling_step.x, sprite.tiling_step.z != 0.0, local.x)
            * tiling_cover(p.y, sprite.tiling.y, sprite.tiling.w, sprite.tiling_step.y, sprite.tiling_step.w != 0.0, local.y);
        if (cover <= 0.0) {
            discard;
        }
        g = local * (sprite.tile.zw / sprite.tiling.zw) - 0.5;
        f = clamp(g, vec2(0.0), vec2(tile_size - 1));
    } else {
        f = clamp((p - sprite.bounds.xy) * sprite.tile.zw / sprite.bounds.zw - 0.5, vec2(0.0), vec2(tile_size - 1));
    }
    ivec2 t0 = ivec2(f);
    ivec2 t1 = min(t0 + 1, tile_size - 1);
    vec2 w = f - vec2(t0);
    if (tiled) {
        // Along a repeated axis without gaps the filter wraps into the neighbouring copy (TileTexels).
        bvec2 wrap = bvec2(sprite.tiling_step.z != 0.0 && sprite.tiling_step.x == sprite.tiling.z,
                           sprite.tiling_step.w != 0.0 && sprite.tiling_step.y == sprite.tiling.w);
        for (int axis = 0; axis < 2; axis++) {
            if (wrap[axis]) {
                float fl = floor(g[axis]);
                int a = int(fl);
                w[axis] = g[axis] - fl;
                a = a < 0 ? a + tile_size[axis] : (a >= tile_size[axis] ? a - tile_size[axis] : a);
                t0[axis] = a;
                t1[axis] = a + 1 >= tile_size[axis] ? 0 : a + 1;
            }
        }
    }
    ivec2 origin = ivec2(sprite.tile.xy);
    // Premultiplied texels.
    vec4 c00 = round(texelFetch(atlas, origin + t0, 0) * 255.0);
    vec4 c10 = round(texelFetch(atlas, origin + ivec2(t1.x, t0.y), 0) * 255.0);
    vec4 c01 = round(texelFetch(atlas, origin + ivec2(t0.x, t1.y), 0) * 255.0);
    vec4 c11 = round(texelFetch(atlas, origin + t1, 0) * 255.0);
    vec4 top = c00 + (c10 - c00) * w.x;
    vec4 bottom = c01 + (c11 - c01) * w.x;
    uvec4 src = uvec4(clamp(round(top + (bottom - top) * w.y), 0.0, 255.0));
    float factor = sprite.params.x * mask_coverage(sprite.clip, pixel) * cover;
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
