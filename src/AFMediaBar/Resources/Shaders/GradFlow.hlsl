// Native adaptation of GradFlow 0.4.0, Meer Bahadin, MIT.
// Source: meerbahadin/gradflow@756e55df1025b66e3fe3c72215cd249bda2ffc13/src/core/shader.ts
// Full notice: GradFlow-LICENSE.txt. WPF coordinates are top-down; original GLSL is bottom-up.
float3 Color1 : register(c0);
float3 Color2 : register(c1);
float3 Color3 : register(c2);
float Time : register(c3);
// aspect, scale, capsule, corner radius in relative y units
float4 Layout : register(c4);
float Strength : register(c5);
float3 Pointer : register(c6);
float Noise : register(c7);

float S(float a, float b, float x) { float t = saturate((x-a)/(b-a)); return t*t*(3-2*t); }
float2 hash(float2 p) {
    p = float2(dot(p,float2(2127.1,81.17)),dot(p,float2(1269.5,283.37)));
    return frac(sin(p)*43758.5453);
}
float advancedNoise(float2 p) {
    float2 i=floor(p), f=frac(p), u=f*f*(3-2*f);
    return .5+.5*lerp(lerp(dot(-1+2*hash(i),f),dot(-1+2*hash(i+float2(1,0)),f-float2(1,0)),u.x),
        lerp(dot(-1+2*hash(i+float2(0,1)),f-float2(0,1)),dot(-1+2*hash(i+1),f-1),u.x),u.y);
}
float fbm(float2 p) {
    float value=0, amplitude=.5;
    [loop] for(int n=0;n<4;n++) { value+=amplitude*advancedNoise(p); p*=2; amplitude*=.5; }
    return value;
}
float3 aurora(float2 uv) {
    float t=Time*.4;
    float curve=fbm(float2(uv.x*2*Layout.y+t*.5,t*.3))-.5;
    float y=uv.y+curve*.5;
    float band=S(.15,.55,y)*S(1.05,.6,y);
    float shimmer=fbm(float2(uv.x*5*Layout.y-t*.8,y*3+t*.5));
    float intensity=band*(.5+.9*shimmer);
    float3 sky=lerp(Color2,Color2*.35,uv.y);
    float3 curtain=lerp(Color1,Color3,saturate(y+(shimmer-.5)*.6));
    return saturate(sky+curtain*intensity);
}
float3 caustics(float2 uv) {
    float2 p=(uv-.5)*float2(Layout.z>.5?min(Layout.x,3.1):Layout.x,1)*6.28318530718*.55*Layout.y-250;
    float2 i=p;
    float t=Time*.6, c=1;
    [loop] for(int n=0;n<5;n++) {
        float tt=t*(1-3.5/(n+1));
        i=p+float2(cos(tt-i.x)+sin(tt+i.y),sin(tt-i.y)+cos(tt+i.x));
        float2 divisor=max(abs(float2(sin(i.x+tt),cos(i.y+tt))),.00001);
        c+=1/max(length(p*.005/divisor),.00001);
    }
    c=1.17-pow(c/5,1.4);
    float light=pow(abs(c),8);
    float3 color=lerp(Color2,Color1,saturate(light*1.4+uv.y*.3));
    return saturate(lerp(color,Color3,saturate(light*light*1.3)));
}
float4 main(float2 input:TEXCOORD):COLOR {
    float2 uv=float2(input.x,1-input.y);
    if(Pointer.z>.001) {
        float2 d=uv-Pointer.xy; d.x*=Layout.x;
        float lens=exp(-dot(d,d)*7)*Pointer.z;
        uv-=(uv-Pointer.xy)*lens*.4;
    }
    // The capsule shows a shallow panoramic slice of the same material, avoiding compressed tiny waves.
    if(Layout.z>.5) { uv.y=.34+uv.y*.36; }
#ifdef CAUSTICS
    float3 light=caustics(uv);
#else
    float3 light=aurora(uv);
#endif
    // Separate luminous material from reading space. Bound every text-region channel for stable contrast.
    float reading=S(.19,.35,input.x);
    float footer=S(.70,.83,input.y);
    float gain=lerp(.62,.32,reading)*lerp(1,.72,footer);
    if(Layout.z>.5) gain=.25;
    light=lerp(Color2,light,gain*(.75+.25*saturate(Strength)));
    light=min(light,min(lerp(.46,.23,reading),lerp(.46,.235,footer)));
    if(Layout.z>.5) light=min(light,.235);
    if(Noise>.001) {
        float grain=frac(sin(dot(float2(input.x,1-input.y)*200+Time*.1,float2(12.9898,78.233)))*43758.5453);
        light*=1-Noise*.4+Noise*grain*.4;
    }
    // Exact rounded clipping in the shader also prevents full rectangular intermediate surfaces.
    float2 halfSize=float2(Layout.x,1)*.5;
    float r=min(Layout.w,min(halfSize.x,halfSize.y));
    float2 q=abs((input-.5)*float2(Layout.x,1))-(halfSize-r);
    float distance=length(max(q,0))+min(max(q.x,q.y),0)-r;
    float alpha=1-S(-.002,.002,distance);
    return float4(light*alpha,alpha);
}
