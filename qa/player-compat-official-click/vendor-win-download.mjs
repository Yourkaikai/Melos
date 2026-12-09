import fs from "node:fs";
import path from "node:path";
const [profile,mode,dest,downloads]=process.argv.slice(2);
const brands={
 qq:{site:"y.qq.com",files:[".qq.com"],title:/Windows\s*PC/i,btn:/^(下载|Download)$/i},
 kugou:{site:"download.kugou.com",files:[".kugou.com",".kgimg.com","pcpackagebssdlbigapk.cosama.cn"],title:/酷狗电脑版|PC版|Windows/i,btn:/^(立即下载|下载酷狗音乐|下载客户端|下载)$/i},
 kuwo:{site:"www.kuwo.cn",files:[".kuwo.cn"],title:/酷我音乐PC客户端|酷我音乐电脑版/i,btn:/^(酷我音乐PC客户端|PC客户端|立即下载|PC版下载)$/i}
};
const spec=brands[mode];if(!spec||!path.isAbsolute(dest)||!path.isAbsolute(downloads))process.exit(2);
const emit=x=>console.log(JSON.stringify(x));
const wait=ms=>new Promise(ok=>setTimeout(ok,ms));
const active=path.join(profile,"DevToolsActivePort");
for(let i=0;i<55&&!fs.existsSync(active);i++)await wait(260);
if(!fs.existsSync(active))throw Error("No loopback browser debugger opened");
const [port,bPath]=fs.readFileSync(active,"utf8").trim().split(/\r?\n/);
if(!/^\d+$/.test(port)||!/^\/devtools\/browser\//.test(bPath))throw Error("Not an owned browser debugger");
function wire(socket){
 let seq=0;const calls=new Map(),events=[];
 socket.addEventListener("message",e=>{const o=JSON.parse(e.data);if(calls.has(o.id)){calls.get(o.id)(o.result??{});calls.delete(o.id);}
    else events.push(o);});
 function send(method,params){return new Promise(done=>{const id=++seq;calls.set(id,done);socket.send(JSON.stringify({id,method,params}));});}
 return{send,events};
}
async function open(url){
 const u=new URL(url);
 if(u.hostname!=="127.0.0.1"&&u.hostname!=="localhost")throw Error("Not an owned loopback WebSocket");
 const ws=new WebSocket(url);
 await new Promise((done,fail)=>{ws.onopen=done;ws.onerror=fail;});return ws;
}
const browserSocket=await open("ws://127.0.0.1:"+port+bPath);
const browser=wire(browserSocket);
let pageSocket=null;
async function test(){
try{
 await browser.send("Browser.setDownloadBehavior",{behavior:"allowAndName",downloadPath:downloads,eventsEnabled:true});
 let page;
 for(let i=0;i<45&&!page;i++){
    const targets=await(await fetch("http://127.0.0.1:"+port+"/json/list",{signal:AbortSignal.timeout(1500)})).json();
    page=targets.find(x=>x.type==="page"&&new URL(x.url).hostname===spec.site);
    if(!page)await wait(300);
 }
 if(!page)throw Error("Official tab did not load in Edge");
 pageSocket=await open(page.webSocketDebuggerUrl);
 const tab=wire(pageSocket);
 const run=async(fn,...args)=>{const x=await tab.send("Runtime.evaluate",{expression:"("+fn.toString()+")("+args.map(x=>JSON.stringify(x)).join(",")+")",returnByValue:true,userGesture:true});return x.result?.value;};
 async function perform(titles,buttons){
   const hit=await run((titleSpec,buttonSpec,site)=>{
      if(location.protocol!=="https:"||location.hostname!==site)return null;
      const title=new RegExp(titleSpec,"i"),btn=new RegExp(buttonSpec,"i");
      const trimmed=e=>(e.innerText||e.textContent||e.getAttribute("aria-label")||"").trim();
      const visible=e=>{const r=e.getBoundingClientRect(),s=getComputedStyle(e);return r.width>0&&r.height>0&&s.display!=="none"&&s.visibility!=="hidden";};
      let matches=[...document.querySelectorAll("h1,h2,h3,h4,strong,div,p,span,button,a")].filter(x=>{
        const t=trimmed(x);return t&&t.length<70&&title.test(t)&&visible(x);
      }).sort((a,b)=>trimmed(a).length-trimmed(b).length);
      for(const x of matches.slice(0,18)){
        for(let p=x,i=0;p&&i<6;p=p.parentElement,i++){
          const c=[p,...p.querySelectorAll("a,button,[role='button'],span,div")].find(z=>btn.test(trimmed(z))&&visible(z));
          if(c){
            const target=c.closest("button,a,[role='button']")||c;
            target.scrollIntoView({block:"center"});
            const r=target.getBoundingClientRect();return {label:trimmed(target).slice(0,35),x:r.x+r.width/2,y:r.y+r.height/2};
          }
        }
      }
      return null;
   },titles,buttons,spec.site);
   if(!hit)return null;
   await tab.send("Input.dispatchMouseEvent",{type:"mousePressed",x:hit.x,y:hit.y,button:"left",clickCount:1});
   await tab.send("Input.dispatchMouseEvent",{type:"mouseReleased",x:hit.x,y:hit.y,button:"left",clickCount:1});
   return hit;
 }
 let primary;
 for(let i=0;i<15&&!primary;i++){primary=await perform(spec.title.source,spec.btn.source);if(!primary)await wait(300);}
 if(!primary)throw Error("No verified Windows download control on official site");
 emit({site:spec.site,click:primary.label,windows:true});
 await wait(1550);
 if(mode==="qq"&&!browser.events.some(x=>x.method==="Browser.downloadWillBegin")){
   const x64=await perform("64[ -]?(?:位|bit)|Windows PC","^(?:x64|64[ -]?(?:位|bit)|Windows 64[ -]?(?:位|bit))$");
   if(x64)emit({architectureChoice:x64.label});
 }
 let expected=null;
 for(let i=0;i<120;i++){
   for(const e of browser.events.splice(0)){
     if(e.method==="Browser.downloadWillBegin"){
        const u=new URL(e.params.url);
        const clean=spec.files.some(h=>h.startsWith(".")?u.hostname.endsWith(h):u.hostname===h);
        if(u.protocol!=="https:"||!clean||new URL(u.toString()).port||!/\.(exe|msi)$/i.test(e.params.suggestedFilename)){
           await browser.send("Browser.cancelDownload",{guid:e.params.guid});
           throw Error("Official control returned an unapproved download host/type: "+u.hostname);
        }
        expected=e.params.guid;
        emit({stage:"official_download",host:u.hostname,path:u.pathname,filename:e.params.suggestedFilename});
     }
     if(e.method==="Browser.downloadProgress"&&expected===e.params.guid&&e.params.state==="completed"){
        const source=path.join(downloads,expected);
        const st=fs.lstatSync(source);
        if(!st.isFile()||st.size<250000)throw Error("Observed download did not produce an installer");
        fs.renameSync(source,dest);
        emit({stage:"download_finished",bytes:st.size});
        process.exitCode=0;return;
     }
     if(e.method==="Browser.downloadProgress"&&expected===e.params.guid&&e.params.state==="canceled"){
        throw Error("Public vendor download canceled before it finished");
     }
   }
   await wait(790);
 }
 throw Error("No completed verified vendor download from the clicked Windows button");
}
finally{pageSocket?.close();browserSocket.close();}

}
await test();
