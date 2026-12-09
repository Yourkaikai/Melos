import { spawn, spawnSync } from "node:child_process";
import { existsSync, mkdirSync, readFileSync, writeFileSync, readdirSync } from "node:fs";
import { join } from "node:path";
import { pathToFileURL } from "node:url";
import assert from "node:assert/strict";
const [images, out, browser, approved]=process.argv.slice(2);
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
  const openFile=async path=>{
    const url=pathToFileURL(path).href;
    await cdp("Page.navigate",{url});
    const ready='location.href==='+JSON.stringify(url)+'&&!!document.querySelector(".sample")';
    for(let i=0;i<75&&!(await evalJs(ready));i++)await delay(80);
    assert(await evalJs(ready),"prototype failed to initialize "+url);
  };
  const matrix=async path=>{
    await openFile(path);
    const entries=[];
    for(const width of [1280,320]){
      await view(width,width===1280?920:850);
      for(const mode of ["expanded","compact","wide","portrait","square","float","capsule","focus"]){
        const entry=await evalJs(`(()=>{document.querySelector('[data-mode-select=${mode}]').click();
          const root=document.querySelector(".sample"), r=root.getBoundingClientRect(), round=x=>+x.toFixed(2);
          const layout=e=>{const a=e.getBoundingClientRect();return a.width===0&&a.height===0?[0,0,0,0]:[round(a.x-r.x),round(a.y-r.y),round(a.width),round(a.height)];};
          return [root.dataset.mode,round(r.width),round(r.height),...Array.from(root.querySelectorAll(".trans button, .tools button, .clock, .time")).map(e=>[e.dataset.trans||e.dataset.which||e.className,...layout(e)])];
        })()`);
        entries.push([width,entry]);
      }
    }
    return entries;
  };
  assert(approved&&existsSync(approved),"exact approved 8055126 comparison is missing");
  const was=await matrix(approved), now=await matrix(file);
  assert.deepEqual(now,was,"all eight cards, clock, progress, play controls and utility rectangles must remain identical to 8055126");
  notes.push("PASS all rectangles identical to approved 8055126; eight variants at 1280/320 widths, including each rail button, clock and progress.");
  await view(1280,920);
  await openFile(file);
  await evalJs("document.querySelector(\x27[data-mode-select=expanded]\x27).click()");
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
  const fill=k=>evalJs("(()=>{const e="+sel("#a-"+k+" .glyph-fill")+";return e?Number(getComputedStyle(e).opacity):0;})()");
  const stage=k=>evalJs(sel("#a-"+k)+".dataset.stage");
  const anim=k=>evalJs("(()=>{const e="+sel("#a-"+k+" .glyph-fill")+";return e?getComputedStyle(e).animationName:'none';})()");
  const plain=k=>evalJs(`(()=>{const e=document.querySelector('#a-${k}'),s=getComputedStyle(e),p=getComputedStyle(e,'::before');
    return s.backgroundColor==='rgba(0, 0, 0, 0)'&&s.boxShadow==='none'&&s.filter==='none'&&p.content==='none'&&!e.matches(':focus-visible')&&s.outlineStyle==='none';})()`);
  const litColor=k=>evalJs(`getComputedStyle(document.querySelector('#a-${k} > svg')).color`);
  const neverActive=k=>evalJs(`document.querySelectorAll('#a-${k} .glyph-fill').length===0&&document.querySelector('#a-${k}').getAttribute('aria-pressed')===null`);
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
  await choose("wait");await click("#a-lyrics");
  assert.equal(await stage("lyrics"),"pending");assert.equal(await pressed("lyrics"),"true");assert(await inside("等待确认"));assert(await plain("lyrics"));
  await delay(580);
  assert.equal(await pressed("lyrics"),"true");assert(await checkStatus("等待回读"));
  await screenshot("02-请求关闭-仍保留确认态");
  await click("#resolve");
  assert.equal(await pressed("lyrics"),"false");assert.equal(await fill("lyrics"),0);
  await delay(500);await screenshot("03-确认关闭-局部不常亮");
  await click("#a-lyrics");
  assert.equal(await stage("lyrics"),"pending","second click requests an actual stage");
  assert.equal(await evalJs("matchMedia(\x27(prefers-reduced-motion: reduce)\x27).matches"),false);
  assert.equal(await anim("lyrics"),"none");
  await delay(220);
  assert.equal(await pressed("lyrics"),"false");assert.equal(await fill("lyrics"),0);assert(await plain("lyrics"));
  await screenshot("04-等待确认-图标仍空心");await delay(450);
  await click("#resolve");
  assert.equal(await pressed("lyrics"),"true");assert.equal(await anim("lyrics"),"glyph-solid-on");
  assert(await plain("lyrics"));
  await delay(380);assert.equal(await fill("lyrics"),1);
  assert.equal(await litColor("lyrics"),"rgb(255, 255, 255)");
  assert(await evalJs("document.querySelector('#a-lyrics').getAnimations({subtree:true}).every(a=>a.playState!=='running')"));
  await screenshot("05-确认开启-只有图标填实");
  assert.deepEqual(await transport(),baseline);
  await choose("fail");await click("#a-lyrics");await delay(730);
  assert.equal(await pressed("lyrics"),"true");assert((await fill("lyrics"))>.60);assert(await checkStatus("未收到相符状态"));assert(await inside("未生效"));
  assert(await plain("lyrics"));
  await screenshot("06-失败保留状态与文本");
  await choose("wait");await click("#a-lyrics");await click("#resolve");assert.equal(await pressed("lyrics"),"false");
  await choose("fail");await click("#a-lyrics");await delay(730);
  assert.equal(await pressed("lyrics"),"false");assert.equal(await fill("lyrics"),0);assert(await inside("未生效"));
  assert(await plain("lyrics"));
  await screenshot("06-未开启时失败-图标不常亮");
  await delay(550);
  await evalJs("document.querySelector('[data-trans=heart]').focus()");
  await key("Tab",9);
  assert.equal(await evalJs("document.activeElement.id"),"a-lyrics");
  await key("Tab",9);assert.equal(await evalJs("document.activeElement.id"),"a-audio");
  await key("Tab",9);assert.equal(await evalJs("document.activeElement.id"),"a-settings");
  assert(await evalJs("document.querySelector('#a-settings').matches(':focus-visible')&&getComputedStyle(document.querySelector('#a-settings')).outlineStyle==='solid' "));
  await key("Enter",13);assert.equal(await evalJs(sel("#a-settings")+".getAttribute('aria-expanded')"),"true");
  await key("Escape",27);assert.equal(await evalJs("document.activeElement.id"),"a-settings");
  assert.equal(await evalJs(sel("#a-settings")+".getAttribute('aria-expanded')"),"false");
  await delay(500);
  assert.equal(await fill("settings"),0);assert(await neverActive("settings"));
  await click("#a-audio");
  assert(await evalJs("document.querySelector('#a-audio').getAttribute('aria-expanded')==='true'"));
  await delay(350);assert(await neverActive("audio"));
  await key("Escape",27);assert.equal(await evalJs("document.activeElement.id"),"a-audio");
  assert.deepEqual(await transport(),baseline);
  if(record){await cdp("Page.stopScreencast");record=false;}
  notes.push("PASS desktop: only the SVG changes hollow to solid after confirmed readback; mouse has no outline or background/shadow; failed off stays hollow; volume/settings transient only; keyboard focus and return are independent.");
  await click("[data-mode-select=compact]");
  assert.deepEqual(await utility(),seqDesktop);assert(await geometry(),"0.80 rail geometry");
  await screenshot("07-紧凑0.80-原图与可点样品");
  await cdp("Emulation.setEmulatedMedia",{features:[{name:"prefers-reduced-motion",value:"reduce"}]});
  await choose("wait");await click("#a-lyrics");assert.equal(await anim("lyrics"),"none");
  await click("#resolve");assert.equal(await pressed("lyrics"),"false");
  await click("#a-lyrics");assert.equal(await anim("lyrics"),"none");await click("#resolve");
  assert.equal(await pressed("lyrics"),"true");assert.equal(await anim("lyrics"),"none");assert.equal(await fill("lyrics"),1);
  await cdp("Emulation.setEmulatedMedia",{features:[{name:"prefers-reduced-motion",value:"no-preference"}]});
  await click("#reduce");await click("#a-lyrics");await click("#resolve");
  await click("#a-lyrics");await click("#resolve");assert.equal(await pressed("lyrics"),"true");
  assert.equal(await anim("lyrics"),"none");assert.equal(await fill("lyrics"),1);
  notes.push("PASS 0.80: identical three controls, no movement; the system and UI reduced-motion switches both yield a solid glyph immediately after confirmed readback.");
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

  // Record actual app DOM pixels, with the SVG fill frozen at captured time checkpoints.
  // This is a silent, labelled slow view; the normal interactive variant remains 120ms.
  try{
    const film=join(out,"motion-frames");mkdirSync(film,{recursive:true});
    const cuts=[];
    await cdp("Emulation.setEmulatedMedia",{features:[{name:"prefers-reduced-motion",value:"no-preference"},{name:"forced-colors",value:"none"}]});
    await cdp("Emulation.setDeviceMetricsOverride",{width:1280,height:920,deviceScaleFactor:2,mobile:false});
    await click("[data-mode-select=expanded]");
    await choose("wait");
    if(await pressed("lyrics")==="true"){await click("#a-lyrics");await click("#resolve");}
    await evalJs("document.body.dataset.reduce='false';document.querySelector('#reduce').setAttribute('aria-pressed','false');window.scrollTo(0,0)");
    const clip=await evalJs(`(()=>{const t=document.querySelector('.tools').getBoundingClientRect();return {
      x:Math.round(t.left-12),y:Math.round(t.top-38),width:Math.ceil(t.width+24),height:Math.ceil(t.height+50),scale:1};})()`);
    const frame=async(dt,caption)=>{
      await evalJs("window.scrollTo(0,0)");
      await delay(46);
      const shot=await cdp("Page.captureScreenshot",{format:"png",fromSurface:true,captureBeyondViewport:false,clip});
      const n="glyph"+String(cuts.length).padStart(3,"0")+".png";writeFileSync(join(film,n),Buffer.from(shot.data,"base64"));
      cuts.push([n,dt,caption]);
    };
    await frame(.88,"空心 · 未开启");
    await click("#a-lyrics");assert.equal(await fill("lyrics"),0);
    await frame(.74,"等到确认前，仍为空心");
    const frozen=await evalJs(`(()=>{document.querySelector('#resolve').click();const g=document.querySelector('#a-lyrics .glyph-fill');
      getComputedStyle(g).animationName;const a=document.getAnimations().find(a=>a.animationName==='glyph-solid-on');
      if(!a)return false;window.__qaGlyph=a;a.pause();a.currentTime=0;return true;})()`);
    assert(frozen,"the real SVG animation must be captured, never synthesized");
    for(const ms of [0,15,30,45,60,75,90,105,120]){await evalJs("window.__qaGlyph.currentTime="+ms);await frame(.045,"收到确认 · 图标实心化（3 倍慢放）");}
    assert.equal(await fill("lyrics"),1);assert(await plain("lyrics"));await frame(1.1,"实心 · 确认开启后保持");
    await click("#a-lyrics");await click("#resolve");assert.equal(await pressed("lyrics"),"false");
    await choose("fail");await click("#a-lyrics");await delay(735);assert(await inside("未生效"));assert.equal(await fill("lyrics"),0);await frame(1,"失败 · 仍是空心");
    await choose("wait");await click("#reduce");await click("#a-lyrics");await click("#resolve");
    assert.equal(await anim("lyrics"),"none");assert.equal(await fill("lyrics"),1);await frame(.92,"减弱动效 · 直接变实心");
    writeFileSync(join(film,"frames.json"),JSON.stringify(cuts));
    notes.push("PASS "+cuts.length+" real Chromium rail-only screenshots captured from live glyph SVG/CSS, with slowed acknowledgement keyframes, no simulated tiling.");
  } catch(error) {notes.push("Glyph film unavailable: "+error.message);}
  notes.push("Evidence scope: HTML prototype only; installed Windows Melos production code, Explorer embedding, Windows Narrator and performance not tested by this workflow.");
  writeFileSync(join(out,"prototype-check.txt"),notes.join("\n"));
  console.log(notes.join("\n"));
  socket.close();
}finally{ server.kill(); }
