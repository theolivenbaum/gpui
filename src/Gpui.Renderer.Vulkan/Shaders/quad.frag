#version 450
#extension GL_GOOGLE_include_directive : require
#include "common.glsl"

layout(location = 0) flat in uint v_instance;
layout(location = 0) out vec4 out_color;

float quarter_ellipse_sdf(vec2 point, vec2 radii) {
    vec2 circle = point / radii;
    return (length(circle) - 1.0) * (radii.x + radii.y) * -0.5;
}

float dash_alpha(float t, float period, float len, float dash_velocity) {
    float half_period = period / 2.0;
    float half_length = len / 2.0;
    float centered = fmod_t(t + half_period - half_length, period) - half_period;
    float signed_distance = abs(centered) - half_length;
    return saturate(AA - signed_distance / dash_velocity);
}

float corner_dash_velocity(float dv1, float dv2) {
    return dv1 == 0.0 ? dv2 : (dv2 == 0.0 ? dv1 : min(dv1, dv2));
}

float dashed_alpha(Quad quad, bool unrounded, vec2 point, vec2 size, vec2 center_to_point,
                   vec2 corner_center_to_point, float corner_radius, bool near_rounded_corner) {
    vec4 w = quad.border_widths; // top, right, bottom, left
    vec4 r = quad.corner_radii;  // tl, tr, br, bl
    const float dash_length_per_width = 2.0;
    const float dash_gap_per_width = 1.0;
    const float dash_period_per_width = dash_length_per_width + dash_gap_per_width;
    const float dv_numerator = 1.0 / dash_period_per_width;
    float t;
    float max_t;
    float dash_velocity;
    if (unrounded) {
        bool is_horizontal = corner_center_to_point.x < corner_center_to_point.y;
        float border_width = is_horizontal ? max(w.z, w.x) : max(w.y, w.w);
        dash_velocity = dv_numerator / border_width;
        t = (is_horizontal ? point.x : point.y) * dash_velocity;
        max_t = (is_horizontal ? size.x : size.y) * dash_velocity;
    } else {
        float r_tr = r.y, r_br = r.z, r_bl = r.w, r_tl = r.x;
        float dv_t = w.x <= 0.0 ? 0.0 : dv_numerator / w.x;
        float dv_r = w.y <= 0.0 ? 0.0 : dv_numerator / w.y;
        float dv_b = w.z <= 0.0 ? 0.0 : dv_numerator / w.z;
        float dv_l = w.w <= 0.0 ? 0.0 : dv_numerator / w.w;
        float s_t = (size.x - r_tl - r_tr) * dv_t;
        float s_r = (size.y - r_tr - r_br) * dv_r;
        float s_b = (size.x - r_br - r_bl) * dv_b;
        float s_l = (size.y - r_bl - r_tl) * dv_l;
        float cv_tr = corner_dash_velocity(dv_t, dv_r);
        float cv_br = corner_dash_velocity(dv_b, dv_r);
        float cv_bl = corner_dash_velocity(dv_b, dv_l);
        float cv_tl = corner_dash_velocity(dv_t, dv_l);
        float c_tr = r_tr * (PI / 2.0) * cv_tr;
        float c_br = r_br * (PI / 2.0) * cv_br;
        float c_bl = r_bl * (PI / 2.0) * cv_bl;
        float c_tl = r_tl * (PI / 2.0) * cv_tl;
        float upto_tr = s_t;
        float upto_r = upto_tr + c_tr;
        float upto_br = upto_r + s_r;
        float upto_b = upto_br + c_br;
        float upto_bl = upto_b + s_b;
        float upto_l = upto_bl + c_bl;
        float upto_tl = upto_l + s_l;
        max_t = upto_tl + c_tl;
        if (near_rounded_corner) {
            float corner_t = atan(corner_center_to_point.y, corner_center_to_point.x) * corner_radius;
            if (center_to_point.x >= 0.0) {
                if (center_to_point.y < 0.0) { dash_velocity = cv_tr; t = upto_r - corner_t * dash_velocity; }
                else { dash_velocity = cv_br; t = upto_br + corner_t * dash_velocity; }
            } else {
                if (center_to_point.y >= 0.0) { dash_velocity = cv_bl; t = upto_l - corner_t * dash_velocity; }
                else { dash_velocity = cv_tl; t = upto_tl + corner_t * dash_velocity; }
            }
        } else {
            bool is_horizontal = corner_center_to_point.x < corner_center_to_point.y;
            if (is_horizontal) {
                if (center_to_point.y < 0.0) { dash_velocity = dv_t; t = (point.x - r_tl) * dash_velocity; }
                else { dash_velocity = dv_b; t = upto_bl - (point.x - r_bl) * dash_velocity; }
            } else {
                if (center_to_point.x < 0.0) { dash_velocity = dv_l; t = upto_tl - (point.y - r_tl) * dash_velocity; }
                else { dash_velocity = dv_r; t = upto_r + (point.y - r_tr) * dash_velocity; }
            }
        }
    }
    const float dash_length = dash_length_per_width / dash_period_per_width;
    if (unrounded) {
        max_t -= dash_length;
    }
    if (max_t >= 1.0) {
        float dash_count = floor(max_t);
        return dash_alpha(t, max_t / dash_count, dash_length, dash_velocity);
    }
    if (unrounded) {
        float gap = max_t - dash_length;
        if (gap > 0.0) {
            return dash_alpha(t, dash_length + gap, dash_length, dash_velocity);
        }
    }
    return 1.0;
}

