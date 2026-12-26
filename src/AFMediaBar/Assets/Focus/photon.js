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
    // Bow the upper and lower strands around the neighbouring verses.
    const room = smooth(1 - Math.abs(u - (bank ? .64 : .36)) * 3.3);
    if (bank === 0) {
      const curve = .32 - .46*u + .105*Math.sin(u*5.3+.10) - .074*room;
      const width = .11 + .105*Math.cos(u*6.0-.48);
      return curve + band*width + .048*Math.sin(u*8.6+band*2.7+.3);
    }
    const curve = .91 - .21*u + .105*Math.sin(u*5.5-.64) + .062*room;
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
    const g=plate.getContext('2d',{willReadFrequently:true});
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
    return {plate,w,h,glints,haze, crestStart:-10, armed:true};
  }

  // Reuse the exact fibre trajectories of the silver undercoat. Only the
  // reflected light moves with them, so the dark interval stays clear.
  function reflect(plate,light){
    if(plate.light===light)return plate.reflection;
    const {haze}=plate;
    const reflection=plate.reflection??=canvas(haze.width,haze.height);
    const g=reflection.getContext('2d');
    g.save();
    g.globalCompositeOperation='copy';
    g.drawImage(haze,0,0);
    g.globalCompositeOperation='source-over';
    g.drawImage(haze,0,0);
    g.globalCompositeOperation='source-in';
    const strip=g.createLinearGradient(0,0,haze.width*.27,haze.height);
    strip.addColorStop(0,light.tone('#aec9db',3,.50,.58));
    strip.addColorStop(.32,light.tone('#c5d0dc',3,.46,.42));
    strip.addColorStop(.51,'#00000000');
    strip.addColorStop(.78,light.tone('#879fb0',3,.45,.48));
    strip.addColorStop(1,light.tone('#d2e7f2',2,.55,.65));
    g.fillStyle=strip;
    g.fillRect(0,0,haze.width,haze.height);
    g.restore();
    plate.light=light;
    return reflection;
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

  function draw(ctx, { w, h, t, current, age, duration, text, reduced, paused, music }) {
    if (w < 1 || h < 1) return;
    if (!atmosphere || Math.abs(atmosphere.w-w)>w*.035 || Math.abs(atmosphere.h-h)>h*.035) {
      releaseSurface(atmosphere);
      atmosphere = makeAtmosphere(w, h);
    }
    const time = reduced ? 0 : t;
    const { kick = 0, spark = 0, drive = 0 } = (!reduced && music) || {};
    // Send a single short reflection down each bank on the attack.
    // A held bass note cannot repeatedly restart the same reflection.
    if (kick < .21) atmosphere.armed = true;
    if (!paused && atmosphere.armed && kick > .48 && time - atmosphere.crestStart > .51) {
      atmosphere.crestStart = time;
      atmosphere.armed = false;
    }
    const run = reduced ? 0 : (current ?? t);
    const progress = (time - atmosphere.crestStart) / .56;
    const sweep = !reduced && progress >= 0 && progress < 1 ? Math.sin(progress * Math.PI) : 0;
    ctx.save();
    const sway = Math.sin(time * .086);
    ctx.save();
    ctx.translate(-w*(.016+sway*.007),-h*(.019+Math.sin(time*.067)*.006));
    ctx.scale(1.032,1.038);
    ctx.drawImage(atmosphere.plate,0,0,w,h);
    const pigment=window.focusAlbum.material(reduced);
    if(pigment){
      ctx.save();
      ctx.globalCompositeOperation='screen';
      ctx.globalAlpha=.84*pigment.amount;
      ctx.drawImage(reflect(atmosphere,pigment),0,0,w,h);
      ctx.restore();
    }
    const glint=pigment?.tone('#d7dcda',3,.83,.62);
    // Bend long strands away from the fixed weave. Counter-propagating
    // crests cross the upper and lower banks without moving the lyric.
    const lift = .028*kick + .063*drive;
    if(lift > .0004) {
      ctx.save();
      ctx.globalCompositeOperation='screen';
      ctx.strokeStyle=glint||'#c4ddeb';
      for(let bank=0;bank<2;bank++){
        const sign=bank ? -1 : 1;
        const angle=run*.61*sign;
        for(let i=0;i<14;i++){
          const v=(i-6.5)/7;
          const bend=lift*(1-.48*v*v);
          ctx.lineWidth=(i%5===0?2.6:.87)*Math.max(.68,h/850);
          ctx.globalAlpha=(.08*kick+.16*drive+.065*spark)*(1-.38*Math.abs(v));
          fiberPath(ctx,w,h,0,1,v,bank,angle+v,sign*bend);
        }
      }
      ctx.restore();
    }
    for(const light of atmosphere.glints){
      const midpoint=((light.start + run*light.speed)%1.3)-.14;
      const length=(.022+.017*(1+Math.sin(light.phase)))*(1+1.44*drive+.68*kick);
      const gradient=ctx.createLinearGradient((midpoint-length)*w,0,(midpoint+length)*w,0);
      gradient.addColorStop(0,'transparent');
      const opacity = Math.min(.9, light.alpha*(1+.72*(pigment?.amount||0)+1.1*spark+.89*drive+.48*kick));
      gradient.addColorStop(.57,glint
        ? glint+Math.round(opacity*255).toString(16).padStart(2,'0')
        : 'rgba(215,220,218,'+opacity+')');
      gradient.addColorStop(1,'transparent');
      ctx.strokeStyle=gradient;ctx.lineWidth=.63+.8*drive+.27*kick;
      fiberPath(ctx,w,h,midpoint-length,midpoint+length,light.band,light.bank,light.phase,.002);
      if(sweep>0 && light.alpha>.15){
        const travel=1.28*progress-.14+.085*Math.sin(light.phase);
        const x=light.bank ? 1-travel : travel;
        const width=.097+.105*drive;
        const crest=ctx.createLinearGradient((x-width)*w,0,(x+width)*w,0);
        crest.addColorStop(0,'transparent');
        crest.addColorStop(light.bank ? .28 : .72,glint||'#d5e8f5');
        crest.addColorStop(1,'transparent');
        ctx.lineWidth=1.55+1.82*drive;
        ctx.globalAlpha=Math.min(.85,sweep*light.alpha*(1.68+1.25*drive+.67*spark));
        ctx.strokeStyle=crest;
        fiberPath(ctx,w,h,x-width,x+width,light.band,light.bank,light.phase,.002);
        ctx.globalAlpha=1;
      }
    }
    ctx.restore();
    if (!text || !text.trim()) {
      ctx.restore();
      return;
    }

    if (!lyric || lyric.w !== w || lyric.h !== h || lyric.text !== text) {
      releaseSurface(lyric);
      lyric = makeLyric(w, h, text);
    }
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

  function releaseSurface(cache) {
    for (const value of Object.values(cache || {})) if (value?.getContext) value.width=value.height=0;
  }
  window.focusPhoton = { draw, deactivate() { releaseSurface(atmosphere); releaseSurface(lyric); atmosphere = lyric = undefined; } };
})();

