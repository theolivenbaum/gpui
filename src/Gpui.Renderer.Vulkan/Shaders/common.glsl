// Shared declarations for GPUI's Vulkan shaders.
//
// The per-pixel math ports GPUI's WGSL shaders
// (.references/gpui/crates/gpui_renderer_wgpu/src/shaders.wgsl) by way of the C# software
// renderer (src/Gpui.Renderer.Software/Shaders.cs), which is the reference output: the same
// functions, evaluated at pixel centers, over the same pixel rectangles.
//
// Instance structs are made of vec4/uvec4 only so that std430 adds no padding; their C#
// mirrors live in GpuStructs.cs and are size-checked by tests.

layout(push_constant) uniform Globals {
    vec2 viewport;
    float subpixel_bgr;  // nonzero when the panel is BGR
    float depth;         // the depth of the batch being drawn (quads use quad_depth instead)
    float depth_scale;   // quad i is at depth (i + 1) * depth_scale
    uint quad_count;
    vec2 pad;
} globals;

const float AA = 0.5;
const float PI = 3.1415926535897932;

struct Quad {
    vec4 bounds;        // origin.xy, size.zw
    vec4 clip;          // content mask, origin.xy, size.zw
    vec4 color0;        // prepared background color 0 (straight alpha; Oklab for Oklab gradients)
    vec4 color1;        // prepared background color 1
    vec4 border_color;
    vec4 corner_radii;  // top-left, top-right, bottom-right, bottom-left
    vec4 border_widths; // top, right, bottom, left
    vec4 bg_params;     // angle or cell size, stop 0 percentage, stop 1 percentage; slash: period, threshold, stripe.xy
    uvec4 flags;        // background tag, color space, border style, unused
    // Port-only extensions.
    vec4 border_color_right;  // with extra.x == 1, border_color is the top side's
    vec4 border_color_bottom;
    vec4 border_color_left;
    uvec4 extra;        // per-side border colors (0/1), first gradient stop, gradient stop count, transformed (0/1)
    vec4 transform;     // rigid transform: cos, sin, tx, ty (when extra.w == 1)
};

struct Shadow {
    vec4 bounds;
    vec4 clip;
    vec4 color;
    vec4 shape_bounds;
    vec4 shape_radii;
    vec4 radii;
    vec4 params;        // blur radius, inset (0/1), transformed (0/1), port-only excludes box (0/1)
    vec4 transform;     // port-only rigid transform: cos, sin, tx, ty
    vec4 excluded;      // port-only: the box cut out of an outer shadow (rounded by radii) when params.w == 1
};

struct Underline {
    vec4 bounds;
    vec4 clip;
    vec4 color;
    vec4 params;        // thickness, wavy (0/1), wave thickness, transformed (0/1)
    vec4 transform;     // port-only rigid transform: cos, sin, tx, ty
};

struct MonoSprite {
    vec4 bounds;
    vec4 clip;
    vec4 color;
    vec4 tile;          // atlas texels: origin.xy, size.zw
    vec4 transform;     // m00, m01, m10, m11
    vec4 translation;   // tx, ty, is unit (0/1), unused
};

struct PolySprite {
    vec4 bounds;
    vec4 clip;
    vec4 tile;
    vec4 radii;
    vec4 params;        // opacity, grayscale (0/1), rounded (0/1), transformed (0/1)
    vec4 transform;     // port-only rigid transform: cos, sin, tx, ty
    vec4 tiling;        // port-only background tiling: origin.xy, tile size.zw (z == 0: none)
    vec4 tiling_step;   // port-only background tiling: step.xy, repeat x (0/1), repeat y (0/1)
};

struct Path {
    vec4 bounds;
    vec4 clip;
    vec4 color0;
    vec4 color1;
    vec4 bg_params;
    uvec4 flags;        // background tag, color space, fill rule, unused
    uvec4 bands;        // first band, band count, first pixel row, rows per band (PathBinning.cs)
    uvec4 extra;        // port-only: unused, first gradient stop, gradient stop count, unused
};

