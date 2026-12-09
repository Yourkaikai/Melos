import {existsSync,readFileSync} from "node:fs";
import {join} from "node:path";
const [profile]=process.argv.slice(2);
const sleep=t=>new Promise(r=>setTimeout(r,t));
let port,page,version;
const state={fixturePlayback:false,fixtureReason:"Only the signed-out official service was opened. No account upload, prerecorded fixture or synthetic playback substitute.",installed:false,launched:false};
try{
 for(let i=0;i<34&&!page;i++){
   try{
    const stamp=join(profile,"DevToolsActivePort");
    if(existsSync(stamp)){
      port=Number(readFileSync(stamp,"utf8").split(/\r?\n/)[0]);
      if(!Number.isInteger(port)||port<1024||port>65535)throw Error("invalid loopback port");
      const base="http://127.0.0.1:"+port;
      const list=await (await fetch(base+"/json/list",{signal:AbortSignal.timeout(1500)})).json();
      version=await (await fetch(base+"/json/version",{signal:AbortSignal.timeout(1500)})).json();
      page=list.find(p=>p.type==="page"&&new URL(p.url).origin==="https://music.youtube.com");
    }
   }catch{}
   if(!page)await sleep(450);
 }
 if(!page)throw Error("Official HTTPS page not visible in owned Chrome profile (no bypass attempted)");
 function start(raw){
  const u=new URL(raw);
  if(u.protocol!=="ws:"||u.hostname!=="127.0.0.1"||u.port!==String(port))throw Error("Nonlocal control endpoint");
  const s=new WebSocket(u),wait=new Map();let id=0;
  const open=new Promise((res,rej)=>{const timeout=setTimeout(()=>rej(Error("Local control timeout")),3000);s.addEventListener("open",()=>{clearTimeout(timeout);res()},{once:true});s.addEventListener("error",()=>{clearTimeout(timeout);rej(Error("Local control failed"))},{once:true});});
  s.addEventListener("message",e=>{const a=JSON.parse(String(e.data)),p=wait.get(a.id);if(!p)return;const [resolve,reject,t]=p;wait.delete(a.id);clearTimeout(t);if(a.error)reject(Error(a.error.message));else resolve(a.result);});
  return {close:()=>s.close(),call:async(method,params={})=>{await open;return new Promise((resolve,reject)=>{const n=++id,t=setTimeout(()=>{wait.delete(n);reject(Error(method+" timeout"))},6500);wait.set(n,[resolve,reject,t]);s.send(JSON.stringify({id:n,method,params}));})}};
 }
 const tab=start(page.webSocketDebuggerUrl),browser=start(version.webSocketDebuggerUrl);
 try{
  state.browser=version.Browser;
  const inspection=await tab.call("Runtime.evaluate",{expression:'({origin:location.origin,title:document.title,signIn:!!Array.from(document.querySelectorAll("a,button")).find(x=>/^sign in$/i.test(x.textContent.trim())),manifest:document.querySelector(\'link[rel=manifest]\')?.href || null})',returnByValue:true});
  state.page=inspection.result.value;
  if(state.page?.origin!=="https://music.youtube.com")throw Error("Origin changed; stopped without interaction");
  const manifest=await tab.call("Page.getAppManifest");
  state.manifestUrl=manifest.url;state.manifestErrors=manifest.errors;
  if(!manifest.data)throw Error("Chrome did not return an installable production manifest");
  const m=JSON.parse(manifest.data), manifestBase=new URL(manifest.url||"https://music.youtube.com/");
  const id=new URL(m.id||m.start_url,manifestBase).href;
  if(new URL(id).origin!=="https://music.youtube.com")throw Error("Unexpected manifest app identity");
  state.manifestId=id;
  try{await tab.call("PWA.install",{manifestId:id});state.installVia="page target";}catch(e){
    state.pageInstallError=e.message; await browser.call("PWA.install",{manifestId:id,installUrlOrBundleUrl:"https://music.youtube.com/"});state.installVia="browser target";
  }
  state.installed=true;
  let launch;try{launch=await tab.call("PWA.launch",{manifestId:id});}catch{launch=await browser.call("PWA.launch",{manifestId:id});}
  state.targetId=launch.targetId||null;state.launched=Boolean(launch.targetId);
 }finally{tab.close();browser.close();}
}catch(e){state.error=String(e.message||e);}
console.log(JSON.stringify(state));
