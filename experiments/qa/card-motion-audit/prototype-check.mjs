import { spawn, spawnSync } from "node:child_process";
import { existsSync, mkdirSync, readFileSync, writeFileSync, readdirSync } from "node:fs";
import { join } from "node:path";
import { pathToFileURL } from "node:url";
import assert from "node:assert/strict";
const [images, out, browser]=process.argv.slice(2);
mkdirSync(out,{recursive:true});
const art=Object.fromEntries(readdirSync(images).filter(x=>/^0[1-9]-[a-z-]+[.]png$/.test(x)).map(x=>[x.slice(0,-4),"data:image/png;base64,"+readFileSync(join(images,x)).toString("base64")]));
assert(art["07-expanded-player"]&&art["08-expanded-compact"],"real standard+0.80 references required");
const file=join(out,"Melos-卡片动效-离线对照.html");
writeFileSync(file,readFileSync(new URL("./prototype.html",import.meta.url),"utf8").replace("@@CAPTURES@@",JSON.stringify(art)));
const profile=join(out,"../prototype-browser");
const server=spawn(browser,["--headless=new","--remote-debugging-port=0","--no-first-run","--no-default-browser-check","--disable-background-networking","--disable-extensions","--no-proxy-server","--user-data-dir="+profile,"about:blank"],{stdio:"ignore"});
const delay=ms=>new Promise(r=>setTimeout(r,ms));
const notes=[];
let cdp;
try {
  const portFile=join(profile,"DevToolsActivePort");
  for(let i=0;i<80&&!existsSync(portFile);i++) await delay(100);
  const port=parseInt(readFileSync(portFile,"utf8"),10);
  const [page]=await (await fetch("http://127.0.0.1:"+port+"/json/list")).json();
  const socket=new WebSocket(page.webSocketDebuggerUrl);
  await new Promise((resolve,reject)=>{socket.addEventListener("open",resolve,{once:true});socket.addEventListener("error",reject,{once:true});});
  const calls=new Map();let seq=0, frames=[],record=false;
  socket.addEventListener("message",ev=>{
    const m=JSON.parse(ev.data);
    if(m.method==="Page.screencastFrame"){
      if(record)frames.push({t:m.params.metadata.timestamp,blob:m.params.data});
      cdp("Page.screencastFrameAck",{sessionId:m.params.sessionId}).catch(()=>{});
    }
    if(m.id&&calls.has(m.id)){const [ok,no]=calls.get(m.id);calls.delete(m.id);if(m.error) no(new Error(JSON.stringify(m.error)));else ok(m.result);}
  });
  cdp=(method,params={})=>new Promise((ok,no)=>{const id=++seq;calls.set(id,[ok,no]);socket.send(JSON.stringify({id,method,params}))});
  const evalJs=async expression=>{
    const r=await cdp("Runtime.evaluate",{expression,returnByValue:true,awaitPromise:true});
    if(r.exceptionDetails)throw new Error(r.exceptionDetails.exception?.description||r.exceptionDetails.text);
    return r.result.value;
  };
  const sel=s=>"document.querySelector("+JSON.stringify(s)+")";
  await cdp("Page.enable");
  const view=(width,height)=>cdp("Emulation.setDeviceMetricsOverride",{width,height,deviceScaleFactor:1,mobile:false});
  await view(1280,920);
  await cdp("Emulation.setEmulatedMedia",{features:[{name:"prefers-reduced-motion",value:"no-preference"},{name:"forced-colors",value:"none"}]});
  await cdp("Page.navigate",{url:pathToFileURL(file).href});
  for(let i=0;i<75&&!(await evalJs('!!document.querySelector(".sample")'));i++)await delay(80);
  assert(await evalJs('!!document.querySelector(".sample")'),"prototype failed to initialize");
  const click=async s=>{
    const r=await evalJs("(()=>{const e="+sel(s)+"; if(!e)throw new Error('missing clickable element'); e.scrollIntoView({block:'nearest'});const a=e.getBoundingClientRect();return {x:a.x+a.width/2,y:a.y+a.height/2};})()");
    await cdp("Input.dispatchMouseEvent",{type:"mouseMoved",...r});
    await cdp("Input.dispatchMouseEvent",{type:"mousePressed",...r,button:"left",clickCount:1});
    await cdp("Input.dispatchMouseEvent",{type:"mouseReleased",...r,button:"left",clickCount:1});
  };
  const key=async(k,v)=>{
    const code=k===" "?"Space":k;
    const basics={key:k,code,windowsVirtualKeyCode:v,nativeVirtualKeyCode:v};
    const text=k==="Enter"?"\r":k===" "?" ":"";
    await cdp("Input.dispatchKeyEvent",{type:text?"keyDown":"rawKeyDown",...basics,...(text?{text,unmodifiedText:text}:{})});
    await cdp("Input.dispatchKeyEvent",{type:"keyUp",...basics});
    await delay(75);
  };
  const choose=val=>evalJs(sel("#result")+".value="+JSON.stringify(val));
  const pressed=k=>evalJs(sel("#a-"+k)+".getAttribute('aria-pressed')");
  const fill=k=>evalJs("Number(getComputedStyle("+sel("#a-"+k)+",'::before').opacity)");
  const stage=k=>evalJs(sel("#a-"+k)+".dataset.stage");
  const anim=k=>evalJs("getComputedStyle("+sel("#a-"+k)+",'::before').animationName");
  const screenshot=async name=>{const pic=await cdp("Page.captureScreenshot",{format:"png",captureBeyondViewport:false,fromSurface:true});writeFileSync(join(out,name+".png"),Buffer.from(pic.data,"base64"));};
  const transport=()=>evalJs(`Array.from(document.querySelectorAll(".trans [data-trans]")).filter(e=>!e.classList.contains("secondary")).map(e=>{const a=e.getBoundingClientRect(),b=document.querySelector(".sample").getBoundingClientRect();return [e.dataset.trans,a.x-b.x,a.y-b.y,a.width,a.height]})`);
  const utility=()=>evalJs(`Array.from(document.querySelectorAll(".tools button")).filter(e=>e.getBoundingClientRect().width>0).map(e=>e.dataset.which)`);
  const geometry=()=>evalJs(`(()=>{const s=document.querySelector('.sample').getBoundingClientRect(); const rects=Array.from(document.querySelectorAll('.tools button')).filter(e=>e.getBoundingClientRect().width>0).map(e=>{const b=e.getBoundingClientRect(); return [b.left,b.right,b.top,b.bottom,b.width,b.height]});
    const o=document.querySelector('.trans [data-trans=next]').getBoundingClientRect();return rects.length<=4&&rects.every(b=>b[0]>=s.left-1&&(b[0]>=o.right-1||b[2]>=o.bottom+1)&&b[1]<=s.right+1&&b[2]>=s.top-1&&b[3]<=s.bottom+1&&b[4]>=24&&b[5]>=24)&&document.documentElement.scrollWidth<=innerWidth&&[...document.querySelectorAll(".board")].every(e=>e.scrollWidth<=e.clientWidth+1);})()`);
  const checkStatus=str=>evalJs(sel("#status")+".textContent.includes("+JSON.stringify(str)+")");
  const inside=str=>evalJs(`document.querySelector("#card-feedback").textContent.includes(${JSON.stringify(str)})
    && document.querySelector("#card-live").textContent.includes(${JSON.stringify(str)})`);
  const textGeometry=()=>evalJs(`(()=>{
    const shape=e=>e.getBoundingClientRect();
    const no=(a,b)=>a.left>=b.right+2||b.left>=a.right+2||a.bottom+2<=b.top||b.bottom+2<=a.top;
    const visible=e=>e&&e.getBoundingClientRect().width>0&&getComputedStyle(e).visibility!=='hidden';
    const sample=document.querySelector(".sample"), lyric=sample.querySelector(".lyric"), clock=sample.querySelector(".clock");
    const status=sample.querySelector(".card-feedback"), controls=Array.from(sample.querySelectorAll(".under button")).filter(visible);
    if(!visible(clock)||!clock.textContent.includes("/")) return {pass:false,why:"missing clock"};
    const pieces=[lyric,clock,status].filter(visible);
    const pass=pieces.every((a,i)=>controls.every(b=>no(shape(a),shape(b)))&&pieces.slice(i+1).every(b=>no(shape(a),shape(b))));
    return {pass,boxes:[...pieces,...controls].map(e=>{const r=shape(e);return [e.className,e.id,r.x,r.y,r.width,r.height];})};
  })()`);
  const clearText=async()=> (await textGeometry()).pass;
  const seqDesktop=["lyrics","audio","settings"];
  assert.deepEqual(await utility(),seqDesktop);
  assert(await geometry(),"standard rail geometry");
  const baseline=await transport();
  await screenshot("01-标准-原图与可点样品");
  try{await cdp("Page.startScreencast",{format:"jpeg",quality:89,maxWidth:1280,maxHeight:920,everyNthFrame:1});record=true;}catch{}
  await choose("wait");await click("#a-lyrics");
  assert.equal(await stage("lyrics"),"pending");assert.equal(await pressed("lyrics"),"true");assert(await inside("等待确认"));
  await delay(580);
  assert.equal(await pressed("lyrics"),"true");assert(await checkStatus("等待回读"));
  await screenshot("02-请求关闭-仍保留确认态");
  await click("#resolve");
  assert.equal(await pressed("lyrics"),"false");assert.equal(await fill("lyrics"),0);
  await delay(500);await screenshot("03-确认关闭-局部不常亮");
  await click("#a-lyrics");
  assert.equal(await stage("lyrics"),"pending","second click requests an actual stage");
  assert.equal(await evalJs("matchMedia(\x27(prefers-reduced-motion: reduce)\x27).matches"),false);
  assert.equal(await anim("lyrics"),"ink-on");
  await delay(220);
  assert.equal(await pressed("lyrics"),"false");assert((await fill("lyrics"))<.40);
  await screenshot("04-等待打开-只有弱填与描边");await delay(450);
  await click("#resolve");
  assert.equal(await pressed("lyrics"),"true");assert((await fill("lyrics"))>.60);
  await delay(380);await screenshot("05-回读确认打开-只亮本按钮");
  assert.deepEqual(await transport(),baseline);
  await choose("fail");await click("#a-lyrics");await delay(730);
  assert.equal(await pressed("lyrics"),"true");assert((await fill("lyrics"))>.60);assert(await checkStatus("未收到相符状态"));assert(await inside("未生效"));
  await screenshot("06-失败保留状态与文本");
  await choose("wait");await click("#a-lyrics");await click("#resolve");assert.equal(await pressed("lyrics"),"false");
  await choose("fail");await click("#a-lyrics");await delay(730);
  assert.equal(await pressed("lyrics"),"false");assert.equal(await fill("lyrics"),0);assert(await inside("未生效"));
  await screenshot("06-未开启时失败-保持无常亮");
  await delay(550);
  await evalJs("document.querySelector('[data-trans=heart]').focus()");
  await key("Tab",9);
  assert.equal(await evalJs("document.activeElement.id"),"a-lyrics");
  await key("Tab",9);assert.equal(await evalJs("document.activeElement.id"),"a-audio");
  await key("Tab",9);assert.equal(await evalJs("document.activeElement.id"),"a-settings");
  await key("Enter",13);assert.equal(await evalJs(sel("#a-settings")+".getAttribute('aria-expanded')"),"true");
  await key("Escape",27);assert.equal(await evalJs("document.activeElement.id"),"a-settings");
  assert.equal(await evalJs(sel("#a-settings")+".getAttribute('aria-expanded')"),"false");
  await delay(500);
  assert.equal(await fill("settings"),0);
  assert.deepEqual(await transport(),baseline);
  if(record){await cdp("Page.stopScreencast");record=false;}
  notes.push("PASS desktop normal: three right-side hit targets, original raw paired, pending/no stale confirmation, ON/OFF, failure rollback and textual status, no latched one-shot, complete Tab/Enter/Escape and focus return, transport rectangles invariant.");
  await click("[data-mode-select=compact]");
  assert.deepEqual(await utility(),seqDesktop);assert(await geometry(),"0.80 rail geometry");
  await screenshot("07-紧凑0.80-原图与可点样品");
  await cdp("Emulation.setEmulatedMedia",{features:[{name:"prefers-reduced-motion",value:"reduce"}]});
  await choose("wait");await click("#a-lyrics");assert.equal(await anim("lyrics"),"none");
  await click("#resolve");assert.equal(await pressed("lyrics"),"false");
  await click("#a-lyrics");assert.equal(await anim("lyrics"),"none");await click("#resolve");
  assert.equal(await pressed("lyrics"),"true");
  await cdp("Emulation.setEmulatedMedia",{features:[{name:"prefers-reduced-motion",value:"no-preference"}]});
  await click("#reduce");await click("#a-lyrics");assert.equal(await anim("lyrics"),"none");await click("#resolve");
  notes.push("PASS 0.80: same three controls, rectangles in bounds, reduced motion via emulated platform and UI override preserves confirmed state semantics.");
  await view(320,850);
  for(const mode of ["compact","wide","portrait","square","float","capsule","focus","expanded"]){
    await click("[data-mode-select="+mode+"]");
    assert(await geometry(),"viewport 320 rule failed "+mode+" "+JSON.stringify(await utility()));
    if(["expanded","compact","wide"].includes(mode)){
      assert(await clearText(),"mobile lyric/time rectangles must not overlap controls "+mode);
      await choose("wait");await click("#a-lyrics");
      assert(await inside("等待确认"));
      const inProgress=await textGeometry();
      assert(inProgress.pass,"mobile lyric/time/status rectangles must not overlap controls "+mode+" "+JSON.stringify(inProgress));
      await click("#resolve");
      // Restore the confirmed-on baseline so comparisons all show the exact same lyric content.
      if(await pressed("lyrics")==="false"){await click("#a-lyrics");await click("#resolve");}
      assert(await clearText(),"mobile confirmed lyric/time rectangles must stay separated "+mode);
    }
  }
  assert.deepEqual(await utility(),["lyrics","compactMore"]);
  await click("#a-compactMore");
  assert(await evalJs("document.querySelector('#rail-dialog').innerText.includes('设置')"));
  await key("Escape",27);
  assert.equal(await evalJs("document.activeElement.id"),"a-compactMore");
  await choose("wait");await click("#a-lyrics");assert(await clearText());
  await screenshot("08-手机320-主句时间和卡片内反馈");
  await click("#resolve");
  await view(1280,920);
  await click("[data-mode-select=focus]");assert.equal((await utility()).length,4);
  await cdp("Emulation.setEmulatedMedia",{features:[{name:"forced-colors",value:"active"}]});
  const preserved=await evalJs("matchMedia('(forced-colors: active)').matches");
  assert(preserved);
  await choose("wait");await evalJs(sel("#a-translate")+".focus()");await key(" ",32);
  assert.equal(await stage("translate"),"pending");assert.equal(await pressed("translate"),"false");
  await click("#resolve");assert.equal(await pressed("translate"),"true");
  await cdp("Emulation.setEmulatedMedia",{features:[{name:"forced-colors",value:"none"}]});
  await screenshot("09-专注-原图与可点样品");
  notes.push("PASS 320px H overflow: eight modes, >24px rail controls, at most four; no internal horizontal scrolling, all lyric/clock/inline cue/transport rectangles separate; folded settings stays reachable; physical Space pressed translate and checked platform forced-colors media.");
  if(frames.length>=5){
    const videoDir=join(out,"screencast");mkdirSync(videoDir,{recursive:true});
    let concat="";
    for(let i=0;i<Math.min(frames.length,300);i++){
      const f=frames[i],n="f"+String(i).padStart(4,"0")+".jpg";
      writeFileSync(join(videoDir,n),Buffer.from(f.blob,"base64"));
      concat+="file '"+n+"'\n";
      const next=frames[i+1];
      const diff=next?.t-f.t,dt=Number.isFinite(diff)?Math.max(.024,Math.min(1.5,diff)):.65;
      concat+="duration "+dt.toFixed(3)+"\n";
    }
    const last="f"+String(Math.min(frames.length,300)-1).padStart(4,"0")+".jpg";
    concat+="file '"+last+"'\n";
    const list=join(videoDir,"frames.txt");writeFileSync(list,concat);
    const ff=spawnSync("ffmpeg",["-hide_banner","-loglevel","error","-y","-f","concat","-safe","0","-i",list,"-vf","fps=30,scale=960:-2,format=yuv420p","-c:v","libx264","-preset","fast","-crf","25","-movflags","+faststart",join(out,"Melos-卡片局部动效对照.mp4")],{encoding:"utf8"});
    notes.push(ff.status===0?"PASS Chromium recorded the actual clickable prototype motion ("+frames.length+" screencast frames), not the WPF build.":"Motion preview encoder unavailable; HTML and stills remain usable.");
  }

  // Keep the interactive test unchanged. This separate visual witness slows down actual
  // captured CSS animation frames, not a still-photo fade or a WPF rendering claim.
  try{
    const film=join(out,"motion-frames");mkdirSync(film,{recursive:true});
    const cuts=[];
    await cdp("Emulation.setEmulatedMedia",{features:[{name:"prefers-reduced-motion",value:"no-preference"},{name:"forced-colors",value:"none"}]});
    await click("[data-mode-select=expanded]");
    await choose("wait");
    if(await pressed("lyrics")==="true"){await click("#a-lyrics");await click("#resolve");}
    await evalJs("document.body.dataset.reduce='false';document.querySelector('#reduce').setAttribute('aria-pressed','false');window.scrollTo(0,0)");
    const clip=await evalJs(`(()=>{const a=document.querySelector('.views').getBoundingClientRect(),b=document.querySelector('.lab').getBoundingClientRect();
      return {x:Math.round(a.x),y:Math.round(a.y),width:Math.floor(a.width),height:Math.ceil(b.bottom-a.y),scale:1}})()`);
    const frame=async dt=>{
      await evalJs("window.scrollTo(0,0)");
      await delay(46);
      const forced=await cdp("Page.captureScreenshot",{format:"jpeg",quality:90,fromSurface:true,captureBeyondViewport:false,clip});
      const n="step"+String(cuts.length).padStart(3,"0")+".jpg";writeFileSync(join(film,n),Buffer.from(forced.data,"base64"));
      cuts.push([n,dt]);
    };
    await frame(.85);
    const frozen=await evalJs(`(()=>{const b=document.querySelector('#a-lyrics');b.click();getComputedStyle(b,'::before').animationName;
      const a=document.getAnimations().find(a=>a.animationName==='ink-on');
      if(!a)return false;window.__qaLocalInk=a;a.pause();a.currentTime=0;return true;})()`);
    assert(frozen,"active CSS pseudo-element must be recorded, never synthesized");
    for(const ms of [0,17,34,51,68,85,102,119,136]){
      await evalJs("window.__qaLocalInk.currentTime="+ms);
      await frame(.051);
    }
    await frame(.55);
    await click("#resolve");assert.equal(await pressed("lyrics"),"true");await frame(1.12);
    await choose("fail");await click("#a-lyrics");await delay(735);assert(await checkStatus("未收到相符状态"));await frame(1.12);
    await choose("wait");await click("#reduce");assert(await evalJs("document.body.dataset.reduce===\x27true\x27"));await click("#a-lyrics");assert.equal(await anim("lyrics"),"none");await click("#resolve");await frame(.92);
    let manifest=cuts.map(([n,dt])=>"file '"+n+"'\nduration "+dt+"\n").join("")+"file '"+cuts.at(-1)[0]+"'\n";
    const list=join(film,"frames.txt");writeFileSync(list,manifest);
    const args=["-hide_banner","-loglevel","error","-y","-f","concat","-safe","0","-i",list,"-vf","fps=30,scale=960:-2,format=yuv420p","-c:v","libx264","-preset","fast","-crf","24","-movflags","+faststart",join(out,"Melos-卡片局部动效-慢放对照.mp4")];
    const movie=spawnSync("ffmpeg",args,{encoding:"utf8"});
    notes.push(movie.status===0?"PASS 14 locally timed Chrome image frames captured from the original CSS animation and encoded at 3× slow speed for the fill phase.":"PASS actual CSS animation viewport frames captured; encoding can be completed separately from the included frame manifest.");
  } catch(error) {notes.push("Motion witness unavailable: "+error.message);}
  notes.push("Evidence scope: HTML prototype only; installed Windows Melos production code, Explorer embedding, Windows Narrator and performance not tested by this workflow.");
  writeFileSync(join(out,"prototype-check.txt"),notes.join("\n"));
  console.log(notes.join("\n"));
  socket.close();
}finally{ server.kill(); }