layout(std430, set = 0, binding = 0) readonly buffer Quads { Quad quads[]; };
layout(std430, set = 0, binding = 1) readonly buffer Shadows { Shadow shadows[]; };
layout(std430, set = 0, binding = 2) readonly buffer Underlines { Underline underlines[]; };
layout(std430, set = 0, binding = 3) readonly buffer MonoSprites { MonoSprite mono_sprites[]; };
layout(std430, set = 0, binding = 4) readonly buffer PolySprites { PolySprite poly_sprites[]; };
layout(std430, set = 0, binding = 5) readonly buffer Paths { Path paths[]; };
layout(std430, set = 0, binding = 6) readonly buffer PathEdges { vec4 path_edges[]; };
layout(std430, set = 0, binding = 7) readonly buffer PathBands { uvec2 path_bands[]; }; // first edge, edge count
// Port-only: CSS gradient stop tables, two vec4 per stop: prepared color (straight alpha; Oklab for Oklab gradients)
// and (position, 0, 0, 0).
layout(std430, set = 0, binding = 8) readonly buffer GradientStops { vec4 gradient_stops[]; };

#ifdef STAGE_VERTEX
vec2 unit_vertex() {
    return vec2(float(gl_VertexIndex & 1), float((gl_VertexIndex >> 1) & 1));
}
#endif

// Every primitive's depth grows with paint order, so opaque rectangles drawn first (opaque_quad.vert) hide what was
// painted before them (depth test GREATER; see ScenePipelines).
vec4 to_device(vec2 position) {
    return vec4(position / globals.viewport * 2.0 - 1.0, globals.depth, 1.0);
}

float quad_depth(uint index) {
    return float(index + 1u) * globals.depth_scale;
}

// An opaque rectangle (Rust's is_opaque_rectangle): solid, fully opaque, no corners, no border. Where it covers a
// pixel fully, quad.frag would write exactly its color, replacing what's below.
bool is_opaque_rectangle(Quad quad) {
    return quad.flags.x == 0u && quad.extra.w == 0u && quad.color0.a >= 1.0
        && quad.corner_radii == vec4(0.0) && quad.border_widths == vec4(0.0);
}

// The pixel rectangle (x0, y0, x1, y1) covered by bounds ∩ clip ∩ viewport, like
// SoftwareRenderer.PixelRect. Pixels whose centers are inside get shaded.
vec4 pixel_rect(vec4 bounds, vec4 clip) {
    vec2 lo = max(bounds.xy, clip.xy);
    vec2 hi = min(bounds.xy + bounds.zw, clip.xy + clip.zw);
    hi = max(hi, lo);
    lo = max(floor(lo), vec2(0.0));
    hi = min(ceil(hi), globals.viewport);
    return vec4(lo, max(hi, lo));
}

#ifdef STAGE_VERTEX
vec4 rect_vertex(vec4 rect) {
    return to_device(mix(rect.xy, rect.zw, unit_vertex()));
}
#endif

// Port-only rigid transforms (cos, sin, tx, ty): a window point in the primitive's own space, and the window's
// bounding box of the primitive's bounds.
vec2 rigid_inverse(vec4 t, vec2 p) {
    vec2 d = p - t.zw;
    return vec2(t.x * d.x + t.y * d.y, -t.y * d.x + t.x * d.y);
}

vec2 rigid_apply(vec4 t, vec2 p) {
    return vec2(t.x * p.x - t.y * p.y, t.y * p.x + t.x * p.y) + t.zw;
}

vec4 rigid_bounds(vec4 t, vec4 bounds) {
    vec2 a = rigid_apply(t, bounds.xy);
    vec2 b = rigid_apply(t, bounds.xy + vec2(bounds.z, 0.0));
    vec2 c = rigid_apply(t, bounds.xy + vec2(0.0, bounds.w));
    vec2 d = rigid_apply(t, bounds.xy + bounds.zw);
    vec2 lo = min(min(a, b), min(c, d));
    vec2 hi = max(max(a, b), max(c, d));
    return vec4(lo, hi - lo);
}

