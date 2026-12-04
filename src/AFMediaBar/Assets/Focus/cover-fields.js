(() => {
  'use strict';
  // Large colored folds are drawn over the original animated cover. The same
  // two fields are sampled by the exposure and refraction in the lyric strokes.
  function filmEdge(y,t) {
    return .19 + y * .50 - .19 * Math.sin(y*3.1 + .25 + Math.sin(t*.060)*.4)
      + .033 * Math.sin(t*.083 + y*4.2);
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
  function foldedEdge(g,t,offset,width,colors) {
    // Adjacent strips share their vertices. A soft shoulder and a narrow
    // shoulder of light give the film a thickness without a hard ruled line.
    const steps=34;
    const strip = new Path2D();
    for (let j=0; j<=32; j++) {
      const y=j/32, x=filmEdge(y,t);
      if (!j) strip.moveTo(x,y); else strip.lineTo(x,y);
    }
    for (let j=32; j>=0; j--) {
      const y=j/32;
      strip.lineTo(filmEdge(y,t)+width/steps+.0006,y);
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
  function film(g,t) {
    g.fillStyle='rgba(62,23,41,.16)';g.fillRect(0,0,1,1);
    pool(g,.08+.04*Math.sin(t*.081),.12,.62,.75,[[0,'rgba(255,195,120,.58)'],[.47,'rgba(241,119,76,.23)'],[1,'rgba(217,113,88,0)']]);
    pool(g,.90,.76,.62,.85,[[0,'rgba(56,23,62,.70)'],[.60,'rgba(72,34,66,.31)'],[1,'rgba(62,30,51,0)']]);
    foldedEdge(g,t,.02,.165,'255,173,110');
    foldedEdge(g,t,.179,.067,'98,33,66');
    pool(g,.73+Math.sin(t*.049)*.10,-.27,.41,.83,[[0,'rgba(255,222,174,.36)'],[.6,'rgba(222,141,127,.13)'],[1,'rgba(222,141,127,0)']]);
  }
  const gaussian=x=>Math.exp(-x*x);
  let waterGlass;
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
  function water(g,t) {
    if(!waterGlass)waterGlass=makeWaterGlass();
    pool(g,.07,.87,.82,.79,[[0,'rgba(5,102,102,.78)'],[.53,'rgba(8,67,86,.44)'],[1,'rgba(8,58,77,0)']]);
    pool(g,.80,-.12,.59,.78,[[0,'rgba(98,132,165,.65)'],[.47,'rgba(51,94,142,.31)'],[1,'rgba(45,76,124,0)']]);
    g.drawImage(waterGlass,-.083+.033*Math.sin(t*.068),-.075+.028*Math.sin(t*.09+.6),1.16,1.15);
  }
  function waterline(screenX,t) {
    const u=(screenX+.083-.033*Math.sin(t*.068))/1.16;
    const near=tideHeight(u,3)+.29-.17*Math.sin(u*3.1);
    let v=near;
    for(let i=0;i<2;i++)v=near-.045*Math.sin(u*10.4+v*5.2)-.026*Math.cos(v*12.7-u*9.3);
    return v*1.15-.075+.028*Math.sin(t*.09+.6);
  }
  function drawBackground(g,frame,theme){
    const t=frame.reduced?0:frame.t;
    g.save();g.scale(frame.w,frame.h);
    if(theme==='dusk')film(g,t);else water(g,t);
    g.restore();
  }
  window.focusCoverFields={ filmEdge,waterline,drawBackground,deactivate() { waterGlass = undefined; } };
})();
