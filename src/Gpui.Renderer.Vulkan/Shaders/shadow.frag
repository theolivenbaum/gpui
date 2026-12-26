#version 450
#extension GL_GOOGLE_include_directive : require
#include "common.glsl"

layout(location = 0) flat in uint v_instance;
layout(location = 0) out vec4 out_color;

// Raph Levien's blurred rounded rectangle approximation, as GPUI's shaders.
float erf7(float x_in) {
    float x = clamp(x_in, -10.0, 10.0) * (2.0 / sqrt(PI));
    float xx = x * x;
    float y = x + (0.24295 + (0.03395 + 0.0104 * xx) * xx) * (x * xx);
    return y / sqrt(1.0 + y * y);
}

float pick_corner(vec2 center_to_point, vec4 v) {
    if (center_to_point.x < 0.0) {
        return center_to_point.y < 0.0 ? v.x : v.w;
    }
    return center_to_point.y < 0.0 ? v.y : v.z;
}

void main() {
    Shadow shadow = shadows[v_instance];
    vec2 p = shadow.params.z != 0.0 ? rigid_inverse(shadow.transform, gl_FragCoord.xy) : gl_FragCoord.xy;
    float blur = shadow.params.x;
    vec2 shape_size = shadow.shape_bounds.zw;
    vec2 center = shadow.shape_bounds.xy + shape_size / 2.0;
    float alpha;
    if (blur == 0.0) {
        alpha = saturate(0.5 - quad_sdf(p, shadow.shape_bounds, shadow.shape_radii));
    } else {
        // prepare_blurred_rounded_rect
        float s = max(blur * sqrt(2.0), 1e-6);
        float s_inv = 1.0 / s;
        float min_edge = min(shape_size.x, shape_size.y);
        float r_max = 0.5 * min_edge;
        vec4 radii = shadow.shape_radii;
        vec4 r0 = min(sqrt(radii * radii + vec4(1.15 * 1.15 * s * s)), vec4(r_max));
        vec4 r1v = min(sqrt(radii * radii + vec4(4.0 * s * s)), vec4(r_max));
        vec2 half_extent = 0.5 * s_inv * shape_size;
        float delta = 1.25 * s * (exp(-half_extent.x * half_extent.x) - exp(-half_extent.y * half_extent.y));
        vec2 adjusted = vec2(shape_size.x + min(delta, 0.0), shape_size.y - max(delta, 0.0));
        vec4 peak = s_inv * 0.5 * (vec4(max(adjusted.x, adjusted.y)) - 0.5 * radii);
        vec4 exponent_v = 2.0 * r1v / r0;
        vec4 scale_v = 0.5 * vec4(erf7(peak.x), erf7(peak.y), erf7(peak.z), erf7(peak.w));
        vec2 half_shape = 0.5 * adjusted;

        // blurred_rounded_rect
        vec2 center_to_point = p - center;
        float r1 = pick_corner(center_to_point, r1v);
        float exponent = pick_corner(center_to_point, exponent_v);
        float scale = pick_corner(center_to_point, scale_v);
        vec2 p0 = abs(center_to_point) - (half_shape - vec2(r1));
        vec2 p1 = max(p0, vec2(0.0));
        float d_pos = p1.x > 0.0 && p1.y > 0.0
            ? pow(pow(p1.x, exponent) + pow(p1.y, exponent), 1.0 / exponent)
            : p1.x + p1.y;
        float d_neg = min(max(p0.x, p0.y), 0.0);
        float d = d_pos + d_neg - r1;
        alpha = scale * (erf7(s_inv * (min_edge + d)) - erf7(s_inv * d));
    }
    if (shadow.params.y != 0.0) {
        alpha = (1.0 - alpha) * saturate(0.5 - quad_sdf(p, shadow.bounds, shadow.radii));
    } else if (shadow.params.w != 0.0) {
        alpha *= 1.0 - saturate(0.5 - quad_sdf(p, shadow.excluded, shadow.radii));
    }
    alpha *= mask_coverage(shadow.clip, floor(gl_FragCoord.xy));
    out_color = premultiplied(shadow.color, alpha);
}
