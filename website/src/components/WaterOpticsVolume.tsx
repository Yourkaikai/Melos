import { watchPixelRatio } from '../motion/watchPixelRatio';
import { useEffect, useRef, useState } from 'react';
import { scrollChoreographer } from '../motion/scrollChoreographer';
import type { Locale } from '../data/content';

function roundedPath(ctx: CanvasRenderingContext2D, x: number, y: number, w: number, h: number, radius: number) {
  if (typeof ctx.roundRect === 'function') {
    ctx.roundRect(x, y, w, h, radius);
    return;
  }
  const r = Math.max(0, Math.min(radius, w / 2, h / 2));
  ctx.moveTo(x + r, y);
  ctx.arcTo(x + w, y, x + w, y + h, r);
  ctx.arcTo(x + w, y + h, x, y + h, r);
  ctx.arcTo(x, y + h, x, y, r);
  ctx.arcTo(x, y, x + w, y, r);
  ctx.closePath();
}

interface WaterOpticsVolumeProps {
  volume: number; // 0..100
  initialVolume?: number;
  onChange: (nextPercent: number) => void;
  onToggleMute: () => void;
  theme: 'dark' | 'light';
  locale: Locale;
  ariaLabel: string;
  ambientPaused?: boolean;
  macro?: boolean;
  /** True when mounted 1:1 inside the live taskbar capsule during wheel volume scroll */
  embedded?: boolean;
}

const SURFACE_SAMPLES = 96;
const SURFACE_INTERVALS = 80;
const PHYSICS_STEP = 1 / 120;
const RIPPLE_LIFETIME = 0.68;
const INLET_DURATION = 0.075;
const MAX_RIPPLES = 5;

function clamp(v: number, lo: number, hi: number) {
  return v < lo ? lo : v > hi ? hi : v;
}

function smoothStep(t: number) {
  const c = clamp(t, 0, 1);
  return c * c * (3 - 2 * c);
}

function easeOutCubic(t: number) {
  const inv = 1 - clamp(t, 0, 1);
  return 1 - inv * inv * inv;
}

function computeWaveEnvelope(fill: number) {
  const c = clamp(fill, 0, 1);
  return Math.sqrt(4 * c * (1 - c)) * smoothStep(Math.min(c, 1 - c) / 0.06);
}

/** Two fixed room windows from Melos `CapsuleVolumeWaterOverlay.Surface.cs` */
function windowLight(position: number) {
  const broad = (position - 0.53) / 0.135;
  const slim = (position - 0.82) / 0.043;
  return 0.84 * Math.exp(-broad * broad) + 0.88 * Math.exp(-slim * slim);
}

function lobe(x: number) {
  const v = Math.max(0, 1 - x * x);
  return v * v * v;
}

function buildInletProfile(direction: number) {
  const profile = new Float64Array(SURFACE_INTERVALS + 1);
  for (let i = 0; i <= SURFACE_INTERVALS; i++) {
    const x = (direction * (i / SURFACE_INTERVALS - 0.7) - 0.016) / 0.068;
    profile[i] =
      0.13 * (lobe(x) - 0.43 * lobe((x + 2) / 2.54) + 0.13 * lobe((x + 3) / 0.7));
  }
  return profile;
}

const LEFT_INLET = buildInletProfile(-1);
const RIGHT_INLET = buildInletProfile(+1);

type RGBA = readonly [number, number, number, number];
function rgba(c: RGBA, alphaScale = 1) {
  const a = clamp((c[3] / 255) * clamp(alphaScale, 0, 1), 0, 1);
  return `rgba(${c[0]},${c[1]},${c[2]},${a.toFixed(4)})`;
}

interface WaterPalette {
  isDark: boolean;
  chamberTop: RGBA;
  chamberBottom: RGBA;
  chamberInnerRim: RGBA;
  waterTop: RGBA;
  waterMid: RGBA;
  waterBottom: RGBA;
  backFill: RGBA;
  backRim: RGBA;
  wetVeil: RGBA;
  causticLight: RGBA;
  causticFloor: RGBA;
  meniscusHighlight: RGBA;
  meniscusShadow: RGBA;
  glassTopSheen: RGBA;
  rimWaterGlow: RGBA;
  chamberInk: RGBA;
  chamberInkLower: RGBA;
  chamberMuted: RGBA;
  waterInk: RGBA;
  waterMuted: RGBA;
}

/**
 * Exact OKLCH-resolved dark & light neutral-quartz palettes matching
 * Melos `CapsuleWaterPalettePolicy.cs` (NeutralQuartzHue = 220deg, C <= 0.015).
 */
const DARK_PALETTE: WaterPalette = {
  isDark: true,
  chamberTop: [25, 27, 30, 226],
  chamberBottom: [15, 16, 19, 238],
  chamberInnerRim: [214, 217, 221, 76],
  waterTop: [216, 221, 226, 68],
  waterMid: [192, 198, 204, 45],
  waterBottom: [195, 201, 206, 66],
  backFill: [214, 217, 221, 30],
  backRim: [244, 245, 247, 104],
  wetVeil: [240, 242, 245, 26],
  causticLight: [248, 250, 253, 180],
  causticFloor: [222, 232, 244, 203],
  meniscusHighlight: [255, 255, 255, 255],
  meniscusShadow: [2, 3, 4, 196],
  glassTopSheen: [255, 255, 255, 136],
  rimWaterGlow: [246, 248, 251, 206],
  chamberInk: [248, 249, 251, 255],
  chamberInkLower: [204, 207, 211, 255],
  chamberMuted: [204, 207, 211, 184],
  waterInk: [255, 255, 255, 255],
  waterMuted: [255, 255, 255, 212],
};

const LIGHT_PALETTE: WaterPalette = {
  isDark: false,
  chamberTop: [252, 253, 254, 228],
  chamberBottom: [240, 242, 245, 238],
  chamberInnerRim: [66, 70, 76, 82],
  waterTop: [150, 156, 163, 77],
  waterMid: [156, 162, 170, 84],
  waterBottom: [108, 113, 120, 101],
  backFill: [164, 169, 176, 50],
  backRim: [64, 69, 77, 112],
  wetVeil: [157, 162, 168, 42],
  causticLight: [255, 255, 255, 228],
  causticFloor: [255, 255, 255, 248],
  meniscusHighlight: [255, 255, 255, 255],
  meniscusShadow: [48, 56, 66, 188],
  glassTopSheen: [255, 255, 255, 204],
  rimWaterGlow: [60, 66, 74, 168],
  chamberInk: [15, 18, 22, 255],
  chamberInkLower: [47, 51, 58, 255],
  chamberMuted: [47, 51, 58, 168],
  waterInk: [7, 10, 15, 255],
  waterMuted: [7, 10, 15, 186],
};

interface SurfaceMode {
  height: number;
  velocity: number;
}

function advanceMode(m: SurfaceMode, dt: number, impulse: number, freq: number, damp: number) {
  m.velocity += impulse - dt * (freq * freq * m.height + 2 * damp * m.velocity);
  m.height += m.velocity * dt;
}

interface RippleWave {
  progress: number;
  direction: number;
  strength: number;
  active: boolean;
}

/**
 * 1:1 port of Melos's daily-use `CapsuleWaterPhysics.cs` + `CapsuleVolumeWaterOverlay.cs`
 * + `CapsuleVolumeWaterOverlay.Surface.cs`.
 *
 * Single continuous 3D perspective water surface (tight `_rear`/`_front` ribbon — ZERO second
 * floating layer), two fixed studio room window reflections (`WindowLight`), ray-projected curved
 * floor caustics, receding wet-glass film, blown-glass end-cap refraction arcs, horological
 * acoustic speaker glyph, capillary meniscus divider bead, and glass-etched per-digit odometer.
 */
class MelosWaterKernel {
  volumePercent = 65;
  prevVolumePercent = 65;
  digitRollProgress = 1;
  digitRollDirection = 0;
  digitRollDuration = 0.125;

  targetFill = 65 / 100;
  displayFill = 65 / 100;
  trailingFill = 65 / 100;
  fillVelocity = 0;

  impulseTarget = 0;
  flowImpulse = 0;
  sloshExcitation = 0;
  sloshEnergy = 0;
  scrollCadence = 0;
  visualKineticLift = 0;
  muteMorph = 0;
  fullBoundaryPulse = 0;
  emptyBoundaryPulse = 0;

  longWave: SurfaceMode = { height: 0, velocity: 0 };
  returnWave: SurfaceMode = { height: 0, velocity: 0 };
  capillaryWave: SurfaceMode = { height: 0, velocity: 0 };
  crossWave: SurfaceMode = { height: 0, velocity: 0 };
  modeScale = 1;
  surfaceScale = 1;

  leftPacket = new Float64Array(SURFACE_INTERVALS + 1);
  rightPacket = new Float64Array(SURFACE_INTERVALS + 1);
  ripples: RippleWave[] = Array.from({ length: MAX_RIPPLES }, () => ({
    progress: 0,
    direction: 0,
    strength: 0,
    active: false,
  }));

