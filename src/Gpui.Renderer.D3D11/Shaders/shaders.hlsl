// GPUI's Direct3D 11 shaders for the C# port.
//
// The layout follows the original's shaders.hlsl
// (.references/gpui/crates/gpui_renderer_d3d11/src/shaders.hlsl): the same constant buffers (GlobalParams at b0,
// BatchParams at b1), the sprite texture and sampler at t0/s0, each pipeline's instances in a StructuredBuffer at t1,
// the same entry point names (quad_vertex/quad_fragment, ...) and shader model 4.1. The port's scenes carry
// port-only data the original's don't (CSS gradient stop tables, rigid transforms, background-clip: text fills,
// flattened paths shaded from binned edges, CSS filters), so the per-pixel math is that of the port's Vulkan shaders
// (src/Gpui.Renderer.Vulkan/Shaders), which in turn port the original's WGSL by way of the C# software renderer,
// the reference output. Instance structs are float4/uint4 only, so structured buffer strides equal the C# structs in
// src/Gpui.Renderer.Vulkan/GpuStructs.cs (D3D11LayoutTests checks every offset).
//
// Compiled at run time with D3DCompile (d3dcompiler_47.dll, part of Windows); see D3D11Shaders.cs.

cbuffer GlobalParams : register(b0) {
    float4 gamma_ratios;               // glyph contrast and gamma correction (FontRenderingParams)
    float2 global_viewport_size;
    float grayscale_enhanced_contrast;
    float subpixel_enhanced_contrast;
    uint is_bgr;                       // nonzero when the panel is BGR
    float depth_scale;                 // quad i is at depth (i + 1) * depth_scale
    uint quad_count;                   // the original's global_pad.x
    uint global_pad;
};

cbuffer BatchParams : register(b1) {
    uint batch_start_index;            // added to SV_InstanceID (D3D11 doesn't include StartInstanceLocation in it)
    float batch_depth;                 // the depth of a non-quad batch (quads use quad_depth instead)
    uint2 batch_pad;
};

Texture2D<float4> t_sprite : register(t0);
SamplerState s_sprite : register(s0);

static const float AA = 0.5;
static const float PI = 3.1415926535897932;

struct Quad {
    float4 bounds;        // origin.xy, size.zw
    float4 content_mask;  // origin.xy, size.zw
    float4 color0;        // prepared background color 0 (straight alpha; Oklab for Oklab gradients)
    float4 color1;        // prepared background color 1
    float4 border_color;
    float4 corner_radii;  // top-left, top-right, bottom-right, bottom-left
    float4 border_widths; // top, right, bottom, left
    float4 bg_params;     // angle or cell size, stop 0 percentage, stop 1 percentage; slash: period, threshold, stripe.xy
    uint4 flags;          // background tag, color space, border style, unused
    // Port-only extensions.
    float4 border_color_right;  // with extra.x == 1, border_color is the top side's
    float4 border_color_bottom;
    float4 border_color_left;
    uint4 extra;          // per-side border colors (0/1), first gradient stop, gradient stop count, transformed (0/1)
    float4 transform;     // rigid transform: cos, sin, tx, ty (when extra.w == 1)
};

struct Shadow {
    float4 bounds;
    float4 content_mask;
    float4 color;
    float4 shape_bounds;
    float4 shape_radii;
    float4 radii;
    float4 params;        // blur radius, inset (0/1), transformed (0/1), port-only excludes box (0/1)
    float4 transform;     // port-only rigid transform: cos, sin, tx, ty
    float4 excluded;      // port-only: the box cut out of an outer shadow (rounded by radii) when params.w == 1
};

struct Underline {
    float4 bounds;
    float4 content_mask;
    float4 color;
    float4 params;        // thickness, wavy (0/1), wave thickness, transformed (0/1)
    float4 transform;     // port-only rigid transform: cos, sin, tx, ty
};

struct MonochromeSprite {
    float4 bounds;
    float4 content_mask;
    float4 color;
    float4 tile;          // atlas texels: origin.xy, size.zw
    float4 transform;     // m00, m01, m10, m11
    float4 translation;   // tx, ty, is unit (0/1), port-only sprite fill record + 1 (0: none)
};

struct PolychromeSprite {
    float4 bounds;
    float4 content_mask;
    float4 tile;
    float4 radii;
    float4 params;        // opacity, grayscale (0/1), rounded (0/1), transformed (0/1)
    float4 transform;     // port-only rigid transform: cos, sin, tx, ty
    float4 tiling;        // port-only background tiling: origin.xy, tile size.zw (z == 0: none)
    float4 tiling_step;   // port-only background tiling: step.xy, repeat x (0/1), repeat y (0/1)
};

struct Path {
    float4 bounds;
    float4 content_mask;
    float4 color0;
    float4 color1;
    float4 bg_params;
    uint4 flags;          // background tag, color space, fill rule, unused
    uint4 bands;          // first band, band count, first pixel row, rows per band (PathBinning.cs)
    uint4 extra;          // port-only: unused, first gradient stop, gradient stop count, unused
};

// Shared by the pipelines that read them (the renderer binds them once per frame).
StructuredBuffer<float4> path_edges : register(t2);      // x0, y0, x1, y1
StructuredBuffer<uint2> path_bands : register(t3);       // first edge, edge count
// Port-only: CSS gradient stop tables, two float4 per stop: prepared color (straight alpha; Oklab for Oklab
// gradients) and (position, 0, 0, 0).
StructuredBuffer<float4> gradient_stops : register(t4);

float2 unit_vertex(uint vertex_id) {
    return float2(float(vertex_id & 1u), float((vertex_id >> 1) & 1u));
}

// Window pixels to clip space (y points down in GPUI, up in D3D). Every primitive's depth grows with paint order,
// so opaque rectangles drawn first (opaque_quad_vertex) hide what was painted before them (depth test GREATER).
float4 to_device(float2 position, float depth) {
    float2 device = position / global_viewport_size * float2(2.0, -2.0) + float2(-1.0, 1.0);
    return float4(device, depth, 1.0);
}

float quad_depth(uint index) {
    return float(index + 1u) * depth_scale;
}

// An opaque rectangle (the original's is_opaque_rectangle): solid, fully opaque, no corners, no border. Where it
// covers a pixel fully, quad_fragment would write exactly its color, replacing what's below.
bool is_opaque_rectangle(Quad quad) {
    return quad.flags.x == 0u && quad.extra.w == 0u && quad.color0.a >= 1.0
        && all(quad.corner_radii == 0.0) && all(quad.border_widths == 0.0);
}

// The pixel rectangle (x0, y0, x1, y1) covered by bounds ∩ clip ∩ viewport, like SoftwareRenderer.PixelRect.
// Pixels whose centers are inside get shaded.
float4 pixel_rect(float4 bounds, float4 mask_rect) {
    float2 lo = max(bounds.xy, mask_rect.xy);
    float2 hi = min(bounds.xy + bounds.zw, mask_rect.xy + mask_rect.zw);
    hi = max(hi, lo);
    lo = max(floor(lo), float2(0.0, 0.0));
    hi = min(ceil(hi), global_viewport_size);
    return float4(lo, max(hi, lo));
}

