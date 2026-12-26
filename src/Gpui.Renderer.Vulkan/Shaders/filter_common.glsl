// Port-only: shared declarations of the filter passes (CSS filter and backdrop-filter), which run over offscreen
// images with the software renderer's arithmetic (src/Gpui.Renderer.Software/Filters.cs).

layout(push_constant) uniform FilterPush {
    vec4 dst_rect;      // the pixels written: origin.xy, size.zw (destination image pixels)
    vec2 dst_size;      // the destination image's size
    ivec2 src_delta;    // source texel = destination pixel + src_delta
    ivec4 src_bounds;   // the source rectangle: x0, y0, x1, y1 (blur edges, drop shadow coverage)
    uvec4 params;       // per pass: first float in filter_params, count (radius, matrices), flags, unused
    vec4 color;         // drop shadow color (straight alpha)
} pc;

// Gaussian weights and color matrices (FilterPasses fills it per frame).
layout(std430, set = 0, binding = 9) readonly buffer FilterParams { float filter_params[]; };

layout(set = 1, binding = 0) uniform sampler2D source;
