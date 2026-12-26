#version 450
#extension GL_GOOGLE_include_directive : require
#include "filter_common.glsl"
#include "filter_pixel.glsl"

layout(set = 2, binding = 0) uniform sampler2D below;

layout(location = 0) out vec4 out_color;

// Blend.Over in integers: the source over the second image, at the same texel.
void main() {
    ivec2 p = ivec2(gl_FragCoord.xy) + pc.src_delta;
    uvec4 s = fetch(p);
    uvec4 d = uvec4(round(texelFetch(below, p, 0) * 255.0));
    if (s.a == 255u) {
        out_color = to_output(s);
        return;
    }
    if (s.a == 0u) {
        out_color = to_output(d);
        return;
    }
    uvec4 v = d * (255u - s.a) + 128u;
    v = (v + (v >> 8)) >> 8;
    out_color = to_output(s + v);
}