  triggerVolume(nextPct: number, deltaSteps: number, reducedMotion: boolean) {
    const clamped = clamp(Math.round(nextPct), 0, 100);
    const prev = this.volumePercent;
    const dir = deltaSteps > 0 ? 1 : deltaSteps < 0 ? -1 : clamped > prev ? 1 : clamped < prev ? -1 : 0;
    const pressingBoundary = clamped === prev && ((clamped === 100 && dir > 0) || (clamped === 0 && dir < 0));

    this.volumePercent = clamped;
    this.targetFill = clamped / 100;

    if (reducedMotion) {
      this.displayFill = this.targetFill;
      this.trailingFill = this.targetFill;
      this.fillVelocity = 0;
      this.prevVolumePercent = clamped;
      this.digitRollProgress = 1;
      this.muteMorph = clamped <= 0 ? 1 : 0;
      this.clearSurface();
      return;
    }

    if (clamped !== prev) {
      const sameDir = this.digitRollProgress < 0.92 && this.digitRollDirection === dir && dir !== 0;
      this.prevVolumePercent = prev;
      this.digitRollDirection = dir !== 0 ? dir : clamped > prev ? 1 : -1;
      this.digitRollProgress = sameDir ? 0.14 : 0;
      this.digitRollDuration = clamp(0.128 - this.scrollCadence * 0.052, 0.072, 0.128);
    }

    if (pressingBoundary) {
      if (dir > 0) this.fullBoundaryPulse = 1;
      else this.emptyBoundaryPulse = 1;
      return;
    }
    if (dir === 0) return;

    this.scrollCadence = clamp(this.scrollCadence + 0.34, 0, 1);
    const magnitude = Math.min(1, 0.48 + 0.16 * Math.abs(deltaSteps));
    const retained = dir * this.impulseTarget < 0 ? this.impulseTarget * 0.24 : this.impulseTarget;
    this.impulseTarget = clamp(retained + dir * magnitude, -1, 1);
    this.sloshExcitation = Math.min(1, this.sloshExcitation + magnitude * 0.78);
    this.spawnRipple(dir, magnitude);
  }

  /** Inject subtle physical slosh into the exact same longitudinal modes on cursor sweep */
  excitePointerSlosh(impulse: number) {
    const clamped = clamp(impulse, -0.55, 0.55);
    this.longWave.velocity += clamped * 0.42;
    this.returnWave.velocity += clamped * 0.24;
    this.crossWave.velocity += clamped * 0.16;
    this.sloshExcitation = Math.min(1, this.sloshExcitation + Math.abs(clamped) * 0.45);
  }

  spawnRipple(direction: number, strength: number) {
    let slot = 0;
    let oldest = -1;
    for (let i = 0; i < this.ripples.length; i++) {
      if (!this.ripples[i].active) {
        slot = i;
        break;
      }
      if (this.ripples[i].progress > oldest) {
        oldest = this.ripples[i].progress;
        slot = i;
      }
    }
    this.ripples[slot] = { progress: 0, direction, strength, active: true };
  }

  clearSurface() {
    for (const r of this.ripples) r.active = false;
    this.leftPacket.fill(0);
    this.rightPacket.fill(0);
    this.longWave = { height: 0, velocity: 0 };
    this.returnWave = { height: 0, velocity: 0 };
    this.capillaryWave = { height: 0, velocity: 0 };
    this.crossWave = { height: 0, velocity: 0 };
    this.surfaceScale = 0;
  }

  get settled() {
    return this.digitRollProgress >= 1 && this.sloshEnergy === 0 && this.sloshExcitation === 0 &&
      !this.fullBoundaryPulse && !this.emptyBoundaryPulse && this.flowImpulse === 0 &&
      this.muteMorph === (this.volumePercent <= 0 ? 1 : 0) && Math.abs(this.fillVelocity) < .001 &&
      Math.abs(this.displayFill - this.targetFill) < .0001 && Math.abs(this.trailingFill - this.targetFill) < .0001 &&
      [this.longWave, this.returnWave, this.crossWave, this.capillaryWave].every(w =>
        Math.abs(w.height) < .0005 && Math.abs(w.velocity) < .003) &&
      !this.ripples.some(w => w.active);
  }

  advance(elapsedSeconds: number, reducedMotion: boolean) {
    if (reducedMotion) {
      this.displayFill = this.targetFill;
      this.trailingFill = this.targetFill;
      this.muteMorph = this.volumePercent <= 0 ? 1 : 0;
      this.digitRollProgress = 1;
      this.prevVolumePercent = this.volumePercent;
      this.clearSurface();
      return;
    }

    const elapsed = Math.min(elapsedSeconds, 0.08);
    const steps = Math.max(1, Math.ceil(elapsed / PHYSICS_STEP));
    const dt = elapsed / steps;
    for (let s = 0; s < steps; s++) {
      this.advanceStep(dt);
    }
  }

  private advanceStep(dt: number) {
    this.scrollCadence *= Math.exp(-dt / 0.26);
    if (this.scrollCadence < 0.004) this.scrollCadence = 0;

    const springFreq = 15.6 + this.scrollCadence * 3.2;
    const springDamp = 0.74 + this.scrollCadence * 0.08;
    const disp = this.targetFill - this.displayFill;
    const accel = springFreq * springFreq * disp - 2 * springDamp * springFreq * this.fillVelocity;
    this.fillVelocity += accel * dt;
    this.displayFill += this.fillVelocity * dt;
    if (this.displayFill < 0) {
      this.displayFill = 0;
      if (this.fillVelocity < 0) this.fillVelocity *= -0.15;
    } else if (this.displayFill > 1) {
      this.displayFill = 1;
      if (this.fillVelocity > 0) this.fillVelocity *= -0.15;
    }

    if (this.displayFill >= this.trailingFill) {
      this.trailingFill = this.displayFill;
    } else {
      this.trailingFill += (this.displayFill - this.trailingFill) * (1 - Math.exp(-dt / 0.19));
    }

    this.impulseTarget *= Math.exp(-dt / 0.3);
    if (Math.abs(this.impulseTarget) < 0.003) this.impulseTarget = 0;
    this.sloshExcitation *= Math.exp(-dt / 0.26);
    if (this.sloshExcitation < 0.003) this.sloshExcitation = 0;

    const reversing = this.impulseTarget * this.flowImpulse < -0.001;
    const impulseTau = reversing
      ? 0.068
      : Math.abs(this.impulseTarget) > Math.abs(this.flowImpulse)
        ? 0.048
        : 0.36;
    this.flowImpulse += (this.impulseTarget - this.flowImpulse) * (1 - Math.exp(-dt / impulseTau));
    if (Math.abs(this.flowImpulse) < 0.002 && this.impulseTarget === 0) this.flowImpulse = 0;

    const targetSlosh = Math.min(
      1,
      Math.max(this.sloshExcitation, Math.abs(this.flowImpulse) * 0.86 + Math.abs(this.fillVelocity) * 0.48),
    );
    const sloshTau = targetSlosh > this.sloshEnergy ? 0.068 : 0.48;
    this.sloshEnergy += (targetSlosh - this.sloshEnergy) * (1 - Math.exp(-dt / sloshTau));
    if (this.sloshEnergy < 0.002 && targetSlosh < 0.002) this.sloshEnergy = 0;

    const targetLift = clamp(-this.flowImpulse * 0.78, -0.75, 0.65);
    this.visualKineticLift += (targetLift - this.visualKineticLift) * (1 - Math.exp(-dt / 0.065));

    const targetMute = this.volumePercent <= 0 ? 1 : 0;
    this.muteMorph += (targetMute - this.muteMorph) * (1 - Math.exp(-dt / 0.052));
    if (Math.abs(targetMute - this.muteMorph) < 0.003) this.muteMorph = targetMute;

    if (this.digitRollProgress < 1) {
      this.digitRollProgress = Math.min(1, this.digitRollProgress + dt / Math.max(0.05, this.digitRollDuration));
      if (this.digitRollProgress >= 1) this.prevVolumePercent = this.volumePercent;
    }

    this.fullBoundaryPulse = Math.max(0, this.fullBoundaryPulse - dt / 0.58);
    this.emptyBoundaryPulse = Math.max(0, this.emptyBoundaryPulse - dt / 0.42);

    this.advanceSurface(dt);
  }

  private advanceSurface(dt: number) {
    let inletImpulse = 0;
    for (let i = 0; i < this.ripples.length; i++) {
      const r = this.ripples[i];
      if (!r.active) continue;
      const age = r.progress * RIPPLE_LIFETIME;
      if (age < INLET_DURATION) {
        const start = age / INLET_DURATION;
        const end = Math.min(1, (age + dt) / INLET_DURATION);
        const fraction = end * end * (3 - 2 * end) - start * start * (3 - 2 * start);
        inletImpulse += r.direction * r.strength * fraction;
      }
      r.progress += dt / RIPPLE_LIFETIME;
      if (r.progress >= 1) r.active = false;
    }

    advanceMode(this.longWave, dt, -0.95 * inletImpulse, 8.3, 3.35);
    advanceMode(this.returnWave, dt, -0.78 * inletImpulse, 14.4, 3.85);
    advanceMode(this.capillaryWave, dt, 0.66 * inletImpulse, 20.1, 4.55);
    advanceMode(this.crossWave, dt, 0.32 * inletImpulse, 16.7, 4.8);

    // Advect traveling inlet packets
    const travel = 0.95 * SURFACE_INTERVALS * dt;
    const decay = Math.exp(-dt / 0.42);
    const leftWall = this.leftPacket[0];
    const rightWall = this.rightPacket[SURFACE_INTERVALS];
    for (let i = 0; i <= SURFACE_INTERVALS; i++) {
      const j = SURFACE_INTERVALS - i;
      const fromRight = i === SURFACE_INTERVALS ? 0.22 * rightWall : this.leftPacket[i + 1];
      const fromLeft = j === 0 ? 0.22 * leftWall : this.rightPacket[j - 1];
      this.leftPacket[i] =
        decay * (this.leftPacket[i] + travel * (fromRight - this.leftPacket[i])) + inletImpulse * LEFT_INLET[i];
      this.rightPacket[j] =
        decay * (this.rightPacket[j] + travel * (fromLeft - this.rightPacket[j])) + inletImpulse * RIGHT_INLET[j];
    }

    const amplitudeBound =
      Math.abs(this.longWave.height) +
      Math.abs(this.returnWave.height) +
      Math.abs(this.capillaryWave.height) +
      Math.abs(this.crossWave.height);
    const clearance = Math.min(this.displayFill, 1 - this.displayFill);
    this.modeScale = 0.14 / Math.max(0.14, amplitudeBound);
    this.surfaceScale = Math.min(1, clearance / 0.14);
  }

