#version 450
#extension GL_GOOGLE_include_directive : require
#include "filter_common.glsl"
#include "filter_pixel.glsl"

layout(location = 0) out vec4 out_color;

float m(uint base, uint i) {
    return filter_params[base + i];
}

// Filters.ColorMatrixPixel: params = (first matrix, matrix count).
void main() {
    uvec4 t = fetch(ivec2(gl_FragCoord.xy) + pc.src_delta);
    float a = float(t.a) / 255.0;
    float r = 0.0, g = 0.0, b = 0.0;
    if (a > 0.0) {
        r = float(t.r) / 255.0 / a;
        g = float(t.g) / 255.0 / a;
        b = float(t.b) / 255.0 / a;
    }
    for (uint k = 0u; k < pc.params.y; k++) {
        uint x = pc.params.x + k * 20u;
        float nr = (m(x, 0u) * r) + (m(x, 1u) * g) + (m(x, 2u) * b) + (m(x, 3u) * a) + m(x, 4u);
        float ng = (m(x, 5u) * r) + (m(x, 6u) * g) + (m(x, 7u) * b) + (m(x, 8u) * a) + m(x, 9u);
        float nb = (m(x, 10u) * r) + (m(x, 11u) * g) + (m(x, 12u) * b) + (m(x, 13u) * a) + m(x, 14u);
        float na = (m(x, 15u) * r) + (m(x, 16u) * g) + (m(x, 17u) * b) + (m(x, 18u) * a) + m(x, 19u);
        r = clamp(nr, 0.0, 1.0);
        g = clamp(ng, 0.0, 1.0);
        b = clamp(nb, 0.0, 1.0);
        a = clamp(na, 0.0, 1.0);
    }
    uint ai = uint((a * 255.0) + 0.5);
    uvec3 c = uvec3(uint((r * a * 255.0) + 0.5), uint((g * a * 255.0) + 0.5), uint((b * a * 255.0) + 0.5));
    out_color = to_output(uvec4(min(c, uvec3(ai)), ai));
}