float4 rect_vertex(float4 rect, uint vertex_id, float depth) {
    return to_device(lerp(rect.xy, rect.zw, unit_vertex(vertex_id)), depth);
}

// Port-only rigid transforms (cos, sin, tx, ty): a window point in the primitive's own space, and the window's
// bounding box of the primitive's bounds.
float2 rigid_inverse(float4 t, float2 p) {
    float2 d = p - t.zw;
    return float2(t.x * d.x + t.y * d.y, -t.y * d.x + t.x * d.y);
}

float2 rigid_apply(float4 t, float2 p) {
    return float2(t.x * p.x - t.y * p.y, t.y * p.x + t.x * p.y) + t.zw;
}

float4 rigid_bounds(float4 t, float4 bounds) {
    float2 a = rigid_apply(t, bounds.xy);
    float2 b = rigid_apply(t, bounds.xy + float2(bounds.z, 0.0));
    float2 c = rigid_apply(t, bounds.xy + float2(0.0, bounds.w));
    float2 d = rigid_apply(t, bounds.xy + bounds.zw);
    float2 lo = min(min(a, b), min(c, d));
    float2 hi = max(max(a, b), max(c, d));
    return float4(lo, hi - lo);
}

// Truncating remainder, like C#'s float % and WGSL's %.
float fmod_t(float a, float b) {
    return a - b * trunc(a / b);
}

// C#'s exact float %: the truncated quotient may be off by one when a / b rounds to an integer,
// so the remainder is pulled back into (-|b|, |b|) with a's sign.
float fmod_exact(float a, float b) {
    float r = a - b * trunc(a / b);
    float ab = abs(b);
    if (a >= 0.0) {
        if (r < 0.0) { r += ab; }
        if (r >= ab) { r -= ab; }
    } else {
        if (r > 0.0) { r -= ab; }
        if (r <= -ab) { r += ab; }
    }
    return r;
}

// Fractional coverage of a pixel by the content mask, so clipped edges antialias.
float mask_coverage(float4 mask_rect, float2 pixel) {
    float left = saturate(mask_rect.x - pixel.x);
    float right = saturate(pixel.x + 1.0 - (mask_rect.x + mask_rect.z));
    float top = saturate(mask_rect.y - pixel.y);
    float bottom = saturate(pixel.y + 1.0 - (mask_rect.y + mask_rect.w));
    return (1.0 - left - right) * (1.0 - top - bottom);
}

// Straight color times coverage → premultiplied output for ONE, INV_SRC_ALPHA blending.
float4 premultiplied(float4 color, float coverage) {
    float a = saturate(color.a * coverage);
    return float4(saturate(color.rgb) * a, a);
}

// Interpolates premultiplied (CSS gradients, border side seams); returns straight alpha.
float4 mix_premultiplied(float4 a, float4 b, float t) {
    float aa = a.a * (1.0 - t);
    float ba = b.a * t;
    float alpha = aa + ba;
    if (alpha <= 0.0) {
        return float4(0.0, 0.0, 0.0, 0.0);
    }
    return float4((a.rgb * aa + b.rgb * ba) / alpha, alpha);
}

float4 over(float4 below, float4 above) {
    float alpha = above.a + below.a * (1.0 - above.a);
    if (alpha == 0.0) {
        return float4(0.0, 0.0, 0.0, 0.0);
    }
    float k = below.a * (1.0 - above.a);
    return float4((above.rgb * above.a + below.rgb * k) / alpha, alpha);
}

float pick_corner_radius(float2 center_to_point, float4 radii) {
    if (center_to_point.x < 0.0) {
        return center_to_point.y < 0.0 ? radii.x : radii.w;
    }
    return center_to_point.y < 0.0 ? radii.y : radii.z;
}

float quad_sdf_impl(float2 corner_center_to_point, float corner_radius) {
    if (corner_radius == 0.0) {
        return max(corner_center_to_point.x, corner_center_to_point.y);
    }
    float to_inset = length(max(float2(0.0, 0.0), corner_center_to_point))
        + min(0.0, max(corner_center_to_point.x, corner_center_to_point.y));
    return to_inset - corner_radius;
}

float quad_sdf(float2 p, float4 bounds, float4 radii) {
    float2 half_size = bounds.zw / 2.0;
    float2 center = bounds.xy + half_size;
    float2 center_to_point = p - center;
    float radius = pick_corner_radius(center_to_point, radii);
    float2 corner_to_point = abs(center_to_point) - half_size;
    return quad_sdf_impl(corner_to_point + float2(radius, radius), radius);
}

// ---- Backgrounds -------------------------------------------------------------------------

static const uint BG_SOLID = 0u;
static const uint BG_LINEAR_GRADIENT = 1u;
static const uint BG_PATTERN_SLASH = 2u;
static const uint BG_CHECKERBOARD = 3u;
static const uint BG_RADIAL_GRADIENT = 4u;
static const uint BG_CONIC_GRADIENT = 5u;

float srgb_to_linear_c(float a) {
    return a < 0.04045 ? a / 12.92 : pow((a + 0.055) / 1.055, 2.4);
}

float linear_to_srgb_c(float a) {
    return a < 0.0031308 ? a * 12.92 : 1.055 * pow(a, 1.0 / 2.4) - 0.055;
}

float4 linear_to_srgb(float4 c) {
    return float4(linear_to_srgb_c(c.r), linear_to_srgb_c(c.g), linear_to_srgb_c(c.b), c.a);
}

float4 oklab_to_linear(float4 c) {
    float l = c.r + 0.3963377774 * c.g + 0.2158037573 * c.b;
    float m = c.r - 0.1055613458 * c.g - 0.0638541728 * c.b;
    float s = c.r - 0.0894841775 * c.g - 1.2914855480 * c.b;
    l = l * l * l;
    m = m * m * m;
    s = s * s * s;
    return float4(
        4.0767416621 * l - 3.3077115913 * m + 0.2309699292 * s,
        -1.2684380046 * l + 2.6097574011 * m - 0.3413193965 * s,
        -0.0041960863 * l - 0.7034186147 * m + 1.7076147010 * s,
        c.a);
}

float dither_offset(float2 position) {
    uint cx = uint(position.x) & 3u;
    uint cy = uint(position.y) & 3u;
    uint z = cx ^ cy;
    uint threshold = ((z & 1u) << 3) | ((cy & 1u) << 2) | (z & 2u) | ((cy & 2u) >> 1);
    return (float(threshold) + 0.5) * (1.0 / 8.0) - 1.0;
}