  sampleSurfaceDisplacement(position: number, depth = 0) {
    if (this.surfaceScale === 0) return 0;
    const d = clamp(depth, 0, 1);
    const u = clamp(position, 0, 1);
    const first = Math.cos(Math.PI * u);
    const second = 2 * first * first - 1;
    const third = (2 * second - 1) * first;
    const modeHeight =
      this.longWave.height * first +
      (this.returnWave.height + this.crossWave.height * (1 - 2 * d)) * second +
      this.capillaryWave.height * (1 - 0.25 * d) * third;
    const sample = u * SURFACE_INTERVALS;
    const lag = 1.65 * d;
    const packetHeight =
      this.samplePacket(this.leftPacket, sample - lag) + this.samplePacket(this.rightPacket, sample + lag);
    let height = this.modeScale * modeHeight + (1 - 0.2 * d) * packetHeight;
    const excess = Math.abs(height) - 0.11;
    if (excess > 0) {
      height = Math.sign(height) * (0.11 + (0.03 * excess) / (0.03 + excess));
    }
    return this.surfaceScale * height;
  }

  private samplePacket(packet: Float64Array, sample: number) {
    const s = clamp(sample, 0, SURFACE_INTERVALS);
    const i = Math.min(Math.floor(s), SURFACE_INTERVALS - 1);
    return packet[i] + (packet[i + 1] - packet[i]) * (s - i);
  }
}

