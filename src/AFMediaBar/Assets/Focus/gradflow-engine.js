// Full GradFlow 0.4.0 WebGL engine ported from Mercury AI Assistant (22 official presets + 20 shader types)
// with native 1400ms noise-front morphing and bidirectional lyric-reactive optical coupling.
// GradFlow shader code Copyright (c) Meer Bahadin (MIT license in gradflow-NOTICE.txt).
//
// Performance architecture:
// Instead of linking a monolithic 20-shader uber-fragment-shader synchronously (which stalls
// ANGLE D3D11 / FXC for ~3.5s on every session and misses the GPU disk shader cache), each
// shader type compiles on demand as a tiny specialized program with only its required helpers,
// linked asynchronously via KHR_parallel_shader_compile. Cross-type 1400ms noise-front morphs
// compose the two specialized passes via a lightweight FBO morph shader.
(() => {
  'use strict';

  const TYPE_NUMBER = {
    linear: 0, conic: 1, animated: 2, wave: 3, silk: 4, smoke: 5, stripe: 6,
    mesh: 7, aurora: 8, eclipse: 9, caustics: 10, nebula: 11, rays: 12, topo: 13,
    glass: 14, fold: 15, halftone: 16, prism: 17, dunes: 18, horizon: 19, billow: 20,
  };

  const VERTEX_SOURCE = `
    attribute vec2 position;
    varying vec2 vUv;
    void main() {
      vUv = position * 0.5 + 0.5;
      gl_Position = vec4(position, 0.0, 1.0);
    }
  `;

  // The title and neighbouring verses remain visible outside the tracking
  // band. Roll off only bright highlights there, leaving deep colours, the
  // margins and the ink-on-paper shaders alone. Shared by both render paths.
  const READING_LIGHT = `
    float readingArea() {
      vec2 d = abs(vUv - 0.5);
      float line = 1.0 - smoothstep(0.10, 0.35, d.y);
      return 1.0 - smoothstep(0.13 + 0.14 * line, 0.53, d.x);
    }
    vec3 softenGlare(vec3 color) {
      float night = 1.0 - smoothstep(0.18, 0.84, u_pocket.r);
      float level = dot(color, vec3(0.213, 0.715, 0.072));
      float high = max(level - 0.20, 0.0);
      float shoulder = high * high / (max(0.01, level) * (0.24 + high));
      return color - mix(color, vec3(level), 0.42) * shoulder * readingArea() * night;
    }
  `;

  const GLSL_HEADER = `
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
    uniform float u_applyPost;
    uniform float u_open;
    // Low-frequency pressure, treble, sustained energy and refrain lift.
    uniform vec4 u_music;
    uniform float u_travel;

    varying vec2 vUv;

    ${READING_LIGHT}

    #define PI 3.14159265359
    #define TAU 6.28318530718
    #define S(a,b,t) smoothstep(a,b,t)

    float noise(vec2 st) {
      return fract(sin(dot(st, vec2(12.9898, 78.233))) * 43758.5453);
    }

    vec2 centered(vec2 uv) {
      vec2 p = uv - 0.5;
      p.x *= u_resolution.x / max(u_resolution.y, 1.0);
      return p;
    }
  `;

  const GLSL_HELPERS = {
    ribbon: `
      // Active seconds, CSS width, lyric presence, stacked verses.
      uniform vec4 u_ribbon;
      uniform vec3 u_light[5];

      vec3 ribbonColor(float t) {
        vec3 lab = mix(u_light[0], u_light[1], smoothstep(0.0, 0.32, t));
        lab = mix(lab, u_light[2], smoothstep(0.18, 0.47, t));
        lab = mix(lab, u_light[3], smoothstep(0.35, 0.61, t));
        lab = mix(lab, u_light[4], smoothstep(0.515, 0.692, t));
        lab = mix(lab, u_light[0], smoothstep(0.668, 1.0, t));
        vec3 lms = lab.x + lab.y * vec3(0.39633778,-0.10556135,-0.08948418) + lab.z * vec3(0.21580376,-0.06385417,-1.29148555);
        vec3 rgb = mat3(4.07674166,-1.268438, -0.00419609,
                       -3.30771159, 2.6097574,-0.70341861,
                        0.23096993,-0.34131940,1.70761470) * (lms * lms * lms);
        rgb = max(rgb, vec3(0.0));
        return mix(rgb * 12.92, 1.055 * pow(rgb, vec3(1.0 / 2.4)) - 0.055, step(vec3(0.0031308), rgb));
      }

      float readingWeight(float x) {
        float w = clamp(u_lyricBand.z, 0.20, 0.41);
        return u_ribbon.z * (1.0 - smoothstep(w * 0.58, w + 0.22, abs(x - 0.5)));
      }

      // Bend the ribbon below the words before applying the material. The
      // original wave remains visible in the margins and in instrumental gaps.
      float ribbonTop(float x, float room) {
        float phase = TAU * u_ribbon.x / 9.0;
        float a = TAU * (x - 0.48) - phase;
        float wave = -0.178 * cos(a) + 0.044 * sin(a * 2.0 - phase + 0.32);
        float top = 0.484 + wave;
        return mix(top, 0.669 + 0.116 * u_ribbon.w + 0.44 * wave, room);
      }

      vec3 finishRibbon(vec3 color, vec2 uv) {
        float room = readingWeight(uv.x);
        float row = 1.0 - smoothstep(0.075, 0.225, abs(uv.y - u_lyricBand.y));
        float rows = 1.0 - smoothstep(0.27, 0.47, abs(uv.y - 0.5));
        float light = dot(color, vec3(0.213, 0.715, 0.072));
        float coverage = max(row, rows * u_ribbon.w);
        float shoulder = max(0.0, light - 0.115);
        color *= 1.0 - room * coverage * shoulder * shoulder / ((light + 0.001) * (shoulder + 0.097));
        // A fixed sub-LSB threshold prevents contours without crawling grain.
        float dither = fract(52.982 * fract(dot(floor(gl_FragCoord.xy), vec2(0.06711056, 0.00583715))));
        return color + (dither - 0.5) / 255.0;
      }
    `,
    radiance: `
      uniform float u_album;
      // An additive light source can exceed the full RGB range. Roll its
      // peak off as a unit before the reading pocket, avoiding false-colour
      // rings where separate channels would clip at different radii.
      vec3 radiance(vec3 color) {
        float peak = max(color.r, max(color.g, color.b));
        float high = max(peak - 0.65, 0.0);
        float loss = high * high / ((0.35 + high) * max(0.01, peak));
        return clamp(color * (1.0 - u_album * loss), 0.0, 1.0);
      }
    `,
    rot: `
      mat2 Rot(float a) {
        float s = sin(a);
        float c = cos(a);
        return mat2(c, -s, s, c);
      }
    `,
    advNoise: `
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
    `,
    fbm: `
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
    `,
    hash21: `
      float hash21(vec2 p) {
        p = fract(p * vec2(123.34, 456.21));
        p += dot(p, p + 45.32);
        return fract(p.x * p.y);
      }
    `,
    vnoise: `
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
    `,
    vfbm: `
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
    `,
    vfbm3: `
      float vfbm3(vec2 p) {
        const mat2 m = mat2(0.8, 0.6, -0.6, 0.8);
        float f = 0.5 * vnoise(p);
        p = m * p * 2.03 + vec2(1.7, 9.2);
        f += 0.25 * vnoise(p);
        p = m * p * 2.03 + vec2(1.7, 9.2);
        f += 0.125 * vnoise(p);
        return f / 0.875;
      }
    `,
  };

  const SHADER_SPECS = {
    [TYPE_NUMBER.linear]: {
      helpers: [],
      code: `
        vec3 shade(vec2 uv, float time) {
          float t = (uv.y * u_scale) + sin(uv.x * PI + time) * 0.1;
          t = clamp(t, 0.0, 1.0);
          return t < 0.5
            ? mix(u_color1, u_color2, t * 2.0)
            : mix(u_color2, u_color3, (t - 0.5) * 2.0);
        }
      `,
    },
    [TYPE_NUMBER.conic]: {
      helpers: [],
      code: `
        vec3 shade(vec2 uv, float time) {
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
      `,
    },
    [TYPE_NUMBER.animated]: {
      helpers: ['rot', 'advNoise'],
      code: `
        vec3 shade(vec2 uv, float time) {
          float ratio = u_resolution.x / max(u_resolution.y, 1.0);
          vec2 tuv = uv - 0.5;
          float degree = advancedNoise(vec2(u_time2 * 0.1, tuv.x * tuv.y));
          tuv.y *= 1.0 / ratio;
          tuv *= Rot(radians((degree - 0.5) * 720.0 * u_scale + 180.0));
          tuv.y *= ratio;
          float frequency = 5.0 * u_scale;
          // Neon: the two coloured banks compress towards their shared seam.
          float amplitude = 30.0 / (1.0 + 0.75 * u_music.x + 1.30 * u_music.w);
          float speed = u_time2 * 2.0 + u_travel * 0.45;
          tuv.x += sin(tuv.y * frequency + speed) / amplitude;
          tuv.y += sin(tuv.x * frequency * 1.5 + speed) / (amplitude * 0.5);
          vec3 layer1 = mix(u_color1, u_color2, S(-0.3, 0.2, (tuv * Rot(radians(-5.0))).x));
          vec3 layer2 = mix(u_color2, u_color3, S(-0.3, 0.2, (tuv * Rot(radians(-5.0))).x));
          float seam = 1.0 - S(-0.2, 0.05, tuv.y + (0.022 * u_music.z + 0.087 * u_music.w) * sin(tuv.x * 8.0 + speed));
          vec3 field = mix(layer1, layer2, seam);
          return field + (u_color1 + u_color3) * ((0.31 * u_music.y + 0.24 * u_music.x) * seam * (1.0 - seam));
        }
      `,
    },
    [TYPE_NUMBER.wave]: {
      helpers: [],
      code: `
        vec3 shade(vec2 uv, float time) {
          float y = uv.y;
          // Inferno: set three tides in motion at different depths. The
          // uppermost crest catches the bright attack without whitening the sea.
          float wave1 = sin(uv.x * PI * u_scale * 0.8 + u_time2 * 0.5 + u_travel * 0.10) * (0.1 + 0.043 * u_music.z);
          float wave2 = sin(uv.x * PI * u_scale * 0.5 + u_time2 * 0.3 + u_travel * 0.06) * (0.15 + 0.096 * u_music.w);
          float wave3 = sin(uv.x * PI * u_scale * 1.2 + u_time2 * 0.8 + u_travel * 0.27) * (0.2 + 0.042 * u_music.x);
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
          color += u_color3 * u_music.y * (1.0 - smoothstep(0.0, 0.085, abs(pattern - 0.55))) * 0.19;
          return clamp(color, 0.0, 1.0);
        }
      `,
    },
    [TYPE_NUMBER.silk]: {
      helpers: [],
      code: `
        uniform vec4 u_weave;
        vec3 shade(vec2 uv, float time) {
          vec2 fragCoord = uv * u_resolution;
          vec2 invResolution = 1.0 / max(u_resolution.xy, vec2(1.0));
          vec2 sheet = (fragCoord * 2.0 - u_resolution.xy) * invResolution;
          // The four cuts stay distinct at rest as well as on a beat. Keep
          // Cyber's original diagonal, curve Cosmic round a wide horizon,
          // turn Matrix on the warp and gather Plasma towards its base.
          vec2 centeredUv = sheet * u_weave.x
            + vec2(sheet.x * 0.78, sheet.y * 0.73 - 0.36 * sheet.x * sheet.x) * u_weave.y
            + vec2(sheet.y * 0.76, -sheet.x * 1.24 + 0.10 * sheet.y) * u_weave.z
            + vec2(sheet.y, (sheet.x - 0.17 * sheet.y) * (1.12 - 0.33 * sheet.y)) * u_weave.w;
          centeredUv *= u_scale;
          float dampening = 1.0 / (1.0 + u_scale * 0.1);
          float d = -u_time2 * 0.5;
          float a = 0.0;
          for (float i = 0.0; i < 8.0; ++i) {
            a += cos(i - d - a * centeredUv.x) * dampening;
            d += sin(centeredUv.y * i + a) * dampening;
          }
          d += u_time2 * 0.5;
          // Keep the nonlinear cloth simulation undisturbed. Displace the
          // reflected threads across it, not the camera or the lyric plane.
          vec2 p = uv * 2.0 - 1.0;
          vec2 axis = vec2(u_weave.x + p.x * u_weave.y + 0.24 * u_weave.w,
                           u_weave.x * 0.5 + p.y * u_weave.y - u_weave.z - u_weave.w);
          float thread = dot(p, axis) * 4.0 - u_travel;
          // The vertical threads run in columns. A plume opens from its foot.
          thread += u_weave.z * sin(p.x * 13.0) + u_weave.w * (3.0 * p.x * p.x);
          float sweep = sin(thread);
          // Cyber flows diagonally, Cosmic opens outwards, Matrix tracks
          // vertical filaments and Plasma lifts folds in a rising plume.
          vec2 foldMotion = vec2(u_weave.x - p.y * u_weave.y + p.x * u_weave.z,
                                 u_weave.w + p.x * u_weave.y - u_weave.z);
          centeredUv += foldMotion * (0.028 * u_music.z + 0.050 * u_music.x + 0.146 * u_music.w) * sweep;
          float billow = 0.11 * u_music.x + 0.25 * u_music.w;
          centeredUv += billow * vec2(p.x * u_weave.w, p.y * u_weave.y) * cos(thread * 0.5);
          d += (0.12 * u_music.z + 0.29 * u_music.w) * cos(thread);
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
          float pearl = smoothstep(0.64, 0.98, u_pocket.r);
          float ridge = smoothstep(0.52, 0.98, patterns.x * patterns.z);
          vec3 sheen = mix(u_color3, u_color2, u_weave.y);
          finalColor = mix(finalColor, sheen, (0.30 * u_music.y + 0.26 * u_music.w + 0.16 * u_music.x) * (0.18 + 0.82 * ridge) * (0.5 + 0.5 * sweep));
          float gloss = u_weave.y * 0.11 + u_weave.z * 0.16 * smoothstep(0.18, 0.9, patterns.y);
          finalColor = mix(finalColor, sheen, gloss);
          finalColor = mix(finalColor, u_color1, u_weave.w * 0.14 * (1.0 - uv.y));
          return mix(finalColor, originalPattern * finalColor, mix(0.30, 0.045, pearl));
        }
      `,
    },
    [TYPE_NUMBER.smoke]: {
      helpers: [],
      code: `
        uniform vec4 u_weave;
        vec3 shade(vec2 uv, float time) {
          float mr = max(min(u_resolution.x, u_resolution.y), 1.0);
          vec2 fragCoord = uv * u_resolution;
          vec2 p = (2.0 * fragCoord.xy - u_resolution.xy) / mr;
          p *= u_scale;
          // Purple vapour rolls upward. Ink spreads laterally and pools
          // at the edges. Integrate advection before adding small detail.
          float ink = u_weave.x;
          float iTime = u_time2 + u_travel * mix(0.21, 0.125, ink);
          for (int i = 1; i < 10; i++) {
            vec2 newp = p;
            float fi = float(i);
            newp.x += 0.6 / fi * sin(fi * p.y + iTime + 0.3 * fi) + 1.0;
            newp.y += 0.6 / fi * sin(fi * p.x + iTime + 0.3 * (fi + 10.0)) - 1.4;
            p = newp;
          }
          float curl = sin(p.x - p.y - u_travel);
          p += vec2(ink, ink - 1.0) * (0.245 * u_music.x + 0.67 * u_music.w) * curl;
          p.y += ink * (0.19 * u_music.x + 0.41 * u_music.w) * sin(p.x + u_travel * 0.58);
          float greenPattern = clamp(1.0 - sin(p.y + 0.08 * u_music.z * curl), 0.0, 1.0);
          float bluePattern = sin(p.x + p.y) * 0.5 + 0.5;
          vec3 color12 = mix(u_color1, u_color2, greenPattern);
          bluePattern += u_music.y * (0.56 - 1.06 * ink) * bluePattern * (1.0 - bluePattern);
          return clamp(mix(color12, u_color3, bluePattern), 0.0, 1.0);
        }
      `,
    },
    [TYPE_NUMBER.stripe]: {
      helpers: [],
      code: `
        vec3 shade(vec2 uv, float time) {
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
      `,
    },
    [TYPE_NUMBER.mesh]: {
      helpers: [],
      code: `
        vec3 shade(vec2 uv, float time) {
          float ratio = u_resolution.x / max(u_resolution.y, 1.0);
          vec2 p = vec2(uv.x * ratio, uv.y);
          float t = time * 0.6;
          vec2 c1 = vec2((0.3 + 0.25 * sin(t * 0.9)) * ratio, 0.4 + 0.3 * cos(t * 0.7));
          vec2 c2 = vec2((0.7 + 0.25 * cos(t * 0.8)) * ratio, 0.6 + 0.3 * sin(t * 1.1));
          vec2 c3 = vec2((0.5 + 0.3 * sin(t * 0.6 + 2.0)) * ratio, 0.5 + 0.35 * cos(t * 0.9 + 4.0));
          // Separate pigment pools drift through one another on the page.
          vec2 tide = vec2(cos(u_travel * 0.44), sin(u_travel * 0.44));
          c1 += tide * (0.058 * u_music.z + 0.33 * u_music.w);
          c2 -= tide * (0.082 * u_music.x + 0.29 * u_music.w);
          c3 += vec2(-tide.y, tide.x) * (0.045 * u_music.y + 0.27 * u_music.w);
          float falloff = 1.5 + u_scale * 2.5 + 2.5 * u_music.w;
          float w1 = exp(-falloff * dot(p - c1, p - c1)) * (1.0 + u_music.x * 0.82);
          float w2 = exp(-falloff * dot(p - c2, p - c2));
          float w3 = exp(-falloff * dot(p - c3, p - c3));
          float wBase = 0.08;
          vec3 base = mix(u_color1, u_color3, uv.y);
          vec3 color = (u_color1 * w1 + u_color2 * w2 + u_color3 * w3 + base * wBase) / (w1 + w2 + w3 + wBase);
          return clamp(color, 0.0, 1.0);
        }
      `,
    },
    [TYPE_NUMBER.aurora]: {
      helpers: ['advNoise', 'fbm'],
      code: `
        uniform float u_album;
        float auroraBloom(float x, float r) { float q = x / r; return exp(-q * q); }
        float auroraSheet(float d, float height, float folds, float turn) {
          float core = exp(-abs(d) / 0.022);
          float veil = exp(-max(d, 0.0) / height - max(-d, 0.0) / 0.086);
          return core * 0.22 * turn + veil * (0.48 + 0.48 * folds);
        }

        vec3 shade(vec2 uv, float time) {
          // Sculpted multi-curtain northern lights using official borealis colors:
          // crisp folding emerald-mint near curtain on the left, cobalt-indigo receding curtain on the right.
          float aspect = u_resolution.x / max(u_resolution.y, 1.0);
          float y = 1.0 - uv.y;
          float t = time * 0.42 + 0.32 * u_travel;
          float x = uv.x + (0.5 - y) * (0.14 + 0.11 * sin(5.2 * uv.x + 0.65 * y));
          float season = sin(t * 0.22);
          float warp = fbm(vec2(x * 3.5 * u_scale + t * 0.14, t * 0.09)) - 0.46;
          float pocket = auroraBloom(x - 0.20, 0.27);
          float turn = auroraBloom(x - 0.30 - season * 0.025, 0.095);
          float front = 0.22 + 0.56 * auroraBloom(x + 0.06, 0.39) + 0.078 * sin(x * 18.0 - 0.7 - season * 0.45) * pocket + warp * 0.30;
          float back = 0.15 + 0.38 * auroraBloom(x - 1.08, 0.31) - warp * 0.28;
          // A ripple runs down the near hem before reaching the far curtain.
          float roll = sin(10.0 * x - u_travel);
          front += (0.26 + 0.74 * pocket) * (0.055 * u_music.x + 0.123 * u_music.w) * roll;
          front += 0.095 * u_music.w * (1.0 - pocket);
          back -= sin(7.0 * x - u_travel + 1.25) * (0.027 * u_music.z + 0.085 * u_music.w);
          float turb = advancedNoise(vec2(x * 9.2 + 1.6, t * 0.11)) * 14.0;
          float fibers = x * min(aspect, 2.5) * 86.0 + turb + t * 0.32;
          float fold = 0.5 + 0.5 * sin(fibers + sin(fibers * 0.41) * 1.3);
          float ribs = fold * fold * (0.42 + 0.52 * pocket) + 0.18 * sin(17.0 * x + warp * 30.0);
          float nearWeight = 0.08 + 0.62 * pocket + 0.24 * auroraBloom(x - 0.62, 0.20);
          float mint = auroraSheet(front - y, 0.12 + 0.10 * pocket + 0.155 * u_music.w, ribs, turn) * nearWeight;
          mint *= 1.0 + 0.64 * ribs * u_music.y + 0.55 * u_music.w * (1.0 - roll);
          float returnHem = front + (0.064 + 0.080 * sin(16.5 * x + season * 0.58)) * pocket;
          mint += auroraSheet(returnHem - y, 0.095, 0.24 + 0.48 * ribs, turn) * pocket * 0.45;
          float right = auroraBloom(x - 0.92, 0.33);
          float indigo = auroraSheet(back - y, 0.19, 0.36 + 0.25 * sin(fibers * 0.51 + 1.65), auroraBloom(x - 0.92, 0.08)) * right * (0.66 + 0.46 * u_music.w + 0.22 * u_music.x);
          // Carry the two curtains into the horizon and the diffuse airglow.
          vec3 horizon = mix(vec3(0.028, 0.040, 0.108), u_color3 * 0.098, u_album);
          vec3 airglow = mix(vec3(0.010, 0.064, 0.068), u_color1 * 0.078, u_album);
          vec3 sky = u_color2 + horizon * (1.0 - y);
          sky += airglow * auroraBloom(front - y, 0.30) * nearWeight;
          return clamp(sky + u_color1 * mint * 0.92 + u_color3 * indigo, 0.0, 1.0);
        }
      `,
    },
    [TYPE_NUMBER.eclipse]: {
      helpers: ['radiance'],
      code: `
        vec3 shade(vec2 uv, float time) {
          vec2 p = centered(uv) * 2.0;
          float t = time * 0.6;
          float r = length(p);
          float a = atan(p.y, p.x);
          float radius = 0.58 / sqrt(max(u_scale, 0.05));
          // The dark disc stays centred. Only its penumbra and hot edge move.
          radius += 0.034 * u_music.x + 0.093 * u_music.w;
          float wobble = 0.007 * sin(a * 3.0 + t * 0.7) + 0.004 * sin(a * 5.0 - t * 0.5);
          float d = r - radius - wobble;
          float away = max(d, 0.0);
          float arc = 0.5 + 0.5 * cos(a - t * 0.35 - 1.2 - 0.31 * u_travel);
          arc *= arc;
          float outside = smoothstep(-0.05, 0.0, d);
          float plume = (0.5 + 0.5 * sin(7.0 * a - u_travel + 1.7 * sin(3.0 * a + t))) * arc;
          float corona = exp(-away * (6.5 - 4.0 * arc)) * outside *
            (1.0 + plume * (1.3 * u_music.w + 0.84 * u_music.x));
          float rim = exp(-abs(d) * (46.0 - 13.0 * u_music.y));
          float flare = exp(-away * (2.2 - 0.7 * u_music.w)) * arc * outside * (1.0 + 0.51 * u_music.z + 0.68 * u_music.x);
          vec3 color = u_color2 * (1.0 - 0.45 * smoothstep(0.0, 1.8, r));
          color *= mix(0.4, 1.0, smoothstep(-0.3, 0.02, d));
          color += u_color1 * (corona * (0.5 + 0.5 * arc) + flare * 0.35);
          color += u_color3 * (rim * (0.35 + 0.65 * arc) + corona * corona * arc * 0.55);
          return radiance(color);
        }
      `,
    },
    [TYPE_NUMBER.caustics]: {
      helpers: [],
      code: `
        uniform vec4 u_weave;
        vec3 shade(vec2 uv, float time) {
          // Lagoon ripples out from the centre; dense amber flows across
          // the light more slowly. Neither moves the viewing plane.
          float amber = u_weave.x;
          vec2 coord = centered(uv);
          vec2 current = mix(coord, vec2(0.55, -0.21), amber);
          float wave = sin(mix(length(coord), coord.y, amber) * 14.0 - u_travel * 1.45);
          coord += current * wave * (0.029 * u_music.x + 0.048 * u_music.w);
          coord.x += amber * (0.032 * u_music.x + 0.064 * u_music.w) * sin(5.0 * coord.y - 0.52 * u_travel);
          vec2 p = coord * TAU * 0.55 * u_scale - 250.0;
          vec2 i = p;
          float t = time * 0.6 + mix(0.11, 0.065, amber) * u_travel;
          float c = 1.0;
          const float inten = 0.005;
          for (int n = 0; n < 5; n++) {
            float tt = t * (1.0 - 3.5 / float(n + 1));
            i = p + vec2(cos(tt - i.x) + sin(tt + i.y), sin(tt - i.y) + cos(tt + i.x));
            vec2 divisor = max(abs(vec2(sin(i.x + tt), cos(i.y + tt))), vec2(0.00001));
            c += 1.0 / max(length(p * inten / divisor), 0.00001);
          }
          c /= 5.0;
          c = 1.17 - pow(c, 1.4);
          float light = pow(abs(c), 8.0) * (1.0 + 0.53 * u_music.y + 0.24 * u_music.z + 0.40 * u_music.w * wave);
          vec3 color = mix(u_color2, u_color1, clamp(light * 1.4 + uv.y * 0.3, 0.0, 1.0));
          color = mix(color, u_color3, clamp(light * light * 1.3, 0.0, 1.0));
          return clamp(color, 0.0, 1.0);
        }
      `,
    },
    [TYPE_NUMBER.nebula]: {
      helpers: ['hash21', 'vnoise', 'vfbm', 'vfbm3'],
      code: `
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

        vec3 shade(vec2 uv, float time) {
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
          float cloud = exp(-across * across * (1.1 - 0.45 * u_music.w));
          // A light front catches the dust, with nearer stars drifting
          // faster than the distant layer. Keep the gaseous structure fixed.
          float along = dot(p, vec2(0.89, -0.45));
          float wave = smoothstep(-0.36, 1.0, cos(4.0 * along - u_travel));
          filament *= 1.0 + wave * (0.43 * u_music.z + 0.91 * u_music.x);
          float glow = smoothstep(0.25, 0.7, gas) * cloud;
          float core = smoothstep(0.42, 0.74, gas) * cloud;
          vec3 light = mix(u_color1 * glow * 1.15, u_color3 * 1.15, core * core * 0.85)
                     + u_color3 * filament * glow * 0.4;
          light *= (1.0 - 0.6 * dust) * (1.0 + wave * (1.08 * u_music.w + 0.81 * u_music.x) - 0.3 * (1.0 - wave) * u_music.w);
          vec3 color = u_color2 * (0.3 + 0.5 * vfbm3(p * 0.7 + 7.0));
          vec2 drift = vec2(0.0025, -0.00125) * u_travel;
          float stars = starLayer(c + drift, 46.0, 0.1, time) + starLayer(c + 3.7 + drift * 4.0, 17.0, 0.05, time * 0.7) * 1.5;
          stars *= 1.0 + u_music.y * (0.24 + 0.56 * wave);
          color += mix(vec3(1.0), u_color3, 0.3) * stars * (1.0 - 0.85 * glow);
          color += 1.0 - exp(-light * 1.5);
          return clamp(color, 0.0, 1.0);
        }
      `,
    },
    [TYPE_NUMBER.rays]: {
      helpers: ['hash21', 'vnoise', 'radiance'],
      code: `
        vec3 shade(vec2 uv, float time) {
          vec2 p = centered(uv);
          float t = time * 0.6;
          vec2 source = vec2(0.18 * sin(t * 0.2 + 0.22 * u_travel), 0.78 + 0.12 * u_music.w);
          vec2 d = p - source;
          float angle = atan(d.x, -d.y);
          float dist = length(d);
          // Narrow shafts fan apart from the same point high above the lyric.
          float a = angle * (6.0 * u_scale) / (1.0 + 0.21 * u_music.w);
          a += sin(angle * 5.0 - u_travel * 0.64) * (0.12 * u_music.x + 0.34 * u_music.w);
          float shaft = vnoise(vec2(a + t * 0.15, t * 0.1)) * 0.6
                      + vnoise(vec2(a * 2.3 - t * 0.22, 3.0 + t * 0.07)) * 0.4;
          shaft = pow(shaft, 1.6);
          float falloff = exp(-dist * 1.35) * smoothstep(1.45, 0.2, abs(angle));
          float beam = shaft * falloff * (2.3 + 0.88 * u_music.x + 0.41 * u_music.z + 0.94 * u_music.w);
          beam *= 1.0 + 0.16 * u_music.y * smoothstep(0.48, 0.84, shaft);
          vec3 color = mix(u_color2 * 0.55, u_color2, uv.y);
          color += u_color1 * beam;
          color += u_color3 * (pow(beam, 2.5) * 0.9 + exp(-dist * 5.0) * 0.6);
          return radiance(color);
        }
      `,
    },
    [TYPE_NUMBER.topo]: {
      helpers: ['hash21', 'vnoise', 'vfbm'],
      code: `
        uniform float u_album;
        float topoHeight(vec2 p, float t) {
          return vfbm(p + vec2(t * 0.06, -t * 0.04));
        }

        vec3 shade(vec2 uv, float time) {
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
          // Keep contours crisp in the margins but quiet under the verses.
          float margin = smoothstep(0.35, 1.0, length((uv - 0.5) * vec2(2.8, 2.0)));
          line *= 1.0 - (0.60 + 0.16 * u_album) * (1.0 - margin);
          vec3 color = mix(u_color2, u_color1, smoothstep(0.25, 0.8, h));
          // Pass light from one contour to the next instead of shifting
          // the ten fine isolines back and forth on each drum transient.
          float crest = smoothstep(0.42, 1.0, cos(v * 1.38 - u_travel * 1.14)) * margin;
          float bank = exp(-distPx * (0.23 - 0.14 * u_music.w)) * crest * (0.40 * u_music.x + 0.53 * u_music.w);
          color += (u_color1 - u_color2) * crest * (0.21 * u_music.x + 0.37 * u_music.w);
          color = mix(color, u_color3, bank);
          color = mix(color, u_color3, line * (0.85 + 0.14 * u_music.y * crest - 0.08 * u_music.z * (1.0 - crest)));
          return clamp(color, 0.0, 1.0);
        }
      `,
    },
    [TYPE_NUMBER.glass]: {
      customMain: true,
      helpers: ['ribbon'],
      code: `
        void main() {
          float width = u_ribbon.y;
          float ribs = width / 60.0;
          float f = fract(vUv.x * ribs);
          float room = readingWeight(vUv.x);
          // A fixed 60 CSS px cylinder compresses a wider slice and slants it.
          // The ridge is discontinuous, while the light behind it is continuous.
          float x = vUv.x + (f - 0.5) * min(0.120, 1.36 / ribs);
          float slope = 0.239 + 0.018 * u_music.z;
          float y = 1.0 - vUv.y - (f - 0.5) * slope;
          float t = (y - ribbonTop(x, room) + 0.009 * u_music.x) / 0.40;
          // The core spans 40% of the height, with a soft falloff on either side.
          vec3 color = ribbonColor(0.20 + 0.56 * t);
          float pixel = ribs / u_resolution.x;
          float glint = 1.0 - smoothstep(0.0, max(0.090, pixel * 1.8), f);
          float shade = smoothstep(0.73, 1.0, f);
          float clear = 1.0 - 0.96 * room * (1.0 - smoothstep(0.09, 0.37, abs(vUv.y - 0.5)));
          color *= 1.0 - 0.16 * shade;
          color += vec3(0.96, 0.98, 1.0) * glint * (0.135 + 0.023 * u_music.y) * clear;
          gl_FragColor = vec4(finishRibbon(color, vUv), 1.0);
        }
      `,
    },
    [TYPE_NUMBER.billow]: {
      customMain: true,
      helpers: ['ribbon', 'hash21', 'vnoise'],
      code: `
        float cloud(vec2 p) {
          mat2 octave = mat2(1.60, 1.32, -1.32, 1.60);
          float h = 0.565 * vnoise(p);
          p = octave * p + 12.64;
          h += 0.257 * vnoise(p);
          p = octave * p + 7.28;
          h += 0.121 * vnoise(p);
          p = octave * p + 27.16;
          return h + 0.057 * vnoise(p) - 0.5;
        }

        void main() {
          float room = readingWeight(vUv.x);
          float top = mix(ribbonTop(vUv.x, room), 0.50 + 0.068 * room, 0.39);
          float y = 1.0 - vUv.y;
          float t = u_ribbon.x;
          vec2 p = vec2(vUv.x * u_resolution.x / u_resolution.y, y - 0.45 * top) / 0.31;
          vec2 drift = vec2(-t * 0.108, t * 0.074);
          vec2 warp = vec2(cloud(p + drift), cloud(p + vec2(4.12, 19.65) - drift.yx));
          vec2 q = p + warp * 1.24 + 0.47 * drift;
          float billow = cloud(q + 17.23);
          float light = cloud(q - vec2(0.0, 0.14) + 17.23);
          // Smaller eddies rise over the slow bank, with grazing light
          // on folds facing upwards. Keep the fine detail below the line.
          vec2 eddy = q * vec2(3.75, 2.6) + vec2(billow, light) * 3.15 + drift.yx;
          float wisp = cloud(eddy);
          float curl = vnoise(eddy * 2.85 + wisp * 4.5 + vec2(.0, t * .19)) - .5;
          float plume = wisp + .27 * curl;
          float rise = 0.88 * warp.x + 1.09 * billow + .33 * plume;
          float lift = 0.20 * clamp(rise * 1.95, -1.0, 1.0);
          float band = 0.20 + 0.60 * (y - top + lift * (1.0 - 0.39 * room) + u_music.z * 0.016) / 0.40;
          float shadow = clamp(0.94 + (billow - light) * 2.7 + plume * .53, .44, 1.09);
          float depth = smoothstep(0.60, 1.30, band + .16 * plume);
          float silver = min(band, 0.675) + 0.325 * depth;
          vec3 color = ribbonColor(silver);
          float relief = mix(1.0, shadow, smoothstep(0.32, 0.75, band) * (1.0 - depth));
          color *= relief;
          gl_FragColor = vec4(finishRibbon(color, vUv), 1.0);
        }
      `,
    },
    [TYPE_NUMBER.fold]: {
      helpers: ['rot'],
      code: `
        vec3 shade(vec2 uv, float time) {
          vec2 q = Rot(0.6 + 0.13 * u_music.w * sin(0.32 * u_travel)) * centered(uv) * 2.0 * u_scale;
          float t = time * 0.6;
          float pixel = 2.0 * u_scale / max(u_resolution.y, 1.0);
          vec3 color = mix(u_color2, u_color2 * 0.45, clamp(length(centered(uv)) * 1.3, 0.0, 1.0));
          for (int i = 0; i < 6; i++) {
            float fi = float(i);
            float bend = mod(fi, 2.0) * 2.0 - 1.0;
            float crease = (fi - 2.5) * 0.4
                         + 0.26 * sin(q.x * (1.05 + 0.12 * fi) + fi * 1.9 + t * (0.25 + 0.05 * fi))
                         + 0.1 * bend * q.x * q.x;
            float flex = sin(q.x * 1.8 + fi * 0.83 - u_travel * 0.53);
            crease += flex * (0.03 * u_music.x + 0.087 * u_music.w);
            float s = q.y - crease;
            float pane = smoothstep(-pixel, pixel, s);
            float back = max(s, 0.0);
            float body = exp(-back * 1.7);
            float fresnel = exp(-back * (8.0 - 1.4 * u_music.z));
            float rim = exp(-back * 80.0);
            float inner = exp(-pow((back - 0.045) / 0.014, 2.0));
            float bloom = exp(-abs(s) * 20.0);
            vec3 tint = mix(u_color1, u_color3, clamp(fresnel * 0.6 + 0.08 + 0.14 * sin(fi * 2.1 + q.x * 0.8 + t * 0.2), 0.0, 1.0));
            vec3 light = tint * pane * (body * 0.42 + fresnel * 0.4)
                       + u_color3 * (pane * (rim * 0.6 + inner * (0.12 + 0.22 * u_music.y * abs(flex))) + bloom * 0.1);
            color += light * (1.0 - color);
          }
          return clamp(color, 0.0, 1.0);
        }
      `,
    },
    [TYPE_NUMBER.halftone]: {
      helpers: ['rot', 'hash21', 'vnoise', 'vfbm3'],
      code: `
        vec3 shade(vec2 uv, float time) {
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
          // Grade the actual dot screen, leaving open paper across the title,
          // bilingual lines and adjacent verses even on a paused first frame.
          float paper = readingArea();
          radius *= 1.0 - 0.75 * paper;
          // Modulate ink coverage at each dot centre, keeping the 30° screen
          // and the open paper behind the verse in exact registration.
          float pass = sin(cp.x * 9.0 + cp.y * 4.0 - u_travel * 1.35);
          radius *= 1.0 + (1.0 - paper) * (0.24 * u_music.x + 0.37 * u_music.w) * pass;
          radius += (1.0 - paper) * (0.17 * u_music.w + 0.06 * u_music.x) * (0.5 + 0.5 * pass);
          tint += (1.0 - paper) * (0.11 * u_music.y + 0.12 * u_music.z * pass);
          float pixel = cells / max(u_resolution.y, 1.0);
          float dotMask = 1.0 - smoothstep(radius - pixel, radius + pixel, length(f));
          vec3 ink = mix(u_color1, u_color3, smoothstep(0.4, 0.65, tint));
          return mix(u_color2, ink, dotMask * (1.0 - 0.90 * paper));
        }
      `,
    },
    [TYPE_NUMBER.prism]: {
      helpers: [],
      code: `
        float prismBand(float x) {
          float w = 0.5 + 0.5 * cos(TAU * x);
          return w * w * w;
        }

        vec3 shade(vec2 uv, float time) {
          vec2 p = centered(uv) * (1.15 * u_scale);
          float t = time * 0.5;
          vec2 q = p;
          q += 0.38 * vec2(sin(q.y * 1.7 + t * 0.6), cos(q.x * 1.3 - t * 0.5));
          q += 0.22 * vec2(sin(q.y * 3.1 - t * 0.4 + 1.3), cos(q.x * 2.7 + t * 0.3 + 2.1));
          float base = dot(q, vec2(0.75, 0.66)) * 0.85 + t * 0.06 + 0.023 * u_travel;
          float spread = 0.13 + 0.05 * sin(q.x * 1.1 - q.y * 0.7 + t * 0.3);
          spread += 0.026 * u_music.x + 0.084 * u_music.w;
          vec3 beam = u_color1 * prismBand(base - spread)
                    + u_color2 * prismBand(base)
                    + u_color3 * prismBand(base + spread);
          float far = base * 0.5 + 0.31;
          vec3 ghost = u_color3 * prismBand(far - spread * 1.6)
                     + u_color2 * prismBand(far)
                     + u_color1 * prismBand(far + spread * 1.6);
          vec3 color = (u_color1 + u_color2 + u_color3) * 0.035;
          color += ghost * (0.22 + 0.24 * u_music.y + 0.14 * u_music.w);
          color += beam * (1.0 + 0.075 * u_music.z);
          return 1.0 - exp(-color * 1.2);
        }
      `,
    },
    [TYPE_NUMBER.dunes]: {
      helpers: ['hash21', 'vnoise', 'vfbm3'],
      code: `
        float duneCrest(float x, float seed) {
          float a = x * 1.1 + seed;
          return sin(a + 0.6 * sin(a)) * 0.6
               + sin(x * 2.3 + seed * 1.7) * 0.25
               + (vfbm3(vec2(x * 1.2, seed)) - 0.5) * 0.3;
        }

        vec3 shade(vec2 uv, float time) {
          float ratio = u_resolution.x / max(u_resolution.y, 1.0);
          vec2 p = vec2(uv.x * ratio, uv.y);
          float t = time * 0.8;
          vec3 haze = mix(u_color3, u_color1, 0.3);
          vec3 color = mix(u_color3, u_color1, smoothstep(0.5, 1.05, uv.y));
          vec2 sun = vec2(ratio * 0.7, 0.74 + 0.05 * u_music.z);
          color = mix(color, u_color3, exp(-length(p - sun) * 3.0) * 0.9);
          for (int i = 0; i < 5; i++) {
            float fi = float(i);
            float depth = fi / 4.0;
            float seed = fi * 3.3;
            float x = p.x * (0.95 + depth * 0.75) * u_scale + fi * 13.7 + t * (0.03 + depth * 0.09);
            // Wind passes over the foreground faster than distant crests.
            x += u_travel * (0.014 + depth * depth * 0.112);
            float amp = 0.1 + depth * (0.1 + 0.085 * u_music.w);
            float wind = sin(2.1 * x - u_travel * 0.79);
            float crest = 0.64 - depth * 0.6 + duneCrest(x, seed) * amp;
            crest += (0.024 + 0.054 * depth) * u_music.w * (0.9 + wind);
            crest += (0.010 + 0.024 * depth) * u_music.x * sin(2.6 * x - u_travel * 0.57);
            float d = crest - p.y;
            float below = smoothstep(-0.003, 0.003, d);
            float fall = max(d, 0.0);
            float sx = x + fall * (3.0 - depth * 1.4);
            float slope = duneCrest(sx + 0.04, seed) - duneCrest(sx - 0.04, seed);
            float lit = smoothstep(0.02, -0.02, slope);
            vec3 sunlit = mix(u_color1, u_color3, 0.12 + 0.3 * exp(-fall * 7.0));
            vec3 shadow = mix(u_color1 * 0.5, u_color2, depth * depth);
            vec3 layer = mix(shadow, sunlit, lit);
            layer = mix(layer, u_color3, exp(-fall * (60.0 - 18.0 * u_music.x - 24.0 * u_music.w)) * (0.25 + 0.35 * lit + 0.23 * u_music.y + 0.16 * u_music.w * wind));
            layer = mix(layer, haze, (1.0 - depth) * 0.45);
            color = mix(color, layer, below);
          }
          return clamp(color, 0.0, 1.0);
        }
      `,
    },
    [TYPE_NUMBER.horizon]: {
      helpers: [],
      code: `
        vec3 shade(vec2 uv, float time) {
          float x = uv.x - 0.5;
          float t = time * 0.5;
          float rise = 0.42 * u_scale + 0.054 * u_music.z + 0.175 * u_music.w;
          float body = rise + 0.15 * sin(x * 2.6 + t * 0.5 + 0.7) + 0.04 * sin(x * 5.3 - t * 0.35);
          float hot = rise * 0.32 + 0.1 * sin(x * 2.1 - t * 0.4 + 2.2) + 0.03 * sin(x * 4.7 + t * 0.3);
          float reflection = 0.5 + 0.5 * sin(x * 9.0 - u_travel);
          hot += (0.069 * u_music.x + 0.136 * u_music.w) * reflection;
          float glow = smoothstep(0.34, -0.3, uv.y - body);
          float core = smoothstep(0.26, -0.2, uv.y - hot);
          glow *= glow;
          core *= core;
          vec3 color = mix(u_color2, u_color2 * 0.6, uv.y);
          color = mix(color, u_color1, glow);
          color += u_color1 * glow * core * 0.35;
          // Softly compress extreme bottom white clipping into luminous twilight lilac so the bottom dock stays crisp
          color += u_color3 * core * (0.76 + 0.17 * u_music.y * reflection);
          return color / (vec3(1.0) + color * 0.22);
        }
      `,
    },
  };

  const GLSL_SINGLE_MAIN = `
    void main() {
      vec2 uv = 0.5 + (vUv - 0.5) * (1.0 - 0.062 * u_open);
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

      vec3 color = shade(uv, time);

      if (u_applyPost > 0.5) {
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

        color = softenGlare(color);
        if (u_noise > 0.001) {
          float grain = noise(vUv * 200.0 + time * 0.1);
          color *= (1.0 - u_noise * 0.4 + u_noise * grain * 0.4);
        }
      }

      gl_FragColor = vec4(clamp(color, 0.0, 1.0), 1.0);
    }
  `;

  const MORPH_FRAGMENT_SOURCE = `
    #ifdef GL_FRAGMENT_PRECISION_HIGH
      precision highp float;
    #else
      precision mediump float;
    #endif

    uniform sampler2D u_fromTex;
    uniform sampler2D u_toTex;
    uniform float u_time;
    uniform float u_mix;
    uniform float u_noise;
    uniform vec3 u_color3;
    uniform vec2 u_resolution;
    uniform vec3 u_pointer;
    uniform vec4 u_lyricBand;
    uniform vec3 u_wordFocus;
    uniform vec4 u_pocket;

    varying vec2 vUv;

    float noise(vec2 st) {
      return fract(sin(dot(st, vec2(12.9898, 78.233))) * 43758.5453);
    }

    vec2 centered(vec2 uv) {
      vec2 p = uv - 0.5;
      p.x *= u_resolution.x / max(u_resolution.y, 1.0);
      return p;
    }

    ${READING_LIGHT}
    ${GLSL_HELPERS.hash21}
    ${GLSL_HELPERS.vnoise}
    ${GLSL_HELPERS.vfbm3}

    void main() {
      vec2 uv = vUv;
      float time = u_time;
      float aspect = u_resolution.x / max(u_resolution.y, 1.0);

      if (u_wordFocus.z > 0.002) {
        vec2 wd = uv - u_wordFocus.xy;
        wd.x *= aspect;
        float wake = exp(-dot(wd, wd) * 4.4) * u_wordFocus.z;
        uv -= (uv - u_wordFocus.xy) * wake * 0.095;
      }

      if (u_pointer.z > 0.001) {
        vec2 d = uv - u_pointer.xy;
        d.x *= aspect;
        float lens = exp(-dot(d, d) * 6.5) * u_pointer.z;
        uv -= (uv - u_pointer.xy) * lens * 0.22;
      }

      vec3 from = texture2D(u_fromTex, vUv).rgb;
      vec3 to = texture2D(u_toTex, vUv).rgb;
      float front = vfbm3(centered(uv) * 2.5 + 3.0);
      float k = smoothstep(0.0, 1.0, clamp(u_mix * 1.7 - front * 0.7, 0.0, 1.0));
      vec3 color = mix(from, to, k);

      if (u_pocket.a > 0.002 && u_lyricBand.w > 0.002) {
        vec2 rel = uv - u_lyricBand.xy;
        float rx = rel.x / max(u_lyricBand.z * 1.38, 0.22);
        float ry = rel.y / 0.22;
        float pocket = exp(-(rx * rx + ry * ry * 1.35)) * u_lyricBand.w;
        color = mix(color, u_pocket.rgb, pocket * u_pocket.a);
        float halo = exp(-abs(length(vec2(rx * 0.72, ry * 0.85)) - 1.12) * 3.8) * u_wordFocus.z;
        color += u_color3 * halo * 0.032;
      }

      color = softenGlare(color);
      if (u_noise > 0.001) {
        float grain = noise(vUv * 200.0 + time * 0.1);
        color *= (1.0 - u_noise * 0.4 + u_noise * grain * 0.4);
      }

      gl_FragColor = vec4(clamp(color, 0.0, 1.0), 1.0);
    }
  `;

  const SINGLE_UNIFORM_NAMES = [
    'u_time', 'u_time2', 'u_color1', 'u_color2', 'u_color3', 'u_scale',
    'u_noise', 'u_resolution', 'u_pointer', 'u_lyricBand', 'u_wordFocus',
    'u_pocket', 'u_applyPost', 'u_open', 'u_album', 'u_music', 'u_travel', 'u_weave', 'u_ribbon', 'u_light[0]',
  ];

  const MORPH_UNIFORM_NAMES = [
    'u_fromTex', 'u_toTex', 'u_time', 'u_mix', 'u_noise', 'u_color3',
    'u_resolution', 'u_pointer', 'u_lyricBand', 'u_wordFocus', 'u_pocket',
  ];

  const normColor = ({ r, g, b }) => [r / 255, g / 255, b / 255];
  const lerp = (a, b, t) => a + (b - a) * t;
  const lerp3 = (a, b, t) => [lerp(a[0], b[0], t), lerp(a[1], b[1], t), lerp(a[2], b[2], t)];
  const lerp4 = (a, b, t) => [lerp(a[0], b[0], t), lerp(a[1], b[1], t), lerp(a[2], b[2], t), lerp(a[3], b[3], t)];

  function buildFragmentSource(typeNum) {
    const spec = SHADER_SPECS[typeNum] || SHADER_SPECS[TYPE_NUMBER.silk];
    const helpers = spec.helpers.map(name => GLSL_HELPERS[name]).join('\n');
    return `${GLSL_HEADER}\n${helpers}\n${spec.code}\n${spec.customMain ? '' : GLSL_SINGLE_MAIN}`;
  }

  // Four silk folds share a compiled program. Interpolate their coefficients
  // just like the colours, including when a second switch interrupts a morph.
  const WEAVE = {
    cyber:  [1, 0, 0, 0], cosmic: [0, 1, 0, 0],
    matrix: [0, 0, 1, 0], plasma: [0, 0, 0, 1],
    mono:   [1, 0, 0, 0], amber: [1, 0, 0, 0],
  };

  // OKLab conversion runs on sleeve changes only. Five stops suffice as
  // the tail returns to the same dark floor. The shader blends them in Lab.
  function toLab(color) {
    const [r, g, b] = color.map(x => x <= .04045 ? x / 12.92 : ((x + .055) / 1.055) ** 2.4);
    const l = Math.cbrt(.4122214708*r + .5363325363*g + .0514459929*b);
    const m = Math.cbrt(.2119034982*r + .6806995451*g + .1073969566*b);
    const s = Math.cbrt(.0883024619*r + .2817188376*g + .6299787005*b);
    return [.2104542553*l + .793617785*m - .0040720468*s,
      1.9779984951*l - 2.428592205*m + .4505937099*s,
      .0259040371*l + .7827717662*m - .808675766*s];
  }
  const iceLight = [[5,8,23], [11,31,134], [31,75,255], [141,176,255], [237,242,255]]
    .flatMap(c => toLab(c.map(x => x / 255)));

  function dissolveLight(a, b, t) {
    // During a material change either side may have no ribbon at all.
    if (!a || !b || a === b) return b || a;
    if (t <= 0) return a;
    if (t >= 1) return b;
    // Rotate chromatic pairs along the shorter hue arc. A direct chord
    // through grey makes complementary sleeves look muddy mid-transition.
    const lab = [];
    for (let i = 0; i < a.length; i += 3) {
      const x = a[i+1], y = a[i+2], u = b[i+1], v = b[i+2];
      const ca = Math.hypot(x, y), cb = Math.hypot(u, v);
      lab.push(lerp(a[i], b[i], t));
      if (Math.min(ca, cb) < .002) {
        lab.push(lerp(x, u, t), lerp(y, v, t));
      } else {
        const angle = Math.atan2(y, x) + t * Math.atan2(x*v - y*u, x*u + y*v);
        const c = lerp(ca, cb, t);
        lab.push(c * Math.cos(angle), c * Math.sin(angle));
      }
    }
    return lab;
  }

  function packConfig(stage) {
    const preset = window.focusCatalog.GRADFLOW_PRESETS[stage.gradflowPreset || stage.id]
      || window.focusCatalog.GRADFLOW_PRESETS.cyber;
    const silk = window.focusAlbum?.silkFor(stage);
    const material = preset.type === 'silk' ? null
      : window.focusSceneColors?.(stage.id, window.focusAlbum?.getPalette?.());
    const pt = silk?.pocketTint || material?.pocketTint || stage.pocketTint || [0.04, 0.05, 0.08];
    const stops = [normColor(preset.color1), normColor(preset.color2), normColor(preset.color3)];
    const [color1, color2, color3] = material?.colors || window.focusAlbum?.recolor(stops, stage) || stops;
    return {
      color1, color2, color3,
      light: preset.type === 'glass' || preset.type === 'billow'
        ? material?.ribbon?.flatMap(toLab) || iceLight : null,
      weave: WEAVE[stage.id] || [0, 0, 0, 0],
      album: Number(Boolean(material)),
      speed: preset.speed,
      scale: preset.scale,
      noise: silk ? (silk.paper ? .035 : .065) : preset.noise,
      paper: Number(silk?.paper ?? (stage.polarity === 'light')),
      type: TYPE_NUMBER[preset.type] ?? TYPE_NUMBER.silk,
      pocket: [pt[0], pt[1], pt[2], stage.pocketStrength ?? 0.16],
    };
  }

  let canvas = null;
  let gl = null;
  let parallelExt = null;
  let sharedVS = null;
  let buffer = null;
  let lost = false;
  let unavailable = false;
  let hasFrame = false;

  // Session cache: key -> { status: 'compiling'|'ready'|'failed', program, fs, uniforms, uniformNames }
  const programs = new Map();

  // Lazy offscreen FBO pair used only during 1400ms cross-type noise-front morphs
  let fboFrom = null;
  let fboTo = null;
  let fboW = 0;
  let fboH = 0;

  // Reduced-motion async compile watcher
  let readyWatchId = 0;
  let activeStageId = '';

  // Continuous live integration state (identical anti-jump design to GradFlow 0.4.0)
  let current = null;
  let fromCfg = null;
  let targetCfg = null;
  let transitionStart = 0;
  let mixStart = 0;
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
    music: [0, 0, 0, 0],
    travel: 0,
    ribbon: [0, 1, 1, 0],
    open: 0,
  };

  function releaseFBOs() {
    if (gl && !lost) {
      if (fboFrom) {
        gl.deleteFramebuffer(fboFrom.fb);
        gl.deleteTexture(fboFrom.tex);
      }
      if (fboTo) {
        gl.deleteFramebuffer(fboTo.fb);
        gl.deleteTexture(fboTo.tex);
      }
    }
    fboFrom = null;
    fboTo = null;
    fboW = 0;
    fboH = 0;
  }

  function createFBO(w, h) {
    const tex = gl.createTexture();
    gl.bindTexture(gl.TEXTURE_2D, tex);
    gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_MIN_FILTER, gl.NEAREST);
    gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_MAG_FILTER, gl.NEAREST);
    gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_WRAP_S, gl.CLAMP_TO_EDGE);
    gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_WRAP_T, gl.CLAMP_TO_EDGE);
    gl.texImage2D(gl.TEXTURE_2D, 0, gl.RGBA, w, h, 0, gl.RGBA, gl.UNSIGNED_BYTE, null);
    const fb = gl.createFramebuffer();
    gl.bindFramebuffer(gl.FRAMEBUFFER, fb);
    gl.framebufferTexture2D(gl.FRAMEBUFFER, gl.COLOR_ATTACHMENT0, gl.TEXTURE_2D, tex, 0);
    const complete = gl.checkFramebufferStatus(gl.FRAMEBUFFER) === gl.FRAMEBUFFER_COMPLETE;
    gl.bindFramebuffer(gl.FRAMEBUFFER, null);
    gl.bindTexture(gl.TEXTURE_2D, null);
    if (!complete) {
      gl.deleteFramebuffer(fb);
      gl.deleteTexture(tex);
      return null;
    }
    return { fb, tex };
  }

  function ensureFBOs(w, h) {
    if (fboFrom && fboTo && fboW === w && fboH === h) return true;
    releaseFBOs();
    fboFrom = createFBO(w, h);
    fboTo = fboFrom ? createFBO(w, h) : null;
    if (!fboFrom || !fboTo) {
      releaseFBOs();
      return false;
    }
    fboW = w;
    fboH = h;
    return true;
  }

  function initGLResources() {
    parallelExt = gl.getExtension('KHR_parallel_shader_compile');
    sharedVS = gl.createShader(gl.VERTEX_SHADER);
    if (!sharedVS) return false;
    gl.shaderSource(sharedVS, VERTEX_SOURCE);
    gl.compileShader(sharedVS);
    buffer = gl.createBuffer();
    if (!buffer) return false;
    gl.bindBuffer(gl.ARRAY_BUFFER, buffer);
    gl.bufferData(gl.ARRAY_BUFFER, new Float32Array([-1, -1, 3, -1, -1, 3]), gl.STATIC_DRAW);
    gl.enableVertexAttribArray(0);
    gl.vertexAttribPointer(0, 2, gl.FLOAT, false, 0, 0);
    return true;
  }

  function ensureGL() {
    if (gl && sharedVS && buffer && !lost) return true;
    if (unavailable || lost) return false;
    if (!canvas) {
      const targetCanvas = document.createElement('canvas');
      targetCanvas.setAttribute('aria-hidden', 'true');
      targetCanvas.addEventListener('webglcontextlost', (e) => {
        if (e.target !== canvas) return;
        e.preventDefault();
        lost = true;
        hasFrame = false;
        programs.clear();
        sharedVS = null;
        buffer = null;
        parallelExt = null;
        fboFrom = null;
        fboTo = null;
        fboW = 0;
        fboH = 0;
      });
      targetCanvas.addEventListener('webglcontextrestored', (e) => {
        if (e.target !== canvas) return;
        lost = false;
        if (initGLResources()) {
          requestProgram(state.type);
          document.dispatchEvent(new CustomEvent('focusbackgroundready', { detail: activeStageId }));
        }
      });
      canvas = targetCanvas;
    }
    if (!gl) {
      const tier = document.body?.dataset?.perfTier || 'high';
      gl = canvas.getContext('webgl', {
        alpha: false,
        antialias: false,
        depth: false,
        stencil: false,
        preserveDrawingBuffer: true,
        powerPreference: tier === 'high' ? 'high-performance' : 'low-power',
      });
    }
    if (!gl || !initGLResources()) {
      unavailable = true;
      return false;
    }
    return true;
  }

  function finalizeProgram(key, entry) {
    const linked = gl.getProgramParameter(entry.program, gl.LINK_STATUS);
    if (entry.fs) {
      if (!linked) {
        console.error(`GradFlow shader [${key}] link error:`,
          gl.getProgramInfoLog(entry.program), gl.getShaderInfoLog(entry.fs));
      }
      gl.deleteShader(entry.fs);
      entry.fs = null;
    }
    if (!linked) {
      gl.deleteProgram(entry.program);
      entry.program = null;
      entry.status = 'failed';
      return null;
    }
    entry.uniforms = Object.fromEntries(
      entry.uniformNames.map(name => [name, gl.getUniformLocation(entry.program, name)])
    );
    entry.status = 'ready';
    return entry;
  }

  function requestProgram(key) {
    if (!ensureGL()) return null;
    const existing = programs.get(key);
    if (existing) {
      if (existing.status === 'ready') return existing;
      if (existing.status === 'failed') return null;
      if (parallelExt && !gl.getProgramParameter(existing.program, parallelExt.COMPLETION_STATUS_KHR)) {
        return null;
      }
      return finalizeProgram(key, existing);
    }

    const isMorph = key === 'morph';
    const fragSrc = isMorph ? MORPH_FRAGMENT_SOURCE : buildFragmentSource(key);
    const fs = gl.createShader(gl.FRAGMENT_SHADER);
    const prog = gl.createProgram();
    if (!fs || !prog) {
      if (fs) gl.deleteShader(fs);
      if (prog) gl.deleteProgram(prog);
      return null;
    }
    gl.shaderSource(fs, fragSrc);
    gl.compileShader(fs);
    gl.attachShader(prog, sharedVS);
    gl.attachShader(prog, fs);
    gl.bindAttribLocation(prog, 0, 'position');
    gl.linkProgram(prog);

    const entry = {
      status: 'compiling',
      program: prog,
      fs,
      uniforms: null,
      uniformNames: isMorph ? MORPH_UNIFORM_NAMES : SINGLE_UNIFORM_NAMES,
    };
    programs.set(key, entry);

    // Non-blocking path: do NOT query LINK_STATUS until COMPLETION_STATUS_KHR is true.
    if (parallelExt && !gl.getProgramParameter(prog, parallelExt.COMPLETION_STATUS_KHR)) {
      return null;
    }
    return finalizeProgram(key, entry);
  }

  function hasCompilingProgram() {
    for (const entry of programs.values()) {
      if (entry.status === 'compiling') {
        if (parallelExt && gl && !lost && gl.getProgramParameter(entry.program, parallelExt.COMPLETION_STATUS_KHR)) {
          continue;
        }
        return true;
      }
    }
    return false;
  }

  function stopReadyWatch() {
    if (readyWatchId) {
      cancelAnimationFrame(readyWatchId);
      readyWatchId = 0;
    }
  }

  function scheduleReadyWatch(stageId, typeNum) {
    if (readyWatchId) return;
    const poll = () => {
      readyWatchId = 0;
      if (lost || unavailable || activeStageId !== stageId) return;
      const ready = requestProgram(typeNum);
      if (ready) {
        document.dispatchEvent(new CustomEvent('focusbackgroundready', { detail: stageId }));
      } else if (programs.get(typeNum)?.status === 'compiling') {
        readyWatchId = requestAnimationFrame(poll);
      }
    };
    readyWatchId = requestAnimationFrame(poll);
  }

  function bindSingleUniforms(entry, w, h, applyPost) {
    const u = entry.uniforms;
    gl.useProgram(entry.program);
    gl.uniform1f(u.u_time, state.time);
    gl.uniform1f(u.u_time2, state.time2);
    gl.uniform3fv(u.u_color1, current.color1);
    gl.uniform3fv(u.u_color2, current.color2);
    gl.uniform3fv(u.u_color3, current.color3);
    if (u.u_album) gl.uniform1f(u.u_album, current.album);
    gl.uniform1f(u.u_scale, current.scale);
    gl.uniform1f(u.u_noise, current.noise);
    gl.uniform2f(u.u_resolution, w, h);
    gl.uniform3fv(u.u_pointer, state.pointer);
    gl.uniform4fv(u.u_lyricBand, state.lyricBand);
    gl.uniform3fv(u.u_wordFocus, state.wordFocus);
    gl.uniform4fv(u.u_pocket, current.pocket);
    gl.uniform1f(u.u_applyPost, applyPost);
    gl.uniform1f(u.u_open, state.open);
    gl.uniform4fv(u.u_music, state.music);
    gl.uniform1f(u.u_travel, state.travel);
    if (u.u_ribbon) gl.uniform4fv(u.u_ribbon, state.ribbon);
    if (u['u_light[0]'] && current.light) gl.uniform3fv(u['u_light[0]'], current.light);
    if (u.u_weave) gl.uniform4fv(u.u_weave, current.weave);
  }

  function setStage(stage, instant = false) {
    activeStageId = stage?.id || '';
    stopReadyWatch();
    const next = packConfig(stage);
    if (!current || instant) {
      current = next;
      fromCfg = next;
      targetCfg = next;
      state.type = next.type;
      state.prevType = next.type;
      state.mix = 1;
      transitionStart = 0;
    } else {
      fromCfg = {
        color1: [...current.color1],
        color2: [...current.color2],
        color3: [...current.color3],
        light: current.light,
        weave: current.weave,
        album: current.album,
        speed: current.speed,
        scale: current.scale,
        noise: current.noise,
        paper: current.paper,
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
      // A late sleeve can change only colours in the middle of a texture
      // morph. Continue from the visible noise front instead of replaying it.
      mixStart = state.mix;
    }
    // Kick off async compilation immediately on stage select so it runs in parallel with DOM/dissolve.
    if (ensureGL()) {
      requestProgram(state.type);
      if (state.prevType !== state.type) requestProgram('morph');
    }
  }

  function prewarm(stageOrType) {
    if (unavailable || lost) return;
    if (!gl && (document.body?.dataset?.perfTier || 'high') !== 'high') return;
    if (!ensureGL() || !parallelExt) return;
    if (hasCompilingProgram()) return;
    let typeNum = TYPE_NUMBER.silk;
    if (typeof stageOrType === 'number') {
      typeNum = stageOrType;
    } else if (typeof stageOrType === 'string') {
      typeNum = TYPE_NUMBER[stageOrType] ?? TYPE_NUMBER.silk;
    } else if (stageOrType && typeof stageOrType === 'object') {
      const preset = window.focusCatalog?.GRADFLOW_PRESETS?.[stageOrType.gradflowPreset || stageOrType.id];
      typeNum = TYPE_NUMBER[preset?.type || stageOrType.shaderType] ?? TYPE_NUMBER.silk;
    }
    if (!programs.has(typeNum)) {
      requestProgram(typeNum);
    } else if (!programs.has('morph')) {
      requestProgram('morph');
    }
  }

  function setPointer(u, v, active) {
    if (active) {
      state.pointerTarget[0] = u;
      state.pointerTarget[1] = v;
      if (state.pointer[2] < .01) {
        state.pointer[0] = u;
        state.pointer[1] = v;
      }
    }
    state.pointerTarget[2] = active ? 1 : 0;
  }

  function updateCoupling(dt, coupling, reduced) {
    if (!current) return;
    // Smooth transition interpolation
    if (transitionStart > 0) {
      const elapsed = performance.now() - transitionStart;
      // The media query can already match in the final animation frame
      // before its change event. A paused viewer may never draw another.
      const raw = reduced ? 1 : Math.min(1, elapsed / transitionDuration);
      const ease = raw * raw * (3 - 2 * raw);
      current = {
        color1: lerp3(fromCfg.color1, targetCfg.color1, ease),
        color2: lerp3(fromCfg.color2, targetCfg.color2, ease),
        color3: lerp3(fromCfg.color3, targetCfg.color3, ease),
        light: dissolveLight(fromCfg.light, targetCfg.light, ease),
        weave: lerp4(fromCfg.weave, targetCfg.weave, ease),
        album: lerp(fromCfg.album, targetCfg.album, ease),
        speed: lerp(fromCfg.speed, targetCfg.speed, ease),
        scale: lerp(fromCfg.scale, targetCfg.scale, ease),
        noise: lerp(fromCfg.noise, targetCfg.noise, ease),
        paper: lerp(fromCfg.paper, targetCfg.paper, ease),
        type: targetCfg.type,
        pocket: lerp4(fromCfg.pocket, targetCfg.pocket, ease),
      };
      if (state.prevType !== state.type) state.mix = lerp(mixStart, 1, raw);
      if (raw >= 1) {
        transitionStart = 0;
        state.mix = 1;
        state.prevType = state.type;
        current = targetCfg;
        releaseFBOs();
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
    state.open = reduced ? 0 : coupling?.open ?? 0;
    state.speedMultiplier = lerp(state.speedMultiplier, targetSpeedMult * (coupling?.flow ?? 1), kSpeed);

    if (!reduced) {
      const effSpeed = current.speed * state.speedMultiplier;
      state.time += dt * effSpeed;
      state.time2 += dt * effSpeed * current.speed;
    }

    // Damped pointer & lyric focus tracking
    const kPtr = 1 - Math.exp(-dt * (state.pointerTarget[2] ? 34 : 6));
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

  function follow(value, target, dt, attack, release) {
    const level = Number.isFinite(target) ? Math.min(1, Math.max(0, target)) : 0;
    return lerp(value, level, 1 - Math.exp(-dt / (value < level ? attack : release)));
  }

  function updateMusic(dt, music, reduced, paused) {
    const m = state.music;
    if (reduced) {
      m.fill(0);
      return;
    }
    if (paused) return;
    // Displace light quickly, but give large folds and cloud banks inertia.
    // Integrating distance means a beat can move a wave without rewinding
    // its crest when the drum falls silent.
    m[0] = follow(m[0], music?.kick, dt, .045, .13);
    m[1] = follow(m[1], music?.spark, dt, .036, .103);
    m[2] = follow(m[2], music?.energy, dt, .28, .47);
    m[3] = follow(m[3], music?.drive, dt, .19, .37);
    // Sustained lift carries the pattern further on each downbeat.
    // The phase never runs backwards as the envelope releases.
    state.travel += dt * (m[0] * (2.8 + 1.9 * m[3]) + m[2] * .52 + m[3] * 2.68);
  }

  function render(w, h, dt, stage, coupling, reduced, paused = false, targetMaxEdge = 0, music, followBeat = true, reading = 1) {
    if (w < 1 || h < 1) return null;
    if (!current) setStage(stage, true);
    updateCoupling(paused ? 0 : dt, coupling, reduced);
    updateMusic(Math.min(dt, .08), music, reduced || !followBeat, paused);
    // Layout and time are independent of the render scale, audio and lyric tempo.
    // Preserve both across framebuffer switches, including a paused resize.
    const ribbon = state.ribbon;
    if (!reduced && !paused) ribbon[0] += dt;
    ribbon[1] = w;
    const ease = reduced || paused || !hasFrame ? 1 : 1 - Math.exp(-dt * 6);
    ribbon[2] = lerp(ribbon[2], Number(reading > 0), ease);
    ribbon[3] = lerp(ribbon[3], Number(reading > 1), ease);
    if (!ensureGL() || lost) return null;

    let targetProg = requestProgram(state.type);
    const needMorph = state.mix < 0.999 && state.prevType !== state.type;
    const prevProg = needMorph ? requestProgram(state.prevType) : null;

    if (!targetProg) {
      if (programs.get(state.type)?.status !== 'compiling') {
        if (targetCfg) current = targetCfg;
        transitionStart = 0;
        state.mix = 1;
        state.prevType = state.type;
        releaseFBOs();
        return null;
      }
      if ((reduced || paused) && stage?.id && programs.get(state.type)?.status === 'compiling') {
        scheduleReadyWatch(stage.id, state.type);
      }
      // If a cross-type target is still compiling asynchronously, keep rendering prevProg smoothly
      // with the already-lerping palette instead of flashing back to 2D fallback.
      if (prevProg) {
        // Hold morph start until target shader finishes compiling so noise-front starts cleanly.
        if (transitionStart > 0) {
          transitionStart = performance.now();
          state.mix = 0;
        }
      } else {
        return null;
      }
    }

    // Adapt render buffer ceiling by performance tier and soft-focus target canvas size
    const tier = document.body?.dataset?.perfTier || 'high';
    const dprCap = tier === 'minimal' ? 0.65 : (tier === 'efficiency' ? 0.85 : (tier === 'balanced' ? 1.0 : 1.5));
    const tierMaxEdge = tier === 'minimal' ? 720 : (tier === 'efficiency' ? 960 : (tier === 'balanced' ? 1152 : 1360));
    const maxEdge = targetMaxEdge > 0 ? Math.min(tierMaxEdge, Math.max(256, targetMaxEdge)) : tierMaxEdge;
    const dpr = Math.min(window.devicePixelRatio || 1, dprCap);
    const rawW = w * dpr, rawH = h * dpr;
    const ratio = Math.min(1, maxEdge / Math.max(rawW, rawH));
    const pw = Math.max(1, Math.round(rawW * ratio));
    const ph = Math.max(1, Math.round(rawH * ratio));
    if (canvas.width !== pw || canvas.height !== ph) {
      canvas.width = pw;
      canvas.height = ph;
    }

    gl.bindBuffer(gl.ARRAY_BUFFER, buffer);
    gl.enableVertexAttribArray(0);
    gl.vertexAttribPointer(0, 2, gl.FLOAT, false, 0, 0);

    if (needMorph && targetProg && prevProg) {
      const morphProg = requestProgram('morph');
      if (!morphProg && (reduced || paused) && stage?.id && programs.get('morph')?.status === 'compiling') {
        scheduleReadyWatch(stage.id, 'morph');
      }
      if (morphProg && ensureFBOs(pw, ph)) {
        gl.viewport(0, 0, pw, ph);

        gl.bindFramebuffer(gl.FRAMEBUFFER, fboFrom.fb);
        bindSingleUniforms(prevProg, w, h, 0.0);
        gl.drawArrays(gl.TRIANGLES, 0, 3);

        gl.bindFramebuffer(gl.FRAMEBUFFER, fboTo.fb);
        bindSingleUniforms(targetProg, w, h, 0.0);
        gl.drawArrays(gl.TRIANGLES, 0, 3);

        gl.bindFramebuffer(gl.FRAMEBUFFER, null);
        const u = morphProg.uniforms;
        gl.useProgram(morphProg.program);
        gl.activeTexture(gl.TEXTURE0);
        gl.bindTexture(gl.TEXTURE_2D, fboFrom.tex);
        gl.uniform1i(u.u_fromTex, 0);
        gl.activeTexture(gl.TEXTURE1);
        gl.bindTexture(gl.TEXTURE_2D, fboTo.tex);
        gl.uniform1i(u.u_toTex, 1);
        gl.uniform1f(u.u_time, state.time);
        gl.uniform1f(u.u_mix, state.mix);
        gl.uniform1f(u.u_noise, current.noise);
        gl.uniform3fv(u.u_color3, current.color3);
        gl.uniform2f(u.u_resolution, w, h);
        gl.uniform3fv(u.u_pointer, state.pointer);
        gl.uniform4fv(u.u_lyricBand, state.lyricBand);
        gl.uniform3fv(u.u_wordFocus, state.wordFocus);
        gl.uniform4fv(u.u_pocket, current.pocket);
        gl.drawArrays(gl.TRIANGLES, 0, 3);
        hasFrame = true;
        return canvas;
      }
      if (!morphProg && programs.get('morph')?.status === 'compiling') {
        transitionStart = performance.now();
        state.mix = 0;
        targetProg = null;
      } else {
        // A failed shader or framebuffer cannot recover on the following frame.
        transitionStart = 0;
        state.mix = 1;
        state.prevType = state.type;
        if (targetCfg) current = targetCfg;
        releaseFBOs();
      }
    }

    const activeProg = targetProg || prevProg;
    gl.bindFramebuffer(gl.FRAMEBUFFER, null);
    gl.viewport(0, 0, pw, ph);
    bindSingleUniforms(activeProg, w, h, 1.0);
    gl.drawArrays(gl.TRIANGLES, 0, 3);
    hasFrame = true;
    return canvas;
  }

  function drawFallback(ctx, w, h, stage, reduced) {
    const cfg = current || packConfig(stage);
    const channels = c => c.map(v => Math.round(v * 255)).join(',');
    // render() has already integrated the pose, even if WebGL is unavailable.
    // Reuse it for the fallback and its short dissolve into the compiled scene.
    const [kick, spark, energy, drive] = state.music;
    const sway = reduced ? 0 : Math.sin(state.time * 0.65 + state.travel * .22) * (0.18 + .16 * drive);
    // Keep the middle of the fallback on the same side of the ink as the
    // shader, including presets whose second stop is a bright highlight.
    const c1 = channels(cfg.color1);
    const c2 = channels(lerp3(cfg.color2, cfg.pocket, .58));
    const c3 = channels(cfg.color3);
    const grad = ctx.createLinearGradient(0, 0, w * (1 + sway), h * (1 - sway));
    grad.addColorStop(0, 'rgb(' + c1 + ')');
    grad.addColorStop(0.55, 'rgb(' + c2 + ')');
    grad.addColorStop(1, 'rgb(' + c3 + ')');
    ctx.fillStyle = grad;
    ctx.fillRect(0, 0, w, h);
    const x = w * (.28 + .14 * energy * Math.sin(state.travel));
    const y = h * (.34 + .19 * drive * Math.cos(state.travel * .5));
    const bloom = ctx.createRadialGradient(x, y, 0, x, y, Math.max(w, h) * (.65 + .19 * kick));
    bloom.addColorStop(0, 'rgba(' + c3 + ',' + (.34 + .09 * spark) + ')');
    bloom.addColorStop(1, 'rgba(' + c2 + ',0)');
    ctx.fillStyle = bloom;
    ctx.fillRect(0, 0, w, h);
  }

  function project(ctx, frame, sx, sy, sw, sh, dx, dy, dw, dh) {
    if (!hasFrame || !canvas || !canvas.width || !canvas.height) return false;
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
    prewarm,
    render,
    drawFallback,
    project,
    getCanvas: () => canvas,
    paperWeight: () => current?.paper ?? 0,
    resumeAfterPhoto(ms) {
      if (transitionStart > 0) transitionStart += ms;
    },
    isTransitioning: () => transitionStart > 0 || (state.mix < 0.999 && state.prevType !== state.type),
    isReady: (stage) => {
      if (!stage) return hasFrame;
      const preset = window.focusCatalog?.GRADFLOW_PRESETS?.[stage.gradflowPreset || stage.id];
      const typeNum = TYPE_NUMBER[preset?.type || stage.shaderType] ?? TYPE_NUMBER.silk;
      return programs.get(typeNum)?.status === 'ready';
    },
    deactivate() {
      stopReadyWatch();
      current = null;
      hasFrame = false;
      state.music.fill(0);
      state.travel = 0;
      state.ribbon[0] = 0;
      transitionStart = 0;
      state.mix = 1;
      state.prevType = state.type;
      releaseFBOs();
      const oldGl = gl;
      const oldCanvas = canvas;
      if (oldGl && !lost) {
        for (const entry of programs.values()) {
          if (entry.fs) oldGl.deleteShader(entry.fs);
          if (entry.program) oldGl.deleteProgram(entry.program);
        }
        if (sharedVS) oldGl.deleteShader(sharedVS);
        if (buffer) oldGl.deleteBuffer(buffer);
      }
      programs.clear();
      sharedVS = null;
      buffer = null;
      parallelExt = null;
      gl = null;
      canvas = null;
      lost = false;
      if (oldCanvas) oldCanvas.width = oldCanvas.height = 1;
      try {
        oldGl?.getExtension('WEBGL_lose_context')?.loseContext();
      } catch {}
    },
    getState: () => ({
      time: state.time,
      time2: state.time2,
      ribbonTime: state.ribbon[0],
      scale: current ? current.scale : 1,
      type: state.type,
      colors: current ? [current.color1, current.color2, current.color3] : null,
    }),
  };
})();