// Port-only: a stop table's color at a progress along the gradient (Shaders.StopTableColor).
float4 stop_table_color(uint first, uint count, float progress) {
    if (progress <= gradient_stops[first * 2u + 1u].x) {
        return gradient_stops[first * 2u];
    }
    uint last = first + count - 1u;
    if (progress >= gradient_stops[last * 2u + 1u].x) {
        return gradient_stops[last * 2u];
    }
    uint i = first + 1u;
    [loop]
    while (i < last && progress >= gradient_stops[i * 2u + 1u].x) {
        i++;
    }
    float start = gradient_stops[(i - 1u) * 2u + 1u].x;
    float end = gradient_stops[i * 2u + 1u].x;
    float t = end > start ? (progress - start) / (end - start) : 1.0;
    return mix_premultiplied(gradient_stops[(i - 1u) * 2u], gradient_stops[i * 2u], t);
}

float4 dithered(float4 color, uint color_space, float2 position) {
    if (color_space == 1u) {
        color = linear_to_srgb(oklab_to_linear(color));
    }
    float dither = dither_offset(position);
    return color + float4(dither / 255.0, dither / 255.0, dither / 255.0, dither * 1.5 / 255.0);
}

// stops: first stop and stop count of a port-only stop table (count 0: none). A radial gradient's params are its
// center and radii in device pixels.
float4 background_color(float4 color0, float4 color1, float4 params, uint tag, uint color_space, float4 bounds, float2 position, uint2 stops) {
    float4 color = color0;
    if (stops.y > 0u) {
        // Port-only repetition, units and tile (GpuConvert.AppendGradientStops, GradientStops.MapToTile/StopProgress).
        float4 g0 = gradient_stops[stops.x * 2u + 1u];
        float4 g1 = gradient_stops[(stops.x + 1u) * 2u + 1u];
        uint gflags = uint(g0.y);
        float scale = g0.z;
        float2 rel = position;
        float4 area = bounds;
        uint repeat_mode = gflags >> 2;
        if (repeat_mode != 0u) {
            area = float4(g0.w, g1.y, g1.z, g1.w);
            float2 cell = floor((position - area.xy) / area.zw);
            bool repeat_x = repeat_mode == 1u || repeat_mode == 2u;
            bool repeat_y = repeat_mode == 1u || repeat_mode == 3u;
            if ((!repeat_x && cell.x != 0.0) || (!repeat_y && cell.y != 0.0)) {
                return float4(0.0, 0.0, 0.0, 0.0);
            }
            rel = position - cell * area.zw;
        }
        float progress;
        float line_length;
        if (tag == BG_CONIC_GRADIENT) {
            // Port-only (Background.ConicProgress): clockwise from params.z degrees, 0 up, around params.xy.
            float deg = atan2(rel.x - params.x, params.y - rel.y) * (180.0 / PI);
            float t = (deg - params.z) / 360.0;
            progress = t - floor(t);
            line_length = 1.0;
        } else if (tag == BG_RADIAL_GRADIENT) {
            progress = length((rel - params.xy) / params.zw);
            line_length = params.z;
        } else {
            float angle = (fmod_t(params.x, 360.0) - 90.0) * (PI / 180.0);
            float2 direction = float2(cos(angle), sin(angle));
            float extent = dot(abs(direction), area.zw);
            progress = extent > 0.0 ? 0.5 + dot(rel - (area.xy + area.zw * 0.5), direction) / extent : 0.0;
            line_length = extent;
        }
        if ((gflags & 2u) != 0u) {
            progress *= line_length / scale;
        }
        if ((gflags & 1u) != 0u) {
            float first = gradient_stops[stops.x * 2u + 1u].x;
            float period = gradient_stops[(stops.x + stops.y - 1u) * 2u + 1u].x - first;
            if (period > 0.0) {
                float r = (progress - first) / period;
                progress = first + (r - floor(r)) * period;
            }
        }
        return dithered(stop_table_color(stops.x, stops.y, progress), color_space, position);
    }
    if (tag == BG_LINEAR_GRADIENT) {
        float angle = (fmod_t(params.x, 360.0) - 90.0) * (PI / 180.0);
        float2 direction = float2(cos(angle), sin(angle));
        float2 size = bounds.zw;
        float extent = dot(abs(direction), size);
        float t = 0.0;
        if (extent > 0.0) {
            float2 center = bounds.xy + size * 0.5;
            float progress = 0.5 + dot(position - center, direction) / extent;
            float start = params.y;
            float end = params.z;
            t = end > start ? saturate((progress - start) / (end - start)) : (progress >= start ? 1.0 : 0.0);
        }
        color = lerp(color0, color1, t);
        if (color_space == 1u) {
            color = linear_to_srgb(oklab_to_linear(color));
        }
        float dither = dither_offset(position);
        return color + float4(dither / 255.0, dither / 255.0, dither / 255.0, dither * 1.5 / 255.0);
    }
    if (tag == BG_PATTERN_SLASH) {
        // Decoded on the CPU (GpuConvert.BackgroundParams): period, threshold, stripe direction.
        float period = params.x;
        float threshold = params.y;
        float pattern = fmod_exact(dot(position - bounds.xy, params.zw), period);
        float dist = min(pattern, period - pattern) - threshold;
        return float4(color.rgb, color.a * saturate(0.5 - dist));
    }
    if (tag == BG_CHECKERBOARD) {
        float cell = params.x;
        float xi = floor((position.x - bounds.x) / cell);
        float yi = floor((position.y - bounds.y) / cell);
        return float4(color.rgb, color.a * saturate(fmod_t(xi + yi, 2.0)));
    }
    return color;
}

// What every instanced vertex shader hands its fragment shader: the instance, and for sprites the atlas UV.
struct InstanceFragmentInput {
    float4 position : SV_Position;
    nointerpolation uint instance : TEXCOORD0;
};

struct SpriteFragmentInput {
    float4 position : SV_Position;
    nointerpolation uint instance : TEXCOORD0;
    float2 tile_uv : TEXCOORD1;
};

// ---- Quads -------------------------------------------------------------------------------

StructuredBuffer<Quad> quads : register(t1);

InstanceFragmentInput quad_vertex(uint vertex_id : SV_VertexID, uint instance_id : SV_InstanceID) {
    uint index = batch_start_index + instance_id;
    Quad quad = quads[index];
    InstanceFragmentInput output;
    // An opaque rectangle's fully covered pixels already have this depth (opaque_quad_vertex): they fail GREATER
    // here, so this pass shades only its partially covered edge pixels.
    output.position = rect_vertex(pixel_rect(quad.extra.w == 1u ? rigid_bounds(quad.transform, quad.bounds) : quad.bounds, quad.content_mask),
        vertex_id, quad_depth(index));
    output.instance = index;
    return output;
}