export function WaterOpticsVolume({
  volume,
  initialVolume = volume,
  onChange,
  onToggleMute,
  theme,
  locale,
  ariaLabel,
  ambientPaused = false,
  macro = false,
  embedded = false,
}: WaterOpticsVolumeProps) {
  const wrapRef = useRef<HTMLDivElement>(null);
  const canvasRef = useRef<HTMLCanvasElement>(null);
  const sliderRef = useRef<HTMLInputElement>(null);
  const redraw = useRef<(() => void) | null>(null);
  const [rubberEdge, setRubberEdge] = useState<'none' | 'min' | 'max'>('none');
  const [dragging, setDragging] = useState(false);
  const kernelRef = useRef<MelosWaterKernel | null>(null);
  if (!kernelRef.current) {
    kernelRef.current = new MelosWaterKernel();
    kernelRef.current.triggerVolume(initialVolume, 0, true);
  }
  const stateRef = useRef({ theme, paused: ambientPaused });
  const lastHoverXRef = useRef<{ x: number; t: number } | null>(null);
  const touchGestureRef = useRef<{
    id: number;
    startX: number;
    startY: number;
    lastX: number;
    lastT: number;
    mode: 'pending' | 'horizontal' | 'vertical';
  } | null>(null);

  useEffect(() => {
    const k = kernelRef.current!;
    const diff = volume - k.volumePercent;
    const deltaSteps = diff === 0 ? 0 : Math.sign(diff) * Math.max(1, Math.round(Math.abs(diff) / 4));
    const reduced = typeof window !== 'undefined' && window.matchMedia('(prefers-reduced-motion: reduce)').matches;
    k.triggerVolume(volume, deltaSteps, reduced || ambientPaused);
    stateRef.current.theme = theme;
    stateRef.current.paused = ambientPaused;
    redraw.current?.();
  }, [volume, theme, ambientPaused]);

  const pointer = useRef<number | null>(null);
  const change = useRef(onChange);
  useEffect(() => { change.current = onChange; }, [onChange]);
  // Direct mouse-wheel volume scroll
  useEffect(() => {
    if (embedded) return;
    const el = wrapRef.current;
    if (!el) return;
    let edgeTimer = 0, accumulated = 0, lastWheel = -Infinity;
    function onWheel(e: WheelEvent) {
      if (!e.deltaY || Math.abs(e.deltaX) > Math.abs(e.deltaY) || e.ctrlKey || document.activeElement !== sliderRef.current) return;
      if (scrollChoreographer.scrolling) return;
      e.preventDefault();
      if (e.timeStamp - lastWheel > 220 || accumulated * e.deltaY < 0) accumulated = 0;
      lastWheel = e.timeStamp;
      accumulated += e.deltaY * (e.deltaMode === 1 ? 34 : e.deltaMode === 2 ? 100 : 1);
      const steps = Math.trunc(accumulated / 100);
      if (!steps) return;
      accumulated %= 100;
      const step = -4 * clamp(steps, -3, 3);
      const curr = kernelRef.current!.volumePercent;
      const next = clamp(curr + step, 0, 100);
      if (next === curr) {
        const reduced = window.matchMedia('(prefers-reduced-motion: reduce)').matches;
        kernelRef.current!.triggerVolume(curr, step > 0 ? 1 : -1, reduced || stateRef.current.paused);
        redraw.current?.();
        setRubberEdge(curr === 0 ? 'min' : 'max');
        window.clearTimeout(edgeTimer);
        edgeTimer = window.setTimeout(() => setRubberEdge('none'), 220);
        return;
      }
      change.current(next);
    }
    el.addEventListener('wheel', onWheel, { passive: false });
    return () => {
      window.clearTimeout(edgeTimer);
      el.removeEventListener('wheel', onWheel);
    };
  }, [embedded]);

  // 1:1 Melos CapsuleVolumeWaterOverlay renderer (scaled cleanly from canonical 46-DIP capsule geometry!)
  useEffect(() => {
    const canvas = canvasRef.current;
    if (!canvas) return;
    const ctx = canvas.getContext('2d');
    if (!ctx) return;

    const reducedQuery = window.matchMedia('(prefers-reduced-motion: reduce)');
    let reduced = reducedQuery.matches;
    let visible = false;
    let docHidden = document.hidden;
    let rafId = 0;
    let lastNow = performance.now();
    let lastRender = 0;

    // Scratch buffers matching CapsuleVolumeWaterOverlay.Surface.cs
    const frontX = new Float64Array(SURFACE_SAMPLES + 1);
    const frontY = new Float64Array(SURFACE_SAMPLES + 1);
    const rearX = new Float64Array(SURFACE_SAMPLES + 1);
    const rearY = new Float64Array(SURFACE_SAMPLES + 1);
    const bandTopY = new Float64Array(SURFACE_SAMPLES + 1);
    const bandBotY = new Float64Array(SURFACE_SAMPLES + 1);
    const slopeArr = new Float64Array(SURFACE_SAMPLES + 1);
    const reflArr = new Float64Array(SURFACE_SAMPLES + 1);
    const floorLight = new Float64Array(SURFACE_SAMPLES + 1);

    function resize() {
      if (!canvas) return;
      const rect = canvas.getBoundingClientRect();
      const dpr = Math.min(window.devicePixelRatio || 1, 2);
      const w = Math.max(200, Math.round(rect.width * dpr));
      const h = Math.max(46, Math.round(rect.height * dpr));
      if (canvas.width !== w || canvas.height !== h) {
        canvas.width = w;
        canvas.height = h;
      }
    }

    function readoutLightGain(w: number, sample: number) {
      const x = (w * sample) / SURFACE_SAMPLES;
      return 0.4 + 0.6 * smoothStep((x - 57) / 56);
    }

    function drawCapRefraction(c: CanvasRenderingContext2D, cx: number, cy: number, rx: number, ry: number, col: RGBA, alphaScale: number) {
      if (col[3] * alphaScale <= 1) return;
      c.save();
      c.translate(cx, cy);
      c.scale(Math.max(0.5, rx), Math.max(0.5, ry));
      const g = c.createRadialGradient(0, 0, 0, 0, 0, 1);
      g.addColorStop(0, rgba(col, alphaScale));
      g.addColorStop(0.5, rgba(col, alphaScale * 0.26));
      g.addColorStop(1, rgba(col, 0));
      c.fillStyle = g;
      c.beginPath();
      c.arc(0, 0, 1, 0, Math.PI * 2);
      c.fill();
      c.restore();
    }

    function traceWaterArea(c: CanvasRenderingContext2D, x0: number, x1: number, yBot: number, xs: Float64Array, ys: Float64Array) {
      c.beginPath();
      c.moveTo(x0 - 1, yBot + 1);
      c.lineTo(x0 - 1, ys[0]);
      for (let i = 0; i <= SURFACE_SAMPLES; i++) c.lineTo(xs[i], ys[i]);
      c.lineTo(x1 + 1, yBot + 1);
      c.closePath();
    }

    function traceRibbon(c: CanvasRenderingContext2D, xs: Float64Array, topYs: Float64Array, botYs: Float64Array) {
      c.beginPath();
      c.moveTo(xs[0], topYs[0]);
      for (let i = 1; i <= SURFACE_SAMPLES; i++) c.lineTo(xs[i], topYs[i]);
      for (let i = SURFACE_SAMPLES; i >= 0; i--) c.lineTo(xs[i], botYs[i]);
      c.closePath();
    }

    function traceCurve(c: CanvasRenderingContext2D, xs: Float64Array, ys: Float64Array) {
      c.beginPath();
      c.moveTo(xs[0], ys[0]);
      for (let i = 1; i <= SURFACE_SAMPLES; i++) c.lineTo(xs[i], ys[i]);
    }

    function drawHorologicalSpeaker(
      c: CanvasRenderingContext2D,
      cx: number,
      cy: number,
      strokeStyle: string | CanvasGradient,
      pal: WaterPalette,
      kernel: MelosWaterKernel,
      isSubmerged: boolean,
    ) {
      const muteAlpha = smoothStep(kernel.muteMorph);
      const activeAlpha = 1 - muteAlpha;

      // Chamfered rounded-corner speaker cone (exact coordinates from CapsuleVolumeWaterOverlay.cs)
      c.beginPath();
      c.moveTo(cx - 6.7, cy - 1.5);
      c.quadraticCurveTo(cx - 6.7, cy - 2.3, cx - 5.9, cy - 2.3);
      c.lineTo(cx - 4.1, cy - 2.3);
      c.lineTo(cx - 1.5, cy - 4.8);
      c.quadraticCurveTo(cx - 0.9, cy - 5.3, cx - 0.9, cy - 4.5);
      c.lineTo(cx - 0.9, cy + 4.5);
      c.quadraticCurveTo(cx - 0.9, cy + 5.3, cx - 1.5, cy + 4.8);
      c.lineTo(cx - 4.1, cy + 2.3);
      c.lineTo(cx - 5.9, cy + 2.3);
      c.quadraticCurveTo(cx - 6.7, cy + 2.3, cx - 6.7, cy + 1.5);
      c.closePath();

      c.fillStyle = pal.isDark
        ? `rgba(255,255,255,${isSubmerged ? 0.125 : 0.078})`
        : `rgba(18,26,38,${isSubmerged ? 0.11 : 0.07})`;
      c.fill();
      c.strokeStyle = strokeStyle;
      c.lineWidth = 1.24;
      c.lineCap = 'round';
      c.lineJoin = 'round';
      c.stroke();

      if (muteAlpha > 0.015) {
        const hw = 1.8 * (0.76 + 0.24 * muteAlpha);
        const hh = 2.1 * (0.76 + 0.24 * muteAlpha);
        const xCx = cx + 3.6;
        c.strokeStyle = rgba(isSubmerged ? pal.waterMuted : pal.chamberMuted, 0.92 * muteAlpha);
        c.lineWidth = 1.22;
        c.beginPath();
        c.moveTo(xCx - hw, cy - hh);
        c.lineTo(xCx + hw, cy + hh);
        c.moveTo(xCx + hw, cy - hh);
        c.lineTo(xCx - hw, cy + hh);
        c.stroke();
      }

      if (activeAlpha <= 0.015) return;
      const level = clamp(kernel.displayFill, 0, 1);
      const imp = kernel.flowImpulse;
      for (let arc = 0; arc < 3; arc++) {
        const arcStart = arc * 0.33;
        const arcLit = clamp((level - arcStart) / 0.24, 0, 1);
        const alpha = (0.18 + 0.78 * arcLit) * activeAlpha;
        const shift = imp * (0.48 + arc * 0.22) * arcLit;
        const r = 2.65 + arc * 2.25 + shift;
        const spread = 0.58 + arc * 0.055;
        c.save();
        c.globalAlpha *= alpha;
        c.strokeStyle = strokeStyle;
        c.lineWidth = 1.18;
        c.beginPath();
        c.arc(cx - 0.55, cy, r, -spread, spread);
        c.stroke();
        c.restore();
      }
    }

    function drawReadoutNumerals(
      c: CanvasRenderingContext2D,
      prevStr: string,
      currStr: string,
      numSize: number,
      fillStyle: string | CanvasGradient,
      xLeft: number,
      cy: number,
      kineticLift: number,
      rolling: boolean,
      rollT: number,
      rollDir: number,
      yOffset: number,
    ) {
      c.font = `400 ${numSize}px "Melos Inter", "Segoe UI Variable Text", system-ui, sans-serif`;
      c.textBaseline = 'middle';
      c.textAlign = 'left';
      c.fillStyle = fillStyle;
      const baseY = cy + 0.5 + kineticLift + yOffset;

      if (!rolling) {
        c.fillText(currStr, xLeft, baseY);
        return c.measureText(currStr).width;
      }

      const dir = rollDir >= 0 ? 1 : -1;
      const travel = clamp(numSize * 0.42, 5.5, 7.6);
      const outOp = Math.pow(clamp(1 - rollT, 0, 1), 1.35);
      const inOp = Math.pow(clamp(rollT, 0, 1), 0.78);

      c.save();
      c.beginPath();
      c.rect(xLeft - 4, baseY - numSize * 0.72, 80, numSize * 1.44);
      c.clip();

      let xCursor = xLeft;
      if (prevStr.length === currStr.length) {
        for (let i = 0; i < currStr.length; i++) {
          const pCh = prevStr[i];
          const cCh = currStr[i];
          const cw = c.measureText(cCh).width;
          if (pCh === cCh) {
            c.fillText(cCh, xCursor, baseY);
            xCursor += cw;
            continue;
          }
          const pw = c.measureText(pCh).width;
          const cellW = pw + (cw - pw) * rollT;
          if (outOp > 0.015) {
            c.save();
            c.globalAlpha *= outOp;
            c.fillText(pCh, xCursor + (cellW - pw) * 0.5, baseY - dir * travel * rollT);
            c.restore();
          }
          if (inOp > 0.015) {
            c.save();
            c.globalAlpha *= inOp;
            c.fillText(cCh, xCursor + (cellW - cw) * 0.5, baseY + dir * travel * (1 - rollT));
            c.restore();
          }
          xCursor += cellW;
        }
        c.restore();
        return xCursor - xLeft;
      }

      const pw = c.measureText(prevStr).width;
      const cw = c.measureText(currStr).width;
      if (outOp > 0.015) {
        c.save();
        c.globalAlpha *= outOp;
        c.fillText(prevStr, xLeft, baseY - dir * travel * rollT);
        c.restore();
      }
      if (inOp > 0.015) {
        c.save();
        c.globalAlpha *= inOp;
        c.fillText(currStr, xLeft, baseY + dir * travel * (1 - rollT));
        c.restore();
      }
      c.restore();
      return pw + (cw - pw) * rollT;
    }

    function draw(now: number) {
      if (!canvas || !ctx) return;
      const dt = Math.min(0.05, Math.max(0.001, (now - lastNow) / 1000));
      lastNow = now;

      const kernel = kernelRef.current!;
      const still = reduced || stateRef.current.paused;
      kernel.advance(dt, still);

      const pal = stateRef.current.theme === 'dark' ? DARK_PALETTE : LIGHT_PALETTE;
      const cw = canvas.width;
      const ch = canvas.height;

      // Render in Melos canonical 46-DIP capsule coordinate space so EVERY optical proportion
      // (surface ribbon thickness, glass wall arcs, softbox dome, speaker & numerals) matches
      // the daily-use Melos taskbar capsule 1:1 even at 250% macro studio zoom!
      const logicalH = 46;
      const scale = ch / logicalH;
      const logicalW = cw / scale;

      const x0 = 0.5;
      const y0 = 0.5;
      const w = Math.max(40, logicalW - 1.0);
      const h = logicalH - 1.0;
      const yBot = y0 + h;
      const radius = Math.min(w, h) * 0.5;
      const fill = clamp(kernel.displayFill, 0, 1);

      ctx.setTransform(1, 0, 0, 1, 0, 0);
      ctx.clearRect(0, 0, cw, ch);

      ctx.save();
      ctx.scale(scale, scale);

      // Clip interior to blown-glass capsule shell
      ctx.beginPath();
      roundedPath(ctx, x0, y0, w, h, radius);
      ctx.clip();

      // 1. Deep ultra-clean blown-glass interior cavity (ChamberTop -> ChamberBottom -> ChamberTop + concave shade)
      const chamberGrad = ctx.createLinearGradient(0, y0, 0, yBot);
      chamberGrad.addColorStop(0, rgba(pal.chamberTop));
      chamberGrad.addColorStop(0.52, rgba(pal.chamberBottom));
      chamberGrad.addColorStop(1, rgba(pal.chamberTop));
      ctx.fillStyle = chamberGrad;
      ctx.fillRect(x0, y0, w, h);

      const cavityShade = ctx.createLinearGradient(0, y0, 0, yBot);
      if (pal.isDark) {
        cavityShade.addColorStop(0, 'rgba(0,0,0,0.188)');
        cavityShade.addColorStop(0.24, 'rgba(0,0,0,0.361)');
        cavityShade.addColorStop(0.68, 'rgba(0,0,0,0.243)');
        cavityShade.addColorStop(1, 'rgba(0,0,0,0.071)');
      } else {
        cavityShade.addColorStop(0, 'rgba(10,18,30,0.094)');
        cavityShade.addColorStop(0.28, 'rgba(10,18,30,0)');
        cavityShade.addColorStop(0.76, 'rgba(10,18,30,0)');
        cavityShade.addColorStop(1, 'rgba(10,18,30,0.118)');
      }
      ctx.fillStyle = cavityShade;
      ctx.fillRect(x0, y0, w, h);

      // 2. Sample single shared 3D water surface (`SampleWaterSurface` exact port!)
      const levelY = yBot - fill * h;
      let hasFront = false;

      if (fill > 0.0001) {
        hasFront = true;
        const exposure = computeWaveEnvelope(fill);
        const distIntoCap = clamp(Math.abs(levelY - (y0 + h * 0.5)) - (h * 0.5 - radius), 0, radius);
        const capReach = Math.sqrt(Math.max(0, radius * radius - distIntoCap * distIntoCap));
        const contactInset = radius - capReach;
        const motionHeight = Math.min(h, w * 0.85);
        const halfSheet = clamp(radius * 0.072, 0.5, 1.85) * exposure;
        const wallLength = clamp(radius * 0.34, 2.0, 8.0);

        let minRearY = yBot;
        for (let i = 0; i <= SURFACE_SAMPLES; i++) {
          const u = i / SURFACE_SAMPLES;
          const x = x0 + w * u;
          const wallDist = Math.max(0, Math.min(u, 1 - u) * w - contactInset);
          const capX = clamp(1 - wallDist / Math.max(0.01, capReach), 0, 1);
          const span = halfSheet * Math.sqrt(Math.max(0, 1 - capX * capX));
          const meniscus = Math.min(1.85, radius * 0.1) * exposure * Math.exp(-wallDist / wallLength);
          const frontLift = motionHeight * kernel.sampleSurfaceDisplacement(u, 0);
          const rearLift = motionHeight * kernel.sampleSurfaceDisplacement(u, 1);
          const center = levelY - meniscus - (frontLift + rearLift) * 0.5;
          const halfWidth = clamp(span + (rearLift - frontLift) * 0.72, span * 0.18, span * 2.25);

          frontX[i] = x;
          rearX[i] = x;
          frontY[i] = clamp(center + halfWidth, y0, yBot);
          rearY[i] = clamp(center - halfWidth, y0, yBot);
          if (rearY[i] < minRearY) minRearY = rearY[i];
        }

        floorLight.fill(0);
        const sampleWidth = w / SURFACE_SAMPLES;
        for (let i = 0; i <= SURFACE_SAMPLES; i++) {
          const left = Math.max(0, i - 1);
          const right = Math.min(SURFACE_SAMPLES, i + 1);
          const dx = (right - left) * sampleWidth;
          const slope =
            ((frontY[right] - frontY[left]) * 0.65 + (rearY[right] - rearY[left]) * 0.35) / Math.max(0.001, dx);
          slopeArr[i] = slope;
          const u = i / SURFACE_SAMPLES;
          const across = (frontY[i] - rearY[i]) / Math.max(1, halfSheet * 2) - 1;
          reflArr[i] = windowLight(u + 1.12 * slope + across * 0.085);

          // Ray-projected floor caustics
          const depth = yBot - frontY[i];
          const landing = i + (depth * (0.23 - 1.65 * clamp(slope, -0.7, 0.7))) / sampleWidth;
          const bin = Math.floor(landing);
          const frac = landing - bin;
          const light = 0.28 + 0.72 * windowLight(u - slope * 0.22);
          if (bin >= 0 && bin <= SURFACE_SAMPLES) floorLight[bin] += light * (1 - frac);
          if (bin + 1 >= 0 && bin + 1 <= SURFACE_SAMPLES) floorLight[bin + 1] += light * frac;
        }

        // 2a. Receding wet-glass film veil (`DrawRecedingFilm`)
        const fall = (kernel.trailingFill - fill) * h;
        if (fall >= 0.24) {
          for (let i = 0; i <= SURFACE_SAMPLES; i++) {
            const cling = clamp(0.75 + slopeArr[i] * 1.7 + reflArr[i] * 0.2, 0.36, 1.22);
            bandTopY[i] = Math.max(y0, rearY[i] - fall * cling);
          }
          const veilGrad = ctx.createLinearGradient(0, Math.max(y0, minRearY - fall), 0, levelY);
          const veilOp = clamp(fall / 3.0, 0, 0.82);
          veilGrad.addColorStop(0, rgba(pal.wetVeil, 0));
          veilGrad.addColorStop(1, rgba(pal.wetVeil, veilOp));
          ctx.fillStyle = veilGrad;
          traceRibbon(ctx, rearX, bandTopY, rearY);
          ctx.fill();
        }

        // 2b. Shallow wall grazing reflection at low fill (`DrawShallowWallReflection`)
        const shallow = smoothStep(fill / 0.065) * (1 - smoothStep((fill - 0.13) / 0.18));
        if (shallow > 0.001) {
          const reach = h * (0.07 + 0.1 * kernel.sloshEnergy);
          for (let i = 0; i <= SURFACE_SAMPLES; i++) {
            const lift = reach * (0.22 + reflArr[i]) * (1 + 0.34 * Math.tanh(slopeArr[i] * 8));
            bandTopY[i] = rearY[i] - lift;
          }
          const reflInk = pal.isDark ? pal.causticFloor : pal.backRim;
          const shGrad = ctx.createLinearGradient(x0, 0, x0 + w, 0);
          for (let i = 0; i <= SURFACE_SAMPLES; i += 4) {
            const u = i / SURFACE_SAMPLES;
            const a = shallow * 0.42 * (0.16 + 0.76 * reflArr[i]) * readoutLightGain(w, i);
            shGrad.addColorStop(u, rgba(reflInk, a));
          }
          ctx.fillStyle = shGrad;
          traceRibbon(ctx, rearX, bandTopY, rearY);
          ctx.fill();
        }

        // 2c. Transmitted pure water body clipped cleanly to `_rear` (SINGLE unified body — ZERO second wave!)
        const depth = yBot - minRearY;
        if (depth >= 0.01) {
          ctx.save();
          traceWaterArea(ctx, x0, x0 + w, yBot, rearX, rearY);
          ctx.clip();

          const bodyGrad = ctx.createLinearGradient(0, minRearY, 0, yBot);
          bodyGrad.addColorStop(0, rgba(pal.waterTop));
          bodyGrad.addColorStop(0.32, rgba(pal.waterMid));
          bodyGrad.addColorStop(0.57, rgba(pal.waterMid));
          bodyGrad.addColorStop(1, rgba(pal.waterBottom));
          ctx.fillStyle = bodyGrad;
          ctx.fillRect(x0, minRearY, w, depth);

          // Narrow shaded fold immediately hugging the underside of `_front` (`DrawTransmittedWater`)
          if (exposure > 0.001) {
            const underGrad = ctx.createLinearGradient(x0, 0, x0 + w, 0);
            for (let i = 0; i <= SURFACE_SAMPLES; i++) {
              const localDepth = yBot - frontY[i];
              const thickness =
                Math.min(
                  localDepth,
                  Math.min(radius * 0.24, 4.4) * (0.32 + 0.65 * reflArr[i] + 0.28 * Math.tanh(slopeArr[i] * 7)),
                ) * exposure;
              bandBotY[i] = frontY[i] + thickness;
              if (i % 3 === 0) {
                const gain = readoutLightGain(w, i);
                underGrad.addColorStop(
                  i / SURFACE_SAMPLES,
                  rgba(pal.meniscusShadow, (0.04 + 0.15 * reflArr[i]) * gain * exposure),
                );
              }
            }
            ctx.fillStyle = underGrad;
            traceRibbon(ctx, frontX, frontY, bandBotY);
            ctx.fill();
          }

          // Ray-projected curved floor caustics (`DrawFloorCaustics`)
          const floorReach = Math.min(depth * 0.56, radius * 0.52);
          const energy = 0.66 + 0.34 * Math.min(1, kernel.sloshEnergy);
          const peak = (pal.isDark ? 0.16 : 0.28) * smoothStep(fill / 0.14) * energy;
          for (let i = 0; i <= SURFACE_SAMPLES; i += 2) {
            const lVal =
              0.25 * floorLight[Math.max(0, i - 1)] +
              0.5 * floorLight[i] +
              0.25 * floorLight[Math.min(SURFACE_SAMPLES, i + 1)];
            const focus = smoothStep((lVal - 0.45) / 0.85);
            const str = focus * readoutLightGain(w, i) * peak;
            if (str > 0.008) {
              drawCapRefraction(
                ctx,
                x0 + (w * i) / SURFACE_SAMPLES,
                yBot - floorReach * 0.26,
                sampleWidth * 3.8,
                floorReach * 0.62,
                pal.causticFloor,
                str,
              );
            }
          }

          // Subtle wet end-cap side refractions
          const relY = clamp(levelY - y0, 0, h);
          const wetCapY = y0 + relY + (h - relY) * 0.56;
          const capAlpha = 0.15 * smoothStep(fill / 0.2);
          drawCapRefraction(ctx, x0 + radius * 0.23, wetCapY, radius * 0.78, Math.min(radius, depth * 0.63), pal.causticFloor, capAlpha);
          drawCapRefraction(ctx, x0 + w - radius * 0.23, wetCapY, radius * 0.78, Math.min(radius, depth * 0.63), pal.causticFloor, capAlpha);

          if (kernel.fullBoundaryPulse > 0.01) {
            drawCapRefraction(ctx, x0 + w * 0.61, y0 + 0.7, w * 0.23, Math.max(1, radius * 0.3), pal.causticLight, 0.48 * kernel.fullBoundaryPulse);
          }

          // Wave-coupled waterline reflection of numerals + % + speaker when water sits beneath digits (`10%..50%`)
          if (fill >= 0.1 && fill <= 0.5) {
            const win = Math.sin(clamp((fill - 0.1) / 0.4, 0, 1) * Math.PI);
            const energyBoost = 0.88 + 0.12 * Math.min(1, kernel.sloshEnergy);
            const reflOp = (pal.isDark ? 0.28 : 0.24) * win * energyBoost;
            if (reflOp > 0.015) {
              const leftPad = clamp(h * 0.58, 21, 29);
              const spkX = x0 + leftPad;
              const textLeft = Math.round(spkX + 16.5) + 11.0;
              const sampleU = clamp((textLeft + 14 - x0) / w, 0.05, 0.95);
              const sampleIdx = clamp(Math.round(sampleU * SURFACE_SAMPLES), 0, SURFACE_SAMPLES);
              const mirrorY = frontY[sampleIdx] + 0.8;
              const localSlope = slopeArr[sampleIdx];
              const wobbleX = clamp(localSlope * 13.5, -2.2, 2.2);
              const skewRad = (clamp(localSlope * 16, -6.5, 6.5) * Math.PI) / 180;
              const scaleY = -0.7 - 0.08 * clamp(localSlope, -0.5, 0.5);
              const numSize = clamp(h * 0.375, 13.8, 16.6);
              const pctSize = numSize * 0.78;
              const rCol = pal.isDark ? pal.meniscusHighlight : pal.chamberInk;
              const cy = y0 + h * 0.5;

              ctx.save();
              const reflGrad = ctx.createLinearGradient(0, cy + numSize * 0.5, 0, cy - numSize * 0.6);
              reflGrad.addColorStop(0, rgba(rCol, reflOp));
              reflGrad.addColorStop(0.55, rgba(rCol, reflOp * 0.55));
              reflGrad.addColorStop(1, rgba(rCol, 0));

              ctx.translate(textLeft + wobbleX, mirrorY + 0.9);
              ctx.transform(1, 0, Math.tan(skewRad), scaleY, 0, 0);
              ctx.translate(-textLeft, -mirrorY);

              ctx.save();
              ctx.globalAlpha = reflOp * 0.55;
              drawHorologicalSpeaker(ctx, spkX, cy, rgba(rCol), pal, kernel, false);
              ctx.restore();

              ctx.font = `400 ${numSize}px "Melos Inter", "Segoe UI Variable Text", system-ui, sans-serif`;
              ctx.textBaseline = 'middle';
              ctx.fillStyle = reflGrad;
              const sTxt = String(kernel.volumePercent);
              const tw = ctx.measureText(sTxt).width;
              ctx.fillText(sTxt, textLeft, cy + 0.5 + kernel.visualKineticLift);
              ctx.font = `300 ${pctSize}px "Melos Inter", "Segoe UI Variable Text", system-ui, sans-serif`;
              ctx.fillText('%', textLeft + tw + 1.2, cy + 0.8 + kernel.visualKineticLift);
              ctx.restore();
            }
          }

          ctx.restore(); // end `_rear` clip
        }

        // 2d. Single 3D perspective silk water surface ribbon (`DrawWaterSurface` exact port!)
        const surfaceExp = smoothStep(Math.min(fill, 1 - fill) / 0.065);
        if (exposure > 0.001 && surfaceExp > 0.001) {
          const sheetGrad = ctx.createLinearGradient(x0, 0, x0 + w, 0);
          const edgeGrad = ctx.createLinearGradient(x0, 0, x0 + w, 0);
          const glintGrad = ctx.createLinearGradient(x0, 0, x0 + w, 0);
          const lipGrad = ctx.createLinearGradient(x0, 0, x0 + w, 0);

          for (let i = 0; i <= SURFACE_SAMPLES; i++) {
            const span = frontY[i] - rearY[i];
            const refl = reflArr[i];
            const pos = 0.28 + 0.12 * Math.tanh(slopeArr[i] * 8);
            bandTopY[i] = rearY[i] + span * pos;
            bandBotY[i] = bandTopY[i] + span * (0.08 + 0.2 * refl);
            if (i % 3 !== 0) continue;

            const u = i / SURFACE_SAMPLES;
            const gain = readoutLightGain(w, i) * surfaceExp;
            sheetGrad.addColorStop(u, rgba(pal.meniscusHighlight, gain * (0.035 + 0.43 * refl)));
            edgeGrad.addColorStop(u, rgba(pal.meniscusHighlight, gain * (0.15 + 0.85 * refl)));
            glintGrad.addColorStop(u, rgba(pal.meniscusHighlight, gain * refl * refl * 0.88));
            lipGrad.addColorStop(u, rgba(pal.meniscusShadow, gain * (pal.isDark ? 0.36 : 0.63) * (0.5 + 0.5 * refl)));
          }

          traceRibbon(ctx, frontX, rearY, frontY);
          ctx.fillStyle = rgba(pal.backFill, surfaceExp * 0.62);
          ctx.fill();
          ctx.fillStyle = sheetGrad;
          ctx.fill();

          traceRibbon(ctx, frontX, bandTopY, bandBotY);
          ctx.fillStyle = glintGrad;
          ctx.fill();

          // Subtle tapered rear surface rim (`0.62`)
          const backRimGrad = ctx.createLinearGradient(x0, 0, x0 + w, 0);
          backRimGrad.addColorStop(0, rgba(pal.backRim, 0.48 * surfaceExp * 0.14));
          backRimGrad.addColorStop(0.09, rgba(pal.backRim, 0.48 * surfaceExp * 0.9));
          backRimGrad.addColorStop(0.5, rgba(pal.backRim, 0.48 * surfaceExp));
          backRimGrad.addColorStop(0.91, rgba(pal.backRim, 0.48 * surfaceExp * 0.9));
          backRimGrad.addColorStop(1, rgba(pal.backRim, 0.48 * surfaceExp * 0.14));
          ctx.strokeStyle = backRimGrad;
          ctx.lineWidth = 0.62;
          ctx.lineJoin = 'round';
          traceCurve(ctx, rearX, rearY);
          ctx.stroke();

          // Shaded underside meniscus lip (`1.22` shifted +0.78px)
          ctx.save();
          ctx.translate(0, 0.78);
          ctx.strokeStyle = lipGrad;
          ctx.lineWidth = 1.22;
          traceCurve(ctx, frontX, frontY);
          ctx.stroke();
          ctx.restore();

          // Crisp primary front meniscus specular crest (`0.93`)
          ctx.strokeStyle = edgeGrad;
          ctx.lineWidth = 0.93;
          traceCurve(ctx, frontX, frontY);
          ctx.stroke();
        }
      } else if (kernel.emptyBoundaryPulse > 0.01) {
        drawCapRefraction(ctx, x0 + w * 0.5, yBot - 1.5, w * 0.34, 4.2, pal.causticFloor, 0.55 * kernel.emptyBoundaryPulse);
      }

      // 3. 3D Blown-Glass Vessel Optics (`DrawBlownGlassVesselOptics` exact port!)
      const topContactDamp = fill > 0.86 ? 1 - ((fill - 0.86) / 0.14) * 0.22 : 1;
      const topSheenH = clamp(h * 0.22, 6.2, 10.5);
      const topInset = Math.max(radius * 0.26, 5.5);
      const topStr = (pal.isDark ? 0.47 : 0.7) * topContactDamp;
      const topSoftbox = ctx.createLinearGradient(0, y0 + 0.8, 0, y0 + 0.8 + topSheenH);
      topSoftbox.addColorStop(0, rgba(pal.glassTopSheen, topStr * 0.92));
      topSoftbox.addColorStop(0.34, rgba(pal.glassTopSheen, topStr * 0.44));
      topSoftbox.addColorStop(0.68, rgba(pal.glassTopSheen, topStr * 0.12));
      topSoftbox.addColorStop(1, rgba(pal.glassTopSheen, 0));
      ctx.fillStyle = topSoftbox;
      ctx.beginPath();
      roundedPath(ctx, x0 + topInset, y0 + 0.8, Math.max(8, w - topInset * 2), topSheenH, topSheenH * 0.5);
      ctx.fill();

      // Razor-sharp top crown specular hairline (`0.85`)
      const crownGrad = ctx.createLinearGradient(x0 + radius * 0.85, 0, x0 + w - radius * 0.85, 0);
      const cAlpha = (pal.isDark ? 0.54 : 0.78) * topContactDamp;
      crownGrad.addColorStop(0, rgba(pal.meniscusHighlight, cAlpha * 0.15));
      crownGrad.addColorStop(0.12, rgba(pal.meniscusHighlight, cAlpha));
      crownGrad.addColorStop(0.88, rgba(pal.meniscusHighlight, cAlpha));
      crownGrad.addColorStop(1, rgba(pal.meniscusHighlight, cAlpha * 0.15));
      ctx.strokeStyle = crownGrad;
      ctx.lineWidth = 0.85;
      ctx.lineCap = 'round';
      ctx.beginPath();
      ctx.moveTo(x0 + radius * 0.85, y0 + 0.65);
      ctx.lineTo(x0 + w - radius * 0.85, y0 + 0.65);
      ctx.stroke();

      // Bottom thick-glass refraction lip
      const botRimH = clamp(h * 0.13, 3.6, 6.0);
      const botInset = Math.max(radius * 0.24, 5.0);
      const botStr = (pal.isDark ? 0.22 : 0.36) + (pal.isDark ? 0.44 : 0.42) * clamp(fill * 1.15, 0, 1);
      const botRim = ctx.createLinearGradient(0, yBot - botRimH - 0.3, 0, yBot - 0.3);
      botRim.addColorStop(0, rgba(pal.causticFloor, 0));
      botRim.addColorStop(0.55, rgba(pal.causticFloor, botStr * 0.34));
      botRim.addColorStop(1, rgba(pal.meniscusHighlight, botStr * 0.55));
      ctx.fillStyle = botRim;
      ctx.beginPath();
      roundedPath(ctx, x0 + botInset, yBot - botRimH - 0.3, Math.max(8, w - botInset * 2), botRimH, botRimH * 0.5);
      ctx.fill();

      // Curved thick-glass end-cap refraction arcs (`DrawCurvedEndCapGlassArcs`)
      if (radius >= 10) {
        const rArc = radius - 2.4;
        const cy = y0 + h * 0.5;
        const waterTopRatio = 1 - fill;
        const dryA = pal.isDark ? 0.22 : 0.42;
        const wetA = (pal.isDark ? 0.56 : 0.78) * clamp(0.35 + fill * 0.85, 0.35, 1);
        const arcGrad = ctx.createLinearGradient(0, y0, 0, yBot);
        arcGrad.addColorStop(0, rgba(pal.meniscusHighlight, dryA * 0.5));
        arcGrad.addColorStop(Math.max(0.12, waterTopRatio - 0.1), rgba(pal.meniscusHighlight, dryA));
        arcGrad.addColorStop(Math.min(0.88, waterTopRatio + 0.14), rgba(pal.meniscusHighlight, wetA));
        arcGrad.addColorStop(1, rgba(pal.meniscusHighlight, wetA * 0.45));
        ctx.strokeStyle = arcGrad;
        ctx.lineWidth = 1.25;
        ctx.lineCap = 'round';
        ctx.beginPath();
        ctx.arc(x0 + radius, cy, rArc, 2.15, 4.13);
        ctx.stroke();
        ctx.beginPath();
        ctx.arc(x0 + w - radius, cy, rArc, -1.02, 1.02);
        ctx.stroke();
      }

      // Outer & inner crystal glass keylines
      const outerGrad = ctx.createLinearGradient(0, y0, 0, yBot);
      if (pal.isDark) {
        outerGrad.addColorStop(0, rgba(pal.meniscusHighlight, 0.8));
        outerGrad.addColorStop(0.3, rgba(pal.chamberInnerRim, 0.62));
        outerGrad.addColorStop(0.74, rgba(pal.rimWaterGlow, 0.42 + 0.38 * fill));
        outerGrad.addColorStop(1, rgba(pal.meniscusHighlight, 0.34 + 0.5 * fill));
      } else {
        outerGrad.addColorStop(0, rgba(pal.chamberInnerRim, 0.78));
        outerGrad.addColorStop(0.46, rgba(pal.chamberInnerRim, 0.64));
        outerGrad.addColorStop(0.82, rgba(pal.rimWaterGlow, 1));
        outerGrad.addColorStop(1, rgba(pal.chamberInnerRim, 0.52));
      }
      ctx.strokeStyle = outerGrad;
      ctx.lineWidth = 1.02;
      ctx.beginPath();
      roundedPath(ctx, x0, y0, w, h, radius);
      ctx.stroke();

      const innerGrad = ctx.createLinearGradient(0, y0 + 1.5, 0, yBot - 1.5);
      innerGrad.addColorStop(0, rgba(pal.meniscusHighlight, pal.isDark ? 0.24 : 0.56));
      innerGrad.addColorStop(0.22, 'rgba(255,255,255,0)');
      innerGrad.addColorStop(0.76, 'rgba(255,255,255,0)');
      innerGrad.addColorStop(1, rgba(pal.causticFloor, (pal.isDark ? 0.24 : 0.46) * (0.35 + 0.65 * fill)));
      ctx.strokeStyle = innerGrad;
      ctx.lineWidth = 0.85;
      ctx.beginPath();
      roundedPath(ctx, x0 + 1.5, y0 + 1.5, w - 3, h - 3, Math.max(0.5, radius - 1.5));
      ctx.stroke();

      // 4. Glass-Etched Integrated Readout (`DrawIntegratedGlassReadout` exact 1:1 port!)
      const cy = y0 + h * 0.5;
      const leftPad = clamp(h * 0.58, 21, 29);
      const emptyShake =
        kernel.emptyBoundaryPulse > 0.01
          ? Math.sin(kernel.emptyBoundaryPulse * Math.PI * 4) * 1.4 * kernel.emptyBoundaryPulse
          : 0;
      const speakerX = x0 + leftPad + emptyShake;
      const dividerX = Math.round(speakerX + 16.5) + 0.5;
      const dividerHalfH = clamp(h * 0.285, 9.5, 13.5);
      const textLeft = dividerX + 10.5;
      const numSize = clamp(h * 0.375, 13.8, 16.6);
      const pctSize = numSize * 0.78;

      const currStr = String(kernel.volumePercent);
      const prevStr = String(kernel.prevVolumePercent);
      const rolling = kernel.digitRollProgress < 0.999 && kernel.prevVolumePercent !== kernel.volumePercent;
      const rollT = rolling ? easeOutCubic(kernel.digitRollProgress) : 1;

      const etchedNumGrad = ctx.createLinearGradient(0, cy - numSize * 0.5, 0, cy + numSize * 0.5);
      etchedNumGrad.addColorStop(0, rgba(pal.chamberInk));
      etchedNumGrad.addColorStop(0.36, rgba(pal.chamberInk));
      etchedNumGrad.addColorStop(1, rgba(pal.chamberInkLower));

      const etchedPctGrad = ctx.createLinearGradient(0, cy - pctSize * 0.5, 0, cy + pctSize * 0.5);
      etchedPctGrad.addColorStop(0, rgba(pal.chamberMuted));
      etchedPctGrad.addColorStop(1, rgba(pal.chamberMuted, 0.82));

      // Optical legibility veil behind left digits
      const haloX = textLeft + 18;
      drawCapRefraction(
        ctx,
        haloX,
        cy,
        46,
        h * 0.45,
        pal.isDark ? [5, 7, 11, 72] : [250, 252, 255, 62],
        1,
      );

      // Recessed glass-engraving shadow (+0.65 DIP)
      const shadowCol = pal.isDark ? 'rgba(0,0,0,0.46)' : 'rgba(255,255,255,0.58)';
      const shadowW = drawReadoutNumerals(
        ctx,
        prevStr,
        currStr,
        numSize,
        shadowCol,
        textLeft,
        cy,
        kernel.visualKineticLift,
        rolling,
        rollT,
        kernel.digitRollDirection,
        0.65,
      );
      ctx.font = `300 ${pctSize}px "Melos Inter", "Segoe UI Variable Text", system-ui, sans-serif`;
      ctx.textBaseline = 'middle';
      ctx.fillStyle = shadowCol;
      ctx.fillText('%', textLeft + shadowW + 1.2, cy + 1.45 + kernel.visualKineticLift);

      // Dry horological speaker
      drawHorologicalSpeaker(ctx, speakerX, cy, etchedNumGrad, pal, kernel, false);

      // Liquid-aware vertical meniscus hairline divider + luminous rising column + 2-layer capillary bead
      const dryHair = ctx.createLinearGradient(0, cy - dividerHalfH, 0, cy + dividerHalfH);
      dryHair.addColorStop(0, rgba(pal.chamberInk, 0));
      dryHair.addColorStop(0.18, rgba(pal.chamberInk, pal.isDark ? 0.26 : 0.22));
      dryHair.addColorStop(0.82, rgba(pal.chamberInk, pal.isDark ? 0.26 : 0.22));
      dryHair.addColorStop(1, rgba(pal.chamberInk, 0));
      ctx.strokeStyle = dryHair;
      ctx.lineWidth = 0.85;
      ctx.lineCap = 'round';
      ctx.beginPath();
      ctx.moveTo(dividerX, cy - dividerHalfH);
      ctx.lineTo(dividerX, cy + dividerHalfH);
      ctx.stroke();

      if (hasFront && fill > 0.02) {
        const divIdx = clamp(Math.round(((dividerX - x0) / w) * SURFACE_SAMPLES), 0, SURFACE_SAMPLES);
        const divWaterY = frontY[divIdx];
        const risePulse = clamp(Math.max(0, kernel.flowImpulse) * 0.65 + kernel.sloshEnergy * 0.25, 0, 1);
        const wetCol = pal.isDark ? pal.meniscusHighlight : pal.waterInk;
        const wetTop = clamp(divWaterY, cy - dividerHalfH, cy + dividerHalfH);
        if (cy + dividerHalfH - wetTop > 1.2) {
          const glowAlpha = (pal.isDark ? 0.24 : 0.16) + 0.14 * risePulse;
          const glowHair = ctx.createLinearGradient(0, wetTop, 0, cy + dividerHalfH);
          glowHair.addColorStop(0, rgba(wetCol, glowAlpha));
          glowHair.addColorStop(0.68, rgba(wetCol, glowAlpha * 0.55));
          glowHair.addColorStop(1, rgba(wetCol, 0));
          ctx.strokeStyle = glowHair;
          ctx.lineWidth = 2.7 + 0.5 * risePulse;
          ctx.beginPath();
          ctx.moveTo(dividerX, wetTop);
          ctx.lineTo(dividerX, cy + dividerHalfH);
          ctx.stroke();

          const wetHair = ctx.createLinearGradient(0, wetTop, 0, cy + dividerHalfH);
          wetHair.addColorStop(0, rgba(wetCol, Math.min(1, (pal.isDark ? 0.86 : 0.8) + 0.14 * risePulse)));
          wetHair.addColorStop(0.72, rgba(wetCol, (pal.isDark ? 0.58 : 0.52) + 0.12 * risePulse));
          wetHair.addColorStop(1, rgba(wetCol, 0.08));
          ctx.strokeStyle = wetHair;
          ctx.lineWidth = 1.28 + 0.16 * risePulse;
          ctx.beginPath();
          ctx.moveTo(dividerX, wetTop);
          ctx.lineTo(dividerX, cy + dividerHalfH);
          ctx.stroke();
        }
        if (divWaterY >= cy - dividerHalfH - 0.5 && divWaterY <= cy + dividerHalfH + 0.5) {
          const beadY = clamp(divWaterY, cy - dividerHalfH, cy + dividerHalfH);
          drawCapRefraction(
            ctx,
            dividerX,
            beadY,
            3.1 + 0.55 * risePulse,
            2.1 + 0.35 * risePulse,
            wetCol,
            (pal.isDark ? 0.46 : 0.34) + 0.18 * risePulse,
          );
          drawCapRefraction(
            ctx,
            dividerX,
            beadY,
            1.45 + 0.25 * risePulse,
            1.12 + 0.18 * risePulse,
            wetCol,
            Math.min(1, 0.88 + 0.12 * risePulse),
          );
        }
      }

      // Dry primary etched numerals + light `%`
      const numW = drawReadoutNumerals(
        ctx,
        prevStr,
        currStr,
        numSize,
        etchedNumGrad,
        textLeft,
        cy,
        kernel.visualKineticLift,
        rolling,
        rollT,
        kernel.digitRollDirection,
        0,
      );
      ctx.font = `300 ${pctSize}px "Melos Inter", "Segoe UI Variable Text", system-ui, sans-serif`;
      ctx.textBaseline = 'middle';
      ctx.fillStyle = etchedPctGrad;
      ctx.fillText('%', textLeft + numW + 1.2, cy + 0.8 + kernel.visualKineticLift);

      // Submerged optical coupling pass (clipped strictly inside `_front` water area!)
      if (hasFront) {
        ctx.save();
        traceWaterArea(ctx, x0, x0 + w, yBot, frontX, frontY);
        ctx.clip();

        const waterNumGrad = ctx.createLinearGradient(0, cy - numSize * 0.5, 0, cy + numSize * 0.5);
        waterNumGrad.addColorStop(0, rgba(pal.waterInk));
        waterNumGrad.addColorStop(1, rgba(pal.waterInk, 0.92));

        const waterPctGrad = ctx.createLinearGradient(0, cy - pctSize * 0.5, 0, cy + pctSize * 0.5);
        waterPctGrad.addColorStop(0, rgba(pal.waterMuted));
        waterPctGrad.addColorStop(1, rgba(pal.waterMuted, 0.9));

        drawHorologicalSpeaker(ctx, speakerX, cy, waterNumGrad, pal, kernel, true);
        drawReadoutNumerals(
          ctx,
          prevStr,
          currStr,
          numSize,
          waterNumGrad,
          textLeft,
          cy,
          kernel.visualKineticLift,
          rolling,
          rollT,
          kernel.digitRollDirection,
          0,
        );
        ctx.font = `300 ${pctSize}px "Melos Inter", "Segoe UI Variable Text", system-ui, sans-serif`;
        ctx.textBaseline = 'middle';
        ctx.fillStyle = waterPctGrad;
        ctx.fillText('%', textLeft + numW + 1.2, cy + 0.8 + kernel.visualKineticLift);
        ctx.restore();
      }

      ctx.restore(); // end logical scale & shell clip
    }

    function loop(now: number) {
      if (!visible || docHidden) {
        rafId = 0;
        return;
      }
      if (now - lastRender >= 32) {
        draw(now);
        lastRender = now;
      }
      if (!reduced && !stateRef.current.paused && !kernelRef.current?.settled) {
        rafId = requestAnimationFrame(loop);
      } else {
        rafId = 0;
      }
    }

    function kick() {
      const animate = visible && !docHidden && !reduced && !stateRef.current.paused;
      if (!animate && rafId) {
        cancelAnimationFrame(rafId);
        rafId = 0;
      }
      if (!visible || docHidden || rafId) return;

      lastNow = performance.now();
      draw(lastNow);
      lastRender = lastNow;
      if (animate) rafId = requestAnimationFrame(loop);
    }

    redraw.current = kick;
    resize();
    kick();

    const rescale = () => {
      if (rafId) cancelAnimationFrame(rafId);
      rafId = 0;
      resize();
      kick();
    };
    const ro = new ResizeObserver(rescale);
    ro.observe(canvas);
    const stopWatchingScale = watchPixelRatio(rescale);
    document.fonts?.addEventListener('loadingdone', rescale);
    document.fonts?.ready.then(() => {
      if (redraw.current === kick) rescale();
    });

    const io = new IntersectionObserver(([entry]) => {
      visible = entry.isIntersecting;
      kick();
    });
    io.observe(canvas);

    const onVis = () => {
      docHidden = document.hidden;
      kick();
    };
    document.addEventListener('visibilitychange', onVis);

    const onReduced = (e: MediaQueryListEvent) => {
      reduced = e.matches;
      kick();
    };
    reducedQuery.addEventListener('change', onReduced);

    return () => {
      redraw.current = null;
      if (rafId) cancelAnimationFrame(rafId);
      stopWatchingScale();
      document.fonts?.removeEventListener('loadingdone', rescale);
      ro.disconnect();
      io.disconnect();
      document.removeEventListener('visibilitychange', onVis);
      reducedQuery.removeEventListener('change', onReduced);
    };
  }, []);

  function updateFromClientX(clientX: number) {
    const el = wrapRef.current;
    if (!el) return;
    const rect = el.getBoundingClientRect();
    const padLeft = macro ? Math.min(92, rect.width * 0.22) : 52;
    const padRight = 22;
    const ratio = (clientX - rect.left - padLeft) / Math.max(1, rect.width - padLeft - padRight);
    const pct = Math.round(clamp(ratio * 100, 0, 100));
    onChange(pct);
  }

  function handlePointerDown(e: React.PointerEvent<HTMLDivElement>) {
    if (embedded) return;
    if (!e.isPrimary || pointer.current !== null || e.button !== 0 || (e.target as HTMLElement).closest('button')) return;
    pointer.current = e.pointerId;

    if (e.pointerType === 'touch') {
      // Touch directional-intent lock: vertical drag scrolls the page, horizontal drag pours & sloshes smoothly!
      touchGestureRef.current = {
        id: e.pointerId,
        startX: e.clientX,
        startY: e.clientY,
        lastX: e.clientX,
        lastT: performance.now(),
        mode: 'pending',
      };
      return;
    }

    setDragging(true);
    sliderRef.current?.focus({ preventScroll: true });
    e.currentTarget.setPointerCapture(e.pointerId);
    updateFromClientX(e.clientX);
  }

  function handlePointerMove(e: React.PointerEvent<HTMLDivElement>) {
    if (embedded || !e.isPrimary || (pointer.current !== null && pointer.current !== e.pointerId)) return;

    if (e.pointerType === 'touch') {
      const g = touchGestureRef.current;
      if (!g || g.id !== e.pointerId) return;
      const now = performance.now();
      if (g.mode === 'pending') {
        const dx = Math.abs(e.clientX - g.startX);
        const dy = Math.abs(e.clientY - g.startY);
        if (dx < 6 && dy < 6) return;
        if (dy > dx * 1.15) {
          g.mode = 'vertical';
          return;
        }
        g.mode = 'horizontal';
        setDragging(true);
        try {
          e.currentTarget.setPointerCapture(e.pointerId);
        } catch {
          /* Ignore capture rejection on touch */
        }
      }
      if (g.mode === 'horizontal') {
        const dt = Math.max(0.012, (now - g.lastT) / 1000);
        const vx = (e.clientX - g.lastX) / dt;
        kernelRef.current?.excitePointerSlosh(clamp(vx / 1900, -0.55, 0.55));
        g.lastX = e.clientX;
        g.lastT = now;
        updateFromClientX(e.clientX);
      }
      return;
    }

    if (pointer.current === e.pointerId) {
      const now = performance.now();
      const prev = lastHoverXRef.current;
      if (prev) {
        const dt = Math.max(0.012, (now - prev.t) / 1000);
        const vx = (e.clientX - prev.x) / dt;
        kernelRef.current?.excitePointerSlosh(clamp(vx / 2200, -0.5, 0.5));
      }
      lastHoverXRef.current = { x: e.clientX, t: now };
      updateFromClientX(e.clientX);
      return;
    }

    const now = performance.now();
    const prev = lastHoverXRef.current;
    if (prev) {
      const dt = Math.max(0.01, (now - prev.t) / 1000);
      const vx = (e.clientX - prev.x) / dt;
      const imp = clamp(vx / 2600, -0.5, 0.5);
      if (Math.abs(imp) > 0.04) {
        kernelRef.current?.excitePointerSlosh(imp);
        redraw.current?.();
      }
    }
    lastHoverXRef.current = { x: e.clientX, t: now };
  }

  // An uncaptured touch can leave the element before the intent threshold.
  // Allow a normal onPointerUp to commit its tap before the window fallback.
  useEffect(() => {
    if (embedded) return;
    window.addEventListener('pointerup', endGesture);
    window.addEventListener('pointercancel', endGesture);
    return () => {
      window.removeEventListener('pointerup', endGesture);
      window.removeEventListener('pointercancel', endGesture);
    };
  }, [embedded]);

  function endGesture(e: Pick<PointerEvent, 'pointerId'>) {
    if (pointer.current !== e.pointerId) return;
    pointer.current = null;
    touchGestureRef.current = lastHoverXRef.current = null;
    setDragging(false);
  }

  function handlePointerUp(e: React.PointerEvent<HTMLDivElement>) {
    if (embedded || pointer.current !== e.pointerId) return;
    if (e.pointerType === 'touch') {
      const g = touchGestureRef.current;
      if (g && g.id === e.pointerId && g.mode === 'pending') {
        // Quick tap on the glass vessel jumps straight to that fill level with a rich pour wave
        updateFromClientX(e.clientX);
      }
    }
    endGesture(e);
  }

  const zh = locale === 'zh';

  if (embedded) {
    return (
      <div
        ref={wrapRef}
        className={
          'water-capsule water-capsule--embedded' +
          (theme === 'light' ? ' water-capsule--light' : '')
        }
        aria-hidden="true"
      >
        <canvas ref={canvasRef} className="water-capsule__canvas" />
      </div>
    );
  }

  return (
    <div
      ref={wrapRef}
      className={
        'water-capsule' +
        (macro ? ' water-capsule--macro' : '') +
        (theme === 'light' ? ' water-capsule--light' : '') +
        (dragging ? ' water-capsule--dragging' : '') +
        (rubberEdge !== 'none' ? ` water-capsule--rubber-${rubberEdge}` : '')
      }
      onPointerDown={handlePointerDown}
      onPointerMove={handlePointerMove}
      onPointerUp={handlePointerUp}
      onPointerCancel={endGesture}
      onLostPointerCapture={endGesture}
      onPointerLeave={() => {
        lastHoverXRef.current = null;
      }}
    >
      {/* 1:1 Melos CapsuleVolumeWaterOverlay canvas (includes horological speaker, capillary divider & glass-etched numerals!) */}
      <canvas ref={canvasRef} className="water-capsule__canvas" aria-hidden="true" />

      {/* Transparent accessible hit controls aligned 1:1 over the horological speaker & keyboard slider */}
      <button
        type="button"
        className="water-capsule__mute-hit"
        aria-label={volume ? (zh ? '静音' : 'Mute') : zh ? '取消静音' : 'Unmute'}
        onClick={() => {
          onToggleMute();
        }}
      />
      <input
        ref={sliderRef}
        type="range"
        className="water-capsule__sr-range"
        min={0}
        max={100}
        value={volume}
        onChange={(e) => {
          onChange(e.currentTarget.valueAsNumber);
        }}
        aria-label={ariaLabel}
        aria-valuetext={`${volume}%`}
      />
    </div>
  );
}
