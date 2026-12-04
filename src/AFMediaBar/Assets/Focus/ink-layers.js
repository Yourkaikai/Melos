// Each ink pixel belongs to one band. Keep its original mask coordinates while
// allocating just the band and the transparent border needed for sampling or blur.
(() => {
  'use strict';

  function surface(bounds, padding, size) {
    const x = Math.max(0, bounds.left - padding);
    const y = Math.max(0, bounds.top - padding);
    const canvas = document.createElement('canvas');
    canvas.width = Math.min(size, bounds.right + 1 + padding) - x;
    canvas.height = Math.min(size, bounds.bottom + 1 + padding) - y;
    return { canvas, x, y };
  }

  function blurred(source, bounds, radius, size) {
    const layer = surface(bounds, Math.ceil(radius * 4) + 2, size);
    const ctx = layer.canvas.getContext('2d');
    ctx.filter = `blur(${radius}px)`;
    ctx.drawImage(source.canvas, source.x - layer.x, source.y - layer.y);
    return layer;
  }

  function bake(ink, bands, count, withHaze) {
    const size = ink.width;
    const bounds = Array.from({ length: count }, () => ({ left: size, top: size, right: -1, bottom: -1 }));
    const pixels = new Uint32Array(ink.data.buffer, ink.data.byteOffset, size * size);
    for (let y = 0, i = 0; y < size; y++) {
      for (let x = 0; x < size; x++, i++) {
        if (!ink.data[i * 4 + 3]) continue;
        const box = bounds[bands[i]];
        box.left = Math.min(box.left, x);
        box.right = Math.max(box.right, x);
        box.top = Math.min(box.top, y);
        box.bottom = y;
      }
    }
    return bounds.map((box, band) => {
      if (box.right < box.left) return {};
      const c = surface(box, 2, size);
      const ctx = c.canvas.getContext('2d');
      const image = ctx.createImageData(c.canvas.width, c.canvas.height);
      const target = new Uint32Array(image.data.buffer);
      for (let y = box.top; y <= box.bottom; y++) {
        let sourceIndex = y * size + box.left;
        let destIndex = (y - c.y) * image.width + box.left - c.x;
        for (let x = box.left; x <= box.right; x++, sourceIndex++, destIndex++) {
          if (bands[sourceIndex] === band) target[destIndex] = pixels[sourceIndex];
        }
      }
      ctx.putImageData(image, 0, 0);
      return withHaze ? {
        c,
        cloud: blurred(c, box, Math.max(1.5, size * 0.024), size),
        vapor: blurred(c, box, Math.max(3, size * 0.062), size),
      } : { c };
    });
  }

  function stamp(ctx, src, glyph, dx, dy, opacity, stretch = 1) {
    if (!src || opacity < 0.004) return;
    ctx.globalAlpha = Math.min(1, opacity);
    const height = glyph.box * stretch;
    const top = glyph.top + dy + (glyph.box - height) * 0.5;
    if (src.canvas) {
      const size = glyph.mask.width;
      ctx.drawImage(src.canvas, glyph.left + dx + src.x * glyph.box / size, top + src.y * height / size,
        src.canvas.width * glyph.box / size, src.canvas.height * height / size);
    } else {
      ctx.drawImage(src, glyph.left + dx, top, glyph.box, height);
    }
  }

  window.focusInkLayers = { bake, stamp };
})();
