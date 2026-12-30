// fxc /T ps_2_0 /E main /Fo SettingsStrip.ps SettingsStrip.hlsl
// Coordinates are in device-independent units. The strip, preview and undo
// share one distance field, so even a partial join has no interior outlines.
sampler2D frost : register(s0);
float2 size : register(c0);
float2 centers : register(c1);
float leftJoin : register(c2);
float rightJoin : register(c3);
float2 texel : register(c4);

float4 main(float2 uv : TEXCOORD) : COLOR
{
    float r = 0.5 * size.y;
    float2 p = (uv - float2(0, 0.5)) * size;
    float x = p.x - clamp(p.x, r, centers.x);
    float h = p.x - centers.y;
    float edge = h < 0 ? x : p.x - (size.x - r);
    // Interpolate the normal with the same weights as the smooth minimum.
    // Otherwise the highlight would break at the midpoint of a join.
    float k = 0.5 + 29 * saturate(h < 0 ? leftJoin : rightJoin);
    float a = length(float2(edge, p.y));
    float b = length(float2(h, p.y));
    float w = saturate(0.5 + 0.5 * (a - b) / k);
    float depth = r - lerp(a, b, w) + k * w * (1 - w);

    // Fold the sample inward most at the rim. Keep the centre legible.
    float bend = saturate(1 - depth * 0.12);
    float2 dir = float2(lerp(edge, h, w), p.y);
    float4 pane = tex2D(frost, uv - dir * (0.31 * bend * bend) * texel);
    float rim = saturate(1 - abs(depth - 0.72) * 0.82);
    float sky = dot(dir, float2(-0.032, -0.0385));
    float shine = (0.025 + 0.19 * sky * sky) * rim * rim;
    pane.rgb *= 1 - 0.055 * bend * (1 - bend);
    pane.rgb += shine * pane.a;
    return min(pane, pane.a) * saturate(depth + 0.25);
}