float quarter_ellipse_sdf(float2 p, float2 radii) {
    float2 circle = p / radii;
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

float dashed_alpha(Quad quad, bool unrounded, float2 p, float2 size, float2 center_to_point,
                   float2 corner_center_to_point, float corner_radius, bool near_rounded_corner) {
    float4 w = quad.border_widths; // top, right, bottom, left
    float4 r = quad.corner_radii;  // tl, tr, br, bl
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
        t = (is_horizontal ? p.x : p.y) * dash_velocity;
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
            float corner_t = atan2(corner_center_to_point.y, corner_center_to_point.x) * corner_radius;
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
                if (center_to_point.y < 0.0) { dash_velocity = dv_t; t = (p.x - r_tl) * dash_velocity; }
                else { dash_velocity = dv_b; t = upto_bl - (p.x - r_bl) * dash_velocity; }
            } else {
                if (center_to_point.x < 0.0) { dash_velocity = dv_l; t = upto_tl - (p.y - r_tl) * dash_velocity; }
                else { dash_velocity = dv_r; t = upto_r + (p.y - r_tr) * dash_velocity; }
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
float4 side_border_color(Quad quad, float2 center_to_point, float2 half_size) {
    bool left = center_to_point.x < 0.0;
    bool top = center_to_point.y < 0.0;
    float4 horizontal = top ? quad.border_color : quad.border_color_bottom;
    float4 vertical = left ? quad.border_color_left : quad.border_color_right;
    float bx = left ? quad.border_widths.w : quad.border_widths.y;
    float by = top ? quad.border_widths.x : quad.border_widths.z;
    float2 from_edges = half_size - abs(center_to_point);
    float len = sqrt(bx * bx + by * by);
    float t = len == 0.0 ? 0.5 : saturate(0.5 + (from_edges.x * by - from_edges.y * bx) / len);
    return mix_premultiplied(vertical, horizontal, t);
}

float4 quad_fragment(InstanceFragmentInput input) : SV_Target {
    Quad quad = quads[input.instance];
    float2 frag = input.position.xy;
    // Port-only: a quad inside a rotated element is shaded in its own space; the mask stays in window space.
    float2 position = quad.extra.w == 1u ? rigid_inverse(quad.transform, frag) : frag;
    float4 background = background_color(quad.color0, quad.color1, quad.bg_params, quad.flags.x, quad.flags.y, quad.bounds, position, quad.extra.yz);
    float mask = mask_coverage(quad.content_mask, floor(frag));
    float4 radii = quad.corner_radii;
    float4 widths = quad.border_widths;
    bool unrounded = radii.x == 0.0 && radii.y == 0.0 && radii.z == 0.0 && radii.w == 0.0;

    float2 size = quad.bounds.zw;
    float2 half_size = size / 2.0;
    float2 p = position - quad.bounds.xy;
    float2 center_to_point = p - half_size;
    float corner_radius = pick_corner_radius(center_to_point, radii);
    float2 border = float2(center_to_point.x < 0.0 ? widths.w : widths.y,
                           center_to_point.y < 0.0 ? widths.x : widths.z);
    float2 reduced_border = float2(border.x == 0.0 ? -AA : border.x, border.y == 0.0 ? -AA : border.y);
    float2 corner_to_point = abs(center_to_point) - half_size;
    float2 corner_center_to_point = corner_to_point + float2(corner_radius, corner_radius);
    bool near_rounded_corner = corner_center_to_point.x >= 0.0 && corner_center_to_point.y >= 0.0;
    float2 straight_inner = corner_to_point + reduced_border;
    bool beyond_inner_straight = straight_inner.x > 0.0 || straight_inner.y > 0.0;
    bool within_inner_straight = straight_inner.x < -AA && straight_inner.y < -AA;
    // A rotated quad (port-only) antialiases its edges both ways (Shaders.Quad).
    if (within_inner_straight && !near_rounded_corner && quad.extra.w == 0u) {
        return premultiplied(background, mask);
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
        float2 ellipse_radii = max(float2(0.0, 0.0), float2(corner_radius, corner_radius) - reduced_border);
        inner_sdf = quarter_ellipse_sdf(corner_center_to_point, ellipse_radii);
    }

    float border_sdf = max(inner_sdf, outer_sdf);
    float4 color = background;
    if (border_sdf < AA) {
        float4 border_color = quad.extra.x == 1u ? side_border_color(quad, center_to_point, half_size) : quad.border_color;
        if (quad.flags.z == 1u) {
            border_color.a *= dashed_alpha(quad, unrounded, p, size, center_to_point, corner_center_to_point, corner_radius, near_rounded_corner);
        }
        border_color.a *= saturate(AA - inner_sdf);
        color = over(background, border_color);
    }
    return premultiplied(color, saturate(AA - outer_sdf) * mask);
}

// ---- Opaque quads ------------------------------------------------------------------------

struct OpaqueQuadFragmentInput {
    float4 position : SV_Position;
    nointerpolation float4 color : COLOR0;
};

// The original's opaque_quad_vertex: the pixels an opaque rectangle covers fully, front to back (batch_start_index is
// the last quad, instance 0 draws it), at the quad's depth. A pixel is covered fully when its square is inside the
// bounds and inside the content mask: there quad_fragment outputs the color at full coverage. Other quads collapse
// to an empty rectangle.
OpaqueQuadFragmentInput opaque_quad_vertex(uint vertex_id : SV_VertexID, uint instance_id : SV_InstanceID) {
    uint index = batch_start_index - instance_id;
    Quad quad = quads[index];
    float2 lo = float2(0.0, 0.0);
    float2 hi = float2(0.0, 0.0);
    if (is_opaque_rectangle(quad)) {
        lo = max(max(ceil(quad.bounds.xy), ceil(quad.content_mask.xy)), float2(0.0, 0.0));
        hi = min(min(floor(quad.bounds.xy + quad.bounds.zw), floor(quad.content_mask.xy + quad.content_mask.zw)), global_viewport_size);
        hi = max(hi, lo);
    }
    OpaqueQuadFragmentInput output;
    output.position = rect_vertex(float4(lo, hi), vertex_id, quad_depth(index));
    output.color = premultiplied(quad.color0, 1.0);
    return output;
}

float4 opaque_quad_fragment(OpaqueQuadFragmentInput input) : SV_Target {
    return input.color;
}

// ---- Shadows -----------------------------------------------------------------------------

StructuredBuffer<Shadow> shadows : register(t1);

InstanceFragmentInput shadow_vertex(uint vertex_id : SV_VertexID, uint instance_id : SV_InstanceID) {
    uint index = batch_start_index + instance_id;
    Shadow shadow = shadows[index];
    InstanceFragmentInput output;
    output.position = rect_vertex(pixel_rect(shadow.params.z != 0.0 ? rigid_bounds(shadow.transform, shadow.bounds) : shadow.bounds, shadow.content_mask),
        vertex_id, batch_depth);
    output.instance = index;
    return output;
}

// Raph Levien's blurred rounded rectangle approximation, as GPUI's shaders.
float erf7(float x_in) {
    float x = clamp(x_in, -10.0, 10.0) * (2.0 / sqrt(PI));
    float xx = x * x;
    float y = x + (0.24295 + (0.03395 + 0.0104 * xx) * xx) * (x * xx);
    return y / sqrt(1.0 + y * y);
}

float pick_corner(float2 center_to_point, float4 v) {
    if (center_to_point.x < 0.0) {
        return center_to_point.y < 0.0 ? v.x : v.w;
    }
    return center_to_point.y < 0.0 ? v.y : v.z;
}

float4 shadow_fragment(InstanceFragmentInput input) : SV_Target {
    Shadow shadow = shadows[input.instance];
    float2 frag = input.position.xy;
    float2 p = shadow.params.z != 0.0 ? rigid_inverse(shadow.transform, frag) : frag;
    float blur = shadow.params.x;
    float2 shape_size = shadow.shape_bounds.zw;
    float2 center = shadow.shape_bounds.xy + shape_size / 2.0;
    float alpha;
    if (blur == 0.0) {
        alpha = saturate(0.5 - quad_sdf(p, shadow.shape_bounds, shadow.shape_radii));
    } else {
        // prepare_blurred_rounded_rect
        float s = max(blur * sqrt(2.0), 1e-6);
        float s_inv = 1.0 / s;
        float min_edge = min(shape_size.x, shape_size.y);
        float r_max = 0.5 * min_edge;
        float4 radii = shadow.shape_radii;
        float4 r0 = min(sqrt(radii * radii + 1.15 * 1.15 * s * s), r_max);
        float4 r1v = min(sqrt(radii * radii + 4.0 * s * s), r_max);
        float2 half_extent = 0.5 * s_inv * shape_size;
        float delta = 1.25 * s * (exp(-half_extent.x * half_extent.x) - exp(-half_extent.y * half_extent.y));
        float2 adjusted = float2(shape_size.x + min(delta, 0.0), shape_size.y - max(delta, 0.0));
        float4 peak = s_inv * 0.5 * (max(adjusted.x, adjusted.y) - 0.5 * radii);
        float4 exponent_v = 2.0 * r1v / r0;
        float4 scale_v = 0.5 * float4(erf7(peak.x), erf7(peak.y), erf7(peak.z), erf7(peak.w));
        float2 half_shape = 0.5 * adjusted;

        // blurred_rounded_rect
        float2 center_to_point = p - center;
        float r1 = pick_corner(center_to_point, r1v);
        float exponent = pick_corner(center_to_point, exponent_v);
        float scale = pick_corner(center_to_point, scale_v);
        float2 p0 = abs(center_to_point) - (half_shape - float2(r1, r1));
        float2 p1 = max(p0, float2(0.0, 0.0));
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
    alpha *= mask_coverage(shadow.content_mask, floor(frag));
    return premultiplied(shadow.color, alpha);
}

// ---- Paths -------------------------------------------------------------------------------

StructuredBuffer<Path> paths : register(t1);

// The original's path_tile_vertex covers a path's tiles; the port shades the path's pixel rectangle from the edges
// of each pixel row's band (PathBinning.cs).
InstanceFragmentInput path_vertex(uint vertex_id : SV_VertexID, uint instance_id : SV_InstanceID) {
    uint index = batch_start_index + instance_id;
    Path path = paths[index];
    InstanceFragmentInput output;
    output.position = rect_vertex(pixel_rect(path.bounds, path.content_mask), vertex_id, batch_depth);
    output.instance = index;
    return output;
}

// ∫ clamp(t, 0, 1) dt.
float ramp_integral(float t) {
    return t <= 0.0 ? 0.0 : (t < 1.0 ? 0.5 * t * t : t - 0.5);
}

// Exact signed area of the pixel [pixel, pixel + 1]² that lies right of the edge a→b, weighted by
// the edge's vertical extent within the pixel row. Summed over a path's closed contours this is
// the winding coverage the software renderer accumulates (font-rs signed-area accumulation).
float edge_coverage(float2 a, float2 b, float2 pixel) {
    if (a.y == b.y) {
        return 0.0;
    }
    float dir = 1.0;
    if (a.y > b.y) {
        float2 t = a; a = b; b = t;
        dir = -1.0;
    }
    float y0 = max(a.y, pixel.y);
    float y1 = min(b.y, pixel.y + 1.0);
    if (y1 <= y0) {
        return 0.0;
    }
    float dxdy = (b.x - a.x) / (b.y - a.y);
    // Edge x relative to the pixel's left side, at the clipped ends.
    float u = a.x + (y0 - a.y) * dxdy - pixel.x;
    float v = a.x + (y1 - a.y) * dxdy - pixel.x;
    float dy = y1 - y0;
    float covered; // ∫ clamp(x - pixel.x, 0, 1) dy over [y0, y1]
    if (abs(v - u) < 1e-4) {
        covered = saturate(0.5 * (u + v)) * dy;
    } else {
        covered = (ramp_integral(v) - ramp_integral(u)) / (v - u) * dy;
    }
    return dir * (dy - covered);
}

float4 path_fragment(InstanceFragmentInput input) : SV_Target {
    Path path = paths[input.instance];
    float2 p = input.position.xy;
    float2 pixel = floor(p);
    float winding = 0.0;
    // Only the edges of this pixel's row band (PathBinning): coverage depends on its row alone.
    if (path.bands.y > 0u) {
        int band = clamp(int(pixel.y - float(path.bands.z)) / int(path.bands.w), 0, int(path.bands.y) - 1);
        uint2 run = path_bands[path.bands.x + uint(band)];
        uint end = run.x + run.y;
        [loop]
        for (uint i = run.x; i < end; i++) {
            float4 edge = path_edges[i];
            // Cheap reject of edges that don't cross this pixel row.
            if (max(edge.y, edge.w) <= pixel.y || min(edge.y, edge.w) >= pixel.y + 1.0) {
                continue;
            }
            winding += edge_coverage(edge.xy, edge.zw, pixel);
        }
    }
    float a = abs(winding);
    if (path.flags.z == 1u) {
        a = fmod_t(a, 2.0);
        if (a > 1.0) {
            a = 2.0 - a;
        }
    }
    // Quantize like the software renderer's 8-bit coverage buffer.
    float coverage = floor(min(a, 1.0) * 255.0 + 0.5) / 255.0;
    if (coverage == 0.0) {
        discard;
    }
    float4 color = path.flags.x == BG_SOLID
        ? path.color0
        : background_color(path.color0, path.color1, path.bg_params, path.flags.x, path.flags.y, path.bounds, p, path.extra.yz);
    return premultiplied(color, coverage * mask_coverage(path.content_mask, pixel));
}

// ---- Underlines --------------------------------------------------------------------------

StructuredBuffer<Underline> underlines : register(t1);

InstanceFragmentInput underline_vertex(uint vertex_id : SV_VertexID, uint instance_id : SV_InstanceID) {
    uint index = batch_start_index + instance_id;
    Underline underline = underlines[index];
    InstanceFragmentInput output;
    output.position = rect_vertex(pixel_rect(underline.params.w != 0.0 ? rigid_bounds(underline.transform, underline.bounds) : underline.bounds, underline.content_mask),
        vertex_id, batch_depth);
    output.instance = index;
    return output;
}

float4 underline_fragment(InstanceFragmentInput input) : SV_Target {
    Underline underline = underlines[input.instance];
    float2 frag = input.position.xy;
    bool transformed = underline.params.w != 0.0;
    float2 p = transformed ? rigid_inverse(underline.transform, frag) : frag;
    float thickness = underline.params.x;
    float alpha = 1.0;
    if (underline.params.y != 0.0) {
        // The original's underline_fragment: distance to a sine wave across the bounds' middle.
        const float WAVE_FREQUENCY = 2.0;
        const float WAVE_HEIGHT_RATIO = 0.8;
        float wave_thickness = underline.params.z;
        float height = underline.bounds.w;
        float2 st = (p - underline.bounds.xy) / height - float2(0.0, 0.5);
        float frequency = PI * WAVE_FREQUENCY * wave_thickness / height;
        float amplitude = wave_thickness * WAVE_HEIGHT_RATIO / height;
        float sine = sin(st.x * frequency) * amplitude;
        float d_sine = cos(st.x * frequency) * amplitude * frequency;
        float dist = (st.y - sine) / sqrt(1.0 + d_sine * d_sine) * height;
        float half_thickness = thickness * 0.5;
        alpha = saturate(0.5 - max(-(dist + half_thickness), dist - half_thickness));
    }
    if (transformed) {
        alpha *= saturate(0.5 - quad_sdf(p, underline.bounds, float4(0.0, 0.0, 0.0, 0.0)));
    }
    alpha *= mask_coverage(underline.content_mask, floor(frag));
    return premultiplied(underline.color, alpha);
}

// ---- Monochrome and subpixel sprites -----------------------------------------------------

StructuredBuffer<MonochromeSprite> mono_sprites : register(t1);

SpriteFragmentInput monochrome_sprite_vertex(uint vertex_id : SV_VertexID, uint instance_id : SV_InstanceID) {
    uint index = batch_start_index + instance_id;
    MonochromeSprite sprite = mono_sprites[index];
    SpriteFragmentInput output;
    output.instance = index;
    if (sprite.translation.z != 0.0) {
        // Untransformed: texels map 1:1 to pixels from the floored origin, as the software renderer.
        float2 origin = floor(sprite.bounds.xy);
        float4 rect = pixel_rect(sprite.bounds, sprite.content_mask);
        rect.xy = max(rect.xy, origin);
        rect.zw = min(rect.zw, origin + sprite.tile.zw);
        rect.zw = max(rect.zw, rect.xy);
        output.position = rect_vertex(rect, vertex_id, batch_depth);
        output.tile_uv = float2(0.0, 0.0);
    } else {
        float2 unit = unit_vertex(vertex_id);
        float2 p = sprite.bounds.xy + unit * sprite.bounds.zw;
        float2 transformed = float2(
            sprite.transform.x * p.x + sprite.transform.y * p.y + sprite.translation.x,
            sprite.transform.z * p.x + sprite.transform.w * p.y + sprite.translation.y);
        output.position = to_device(transformed, batch_depth);
        uint atlas_width;
        uint atlas_height;
        t_sprite.GetDimensions(atlas_width, atlas_height);
        output.tile_uv = (sprite.tile.xy + unit * sprite.tile.zw) / float2(atlas_width, atlas_height);
    }
    return output;
}

// GPUI's contrast and gamma correction of glyph coverage (apply_contrast_and_gamma_correction; gamma_ratios and the
// enhanced contrasts come from GlobalParams), on whole coverage levels like the software renderer's table.
float corrected_coverage(float texel_coverage, float3 color) {
    float brightness = dot(color, float3(0.30, 0.59, 0.11));
    float k = grayscale_enhanced_contrast * saturate(4.0 * (0.75 - brightness));
    float a = round(texel_coverage * 255.0) / 255.0;
    float contrasted = a * (k + 1.0) / (a * k + 1.0);
    float correction = (gamma_ratios.x * brightness + gamma_ratios.y) * contrasted + (gamma_ratios.z * brightness + gamma_ratios.w);
    float corrected = contrasted + contrasted * (1.0 - contrasted) * correction;
    return round(saturate(corrected) * 255.0) / 255.0;
}

float4 monochrome_sprite_fragment(SpriteFragmentInput input) : SV_Target {
    MonochromeSprite sprite = mono_sprites[input.instance];
    float2 frag = input.position.xy;
    float2 pixel = floor(frag);
    float coverage;
    if (sprite.translation.z != 0.0) {
        int2 texel = int2(sprite.tile.xy) + int2(pixel) - int2(floor(sprite.bounds.xy));
        coverage = corrected_coverage(t_sprite.Load(int3(texel, 0)).r, sprite.color.rgb);
    } else {
        // SampleLevel: the atlas has one mip, and the branch would make implicit derivatives undefined.
        coverage = corrected_coverage(t_sprite.SampleLevel(s_sprite, input.tile_uv, 0.0).r, sprite.color.rgb) * mask_coverage(sprite.content_mask, pixel);
    }
    if (sprite.translation.w != 0.0) {
        // Port-only sprite fill (GpuConvert.AppendSpriteFill): the glyph shows a background spanning its text element.
        uint r = uint(sprite.translation.w) - 1u;
        float4 f = gradient_stops[r + 4u];
        float4 fill = background_color(gradient_stops[r + 1u], gradient_stops[r + 2u], gradient_stops[r + 3u], uint(f.x), uint(f.y),
            gradient_stops[r], frag, uint2(uint(f.z), uint(f.w)));
        return premultiplied(fill, coverage);
    }
    return premultiplied(sprite.color, coverage);
}

SpriteFragmentInput subpixel_sprite_vertex(uint vertex_id : SV_VertexID, uint instance_id : SV_InstanceID) {
    return monochrome_sprite_vertex(vertex_id, instance_id);
}

// Dual-source blending (the original's subpixel_sprite_fragment): color × SRC1 + dst × (1 − SRC1), per channel.
struct SubpixelSpriteFragmentOutput {
    float4 foreground : SV_Target0;
    float4 alpha : SV_Target1;
};

// GPUI's per-channel contrast and gamma correction of subpixel coverage (apply_contrast_and_gamma_correction3), on
// whole coverage levels like the software renderer's table.
float3 corrected_coverage3(float3 texel_coverage, float3 color) {
    float brightness = dot(color, float3(0.30, 0.59, 0.11));
    float k = subpixel_enhanced_contrast * saturate(4.0 * (0.75 - brightness));
    float3 a = round(texel_coverage * 255.0) / 255.0;
    float3 contrasted = a * (k + 1.0) / (a * k + 1.0);
    float3 correction = (gamma_ratios.x * color + gamma_ratios.y) * contrasted + (gamma_ratios.z * color + gamma_ratios.w);
    float3 corrected = contrasted + contrasted * (1.0 - contrasted) * correction;
    return round(saturate(corrected) * 255.0) / 255.0;
}

SubpixelSpriteFragmentOutput subpixel_sprite_fragment(SpriteFragmentInput input) {
    MonochromeSprite sprite = mono_sprites[input.instance];
    float2 pixel = floor(input.position.xy);
    // The atlas is BGRA, so .rgb is the red, green and blue coverage.
    float3 texel;
    if (sprite.translation.z != 0.0) {
        texel = t_sprite.Load(int3(int2(sprite.tile.xy) + int2(pixel) - int2(floor(sprite.bounds.xy)), 0)).rgb;
    } else {
        texel = t_sprite.SampleLevel(s_sprite, input.tile_uv, 0.0).rgb;
    }
    if (is_bgr != 0u) {
        texel = texel.bgr;
    }
    float3 color = saturate(sprite.color.rgb);
    float3 coverage = corrected_coverage3(texel, color) * saturate(sprite.color.a);
    if (sprite.translation.z == 0.0) {
        coverage *= mask_coverage(sprite.content_mask, pixel);
    }
    SubpixelSpriteFragmentOutput output;
    output.foreground = float4(color, 1.0);
    output.alpha = float4(coverage, 1.0);
    return output;
}

// ---- Polychrome sprites ------------------------------------------------------------------

StructuredBuffer<PolychromeSprite> poly_sprites : register(t1);

InstanceFragmentInput polychrome_sprite_vertex(uint vertex_id : SV_VertexID, uint instance_id : SV_InstanceID) {
    uint index = batch_start_index + instance_id;
    PolychromeSprite sprite = poly_sprites[index];
    InstanceFragmentInput output;
    output.position = rect_vertex(pixel_rect(sprite.params.w != 0.0 ? rigid_bounds(sprite.transform, sprite.bounds) : sprite.bounds, sprite.content_mask),
        vertex_id, batch_depth);
    output.instance = index;
    return output;
}

// SpriteTiling.Cover.
float tiling_cover(float p, float origin, float tile, float stride, bool repeat, out float rel) {
    rel = p - origin;
    if (repeat) {
        rel -= floor(rel / stride) * stride;
        if (stride == tile) {
            return 1.0;
        }
    }
    float coverage = saturate(min(rel + 0.5, tile) - max(rel - 0.5, 0.0));
    if (repeat) {
        coverage += saturate(min(rel + 0.5, tile - stride) - (rel - 0.5));
        coverage += saturate((rel + 0.5) - max(rel - 0.5, stride));
        if (rel >= tile) {
            rel = rel - tile < stride - rel ? tile - 1e-3 : 0.0;
        }
    } else {
        rel = clamp(rel, 0.0, tile - 1e-3);
    }
    return min(coverage, 1.0);
}

// Along a repeated axis without gaps the bilinear filter wraps into the neighbouring copy (TileTexels).
void wrap_axis(float g, int size, inout float w, inout int t0, inout int t1) {
    float fl = floor(g);
    int a = int(fl);
    w = g - fl;
    a = a < 0 ? a + size : (a >= size ? a - size : a);
    t0 = a;
    t1 = a + 1 >= size ? 0 : a + 1;
}

float4 polychrome_sprite_fragment(InstanceFragmentInput input) : SV_Target {
    PolychromeSprite sprite = poly_sprites[input.instance];
    float2 frag = input.position.xy;
    bool transformed = sprite.params.w != 0.0;
    float2 p = transformed ? rigid_inverse(sprite.transform, frag) : frag;
    float2 pixel = floor(frag);
    // Bilinear sampling at the pixel center, clamped to the tile's outermost texel centers (the
    // original's linear sampler in polychrome_sprite_fragment), with the software renderer's math.
    int2 tile_size = int2(sprite.tile.zw);
    float2 f;
    float2 g = float2(0.0, 0.0);
    float cover = 1.0;
    bool tiled = sprite.tiling.z > 0.0 && sprite.tiling.w > 0.0;
    if (tiled) {
        // Port-only CSS background tiling (SpriteTiling.Cover): how much copies cover the pixel, and where to sample.
        float rel_x;
        float rel_y;
        cover = tiling_cover(p.x, sprite.tiling.x, sprite.tiling.z, sprite.tiling_step.x, sprite.tiling_step.z != 0.0, rel_x)
            * tiling_cover(p.y, sprite.tiling.y, sprite.tiling.w, sprite.tiling_step.y, sprite.tiling_step.w != 0.0, rel_y);
        if (cover <= 0.0) {
            discard;
        }
        g = float2(rel_x, rel_y) * (sprite.tile.zw / sprite.tiling.zw) - 0.5;
        f = clamp(g, float2(0.0, 0.0), float2(tile_size - 1));
    } else {
        f = clamp((p - sprite.bounds.xy) * sprite.tile.zw / sprite.bounds.zw - 0.5, float2(0.0, 0.0), float2(tile_size - 1));
    }
    int2 t0 = int2(f);
    int2 t1 = min(t0 + 1, tile_size - 1);
    float2 w = f - float2(t0);
    if (tiled) {
        float wx = w.x;
        float wy = w.y;
        int t0x = t0.x;
        int t0y = t0.y;
        int t1x = t1.x;
        int t1y = t1.y;
        if (sprite.tiling_step.z != 0.0 && sprite.tiling_step.x == sprite.tiling.z) {
            wrap_axis(g.x, tile_size.x, wx, t0x, t1x);
        }
        if (sprite.tiling_step.w != 0.0 && sprite.tiling_step.y == sprite.tiling.w) {
            wrap_axis(g.y, tile_size.y, wy, t0y, t1y);
        }
        w = float2(wx, wy);
        t0 = int2(t0x, t0y);
        t1 = int2(t1x, t1y);
    }
    int2 origin = int2(sprite.tile.xy);
    // Premultiplied texels.
    float4 c00 = round(t_sprite.Load(int3(origin + t0, 0)) * 255.0);
    float4 c10 = round(t_sprite.Load(int3(origin + int2(t1.x, t0.y), 0)) * 255.0);
    float4 c01 = round(t_sprite.Load(int3(origin + int2(t0.x, t1.y), 0)) * 255.0);
    float4 c11 = round(t_sprite.Load(int3(origin + t1, 0)) * 255.0);
    float4 top = c00 + (c10 - c00) * w.x;
    float4 bottom = c01 + (c11 - c01) * w.x;
    uint4 src = uint4(clamp(round(top + (bottom - top) * w.y), 0.0, 255.0));
    float factor = sprite.params.x * mask_coverage(sprite.content_mask, pixel) * cover;
    if (sprite.params.z != 0.0 || transformed) {
        factor *= saturate(0.5 - quad_sdf(p, sprite.bounds, sprite.radii));
    }
    if (sprite.params.y != 0.0) {
        uint l = (src.r * 54u + src.g * 183u + src.b * 19u) >> 8;
        src = uint4(l, l, l, src.a);
    }
    if (factor < 1.0) {
        uint k = uint(saturate(factor) * 256.0);
        src = (src * k) >> 8;
    }
    return float4(src) / 255.0;
}

// ---- Port-only filter passes (CSS filter and backdrop-filter) ----------------------------
//
// They run over offscreen images with the software renderer's arithmetic (src/Gpui.Renderer.Software/Filters.cs):
// premultiplied 8-bit pixels. The source image is t_sprite (t0); over and mask read a second image at t5.

cbuffer FilterParams : register(b2) {
    float4 filter_dst_rect;    // the pixels written: origin.xy, size.zw (destination image pixels)
    float2 filter_dst_size;    // the destination image's size
    int2 filter_src_delta;     // source texel = destination pixel + src_delta
    int4 filter_src_bounds;    // the source rectangle: x0, y0, x1, y1 (blur edges, drop shadow coverage)
    uint4 filter_pass;         // per pass: first float in filter_params, count (radius, matrices), flags, unused
    float4 filter_color;       // drop shadow color (straight alpha)
};

Texture2D<float4> t_filter_second : register(t5);
// Gaussian weights and color matrices (D3D11SceneRenderer fills it per frame).
StructuredBuffer<float> filter_params : register(t6);

float4 filter_vertex(uint vertex_id : SV_VertexID) : SV_Position {
    float2 position = filter_dst_rect.xy + unit_vertex(vertex_id) * filter_dst_rect.zw;
    float2 device = position / filter_dst_size * float2(2.0, -2.0) + float2(-1.0, 1.0);
    return float4(device, 0.0, 1.0);
}

uint4 fetch(int2 p) {
    return uint4(round(t_sprite.Load(int3(p, 0)) * 255.0));
}

float4 to_output(uint4 c) {
    return float4(c) / 255.0;
}

// Filters.Pack: rounds accumulated channels, colors no larger than alpha.
uint4 pack_channels(float4 acc) {
    uint a = uint(clamp(int(acc.a + 0.5), 0, 255));
    uint3 c = uint3(clamp(int3(acc.rgb + 0.5), int3(0, 0, 0), int3(255, 255, 255)));
    return uint4(min(c, uint3(a, a, a)), a);
}

// Filters.EdgeIndex: the source index of tap i of n pixels, or -1 for transparent.
int edge_index(int i, int n, bool mirror) {
    if (i >= 0 && i < n) {
        return i;
    }
    if (!mirror) {
        return -1;
    }
    int period = 2 * n;
    int k = ((i % period) + period) % period;
    return k < n ? k : period - 1 - k;
}

// One pass of Filters.Blur: filter_pass = (first weight, radius, bit 0 horizontal | bit 1 mirror).
float4 filter_blur_fragment(float4 position : SV_Position) : SV_Target {
    int2 p = int2(position.xy) + filter_src_delta;
    int radius = int(filter_pass.y);
    bool horizontal = (filter_pass.z & 1u) != 0u;
    bool mirror = (filter_pass.z & 2u) != 0u;
    int lo = horizontal ? filter_src_bounds.x : filter_src_bounds.y;
    int n = horizontal ? filter_src_bounds.z - filter_src_bounds.x : filter_src_bounds.w - filter_src_bounds.y;
    int at = (horizontal ? p.x : p.y) - lo;
    float4 acc = float4(0.0, 0.0, 0.0, 0.0);
    [loop]
    for (int k = -radius; k <= radius; k++) {
        int s = edge_index(at + k, n, mirror);
        if (s < 0) {
            continue;
        }
        int2 q = horizontal ? int2(lo + s, p.y) : int2(p.x, lo + s);
        acc += float4(fetch(q)) * filter_params[filter_pass.x + uint(k + radius)];
    }
    return to_output(pack_channels(acc));
}

float filter_m(uint base, uint i) {
    return filter_params[base + i];
}

// Filters.ColorMatrixPixel: filter_pass = (first matrix, matrix count).
float4 filter_matrix_fragment(float4 position : SV_Position) : SV_Target {
    uint4 t = fetch(int2(position.xy) + filter_src_delta);
    float a = float(t.a) / 255.0;
    float r = 0.0, g = 0.0, b = 0.0;
    if (a > 0.0) {
        r = float(t.r) / 255.0 / a;
        g = float(t.g) / 255.0 / a;
        b = float(t.b) / 255.0 / a;
    }
    [loop]
    for (uint k = 0u; k < filter_pass.y; k++) {
        uint x = filter_pass.x + k * 20u;
        float nr = (filter_m(x, 0u) * r) + (filter_m(x, 1u) * g) + (filter_m(x, 2u) * b) + (filter_m(x, 3u) * a) + filter_m(x, 4u);
        float ng = (filter_m(x, 5u) * r) + (filter_m(x, 6u) * g) + (filter_m(x, 7u) * b) + (filter_m(x, 8u) * a) + filter_m(x, 9u);
        float nb = (filter_m(x, 10u) * r) + (filter_m(x, 11u) * g) + (filter_m(x, 12u) * b) + (filter_m(x, 13u) * a) + filter_m(x, 14u);
        float na = (filter_m(x, 15u) * r) + (filter_m(x, 16u) * g) + (filter_m(x, 17u) * b) + (filter_m(x, 18u) * a) + filter_m(x, 19u);
        r = saturate(nr);
        g = saturate(ng);
        b = saturate(nb);
        a = saturate(na);
    }
    uint ai = uint((a * 255.0) + 0.5);
    uint3 c = uint3(uint((r * a * 255.0) + 0.5), uint((g * a * 255.0) + 0.5), uint((b * a * 255.0) + 0.5));
    return to_output(uint4(min(c, uint3(ai, ai, ai)), ai));
}

// Filters.ShadowPixel of the source's alpha at the destination pixel minus the offset (src_delta), transparent
// outside src_bounds.
float4 filter_shadow_fragment(float4 position : SV_Position) : SV_Target {
    int2 p = int2(position.xy) + filter_src_delta;
    uint alpha = 0u;
    if (p.x >= filter_src_bounds.x && p.y >= filter_src_bounds.y && p.x < filter_src_bounds.z && p.y < filter_src_bounds.w) {
        alpha = fetch(p).a;
    }
    float k = float(alpha) / 255.0 * filter_color.a;
    uint a = uint((k * 255.0) + 0.5);
    uint3 c = uint3(uint((filter_color.r * k * 255.0) + 0.5), uint((filter_color.g * k * 255.0) + 0.5), uint((filter_color.b * k * 255.0) + 0.5));
    return to_output(uint4(min(c, uint3(a, a, a)), a));
}

// Blend.Over in integers: the source over the second image, at the same texel.
float4 filter_over_fragment(float4 position : SV_Position) : SV_Target {
    int2 p = int2(position.xy) + filter_src_delta;
    uint4 s = fetch(p);
    uint4 d = uint4(round(t_filter_second.Load(int3(p, 0)) * 255.0));
    if (s.a == 255u) {
        return to_output(s);
    }
    if (s.a == 0u) {
        return to_output(d);
    }
    uint4 v = d * (255u - s.a) + 128u;
    v = (v + (v >> 8)) >> 8;
    return to_output(s + v);
}

float4 filter_copy_fragment(float4 position : SV_Position) : SV_Target {
    return t_sprite.Load(int3(int2(position.xy) + filter_src_delta, 0));
}

// Port-only CSS mask-image (Filters.MaskRow): the source times the mask's alpha, rounded to nearest.
float4 filter_mask_fragment(float4 position : SV_Position) : SV_Target {
    int2 p = int2(position.xy) + filter_src_delta;
    uint4 s = fetch(p);
    uint m = uint(round(t_filter_second.Load(int3(p, 0)).a * 255.0));
    return to_output((s * m + 127u) / 255u);
}
