// Only a loopback debugger port opened by the locally launched verified Electron candidate.
const port=Number(process.argv[2]);
const wav=process.argv[3], mode=process.argv[4]??"observe";
if(!Number.isInteger(port)||port<1024||port>65535||!wav?.match(/MelosQA-Tone-Alpha\.wav$/i))process.exit(2);
let ls;
for(let i=0;i<22;i++){
 try{ls=await (await fetch("http://127.0.0.1:"+port+"/json/list",{signal:AbortSignal.timeout(1200)})).json(); if(ls.length)break;}catch{}
 await new Promise(ok=>setTimeout(ok,390));
}
const p=ls?.find(t=>t.type==="page"&&!/devtools/i.test(t.url)&&/^(file|app|lx-music|any-listen):/i.test(t.url));
if(!p){console.log(JSON.stringify({phase:"ui",reason:"no owned local application renderer",titles:ls?.map(t=>t.title)}));process.exit(0);}
const endpoint=new URL(p.webSocketDebuggerUrl);
if(!["127.0.0.1","localhost"].includes(endpoint.hostname)||Number(endpoint.port)!==port)process.exit(3);
const ws=new WebSocket(endpoint);await new Promise((ok,no)=>{ws.onopen=ok;ws.onerror=no;});
let id=0;
const calls=new Map();
ws.addEventListener("message", e=>{const o=JSON.parse(e.data);if(calls.has(o.id)){calls.get(o.id)(o.result);calls.delete(o.id);}});
function cmd(method,params){return new Promise(ok=>{const n=++id;calls.set(n,ok);ws.send(JSON.stringify({id:n,method,params}));});}
async function evaluate(fn,...args){
 const {result}=await cmd("Runtime.evaluate",{expression:"("+fn.toString()+")("+args.map(x=>JSON.stringify(x)).join(",")+")",
  returnByValue:true,awaitPromise:true,userGesture:true});
 return result?.value;
}
const before=await evaluate(()=>{
 const listed=Array.from(document.querySelectorAll('button,[role="button"],[title],input[type="file"],[aria-label]'))
   .filter(x=>x.offsetWidth>0&&x.offsetHeight>0||x.matches('input[type="file"]')).slice(0,125);
 return {title:document.title,labels:listed.map(x=>[x.tagName,x.getAttribute('title'),x.getAttribute('aria-label'),
   (x.textContent||'').trim().slice(0,45),x.getAttribute('accept')]),text:(document.body?.innerText||'').slice(0,900)};
});
console.log(JSON.stringify({phase:"ui",mode,before}));
if(mode==="try-local"){
 // File choice uses the candidate’s own file input, never switches to a service login or hits online results.
 const hit=await evaluate(()=>{
    const r=/本地音乐|本地歌曲|本地文件|local music|local files|local songs/i;
    const a=Array.from(document.querySelectorAll('button,[role="button"],[title],a,li')).find(e=>
      e.offsetWidth>0&&e.offsetHeight>0&&r.test((e.title||'')+' '+(e.textContent||'').trim().slice(0,24)));
    if(a)a.click();return a?.textContent?.trim().slice(0,40);
 });
 await new Promise(resolve=>setTimeout(resolve,350));
 const {root}=await cmd('DOM.getDocument',{depth:1});
 const q=await cmd('DOM.querySelector',{nodeId:root.nodeId,selector:'input[type=file][accept*="audio"],input[type=file][accept*=".wav"],input[type=file][accept*=".mp3"]'});
 if(q?.nodeId){
   await cmd('DOM.setFileInputFiles',{files:[wav],nodeId:q.nodeId});
   await new Promise(resolve=>setTimeout(resolve,1000));
   const play=await evaluate(()=>{
      const target=Array.from(document.querySelectorAll("*")).find(e=>e.childElementCount===0 && /MelosQA-Tone-Alpha/i.test(e.textContent||'')&&e.offsetWidth>0&&e.offsetHeight>0);
      if(!target)return false;
      target.dispatchEvent(new MouseEvent('dblclick',{view:window,bubbles:true,cancelable:true,detail:2}));return true;
   });
   console.log(JSON.stringify({phase:"file-input",hit,selected:true,attemptedFixtureActivation:play}));
 }else console.log(JSON.stringify({phase:"file-input",hit,selected:false,reason:"no app audio file input in real local-file view"}));
}
async function sample(){return await evaluate(()=>{
 const m=Array.from(document.querySelectorAll('audio,video')).map(e=>({current:e.currentTime,duration:e.duration,paused:e.paused,
   fixture:/MelosQA-Tone-/i.test(e.currentSrc||e.src||'')}));
 const snapshot=(document.body?.innerText||'');return {title:document.title,fixture:/MelosQA-Tone-/.test(snapshot),
   clocks:snapshot.match(/\b\d?\d:\d{2}\b/g)?.slice(-12),elements:m};
});}
const a=await sample();await new Promise(resolve=>setTimeout(resolve,2300));const b=await sample();
const advances=a?.elements?.some((e,i)=>e.fixture&&b?.elements?.[i]?.fixture&&!b.elements[i].paused&&b.elements[i].current>e.current+.8)??false;
console.log(JSON.stringify({phase:"independent-player-clock",a,b,advances}));
ws.close();
