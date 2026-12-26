#version 450
#extension GL_GOOGLE_include_directive : require
#include "filter_common.glsl"
#include "filter_pixel.glsl"

layout(set = 2, binding = 0) uniform sampler2D mask;

layout(location = 0) out vec4 out_color;

// Port-only CSS mask-image (Filters.MaskRow): the source times the mask's alpha, rounded to nearest.
void main() {
    ivec2 p = ivec2(gl_FragCoord.xy) + pc.src_delta;
    uvec4 s = fetch(p);
    uint m = uint(round(texelFetch(mask, p, 0).a * 255.0));
    out_color = to_output((s * m + 127u) / 255u);
}
