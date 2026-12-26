#version 450
#extension GL_GOOGLE_include_directive : require
#include "common.glsl"

// Rust's vs_opaque_quad: the pixels an opaque rectangle covers fully, front to back (instance 0 is the last quad), at
// the quad's depth. A pixel is covered fully when its square is inside the bounds and inside the content mask: there
// quad.frag outputs the color at full coverage. Other quads collapse to an empty rectangle.
layout(location = 0) flat out vec4 v_color;

void main() {
    uint index = globals.quad_count - 1u - uint(gl_InstanceIndex);
    Quad quad = quads[index];
    vec2 lo = vec2(0.0);
    vec2 hi = vec2(0.0);
    if (is_opaque_rectangle(quad)) {
        lo = max(max(ceil(quad.bounds.xy), ceil(quad.clip.xy)), vec2(0.0));
        hi = min(min(floor(quad.bounds.xy + quad.bounds.zw), floor(quad.clip.xy + quad.clip.zw)), globals.viewport);
        hi = max(hi, lo);
    }
    gl_Position = rect_vertex(vec4(lo, hi));
    gl_Position.z = quad_depth(index);
    v_color = premultiplied(quad.color0, 1.0);
}
