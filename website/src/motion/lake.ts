// A fixed landscape seen from the opposite shore. The same drawing supplies the
// reflection texture, so the waterline and the sun stay aligned on portrait screens.
function randomSource(seed: number) {
  return () => {
    seed = (Math.imul(seed, 1664525) + 1013904223) >>> 0;
    return seed / 4294967296;
  };
}

type Context = CanvasRenderingContext2D;
type Ridge = [heights: number[], rock: string, mist: string, roughness: number, trees: number];

// Heights sampled from left to right, relative to the shoreline.
const ranges: Ridge[] = [
  [[.69,.65,.77,.67,.71,.69,.76,.81,.84,.88,.86,.9,.84,.81,.87,.79,.73,.77,.7,.65,.67], '#96b8c7','#e9f1e8',.052,0],
  [[.61,.66,.64,.76,.77,.82,.85,.89,.92,.89,.9,.91,.94,.88,.89,.84,.8,.73,.69,.71,.59], '#789fae','#d8e7e5',.029,0],
  [[.74,.71,.76,.79,.84,.86,.9,.91,.94,.95,.96,.956,.91,.89,.88,.86,.81,.77,.76,.71,.68], '#517f95','#b4cfd4',.022,.002],
  [[.7,.73,.78,.76,.8,.87,.89,.94,.955,.99,1,1,1,.985,.94,.91,.86,.85,.79,.73,.69], '#275f72','#92b7c0',.018,.004],
  [[.766,.8,.825,.847,.92,.941,.969,1.01,1.04,1.05,1.05,1.05,1.04,1.015,.997,.95,.924,.895,.823,.808,.782], '#164656','#64939e',.012,.011],
  [[.83,.858,.892,.937,.967,1.016,1.05,1.05,1.05,1.05,1.05,1.05,1.05,1.05,1.05,1.05,1.01,.98,.932,.916,.863], '#0a2e3c','#19485a',.009,.021],
];

function glow(ctx: Context, x: number, y: number, rx: number, ry: number, color: string) {
  ctx.save();
  ctx.translate(x, y);
  ctx.scale(rx, ry);
  const light = ctx.createRadialGradient(0, 0, 0, 0, 0, 1);
  light.addColorStop(0, color);
  light.addColorStop(1, color.slice(0, 7) + '00');
  ctx.fillStyle = light;
  ctx.fillRect(-1, -1, 2, 2);
  ctx.restore();
}

// Midpoint displacement preserves each big valley while breaking up its edges.
function ridgeLine(points: number[], variation: number, random: () => number, width: number) {
  let line = points;
  while (line.length < width) {
    const next = [line[0]];
    for (let i = 1; i < line.length; i++) {
      next.push((line[i - 1] + line[i]) / 2 + (random() - .5) * variation, line[i]);
    }
    variation *= .64;
    line = next;
  }
  return line;
}

export function paintHills(ctx: Context, compact: boolean) {
  const { width: w, height: h } = ctx.canvas;
  const random = randomSource(1226);
  const portrait = compact ? 0 : Math.max(0, Math.min(1, (2 - w / h) * .75));
  const sunX = (.728 + portrait * .078) * w;
  const sunY = (.69 + portrait * .146) * h;
  const sky = ctx.createLinearGradient(0, 0, 0, h);
  sky.addColorStop(0, '#9ec9df');
  sky.addColorStop(.43, '#d7eaf1');
  sky.addColorStop(.81, '#fff2dc');
  sky.addColorStop(1, '#fff9e9');
  ctx.fillStyle = sky;
  ctx.fillRect(0, 0, w, h);
  glow(ctx, w * .45, h * .46, w * .54, h * .78, '#f8fcf8a6');
  glow(ctx, sunX, sunY, h * .72, h * .6, '#ffdeb699');
  for (let i = 0; i < 92; i++) {
    const x = random() * w;
    const y = (.32 + random() * .47) * h;
    glow(ctx, x, y, w * (.03 + random() * .27), h * (.003 + random() * .019), '#fffef935');
  }
  glow(ctx, sunX, sunY, h * .22, h * .22, '#fffcdfef');
  glow(ctx, sunX, sunY, h * .085, h * .085, '#fffffbea');


  ranges.forEach(([points, rock, mist, roughness, trees], layer) => {
    const line = ridgeLine(points, roughness, random, w);
    const dx = w / (line.length - 1);
    const scale = (compact ? 1.75 : 1 - portrait * .49) * h;
    // First draw the crest, then the folds facing the valley.
    for (let pass = 0; pass < (layer < 4 ? 4 : 1); pass++) {
      const body = ctx.createLinearGradient(0, h - scale * (.34 - layer * .049), 0, h);
      body.addColorStop(0, rock);
      body.addColorStop(1, mist);
      ctx.fillStyle = pass ? (pass % 2 ? '#092f4819' : '#fff7e520') : body;
      ctx.beginPath();
      ctx.moveTo(0, h);
      for (let i = 0; i < line.length; i++) {
        const x = i * dx;
        const slope = Math.round((i - line.length / 2) * pass * .06);
        const ridge = line[Math.min(line.length - 1, Math.max(0, i - slope))];
        const y = h + (ridge - 1 + pass * .022) * scale;
        ctx.lineTo(x, y);
        if (!pass && trees && y < h && random() < .45) {
          const height = (.22 + random() ** 2) * trees * scale;
          ctx.lineTo(x + height * .12, y - height);
          ctx.lineTo(x + height * .23, y);
        }
      }
      ctx.lineTo(w, h);
      ctx.fill();
    }
    if (layer === 3) {
      glow(ctx, sunX, sunY, h * .127, h * .127, '#fffbe68a');
      ctx.fillStyle = '#fffffb';
      ctx.beginPath();
      ctx.arc(sunX, sunY, h * (compact ? .067 : .03 - portrait * .007), 0, 2 * Math.PI);
      ctx.fill();
    }
    if (layer < 4) {
      if (layer < 3) glow(ctx, sunX, sunY, h * .71, h * .43, layer === 0 ? '#ffdfa78a' : '#ffedca52');
      for (let i = 0; i < 14; i++) {
        const x = random() * w;
        const y = h - scale * (.02 + random() * .07);
        glow(ctx, x, y, w * (.05 + random() * .3), scale * (.005 + random() * .024), '#f1fcff52');
      }
    }
  });
  glow(ctx, w * .53, h * .998, w * .41, h * .084, '#ebf7ef92');
  return sunX / w;
}

