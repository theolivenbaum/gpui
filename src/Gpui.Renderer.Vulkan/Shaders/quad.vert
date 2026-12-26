#version 450
#extension GL_GOOGLE_include_directive : require
#include "common.glsl"

layout(location = 0) flat out uint v_instance;

void main() {
    Quad quad = quads[gl_InstanceIndex];
    gl_Position = rect_vertex(pixel_rect(quad.extra.w == 1u ? rigid_bounds(quad.transform, quad.bounds) : quad.bounds, quad.clip));
    // An opaque rectangle's fully covered pixels already have this depth (opaque_quad.vert): they fail GREATER here,
    // so this pass shades only its partially covered edge pixels.
    gl_Position.z = quad_depth(gl_InstanceIndex);
    v_instance = gl_InstanceIndex;
}