float saturate(float v) {
    return clamp(v, 0.0, 1.0);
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
float mask_coverage(vec4 clip, vec2 pixel) {
    float left = saturate(clip.x - pixel.x);
    float right = saturate(pixel.x + 1.0 - (clip.x + clip.z));
    float top = saturate(clip.y - pixel.y);
    float bottom = saturate(pixel.y + 1.0 - (clip.y + clip.w));
    return (1.0 - left - right) * (1.0 - top - bottom);
}

// Straight color times coverage → premultiplied output for ONE, ONE_MINUS_SRC_ALPHA blending.
vec4 premultiplied(vec4 color, float coverage) {
    float a = saturate(color.a * coverage);
    return vec4(clamp(color.rgb, 0.0, 1.0) * a, a);
}

// Interpolates premultiplied (CSS gradients, border side seams); returns straight alpha.
vec4 mix_premultiplied(vec4 a, vec4 b, float t) {
    float aa = a.a * (1.0 - t);
    float ba = b.a * t;
    float alpha = aa + ba;
    if (alpha <= 0.0) {
        return vec4(0.0);
    }
    return vec4((a.rgb * aa + b.rgb * ba) / alpha, alpha);
}

vec4 over(vec4 below, vec4 above) {
    float alpha = above.a + below.a * (1.0 - above.a);
    if (alpha == 0.0) {
        return vec4(0.0);
    }
    float k = below.a * (1.0 - above.a);
    return vec4((above.rgb * above.a + below.rgb * k) / alpha, alpha);
}

float pick_corner_radius(vec2 center_to_point, vec4 radii) {
    if (center_to_point.x < 0.0) {
        return center_to_point.y < 0.0 ? radii.x : radii.w;
    }
    return center_to_point.y < 0.0 ? radii.y : radii.z;
}

float quad_sdf_impl(vec2 corner_center_to_point, float corner_radius) {
    if (corner_radius == 0.0) {
        return max(corner_center_to_point.x, corner_center_to_point.y);
    }
    float to_inset = length(max(vec2(0.0), corner_center_to_point))
        + min(0.0, max(corner_center_to_point.x, corner_center_to_point.y));
    return to_inset - corner_radius;
}

float quad_sdf(vec2 point, vec4 bounds, vec4 radii) {
    vec2 half_size = bounds.zw / 2.0;
    vec2 center = bounds.xy + half_size;
    vec2 center_to_point = point - center;
    float radius = pick_corner_radius(center_to_point, radii);
    vec2 corner_to_point = abs(center_to_point) - half_size;
    return quad_sdf_impl(corner_to_point + vec2(radius), radius);
}

// ---- Backgrounds -------------------------------------------------------------------------

const uint BG_SOLID = 0u;
const uint BG_LINEAR_GRADIENT = 1u;
const uint BG_PATTERN_SLASH = 2u;
const uint BG_CHECKERBOARD = 3u;
const uint BG_RADIAL_GRADIENT = 4u;
const uint BG_CONIC_GRADIENT = 5u;

float srgb_to_linear_c(float a) {
    return a < 0.04045 ? a / 12.92 : pow((a + 0.055) / 1.055, 2.4);
}

float linear_to_srgb_c(float a) {
    return a < 0.0031308 ? a * 12.92 : 1.055 * pow(a, 1.0 / 2.4) - 0.055;
}

vec4 linear_to_srgb(vec4 c) {
    return vec4(linear_to_srgb_c(c.r), linear_to_srgb_c(c.g), linear_to_srgb_c(c.b), c.a);
}

vec4 oklab_to_linear(vec4 c) {
    float l = c.r + 0.3963377774 * c.g + 0.2158037573 * c.b;
    float m = c.r - 0.1055613458 * c.g - 0.0638541728 * c.b;
    float s = c.r - 0.0894841775 * c.g - 1.2914855480 * c.b;
    l = l * l * l;
    m = m * m * m;
    s = s * s * s;
    return vec4(
        4.0767416621 * l - 3.3077115913 * m + 0.2309699292 * s,
        -1.2684380046 * l + 2.6097574011 * m - 0.3413193965 * s,
        -0.0041960863 * l - 0.7034186147 * m + 1.7076147010 * s,
        c.a);
}

float dither_offset(vec2 position) {
    uint cx = uint(position.x) & 3u;
    uint cy = uint(position.y) & 3u;
    uint z = cx ^ cy;
    uint threshold = ((z & 1u) << 3) | ((cy & 1u) << 2) | (z & 2u) | ((cy & 2u) >> 1);
    return (float(threshold) + 0.5) * (1.0 / 8.0) - 1.0;
}

// Port-only: a stop table's color at a progress along the gradient (Shaders.StopTableColor).
vec4 stop_table_color(uint first, uint count, float progress) {
    if (progress <= gradient_stops[first * 2u + 1u].x) {
        return gradient_stops[first * 2u];
    }
    uint last = first + count - 1u;
    if (progress >= gradient_stops[last * 2u + 1u].x) {
        return gradient_stops[last * 2u];
    }
    uint i = first + 1u;
    while (i < last && progress >= gradient_stops[i * 2u + 1u].x) {
        i++;
    }
    float start = gradient_stops[(i - 1u) * 2u + 1u].x;
    float end = gradient_stops[i * 2u + 1u].x;
    float t = end > start ? (progress - start) / (end - start) : 1.0;
    return mix_premultiplied(gradient_stops[(i - 1u) * 2u], gradient_stops[i * 2u], t);
}

vec4 dithered(vec4 color, uint color_space, vec2 position) {
    if (color_space == 1u) {
        color = linear_to_srgb(oklab_to_linear(color));
    }
    float dither = dither_offset(position);
    return color + vec4(dither / 255.0, dither / 255.0, dither / 255.0, dither * 1.5 / 255.0);
}

// stops: first stop and stop count of a port-only stop table (count 0: none). A radial gradient's params are its
// center and radii in device pixels.
vec4 background_color(vec4 color0, vec4 color1, vec4 params, uint tag, uint color_space, vec4 bounds, vec2 position, uvec2 stops) {
    vec4 color = color0;
    if (stops.y > 0u) {
        // Port-only repetition, units and tile (GpuConvert.AppendGradientStops, GradientStops.MapToTile/StopProgress).
        vec4 g0 = gradient_stops[stops.x * 2u + 1u];
        vec4 g1 = gradient_stops[(stops.x + 1u) * 2u + 1u];
        uint gflags = uint(g0.y);
        float scale = g0.z;
        vec2 local = position;
        vec4 area = bounds;
        uint repeat_mode = gflags >> 2;
        if (repeat_mode != 0u) {
            area = vec4(g0.w, g1.y, g1.z, g1.w);
            vec2 cell = floor((position - area.xy) / area.zw);
            bool repeat_x = repeat_mode == 1u || repeat_mode == 2u;
            bool repeat_y = repeat_mode == 1u || repeat_mode == 3u;
            if ((!repeat_x && cell.x != 0.0) || (!repeat_y && cell.y != 0.0)) {
                return vec4(0.0);
            }
            local = position - cell * area.zw;
        }
        float progress;
        float line_length;
        if (tag == BG_CONIC_GRADIENT) {
            // Port-only (Background.ConicProgress): clockwise from params.z degrees, 0 up, around params.xy.
            float degrees = atan(local.x - params.x, params.y - local.y) * (180.0 / PI);
            float t = (degrees - params.z) / 360.0;
            progress = t - floor(t);
            line_length = 1.0;
        } else if (tag == BG_RADIAL_GRADIENT) {
            progress = length((local - params.xy) / params.zw);
            line_length = params.z;
        } else {
            float radians = (fmod_t(params.x, 360.0) - 90.0) * (PI / 180.0);
            vec2 direction = vec2(cos(radians), sin(radians));
            float extent = dot(abs(direction), area.zw);
            progress = extent > 0.0 ? 0.5 + dot(local - (area.xy + area.zw * 0.5), direction) / extent : 0.0;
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
        float radians = (fmod_t(params.x, 360.0) - 90.0) * (PI / 180.0);
        vec2 direction = vec2(cos(radians), sin(radians));
        vec2 size = bounds.zw;
        float extent = dot(abs(direction), size);
        float t = 0.0;
        if (extent > 0.0) {
            vec2 center = bounds.xy + size * 0.5;
            float progress = 0.5 + dot(position - center, direction) / extent;
            float start = params.y;
            float end = params.z;
            t = end > start ? saturate((progress - start) / (end - start)) : (progress >= start ? 1.0 : 0.0);
        }
        color = mix(color0, color1, t);
        if (color_space == 1u) {
            color = linear_to_srgb(oklab_to_linear(color));
        }
        float dither = dither_offset(position);
        return color + vec4(dither / 255.0, dither / 255.0, dither / 255.0, dither * 1.5 / 255.0);
    }
    if (tag == BG_PATTERN_SLASH) {
        // Decoded on the CPU (GpuStructs.BackgroundParams): period, threshold, stripe direction.
        float period = params.x;
        float threshold = params.y;
        float pattern = fmod_exact(dot(position - bounds.xy, params.zw), period);
        float distance = min(pattern, period - pattern) - threshold;
        return vec4(color.rgb, color.a * saturate(0.5 - distance));
    }
    if (tag == BG_CHECKERBOARD) {
        float cell = params.x;
        float xi = floor((position.x - bounds.x) / cell);
        float yi = floor((position.y - bounds.y) / cell);
        return vec4(color.rgb, color.a * saturate(fmod_t(xi + yi, 2.0)));
    }
    return color;
}
