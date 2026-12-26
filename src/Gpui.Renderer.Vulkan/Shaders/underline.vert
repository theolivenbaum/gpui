#version 450
#extension GL_GOOGLE_include_directive : require
#include "common.glsl"

layout(location = 0) flat out uint v_instance;

void main() {
    Underline underline = underlines[gl_InstanceIndex];
    gl_Position = rect_vertex(pixel_rect(underline.params.w != 0.0 ? rigid_bounds(underline.transform, underline.bounds) : underline.bounds, underline.clip));
    v_instance = gl_InstanceIndex;
}
