// Observe the real, public signed-out Apple song route. Never write MusicKit/HTMLMediaElement state.
import {existsSync,readFileSync} from "node:fs";
import {join} from "node:path";
const [profile,mode,kind='chrome'] = process.argv.slice(2);
if(process.env.GITHUB_ACTIONS!=="true" || process.env.RUNNER_ENVIRONMENT!=="github-hosted") process.exit(2);
const expected=x=>x.hostname==="music.apple.com" &&
  /^\/us\/song\/(?:get-lucky\/)?617154366\/?$/.test(x.pathname);
const delay=ms=>new Promise(r=>setTimeout(r,ms));

async function chromeTarget(){
const path=join(profile,"DevToolsActivePort");
let port,page,lastUrl=null;
for(let i=0;i<70&&!page;i++){
  if(existsSync(path)){
    try {
      port=Number(readFileSync(path,"utf8").split(/\r?\n/)[0]);
      if(!(port>=1024&&port<=65535))throw Error("invalid localhost debugging port");
      const inventory=await(await fetch("http://127.0.0.1:"+port+"/json/list")).json();
      page=inventory.find(x=>{try{return x.type==="page"&&expected(new URL(x.url));}catch{return false;}});
      lastUrl=inventory.filter(i=>i.type==="page").slice(0,3).map(i=>{try{const u=new URL(i.url);return u.hostname+u.pathname;}catch{return null;}});
    }catch{}
  }
  if(!page)await delay(300);
}
if(!page)throw Error('Exact public Apple page not available in the clean signed-out Chrome profile: '+JSON.stringify(lastUrl));
const url=new URL(page.webSocketDebuggerUrl);
if(url.protocol!=="ws:"||url.hostname!=="127.0.0.1"||Number(url.port)!==port)throw Error("unexpected non-local browser debug endpoint");
const ws=new WebSocket(url);
const waiters=new Map();
let seq=0;
await new Promise((ok,no)=>{
 const t=setTimeout(()=>no(Error("Browser control timeout")),5000);
 ws.addEventListener("open",()=>{clearTimeout(t);ok();},{once:true});
 ws.addEventListener("error",()=>{clearTimeout(t);no(Error("Browser control failed"));},{once:true});
});
ws.addEventListener("message",e=>{
 const m=JSON.parse(String(e.data));if(!waiters.has(m.id))return;
 const [ok,no,t]=waiters.get(m.id);waiters.delete(m.id);clearTimeout(t);
 if(m.error)no(Error(m.error.message));else ok(m.result);
});
function call(method,params={}){
 return new Promise((ok,no)=>{
  const id=++seq;
  const t=setTimeout(()=>{waiters.delete(id);no(Error("Browser call timeout: "+method));},4500);
  waiters.set(id,[ok,no,t]);ws.send(JSON.stringify({id,method,params}));
 });
}
async function value(expression){
 const r=await call("Runtime.evaluate",{expression,returnByValue:true});
 if(r.exceptionDetails)throw Error("Could not read public page");
 return r.result.value;
}


  return {
    value,
    async click(btn){
      await call("Input.dispatchMouseEvent",{type:"mouseMoved",x:btn.x,y:btn.y});
      await call("Input.dispatchMouseEvent",{type:"mousePressed",button:"left",clickCount:1,x:btn.x,y:btn.y});
      await call("Input.dispatchMouseEvent",{type:"mouseReleased",button:"left",clickCount:1,x:btn.x,y:btn.y});
    },
    async frame(){return (await call("Page.getFrameTree"))?.frameTree?.frame?.url?.split("?")[0];},
    close(){ws.close();}
  };
}
async function firefoxTarget(){
  const {port,session}=JSON.parse(readFileSync(join(profile,"firefox-observer.json"),"utf8"));
  if(!(Number.isInteger(port)&&port>=1024&&port<=65535)||!/^[a-f0-9-]{36}$/i.test(session))
    throw Error("Unverified local Firefox driver session");
  const base="http://127.0.0.1:"+port+"/session/"+session;
  async function webdriver(path,params){
    const r=await fetch(base+path,params===undefined?{signal:AbortSignal.timeout(4500)}:{
      method:"POST",body:JSON.stringify(params),headers:{"Content-Type":"application/json"},signal:AbortSignal.timeout(4500)
    });
    const x=await r.json();if(!r.ok)throw Error("Firefox WebDriver: "+(x.value?.error||r.status));
    return x.value;
  }
  return {
    value(expression){return webdriver("/execute/sync",{script:"return ("+expression+");",args:[]});},
    async click(btn){
      await webdriver("/actions",{actions:[{id:"applePreviewMouse",type:"pointer",parameters:{pointerType:"mouse"},actions:[
        {type:"pointerMove",duration:140,origin:"viewport",x:Math.round(btn.x),y:Math.round(btn.y)},
        {type:"pointerDown",button:0},{type:"pointerUp",button:0}
      ]}]});
    },
    async frame(){const s=await webdriver("/url");return typeof s==="string"?s.split("?")[0]:null;},
    close(){}
  };
}
let target;
try { target=await(kind==="firefox"?firefoxTarget():chromeTarget()); }
catch(e){console.log(JSON.stringify({block:e.message}));process.exit(0);}
const value=expression=>target.value(expression);

