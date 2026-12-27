import { useEffect, useMemo, useRef, useState } from 'react';
import { scrollChoreographer } from './scrollChoreographer';

/**
 * Ported GradFlow 0.4.0 WebGL shader canvas (GradFlow Copyright (c) Meer Bahadin, MIT).
 * Supports authentic Melos shaders: caustics, aurora, glass (reeded), silk, and mesh,
 * with Reading Envelope luminance clamping, pointer gravitational lens, noise-front
 * morphing, Interleaved Gradient Noise anti-banding, and triple offscreen sleep.
 */
export type GradFlowShaderKind = 'caustics' | 'aurora' | 'glass' | 'silk' | 'mesh';

const SHADER_INDEX: Record<GradFlowShaderKind, number> = {
  mesh: 0,
  caustics: 1,
  aurora: 2,
  glass: 3,
  silk: 4,
};

const VERTEX_SHADER = `
attribute vec2 a_pos;
varying vec2 vUv;
void main() {
  vUv = a_pos * 0.5 + 0.5;
  gl_Position = vec4(a_pos, 0.0, 1.0);
}
`;

const FRAGMENT_SHADER = `
#ifdef GL_FRAGMENT_PRECISION_HIGH
  precision highp float;
#else
  precision mediump float;
#endif

uniform float u_time;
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
uniform float u_readingEnvelope;
uniform float u_scrollShift;
uniform float u_intensity;

varying vec2 vUv;

#define PI 3.14159265359
#define TAU 6.28318530718
#define S(a,b,t) smoothstep(a,b,t)

vec2 hash(vec2 p) {
  p = vec2(dot(p, vec2(2127.1, 81.17)), dot(p, vec2(1269.5, 283.37)));
  return fract(sin(p) * 43758.5453);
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

float advancedNoise(vec2 p) {
  vec2 i = floor(p);
  vec2 f = fract(p);
  vec2 u = f * f * (3.0 - 2.0 * f);
  float n = mix(
    mix(dot(-1.0 + 2.0 * hash(i + vec2(0.0, 0.0)), f),
        dot(-1.0 + 2.0 * hash(i + vec2(1.0, 0.0)), f - vec2(1.0, 0.0)), u.x),
    mix(dot(-1.0 + 2.0 * hash(i + vec2(0.0, 1.0)), f - vec2(0.0, 1.0)),
        dot(-1.0 + 2.0 * hash(i + vec2(1.0, 1.0)), f - vec2(1.0, 1.0)), u.x),
    u.y
  );
  return 0.5 + 0.5 * n;
}

float fbm(vec2 p) {
  float value = 0.0;
  float amp = 0.5;
  for (int i = 0; i < 4; i++) {
    value += amp * advancedNoise(p);
    p *= 2.0;
    amp *= 0.5;
  }
  return value;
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

vec3 meshGradient(vec2 uv, float time) {
  float ratio = u_resolution.x / max(u_resolution.y, 1.0);
  vec2 p = vec2(uv.x * ratio, uv.y);
  float t = time * 0.55;
  vec2 c1 = vec2((0.20 + 0.075 * sin(t * 0.62 + u_scrollShift)) * ratio, 0.72 + 0.08 * cos(t * 0.46));
  vec2 c2 = vec2(0.51 * ratio, 0.33);
  vec2 c3 = vec2((0.78 + 0.08 * sin(t * 0.48 + 2.0)) * ratio, 0.64 + 0.12 * cos(t * 0.53 - u_scrollShift));
  float falloff = 1.35 + u_scale * 1.85;
  float w1 = exp(-falloff * dot(p - c1, p - c1));
  float w2 = exp(-falloff * dot(p - c2, p - c2));
  float w3 = exp(-falloff * dot(p - c3, p - c3));
  float wBase = 0.18;
  vec3 base = mix(u_color2, u_color2 * 0.65, uv.y);
  vec3 col = (u_color1 * w1 + u_color2 * w2 + u_color3 * w3 * 0.55 + base * wBase) / (w1 + w2 + w3 + wBase);
  return clamp(col, 0.0, 1.0);
}

vec3 causticsGradient(vec2 uv, float time) {
  vec2 p = centered(uv) * TAU * 0.55 * u_scale - 250.0;
  p.y += u_scrollShift * 1.6;
  vec2 i = p;
  float t = time * 0.58;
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
  vec3 col = mix(u_color2, u_color1, clamp(light * 1.4 + uv.y * 0.28, 0.0, 1.0));
  col = mix(col, u_color3, clamp(light * light * 1.25, 0.0, 1.0));
  return clamp(col, 0.0, 1.0);
}

float auroraBloom(float x, float r) {
  float q = x / r;
  return exp(-q * q);
}

float auroraSheet(float d, float height, float folds, float turn) {
  float core = exp(-abs(d) / 0.024);
  float veil = exp(-max(d, 0.0) / height - max(-d, 0.0) / 0.09);
  return core * 0.22 * turn + veil * (0.48 + 0.46 * folds);
}

vec3 auroraGradient(vec2 uv, float time) {
  float aspect = u_resolution.x / max(u_resolution.y, 1.0);
  float y = 1.0 - uv.y;
  float t = time * 0.42;
  float x = uv.x + (0.5 - y) * (0.14 + 0.11 * sin(5.2 * uv.x + 0.65 * y + u_scrollShift * 0.7));
  float season = sin(t * 0.22 + u_scrollShift * 0.8);
  float warp = fbm(vec2(x * 3.4 * u_scale + t * 0.14, t * 0.09)) - 0.46;
  float pocket = auroraBloom(x - 0.22, 0.29);
  float turn = auroraBloom(x - 0.30 - season * 0.025, 0.095);
  float front = 0.22 + 0.54 * auroraBloom(x + 0.05, 0.39) + 0.075 * sin(x * 18.0 - 0.7 - season * 0.45) * pocket + warp * 0.28;
  float back = 0.16 + 0.36 * auroraBloom(x - 1.06, 0.31) - warp * 0.26;
  float turb = advancedNoise(vec2(x * 9.0 + 1.6, t * 0.11)) * 13.0;
  float fibers = x * min(aspect, 2.4) * 76.0 + turb + t * 0.32;
  float fold = 0.5 + 0.5 * sin(fibers + sin(fibers * 0.41) * 1.3);
  float ribs = fold * fold * (0.42 + 0.50 * pocket) + 0.18 * sin(17.0 * x + warp * 28.0);
  float nearWeight = 0.10 + 0.60 * pocket + 0.24 * auroraBloom(x - 0.62, 0.22);
  float mint = auroraSheet(front - y, 0.12 + 0.10 * pocket, ribs, turn) * nearWeight;
  float returnHem = front + (0.062 + 0.075 * sin(16.5 * x + season * 0.58)) * pocket;
  mint += auroraSheet(returnHem - y, 0.095, 0.24 + 0.46 * ribs, turn) * pocket * 0.42;
  float right = auroraBloom(x - 0.90, 0.34);
  float indigo = auroraSheet(back - y, 0.19, 0.36 + 0.25 * sin(fibers * 0.51 + 1.65), auroraBloom(x - 0.90, 0.08)) * right * 0.64;
  vec3 sky = u_color2 + u_color1 * 0.08 * (1.0 - y);
  return clamp(sky + u_color1 * mint * 0.88 + u_color3 * indigo * 0.72, 0.0, 1.0);
}

vec3 softField(vec2 p, float t) {
  float a = vfbm3(p * 0.9 + vec2(t * 0.08, t * 0.05 + u_scrollShift * 0.4));
  float b = vfbm3(p * 0.9 + vec2(4.1, 2.7) - vec2(t * 0.06, -t * 0.07));
  vec3 c = mix(u_color1, u_color2, smoothstep(0.3, 0.7, a));
  return mix(c, u_color3, smoothstep(0.45, 0.78, b) * 0.78);
}

vec3 glassGradient(vec2 uv, float time) {
  vec2 p = centered(uv) * 2.0;
  float ribs = 9.5 * u_scale;
  float x = p.x * ribs + u_scrollShift * 1.4;
  float f = fract(x) - 0.5;
  float bent = (floor(x) + 0.5 + sin(f * PI) * 1.65) / ribs;
  vec3 col = softField(vec2(bent, p.y), time);
  float edge = smoothstep(0.38, 0.5, abs(f));
  float sheen = pow(1.0 - abs(f) * 2.0, 4.0);
  col *= 1.0 - edge * 0.24;
  col += sheen * 0.075;
  return clamp(col, 0.0, 1.0);
}

vec3 silkGradient(vec2 uv, float time) {
  vec2 fragCoord = uv * u_resolution;
  vec2 invRes = 1.0 / max(u_resolution.xy, vec2(1.0));
  vec2 cUv = (fragCoord * 2.0 - u_resolution.xy) * invRes * u_scale;
  float damp = 1.0 / (1.0 + u_scale * 0.12);
  float d = -time * 0.35 - u_scrollShift * 0.6;
  float a = 0.0;
  for (float i = 0.0; i < 6.0; ++i) {
    a += cos(i - d - a * cUv.x) * damp;
    d += sin(cUv.y * i + a) * damp;
  }
  d += time * 0.35;
  vec3 pat = vec3(
    cos(cUv.x * d + a) * 0.5 + 0.5,
    cos(cUv.y * a + d) * 0.5 + 0.5,
    cos((cUv.x + cUv.y) * (d + a) * 0.5) * 0.5 + 0.5
  );
  vec3 c1 = mix(u_color1, u_color2, pat.x);
  vec3 c2 = mix(u_color2, u_color3, pat.y * 0.72);
  return clamp(mix(c1, c2, pat.z * 0.65), 0.0, 1.0);
}

vec3 evalShader(int kind, vec2 uv, float t) {
  if (kind == 1) return causticsGradient(uv, t);
  if (kind == 2) return auroraGradient(uv, t);
  if (kind == 3) return glassGradient(uv, t);
  if (kind == 4) return silkGradient(uv, t);
  return meshGradient(uv, t);
}

// Interleaved Gradient Noise for banding-free deep darks
float ign(vec2 fragCoord) {
  vec3 magic = vec3(0.06711056, 0.00583715, 52.9829189);
  return fract(magic.z * fract(dot(fragCoord, magic.xy)));
}

void main() {
  vec2 uv = vUv;
  float aspect = u_resolution.x / max(u_resolution.y, 1.0);

  // Melos pointer gravitational refractive lens
  if (u_pointer.z > 0.001) {
    vec2 d = uv - u_pointer.xy;
    d.x *= aspect;
    float lens = exp(-dot(d, d) * 6.5) * u_pointer.z;
    uv -= (uv - u_pointer.xy) * lens * 0.28;
  }

  vec3 col = evalShader(u_type, uv, u_time);
  if (u_mix < 0.999 && u_prevType != u_type) {
    vec3 prevCol = evalShader(u_prevType, uv, u_time);
    float front = vfbm3(uv * 3.2 + vec2(u_time * 0.08, -u_time * 0.05));
    float mask = S(front * 0.38, 0.62 + front * 0.38, u_mix);
    col = mix(prevCol, col, mask);
  }

  // Optional GradFlow.hlsl Reading Envelope: keep text & controls legible
  if (u_readingEnvelope > 0.01) {
    float reading = S(0.16, 0.36, vUv.x);
    float footer = S(0.68, 0.85, 1.0 - vUv.y);
    float gain = mix(0.74, 0.48, reading) * mix(1.0, 0.78, footer);
    col = mix(u_color2, col, mix(1.0, gain, u_readingEnvelope));
  }

  col *= u_intensity;

  // Anti-banding dither + subtle film grain
  float dither = (ign(gl_FragCoord.xy) - 0.5) / 255.0;
  if (u_noise > 0.001) {
    float g = hash21(floor(gl_FragCoord.xy * 0.5) + floor(u_time * 12.0));
    col *= 1.0 - u_noise * 0.14 + u_noise * g * 0.14;
  }

  gl_FragColor = vec4(clamp(col + dither, 0.0, 1.0), 1.0);
}
`;

