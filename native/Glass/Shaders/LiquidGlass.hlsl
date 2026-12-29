// Adapted from Oliver Nemo's webgl-apple-liquid-glass, MIT.
// See ../LICENSE.webgl-apple-liquid-glass.

sampler2D scene : register(s0);
float4 frame : register(c0);   // padded width, padded height, corner radius, padding in DIPs
float clarityControl : register(c1);
float3 pointerLight : register(c2); // pointer x/y and strength

static const float3 Luminance = float3(0.2126, 0.7152, 0.0722);

float2 RayOffset(float3 normal, float index, float path)
{
    float3 ray = refract(float3(0, 0, -1), normal, 1.0 / index);
    return ray.xy * (path / max(-ray.z, 0.25));
}

float2 LimitOffset(float2 offset, float limit)
{
    return offset / (1.0 + 0.30 * dot(offset, offset) / (limit * limit));
}

float3 Backdrop(float2 uv)
{
    float4 color = tex2D(scene, saturate(uv));
    return color.rgb + float3(0.88, 0.93, 0.98) * (1.0 - color.a);
}

float4 Glass(float2 uv : TEXCOORD0) : COLOR0
{
    float2 halfSize = frame.xy * 0.5 - frame.ww;
    float2 position = (uv - 0.5) * frame.xy;
    float shortSide = 2.0 * min(halfSize.x, halfSize.y);
    float radius = max(0.1, min(frame.z, shortSide * 0.5));

    // L3 corners have a smooth tangent. Capsules keep a round, invariant cap.
    float2 q = abs(position) - halfSize + radius;
    float2 m = max(q, 0.0);
    float isSquircle = 1.0 - smoothstep(0.45, 0.49, radius / shortSide);
    float ellipse = length(m);
    float squircle = pow(max(dot(m * m, m), 1e-6), 1.0 / 3.0);
    float distance = min(max(q.x, q.y), 0.0) + lerp(ellipse, squircle, isSquircle) - radius;

    float silhouette = saturate(0.5 - distance);
    if (silhouette <= 0.001)
        return float4(0, 0, 0, 0);

    float2 side = q.x > q.y ? float2(1, 0) : float2(0, 1);
    float2 rounded = lerp(m, m * m / radius, isSquircle);
    float2 gradient = normalize((ellipse > 0.001 ? rounded : side) + 1e-6) * sign(position);

    // Circular meniscus and projected Snell ray, ported from the GLSL shader.
    float bevel = clamp(shortSide * 0.24, 4.0, 17.0);
    float height = 1.1 * bevel;
    float t = saturate(-distance / bevel);
    float inverse = 1.0 - t;
    float elevation = sqrt(max(1.0 - inverse * inverse, 0.0));
    float slope = (height / bevel) * inverse / max(elevation, 0.105);
    float3 normal = normalize(float3(-gradient * slope, 1.0));
    float clarity = saturate(clarityControl);
    float path = height * lerp(0.26, 1.0, elevation) * lerp(1.35, 2.65, clarity);
    float dispersion = lerp(0.028, 0.075, clarity) * inverse;
    float limit = max(6.0, bevel * 1.15);
    float2 inverseFrame = 1.0 / frame.xy;
    float2 centerUv = uv + LimitOffset(RayOffset(normal, 1.52, path), limit) * inverseFrame;
    float2 redUv = uv + LimitOffset(RayOffset(normal, 1.52 - dispersion, path), limit) * inverseFrame;
    float2 blueUv = uv + LimitOffset(RayOffset(normal, 1.52 + dispersion, path), limit) * inverseFrame;
    float3 center = Backdrop(centerUv);
    float3 sharp = float3(Backdrop(redUv).r, center.g, Backdrop(blueUv).b);

    // Fixed tap count and a sharp rim over softer scattering in the body.
    // Upstream FS_GLASS uses a sharper meniscus and a frostier interior.
    // WPF gives us a locally blurred sampler rather than a mip pyramid.
    float opticalRadius = lerp(1.1, lerp(11.0, 4.0, clarity), smoothstep(0.0, 0.85, t));
    float2 spread = opticalRadius * inverseFrame;
    float3 inner = (
        Backdrop(centerUv + float2(-0.22, -0.43) * spread) +
        Backdrop(centerUv + float2( 0.43, -0.22) * spread) +
        Backdrop(centerUv + float2( 0.22,  0.43) * spread) +
        Backdrop(centerUv + float2(-0.43,  0.22) * spread)) * 0.13;
    float3 outer = (
        Backdrop(centerUv + float2(-0.95, -0.65) * spread) +
        Backdrop(centerUv + float2( 0.65, -0.95) * spread) +
        Backdrop(centerUv + float2( 0.95,  0.65) * spread) +
        Backdrop(centerUv + float2(-0.65,  0.95) * spread)) * 0.075;
    float3 soft = inner + outer + center * 0.18;
    float3 color = lerp(sharp, soft, (1.0 - clarity * 0.76) * smoothstep(0.0, 0.88, t));
    float lightness = dot(soft, Luminance);
    color = lerp(dot(color, Luminance).xxx, color, 1.13);

    // A brighter veil over darker surroundings keeps app labels legible.
    float veil = lerp(0.70, 0.16, clarity) + (1.0 - lightness) * 0.30;
    color = lerp(color, float3(0.985, 0.988, 0.994), veil);

    // Schlick Fresnel, opposing specular lobes, and a crisp inner reflection.
    float fresnel = 0.04 + 0.96 * pow(1.0 - normal.z, 5.0);
    float2 probe = max(1.35 * bevel, 12.0) * inverseFrame;
    float3 surrounding = (Backdrop(uv + float2(probe.x, 0)) + Backdrop(uv - float2(probe.x, 0))
        + Backdrop(uv + float2(0, probe.y)) + Backdrop(uv - float2(0, probe.y))) * 0.25;
    float3 environment = lerp(Backdrop(uv + gradient * (0.66 * bevel) * inverseFrame), surrounding, 0.46);
    color = lerp(color, environment, fresnel * (0.12 + lightness * 0.16));
    float2 light = normalize(float2(0.58, 0.82) - pointerLight.xy * (0.32 * pointerLight.z));
    float key = pow(max(dot(normal, normalize(float3(light, 0.62))), 0.0), 18.0);
    float fill = pow(max(dot(normal, normalize(float3(-light, 0.52))), 0.0), 13.0) * 0.26;
    float band = smoothstep(0.015, 0.105, t) * (1.0 - smoothstep(0.40, 0.72, t));
    float3 specularColor = lerp(float3(1, 1, 1), environment / max(dot(environment, Luminance), 0.32), 0.13);
    color += (key + fill) * band * specularColor * lerp(0.33, 0.69, clarity);
    float contour = 1.0 - smoothstep(0.0, 1.05, abs(distance + 0.62));
    color *= 1.0 - contour * (0.055 + 0.10 * clarity);
    float reflectionLine = 1.0 - smoothstep(0.0, 1.52, abs(distance + 1.7));
    float lit = 0.20 + 0.63 * max(dot(gradient, -light), 0.0) + 0.16 * max(dot(gradient, light), 0.0);
    color = lerp(color, float3(0.97, 0.99, 1.0), reflectionLine * lit * (0.44 + 0.22 * clarity));

    return float4(saturate(color) * silhouette, silhouette);
}
