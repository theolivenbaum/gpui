#version 450
#extension GL_GOOGLE_include_directive : require
#include "common.glsl"

layout(set = 1, binding = 0) uniform sampler2D atlas;

layout(location = 0) flat in uint v_instance;
layout(location = 1) in vec2 v_tile_uv;
layout(location = 0) out vec4 out_color;

void main() {
    MonoSprite sprite = mono_sprites[v_instance];
    vec2 pixel = floor(gl_FragCoord.xy);
    float coverage;
    if (sprite.translation.z != 0.0) {
        ivec2 texel = ivec2(sprite.tile.xy) + ivec2(pixel) - ivec2(floor(sprite.bounds.xy));
        coverage = texelFetch(atlas, texel, 0).r;
    } else {
        coverage = texture(atlas, v_tile_uv).r * mask_coverage(sprite.clip, pixel);
    }
    out_color = premultiplied(sprite.color, coverage);
}
