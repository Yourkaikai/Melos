// Drive only our file:// page in a dedicated new Chrome profile. Native trusted input,
// no use of personal sessions, no headless/muted playback or autoplay-policy override.
import {existsSync, readFileSync} from "node:fs";
import {join} from "node:path";
const [profile, expected, mode] = process.argv.slice(2);
const delay = ms => new Promise(r => setTimeout(r, ms));
const path = join(profile, "DevToolsActivePort");
let port, page;
for (let i=0;i<40 && !page;++i) {
  if (existsSync(path)) {
    try {
      port = Number(readFileSync(path, "utf8").split(/\r?\n/)[0]);
      if (!(port>=1024 && port<=65535)) throw new Error("invalid local debugging port");
      const inventory = await (await fetch("http://127.0.0.1:"+port+"/json/list")).json();
      page=inventory.find(x=>x.type==="page" && x.url.startsWith("file:///") && x.url===expected);
    } catch {}
  }
  if (!page) await delay(400);
}
if (!page) throw Error("clean Chrome profile did not expose the exact owned fixture");
const url=new URL(page.webSocketDebuggerUrl);
if (url.hostname!=="127.0.0.1" || Number(url.port)!==port || url.protocol!=="ws:")
  throw Error("unexpected non-local browser control endpoint");
const ws = new WebSocket(url);
const awaiting=new Map(); let seq=0;
await new Promise((resolve,reject)=>{
  const t=setTimeout(()=>reject(Error("Chrome socket did not connect")),5000);
  ws.addEventListener("open",()=>{clearTimeout(t);resolve()}, {once:true});
  ws.addEventListener("error",()=>{clearTimeout(t);reject(Error("Chrome socket error"))}, {once:true});
});
ws.addEventListener("message",e=>{
  const msg=JSON.parse(String(e.data));
  if(!awaiting.has(msg.id)) return;
  const [resolve,reject,t]=awaiting.get(msg.id); awaiting.delete(msg.id); clearTimeout(t);
  if(msg.error) reject(Error(JSON.stringify(msg.error))); else resolve(msg.result);
});
function call(method,params={}) {
  return new Promise((resolve,reject)=>{
    const id=++seq;
    const t=setTimeout(()=>{awaiting.delete(id);reject(Error("local "+method+" timed out"))},5000);
    awaiting.set(id,[resolve,reject,t]); ws.send(JSON.stringify({id,method,params}));
  });
}
async function evaluate(expression) {
  const x=await call("Runtime.evaluate",{expression,returnByValue:true});
  if(x.exceptionDetails) throw Error("fixture expression failed");
  return x.result.value;
}
try {
  if (!["state","start","pause"].includes(mode)) throw Error("invalid fixture action");
  if (mode!=="state") {
    const button=mode==="start"?"#start":"#pause";
    const coordinate=await evaluate("(()=>{const r=document.querySelector("+JSON.stringify(button)+
      ").getBoundingClientRect();return{x:r.x+r.width/2,y:r.y+r.height/2};})()");
    await call("Input.dispatchMouseEvent",{type:"mousePressed",button:"left",clickCount:1,...coordinate});
    await call("Input.dispatchMouseEvent",{type:"mouseReleased",button:"left",clickCount:1,...coordinate});
    await delay(300);
  }
  console.log(JSON.stringify(await evaluate("window.readLocalQa()")));
} finally {
  ws.close();
}
