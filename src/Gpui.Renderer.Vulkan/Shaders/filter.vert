#version 450
#extension GL_GOOGLE_include_directive : require
#include "filter_common.glsl"

void main() {
    vec2 unit = vec2(float(gl_VertexIndex & 1), float((gl_VertexIndex >> 1) & 1));
    vec2 position = pc.dst_rect.xy + unit * pc.dst_rect.zw;
    gl_Position = vec4(position / pc.dst_size * 2.0 - 1.0, 0.0, 1.0);
}
