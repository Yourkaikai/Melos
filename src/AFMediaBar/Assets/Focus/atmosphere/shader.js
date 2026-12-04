// cadu.design, MIT. Upstream a94f0f5140b2b4ea557b531224f1f9f4716fe334. See LICENSE.txt.
(() => {
const ATMOSPHERE_VERTEX_SHADER = `
  attribute vec2 a_position;
  varying vec2 v_uv;

  void main() {
    v_uv = (a_position + 1.0) * 0.5;
    gl_Position = vec4(a_position, 0.0, 1.0);
  }
`;

const ATMOSPHERE_FRAGMENT_SHADER = `
  precision highp float;

  varying vec2 v_uv;
  uniform vec2 u_resolution;
  uniform float u_time;
  uniform float u_scroll;
  uniform vec2 u_pointer;
  uniform float u_pointer_presence;
  uniform vec2 u_seed;
  uniform float u_view_mode;

  uniform float u_time_scale;
  uniform float u_back_scale;
  uniform float u_front_scale;
  uniform float u_warp_strength;
  uniform float u_back_warp_mix;
  uniform float u_front_warp_mix;
  uniform vec2 u_back_cover;
  uniform vec2 u_front_cover;
  uniform vec2 u_dense_cover;
  uniform vec2 u_height_fade;

  uniform vec2 u_warp_drift_a;
  uniform vec2 u_warp_drift_b;
  uniform vec2 u_back_drift;
  uniform vec2 u_front_drift;
  uniform float u_warp_scroll;
  uniform float u_back_scroll;
  uniform float u_front_scroll;

  uniform vec2 u_light_step;
  uniform float u_back_shade_gain;
  uniform float u_front_shade_gain;
  uniform float u_back_highlight_weight;
  uniform float u_front_highlight_weight;
  uniform float u_dense_highlight_weight;
  uniform float u_shadow_weight;
  uniform float u_volume_samples;
  uniform float u_cobalt_weight;
  uniform float u_violet_weight;

  uniform vec3 u_color_base;
  uniform vec3 u_color_back;
  uniform vec3 u_color_cobalt;
  uniform vec3 u_color_back_lit;
  uniform vec3 u_color_front;
  uniform vec3 u_color_shadow;
  uniform vec3 u_color_rim;
  uniform vec3 u_color_dense;
  uniform vec3 u_color_violet;
  uniform vec3 u_color_pointer;

  uniform float u_grain_amount;
  uniform float u_grain_back_bias;
  uniform float u_grain_front_bias;
  uniform float u_vignette_dark;
  uniform float u_vignette_range;
  uniform float u_quiet_floor;
  uniform float u_quiet_range;
  uniform float u_pointer_inner;
  uniform float u_pointer_outer;

  float hash21(vec2 point) {
    vec3 p = fract(vec3(point.xyx) * 0.1031);
    p += dot(p, p.yzx + 33.33);
    return fract((p.x + p.y) * p.z);
  }

  float valueNoise(vec2 point) {
    vec2 cell = floor(point);
    vec2 local = fract(point);
    vec2 curve = local * local * (3.0 - 2.0 * local);
    float a = hash21(cell);
    float b = hash21(cell + vec2(1.0, 0.0));
    float c = hash21(cell + vec2(0.0, 1.0));
    float d = hash21(cell + vec2(1.0, 1.0));
    return mix(mix(a, b, curve.x), mix(c, d, curve.x), curve.y);
  }

  const mat2 octaveRotation = mat2(0.8, 0.6, -0.6, 0.8);

  float warpFbm(vec2 point) {
    float value = valueNoise(point) * 0.55;
    point = octaveRotation * point * 2.02 + vec2(7.2, 3.4);
    value += valueNoise(point) * 0.3;
    point = octaveRotation * point * 1.97 + vec2(-2.7, 8.1);
    value += valueNoise(point) * 0.15;
    return value;
  }

  float billow(vec2 point) {
    return 1.0 - abs(valueNoise(point) * 2.0 - 1.0);
  }

  float cloudFbm(vec2 point) {
    float value = billow(point) * 0.46;
    point = octaveRotation * point * 2.03 + vec2(11.3, 5.1);
    value += billow(point) * 0.26;
    point = octaveRotation * point * 1.99 + vec2(-4.2, 9.7);
    value += billow(point) * 0.14;
    point = octaveRotation * point * 2.01 + vec2(6.6, -3.8);
    value += billow(point) * 0.08;
    point = octaveRotation * point * 1.98 + vec2(-8.1, 2.4);
    value += billow(point) * 0.05;
    return value;
  }

  float softShade(vec2 origin, vec2 lightStep, float gain, float samples) {
    float density = cloudFbm(origin);
    float accum = 0.0;
    float count = max(samples, 1.0);
    for (int i = 0; i < 6; i++) {
      if (float(i) >= count) break;
      float t = (float(i) + 1.0) / count;
      float sampleDensity = cloudFbm(origin + lightStep * t);
      accum += density - sampleDensity;
    }
    return clamp((accum / count) * gain, -1.0, 1.0);
  }

  void main() {
    vec2 uv = v_uv;
    float aspect = u_resolution.x / max(u_resolution.y, 1.0);
    vec2 point = (uv - 0.5) * vec2(aspect, 1.0);
    float time = u_time * u_time_scale;
    vec2 field = point + u_seed;

    vec2 warpPoint = field - vec2(0.0, u_scroll * u_warp_scroll);
    float warpA = warpFbm(warpPoint * 0.9 + u_warp_drift_a * time);
    float warpB = warpFbm(warpPoint * 1.05 + u_warp_drift_b * time + vec2(4.7, 9.3));
    vec2 warp = (vec2(warpA, warpB) - 0.5) * u_warp_strength;

    vec2 lightStep = u_light_step;
    float samples = clamp(floor(u_volume_samples + 0.5), 1.0, 6.0);

    vec2 backPoint = (field - vec2(0.0, u_scroll * u_back_scroll)) * u_back_scale
      + warp * u_back_warp_mix + u_back_drift * time;
    float backDensity = cloudFbm(backPoint);
    float backMass = smoothstep(u_back_cover.x, u_back_cover.y, backDensity);
    float backShade = softShade(backPoint, lightStep * 1.4, u_back_shade_gain, samples);
    float backHighlight = max(backShade, 0.0) * backMass;

    vec2 frontPoint = (field - vec2(0.0, u_scroll * u_front_scroll)) * u_front_scale
      + warp * u_front_warp_mix + u_front_drift * time + vec2(3.1, -1.7);
    float frontDensity = cloudFbm(frontPoint);
    float frontMass = smoothstep(u_front_cover.x, u_front_cover.y, frontDensity);
    float frontDense = smoothstep(u_dense_cover.x, u_dense_cover.y, frontDensity);
    float frontShade = softShade(frontPoint, lightStep, u_front_shade_gain, samples);
    float highlight = max(frontShade, 0.0) * frontMass;
    float shadow = max(-frontShade, 0.0) * frontMass;

    float heightFade = smoothstep(u_height_fade.x, u_height_fade.y, uv.y);
    float cobaltSide = smoothstep(-0.84, 0.56, -point.x + point.y * 0.22);
    float violetSide = smoothstep(-0.62, 0.9, point.x - point.y * 0.18);

    vec2 pointerPoint = vec2(u_pointer.x * aspect, u_pointer.y);
    vec2 pointerUv = vec2(uv.x * aspect, uv.y);
    float pointerDistance = length(pointerUv - pointerPoint);
    float pointerGlow = (1.0 - smoothstep(u_pointer_inner, u_pointer_outer, pointerDistance))
      * u_pointer_presence;
    pointerGlow *= 0.36 + valueNoise(point * 3.2 + time * 0.4) * 0.24;

    vec3 color = u_color_base;
    color += u_color_back * backMass * (0.55 + heightFade * 0.45);
    color += u_color_cobalt * backMass * cobaltSide * u_cobalt_weight;
    color += u_color_back_lit * backHighlight * u_back_highlight_weight;
    color += u_color_front * frontMass * (0.4 + heightFade * 0.6);
    color -= u_color_shadow * shadow * heightFade * u_shadow_weight;
    color += u_color_rim * highlight * heightFade * u_front_highlight_weight;
    color += u_color_dense * highlight * frontDense * heightFade * u_dense_highlight_weight;
    color += u_color_violet * violetSide * frontMass * u_violet_weight;
    color += u_color_pointer * pointerGlow;

    float verticalQuiet = smoothstep(0.0, 0.26, uv.y) * smoothstep(1.02, 0.7, uv.y);
    color *= u_quiet_floor + verticalQuiet * u_quiet_range;

    vec2 centered = uv - 0.5;
    float vignette = smoothstep(0.96, 0.28, length(centered * vec2(0.82, 1.06)));
    color *= u_vignette_dark + vignette * u_vignette_range;

    float grainFine = hash21(gl_FragCoord.xy + 0.5) - 0.5;
    float grainFineB = hash21(gl_FragCoord.yx * vec2(1.73, 1.19) + vec2(97.0, 53.0)) - 0.5;
    float grainSoft = valueNoise(gl_FragCoord.xy * 0.92 + vec2(41.0, 173.0)) - 0.5;
    float grain = grainFine * 0.46 + grainFineB * 0.34 + grainSoft * 0.2;
    color *= 0.9;
    color += grain * (u_grain_amount + backMass * u_grain_back_bias + frontMass * u_grain_front_bias);

    if (u_view_mode > 0.5 && u_view_mode < 1.5) {
      float density = max(backMass, frontMass);
      color = vec3(density);
    } else if (u_view_mode > 1.5 && u_view_mode < 2.5) {
      color = vec3(
        clamp(highlight, 0.0, 1.0),
        clamp(backHighlight, 0.0, 1.0),
        clamp(shadow, 0.0, 1.0)
      );
    } else if (u_view_mode > 2.5) {
      color = vec3(backMass, frontMass, frontDense);
    }

    gl_FragColor = vec4(max(color, 0.0), 1.0);
  }
`;

window.focusMistShader={vertex:ATMOSPHERE_VERTEX_SHADER,fragment:ATMOSPHERE_FRAGMENT_SHADER};
})();
