#version 450
#extension GL_GOOGLE_include_directive : require
#include "common.glsl"

layout(location = 0) flat in uint v_instance;
layout(location = 0) out vec4 out_color;

void main() {
    Underline underline = underlines[v_instance];
    bool transformed = underline.params.w != 0.0;
    vec2 p = transformed ? rigid_inverse(underline.transform, gl_FragCoord.xy) : gl_FragCoord.xy;
    float thickness = underline.params.x;
    float alpha = 1.0;
    if (underline.params.y != 0.0) {
        // The original's `fs_underline`: distance to a sine wave across the bounds' middle.
        const float WAVE_FREQUENCY = 2.0;
        const float WAVE_HEIGHT_RATIO = 0.8;
        float wave_thickness = underline.params.z;
        float height = underline.bounds.w;
        vec2 st = (p - underline.bounds.xy) / height - vec2(0.0, 0.5);
        float frequency = PI * WAVE_FREQUENCY * wave_thickness / height;
        float amplitude = wave_thickness * WAVE_HEIGHT_RATIO / height;
        float sine = sin(st.x * frequency) * amplitude;
        float d_sine = cos(st.x * frequency) * amplitude * frequency;
        float distance = (st.y - sine) / sqrt(1.0 + d_sine * d_sine) * height;
        float half_thickness = thickness * 0.5;
        alpha = saturate(0.5 - max(-(distance + half_thickness), distance - half_thickness));
    }
    if (transformed) {
        alpha *= saturate(0.5 - quad_sdf(p, underline.bounds, vec4(0.0)));
    }
    alpha *= mask_coverage(underline.clip, floor(gl_FragCoord.xy));
    out_color = premultiplied(underline.color, alpha);
}
