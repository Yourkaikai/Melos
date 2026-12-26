(() => {
  'use strict';
  const defaultLevels=8;
  const clamp=x=>Math.max(0,Math.min(1,x));
  const smooth=x=>{x=clamp(x);return x*x*(3-2*x)};
  const atlasesByLayout = new WeakMap();
  function canvas(n) {
    const c=document.createElement('canvas');c.width=c.height=n;return c;
  }
  function bake(glyph,theme,seed) {
    const levels=theme==='tide'?20:defaultLevels;
    const n=glyph.mask.width;
    const alpha=glyph.mask.getContext('2d').getImageData(0,0,n,n).data;
    const plate=canvas(n),g=plate.getContext('2d');
    const ink=g.createImageData(n,n);
    const bands=new Uint8Array(n*n);
    let rng=seed;
    const random=()=>{rng=(Math.imul(rng,1664525)+1013904223)>>>0;return rng/4294967296};
    const base=theme==='dusk'?[220,210,198]:theme==='mist'?[218,217,211]:[214,215,210];
    for(let y=0;y<n;y++) for(let x=0;x<n;x++) {
      const o=(y*n+x)*4;
      if(!alpha[o+3])continue;
      // u and v span the ink block rather than the larger padded mask.
      const u=(x/n-.16)/.68,v=(y/n-.11)/.66,r=random();
      let field,light,grainAlpha=1;
      if(theme==='mist'){
        const fog=window.focusMist.billow(u*2.7+seed%9*.6,v*2.6-(seed%11)*.4,33);
        field=.18+.49*u-.14*v+.91*(fog-.42);
        light=(fog-.46)*110 + (r-.5)*10 + (1-v)*4;
        grainAlpha=.72+.28*smooth((fog-.29)*4);
      }else if(theme==='dusk'){
        field=.12+.76*u-.22*(v-.5)+.095*Math.sin(6*v+seed%7*.18);
        const facing=(alpha[o+3]-(alpha[o-4*n-1]||0))/255;
        light=(1-u)*9+(1-v)*6+8*Math.sin((u-v*.34)*6.5)+(r-.5)*17
          +facing*12-(r>.973?32:0);
      }else{
        const wave=v+.10*Math.sin(u*2.3+.3)+.024*Math.sin(u*5.2-v*6);
        field=wave*.88+.045;
        const crest=Math.exp(-(((wave-.58)/.065)**2));
        light=12*Math.cos(wave*7.5)-21*crest+(r-.5)*3;
      }
      const band=Math.min(levels-1,Math.floor(clamp(field)*levels));
      bands[y*n+x]=band;
      for(let channel=0;channel<3;channel++)ink.data[o+channel]=base[channel]+light;
      ink.data[o+3]=alpha[o+3]*grainAlpha;
    }
    g.putImageData(ink,0,0);
    const layers=window.focusInkLayers.bake(ink,bands,levels,theme==='mist');
    return {plate,layers};
  }

  function plates(layout,theme){
    let atlases=atlasesByLayout.get(layout);
    if (!atlases) {
      atlases=[];
      atlasesByLayout.set(layout,atlases);
    }
    while(atlases.length<layout.glyphs.length) {
      const glyph=layout.glyphs[atlases.length];
      atlases.push(glyph.isColorEmoji||!glyph.inkBounds?null:bake(glyph,theme,glyph.char.codePointAt(0)));
      if(layout.warming)break;
    }
    return atlases;
  }
  function release(layout,free) {
    for(const atlas of atlasesByLayout.get(layout)||[]) {
      if(!atlas)continue;
      free(atlas);
      for(const layer of atlas.layers)free(layer);
    }
    atlasesByLayout.delete(layout);
  }
  const stamp=window.focusInkLayers.stamp;
  function mist(ctx,frame,glyph,atlas,size,p,retired,seed) {
    const breeze=window.focusMist.wind(frame.reduced?0:frame.t);
    const drift=breeze.x*.42-.72;
    const levels=atlas.layers.length;
    if(p>=1&&retired===0){
      stamp(ctx,atlas.plate,glyph,0,0,1);
      const bank=3.0+2.7*Math.sin((frame.reduced?0:frame.t)*.26+glyph.cx/frame.w*4.2);
      ctx.save();ctx.globalCompositeOperation='screen';
      for(let k=0;k<levels;k++){
        const sheen=.16*Math.exp(-(((k-bank)/1.65)**2));
        if(sheen>.009)stamp(ctx,atlas.layers[k].c,glyph,0,0,sheen);
      }
      ctx.restore();return;
    }
    for(let k=0;k<levels;k++){
      const layer=atlas.layers[k],s=k/(levels-1);
      if(retired>0){
        const evaporated=smooth((retired-.21*s)/(.79+.005*s));
        stamp(ctx,layer.c,glyph,0,0,(1-evaporated)**1.35);
        const haze=Math.sin(Math.PI*evaporated)*.80*(1-.38*evaporated);
        stamp(ctx,layer.vapor,glyph,-drift*size*.26*evaporated,
          -size*(.16+.10*s)*evaporated,haze,1+.12*evaporated);
        continue;
      }
      const open=smooth((p-.28*s)/.72);
      const loose=1-open, visible=open;
      const dx=size*drift*(loose**1.25)*(.51+.54*s);
      const dy=size*(breeze.y*.24+.09*Math.sin(seed+k*1.6))*loose;
      const fog=clamp(loose*2.3);
      stamp(ctx,layer.cloud,glyph,dx*1.22,dy*1.08,visible*fog*1.32);
      stamp(ctx,layer.c,glyph,dx,dy,visible*(1-fog*.80));
    }
  }
  function film(ctx,frame,glyph,atlas,size,p,retired) {
    const levels=atlas.layers.length;
    const x=glyph.cx/frame.w;
    const edge=window.focusCoverFields.filmEdge(glyph.top/frame.h,frame.reduced?0:(frame.current ?? frame.t),frame.music);
    const lit=clamp(1-Math.abs(x-edge-.12)*2.1);
    if(p>=1&&retired===0){
      stamp(ctx,atlas.plate,glyph,0,0,.986);
      const band=Math.floor(clamp((x-edge+.32)*1.5)*(levels-1));
      ctx.save();ctx.globalCompositeOperation='screen';
      stamp(ctx,atlas.layers[band].c,glyph,0,0,.075*lit);ctx.restore();return;
    }
    for(let k=0;k<levels;k++){
      const band=k/(levels-1);
      const layer=atlas.layers[k];
      const developed=smooth((p-.47*band)/.53);
      const washed=smooth((retired-.26*band)/.74);
      const latent=1-developed,visible=developed*(1-washed);
      const offset=size*(latent*.18+washed*.21);
      const flare=Math.sin(Math.PI*developed)*.52;
      // Optical offset is confined to the advancing exposure edge.
      ctx.save();ctx.globalCompositeOperation='screen';
      stamp(ctx,layer.c,glyph,-offset*1.8,-offset*.73,flare*(1-washed)*(.48+.42*lit));ctx.restore();
      stamp(ctx,layer.c,glyph,-offset,-offset*.40,visible);
    }
  }
  function water(ctx,frame,glyph,atlas,size,p,retired) {
    const x=glyph.cx/frame.w,t=frame.reduced?0:(frame.current ?? frame.t);
    const levels=atlas.layers.length;
    const field=window.focusCoverFields.waterline(x,t,frame.music);
    const slope=window.focusCoverFields.waterline(x+.014,t,frame.music)-field;
    const currentSign=slope>=0?1:-1;
    const held=p>=1&&retired===0;
    if(held)stamp(ctx,atlas.plate,glyph,0,0,.90);
    for(let k=0;k<levels;k++){
      const s=k/(levels-1);
      const open=held?1:smooth((p-.30*(1-s))/.70);
      const leave=held?0:smooth((retired-.22*s)/.78);
      const loose=1-open,weight=open*(1-leave);
      // A stationary silhouette holds. The bright waterline continues through its lower strokes.
      const wave=Math.sin((s*.52+field*.95)*Math.PI*2);
      const shift=size*currentSign*((.27+.35*s)*loose*(.65+wave*.35)-leave*(.31+wave*.33));
      const dy=size*((1-s)*.18*loose+s*.13*leave);
      const reflected=Math.exp(-(((s+field*.9-.84)/.18)**2));
      if(!held||reflected>.03)stamp(ctx,atlas.layers[k].c,glyph,shift,dy,weight*((held?0:.90)+.10*reflected));
      if(reflected>.03){
        ctx.save();ctx.globalCompositeOperation='screen';
        stamp(ctx,atlas.layers[k].c,glyph,shift+size*.010,dy+size*.009,weight*.21*reflected);ctx.restore();
      }
    }
  }
  function draw(ctx,frame,theme,layout,timing,mods,withGlyphMod) {
    const atlases=plates(layout,theme);
    if(layout.warming)return;
    ctx.save();
    for(let i=0;i<layout.glyphs.length;i++){
      const glyph=layout.glyphs[i],p=timing.enters[i],retired=timing.leaves[i];
      if(!p||retired>=1)continue;
      withGlyphMod(ctx,glyph,mods?.[i],()=>{
        if(glyph.isColorEmoji)stamp(ctx,glyph.mask,glyph,0,0,smooth(p)*(1-smooth(retired)));
        else if(!atlases[i])return;
        else if(theme==='mist')mist(ctx,frame,glyph,atlases[i],layout.size,p,retired,glyph.char.codePointAt(0)%19);
        else if(theme==='dusk')film(ctx,frame,glyph,atlases[i],layout.size,p,retired);
        else water(ctx,frame,glyph,atlases[i],layout.size,p,retired);
      });
    }
    ctx.restore();
  }
  window.focusAirStage={draw,release};
})();
