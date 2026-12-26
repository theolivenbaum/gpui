#version 450
#extension GL_GOOGLE_include_directive : require
#include "filter_common.glsl"

layout(location = 0) out vec4 out_color;

void main() {
    out_color = texelFetch(source, ivec2(gl_FragCoord.xy) + pc.src_delta, 0);
}
