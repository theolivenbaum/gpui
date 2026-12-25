// Port-only: premultiplied 8-bit pixels as the software renderer stores them.

uvec4 fetch(ivec2 p) {
    return uvec4(round(texelFetch(source, p, 0) * 255.0));
}

vec4 to_output(uvec4 c) {
    return vec4(c) / 255.0;
}

// Filters.Pack: rounds accumulated channels, colors no larger than alpha.
uvec4 pack_channels(vec4 acc) {
    uint a = uint(clamp(int(acc.a + 0.5), 0, 255));
    uvec4 c = uvec4(clamp(ivec3(acc.rgb + 0.5), ivec3(0), ivec3(255)), a);
    return uvec4(min(c.rgb, uvec3(a)), a);
}
