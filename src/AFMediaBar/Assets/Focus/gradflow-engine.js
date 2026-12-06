// Full GradFlow 0.4.0 WebGL engine ported from Mercury AI Assistant (22 official presets + 20 shader types)
// with native 1400ms noise-front morphing and bidirectional lyric-reactive optical coupling.
// GradFlow shader code Copyright (c) Meer Bahadin (MIT license in gradflow-NOTICE.txt).
(() => {
  'use strict';

  const TYPE_NUMBER = {
    linear: 0, conic: 1, animated: 2, wave: 3, silk: 4, smoke: 5, stripe: 6,
    mesh: 7, aurora: 8, eclipse: 9, caustics: 10, nebula: 11, rays: 12, topo: 13,
    glass: 14, fold: 15, halftone: 16, prism: 17, dunes: 18, horizon: 19,
  };

  const VERTEX_SOURCE = `
    attribute vec2 position;
    varying vec2 vUv;
    void main() {
      vUv = position * 0.5 + 0.5;
      gl_Position = vec4(position, 0.0, 1.0);
    }
  `;

  const FRAGMENT_SOURCE = `
    #ifdef GL_FRAGMENT_PRECISION_HIGH
      precision highp float;
    #else
      precision mediump float;
    #endif

    uniform float u_time;
    uniform float u_time2;
    uniform vec3 u_color1;
    uniform vec3 u_color2;
    uniform vec3 u_color3;
    uniform float u_scale;
    uniform int u_type;
    uniform int u_prevType;
    uniform float u_mix;
    uniform float u_noise;
    uniform vec2 u_resolution;
    uniform vec3 u_pointer;
    // Bidirectional lyric coupling uniforms:
    // u_lyricBand: xy = center UV, z = half-width UV, w = active phrase presence [0..1]
    // u_wordFocus: xy = active sweeping character UV, z = syllable harmonic pulse [0..1]
    // u_pocket:    rgb = subtle calming atmosphere tint, a = calibrated glare attenuation
    uniform vec4 u_lyricBand;
    uniform vec3 u_wordFocus;
    uniform vec4 u_pocket;

    varying vec2 vUv;

    #define PI 3.14159265359
    #define TAU 6.28318530718
    #define S(a,b,t) smoothstep(a,b,t)

    float noise(vec2 st) {
      return fract(sin(dot(st, vec2(12.9898, 78.233))) * 43758.5453);
    }

    mat2 Rot(float a) {
      float s = sin(a);
      float c = cos(a);
      return mat2(c, -s, s, c);
    }

    vec2 hash(vec2 p) {
      p = vec2(dot(p, vec2(2127.1, 81.17)), dot(p, vec2(1269.5, 283.37)));
      return fract(sin(p) * 43758.5453);
    }

    float advancedNoise(in vec2 p) {
      vec2 i = floor(p);
      vec2 f = fract(p);
      vec2 u = f * f * (3.0 - 2.0 * f);
      float n = mix(
        mix(dot(-1.0 + 2.0 * hash(i + vec2(0.0, 0.0)), f - vec2(0.0, 0.0)),
            dot(-1.0 + 2.0 * hash(i + vec2(1.0, 0.0)), f - vec2(1.0, 0.0)), u.x),
        mix(dot(-1.0 + 2.0 * hash(i + vec2(0.0, 1.0)), f - vec2(0.0, 1.0)),
            dot(-1.0 + 2.0 * hash(i + vec2(1.0, 1.0)), f - vec2(1.0, 1.0)), u.x),
        u.y
      );
      return 0.5 + 0.5 * n;
    }

    float fbm(vec2 p) {
      float value = 0.0;
      float amplitude = 0.5;
      for (int i = 0; i < 4; i++) {
        value += amplitude * advancedNoise(p);
        p *= 2.0;
        amplitude *= 0.5;
      }
      return value;
    }

    float hash21(vec2 p) {
      p = fract(p * vec2(123.34, 456.21));
      p += dot(p, p + 45.32);
      return fract(p.x * p.y);
    }

    float vnoise(vec2 p) {
      vec2 i = floor(p);
      vec2 f = fract(p);
      f = f * f * (3.0 - 2.0 * f);
      return mix(
        mix(hash21(i), hash21(i + vec2(1.0, 0.0)), f.x),
        mix(hash21(i + vec2(0.0, 1.0)), hash21(i + vec2(1.0, 1.0)), f.x),
        f.y
      );
    }

    float vfbm(vec2 p) {
      const mat2 m = mat2(0.8, 0.6, -0.6, 0.8);
      float f = 0.0;
      float a = 0.5;
      for (int i = 0; i < 5; i++) {
        f += a * vnoise(p);
        p = m * p * 2.03 + vec2(1.7, 9.2);
        a *= 0.5;
      }
      return f / 0.96875;
    }

    float vfbm3(vec2 p) {
      const mat2 m = mat2(0.8, 0.6, -0.6, 0.8);
      float f = 0.5 * vnoise(p);
      p = m * p * 2.03 + vec2(1.7, 9.2);
      f += 0.25 * vnoise(p);
      p = m * p * 2.03 + vec2(1.7, 9.2);
      f += 0.125 * vnoise(p);
      return f / 0.875;
    }

    vec2 centered(vec2 uv) {
      vec2 p = uv - 0.5;
      p.x *= u_resolution.x / max(u_resolution.y, 1.0);
      return p;
    }

    vec3 linearGradient(vec2 uv, float time) {
      float t = (uv.y * u_scale) + sin(uv.x * PI + time) * 0.1;
      t = clamp(t, 0.0, 1.0);
      return t < 0.5
        ? mix(u_color1, u_color2, t * 2.0)
        : mix(u_color2, u_color3, (t - 0.5) * 2.0);
    }

    vec3 conicGradient(vec2 uv, float time) {
      vec2 center = vec2(0.5);
      vec2 pos = uv - center;
      float angle = atan(pos.y, pos.x);
      float normalizedAngle = (angle + PI) / (2.0 * PI);
      float smoothT = fract(normalizedAngle * u_scale + time * 0.3);
      vec3 color;
      if (smoothT < 0.33) {
        color = mix(u_color1, u_color2, smoothstep(0.0, 0.33, smoothT));
      } else if (smoothT < 0.66) {
        color = mix(u_color2, u_color3, smoothstep(0.33, 0.66, smoothT));
      } else {
        color = mix(u_color3, u_color1, smoothstep(0.66, 1.0, smoothT));
      }
      float dist = length(pos);
      color += sin(dist * 8.0 + time * 1.5) * 0.03;
      return color;
    }

    vec3 animatedGradient(vec2 uv, float time) {
      float ratio = u_resolution.x / max(u_resolution.y, 1.0);
      vec2 tuv = uv - 0.5;
      float degree = advancedNoise(vec2(u_time2 * 0.1, tuv.x * tuv.y));
      tuv.y *= 1.0 / ratio;
      tuv *= Rot(radians((degree - 0.5) * 720.0 * u_scale + 180.0));
      tuv.y *= ratio;
      float frequency = 5.0 * u_scale;
      float amplitude = 30.0;
      float speed = u_time2 * 2.0;
      tuv.x += sin(tuv.y * frequency + speed) / amplitude;
      tuv.y += sin(tuv.x * frequency * 1.5 + speed) / (amplitude * 0.5);
      vec3 layer1 = mix(u_color1, u_color2, S(-0.3, 0.2, (tuv * Rot(radians(-5.0))).x));
      vec3 layer2 = mix(u_color2, u_color3, S(-0.3, 0.2, (tuv * Rot(radians(-5.0))).x));
      return mix(layer1, layer2, S(0.05, -0.2, tuv.y));
    }

    vec3 waveGradient(vec2 uv, float time) {
      float y = uv.y;
      float wave1 = sin(uv.x * PI * u_scale * 0.8 + u_time2 * 0.5) * 0.1;
      float wave2 = sin(uv.x * PI * u_scale * 0.5 + u_time2 * 0.3) * 0.15;
      float wave3 = sin(uv.x * PI * u_scale * 1.2 + u_time2 * 0.8) * 0.2;
      float pattern = smoothstep(0.0, 1.0, clamp(y + wave1 + wave2 + wave3, 0.0, 1.0));
      vec3 color;
      if (pattern < 0.33) {
        color = mix(u_color1, u_color2, smoothstep(0.0, 0.33, pattern));
      } else if (pattern < 0.66) {
        color = mix(u_color2, u_color3, smoothstep(0.33, 0.66, pattern));
      } else {
        color = mix(u_color3, u_color1, smoothstep(0.66, 1.0, pattern));
      }
      color += sin(uv.x * PI * 2.0 + u_time2) * cos(uv.y * PI * 1.5 + u_time2 * 0.7) * 0.02;
      return clamp(color, 0.0, 1.0);
    }

    vec3 silkGradient(vec2 uv, float time) {
      vec2 fragCoord = uv * u_resolution;
      vec2 invResolution = 1.0 / max(u_resolution.xy, vec2(1.0));
      vec2 centeredUv = (fragCoord * 2.0 - u_resolution.xy) * invResolution;
      centeredUv *= u_scale;
      float dampening = 1.0 / (1.0 + u_scale * 0.1);
      float d = -u_time2 * 0.5;
      float a = 0.0;
      for (float i = 0.0; i < 8.0; ++i) {
        a += cos(i - d - a * centeredUv.x) * dampening;
        d += sin(centeredUv.y * i + a) * dampening;
      }
      d += u_time2 * 0.5;
      vec3 patterns = vec3(
        cos(centeredUv.x * d + a) * 0.5 + 0.5,
        cos(centeredUv.y * a + d) * 0.5 + 0.5,
        cos((centeredUv.x + centeredUv.y) * (d + a) * 0.5) * 0.5 + 0.5
      );
      vec3 color1Mix = mix(u_color1, u_color2, patterns.x);
      vec3 color2Mix = mix(u_color2, u_color3, patterns.y);
      vec3 color3Mix = mix(u_color3, u_color1, patterns.z);
      vec3 finalColor = mix(color1Mix, color2Mix, patterns.z);
      finalColor = mix(finalColor, color3Mix, patterns.x * 0.5);
      vec3 originalPattern = vec3(cos(centeredUv * vec2(d, a)) * 0.6 + 0.4, cos(a + d) * 0.5 + 0.5);
      originalPattern = cos(originalPattern * cos(vec3(d, a, 2.5)) * 0.5 + 0.5);
      return mix(finalColor, originalPattern * finalColor, 0.3);
    }

    vec3 smokeGradient(vec2 uv, float time) {
      float mr = max(min(u_resolution.x, u_resolution.y), 1.0);
      vec2 fragCoord = uv * u_resolution;
      vec2 p = (2.0 * fragCoord.xy - u_resolution.xy) / mr;
      p *= u_scale;
      float iTime = u_time2;
      for (int i = 1; i < 10; i++) {
        vec2 newp = p;
        float fi = float(i);
        newp.x += 0.6 / fi * sin(fi * p.y + iTime + 0.3 * fi) + 1.0;
        newp.y += 0.6 / fi * sin(fi * p.x + iTime + 0.3 * (fi + 10.0)) - 1.4;
        p = newp;
      }
      float greenPattern = clamp(1.0 - sin(p.y), 0.0, 1.0);
      float bluePattern = sin(p.x + p.y) * 0.5 + 0.5;
      vec3 color12 = mix(u_color1, u_color2, greenPattern);
      return clamp(mix(color12, u_color3, bluePattern), 0.0, 1.0);
    }

    vec3 meshGradient(vec2 uv, float time) {
      float ratio = u_resolution.x / max(u_resolution.y, 1.0);
      vec2 p = vec2(uv.x * ratio, uv.y);
      float t = time * 0.6;
      vec2 c1 = vec2((0.3 + 0.25 * sin(t * 0.9)) * ratio, 0.4 + 0.3 * cos(t * 0.7));
      vec2 c2 = vec2((0.7 + 0.25 * cos(t * 0.8)) * ratio, 0.6 + 0.3 * sin(t * 1.1));
      vec2 c3 = vec2((0.5 + 0.3 * sin(t * 0.6 + 2.0)) * ratio, 0.5 + 0.35 * cos(t * 0.9 + 4.0));
      float falloff = 1.5 + u_scale * 2.5;
      float w1 = exp(-falloff * dot(p - c1, p - c1));
      float w2 = exp(-falloff * dot(p - c2, p - c2));
      float w3 = exp(-falloff * dot(p - c3, p - c3));
      float wBase = 0.08;
      vec3 base = mix(u_color1, u_color3, uv.y);
      vec3 color = (u_color1 * w1 + u_color2 * w2 + u_color3 * w3 + base * wBase) / (w1 + w2 + w3 + wBase);
      return clamp(color, 0.0, 1.0);
    }

    float auroraBloom(float x, float r) { float q = x / r; return exp(-q * q); }
    float auroraSheet(float d, float height, float folds, float turn) {
      float core = exp(-abs(d) / 0.022);
      float veil = exp(-max(d, 0.0) / height - max(-d, 0.0) / 0.086);
      return core * 0.22 * turn + veil * (0.48 + 0.48 * folds);
    }

    vec3 auroraGradient(vec2 uv, float time) {
      // Sculpted multi-curtain northern lights using official borealis colors:
      // crisp folding emerald-mint near curtain on the left, cobalt-indigo receding curtain on the right.
      float aspect = u_resolution.x / max(u_resolution.y, 1.0);
      float y = 1.0 - uv.y;
      float t = time * 0.42;
      float x = uv.x + (0.5 - y) * (0.14 + 0.11 * sin(5.2 * uv.x + 0.65 * y));
      float season = sin(t * 0.22);
      float warp = fbm(vec2(x * 3.5 * u_scale + t * 0.14, t * 0.09)) - 0.46;
      float pocket = auroraBloom(x - 0.20, 0.27);
      float turn = auroraBloom(x - 0.30 - season * 0.025, 0.095);
      float front = 0.22 + 0.56 * auroraBloom(x + 0.06, 0.39) + 0.078 * sin(x * 18.0 - 0.7 - season * 0.45) * pocket + warp * 0.30;
      float back = 0.15 + 0.38 * auroraBloom(x - 1.08, 0.31) - warp * 0.28;
      float turb = advancedNoise(vec2(x * 9.2 + 1.6, t * 0.11)) * 14.0;
      float fibers = x * min(aspect, 2.5) * 86.0 + turb + t * 0.32;
      float fold = 0.5 + 0.5 * sin(fibers + sin(fibers * 0.41) * 1.3);
      float ribs = fold * fold * (0.42 + 0.52 * pocket) + 0.18 * sin(17.0 * x + warp * 30.0);
      float nearWeight = 0.08 + 0.62 * pocket + 0.24 * auroraBloom(x - 0.62, 0.20);
      float mint = auroraSheet(front - y, 0.12 + 0.10 * pocket, ribs, turn) * nearWeight;
      float returnHem = front + (0.064 + 0.080 * sin(16.5 * x + season * 0.58)) * pocket;
      mint += auroraSheet(returnHem - y, 0.095, 0.24 + 0.48 * ribs, turn) * pocket * 0.45;
      float right = auroraBloom(x - 0.92, 0.33);
      float indigo = auroraSheet(back - y, 0.19, 0.36 + 0.25 * sin(fibers * 0.51 + 1.65), auroraBloom(x - 0.92, 0.08)) * right * 0.66;
      vec3 sky = u_color2 + vec3(0.028, 0.040, 0.108) * (1.0 - y);
      sky += vec3(0.010, 0.064, 0.068) * auroraBloom(front - y, 0.30) * nearWeight;
      return clamp(sky + u_color1 * mint * 0.92 + u_color3 * indigo, 0.0, 1.0);
    }

    vec3 stripeGradient(vec2 uv, float time) {
      vec2 p = ((uv * u_resolution * 2.0 - u_resolution.xy) / max(u_resolution.x + u_resolution.y, 1.0) * 2.0) * u_scale;
      float t = time * 0.7;
      float a = 4.0 * p.y - sin(-p.x * 3.0 + p.y - t);
      a = smoothstep(cos(a) * 0.7, sin(a) * 0.7 + 1.0, cos(a - 4.0 * p.y) - sin(a + 3.0 * p.x));
      vec2 warped = (cos(a) * p + sin(a) * vec2(-p.y, p.x)) * 0.5 + 0.5;
      vec3 color = mix(u_color1, u_color2, warped.x);
      color = mix(color, u_color3, warped.y);
      color *= color + 0.6 * sqrt(max(color, vec3(0.0)));
      return clamp(color, 0.0, 1.0);
    }

    vec3 eclipseGradient(vec2 uv, float time) {
      vec2 p = centered(uv) * 2.0;
      float t = time * 0.6;
      float r = length(p);
      float a = atan(p.y, p.x);
      float radius = 0.58 / sqrt(max(u_scale, 0.05));
      float wobble = 0.007 * sin(a * 3.0 + t * 0.7) + 0.004 * sin(a * 5.0 - t * 0.5);
      float d = r - radius - wobble;
      float away = max(d, 0.0);
      float arc = 0.5 + 0.5 * cos(a - t * 0.35 - 1.2);
      arc *= arc;
      float outside = smoothstep(-0.05, 0.0, d);
      float corona = exp(-away * (6.5 - 4.0 * arc)) * outside;
      float rim = exp(-abs(d) * 46.0);
      float flare = exp(-away * 2.2) * arc * outside;
      vec3 color = u_color2 * (1.0 - 0.45 * smoothstep(0.0, 1.8, r));
      color *= mix(0.4, 1.0, smoothstep(-0.3, 0.02, d));
      color += u_color1 * (corona * (0.5 + 0.5 * arc) + flare * 0.35);
      color += u_color3 * (rim * (0.35 + 0.65 * arc) + corona * corona * arc * 0.55);
      return clamp(color, 0.0, 1.0);
    }

    vec3 causticsGradient(vec2 uv, float time) {
      vec2 p = centered(uv) * TAU * 0.55 * u_scale - 250.0;
      vec2 i = p;
      float t = time * 0.6;
      float c = 1.0;
      const float inten = 0.005;
      for (int n = 0; n < 5; n++) {
        float tt = t * (1.0 - 3.5 / float(n + 1));
        i = p + vec2(cos(tt - i.x) + sin(tt + i.y), sin(tt - i.y) + cos(tt + i.x));
        c += 1.0 / length(vec2(p.x / (sin(i.x + tt) / inten), p.y / (cos(i.y + tt) / inten)));
      }
      c /= 5.0;
      c = 1.17 - pow(c, 1.4);
      float light = pow(abs(c), 8.0);
      vec3 color = mix(u_color2, u_color1, clamp(light * 1.4 + uv.y * 0.3, 0.0, 1.0));
      color = mix(color, u_color3, clamp(light * light * 1.3, 0.0, 1.0));
      return clamp(color, 0.0, 1.0);
    }

    float starLayer(vec2 p, float cells, float density, float time) {
      vec2 g = p * cells;
      vec2 id = floor(g);
      vec2 f = fract(g) - 0.5;
      float seed = hash21(id);
      vec2 offset = (vec2(hash21(id + 7.0), hash21(id + 3.0)) - 0.5) * 0.4;
      float d = length(f - offset);
      float size = 0.4 + 0.6 * hash21(id + 11.0);
      float star = size * 0.006 / (d * d + 0.006) * smoothstep(0.3, 0.04, d);
      star *= 0.65 + 0.35 * sin(time * 2.0 + seed * 40.0);
      return star * step(1.0 - density, seed);
    }

    vec3 nebulaGradient(vec2 uv, float time) {
      vec2 c = centered(uv);
      vec2 p = c * (1.8 * u_scale);
      float t = time * 0.5;
      vec2 q = vec2(vfbm3(p + t * 0.04), vfbm3(p + vec2(5.2, 1.3) - t * 0.03));
      vec2 r = vec2(
        vfbm3(p + 3.0 * q + vec2(1.7, 9.2) + t * 0.02),
        vfbm3(p + 3.0 * q + vec2(8.3, 2.8) - t * 0.02)
      );
      float gas = vfbm(p * 0.9 + 2.6 * r);
      float filament = 1.0 - abs(2.0 * vfbm3(p * 1.4 + 2.2 * r + 3.0) - 1.0);
      filament = pow(filament, 5.0);
      float dust = smoothstep(0.45, 0.72, vfbm3(p * 1.1 - 2.0 * q + 4.0));
      float across = dot(p + (q - 0.5) * 1.4, vec2(0.45, 0.89));
      float cloud = exp(-across * across * 1.1);
      float glow = smoothstep(0.25, 0.7, gas) * cloud;
      float core = smoothstep(0.42, 0.74, gas) * cloud;
      vec3 light = mix(u_color1 * glow * 1.15, u_color3 * 1.15, core * core * 0.85)
                 + u_color3 * filament * glow * 0.4;
      light *= 1.0 - 0.6 * dust;
      vec3 color = u_color2 * (0.3 + 0.5 * vfbm3(p * 0.7 + 7.0));
      float stars = starLayer(c, 46.0, 0.1, time) + starLayer(c + 3.7, 17.0, 0.05, time * 0.7) * 1.5;
      color += mix(vec3(1.0), u_color3, 0.3) * stars * (1.0 - 0.85 * glow);
      color += 1.0 - exp(-light * 1.5);
      return clamp(color, 0.0, 1.0);
    }

    vec3 raysGradient(vec2 uv, float time) {
      vec2 p = centered(uv);
      float t = time * 0.6;
      vec2 source = vec2(0.18 * sin(t * 0.2), 0.78);
      vec2 d = p - source;
      float angle = atan(d.x, -d.y);
      float dist = length(d);
      float a = angle * (6.0 * u_scale);
      float shaft = vnoise(vec2(a + t * 0.15, t * 0.1)) * 0.6
                  + vnoise(vec2(a * 2.3 - t * 0.22, 3.0 + t * 0.07)) * 0.4;
      shaft = pow(shaft, 1.6);
      float falloff = exp(-dist * 1.35) * smoothstep(1.45, 0.2, abs(angle));
      float beam = shaft * falloff * 2.3;
      vec3 color = mix(u_color2 * 0.55, u_color2, uv.y);
      color += u_color1 * beam;
      color += u_color3 * (pow(beam, 2.5) * 0.9 + exp(-dist * 5.0) * 0.6);
      return clamp(color, 0.0, 1.0);
    }

    float topoHeight(vec2 p, float t) {
      return vfbm(p + vec2(t * 0.06, -t * 0.04));
    }

    vec3 topoGradient(vec2 uv, float time) {
      float zoom = 2.2 * u_scale;
      vec2 p = centered(uv) * zoom;
      float t = time * 0.7;
      const float levels = 10.0;
      const float e = 0.01;
      float h = topoHeight(p, t);
      float hx = topoHeight(p + vec2(e, 0.0), t);
      float hy = topoHeight(p + vec2(0.0, e), t);
      float slope = length(vec2(hx - h, hy - h)) / e;
      float v = h * levels;
      float pixel = zoom / max(u_resolution.y, 1.0);
      float distPx = abs(fract(v) - 0.5) / (slope * levels * pixel + 0.0001);
      float line = 1.0 - smoothstep(0.5, 1.6, distPx);
      vec3 color = mix(u_color2, u_color1, smoothstep(0.25, 0.8, h));
      color = mix(color, u_color3, line * 0.85);
      return clamp(color, 0.0, 1.0);
    }

    vec3 softField(vec2 p, float t) {
      float a = vfbm3(p * 0.9 + vec2(t * 0.08, t * 0.05));
      float b = vfbm3(p * 0.9 + vec2(4.1, 2.7) - vec2(t * 0.06, -t * 0.07));
      vec3 c = mix(u_color1, u_color2, smoothstep(0.3, 0.7, a));
      return mix(c, u_color3, smoothstep(0.42, 0.75, b));
    }

    vec3 glassGradient(vec2 uv, float time) {
      vec2 p = centered(uv) * 2.0;
      float ribs = 9.0 * u_scale;
      float x = p.x * ribs;
      float f = fract(x) - 0.5;
      float bent = (floor(x) + 0.5 + sin(f * PI) * 1.7) / ribs;
      vec3 color = softField(vec2(bent, p.y), time);
      float edge = smoothstep(0.38, 0.5, abs(f));
      float sheen = pow(1.0 - abs(f) * 2.0, 4.0);
      color *= 1.0 - edge * 0.22;
      color += sheen * 0.07;
      return clamp(color, 0.0, 1.0);
    }

    vec3 foldGradient(vec2 uv, float time) {
      vec2 q = Rot(0.6) * centered(uv) * 2.0 * u_scale;
      float t = time * 0.6;
      float pixel = 2.0 * u_scale / max(u_resolution.y, 1.0);
      vec3 color = mix(u_color2, u_color2 * 0.45, clamp(length(centered(uv)) * 1.3, 0.0, 1.0));
      for (int i = 0; i < 6; i++) {
        float fi = float(i);
        float bend = mod(fi, 2.0) * 2.0 - 1.0;
        float crease = (fi - 2.5) * 0.4
                     + 0.26 * sin(q.x * (1.05 + 0.12 * fi) + fi * 1.9 + t * (0.25 + 0.05 * fi))
                     + 0.1 * bend * q.x * q.x;
        float s = q.y - crease;
        float pane = smoothstep(-pixel, pixel, s);
        float back = max(s, 0.0);
        float body = exp(-back * 1.7);
        float fresnel = exp(-back * 8.0);
        float rim = exp(-back * 80.0);
        float inner = exp(-pow((back - 0.045) / 0.014, 2.0));
        float bloom = exp(-abs(s) * 20.0);
        vec3 tint = mix(u_color1, u_color3, clamp(fresnel * 0.6 + 0.08 + 0.14 * sin(fi * 2.1 + q.x * 0.8 + t * 0.2), 0.0, 1.0));
        vec3 light = tint * pane * (body * 0.42 + fresnel * 0.4)
                   + u_color3 * (pane * (rim * 0.6 + inner * 0.12) + bloom * 0.1);
        color += light * (1.0 - color);
      }
      return clamp(color, 0.0, 1.0);
    }

    vec3 halftoneGradient(vec2 uv, float time) {
      vec2 p = centered(uv);
      float cells = 34.0 * u_scale;
      mat2 screen = Rot(0.5236);
      float t = time * 0.8;
      vec2 g = screen * p * cells;
      vec2 id = floor(g) + 0.5;
      vec2 f = g - id;
      vec2 cp = (id / cells) * screen;
      float v = vfbm3(cp * 2.4 + vec2(t * 0.12, t * 0.07));
      v = smoothstep(0.2, 0.8, v + 0.22 * sin(cp.x * 2.0 + t * 0.4));
      float tint = vfbm3(cp * 1.3 + vec2(7.0, 2.0) - t * 0.05);
      float radius = sqrt(v) * 0.62;
      // Thin the halftone screen naturally behind active letterpress lyrics so warm cream paper opens cleanly around dark ink
      if (u_lyricBand.w > 0.002) {
        vec2 hRel = uv - u_lyricBand.xy;
        float hRx = hRel.x / max(u_lyricBand.z * 1.48, 0.30);
        float hRy = hRel.y / 0.21;
        float hPocket = exp(-(hRx * hRx + hRy * hRy * 1.35)) * u_lyricBand.w;
        radius *= (1.0 - 0.86 * hPocket);
      }
      float pixel = cells / max(u_resolution.y, 1.0);
      float dotMask = 1.0 - smoothstep(radius - pixel, radius + pixel, length(f));
      vec3 ink = mix(u_color1, u_color3, smoothstep(0.4, 0.65, tint));
      return mix(u_color2, ink, dotMask);
    }

    float prismBand(float x) {
      float w = 0.5 + 0.5 * cos(TAU * x);
      return w * w * w;
    }

    vec3 prismGradient(vec2 uv, float time) {
      vec2 p = centered(uv) * (1.15 * u_scale);
      float t = time * 0.5;
      vec2 q = p;
      q += 0.38 * vec2(sin(q.y * 1.7 + t * 0.6), cos(q.x * 1.3 - t * 0.5));
      q += 0.22 * vec2(sin(q.y * 3.1 - t * 0.4 + 1.3), cos(q.x * 2.7 + t * 0.3 + 2.1));
      float base = dot(q, vec2(0.75, 0.66)) * 0.85 + t * 0.06;
      float spread = 0.13 + 0.05 * sin(q.x * 1.1 - q.y * 0.7 + t * 0.3);
      vec3 beam = u_color1 * prismBand(base - spread)
                + u_color2 * prismBand(base)
                + u_color3 * prismBand(base + spread);
      float far = base * 0.5 + 0.31;
      vec3 ghost = u_color3 * prismBand(far - spread * 1.6)
                 + u_color2 * prismBand(far)
                 + u_color1 * prismBand(far + spread * 1.6);
      vec3 color = (u_color1 + u_color2 + u_color3) * 0.035;
      color += ghost * 0.22;
      color += beam;
      return 1.0 - exp(-color * 1.2);
    }

    float duneCrest(float x, float seed) {
      float a = x * 1.1 + seed;
      return sin(a + 0.6 * sin(a)) * 0.6
           + sin(x * 2.3 + seed * 1.7) * 0.25
           + (vfbm3(vec2(x * 1.2, seed)) - 0.5) * 0.3;
    }

    vec3 dunesGradient(vec2 uv, float time) {
      float ratio = u_resolution.x / max(u_resolution.y, 1.0);
      vec2 p = vec2(uv.x * ratio, uv.y);
      float t = time * 0.8;
      vec3 haze = mix(u_color3, u_color1, 0.3);
      vec3 color = mix(u_color3, u_color1, smoothstep(0.5, 1.05, uv.y));
      vec2 sun = vec2(ratio * 0.7, 0.74);
      color = mix(color, u_color3, exp(-length(p - sun) * 3.0) * 0.9);
      for (int i = 0; i < 5; i++) {
        float fi = float(i);
        float depth = fi / 4.0;
        float seed = fi * 3.3;
        float x = p.x * (0.95 + depth * 0.75) * u_scale + fi * 13.7 + t * (0.03 + depth * 0.09);
        float amp = 0.1 + 0.1 * depth;
        float crest = 0.64 - depth * 0.6 + duneCrest(x, seed) * amp;
        float d = crest - p.y;
        float below = smoothstep(-0.003, 0.003, d);
        float fall = max(d, 0.0);
        float sx = x + fall * (3.0 - depth * 1.4);
        float slope = duneCrest(sx + 0.04, seed) - duneCrest(sx - 0.04, seed);
        float lit = smoothstep(0.02, -0.02, slope);
        vec3 sunlit = mix(u_color1, u_color3, 0.12 + 0.3 * exp(-fall * 7.0));
        vec3 shadow = mix(u_color1 * 0.5, u_color2, depth * depth);
        vec3 layer = mix(shadow, sunlit, lit);
        layer = mix(layer, u_color3, exp(-fall * 60.0) * (0.25 + 0.35 * lit));
        layer = mix(layer, haze, (1.0 - depth) * 0.45);
        color = mix(color, layer, below);
      }
      return clamp(color, 0.0, 1.0);
    }

    vec3 horizonGradient(vec2 uv, float time) {
      float x = uv.x - 0.5;
      float t = time * 0.5;
      float rise = 0.42 * u_scale;
      float body = rise + 0.15 * sin(x * 2.6 + t * 0.5 + 0.7) + 0.04 * sin(x * 5.3 - t * 0.35);
      float hot = rise * 0.32 + 0.1 * sin(x * 2.1 - t * 0.4 + 2.2) + 0.03 * sin(x * 4.7 + t * 0.3);
      float glow = smoothstep(0.34, -0.3, uv.y - body);
      float core = smoothstep(0.26, -0.2, uv.y - hot);
      glow *= glow;
      core *= core;
      vec3 color = mix(u_color2, u_color2 * 0.6, uv.y);
      color = mix(color, u_color1, glow);
      color += u_color1 * glow * core * 0.35;
      // Softly compress extreme bottom white clipping into luminous twilight lilac so the bottom dock stays crisp
      color += u_color3 * core * 0.76;
      return color / (vec3(1.0) + color * 0.22);
    }

    vec3 shade(int type, vec2 uv, float time) {
      if (type == 0) return linearGradient(uv, time);
      if (type == 1) return conicGradient(uv, time);
      if (type == 2) return animatedGradient(uv, time);
      if (type == 3) return waveGradient(uv, time);
      if (type == 4) return silkGradient(uv, time);
      if (type == 5) return smokeGradient(uv, time);
      if (type == 6) return stripeGradient(uv, time);
      if (type == 7) return meshGradient(uv, time);
      if (type == 8) return auroraGradient(uv, time);
      if (type == 9) return eclipseGradient(uv, time);
      if (type == 10) return causticsGradient(uv, time);
      if (type == 11) return nebulaGradient(uv, time);
      if (type == 12) return raysGradient(uv, time);
      if (type == 13) return topoGradient(uv, time);
      if (type == 14) return glassGradient(uv, time);
      if (type == 15) return foldGradient(uv, time);
      if (type == 16) return halftoneGradient(uv, time);
      if (type == 17) return prismGradient(uv, time);
      if (type == 18) return dunesGradient(uv, time);
      if (type == 19) return horizonGradient(uv, time);
      return silkGradient(uv, time);
    }

    void main() {
      vec2 uv = vUv;
      float time = u_time;
      float aspect = u_resolution.x / max(u_resolution.y, 1.0);

      // Gentle syllable-tracked gravitational wake: as each character arrives across the stage,
      // the fluid field beneath swells softly like a breath across silk or water.
      if (u_wordFocus.z > 0.002) {
        vec2 wd = uv - u_wordFocus.xy;
        wd.x *= aspect;
        float wake = exp(-dot(wd, wd) * 4.4) * u_wordFocus.z;
        uv -= (uv - u_wordFocus.xy) * wake * 0.095;
      }

      // Subtle pointer lens when hovering
      if (u_pointer.z > 0.001) {
        vec2 d = uv - u_pointer.xy;
        d.x *= aspect;
        float lens = exp(-dot(d, d) * 6.5) * u_pointer.z;
        uv -= (uv - u_pointer.xy) * lens * 0.22;
      }

      vec3 color = shade(u_type, uv, time);

      // GradFlow native organic noise-front morph between presets
      if (u_mix < 0.999) {
        vec3 from = shade(u_prevType, uv, time);
        float front = vfbm3(centered(uv) * 2.5 + 3.0);
        float k = smoothstep(0.0, 1.0, clamp(u_mix * 1.7 - front * 0.7, 0.0, 1.0));
        color = mix(from, color, k);
      }

      // Optical reading pocket: wide, soft, boundaryless atmospheric attenuation beneath
      // active lyrics only, preserving lush peripheral color while keeping strokes effortless to scan.
      if (u_pocket.a > 0.002 && u_lyricBand.w > 0.002) {
        vec2 rel = uv - u_lyricBand.xy;
        float rx = rel.x / max(u_lyricBand.z * 1.38, 0.22);
        float ry = rel.y / 0.22;
        float pocket = exp(-(rx * rx + ry * ry * 1.35)) * u_lyricBand.w;
        color = mix(color, u_pocket.rgb, pocket * u_pocket.a);
        // Subtle sympathetic aura lift on the outer shoulder of the phrase
        float halo = exp(-abs(length(vec2(rx * 0.72, ry * 0.85)) - 1.12) * 3.8) * u_wordFocus.z;
        color += u_color3 * halo * 0.032;
      }

      if (u_noise > 0.001) {
        float grain = noise(vUv * 200.0 + time * 0.1);
        color *= (1.0 - u_noise * 0.4 + u_noise * grain * 0.4);
      }

      gl_FragColor = vec4(clamp(color, 0.0, 1.0), 1.0);
    }
  `;

  const UNIFORM_NAMES = [
    'u_time', 'u_time2', 'u_color1', 'u_color2', 'u_color3', 'u_scale',
    'u_type', 'u_prevType', 'u_mix', 'u_noise', 'u_resolution', 'u_pointer',
    'u_lyricBand', 'u_wordFocus', 'u_pocket',
  ];

  const normColor = ({ r, g, b }) => [r / 255, g / 255, b / 255];
  const lerp = (a, b, t) => a + (b - a) * t;
  const lerp3 = (a, b, t) => [lerp(a[0], b[0], t), lerp(a[1], b[1], t), lerp(a[2], b[2], t)];
  const lerp4 = (a, b, t) => [lerp(a[0], b[0], t), lerp(a[1], b[1], t), lerp(a[2], b[2], t), lerp(a[3], b[3], t)];

  function packConfig(stage) {
    const preset = window.focusCatalog.GRADFLOW_PRESETS[stage.gradflowPreset || stage.id]
      || window.focusCatalog.GRADFLOW_PRESETS.cyber;
    const pt = stage.pocketTint || [0.04, 0.05, 0.08];
    return {
      color1: normColor(preset.color1),
      color2: normColor(preset.color2),
      color3: normColor(preset.color3),
      speed: preset.speed,
      scale: preset.scale,
      noise: preset.noise,
      type: TYPE_NUMBER[preset.type] ?? TYPE_NUMBER.silk,
      pocket: [pt[0], pt[1], pt[2], stage.pocketStrength ?? 0.16],
    };
  }

  let canvas = null;
  let gl = null;
  let program = null;
  let uniforms = null;
  let lost = false;
  let unavailable = false;
  let pendingProgram = null;
  let parallelCompile = null;
  let programPoll = 0;
  let activeStageId = null;

  // Continuous live integration state (identical anti-jump design to GradFlow 0.4.0)
  let current = null;
  let fromCfg = null;
  let targetCfg = null;
  let transitionStart = 0;
  let transitionDuration = 1400;
  let state = {
    time: 0,
    time2: 0,
    type: TYPE_NUMBER.silk,
    prevType: TYPE_NUMBER.silk,
    mix: 1,
    pointer: [0.5, 0.5, 0],
    pointerTarget: [0.5, 0.5, 0],
    lyricBand: [0.5, 0.51, 0.28, 0],
    wordFocus: [0.5, 0.51, 0],
    speedMultiplier: 1,
  };

  function compile(type, src) {
    const shader = gl.createShader(type);
    if (!shader) return null;
    gl.shaderSource(shader, src);
    gl.compileShader(shader);
    return shader;
  }

  function startProgram() {
    const vertex = compile(gl.VERTEX_SHADER, VERTEX_SOURCE);
    const fragment = compile(gl.FRAGMENT_SHADER, FRAGMENT_SOURCE);
    const next = vertex && fragment && gl.createProgram();
    if (!next) {
      if (vertex) gl.deleteShader(vertex);
      if (fragment) gl.deleteShader(fragment);
      unavailable = !gl.isContextLost();
      return;
    }
    gl.attachShader(next, vertex);
    gl.attachShader(next, fragment);
    gl.bindAttribLocation(next, 0, 'position');
    gl.linkProgram(next);
    pendingProgram = { next, vertex, fragment };
  }

  function completeProgram() {
    const { next, vertex, fragment } = pendingProgram;
    pendingProgram = null;
    const linked = gl.getProgramParameter(next, gl.LINK_STATUS);
    if (!linked) {
      console.error('GradFlow program link error:',
        gl.getProgramInfoLog(next), gl.getShaderInfoLog(vertex), gl.getShaderInfoLog(fragment));
    }
    gl.deleteShader(vertex);
    gl.deleteShader(fragment);
    const buffer = linked ? gl.createBuffer() : null;
    if (!buffer) {
      gl.deleteProgram(next);
      unavailable = !gl.isContextLost();
      return;
    }
    program = next;
    gl.useProgram(program);
    gl.bindBuffer(gl.ARRAY_BUFFER, buffer);
    gl.bufferData(gl.ARRAY_BUFFER, new Float32Array([-1, -1, 3, -1, -1, 3]), gl.STATIC_DRAW);
    gl.enableVertexAttribArray(0);
    gl.vertexAttribPointer(0, 2, gl.FLOAT, false, 0, 0);
    uniforms = Object.fromEntries(UNIFORM_NAMES.map(name => [name, gl.getUniformLocation(program, name)]));
  }

  function pollProgram() {
    programPoll = 0;
    if (!pendingProgram || lost) return;
    if (!gl.getProgramParameter(pendingProgram.next, parallelCompile.COMPLETION_STATUS_KHR)) {
      programPoll = requestAnimationFrame(pollProgram);
      return;
    }
    completeProgram();
    if (program && activeStageId) {
      document.dispatchEvent(new CustomEvent('focusbackgroundready', { detail: activeStageId }));
    }
  }

  function ensureGL() {
    if (gl && program) return true;
    if (unavailable || lost || pendingProgram) return false;
    if (!canvas) {
      canvas = document.createElement('canvas');
      canvas.setAttribute('aria-hidden', 'true');
      canvas.addEventListener('webglcontextlost', (e) => {
        e.preventDefault();
        lost = true;
        program = null;
        pendingProgram = null;
        if (programPoll) cancelAnimationFrame(programPoll);
        programPoll = 0;
      });
      canvas.addEventListener('webglcontextrestored', () => {
        lost = false;
        unavailable = false;
        parallelCompile = gl.getExtension('KHR_parallel_shader_compile');
        if (activeStageId) {
          ensureGL();
          if (program) document.dispatchEvent(new CustomEvent('focusbackgroundready', { detail: activeStageId }));
        }
      });
    }
    if (!gl) {
      gl = canvas.getContext('webgl', {
        alpha: false,
        antialias: false,
        depth: false,
        stencil: false,
        preserveDrawingBuffer: true,
        powerPreference: 'high-performance',
      });
      if (!gl) {
        unavailable = true;
        return false;
      }
      parallelCompile = gl.getExtension('KHR_parallel_shader_compile');
    }
    startProgram();
    if (!pendingProgram) return false;
    if (!parallelCompile) {
      completeProgram();
      return Boolean(program);
    }
    // Reading LINK_STATUS before completion can block the viewer thread in software rendering.
    programPoll = requestAnimationFrame(pollProgram);
    return false;
  }

  function setStage(stage, instant = false) {
    activeStageId = stage.id;
    const next = packConfig(stage);
    if (!current || instant) {
      current = next;
      fromCfg = next;
      targetCfg = next;
      state.type = next.type;
      state.prevType = next.type;
      state.mix = 1;
      transitionStart = 0;
      return;
    }
    fromCfg = {
      color1: [...current.color1],
      color2: [...current.color2],
      color3: [...current.color3],
      speed: current.speed,
      scale: current.scale,
      noise: current.noise,
      type: state.type,
      pocket: [...current.pocket],
    };
    targetCfg = next;
    transitionStart = performance.now();
    if (next.type !== state.type) {
      state.prevType = state.type;
      state.type = next.type;
      state.mix = 0;
    }
  }

  function setPointer(u, v, active) {
    state.pointerTarget[0] = u;
    state.pointerTarget[1] = v;
    state.pointerTarget[2] = active ? 1 : 0;
  }

  function updateCoupling(dt, coupling, reduced) {
    if (!current) return;
    // Smooth transition interpolation
    if (transitionStart > 0) {
      const elapsed = performance.now() - transitionStart;
      const raw = Math.min(1, elapsed / transitionDuration);
      const ease = raw * raw * (3 - 2 * raw);
      current = {
        color1: lerp3(fromCfg.color1, targetCfg.color1, ease),
        color2: lerp3(fromCfg.color2, targetCfg.color2, ease),
        color3: lerp3(fromCfg.color3, targetCfg.color3, ease),
        speed: lerp(fromCfg.speed, targetCfg.speed, ease),
        scale: lerp(fromCfg.scale, targetCfg.scale, ease),
        noise: lerp(fromCfg.noise, targetCfg.noise, ease),
        type: targetCfg.type,
        pocket: lerp4(fromCfg.pocket, targetCfg.pocket, ease),
      };
      if (state.prevType !== state.type) state.mix = raw;
      if (raw >= 1) {
        transitionStart = 0;
        state.mix = 1;
        state.prevType = state.type;
        current = targetCfg;
      }
    }

    // Bidirectional lyric cadence breathing:
    // Surges gracefully on phrase attack, calms slightly during reading hold, exhales on exit.
    const targetSpeedMult = reduced ? 0 : (
      coupling
        ? 0.86 + 0.56 * (coupling.enterImpulse || 0) + 0.34 * (coupling.exitImpulse || 0)
        : 1.0
    );
    const kSpeed = 1 - Math.exp(-dt * 4.5);
    state.speedMultiplier = lerp(state.speedMultiplier, targetSpeedMult, kSpeed);

    if (!reduced) {
      const effSpeed = current.speed * state.speedMultiplier;
      state.time += dt * effSpeed;
      state.time2 += dt * effSpeed * current.speed;
    }

    // Damped pointer & lyric focus tracking
    const kPtr = 1 - Math.exp(-dt * 5.5);
    state.pointer = lerp3(state.pointer, state.pointerTarget, kPtr);

    if (coupling) {
      const kBand = reduced ? 1 : 1 - Math.exp(-dt * 5.0);
      const targetBand = [
        coupling.cx ?? 0.5,
        1 - (coupling.cy ?? 0.49),
        coupling.halfW ?? 0.26,
        coupling.activity ?? 0,
      ];
      state.lyricBand = lerp4(state.lyricBand, targetBand, kBand);

      const kFocus = reduced ? 1 : 1 - Math.exp(-dt * 6.5);
      const targetFocus = [
        coupling.focusX ?? 0.5,
        1 - (coupling.focusY ?? 0.49),
        reduced ? 0 : (coupling.focusPulse ?? 0),
      ];
      state.wordFocus = lerp3(state.wordFocus, targetFocus, kFocus);
    }
  }

  function render(w, h, dt, stage, coupling, reduced) {
    if (w < 1 || h < 1) return null;
    if (!current) setStage(stage, true);
    updateCoupling(dt, coupling, reduced);
    if (!ensureGL() || lost) return null;

    // Cap render buffer at 1360px longest edge for silky 60fps alongside LoL
    const dpr = Math.min(window.devicePixelRatio || 1, 1.5);
    const maxEdge = 1360;
    const rawW = w * dpr, rawH = h * dpr;
    const ratio = Math.min(1, maxEdge / Math.max(rawW, rawH));
    const pw = Math.max(1, Math.round(rawW * ratio));
    const ph = Math.max(1, Math.round(rawH * ratio));
    if (canvas.width !== pw || canvas.height !== ph) {
      canvas.width = pw;
      canvas.height = ph;
    }

    gl.viewport(0, 0, pw, ph);
    gl.useProgram(program);
    gl.uniform1f(uniforms.u_time, state.time);
    gl.uniform1f(uniforms.u_time2, state.time2);
    gl.uniform3fv(uniforms.u_color1, current.color1);
    gl.uniform3fv(uniforms.u_color2, current.color2);
    gl.uniform3fv(uniforms.u_color3, current.color3);
    gl.uniform1f(uniforms.u_scale, current.scale);
    gl.uniform1i(uniforms.u_type, state.type);
    gl.uniform1i(uniforms.u_prevType, state.prevType);
    gl.uniform1f(uniforms.u_mix, state.mix);
    gl.uniform1f(uniforms.u_noise, current.noise);
    gl.uniform2f(uniforms.u_resolution, w, h);
    gl.uniform3fv(uniforms.u_pointer, state.pointer);
    gl.uniform4fv(uniforms.u_lyricBand, state.lyricBand);
    gl.uniform3fv(uniforms.u_wordFocus, state.wordFocus);
    gl.uniform4fv(uniforms.u_pocket, current.pocket);
    gl.drawArrays(gl.TRIANGLES, 0, 3);
    return canvas;
  }

  function drawFallback(ctx, w, h, stage, reduced) {
    const preset = window.focusCatalog.GRADFLOW_PRESETS[stage.gradflowPreset || stage.id]
      || window.focusCatalog.GRADFLOW_PRESETS.cyber;
    const sway = reduced ? 0 : Math.sin(state.time * 0.65) * 0.18;
    const grad = ctx.createLinearGradient(0, 0, w * (1 + sway), h * (1 - sway));
    grad.addColorStop(0, `rgb(${preset.color1.r},${preset.color1.g},${preset.color1.b})`);
    grad.addColorStop(0.55, `rgb(${preset.color2.r},${preset.color2.g},${preset.color2.b})`);
    grad.addColorStop(1, `rgb(${preset.color3.r},${preset.color3.g},${preset.color3.b})`);
    ctx.fillStyle = grad;
    ctx.fillRect(0, 0, w, h);
  }

  function project(ctx, frame, sx, sy, sw, sh, dx, dy, dw, dh) {
    if (!program || lost || !canvas.width || !canvas.height) return false;
    const kx = canvas.width / Math.max(frame.w, 1);
    const ky = canvas.height / Math.max(frame.h, 1);
    const cx = Math.max(0, Math.min(canvas.width - 1, sx * kx));
    const cy = Math.max(0, Math.min(canvas.height - 1, sy * ky));
    const cw = Math.max(1, Math.min(canvas.width - cx, sw * kx));
    const ch = Math.max(1, Math.min(canvas.height - cy, sh * ky));
    ctx.drawImage(canvas, cx, cy, cw, ch, dx, dy, dw, dh);
    return true;
  }

  window.focusGradFlow = {
    TYPE_NUMBER,
    setStage,
    setPointer,
    render,
    drawFallback,
    project,
    getCanvas: () => canvas,
    deactivate() {
      activeStageId = null;
      if (program) canvas.width = canvas.height = 1;
    },
    getState: () => ({
      time: state.time,
      time2: state.time2,
      scale: current ? current.scale : 1,
      type: state.type,
      colors: current ? [current.color1, current.color2, current.color3] : null,
    }),
  };
})();
