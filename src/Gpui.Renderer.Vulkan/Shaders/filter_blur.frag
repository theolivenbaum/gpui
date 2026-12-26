#version 450
#extension GL_GOOGLE_include_directive : require
#include "filter_common.glsl"
#include "filter_pixel.glsl"

layout(location = 0) out vec4 out_color;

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

// One pass of Filters.Blur: params = (first weight, radius, bit 0 horizontal | bit 1 mirror).
void main() {
    ivec2 p = ivec2(gl_FragCoord.xy) + pc.src_delta;
    int radius = int(pc.params.y);
    bool horizontal = (pc.params.z & 1u) != 0u;
    bool mirror = (pc.params.z & 2u) != 0u;
    int lo = horizontal ? pc.src_bounds.x : pc.src_bounds.y;
    int n = horizontal ? pc.src_bounds.z - pc.src_bounds.x : pc.src_bounds.w - pc.src_bounds.y;
    int at = (horizontal ? p.x : p.y) - lo;
    vec4 acc = vec4(0.0);
    for (int k = -radius; k <= radius; k++) {
        int s = edge_index(at + k, n, mirror);
        if (s < 0) {
            continue;
        }
        ivec2 q = horizontal ? ivec2(lo + s, p.y) : ivec2(p.x, lo + s);
        acc += vec4(fetch(q)) * filter_params[pc.params.x + uint(k + radius)];
    }
    out_color = to_output(pack_channels(acc));
}
