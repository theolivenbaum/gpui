#version 450
#extension GL_GOOGLE_include_directive : require
#include "common.glsl"

layout(location = 0) flat out uint v_instance;

void main() {
    Shadow shadow = shadows[gl_InstanceIndex];
    gl_Position = rect_vertex(pixel_rect(shadow.params.z != 0.0 ? rigid_bounds(shadow.transform, shadow.bounds) : shadow.bounds, shadow.clip));
    v_instance = gl_InstanceIndex;
}
