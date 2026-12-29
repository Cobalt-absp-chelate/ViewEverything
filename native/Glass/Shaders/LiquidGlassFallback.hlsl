// Compact WPF software-renderer path, based on the same meniscus geometry.
// See ../LICENSE.webgl-apple-liquid-glass.

sampler2D scene : register(s0);
float4 frame : register(c0);
float clarity : register(c1);

float4 Glass(float2 uv : TEXCOORD0) : COLOR0
{
    float2 halfSize = frame.xy * 0.5 - frame.ww;
    float2 position = (uv - 0.5) * frame.xy;
    float2 q = abs(position) - halfSize + frame.zz;
    float2 m = max(q, 0.0);
    float distance = length(m) + min(max(q.x, q.y), 0.0) - frame.z;
    float alpha = saturate(0.5 - distance);
    float bevel = clamp(min(halfSize.x, halfSize.y) * 0.5, 4.0, 15.0);
    float rim = saturate(1.0 + distance / bevel);
    float2 sides = q.x > q.y ? float2(1, 0) : float2(0, 1);
    float2 outward = normalize(m + sides * 0.005) * sign(position);
    float2 bend = outward * (rim * rim * (1.2 - 0.45 * rim) * bevel * (0.6 + clarity)) / frame.xy;
    float4 color = tex2D(scene, saturate(uv + bend));
    float3 glass = lerp(color.rgb, float3(0.985, 0.988, 0.994), 0.72 - 0.63 * clarity);
    glass += float3(0.08, 0.10, 0.12) * (1.0 - color.a);
    float rimLight = saturate(1.0 - abs(distance + 1.35) * 0.6);
    float direction = saturate(dot(outward, float2(-0.55, -0.83))) * 0.71 + 0.19;
    glass = lerp(glass, float3(0.97, 0.99, 1.0), rimLight * direction);
    return float4(saturate(glass) * alpha, alpha);
}
