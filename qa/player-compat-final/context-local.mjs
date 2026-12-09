// Only a loopback debugger port opened by the locally launched verified Electron candidate.
const port=Number(process.argv[2]);
const wav=process.argv[3], mode=process.argv[4]??"observe";
if(!Number.isInteger(port)||port<1024||port>65535||!wav?.match(/MelosQA-Tone-Alpha\.wav$/i))process.exit(2);
let ls;
for(let i=0;i<22;i++){
 try{ls=await (await fetch("http://127.0.0.1:"+port+"/json/list",{signal:AbortSignal.timeout(1200)})).json(); if(ls.length)break;}catch{}
 await new Promise(ok=>setTimeout(ok,390));
}
const p=ls?.find(t=>t.type==="page"&&!/devtools/i.test(t.url)&&(/^(file|app|lx-music|any-listen):/i.test(t.url)||/^http:\/\/(?:127\.0\.0\.1|localhost)(?::\d+)?\//i.test(t.url)));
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

const nap=async(ms)=>new Promise(ok=>setTimeout(ok,ms));
async function locate(pattern){
 return await evaluate((str)=>{
    const pattern=new RegExp(str,'i');
    const nodes=[...document.querySelectorAll('button,a,li,label,[role],span,div,[title],[aria-label]')];
    const matches=nodes.flatMap(e=>{
       const r=e.getBoundingClientRect(), style=getComputedStyle(e);
       if(!r.width||!r.height||r.bottom<6||r.top>innerHeight-5||r.right<5||r.left>innerWidth-5||style.display==='none'||style.visibility==='hidden')return [];
       const text=[e.title,e.getAttribute('aria-label'),(e.innerText||'').trim()].filter(Boolean)
           .find(x=>x.length<=55&&pattern.test(x.trim()));
       if(!text)return [];
       const x=Math.max(2,Math.min(innerWidth-2,r.left+r.width/2)),y=Math.max(2,Math.min(innerHeight-2,r.top+r.height/2));
       if(!document.elementFromPoint(x,y))return [];
       return [{text:text.trim(),x,y,n:r.width*r.height,tag:e.tagName}];
    });
    return matches.sort((a,b)=>a.n-b.n)[0]??null;
 },pattern);
}
async function click(hit,button="left",clickCount=1){
 if(!hit)return false;
 const point={x:hit.x,y:hit.y,button,clickCount};
 await cmd('Input.dispatchMouseEvent',{type:'mouseMoved',x:point.x,y:point.y});
 await cmd('Input.dispatchMouseEvent',{type:'mousePressed',...point,buttons:button==='right'?2:1});
 await cmd('Input.dispatchMouseEvent',{type:'mouseReleased',...point,buttons:0});
 return true;
}
async function inspect(){
 return await evaluate(()=>{
    return {title:document.title,body:(document.body?.innerText||'').slice(0,1350),
       media:Array.from(document.querySelectorAll('audio,video')).map(e=>({time:e.currentTime,paused:e.paused,duration:e.duration,
         currentSrc:(e.currentSrc||'').startsWith('blob:')?'local Blob':(e.currentSrc||'').slice(0,180),
         track:/MelosQA-Tone-/.test(e.currentSrc||e.src||'')}))};
 });
}
if(mode==='native-choose'){
 const my=await locate('^(我的列表|我的清單|My List[s]?|My Playlist[s]?|Playlist[s]?)$');
 if(my)await click(my);await nap(420);
 const list=await locate('^(默认列表|預設清單|我喜欢|我喜歡|我的收藏|Default(?: list| playlist)?|Favorites|Favourites|Liked Songs|My Favorites)$');
 if(list)await click(list,'right');await nap(400);
 const item=await locate('^(添加本地歌曲|新增本機歌曲|添加本地音乐|新增本機音樂|Add local (?:songs|tracks|music|files)(?:\\(files?\\))?)$');
 if(item)await click(item);
 console.log(JSON.stringify({phase:mode,my,list,item,invoked:!!item}));
}else if(mode==='select-and-play'){
 let song=await locate('^(MelosQA-Tone-Alpha|MelosQA-Tone-Alpha.wav)await click(song);await click(song,'left',2);}
 await nap(850);const first=await inspect();
 await nap(2500); const latest=await inspect();
 console.log(JSON.stringify({phase:mode,song,first,latest,clockAdvanced:first.media.some((a,i)=>
    !a.paused&&latest.media[i]&&latest.media[i].time>=a.time+0.5&&a.duration>90)&&!!song}));
}else{
 console.log(JSON.stringify({phase:mode,...await inspect()}));
}
ws.close();
);
 if(!song){
    const target=await locate('^(This playlist is empty|Play all|此列表为空|列表为空)await click(song);await click(song,'left',2);}
 await nap(850);const first=await inspect();
 await nap(2500); const latest=await inspect();
 console.log(JSON.stringify({phase:mode,song,first,latest,clockAdvanced:first.media.some((a,i)=>
    !a.paused&&latest.media[i]&&latest.media[i].time>=a.time+0.5&&a.duration>90)&&!!song}));
}else{
 console.log(JSON.stringify({phase:mode,...await inspect()}));
}
ws.close();
);
    if(target){
      const second=wav.replace(/-Alpha\.wav$/i,'-Beta.wav');
      const data={items:[],files:[wav,second],dragOperationsMask:1};
      for(const type of ["dragEnter","dragOver","drop"])
            await cmd("Input.dispatchDragEvent",{type,x:target.x,y:target.y,data});
      await nap(1400);
      song=await locate('^(MelosQA-Tone-Alpha|MelosQA-Tone-Alpha.wav)await click(song);await click(song,'left',2);}
 await nap(850);const first=await inspect();
 await nap(2500); const latest=await inspect();
 console.log(JSON.stringify({phase:mode,song,first,latest,clockAdvanced:first.media.some((a,i)=>
    !a.paused&&latest.media[i]&&latest.media[i].time>=a.time+0.5&&a.duration>90)&&!!song}));
}else{
 console.log(JSON.stringify({phase:mode,...await inspect()}));
}
ws.close();
);
      console.log(JSON.stringify({phase:"local-file-drop",target:target.text,added:!!song,fixtureFiles:2}));
    }
 }
 if(song){await click(song);await click(song,'left',2);}
 await nap(850);const first=await inspect();
 await nap(2500); const latest=await inspect();
 console.log(JSON.stringify({phase:mode,song,first,latest,clockAdvanced:first.media.some((a,i)=>
    !a.paused&&latest.media[i]&&latest.media[i].time>=a.time+0.5&&a.duration>90)&&!!song}));
}else{
 console.log(JSON.stringify({phase:mode,...await inspect()}));
}
ws.close();
