#version 450
#extension GL_GOOGLE_include_directive : require
#include "common.glsl"

layout(location = 0) flat out uint v_instance;

void main() {
    Path path = paths[gl_InstanceIndex];
    gl_Position = rect_vertex(pixel_rect(path.bounds, path.clip));
    v_instance = gl_InstanceIndex;
}
