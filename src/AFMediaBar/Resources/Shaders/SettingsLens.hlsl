// fxc /T ps_2_0 /E main /Fo SettingsLens.ps SettingsLens.hlsl
// The input is a patch of the shared window light, never a desktop or a control.
sampler2D light : register(s0);
float2 size : register(c0);
float radius : register(c1);

float4 main(float2 uv : TEXCOORD) : COLOR
{
    float2 p = (uv - 0.5) * size;
    float2 side = max(abs(p) - (size * 0.5 - radius), 0);
    float inv = rsqrt(max(dot(side, side), 0.0001));
    float2 normal = side * inv * sign(p);
    float depth = radius - dot(side, side) * inv;

    // A thin rolled edge gathers light from the inside. Smoothly return to a
    // flat centre, and keep the highlight directional along the four corners.
    float bevel = saturate(1 - depth / min(8.0, radius));
    float bend = bevel * bevel * (3 - 2 * bevel);
    float2 sampleUv = uv - normal * (bend * 6.2 / size);
    float4 patch = tex2D(light, sampleUv);
    float sky = dot(normal, float2(-0.62, -0.78));
    float rim = saturate(1.0 - abs(depth - 1.1) * 0.58);
    float glint = (0.023 + 0.115 * sky * sky) * rim * rim;
    float valley = bevel * (1 - bevel);
    patch.rgb *= 1.0 - valley * 0.09;
    patch.rgb += (glint + bend * (0.029 + 0.023 * sky)) * patch.a;
    return min(patch, patch.a);
}