const inspect=String.raw`(()=>{
 const page=new URL(location.href);
 if(page.hostname!=="music.apple.com"||!/^\/us\/song\/(?:get-lucky\/)?617154366\/?$/.test(page.pathname))
   return {block:"The actual document did not finish on the verified public Apple song; no region or account action was taken",
     actualDocument:{scheme:page.protocol,hostname:page.hostname,
       path:page.hostname==="music.apple.com"?page.pathname:undefined,ready:document.readyState,
       error:document.querySelector("#main-frame-error .error-code, .error-code")?.innerText?.slice(0,85)??null}};
 const roots=[document];
 for(let i=0;i<roots.length&&i<45;i++)
   for(const e of roots[i].querySelectorAll("*"))if(e.shadowRoot)roots.push(e.shadowRoot);
 const q=(sel)=>roots.flatMap(r=>Array.from(r.querySelectorAll(sel)));
 const label=e=>(e.getAttribute("aria-label")||e.getAttribute("title")||e.innerText||"").trim().replace(/\s+/g," ").slice(0,92);
 const visible=e=>{const b=e.getBoundingClientRect(),s=getComputedStyle(e);
    return b.width>0&&b.height>0&&b.bottom>0&&b.right>0&&b.top<innerHeight&&b.left<innerWidth&&s.display!=="none"&&s.visibility!=="hidden";};
 const ownsPoint=(e,x,y)=>{
   let node=(e.getRootNode()?.elementFromPoint?.(x,y)??document.elementFromPoint(x,y));
   for(let i=0;node&&i<12;i++){if(node===e)return true;node=node.parentElement||node.getRootNode()?.host;}
   return false;
 };
 const buttons=q("button,[role=button]").filter(visible).map(e=>{
    const b=e.getBoundingClientRect();
    return {label:label(e),text:(e.innerText||"").trim().replace(/\s+/g," ").slice(0,54),owner:e.getAttribute("data-testid"),
      tag:e.localName,className:String(e.className||"").slice(0,100),
      disabled:e.disabled===true||e.getAttribute("aria-disabled")==="true",
      actualHit:ownsPoint(e,b.x+b.width/2,b.y+b.height/2),x:b.x+b.width/2,y:b.y+b.height/2};});
 const gate=q("dialog[open],[role=dialog],[aria-modal=true]").filter(visible).map(e=>{
   const txt=(e.innerText||"").replace(/\s+/g," ").trim();
   return {name:label(e),kind:/license|terms|legal|agreement/i.test(txt)?"legal":
      /region|not available|storefront/i.test(txt)?"region":/sign in|apple account|subscribe|subscription|free trial/i.test(txt)?"account":
      /cookie|privacy/i.test(txt)?"privacy":"other"};});
 const scrub=q('input[type=range],[role=slider]').filter(visible).map(e=>({
   name:label(e),value:e.getAttribute("aria-valuenow"),spoken:e.getAttribute("aria-valuetext"),max:e.getAttribute("aria-valuemax")
 }));
 const media=q("audio,video").map(e=>({tag:e.localName,time:e.currentTime,paused:e.paused,ended:e.ended,
   ready:e.readyState,duration:Number.isFinite(e.duration)?e.duration:null,error:e.error?.code??null,
   hasStream:!!e.currentSrc,muted:e.muted,volume:e.volume}));
 const meta=navigator.mediaSession?.metadata;
 const visiblePlaybackNotice=q('[role=alert],[role=status],[data-testid*="error"],[data-testid*="toast"]')
   .filter(visible).map(e=>(e.innerText||"").trim().replace(/\s+/g," "))
   .filter(t=>/playback|can't play|not supported|audio|not available|DRM|error/i.test(t)).map(t=>t.slice(0,150)).slice(0,6);
 const vanillaAudio=document.createElement("audio");
 const stockDecoder={aac:vanillaAudio.canPlayType('audio/mp4; codecs="mp4a.40.2"'),
   mp3:vanillaAudio.canPlayType("audio/mpeg"),wave:vanillaAudio.canPlayType("audio/wav")};
 return {heading:q("h1").map(x=>x.innerText.trim()).filter(Boolean).slice(0,4),
   geo:page.pathname.split("/")[1], buttons:buttons.slice(0,50),
   signedOutControl:buttons.some(b=>/^sign in$/i.test(b.label)||/^sign in$/i.test(b.text)),
   gate,scrub,media,stockDecoder,visiblePlaybackNotice,
   session:meta?{title:meta.title,artist:meta.artist,album:meta.album,state:navigator.mediaSession.playbackState}:null};
})()`;
function mediaClock(s){
 if(!s) return null;
 const m=(s.media??[]).filter(m=>m.hasStream&&m.duration>0&&m.duration<=120&&m.ready>=2)
  .sort((a,b)=>Number(a.paused)-Number(b.paused)||b.time-a.time)[0];
 if(!m)return null;
 return {source:"Apple page HTMLMediaElement",time:m.time,paused:m.paused,duration:m.duration,
   error:m.error,muted:m.muted,volume:m.volume};
}
function stopGate(s){return (s?.gate??[])[0];}
function findVisibleButton(s,what){
 if(!s?.heading?.some(x=>x==="Get Lucky"))return null;
 const matches=s.buttons.filter(b=>{
   if(b.disabled||!b.actualHit||b.x<=0||b.y<=0)return false;
   const l=b.label, t=b.text;
   if(what==="pause")return /^pause(?: preview|: get lucky| get lucky)?$/i.test(l)||/^pause$/i.test(t);
   return /^preview(?: get lucky)?$/i.test(l)||/^preview$/i.test(t)||
     /^play(?: preview|: get lucky| get lucky)$/i.test(l);
 });
 return matches.sort((a,b)=>a.y-b.y)[0]??null;
}
function directPublicPlay(s,previous){
 if(!s?.heading?.some(x=>x==="Get Lucky")||stopGate(s))return null;
 const match=(s.buttons??[]).filter(b=>b.actualHit&&!b.disabled&&b.x>0&&b.y>0&&
     /^play(?: preview| get lucky|: get lucky)?$/i.test(b.label||b.text)&&
     (b.owner!==previous.owner||b.label!==previous.label));
 return match.length===1?match[0]:null;
}
function compress(s){return s?{heading:s.heading,geo:s.geo,signedOutControl:s.signedOutControl,gate:s.gate,scrub:s.scrub,media:s.media,session:s.session,clock:mediaClock(s),block:s.block,actualDocument:s.actualDocument,stockDecoder:s.stockDecoder,notice:s.visiblePlaybackNotice}:null;}

