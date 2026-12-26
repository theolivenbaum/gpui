#version 450
#extension GL_GOOGLE_include_directive : require
#include "common.glsl"

layout(location = 0) flat out uint v_instance;

void main() {
    PolySprite sprite = poly_sprites[gl_InstanceIndex];
    gl_Position = rect_vertex(pixel_rect(sprite.params.w != 0.0 ? rigid_bounds(sprite.transform, sprite.bounds) : sprite.bounds, sprite.clip));
    v_instance = gl_InstanceIndex;
}
