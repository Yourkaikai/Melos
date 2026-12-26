(() => {
  'use strict';
  // Large colored folds are drawn over the original animated cover. The same
  // two fields are sampled by the exposure and refraction in the lyric strokes.
  function filmEdge(y,t,music) {
    return .19 + y * .50 - .19 * Math.sin(y*3.1 + .25 + Math.sin(t*.060)*.4)
      + .033 * Math.sin(t*.083 + y*4.2)
      + (music ? (.046*music.energy+.098*music.drive)*Math.sin(3.3*y-.45*t)+.018*music.kick : 0);
  }
  function tideHeight(x,t) {
    return .48 - .21*x + .18*Math.sin(x*5.25+.68+t*.049)
      + .072*Math.sin(x*8.6-.61-t*.081);
  }
  function pool(g,x,y,rx,ry,colors) {
    g.save();g.translate(x,y);g.scale(rx,ry);
    const ramp=g.createRadialGradient(0,0,0,0,0,1);
    for(const [a,c] of colors)ramp.addColorStop(a,c);
    g.fillStyle=ramp;g.fillRect(-1,-1,2,2);g.restore();
  }
  function foldedEdge(g,t,offset,width,colors,music) {
    // Adjacent strips share their vertices. A soft shoulder and a narrow
    // shoulder of light give the film a thickness without a hard ruled line.
    const steps=34;
    const strip = new Path2D();
    for (let j=0; j<=32; j++) {
      const y=j/32, x=filmEdge(y,t,music);
      if (!j) strip.moveTo(x,y); else strip.lineTo(x,y);
    }
    for (let j=32; j>=0; j--) {
      const y=j/32;
      strip.lineTo(filmEdge(y,t,music)+width/steps+.0006,y);
    }
    strip.closePath();
    g.save();
    g.translate(offset,0);
    for(let i=0;i<steps;i++){
      const lo=i/steps,hi=(i+1)/steps;
      const weight=Math.sin(Math.PI*(lo+hi)*.5);
      g.fillStyle='rgba('+colors+','+(weight*weight*.23)+')';
      g.fill(strip);
      g.translate(width/steps,0);
    }
    g.restore();
  }
  function paint(light,base,role,level,weight,alpha) {
    const color = light?.tone(base,role,level,weight) || base;
    const channels = [1,3,5].map(i=>parseInt(color.slice(i,i+2),16)).join(',');
    return alpha == null ? channels : 'rgba('+channels+','+alpha+')';
  }
  function film(g,t,light,music) {
    // Let the hot side of the fold keep a little amber, with its reverse
    // taking the darker album pigment. The two edges travel together.
    g.fillStyle=paint(light,'#3e1729',1,.15,.68,.16);g.fillRect(0,0,1,1);
    const amount = light?.amount || 0;
    const {energy=0,drive=0,spark=0,kick=0}=music||{};
    pool(g,.08+.04*Math.sin(t*.081),.12,.62+.08*energy,.75+.14*drive,[
      [0,paint(light,'#ffc378',3,.81,.28,.58+.13*amount)],[.47,paint(light,'#f1774c',1,.59,.36,.28)],[1,'rgba(217,113,88,0)']]);
    pool(g,.90,.76,.62,.85,[
      [0,paint(light,'#38173e',0,.11,.72,.70)],[.60,paint(light,'#482242',1,.19,.75,.31)],[1,'rgba(62,30,51,0)']]);
    const spread=.165+.034*energy+.074*drive+.03*kick;
    foldedEdge(g,t,.02,spread,paint(light,'#ffad6e',3,.76,.48),music);
    foldedEdge(g,t,spread+.014,.067,paint(light,'#622142',0,.21,.79),music);
    if (music) {
      // A warm exposure travels along the fold rather than across the text.
      const y=.5-.44*Math.cos(.54*t);
      pool(g,filmEdge(y,t,music)+spread*.54,y,.18+.072*drive,.32+.07*drive,[
        [0,paint(light,'#fff3c4',3,.84,.5,.18*spark+.38*drive+.17*kick)], [1,'rgba(255,206,124,0)']]);
    }
    pool(g,.73+Math.sin(t*.049)*.10,-.27,.41,.83,[
      [0,paint(light,'#ffdeae',2,.84,.75,.36)],[.6,paint(light,'#de8d7f',1,.64,.78,.13)],[1,'rgba(222,141,127,0)']]);
  }
  const gaussian=x=>Math.exp(-x*x);
  let waterGlass,litGlass,lastLight;
  function makeWaterGlass() {
    const c=document.createElement('canvas');c.width=720;c.height=456;
    const surface=c.getContext('2d'),image=surface.createImageData(c.width,c.height);
    for(let x=0;x<c.width;x++){
      const u=x/(c.width-1);
      const near=tideHeight(u,3)+.29-.17*Math.sin(u*3.1);
      const far=.15+.22*Math.sin(2.5+u*5.7)-.14*u;
      const nearStrength=gaussian((u-.04)/.41),farStrength=gaussian((u-.81)/.33);
      for(let y=0;y<c.height;y++){
        const v=y/(c.height-1);
        const bend=.045*Math.sin(u*10.4+v*5.2)+.026*Math.cos(v*12.7-u*9.3);
        const d=v-near+bend, f=v-far-.06*Math.sin(u*6.1+v*5.6);
        // A pool has a broad lit body on one side of the fold, with a much
        // finer turning edge. Most of the contour disappears into the water.
        const edge=(.30*gaussian(d/.023)+.75*gaussian((d-.05)/.098))*nearStrength;
        const farEdge=(.38*gaussian(f/.042)+.54*gaussian((f+.085)/.14))*farStrength;
        const fiber=.94+.06*Math.sin(u*33-v*38+5*Math.sin(u*8+v*6));
        const sum=edge+farEdge,o=(y*c.width+x)*4;
        if(sum<.002)continue;
        image.data[o]=(edge*70+farEdge*146)/sum;
        image.data[o+1]=(edge*170+farEdge*152)/sum;
        image.data[o+2]=(edge*164+farEdge*205)/sum;
        image.data[o+3]=Math.min(213,sum*192*fiber);
      }
    }
    surface.putImageData(image,0,0);return c;
  }
  function reflectedGlass(light) {
    if (!light) return waterGlass;
    if (lastLight === light) return litGlass;
    if (!litGlass) {
      litGlass=document.createElement('canvas');
      litGlass.width=waterGlass.width;
      litGlass.height=waterGlass.height;
    }
    // Carry the reflection along the moving caustic's own silhouette.
    const g=litGlass.getContext('2d');
    g.save();
    g.globalCompositeOperation='copy';
    g.drawImage(waterGlass,0,0);
    g.globalCompositeOperation='source-atop';
    const ramp=g.createLinearGradient(0,litGlass.height,litGlass.width,0);
    ramp.addColorStop(0,light.tone('#46aaa4',3,.76,.32));
    ramp.addColorStop(.70,light.tone('#96c9e7',2,.83,.65));
    ramp.addColorStop(1,light.tone('#6a9cbd',1,.68,.38));
    g.globalAlpha=.89*light.amount;
    g.fillStyle=ramp;
    g.fillRect(0,0,litGlass.width,litGlass.height);
    g.restore();
    lastLight=light;
    return litGlass;
  }
  // The shallows swell into view while the far bank recedes.
  // Use the same moving water surface for the image and glyph refraction.
  function tideLeft(t,music) {
    return -.08+.027*Math.sin(t*.068) + (music ? .048*music.drive*Math.sin(t*.43) : 0);
  }
  function tideOffset(t,music) {
    return -.075+.022*Math.sin(t*.09+.6)
      - (music ? .024*music.kick + .058*music.drive*Math.sin(t*.4) : 0);
  }
  function water(g,t,light,music) {
    if(!waterGlass)waterGlass=makeWaterGlass();
    pool(g,.07,.87,.94,.94,[[0,paint(light,'#056666',1,.36,.18,.81)],
      [.53,paint(light,'#084356',0,.23,.21,.52)],[1,'rgba(8,58,77,0)']]);
    pool(g,.80,-.12,.73,.89,[[0,paint(light,'#6284a5',2,.51,.31,.67)],
      [.47,paint(light,'#335e8e',3,.34,.39,.38)],[1,'rgba(45,76,124,0)']]);
    const surface=reflectedGlass(light);
    const x=tideLeft(t,music), y=tideOffset(t,music);
    g.drawImage(surface,x,y,1.16,1.18);
    if (music && music.spark + music.drive > .02) {
      g.save();
      g.globalCompositeOperation='screen';
      g.globalAlpha*=.3*music.spark+.5*music.drive+.14*music.kick;
      g.drawImage(surface,x-.026*music.drive,y-.031*music.kick,1.2,1.22);
      g.restore();
    }
  }
  function waterline(screenX,t,music) {
    const u=(screenX-tideLeft(t,music))/1.16;
    const near=tideHeight(u,3)+.29-.17*Math.sin(u*3.1);
    let v=near;
    for(let i=0;i<2;i++)v=near-.045*Math.sin(u*10.4+v*5.2)-.026*Math.cos(v*12.7-u*9.3);
    return v*1.18+tideOffset(t,music);
  }
  function drawBackground(g,frame,theme){
    const t=frame.reduced?0:(frame.current ?? frame.t);
    const music=frame.reduced?null:frame.music;
    g.save();g.scale(frame.w,frame.h);
    const warmth=frame.filmAmount ?? (theme==='dusk'?1:0);
    const alpha=g.globalAlpha;
    if(warmth<1){g.globalAlpha=alpha*(1-warmth);water(g,t,frame.coverLight,music)}
    if(warmth>0){g.globalAlpha=alpha*warmth;film(g,t,frame.coverLight,music)}
    g.restore();
  }
  window.focusCoverFields={ filmEdge,waterline,drawBackground,deactivate() {
    for (const surface of [waterGlass, litGlass]) if (surface) surface.width = surface.height = 1;
    waterGlass = litGlass = lastLight = undefined;
  } };
})();
