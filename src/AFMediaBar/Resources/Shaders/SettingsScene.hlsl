// Melos settings background based on the GradFlow 0.4.0 silk kernel.
// Meer Bahadin, MIT. See GradFlow-LICENSE.txt. Match SettingsScene.SampleSilk.
float Phase : register(c0);
float3 shade : register(c1);
float3 blue : register(c2);
float3 pearl : register(c3);
float3 horizon : register(c4);

float4 main(float2 input : TEXCOORD) : COLOR {
    const float scale = 2.0;
    const float dampening = 1.0 / (1.0 + scale * 0.1);

    float2 uv = float2(input.x, 1.0 - input.y);
    float2 delta = uv * 2.0 - 1.0;
    float2 centered = float2(dot(delta, float2(0.94, -0.36)) * 0.80 + 0.11,
                             dot(delta, float2(0.36, 0.94)) * 0.69 - 0.06);
    float d = -Phase * 0.5;
    float a = 0.0;
    [loop] for (int i = 0; i < 8; ++i) {
        a += cos(i - d - a * centered.x) * dampening;
        d += sin(centered.y * i + a) * dampening;
    }

    d += Phase * 0.5;
    float px = cos(centered.x * d + a) * 0.5 + 0.5;
    float py = cos(centered.y * a + d) * 0.5 + 0.5;
    float pz = cos((centered.x + centered.y) * (d + a) * 0.5) * 0.5 + 0.5;
    float3 color = lerp(lerp(blue, shade, px), lerp(shade, pearl, py * py), pz);
    color = lerp(color, lerp(pearl, blue, pz), px * 0.21);
    float falloff = (0.33 + 0.67 * smoothstep(0.12, 0.80, uv.y))
        * (0.95 + 0.05 * smoothstep(0.0, 0.64, uv.x));
    return float4(lerp(horizon, color, falloff), 1.0);
}
