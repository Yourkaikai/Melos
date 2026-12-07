(() => {
  'use strict';

  const fontFamily = '"Microsoft YaHei", "PingFang SC", "Noto Sans CJK SC", sans-serif';
  const particleColors = ['#839eb6', '#aec9db', '#d2e7f2', '#f4faff'];
  const segmenter = new Intl.Segmenter('zh', { granularity: 'grapheme' });
  const smooth = value => {
    const t = Math.max(0, Math.min(1, value));
    return t * t * (3 - 2 * t);
  };
  let atmosphere;
  let lyric;

  function randomFrom(seed) {
    return () => {
      seed = (Math.imul(seed, 1664525) + 1013904223) >>> 0;
      return seed / 4294967296;
    };
  }

  function canvas(width, height) {
    const surface = document.createElement('canvas');
    surface.width = Math.ceil(width);
    surface.height = Math.ceil(height);
    return surface;
  }

  function fiberY(u, band, bank) {
    if (bank === 0) {
      const curve = .32 - .46*u + .105*Math.sin(u*5.3+.10);
      const width = .11 + .105*Math.cos(u*6.0-.48);
      return curve + band*width + .048*Math.sin(u*8.6+band*2.7+.3);
    }
    const curve = .91 - .21*u + .105*Math.sin(u*5.5-.64);
    const width = .095 + .083*Math.sin(u*6.2+1.3);
    return curve + band*width + .075*Math.sin(u*8.0+band*2.7+.85);
  }

  function fiberPath(g, w, h, start, end, band, bank, phase, jitter) {
    const n = Math.max(8,Math.ceil((end-start)*100));
    g.beginPath();
    for(let p=0;p<=n;p++){
      const u=start+(end-start)*p/n;
      const y=fiberY(u,band,bank)+jitter*Math.sin(u*15+phase);
      if(p===0)g.moveTo(u*w,y*h);else g.lineTo(u*w,y*h);
    }
    g.stroke();
  }

  function makeAtmosphere(w, h) {
    const scale=Math.min(1.15,1540/Math.max(w,h));
    const plate=canvas(w*scale,h*scale);
    const {width,height}=plate;
    const g=plate.getContext('2d');
    const random=randomFrom(4819);
    const base=g.createLinearGradient(0,0,width*.8,height);
    base.addColorStop(0,'#1c2933');base.addColorStop(.31,'#151c25');
    base.addColorStop(.64,'#111720');base.addColorStop(1,'#24313b');
    g.fillStyle=base;g.fillRect(0,0,width,height);
    const wash=(x,y,r,ink)=>{
      const light=g.createRadialGradient(x*width,y*height,0,x*width,y*height,r);
      light.addColorStop(0,ink);light.addColorStop(1,'transparent');
      g.fillStyle=light;g.fillRect(0,0,width,height);
    };
    wash(.12,.2,Math.max(width*.42,height*.38),'#647d8e56');
    wash(.88,.81,Math.max(width*.38,height*.39),'#82909a36');
    wash(.49,.49,Math.max(width*.38,height*.43),'#0c101785');

    // Broad silver reflections belong to the same curves as individual hairline strands.
    // A soft granular undercoat prevents the reflection from becoming a flat band.
    const haze=canvas(width*.28,height*.28), b=haze.getContext('2d');
    for(let bank=0;bank<2;bank++) {
      for(let j=0;j<90;j++) {
        const band=random()*2-1;
        b.strokeStyle=bank?'rgba(130,152,172,.026)':'rgba(144,173,187,.032)';
        b.lineWidth=(1+random()*3.8)*haze.height*.005;
        fiberPath(b,haze.width,haze.height,-.06,1.06,band,bank,random()*6,.002);
      }
    }
    g.save();g.filter='blur(5px)';g.drawImage(haze,0,0,width,height);g.restore();

    for(let bank=0;bank<2;bank++) {
      for(let j=0;j<194;j++) {
        const band=random()*2-1, bright=random()**3, phase=random()*Math.PI*2;
        const tint=bank ? [165,181,198] : [178,200,207];
        const alpha=(.046+.32*bright)*(.63+.37*Math.abs(band));
        const start=random()<.70?-.06:random()*.64;
        const end=random()<.67?1.06:Math.min(1.06,start+.16+random()*.67);
        const grad=g.createLinearGradient(start*width,0,end*width,0);
        const color=a=>'rgba('+tint.join(',')+','+a+')';
        grad.addColorStop(0,color(start<0?alpha*.73:0));
        grad.addColorStop(.22,color(alpha*(bank?.6:1)));
        grad.addColorStop(.61,color(alpha*(bank?1:.56)));
        grad.addColorStop(1,color(end>1?alpha*.84:0));
        g.strokeStyle=grad;g.lineWidth=.31+bright*.78;
        fiberPath(g,width,height,start,end,band,bank,phase,.0024+.0018*random());
      }
    }
    const glints=[];
    for(let i=0;i<31;i++) glints.push({start:random(),band:random()*2-1,bank:i%2,
      alpha:.06+random()*.22,phase:random()*6.28, speed:.008+random()*.014});
    // Very fine film texture only. It never scintillates under the lyric.
    const filmImg=g.getImageData(0,0,width,height),filmData=filmImg.data;
    const grainCount=Math.floor(width*height*.045);
    for(let i=0;i<grainCount;i++) {
      const a=random()*.050, gx=random()*width, gy=random()*height;
      const x1=gx+.7, y1=gy+.7;
      if(x1<=0||y1<=0||gx>=width||gy>=height||a<=.0005) continue;
      const ix0=Math.max(0,gx|0), iy0=Math.max(0,gy|0);
      const ix1=Math.min(width-1,x1|0), iy1=Math.min(height-1,y1|0);
      for(let py=iy0;py<=iy1;py++) {
        const covY=Math.min(y1,py+1)-Math.max(gy,py);
        if(covY<=0) continue;
        const rowOff=py*width;
        for(let px=ix0;px<=ix1;px++) {
          const covX=Math.min(x1,px+1)-Math.max(gx,px);
          if(covX<=0) continue;
          const eff=a*covX*covY;
          const o=(rowOff+px)*4;
          filmData[o]=Math.min(255,(filmData[o]+(206-filmData[o])*eff+.5)|0);
          filmData[o+1]=Math.min(255,(filmData[o+1]+(214-filmData[o+1])*eff+.5)|0);
          filmData[o+2]=Math.min(255,(filmData[o+2]+(220-filmData[o+2])*eff+.5)|0);
        }
      }
    }
    g.putImageData(filmImg,0,0);
    return {plate,w,h,glints};
  }
  function wrap(ctx, paragraph, width) {
    const rows = [];
    let row = '';
    for (const { segment } of segmenter.segment(paragraph)) {
      if (row && ctx.measureText(row + segment).width > width) {
        rows.push(row);
        row = '';
      }
      row += segment;
    }
    rows.push(row);
    return rows;
  }

  function splitRows(ctx, text, maxWidth, fontSize) {
    return text.split('\n').flatMap(paragraph => {
      const rows = wrap(ctx, paragraph, maxWidth);
      if (rows.length === 1) return rows;
      const average = ctx.measureText(paragraph).width / rows.length;
      const balanced = wrap(ctx, paragraph, Math.min(maxWidth, average + fontSize * .65));
      return balanced.length === rows.length ? balanced : rows;
    });
  }

  function makeLyric(w, h, text) {
    const resolution = 2;
    const probe = canvas(1, 1).getContext('2d');
    probe.textAlign = 'center';
    const maxWidth = w * (w < 520 ? .86 : .74);
    let size = Math.min(w * .084, h * .147, 106);
    probe.font = `750 ${size}px ${fontFamily}`;
    const singleRowWidth = Math.max(1, ...text.split('\n').map(line => probe.measureText(line).width));
    size = Math.min(size, Math.max(Math.min(w * .065, 31), size * maxWidth / singleRowWidth));
    probe.font = `750 ${size}px ${fontFamily}`;
    let rows = splitRows(probe, text, maxWidth, size);
    while (size > 8 && size * rows.length * 1.24 > h * .62) {
      size *= .85;
      probe.font = `750 ${size}px ${fontFamily}`;
      rows = splitRows(probe, text, maxWidth, size);
    }
    const logicalWidth = Math.ceil(Math.max(1, ...rows.map(row => probe.measureText(row).width)) + size * .5);
    const lineHeight = size * 1.25;
    const logicalHeight = Math.ceil(lineHeight * rows.length + size * .4);
    const core = canvas(logicalWidth * resolution, logicalHeight * resolution);
    const ctx = core.getContext('2d', { willReadFrequently: true });
    ctx.scale(resolution, resolution);
    ctx.font = probe.font;
    ctx.textAlign = 'center';
    ctx.textBaseline = 'alphabetic';
    ctx.fillStyle = '#ffffff';

    const centers = [];
    const bands = rows.map((row, i) => {
      const m = probe.measureText(row);
      const y = logicalHeight / 2 + (i - (rows.length - 1) / 2) * lineHeight;
      const ascent = m.actualBoundingBoxAscent;
      const descent = m.actualBoundingBoxDescent;
      const base = y + (ascent - descent) / 2;
      const center = (logicalWidth + m.actualBoundingBoxLeft - m.actualBoundingBoxRight) / 2;
      ctx.fillText(row, center, base);
      const left = center - m.width / 2;
      const right = left + m.width;
      centers.push({ left, right });
      return { top: Math.max(0, Math.floor(y - lineHeight / 2)), bottom: Math.min(logicalHeight, Math.floor(y + lineHeight / 2)) };
    });

    const image = ctx.getImageData(0, 0, core.width, core.height);
    const rgba = image.data;
    const mask = new Uint8Array(core.width * core.height);
    const random = randomFrom(9361 + text.codePointAt(0));
    const pitChance = size < 36 ? .12 : .21;
    for (let y = 0; y < core.height; y++) {
      for (let x = 0; x < core.width; x++) {
        const pixel = y * core.width + x;
        const at = pixel * 4;
        if (!rgba[at + 3]) continue;
        mask[pixel] = rgba[at + 3];
        const grain = random();
        const light = 194 + Math.round(28 * grain + 10 * Math.sin(x * .15 + y * .21));
        rgba[at] = light - 15;
        rgba[at + 1] = light + 1;
        rgba[at + 2] = light + 13;
        rgba[at + 3] *= grain < pitChance ? .29 + grain : .69 + .29 * grain;
      }
    }
    ctx.putImageData(image, 0, 0);

    const cell = Math.max(1.05, size / 29, Math.sqrt(logicalWidth * logicalHeight / 15600));
    const grains = [];
    const sparkles = [];
    for (let row = 0; row < bands.length; row++) {
      const { top, bottom } = bands[row];
      const { left, right } = centers[row];
      for (let y = top + cell / 2; y < bottom; y += cell) {
        for (let x = left - size * .1; x < right + size * .1; x += cell) {
          const px = x + (random() - .5) * cell;
          const py = y + (random() - .5) * cell;
          const column = Math.floor(px * resolution);
          const sample = Math.floor(py * resolution) * core.width + column;
          if (column < 0 || column >= core.width || mask[sample] < 110 || sample >= mask.length) continue;

          const brightness = random();
          const direction = random() * Math.PI * 2;
          const range = size * (.19 + random() * .82);
          const tone = Math.floor(brightness * particleColors.length);
          const grain = {
            x: px, y: py, dx: Math.cos(direction) * range, dy: Math.sin(direction) * range * .52,
            width: .5 + brightness * Math.min(1.28, size * .024),
            alpha: .32 + brightness * .63, tone,
            delay: Math.max(0, Math.min(1, px / logicalWidth)) * .2 + random() * .17,
          };
          grains.push(grain);
          if (brightness > .974) sparkles.push(grain);
        }
      }
    }
    const settled = canvas(core.width, core.height);
    const still = settled.getContext('2d');
    still.drawImage(core, 0, 0);
    still.scale(resolution, resolution);
    for (const grain of grains) {
      still.fillStyle = particleColors[grain.tone];
      still.globalAlpha = grain.alpha;
      still.fillRect(grain.x - grain.width / 2, grain.y - grain.width * .38, grain.width, grain.width * .76);
    }
    return { w, h, text, core, settled, grains, sparkles, logicalWidth, logicalHeight };
  }

  function draw(ctx, { w, h, t, age, duration, text, reduced }) {
    if (w < 1 || h < 1) return;
    if (!atmosphere || atmosphere.w !== w || atmosphere.h !== h) atmosphere = makeAtmosphere(w, h);
    const time = reduced ? 0 : t;
    ctx.save();
    const sway = Math.sin(time * .086);
    ctx.save();
    ctx.translate(-w*(.016+sway*.007),-h*(.019+Math.sin(time*.067)*.006));
    ctx.scale(1.032,1.038);
    ctx.drawImage(atmosphere.plate,0,0,w,h);
    for(const light of atmosphere.glints){
      const midpoint=((light.start + time*light.speed)%1.3)-.14;
      const length=.022+.017*(1+Math.sin(light.phase));
      const gradient=ctx.createLinearGradient((midpoint-length)*w,0,(midpoint+length)*w,0);
      gradient.addColorStop(0,'transparent');
      gradient.addColorStop(.57,'rgba(215,220,218,'+light.alpha+')');
      gradient.addColorStop(1,'transparent');
      ctx.strokeStyle=gradient;ctx.lineWidth=.63;
      fiberPath(ctx,w,h,midpoint-length,midpoint+length,light.band,light.bank,light.phase,.002);
    }
    ctx.restore();
    if (!text || !text.trim()) {
      ctx.restore();
      return;
    }

    if (!lyric || lyric.w !== w || lyric.h !== h || lyric.text !== text) lyric = makeLyric(w, h, text);
    const { core, settled, grains, sparkles, logicalWidth, logicalHeight } = lyric;
    ctx.translate(Math.round((w - logicalWidth) / 2), Math.round(h * .49 - logicalHeight / 2));
    const gather = reduced ? 1 : age / Math.min(1.14, duration * .33);
    const exitLength = Math.min(.81, duration * .25);
    const release = reduced ? 0 : smooth((age - duration + exitLength) / exitLength);

    if (gather >= 1 && release === 0) {
      ctx.drawImage(settled, 0, 0, logicalWidth, logicalHeight);
      ctx.fillStyle = '#fbfdff';
      for (const grain of sparkles) {
        ctx.globalAlpha = .06 + .37 * (.5 + .5 * Math.sin(time * .69 + grain.x * 2.13)) ** 4;
        ctx.fillRect(grain.x - grain.width * .65, grain.y - grain.width * .44, grain.width * 1.3, grain.width * .88);
      }
      ctx.restore();
      return;
    }

    const width = logicalWidth;
    const strips = Math.max(1, Math.ceil(width / 11));
    const coreScale = core.width / width;
    for (let i = 0; i < strips; i++) {
      const start = Math.round(i * width / strips);
      const end = Math.round((i + 1) * width / strips);
      ctx.globalAlpha = smooth((gather - .29 - .19 * i / strips) / .48) * (1 - smooth(release / .69));
      ctx.drawImage(core, start * coreScale, 0, (end - start) * coreScale, core.height, start, 0, end - start, logicalHeight);
    }

    for (const grain of grains) {
      const settledAmount = smooth((gather - grain.delay) / .63);
      const scatter = 1 - settledAmount;
      const flow = scatter * (1 + scatter * .36) - release * (1 + release * .27);
      const x = grain.x + grain.dx * flow + release * release * 15;
      const y = grain.y + grain.dy * flow + grain.dx * (.28 * Math.sin(scatter * Math.PI) - .14 * release);
      ctx.globalAlpha = grain.alpha * (.05 + .95 * smooth((gather - grain.delay * .29) / .44)) * (1 - release ** 2.2);
      ctx.fillStyle = particleColors[grain.tone];
      ctx.fillRect(x - grain.width / 2, y - grain.width * .38, grain.width, grain.width * (.76 - release * .19));
    }
    ctx.restore();
  }

  window.focusPhoton = { draw, deactivate() { atmosphere = lyric = undefined; } };
})();