function hexToRgb(hex: string): [number, number, number] {
  const clean = hex.replace('#', '');
  const full = clean.length === 3 ? clean.split('').map((c) => c + c).join('') : clean;
  const num = parseInt(full, 16);
  if (Number.isNaN(num)) return [0.1, 0.2, 0.4];
  return [((num >> 16) & 255) / 255, ((num >> 8) & 255) / 255, (num & 255) / 255];
}

function compileShader(gl: WebGLRenderingContext, type: number, src: string) {
  const shader = gl.createShader(type);
  if (!shader) return null;
  gl.shaderSource(shader, src);
  gl.compileShader(shader);
  if (!gl.getShaderParameter(shader, gl.COMPILE_STATUS)) {
    gl.deleteShader(shader);
    return null;
  }
  return shader;
}

export interface GradFlowCanvasProps {
  mode: GradFlowShaderKind;
  colors: [string, string, string];
  scale?: number;
  speed?: number;
  noise?: number;
  intensity?: number;
  readingEnvelope?: boolean;
  interactive?: boolean;
  scrollReactive?: boolean;
  maxDpr?: number;
  maxFps?: number;
  paused?: boolean;
  className?: string;
}

export function GradFlowCanvas({
  mode,
  colors,
  scale = 1.05,
  speed = 0.65,
  noise = 0.12,
  intensity = 1,
  readingEnvelope = false,
  interactive = true,
  scrollReactive = false,
  maxDpr = 0.9,
  maxFps = 36,
  paused = false,
  className = '',
}: GradFlowCanvasProps) {
  const canvasRef = useRef<HTMLCanvasElement>(null);
  const [generation, setGeneration] = useState(0);
  const refresh = useRef<(() => void) | null>(null);
  const [color1, color2, color3] = colors;
  const palette = useMemo(() => [color1, color2, color3].map(hexToRgb), [color1, color2, color3]);
  const configRef = useRef({ mode, palette, scale, speed, noise, intensity, readingEnvelope, paused });

  useEffect(() => {
    configRef.current = { mode, palette, scale, speed, noise, intensity, readingEnvelope, paused };
    refresh.current?.();
  }, [mode, palette, scale, speed, noise, intensity, readingEnvelope, paused]);

  useEffect(() => {
    const canvas = canvasRef.current;
    if (!canvas) return;

    const gl = canvas.getContext('webgl', {
      alpha: false,
      antialias: false,
      depth: false,
      stencil: false,
      preserveDrawingBuffer: false,
      powerPreference: 'low-power',
    });
    if (!gl) return;

    let lost = gl.isContextLost();
    let rafId = 0;
    const onLost = (event: Event) => {
      event.preventDefault();
      lost = true;
      if (rafId) cancelAnimationFrame(rafId);
      rafId = 0;
    };
    const onRestored = () => setGeneration(value => value + 1);
    canvas.addEventListener('webglcontextlost', onLost);
    canvas.addEventListener('webglcontextrestored', onRestored);
    const release = () => {
      canvas.removeEventListener('webglcontextlost', onLost);
      canvas.removeEventListener('webglcontextrestored', onRestored);
      // StrictMode and dependency changes can immediately reuse the same DOM
      // canvas. Only retire the actual detached surface after React commits.
      queueMicrotask(() => {
        if (canvas.isConnected) return;
        gl.getExtension('WEBGL_lose_context')?.loseContext();
        canvas.width = canvas.height = 0;
      });
    };
    if (lost) return release;
    const vs = compileShader(gl, gl.VERTEX_SHADER, VERTEX_SHADER);
    const fs = compileShader(gl, gl.FRAGMENT_SHADER, FRAGMENT_SHADER);
    if (!vs || !fs) {
      gl.deleteShader(vs ?? null);
      gl.deleteShader(fs ?? null);
      return release;
    }

    const program = gl.createProgram();
    if (!program) {
      gl.deleteShader(vs);
      gl.deleteShader(fs);
      return release;
    }
    gl.attachShader(program, vs);
    gl.attachShader(program, fs);
    gl.linkProgram(program);
    if (!gl.getProgramParameter(program, gl.LINK_STATUS)) {
      gl.deleteProgram(program);
      gl.deleteShader(vs);
      gl.deleteShader(fs);
      return release;
    }

    gl.useProgram(program);
    const buffer = gl.createBuffer();
    if (!buffer) {
      gl.deleteProgram(program);
      gl.deleteShader(vs);
      gl.deleteShader(fs);
      return release;
    }
    gl.bindBuffer(gl.ARRAY_BUFFER, buffer);
    // Single full-screen triangle (1 draw call, zero diagonal seam overdraw)
    gl.bufferData(gl.ARRAY_BUFFER, new Float32Array([-1, -1, 3, -1, -1, 3]), gl.STATIC_DRAW);
    const posLoc = gl.getAttribLocation(program, 'a_pos');
    gl.enableVertexAttribArray(posLoc);
    gl.vertexAttribPointer(posLoc, 2, gl.FLOAT, false, 0, 0);

    const loc = {
      time: gl.getUniformLocation(program, 'u_time'),
      color1: gl.getUniformLocation(program, 'u_color1'),
      color2: gl.getUniformLocation(program, 'u_color2'),
      color3: gl.getUniformLocation(program, 'u_color3'),
      scale: gl.getUniformLocation(program, 'u_scale'),
      type: gl.getUniformLocation(program, 'u_type'),
      prevType: gl.getUniformLocation(program, 'u_prevType'),
      mix: gl.getUniformLocation(program, 'u_mix'),
      noise: gl.getUniformLocation(program, 'u_noise'),
      resolution: gl.getUniformLocation(program, 'u_resolution'),
      pointer: gl.getUniformLocation(program, 'u_pointer'),
      readingEnvelope: gl.getUniformLocation(program, 'u_readingEnvelope'),
      scrollShift: gl.getUniformLocation(program, 'u_scrollShift'),
      intensity: gl.getUniformLocation(program, 'u_intensity'),
    };

    const pointerTarget = new Float32Array([0.5, 0.5, 0]);
    const pointerCurr = new Float32Array([0.5, 0.5, 0]);
    let scrollShift = 0;
    let visible = false;
    let skipped = false;
    let docHidden = document.hidden;
    const reducedQuery = window.matchMedia('(prefers-reduced-motion: reduce)');
    let reduced = reducedQuery.matches;
    let simTime = 1.6;
    let lastNow = performance.now();
    let lastDraw = 0;
    let rect = canvas.getBoundingClientRect();
    let pointerScrollY = window.scrollY;
    let firstVisibleFrame = true;
    let fromMode = configRef.current.mode;
    let toMode = fromMode;
    let mix = 1;
    const currentColors = configRef.current.palette.map((color) => [...color]);

    function resize() {
      if (!canvas || !gl) return;
      rect = canvas.getBoundingClientRect();
      const dpr = Math.min(window.devicePixelRatio || 1, maxDpr);
      const w = Math.max(64, Math.round(rect.width * dpr));
      const h = Math.max(48, Math.round(rect.height * dpr));
      if (canvas.width !== w || canvas.height !== h) {
        canvas.width = w;
        canvas.height = h;
      }
      gl.viewport(0, 0, canvas.width, canvas.height);
    }

    function drawFrame(now: number, force = false) {
      if (!gl || !canvas || lost || gl.isContextLost()) return;
      const cfg = configRef.current;
      const minInterval = 1000 / Math.max(1, maxFps);
      const elapsed = now - lastDraw;
      if (!force && elapsed + 0.05 < minInterval) return;

      const dt = Math.min(0.08, Math.max(0, (now - lastNow) / 1000));
      lastNow = now;
      lastDraw = force ? now : lastDraw + Math.max(1, Math.floor((elapsed + 0.05) / minInterval)) * minInterval;

      const still = reduced || cfg.paused;
      if (still || firstVisibleFrame) {
        fromMode = toMode = cfg.mode;
        mix = 1;
        pointerCurr[2] = pointerTarget[2] = 0;
      } else {
        simTime += dt * cfg.speed;
        if (mix === 1 && toMode !== cfg.mode) {
          fromMode = toMode;
          toMode = cfg.mode;
          mix = 0;
        }
        if (mix < 1) {
          // Reverse in place when a material is reselected mid-transition.
          const interrupted = cfg.mode !== fromMode && cfg.mode !== toMode;
          const forward = interrupted ? mix >= 0.5 : cfg.mode === toMode;
          mix = Math.min(1, Math.max(0, mix + (forward ? 1 : -1) * dt / (interrupted ? 0.18 : 0.62)));
          if (!forward && mix === 0) {
            toMode = fromMode;
            mix = 1;
          }
        }
      }

      const cAlpha = still || firstVisibleFrame ? 1 : 1 - Math.exp(-6 * dt);
      firstVisibleFrame = false;
      for (let i = 0; i < 3; i++) {
        for (let k = 0; k < 3; k++) {
          currentColors[i][k] += (cfg.palette[i][k] - currentColors[i][k]) * cAlpha;
        }
      }

      // Damped pointer gravitational lens
      const pAlpha = 1 - Math.exp(-8.5 * dt);
      pointerCurr[0] += (pointerTarget[0] - pointerCurr[0]) * pAlpha;
      pointerCurr[1] += (pointerTarget[1] - pointerCurr[1]) * pAlpha;
      if (!still) pointerCurr[2] += (pointerTarget[2] - pointerCurr[2]) * pAlpha;

      gl.uniform1f(loc.time, simTime);
      gl.uniform3fv(loc.color1, currentColors[0]);
      gl.uniform3fv(loc.color2, currentColors[1]);
      gl.uniform3fv(loc.color3, currentColors[2]);
      gl.uniform1f(loc.scale, cfg.scale);
      gl.uniform1i(loc.type, SHADER_INDEX[toMode]);
      gl.uniform1i(loc.prevType, SHADER_INDEX[fromMode]);
      gl.uniform1f(loc.mix, mix);
      gl.uniform1f(loc.noise, cfg.noise);
      gl.uniform2f(loc.resolution, canvas.width, canvas.height);
      gl.uniform3f(loc.pointer, pointerCurr[0], pointerCurr[1], pointerCurr[2]);
      gl.uniform1f(loc.readingEnvelope, Number(cfg.readingEnvelope));
      gl.uniform1f(loc.scrollShift, scrollShift);
      gl.uniform1f(loc.intensity, cfg.intensity);

      gl.drawArrays(gl.TRIANGLES, 0, 3);
    }

    function loop(now: number) {
      if (!gl || lost || gl.isContextLost()) { rafId = 0; return; }
      drawFrame(now, false);
      rafId = requestAnimationFrame(loop);
    }

    function kick() {
      const onScreen = visible && !skipped && !docHidden && !lost && !gl?.isContextLost();
      const animate = onScreen && !reduced && !configRef.current.paused;
      if (!animate && rafId) {
        cancelAnimationFrame(rafId);
        rafId = 0;
      }
      if (!onScreen) {
        firstVisibleFrame = true;
        return;
      }
      const now = performance.now();
      if (!rafId) lastNow = now;
      drawFrame(now, true);
      if (animate && !rafId) rafId = requestAnimationFrame(loop);
    }

    refresh.current = kick;
    resize();

    const ro = new ResizeObserver(() => {
      resize();
      kick();
    });
    ro.observe(canvas);

    const io = new IntersectionObserver(
      ([entry]) => {
        visible = entry.isIntersecting;
        kick();
      },
      { threshold: 0 },
    );
    io.observe(canvas);

    const onContentVis = (event: Event) => {
      const e = event as Event & { skipped?: boolean };
      skipped = Boolean(e.skipped);
      kick();
    };
    canvas.addEventListener('contentvisibilityautostatechange', onContentVis);

    const onVisibility = () => {
      docHidden = document.hidden;
      kick();
    };
    document.addEventListener('visibilitychange', onVisibility);

    const onReducedChange = (e: MediaQueryListEvent) => {
      reduced = e.matches;
      kick();
    };
    reducedQuery.addEventListener('change', onReducedChange);

    const layer = canvas.parentElement;
    const parent = layer?.getAttribute('aria-hidden') === 'true' ? layer.parentElement : layer;
    const onPointerMove = (e: PointerEvent) => {
      if (e.pointerType === 'touch' || reduced || configRef.current.paused) return;
      if (pointerScrollY !== window.scrollY) {
        rect = canvas.getBoundingClientRect();
        pointerScrollY = window.scrollY;
      }
      if (!rect.width || !rect.height) return;
      pointerTarget[0] = Math.min(1, Math.max(0, (e.clientX - rect.left) / rect.width));
      pointerTarget[1] = 1 - Math.min(1, Math.max(0, (e.clientY - rect.top) / rect.height));
      pointerTarget[2] = 0.85;
    };
    const onPointerEnter = (e: PointerEvent) => {
      rect = canvas.getBoundingClientRect();
      pointerScrollY = window.scrollY;
      onPointerMove(e);
    };
    const onPointerLeave = () => {
      pointerTarget[2] = 0;
    };
    if (interactive && parent) {
      parent.addEventListener('pointerenter', onPointerEnter, { passive: true });
      parent.addEventListener('pointermove', onPointerMove, { passive: true });
      parent.addEventListener('pointerleave', onPointerLeave, { passive: true });
    }

    const unsubScroll = scrollReactive
      ? scrollChoreographer.subscribe((state) => {
          if (!reduced && !configRef.current.paused) scrollShift = state.progress * 2.4;
        })
      : null;

    return () => {
      if (rafId) cancelAnimationFrame(rafId);
      refresh.current = null;
      ro.disconnect();
      io.disconnect();
      canvas.removeEventListener('contentvisibilityautostatechange', onContentVis);
      document.removeEventListener('visibilitychange', onVisibility);
      reducedQuery.removeEventListener('change', onReducedChange);
      if (interactive && parent) {
        parent.removeEventListener('pointerenter', onPointerEnter);
        parent.removeEventListener('pointermove', onPointerMove);
        parent.removeEventListener('pointerleave', onPointerLeave);
      }
      unsubScroll?.();
      release();
      if (lost || gl.isContextLost()) return;
      gl.deleteBuffer(buffer);
      gl.deleteProgram(program);
      gl.deleteShader(vs);
      gl.deleteShader(fs);
    };
  }, [interactive, scrollReactive, maxDpr, maxFps, generation]);

  return (
    <canvas
      ref={canvasRef}
      aria-hidden="true"
      style={{ background: `linear-gradient(148deg, color-mix(in srgb, ${color1} 50%, ${color2}), ${color2} 61%, color-mix(in srgb, ${color3} 20%, ${color2}))` }}
      className={'gradflow-canvas' + (className ? ' ' + className : '')}
    />
  );
}
