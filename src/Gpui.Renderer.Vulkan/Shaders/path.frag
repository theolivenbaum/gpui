#version 450
#extension GL_GOOGLE_include_directive : require
#include "common.glsl"

layout(location = 0) flat in uint v_instance;
layout(location = 0) out vec4 out_color;

// ∫ clamp(t, 0, 1) dt.
float ramp_integral(float t) {
    return t <= 0.0 ? 0.0 : (t < 1.0 ? 0.5 * t * t : t - 0.5);
}

// Exact signed area of the pixel [pixel, pixel + 1]² that lies right of the edge a→b, weighted by
// the edge's vertical extent within the pixel row. Summed over a path's closed contours this is
// the winding coverage the software renderer accumulates (font-rs signed-area accumulation).
float edge_coverage(vec2 a, vec2 b, vec2 pixel) {
    if (a.y == b.y) {
        return 0.0;
    }
    float dir = 1.0;
    if (a.y > b.y) {
        vec2 t = a; a = b; b = t;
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

void main() {
    Path path = paths[v_instance];
    vec2 p = gl_FragCoord.xy;
    vec2 pixel = floor(p);
    float winding = 0.0;
    // Only the edges of this pixel's row band (PathBinning): coverage depends on its row alone.
    if (path.bands.y > 0u) {
        int band = clamp(int(pixel.y - float(path.bands.z)) / int(path.bands.w), 0, int(path.bands.y) - 1);
        uvec2 run = path_bands[path.bands.x + uint(band)];
        uint end = run.x + run.y;
        for (uint i = run.x; i < end; i++) {
            vec4 edge = path_edges[i];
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
    vec4 color = path.flags.x == BG_SOLID
        ? path.color0
        : background_color(path.color0, path.color1, path.bg_params, path.flags.x, path.flags.y, path.bounds, p, path.extra.yz);
    out_color = premultiplied(color, coverage * mask_coverage(path.clip, pixel));
}
