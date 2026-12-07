'use strict';
window.focusGold = (() => {
const families='"Microsoft YaHei","PingFang SC","Noto Sans CJK SC",sans-serif';
const TAU=Math.PI*2;
const clamp=t=>Math.max(0,Math.min(1,t));
function smooth(t){t=clamp(t);return t*t*(3-2*t)}
function rng(seed){return ()=>{seed=(Math.imul(seed,1664525)+1013904223)>>>0;return seed/4294967296}}
let ctx,w,h,fontSize,segment,index,text='',plates=[],stars=[],letters=[],sample;
function surface(width,height){const c=document.createElement('canvas');c.width=Math.ceil(width);c.height=Math.ceil(height);return c}
function glow(g,x,y,r,color){const grad=g.createRadialGradient(x,y,0,x,y,r);grad.addColorStop(0,color);grad.addColorStop(1,'transparent');g.fillStyle=grad;g.fillRect(x-r,y-r,r*2,r*2)}
// Grain banks have a dense eroded lip, a fine veil and loose sand between the two.
function dustPlates(){
 const scale=Math.min(1.05,1480/Math.max(w,h)),width=Math.ceil(w*scale),height=Math.ceil(h*scale);
 const random=rng(881),portrait=h>w, area=width*height;
 plates=[];stars=[];
 const curves=[
  u=>.12+.27*Math.sin(u*4.5+.04)+.037*Math.sin(u*9.1+.4),
  u=>.79+.18*Math.sin(u*5.2+.63)-.049*Math.sin(u*9.3-.1),
  u=>.30+.24*Math.sin(u*4.3+.44)+.040*Math.sin(u*7.9+1.4)
 ];
 const toneRgb=[
  [[176,146,101],[230,197,144],[246,225,171],[136,113,90]],
  [[149,112,82],[196,155,113],[232,205,178],[121,119,128]],
  [[152,154,158],[185,172,146],[204,186,162],[116,119,125]]
 ];
 for(let layer=0;layer<3;layer++){
  const c=surface(width,height),g=c.getContext('2d'),colors=toneRgb[layer];
  const img=g.createImageData(width,height),data=img.data;
  const count=Math.floor(area*[.097,.099,.042][layer]);
  const layerScale=layer===2?.86:1;
  for(let i=0;i<count;i++){
   const u=random()*1.22-.11, lane=random(), r=random();
   const spread=(random()+random()+random()-1.5);
   const center=curves[layer](u);

   const span=(portrait?.10:.135)*(.57+.57*(.5+.5*Math.sin(u*8.9+layer*2.7)));
   let offset;
   if(lane<.45){
    const strand=Math.floor(random()*15)/14-.5;
    offset=span*(strand*.82 + .11*Math.sin(u*8+layer+strand*4)) + spread*span*(.010+random()*.08);
   }else if(lane<.88){
    offset=span*(spread*.74+.15*Math.sin(u*8+spread*6));
   }else{
    offset=span*spread*2.1;
   }
   const y=center+offset;
   // Shear the banks to form delicate irregular folds rather than a constant-width stripe.
   const folded=u+.023*Math.sin(y*12+u*5+layer)+offset*.33;
   const brightness=(.43+.57*(.5+.5*Math.sin(u*14+4*spread+layer)))*(.52+.48*Math.abs(u-.48)*1.8);
   const centerFall=.30+.70*clamp(Math.abs(y-.49)*4.7+Math.abs(folded-.5)*.51);
   const baseAlpha=(.21+.76*r*r)*brightness*centerFall*layerScale;
   const rgb=colors[r>.984?2:r>.69?1:r>.22?0:3];
   const grain=.45+random()*.70+(r>.992?.68:0);
   const gh=grain*(.62+random()*.44);
   const x0=folded*width, y0=y*height, x1=x0+grain, y1=y0+gh;
   if(x1<=0||y1<=0||x0>=width||y0>=height||baseAlpha<=.002)continue;
   const ix0=Math.max(0,x0|0), iy0=Math.max(0,y0|0);
   const ix1=Math.min(width-1,x1|0), iy1=Math.min(height-1,y1|0);
   const cr=rgb[0], cg=rgb[1], cb=rgb[2];
   for(let py=iy0;py<=iy1;py++){
    const covY=Math.min(y1,py+1)-Math.max(y0,py);
    if(covY<=0)continue;
    const rowOff=py*width;
    for(let px=ix0;px<=ix1;px++){
     const covX=Math.min(x1,px+1)-Math.max(x0,px);
     if(covX<=0)continue;
     const sa=(baseAlpha*covX*covY*255+.5)|0;
     if(sa<=0)continue;
     const o=(rowOff+px)*4;
     const da=data[o+3];
     if(da===0){
      data[o]=cr;data[o+1]=cg;data[o+2]=cb;data[o+3]=sa;
     }else{
      const inv=255-sa;
      const outA=sa+((da*inv+127)/255|0);
      if(outA>0){
       const denom=outA*255;
       data[o]=((cr*sa*255+data[o]*da*inv)/denom+.5)|0;
       data[o+1]=((cg*sa*255+data[o+1]*da*inv)/denom+.5)|0;
       data[o+2]=((cb*sa*255+data[o+2]*da*inv)/denom+.5)|0;
       data[o+3]=outA;
      }
     }
    }
   }
  }
  g.putImageData(img,0,0);
  plates.push(c);
 }
 for(let i=0;i<Math.max(46,Math.floor(area/5600));i++){
  const u=random();
  stars.push([u, i%3===0?random():curves[i%2](u)+(random()-.5)*.18, random(),random()*TAU]);
 }
}
function typeset(){
 const scale=1;
 fontSize=Math.max(16,Math.min(Math.min(w*.085,h*.114)*scale,w*.83/(text.length+.25)));
 const mask=surface(Math.ceil(fontSize*(text.length+.55)),Math.ceil(fontSize*1.65)),g=mask.getContext('2d',{willReadFrequently:true});
 const weight=850;
 g.font=weight+' '+fontSize+'px '+families; 
 g.fillStyle='white';g.textAlign='center';g.textBaseline='middle';g.fillText(text,mask.width/2,mask.height/2);
 sample=mask;letters=[];
 {
  const pixels=g.getImageData(0,0,mask.width,mask.height),img=pixels.data,random=rng(1237+index);
  const step=Math.max(2,Math.floor(fontSize/27));
  for(let y=1;y<mask.height-1;y+=step)for(let x=1;x<mask.width-1;x+=step){
   const at=(y*mask.width+x)*4+3;
   if(img[at]<96)continue;
   letters.push([x-mask.width/2,y-mask.height/2,(random()-.5)*fontSize*1.25,(-.8+random()*1.55)*fontSize,random(),random()*TAU]);
  }
  for(let n=0;n<img.length;n+=4){
   if(!img[n+3])continue;
   const grain=random(), fleck=grain>.86;
   img[n]=fleck?255:224+grain*35;img[n+1]=fleck?246:174+grain*46;img[n+2]=fleck?186:94+grain*56;
   img[n+3]*=grain<.16?.12+grain:.8+.2*grain;
  }
  g.putImageData(pixels,0,0);
 }

}
function dust(t){
 const g=ctx,base=g.createLinearGradient(w*.17,0,w*.76,h);
 base.addColorStop(0,'#1c1b1b');base.addColorStop(.33,'#17171b');base.addColorStop(.62,'#15161b');base.addColorStop(1,'#221e1b');
 g.fillStyle=base;g.fillRect(0,0,w,h);
 // Broad indirect light separates the planes without lighting the resting lyric area.
 glow(g,w*.14,h*.28,Math.max(h*.58,w*.30),'#a17c495b');
 glow(g,w*.85,h*.70,Math.max(h*.55,w*.28),'#9573543d');
 glow(g,w*.57,h*.57,Math.max(h*.60,w*.29),'#12151a72');
 plates.forEach((v,i)=>{
  const dx=Math.sin(t*.105+i*1.63)*w*(.008+i*.002),dy=Math.cos(t*.092+i)*h*.011;
  g.drawImage(v,-w*.025+dx,-h*.025+dy,w*1.05,h*1.05);
 });
 for(const [x,y,z,offset] of stars){
  const px=x*w+Math.sin(t*.125+offset)*5, py=y*h+Math.cos(t*.09+offset)*5;
  g.globalAlpha=.13+z*.42+.09*Math.sin(offset+t*.50);
  g.fillStyle=z>.65?'#e4cb9c':'#b2a89a';g.beginPath();g.arc(px,py,.35+z*z*.90,0,TAU);g.fill();
  if(z>.955)glow(g,px,py,4.6,'#dbc59946');
 }
 g.globalAlpha=1;
}
function starWords(a,t){
 const g=ctx,entry=smooth(a/.85),leave=smooth((a-(segment-.58))/.58),scatter=1-entry+leave;
 const alpha=smooth((a-.08)/.65)*(1-smooth((a-(segment-.58))/.43));
 g.save();g.translate(w/2,h/2);
 g.textAlign='center';g.textBaseline='middle';g.font='850 '+fontSize+'px '+families;
 g.globalAlpha=alpha;g.shadowBlur=fontSize*.16;g.shadowColor='#f3bb568c';g.drawImage(sample,-sample.width/2,-sample.height/2);g.shadowBlur=0;
 for(const [x,y,vx,vy,z,ph] of letters){
  const displace=scatter*(.65+z*.7),lift=scatter*scatter*fontSize*.25;
  const px=x+vx*displace+Math.sin(t*.7+ph)*(.5+2.7*scatter),py=y+vy*displace-lift;
  g.globalAlpha=(.17+.59*z)*(scatter>.06?(.3+.7*Math.sin(Math.PI*(.1+.75*clamp(1-scatter)))):1);
  g.fillStyle=z>.5?'#fff5b7':'#ce9e54';g.fillRect(px,py,.7+1.4*z,.7+1.2*z);
 }
 g.restore();
}

function drawBackground(context,frame){
 ctx=context;
 const resized=w!==frame.w || h!==frame.h;
 w=frame.w;h=frame.h;segment=frame.duration;index=frame.index;
 if(resized)dustPlates();
 dust(frame.reduced ? 0 : frame.t);
 return resized;
}
return {drawBackground,deactivate(){
 w=h=0;plates=[];stars=[];letters=[];sample=undefined;text='';
},draw(context,frame){
 const resized=drawBackground(context,frame);
 if(resized||text!==frame.text){text=frame.text;typeset()}
 starWords(frame.age,frame.t);
}};
})();


