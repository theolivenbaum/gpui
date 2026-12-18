#version 450
#extension GL_GOOGLE_include_directive : require
#include "common.glsl"

layout(location = 0) flat out uint v_instance;

void main() {
    Quad quad = quads[gl_InstanceIndex];
    gl_Position = rect_vertex(pixel_rect(quad.bounds, quad.clip));
    v_instance = gl_InstanceIndex;
}