// Port-only: per-side border colors meet on the line from the outer corner to the inner corner (Chromium's split),
// antialiased across one pixel (Shaders.SideBorderColor).
vec4 side_border_color(Quad quad, vec2 center_to_point, vec2 half_size) {
    bool left = center_to_point.x < 0.0;
    bool top = center_to_point.y < 0.0;
    vec4 horizontal = top ? quad.border_color : quad.border_color_bottom;
    vec4 vertical = left ? quad.border_color_left : quad.border_color_right;
    float bx = left ? quad.border_widths.w : quad.border_widths.y;
    float by = top ? quad.border_widths.x : quad.border_widths.z;
    vec2 from_edges = half_size - abs(center_to_point);
    float len = sqrt(bx * bx + by * by);
    float t = len == 0.0 ? 0.5 : saturate(0.5 + (from_edges.x * by - from_edges.y * bx) / len);
    return mix_premultiplied(vertical, horizontal, t);
}

void main() {
    Quad quad = quads[v_instance];
    // Port-only: a quad inside a rotated element is shaded in its own space; the mask stays in window space.
    vec2 position = quad.extra.w == 1u ? rigid_inverse(quad.transform, gl_FragCoord.xy) : gl_FragCoord.xy;
    vec4 background = background_color(quad.color0, quad.color1, quad.bg_params, quad.flags.x, quad.flags.y, quad.bounds, position, quad.extra.yz);
    float mask = mask_coverage(quad.clip, floor(gl_FragCoord.xy));
    vec4 radii = quad.corner_radii;
    vec4 widths = quad.border_widths;
    bool unrounded = radii.x == 0.0 && radii.y == 0.0 && radii.z == 0.0 && radii.w == 0.0;

    vec2 size = quad.bounds.zw;
    vec2 half_size = size / 2.0;
    vec2 point = position - quad.bounds.xy;
    vec2 center_to_point = point - half_size;
    float corner_radius = pick_corner_radius(center_to_point, radii);
    vec2 border = vec2(center_to_point.x < 0.0 ? widths.w : widths.y,
                       center_to_point.y < 0.0 ? widths.x : widths.z);
    vec2 reduced_border = vec2(border.x == 0.0 ? -AA : border.x, border.y == 0.0 ? -AA : border.y);
    vec2 corner_to_point = abs(center_to_point) - half_size;
    vec2 corner_center_to_point = corner_to_point + vec2(corner_radius);
    bool near_rounded_corner = corner_center_to_point.x >= 0.0 && corner_center_to_point.y >= 0.0;
    vec2 straight_inner = corner_to_point + reduced_border;
    bool beyond_inner_straight = straight_inner.x > 0.0 || straight_inner.y > 0.0;
    bool within_inner_straight = straight_inner.x < -AA && straight_inner.y < -AA;
    // A rotated quad (port-only) antialiases its edges both ways (Shaders.Quad).
    if (within_inner_straight && !near_rounded_corner && quad.extra.w == 0u) {
        out_color = premultiplied(background, mask);
        return;
    }

    float outer_sdf = quad_sdf_impl(corner_center_to_point, corner_radius);
    float inner_sdf;
    if (corner_center_to_point.x <= 0.0 || corner_center_to_point.y <= 0.0) {
        inner_sdf = -max(straight_inner.x, straight_inner.y);
    } else if (beyond_inner_straight) {
        inner_sdf = -1.0;
    } else if (reduced_border.x == reduced_border.y) {
        inner_sdf = -(outer_sdf + reduced_border.x);
    } else {
        vec2 ellipse_radii = max(vec2(0.0), vec2(corner_radius) - reduced_border);
        inner_sdf = quarter_ellipse_sdf(corner_center_to_point, ellipse_radii);
    }

    float border_sdf = max(inner_sdf, outer_sdf);
    vec4 color = background;
    if (border_sdf < AA) {
        vec4 border_color = quad.extra.x == 1u ? side_border_color(quad, center_to_point, half_size) : quad.border_color;
        if (quad.flags.z == 1u) {
            border_color.a *= dashed_alpha(quad, unrounded, point, size, center_to_point, corner_center_to_point, corner_radius, near_rounded_corner);
        }
        border_color.a *= saturate(AA - inner_sdf);
        color = over(background, border_color);
    }
    out_color = premultiplied(color, saturate(AA - outer_sdf) * mask);
}