try {
 if(mode==="state"||mode==="inventory"){
   const s=await value(inspect);console.log(JSON.stringify(mode==="inventory"?{...(compress(s)??{}),visibleControls:s?.buttons}:compress(s)));
 }
 else {
   let first,btn;
   for(let i=0;i<51;i++){
     try { first=await value(inspect); }
     catch(e) { if(i<50){await delay(430);continue;} throw e; }
     // Chromium publishes the requested URL before the first renderer document exists.
     // A complete about:blank is a transitional context, not a site, login, or region block.
     if(first?.actualDocument?.scheme==="about:" ||
        (first?.actualDocument?.ready==="loading"&&!first?.actualDocument?.error)){await delay(430);continue;}
     if(!first||first.block||stopGate(first))break;
     btn=findVisibleButton(first,mode==="pause"?"pause":"play");
     if(btn)break;
     await delay(420);
   }
   if(!btn||stopGate(first)){console.log(JSON.stringify({block:stopGate(first)?
      "Public route gated; no account, region, privacy or legal confirmation was acted on":
      "No verified normal Preview / Play Preview or Pause button for the exact public song",
      at:compress(first),visibleControls:first?.buttons,frame:await target.frame().catch(()=>null)}));}
   else{
     await target.click(btn);

     const samples=[];
     let last=null,start=null,followup=null;
     for(let i=0;i<36;i++){
       await delay(345);
       last=await value(inspect); samples.push(compress(last));
       if(stopGate(last)||last?.block)break;
       const now=mediaClock(last);
       if(now&&start===null)start=now;
       if(now&&start&&mode!=="pause"&&!now.paused&&now.time-start.time>=0.7)break;
       if(now&&mode==="pause"&&now.paused)break;
       if(i>=11&&i<=23&&mode==="start"&&!start&&!followup&&/^preview$/i.test(btn.label)){
         // Some browsers enter Apple's real player shell without starting the teaser on the
         // initial Preview navigation. Allow one ordinary visible Play action on that exact song.
         const play=directPublicPlay(last,btn);
         if(play){await target.click(play);followup=play;}
       }
     }
     const end=mediaClock(last);
     console.log(JSON.stringify({clicked:btn,followup,prior:compress(first),samples,last:compress(last),
       visibleControls:(end&&start)?undefined:last?.buttons,
       advancing:mode!=="pause"&&!!start&&!!end&&!end.paused&&end.time-start.time>=0.7,
       delta:start&&end?end.time-start.time:null,
       block:stopGate(last)?"Public preview presented a user gate after a normal click; gate was not acted on":null}));
   }
 }
} finally {target.close();}
