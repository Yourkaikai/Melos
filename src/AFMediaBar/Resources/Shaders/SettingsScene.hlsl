// Melos settings background based on the GradFlow 0.4.0 silk kernel.
// Meer Bahadin, MIT. See GradFlow-LICENSE.txt.
float Phase : register(c0);

float4 main(float2 input : TEXCOORD) : COLOR {
    const float3 charcoal = float3(12, 19, 34) / 255.0;
    const float3 slate = float3(41, 70, 94) / 255.0;
    const float3 steel = float3(116, 146, 166) / 255.0;
    const float scale = 1.4;
    const float dampening = 1.0 / (1.0 + scale * 0.1);

    float2 uv = float2(input.x, 1.0 - input.y);
    float2 centered = (uv * 2.0 - 1.0) * scale;
    float d = -Phase * 0.5;
    float a = 0.0;
    [loop] for (int i = 0; i < 8; ++i) {
        a += cos(i - d - a * centered.x) * dampening;
        d += sin(centered.y * i + a) * dampening;
    }

    d += Phase * 0.5;
    float patternsX = cos(centered.x * d + a) * 0.5 + 0.5;
    float patternsY = cos(centered.y * a + d) * 0.5 + 0.5;
    float patternsZ = cos((centered.x + centered.y) * (d + a) * 0.5) * 0.5 + 0.5;
    float3 color = lerp(lerp(slate, charcoal, patternsX),
        lerp(charcoal, steel, patternsY * patternsY * patternsY), patternsZ);
    color = lerp(color, lerp(steel, slate, patternsZ), patternsX * 0.26);

    float3 silk = float3(cos(centered * float2(d, a)) * 0.6 + 0.4, cos(a + d) * 0.5 + 0.5);
    silk = cos(silk * cos(float3(d, a, 2.5)) * 0.5 + 0.5);
    color = lerp(color, silk * color, 0.15);

    float horizontalLight = 0.60 + 0.4 * smoothstep(0.10, 0.34, uv.x);
    float verticalLight = 0.55 + 0.45 * smoothstep(0.16, 0.92, uv.y);
    return float4(lerp(charcoal, color, horizontalLight * verticalLight), 1.0);
}