// Periodic wave slopes. Two swells cross at different speeds. Close to the
// shore they are compressed by perspective and scarcely deflect the reflection.
function waveField() {
  const random = randomSource(902);
  const field = new Float32Array(256 * 256);
  for (const size of [8, 16, 32, 64]) {
    const cells = Float32Array.from({ length: size * size }, () => random() - .5);
    const sample = (x: number, y: number) => cells[(y % size) * size + x % size];
    for (let i = 0; i < field.length; i++) {
      const u = (i & 255) * size / 256;
      const v = (i >> 8) * size / 256;
      const x = Math.floor(u), y = Math.floor(v);
      const upper = sample(x, y) * (1 - u + x) + sample(x + 1, y) * (u - x);
      const lower = sample(x, y + 1) * (1 - u + x) + sample(x + 1, y + 1) * (u - x);
      field[i] += (upper * (1 - v + y) + lower * (v - y)) * Math.sqrt(8 / size);
    }
  }
  return field;
}

export function lakeSurface(ctx: Context, landscape: HTMLCanvasElement, sun: number) {
  const { width: w, height: h } = ctx.canvas;
  ctx.drawImage(landscape, 0, 0, w, h);
  ctx.filter = 'blur(2.4px)';
  ctx.drawImage(landscape, 0, 0, w, h);
  ctx.filter = 'none';
  const sky = ctx.getImageData(0, 0, w, h).data;
  const frame = ctx.createImageData(w, h);
  const pixels = frame.data;
  const waves = waveField();
  const rows = Array.from({ length: h }, (_, y) => {
    const z = y / h;
    return {
      row: Math.floor(320 * Math.log(1 + z * 3)) & 255,
      depth: z, spread: Math.sqrt(z), strength: .91 - .81 * z,
      step: .28 / (.32 + z),
    };
  });
  return (seconds: number) => {
    const phase = seconds * 8;
    const offset = Math.floor(phase);
    const blend = phase - offset;
    let i = 0;
    for (const { row, depth, spread, strength, step } of rows) {
      const start = (row + offset & 255) << 8;
      const end = (row + offset + 1 & 255) << 8;
      const other = (row * 3 & 255) << 8;
      for (let x = 0; x < w; x++) {
        const u = Math.floor(x * step * .51) & 255;
        const v = Math.floor(x * step * 1.75);
        const a = waves[start + u] * (1 - blend) + waves[end + u] * blend;
        const b = waves[other + (v - offset & 255)] * (1 - blend) + waves[other + (v - offset - 1 & 255)] * blend;
        const normal = a + b * .34;
        const sx = Math.max(0, Math.min(w - 1, Math.floor(x + b * spread * w * .042)));
        const sy = Math.min(h - 1, Math.floor((1 - depth * .68 + normal * spread * .084) * h));
        const p = (sy * w + sx) * 4;
        const gleam = Math.max(0, 1 - Math.abs(sx / w - sun) * 35) * Math.max(0, normal - .26) * 136;
        const light = normal * spread * 14 + gleam;
        pixels[i++] = sky[p] * strength * (.93 - spread * .45) + light + 2;
        pixels[i++] = sky[p + 1] * strength * .93 + light + spread * 30;
        pixels[i++] = sky[p + 2] * strength * .95 + light + spread * 41;
        pixels[i++] = 255;
      }
    }
    ctx.putImageData(frame, 0, 0);
  };
}
