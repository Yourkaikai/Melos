// GradFlow's three uniforms describe different materials in each shader.
// Resolve them once per stage / sleeve change. The renderer interpolates RGB,
// including interrupted transitions, without recalculating hues per frame.
(() => {
  'use strict';

  const rgb = hex => [1, 3, 5].map(i => parseInt(hex.slice(i, i + 2), 16) / 255);
  const mix = (a, b, t) => a.map((v, i) => v + (b[i] - v) * t);
  const luma = ([r, g, b]) => .213 * r + .715 * g + .072 * b;

  // Rotate around the grey axis, then fit chroma into the available headroom
  // at the desired shader luma. A silver cover stays silver even in a prism.
  function tone(color, level, gain, degrees = 0) {
    if (degrees) {
      const angle = degrees * Math.PI / 180;
      const c = Math.cos(angle), s = Math.sin(angle) / Math.sqrt(3);
      const [r, g, b] = color;
      // The shared grey term cancels on subtracting the rotated luma.
      color = [r * c + (b - g) * s, g * c + (r - b) * s, b * c + (g - r) * s];
    }
    const y = luma(color);
    const k = Math.min(gain, level / Math.max(.001, y - Math.min(...color)),
      (1 - level) / Math.max(.001, Math.max(...color) - y));
    return color.map(v => Math.max(0, Math.min(1, level + (v - y) * k)));
  }

  // Retain the value structure of the blue ribbon, even on a bright sleeve.
  // The sleeve's field carries the album corrections (e.g. a pale pink sky).
  // Prefer it to a contrasting small highlight, which may be the ink colour.
  function sleeveRibbon(field, accent, pale) {
    const spread = c => Math.max(...c) - Math.min(...c);
    const pigment = spread(field) < .035 && spread(accent) > .14 ? accent : field;
    const chroma = spread(pigment);
    const hue = pigment.map(v => (v - Math.min(...pigment)) / Math.max(.001, chroma));
    const strength = Math.min(1, Math.max(0, (chroma - .025) / .13));
    const pink = pale && hue[0] === 1 && hue[2] > .12 && hue[1] === 0;
    const gold = hue[0] > .80 && hue[1] > .46 && hue[2] === 0;
    // Low-value yellow otherwise turns olive. Shade gold through amber, and
    // keep the underside of pink in the rose family rather than violet.
    const dye = pink ? [1, 0, Math.min(.53, Math.max(.32, hue[2]))]
      : gold ? [1, .73 + .17 * hue[1], 0] : hue;
    const shadow = gold ? [1, .31, 0] : pink ? [1, 0, .29] : hue;
    const color = (base, c, floor, ceiling) => c.map(v =>
      base + strength * (floor + (ceiling - floor) * v - base));
    const night = color(.032, shadow, .019, .083);
    const deep = color(.265, shadow, .04, pink ? .61 : .53);
    const body = color(.59, dye, pink ? .46 : pale && !gold ? .25 : .105, 1);
    const shoulder = color(.816, dye, pink ? .77 : .57, 1);
    const white = color(.976, dye, .935, 1);
    return { colors: [body, night, white], pocketTint: night,
      ribbon: [night, deep, body, shoulder, white] };
  }

  window.focusSceneColors = (id, palette) => {
    if (!palette) return null;
    const [start, mid, end, accent] = [palette.start, palette.mid, palette.end, palette.accent].map(rgb);
    const field = mix(mid, end, .32);
    const light = mix(start, accent, .52);
    const dye = mix(field, accent, .62);
    const pale = palette.light;
    const turn = dye[0] > dye[2] ? -1 : 1;
    const blush = pale && dye[0] > dye[2] && dye[2] > dye[1];
    // A monochrome cover lights the aurora and stars in silver. Sand, water
    // and resin still carry a muted version of their own pigment in shade.
    const saturation = Math.min(1, (Math.max(...dye) - Math.min(...dye)) * 5);
    const pigment = id === 'borealis' || id === 'andromeda' ? saturation : Math.max(.58, saturation);
    const stain = (base, strength, sample = dye) => mix(sample, rgb(base), strength * pigment);
    const night = tone(field, pale ? .055 : .038, .28);
    const scene = (a, b, c, pocketTint = night) => ({ colors: [a, b, c], pocketTint });

    switch (id) {
      case 'neon':
        // Separated poles leave a quiet band between the two colours.
        return scene(tone(accent, pale ? .51 : .39, 1.52), night,
          tone(dye, pale ? .36 : .27, 1.32, turn * 112));
      case 'inferno':
        // The returning trough cools faster than the sunlit foam.
        return scene(tone(stain('#341f24', .68, end), .073, .6),
          tone(stain('#ff792f', .73), pale ? .52 : .43, 1.13),
          tone(stain('#ffce85', .71, light), .823, .84));
      case 'mystic':
        // Violet vapour holds its own shadow; the sleeve colours its thin edges.
        return scene(tone(light, pale ? .71 : .61, .85), night,
          tone(stain('#7264b9', .72, field), .205, .86));
      case 'mono':
        return scene(tone(start, .85, .04), tone(end, .042, .035),
          tone(dye, pale ? .41 : .36, .085), tone(end, .05, .038));
      case 'dream': {
        // A single pool of clear paper between the watercolour washes.
        const paper = tone(start, .967, .2);
        return scene(tone(dye, .758, .82), tone(stain('#bed7f1', .82, light), .86, .96), paper, paper);
      }
      case 'borealis':
        // Cool first curtain, a warmer reflected hem for pale rose.
        return scene(tone(stain('#30dbc6', .82, accent), pale ? .68 : .59, 1.28),
          tone(stain('#0b2349', .85, end), .04, .65),
          tone(dye, blush ? .57 : .43, blush ? 1.08 : 1.38, blush ? 63 : turn * 65));
      case 'magma':
        return scene(tone(stain('#ff7723', .65), pale ? .47 : .4, 1.45),
          tone(end, .024, .16), tone(light, .83, 1.04));
      case 'lagoon':
        return scene(tone(stain('#129baf', .82), pale ? .51 : .405, .95),
          tone(stain('#093763', .88, end), .14, .87), tone(stain('#bbf4f7', .6, light), .892, .66));
      case 'andromeda':
        // Only the star-bearing filaments borrow the brighter sleeve colour.
        return scene(tone(stain('#526fc8', .8, field), .207, .84),
          tone(end, .036, .19), tone(accent, pale ? .54 : .43, 1.18));
      case 'cathedral':
        return scene(tone(stain('#f2b571', .54, accent), pale ? .56 : .47, 1.1),
          tone(stain('#242431', .76, field), .064, .47),
          tone(stain('#fff3d8', .53, start), .88, .57));
      case 'atlas':
        // Raised copper lines catch the light above slate-blue lowlands.
        return scene(tone(stain('#406580', .75, field), pale ? .24 : .21, .8),
          tone(stain('#172939', .84, end), .068, .64), tone(stain('#eeac68', .58, light), .585, .91));
      case 'reeded':
      case 'icecloud':
        return sleeveRibbon(field, accent, pale);
      case 'maelstrom':
        return scene(tone(stain('#3152a2', .8, field), pale ? .22 : .18, .98),
          tone(stain('#152a57', .72, end), .04, .57), tone(light, .62, .95));
      case 'newsprint': {
        const paper = tone(mix(start, [1, .94, .82], .67), .94, .36);
        return scene(tone(stain('#152342', .62, end), .122, .48),
          paper, tone(accent, pale ? .48 : .36, 1.41), paper);
      }
      case 'spectrum':
        // Narrow dispersion keeps the middle of the prism nearly neutral.
        return scene(tone(dye, .3, 1.43, -51), tone(accent, pale ? .42 : .33, 1.36),
          tone(light, .438, 1.36, 55));
      case 'sahara':
        return scene(tone(stain('#e5934b', .84), pale ? .52 : .45, 1.12),
          tone(stain('#693f39', .73, end), .086, .65),
          tone(stain('#ffdc9c', .71, light), .805, .85));
      case 'twilight':
        return scene(tone(stain('#896d99', .56), pale ? .333 : .26, 1.06),
          tone(stain('#192034', .8, end), .033, .45), tone(light, .648, 1.13));
      case 'amber':
        return scene(tone(stain('#e5832e', .76), pale ? .454 : .337, 1.04),
          tone(stain('#822e09', .73, end), .071, 1.06),
          tone(stain('#ffbc48', .82, light), .762, 1.04));
      default:
        return null;
    }
  };
})();
