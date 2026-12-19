#version 450
#extension GL_GOOGLE_include_directive : require
#include "common.glsl"

layout(location = 0) flat in uint v_instance;
layout(location = 0) out vec4 out_color;

void main() {
    Underline underline = underlines[v_instance];
    vec2 p = gl_FragCoord.xy;
    float thickness = underline.params.x;
    float alpha = 1.0;
    if (underline.params.y != 0.0) {
        // Distance to a sine wave centered in the bounds.
        float half_height = underline.bounds.w / 2.0;
        float px = p.x - underline.bounds.x;
        float py = p.y - underline.bounds.y - half_height;
        float frequency = PI * 3.0 * thickness / 8.0;
        float amplitude = 1.0 / (2.0 * thickness);
        float sine = sin(px * frequency * (1.0 / thickness)) * amplitude * thickness;
        float distance = abs(py - sine) - thickness / 2.0;
        alpha = saturate(0.5 - distance);
    }
    alpha *= mask_coverage(underline.clip, floor(p));
    out_color = premultiplied(underline.color, alpha);
}
