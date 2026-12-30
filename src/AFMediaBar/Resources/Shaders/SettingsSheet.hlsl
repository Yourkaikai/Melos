// fxc /T ps_2_0 /E main /Fo SettingsSheet.ps SettingsSheet.hlsl
// Input is the padded, prefiltered page on the current canvas, clipped to
// the menu bounds. Foreground labels and switches are drawn separately.
sampler2D page : register(s0);
float2 size : register(c0);
float radius : register(c1);
float light : register(c2);

float4 main(float2 uv : TEXCOORD) : COLOR
{
    float2 p = (uv - 0.5) * size;
    float2 q = max(abs(p) - (size * 0.5 - radius), 0);
    float invLength = rsqrt(max(dot(q, q), 0.0001));
    float2 normal = q * invLength * sign(p);
    float depth = radius - dot(q, q) * invLength;

    // An inward ray at the lip, with a flat centre and no dark inner ring.
    float slope = saturate(1.0 - depth / 15.0);
    float bend = slope * slope * (1.8 - 0.8 * slope);
    float3 scene = tex2D(page, uv - normal * (9.0 * bend / size)).rgb;

    // Compress the brightest transmitted patches before placing white type.
    // In light mode absorb dark details through a thin, milky surface.
    float3 ink = abs(scene - light);
    float luma = dot(ink, float3(0.22, 0.70, 0.08));
    float3 tone = (ink * 1.045) / (1.0 + 3.55 * luma);
    // Match the blue-grey silk even over neutral player previews. Keep
    // local light and hue, compressing white text behind the sheet.
    float detail = smoothstep(0.070, 0.26, luma);
    float3 night = float3(0.162, 0.197, 0.250) + tone * (0.42 + 0.50 * detail);
    float3 day = float3(0.979, 0.987, 0.999) - tone * float3(0.72, 0.70, 0.64);
    float3 glass = lerp(night, day, light);

    float sky = dot(normal, float2(-0.53, -0.85));
    float rim = saturate(1.0 - depth * 0.55);
    float glint = (0.026 + 0.135 * sky * sky) * rim * rim;
    return float4(saturate(glass + glint + bend * 0.014), 1);
}
