#version 450
#extension GL_GOOGLE_include_directive : require
#include "filter_common.glsl"
#include "filter_pixel.glsl"

layout(location = 0) out vec4 out_color;

// Filters.ShadowPixel of the source's alpha at the destination pixel minus the offset (src_delta), transparent
// outside src_bounds.
void main() {
    ivec2 p = ivec2(gl_FragCoord.xy) + pc.src_delta;
    uint alpha = 0u;
    if (p.x >= pc.src_bounds.x && p.y >= pc.src_bounds.y && p.x < pc.src_bounds.z && p.y < pc.src_bounds.w) {
        alpha = fetch(p).a;
    }
    float k = float(alpha) / 255.0 * pc.color.a;
    uint a = uint((k * 255.0) + 0.5);
    uvec3 c = uvec3(uint((pc.color.r * k * 255.0) + 0.5), uint((pc.color.g * k * 255.0) + 0.5), uint((pc.color.b * k * 255.0) + 0.5));
    out_color = to_output(uvec4(min(c, uvec3(a)), a));
}
