#version 450
#extension GL_GOOGLE_include_directive : require
#include "common.glsl"

layout(set = 1, binding = 0) uniform sampler2D atlas;

layout(location = 0) flat out uint v_instance;
layout(location = 1) out vec2 v_tile_uv;

void main() {
    MonoSprite sprite = mono_sprites[gl_InstanceIndex];
    v_instance = gl_InstanceIndex;
    if (sprite.translation.z != 0.0) {
        // Untransformed: texels map 1:1 to pixels from the floored origin, as the software renderer.
        vec2 origin = floor(sprite.bounds.xy);
        vec4 rect = pixel_rect(sprite.bounds, sprite.clip);
        rect.xy = max(rect.xy, origin);
        rect.zw = min(rect.zw, origin + sprite.tile.zw);
        rect.zw = max(rect.zw, rect.xy);
        gl_Position = rect_vertex(rect);
        v_tile_uv = vec2(0.0);
    } else {
        vec2 unit = unit_vertex();
        vec2 p = sprite.bounds.xy + unit * sprite.bounds.zw;
        vec2 transformed = vec2(
            sprite.transform.x * p.x + sprite.transform.y * p.y + sprite.translation.x,
            sprite.transform.z * p.x + sprite.transform.w * p.y + sprite.translation.y);
        gl_Position = to_device(transformed);
        v_tile_uv = (sprite.tile.xy + unit * sprite.tile.zw) / vec2(textureSize(atlas, 0));
    }
}
