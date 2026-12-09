$ErrorActionPreference='Stop'
$root=Join-Path $env:RUNNER_TEMP 'settings-design-evidence'
$required=@(
    '04-capsule.jpg','05-lyrics.jpg','07-search-target.jpg','10-narrow-lyrics.jpg'
)
foreach($name in $required) { if(!(Test-Path (Join-Path $root $name))) { throw "Cannot build before/after without the native screenshot $name" } }
$review=@'
<!doctype html>
<html lang="zh-CN">
<meta charset="utf-8">
<meta name="viewport" content="width=device-width, initial-scale=1">
<title>Melos 设置 · 前后对照</title>
<style>
:root{color-scheme:light;--paper:#fbfaf7;--ink:#262321;--muted:#625b54;--edge:#e1dbd2;--rail:#f3f0eb;--accent:#92352d;--accent-bg:#f2e7e2;--font:"Segoe UI","Microsoft YaHei UI","Microsoft YaHei","PingFang SC",sans-serif}
*{box-sizing:border-box}body{margin:0;background:#ebe7e0;color:var(--ink);font:14px/1.55 var(--font)}
button,input,select{font:inherit;color:inherit}button,a,summary,select{cursor:pointer}button{border:1px solid transparent;background:none}button:focus-visible,input:focus-visible,summary:focus-visible,select:focus-visible{outline:2px solid var(--accent);outline-offset:3px}
[hidden]{display:none!important}p,h1,h2,h3,figure{margin:0}.only-sr{position:absolute;width:1px;height:1px;clip-path:inset(50%);overflow:hidden;white-space:nowrap}
.reviewbar{max-width:1720px;margin:0 auto;min-height:67px;padding:12px 25px;display:flex;align-items:center;justify-content:space-between;gap:14px;flex-wrap:wrap}.reviewtitle{display:flex;align-items:center;gap:10px;color:#423b36;font-weight:550}.tag{font:600 11px/1 var(--font);letter-spacing:.10em;padding:5px 7px;border:1px solid #c7b6aa;border-radius:3px;color:#554237}
.viewmenu{display:flex;flex-wrap:wrap;gap:5px}.viewmenu button,.sourcecmp button{font-weight:550;padding:4px 8px;white-space:nowrap;border-radius:4px}.viewmenu button[aria-pressed=true],.sourcecmp button[aria-pressed=true]{background:#fff;border-color:#c7b9ad}
.board{max-width:1720px;margin:auto;padding:0 18px 25px;display:grid;justify-content:center;gap:18px}.board.compare{grid-template-columns:minmax(0,1fr) minmax(0,1fr)}.board:not(.compare){grid-template-columns:minmax(0,840px)}.pane{min-width:0}.specimen-label{font:600 12px/1.5 var(--font);letter-spacing:.03em;color:#5d5148;margin:0 0 7px 2px}.frame{background:var(--paper);border:1px solid #c9c2b9;min-width:0;border-radius:11px;overflow:hidden}
.sourcecmp{margin:0 0 7px;color:var(--muted);display:flex;align-items:center;gap:5px;font-size:12px}.sourcecmp button:first-child{margin-left:auto}.beforeimg{width:100%;display:block}.beforetext,.outerfoot{color:#5e534b;font-size:12px}.beforetext{padding:7px 10px;background:#f8f4ef}.outerfoot{max-width:840px;margin:0 auto 18px;padding:0 20px}
.appbar{height:55px;display:flex;align-items:center;justify-content:space-between;gap:14px;padding:0 19px;border-bottom:1px solid var(--edge);position:relative;z-index:3;background:var(--paper)}
.brand{display:flex;gap:9px;align-items:center;white-space:nowrap;font-weight:650;font-size:15px}.mark{width:17px;height:17px;border:1.5px solid #3e3530;border-radius:50%;display:grid;place-items:center}.mark::before{content:"";width:7px;height:7px;border-radius:50%;background:var(--accent)}
.searchwrap{display:flex;gap:7px;align-items:center;border:1px solid #cfc6bc;border-radius:6px;padding:4px 7px 4px 9px;position:relative;background:#fff;max-width:294px;min-width:140px;width:42%}.searchwrap input{min-width:0;width:100%;border:0;background:transparent;padding:1px 0;outline:0}.searchwrap:focus-within{border-color:var(--accent);box-shadow:0 0 0 1px var(--accent)}kbd{white-space:nowrap;font:11px/1.4 var(--font);padding:1px 4px;border:1px solid var(--edge);border-radius:3px;color:var(--muted)}
.searchpanel{position:absolute;top:calc(100% + 7px);right:0;z-index:5;width:min(332px,calc(100vw - 88px));border:1px solid #d4c6ba;border-radius:7px;background:#fff;box-shadow:0 8px 24px #21181116;padding:5px}
.results{display:grid}.result{border-radius:3px;padding:7px 9px;display:grid;text-align:left}.result[aria-selected=true]{background:var(--accent-bg);border-color:#e4cbc1}.result strong{font-weight:650}.result small{color:var(--muted);font-size:12px}.empty{padding:8px;color:var(--muted)}.empty button{border:1px solid var(--edge);display:block;padding:3px 8px;margin-top:8px;border-radius:4px;background:#fff}
.approws{display:grid;grid-template-columns:151px minmax(0,1fr);min-height:0;height:567px}
.rail{padding:16px 9px;background:var(--rail);border-right:1px solid var(--edge)}.rail nav{display:grid;gap:2px}.rail button,.rail .staticlink{width:100%;text-align:left;min-height:36px;padding:6px 11px 6px 12px;border:0;border-left:2px solid transparent;border-radius:3px}.rail button[aria-current=page]{border-left-color:var(--accent);background:var(--accent-bg);font-weight:650}.rail .staticlink{color:var(--muted);white-space:nowrap}.railhint{font-size:11px;color:var(--muted);margin:12px 0 0 14px}
.page{min-width:0;overflow:auto;overscroll-behavior:contain;scrollbar-width:thin;padding:17px 22px 26px;scrollbar-gutter:stable}
.pagehead{display:flex;align-items:flex-start;justify-content:space-between;gap:12px;margin-bottom:16px}.page h1{font-size:25px;letter-spacing:-.025em;line-height:1.28;font-weight:650}.pagehead p{margin-top:3px;color:var(--muted)}
.state{display:inline-flex;flex:none;align-items:center;gap:6px;white-space:nowrap;color:#56483e;font-size:12px;padding:4px 0 3px}.state::before{content:"";width:6px;height:6px;background:var(--accent);border-radius:50%}
.section{margin:11px 0 17px}.section h2{font-size:15px;line-height:1.4;font-weight:680;margin-bottom:6px}.preview{height:55px;display:flex;align-items:center;justify-content:space-between;gap:9px;padding:8px 10px;color:var(--muted);background:#ede8e1;border:1px solid #e1d9ce;border-radius:6px;margin-bottom:5px;overflow:hidden}.preview small{white-space:nowrap;font-size:11px}.capsule{display:flex;align-items:center;gap:7px;padding:5px 11px;background:#fffaf4;border:1px solid #d9c9b6;border-radius:15px;color:#292223;font-weight:600;white-space:nowrap}.capsule .bars{letter-spacing:.08em;color:var(--accent);font-size:11px}.lyricspan{font-weight:650;color:#372f2f}.lyricspan span{color:#6f665c;font-weight:500}
.row{display:grid;grid-template-columns:minmax(0,1fr) auto;gap:4px 14px;align-items:center;padding:7px 0;border-bottom:1px solid var(--edge);min-height:41px;scroll-margin-top:8px}.row>label,.row .name{font-weight:600;line-height:1.3}.row small,.detailtext{color:var(--muted);font-size:12px;line-height:1.5;grid-column:1/-1}.rowassist{display:flex;flex-wrap:wrap;align-items:center;justify-content:space-between;gap:5px 12px;grid-column:1/-1}.size-control{display:flex;align-items:center;gap:8px}.size-control input{width:clamp(80px,15vw,142px);accent-color:#784a3e}.size-control output{min-width:42px;text-align:right;font-variant-numeric:tabular-nums}.font-preview{margin-top:10px}.row.is-target{background:#f8eee8;outline:1px solid #c99481;outline-offset:3px;border-radius:4px}
.choice{display:flex;align-items:center;gap:1px;border:1px solid #cfc5b9;background:#f6f1ea;border-radius:5px;padding:2px;white-space:nowrap}.choice label{position:relative}.choice input{position:absolute;opacity:0;width:0;margin:0}.choice span{padding:3px 7px;display:block;border-radius:3px;cursor:pointer;line-height:1.5;color:#514a45;font-size:12px}.choice input:checked+span{background:#fff;color:#28221f;font-weight:650;box-shadow:0 0 0 1px #d2c7bc}.choice input:focus-visible+span{outline:2px solid var(--accent);outline-offset:2px}
details{border-bottom:1px solid var(--edge);scroll-margin-top:7px}summary{display:grid;grid-template-columns:1fr auto;gap:1px 7px;align-items:center;list-style:none;padding:8px 0;min-height:40px}.summarytitle{font-weight:650}.summaryhint{color:var(--muted);font-size:12px}.chev::before{content:"›";display:block;font:20px/1 var(--font);color:var(--muted);transform:rotate(90deg)}details[open] .chev::before{transform:rotate(-90deg)}summary::-webkit-details-marker{display:none}.detailtext{padding:6px 0 9px}.subgroup{margin:0 0 8px 10px;padding-left:10px;border-left:1px solid #e2d3c8}
.switch{appearance:none;width:36px;height:20px;border-radius:10px;border:1px solid #9a8e80;background:#dbd1c5;position:relative;margin:0;cursor:pointer}.switch::before{content:"";position:absolute;left:2px;top:2px;width:14px;height:14px;border-radius:50%;background:#fff}.switch:checked{background:#44352c;border-color:#44352c}.switch:checked::before{left:18px}
.jump{display:flex;gap:6px;margin-top:8px}.jump button,.quiet{border:1px solid #d8cbbf;border-radius:4px;padding:3px 7px;background:#fff8f1;color:#4e4037;font-size:12px;font-weight:550}.callout{margin:0 0 12px;border-left:2px solid #a07657;background:#f5ede3;padding:6px 8px;display:flex;align-items:center;gap:8px;justify-content:space-between;color:#594238;font-size:12px}.callout strong{font-weight:650}.hint{color:var(--muted);font-size:12px;margin-top:9px}
@media(max-width:1070px){.board.compare{display:grid;grid-template-columns:minmax(0,840px)}}
@media(max-width:750px){.board{padding:0 8px 15px}.reviewbar{padding:7px 12px;min-height:43px}.approws{grid-template-columns:133px minmax(0,1fr);height:448px}.page{padding:13px 15px 20px}.pagehead{margin-bottom:10px}.callout{align-items:flex-start}.choice span{padding:3px 5px}.row{gap:4px 10px}.appbar{height:48px}.preview{height:43px}.section{margin:8px 0 13px}}
@media(max-width:530px){.approws{grid-template-columns:1fr;height:510px}.rail{padding:4px 8px;border:0;border-bottom:1px solid var(--edge)}.rail nav{display:flex;gap:3px}.rail button{width:auto;white-space:nowrap}.rail .staticlink,.railhint{display:none}.page{padding:10px 11px 20px}.appbar{padding:0 11px}.page h1{font-size:23px}.row{grid-template-columns:1fr}.row small{grid-column:1}.choice{width:max-content;max-width:100%;white-space:normal;flex-wrap:wrap}.choice span{font-size:12px}.callout{flex-wrap:wrap}.specimen-label{margin-top:4px}}
</style>
<header class="reviewbar"><div class="reviewtitle"><span class="tag">MELOS · REVIEW</span> 设置面板前后对照</div><div class="viewmenu" aria-label="对照方式"><button type="button" data-view="after">建议稿</button><button type="button" data-view="before">正式版截图</button><button type="button" data-view="compare">前后并排</button></div></header>
<main class="board" id="board">
<section id="beforePane" class="pane" hidden><div class="specimen-label">实拍 · 正式 V1.4.2 · 96 DPI</div>
<div class="sourcecmp">切换截图<button data-shot="capsule" aria-pressed="true">胶囊</button><button data-shot="lyrics" aria-pressed="false">歌词</button><button data-shot="search" aria-pressed="false">搜索落点</button><button data-shot="narrow" aria-pressed="false">窄窗</button></div>
<figure class="frame"><img class="beforeimg" id="beforeimg" src="data:image/jpeg;base64,__BEFORE_CAPSULE__" alt="正式发布版胶囊设置的 Windows 实拍"><figcaption id="beforetext" class="beforetext">840×640；材质的四种说明同时占据左列，常用位置与内容组排到第一屏底部。</figcaption></figure></section>
<section id="afterPane" class="pane"><div class="specimen-label">结构建议稿 · 可操作演示，主题待定，不修改应用设置</div>
<div class="frame">
<header class="appbar"><div class="brand"><span class="mark" aria-hidden="true"></span>Melos 设置</div><div class="searchwrap" id="searchwrap"><span aria-hidden="true">⌕</span><input id="query" type="text" role="combobox" aria-controls="resultlist" aria-autocomplete="list" aria-expanded="false" aria-label="搜索设置" placeholder="搜索设置，如：字号"><kbd aria-hidden="true">Ctrl+F</kbd><div class="searchpanel" id="searchpanel" hidden><div class="results" id="resultlist" role="listbox" aria-label="搜索结果"></div><div class="empty" id="empty" hidden><span id="emptytext"></span><button id="clear" type="button">清空搜索</button></div></div></div></header>
<div class="approws" id="appRows">
<aside class="rail"><nav aria-label="设置分区" id="navigation">
<button data-page="display" aria-current="page">显示与布局</button><button data-page="lyrics">歌词</button><button data-page="appearance">外观</button><span class="staticlink">交互</span><span class="staticlink">媒体与通知</span><span class="staticlink">应用</span><span class="staticlink">关于与更新</span><span class="staticlink">请喝奶茶</span>
</nav><p class="railhint">其余入口仍保留</p></aside>
<div class="page" id="page-display"><header class="pagehead"><div><h1>显示与布局</h1><p>决定任务栏上显示什么，以及放在哪里。</p></div><span class="state">当前：任务栏</span></header>
<section class="section"><h2>任务栏胶囊</h2>
<div class="preview"><small>样式预览</small><span class="capsule">◉　沿着长街 <span class="bars">▥</span></span></div>
<div class="row" id="width" tabindex="-1"><span class="name">胶囊宽度</span><div class="choice" role="group" aria-label="胶囊宽度"><label><input type="radio" name="width" value="auto" checked><span>自动宽度</span></label><label><input type="radio" name="width" value="fixed"><span>固定宽度</span></label></div></div>
<div class="row" id="material" tabindex="-1"><span class="name">胶囊材质</span><div class="choice" role="group" aria-label="胶囊材质" aria-describedby="materialhint"><label><input type="radio" name="material" value="clear" checked><span>全透明</span></label><label><input type="radio" name="material" value="matte"><span>哑光磨砂</span></label><label><input type="radio" name="material" value="album"><span>封面取色</span></label><label><input type="radio" name="material" value="solid"><span>纯色</span></label></div><small id="materialhint">不另外绘制底色，保留任务栏原有背景。</small></div></section>
<section class="section"><h2>位置与内容</h2>
<details id="position" tabindex="-1"><summary><span><span class="summarytitle">位置</span><br><span class="summaryhint">显示器、停靠、锁定与偏移</span></span><span class="chev" aria-hidden="true"></span></summary><div class="subgroup"><p class="detailtext">保留现有显示器、任务栏停靠和偏移设置；此演示不切换显示器。</p></div></details>
<details id="content"><summary><span><span class="summarytitle">胶囊内容</span><br><span class="summaryhint">组件顺序、文字与对齐</span></span><span class="chev" aria-hidden="true"></span></summary><div class="subgroup"><div class="row"><span class="name">胶囊文字大小</span><button type="button" class="quiet" id="font-jump">去外观调整</button><small>同一项设置在「外观 › 媒体栏文字」，不用调两次。</small></div><div class="row" id="hidecover" tabindex="-1"><span class="name">隐藏专辑封面</span><input type="checkbox" class="switch" role="switch" aria-label="隐藏专辑封面"></div></div></details>
<details><summary><span><span class="summarytitle">更多任务栏设置</span><br><span class="summaryhint">空闲、悬停、动效与其他形态</span></span><span class="chev" aria-hidden="true"></span></summary><p class="detailtext">只调整折叠和入口层级，保留现有选项、依赖和已保存的值。</p></details>
</section>
</div>
<div class="page" id="page-lyrics" hidden><header class="pagehead"><div><h1>歌词</h1><p>选择歌词怎样显示，以及从哪里获取。</p><div class="jump"><button data-go="lyricshow">显示</button><button data-go="sources">来源与匹配</button></div></div></header>
<section class="section"><h2 id="lyricshow" tabindex="-1">歌词显示</h2><div class="preview"><small>歌词预览</small><span class="lyricspan">晚风吹过<span>安静的街道</span></span></div>
<div class="row" id="showrow" tabindex="-1"><label for="showlyrics">显示歌词</label><input id="showlyrics" type="checkbox" class="switch" role="switch" checked></div>
<div class="row" id="word" tabindex="-1"><label for="highlight">逐字高亮</label><input id="highlight" type="checkbox" class="switch" role="switch" checked aria-describedby="highlightstate"><div class="rowassist"><small id="highlightstate">已开启，但当前不生效。Windows 系统动画已关闭。</small><button type="button" class="quiet" id="winbtn">Windows 视觉效果</button></div></div>
<div class="row" id="language" tabindex="-1"><span class="name">语言显示</span><div class="choice" role="group" aria-label="歌词语言显示"><label><input type="radio" name="language" checked><span>双语</span></label><label><input type="radio" name="language"><span>仅原文</span></label><label><input type="radio" name="language"><span>优先中文</span></label></div></div>
<details id="lyricadvanced"><summary><span><span class="summarytitle">更多歌词选项</span><br><span class="summaryhint">展开卡片 3D 歌词、下一句、署名、双行</span></span><span class="chev" aria-hidden="true"></span></summary><div class="subgroup"><div class="row" id="nextline" tabindex="-1"><label for="nextswitch">任务栏胶囊下句预告</label><input id="nextswitch" class="switch" type="checkbox" role="switch" checked></div><div class="row"><label for="dswitch">展开卡片 3D 歌词滚轮</label><input id="dswitch" class="switch" type="checkbox" role="switch" checked></div><p class="detailtext">未演示的署名、第二行内容与排序全部保留。</p></div></details>
</section><section class="section"><h2 id="sources" tabindex="-1">来源与匹配</h2><p class="hint">词源顺序、启用状态和匹配策略沿用已有设置。本稿仅展示入口位置。</p></section></div>
<div class="page" id="page-appearance" hidden><header class="pagehead"><div><h1>外观</h1><p>改主题、媒体文字和字体，不更改歌词的来源。</p></div></header>
<section class="section"><h2>媒体栏文字</h2><div class="row" id="globalfont" tabindex="-1"><label for="font-size-value">媒体文字大小</label><div class="size-control"><input type="range" id="font-size-value" data-target-focus min="80" max="125" step="5" value="125" aria-describedby="scope-font"><output id="font-value-readout" for="font-size-value">125%</output></div><small id="scope-font">只调整静置任务栏胶囊的标题、歌手和歌词。80%–125%，只在此页演示。</small></div><div class="preview font-preview"><small>字号预览 · 仅演示</small><span id="font-sample">沿着长街 · 示例歌手</span></div></section></div>
</div>
</div>
<p class="only-sr" id="live" role="status" aria-live="polite"></p>
</section>
</main>
<footer class="outerfoot">此稿只演示设置的结构、搜索与选项。示例主题不代表定稿；不会写入 Melos 配置或打开系统设置。</footer>
<script>
const el=id=>document.getElementById(id);
const by=(sel,root=document)=>Array.from(root.querySelectorAll(sel));
const $query=el('query'),$panel=el('searchpanel'),$list=el('resultlist'),$empty=el('empty');
const shots={
 capsule:{src:"data:image/jpeg;base64,__BEFORE_CAPSULE__",text:"840×640；材质的四种说明同时占据左列，常用位置与内容组排到第一屏底部。"},
 lyrics:{src:"data:image/jpeg;base64,__BEFORE_LYRICS__",text:"840×640；系统限制已提示，但开关的「设定已开」和「当前有效」没有就地分开。"},
 search:{src:"data:image/jpeg;base64,__BEFORE_SEARCH__",text:"字号命中胶囊内容后可自动展开，但落点先出现间距、对齐等其他控件。"},
 narrow:{src:"data:image/jpeg;base64,__BEFORE_NARROW__",text:"720×496；系统提示多换一行，首屏只露出语言设置的开头。"}
};
function showView(name){const cmp=name==='compare';el('beforePane').hidden=name==='after';el('afterPane').hidden=name==='before';el('board').classList.toggle('compare',cmp);
 by('[data-view]').forEach(b=>b.setAttribute('aria-pressed',String(b.dataset.view===name)));}
by('[data-view]').forEach(b=>b.addEventListener('click',()=>showView(b.dataset.view)));
by('[data-shot]').forEach(b=>b.addEventListener('click',()=>{const shot=shots[b.dataset.shot];el('beforeimg').src=shot.src;el('beforetext').textContent=shot.text;
 by('[data-shot]').forEach(x=>x.setAttribute('aria-pressed',String(x===b)));}));
const index=[
 ['媒体文字大小','外观 › 媒体栏文字','appearance','globalfont','字号 字級 字体大小 字體大小 font size 缩放 文字大小 胶囊字号 膠囊字級 胶囊 膠囊 任务栏胶囊字号'],
 ['胶囊宽度','显示与布局 › 任务栏胶囊','display','width','自动宽度 固定宽度 width 胶囊 膠囊'],
 ['胶囊材质','显示与布局 › 任务栏胶囊','display','material','透明 哑光 磨砂 封面 纯色 透明度 material 胶囊 膠囊'],
 ['任务栏位置','显示与布局 › 位置与内容','display','position','胶囊位置 膠囊位置 工作列膠囊位置 屏幕 停靠 显示器 dock position 边缘偏移'],
 ['歌词语言显示','歌词 › 显示','lyrics','language','语言 双语 原文 繁体 language bilingual'],
 ['逐字高亮','歌词 › 显示','lyrics','word','逐字 实时歌词 karaoke 显示 歌詞'],
 ['任务栏胶囊下句预告','歌词 › 更多歌词选项','lyrics','nextline','下一句 下一行 双行 歌詞 翻译 preview'],
 ['歌词来源与匹配','歌词 › 来源与匹配','lyrics','sources','来源 詞源 词源 歌詞 來源 source match 平台 获取'],
 ['隐藏专辑封面','显示与布局 › 胶囊内容','display','hidecover','隐藏封面 隱藏封面 hide artwork'],
 ['未纳入演示的原跳转','正式版：保留原来入口','display','not-demo','开源许可 其他模式']
];
let active=-1,hits=[],skipFocusRefresh=false;
const normalize=s=>s.normalize('NFKC').toLowerCase().trim();
function announce(message){el('live').textContent=message;}
function clearResults(){
 hits=[];active=-1;
 $list.replaceChildren();$query.removeAttribute('aria-activedescendant');
}
function focusQuery(){
 skipFocusRefresh=true;try{$query.focus({preventScroll:true});}finally{skipFocusRefresh=false;}
}
function hideSearch(refocus=false){
 $panel.hidden=true;$query.setAttribute('aria-expanded','false');clearResults();announce('');
 if(refocus)focusQuery();
}
function showPage(page){
 ['display','lyrics','appearance'].forEach(id=>{el('page-'+id).hidden=id!==page;});
 by('button[data-page]').forEach(b=>b.dataset.page===page?b.setAttribute('aria-current','page'):b.removeAttribute('aria-current'));
 hideSearch();
}
function searchMessage(message,refocus=false){
 clearResults();el('emptytext').textContent=message;$empty.hidden=false;
 $panel.hidden=false;$query.setAttribute('aria-expanded','true');announce(message);
 if(refocus)focusQuery();
}
function go(page,target){
 const section=el(target);
 if(!section){searchMessage('此演示未包含该入口，已保留查询。',true);return false;}
 showPage(page);
 for(let p=section;p;p=p.parentElement){if(p.tagName==='DETAILS')p.open=true;}
 by('.is-target').forEach(x=>x.classList.remove('is-target'));
 section.classList.add('is-target');
 (section.querySelector('[data-target-focus]')||section).focus({preventScroll:true});
 section.scrollIntoView({block:'nearest'});
 announce('已定位：'+(section.querySelector('summary, label, .name')?.innerText||section.innerText).split('\n')[0]);return true;
}
function select(n){
 const items=by('.result',$list);active=items[n]?n:-1;
 items.forEach((b,i)=>b.setAttribute('aria-selected',String(i===active)));
 if(active>=0)$query.setAttribute('aria-activedescendant',items[active].id);
 else $query.removeAttribute('aria-activedescendant');
}
function choose(entry){if(go(entry[2],entry[3]))$query.value='';}
function refresh(){
 const raw=$query.value.trim();if(!raw){hideSearch();return;}
 const terms=normalize(raw).split(/\s+/);
 const found=index.filter(it=>terms.every(term=>normalize(it[0]+' '+it[1]+' '+it[4]).includes(term)));
 if(!found.length){searchMessage('没有找到「'+raw+'」');return;}
 clearResults();hits=found;
 hits.forEach((it,i)=>{
  const b=document.createElement('button');b.type='button';b.className='result';b.id='hit-'+i;b.setAttribute('role','option');
  const title=document.createElement('strong'),trail=document.createElement('small');title.textContent=it[0];trail.textContent=it[1];
  b.append(title,trail);b.onpointerenter=b.onfocus=()=>select(i);b.onmousedown=e=>e.preventDefault();b.onclick=()=>choose(it);$list.append(b);
 });
 $empty.hidden=true;$panel.hidden=false;$query.setAttribute('aria-expanded','true');announce('');select(0);
}
$query.addEventListener('focus',()=>{if(!skipFocusRefresh)refresh();});$query.addEventListener('input',refresh);
el('searchwrap').addEventListener('keydown',e=>{
 if(e.key==='Escape'&&!$panel.hidden){e.preventDefault();hideSearch(true);}
});
$query.addEventListener('keydown',e=>{
 if($panel.hidden||!hits.length)return;
 if(e.key==='ArrowDown'||e.key==='ArrowUp'){e.preventDefault();select(Math.max(0,Math.min(hits.length-1,active+(e.key==='ArrowDown'?1:-1))));}
 if(e.key==='Enter'&&hits[active]){e.preventDefault();choose(hits[active]);}
});
document.addEventListener('keydown',e=>{if((e.ctrlKey||e.metaKey)&&e.key.toLowerCase()==='f'&&!el('afterPane').hidden){e.preventDefault();$query.focus();$query.select();}});
document.addEventListener('pointerdown',e=>{if(!el('searchwrap').contains(e.target))hideSearch();});
el('clear').onclick=()=>{$query.value='';hideSearch();$query.focus();};
by('button[data-page]').forEach(b=>b.onclick=()=>{showPage(b.dataset.page);el('page-'+b.dataset.page).scrollTop=0;});
by('[data-go]').forEach(b=>b.onclick=()=>go('lyrics',b.dataset.go));
const material={
 clear:'不另外绘制底色，保留任务栏原有背景。',
 matte:'给胶囊加一层均匀的磨砂。',
 album:'让胶囊底色跟随当前专辑封面。',
 solid:'使用选定的纯色；可调不透明度。'
};
by('input[name="material"]').forEach(r=>r.onchange=()=>{el('materialhint').textContent=material[r.value];});
function updateHighlight(){
 const on=el('highlight').checked, lyrics=el('showlyrics').checked;
 el('highlightstate').textContent=!on?'已关闭。':!lyrics?'已开启，但歌词显示已关闭。':'已开启，但当前不生效。Windows 系统动画已关闭。';
 el('winbtn').hidden=!(on&&lyrics);
}
el('highlight').onchange=el('showlyrics').onchange=updateHighlight;
updateHighlight();
el('winbtn').onclick=()=>{el('winbtn').textContent='演示：不打开系统设置';};
el('font-jump').onclick=()=>go('appearance','globalfont');
const $font=el('font-size-value');
function updateFont(){
 const percent=$font.value+'%';
 el('font-value-readout').value=percent;
 $font.setAttribute('aria-valuetext',percent);
 el('font-sample').style.fontSize=(13*Number($font.value)/100)+'px';
}
$font.addEventListener('input',updateFont);updateFont();
const params=new URLSearchParams(location.search);
showPage('display');showView(['before','compare'].includes(params.get('view'))?params.get('view'):'after');
if(['lyrics','appearance'].includes(params.get('page')))showPage(params.get('page'));
if(params.has('qa')){
 const checks=[],assert=(v,name)=>{checks.push({name,ok:!!v});};
 const input=(v)=>{$query.focus();$query.value=v;$query.dispatchEvent(new Event('input',{bubbles:true}));};
 const key=(target,name)=>target.dispatchEvent(new KeyboardEvent('keydown',{key:name,bubbles:true,cancelable:true}));
 input('胶囊位置');assert(hits.length===1&&hits[0][3]==='position','胶囊位置别名单命中');
 input('胶囊 位置');assert(hits.length===1&&hits[0][3]==='position','拆词也可找到位置');
 el('hit-0').focus();key(el('hit-0'),'Escape');
 assert($panel.hidden&&document.activeElement===$query&&$query.value==='胶囊 位置'&&!$query.hasAttribute('aria-activedescendant'),'结果内 Esc 回输入并保留查询');
 input('胶囊位置');key($query,'Enter');assert(el('position').open&&document.activeElement===el('position'),'位置结果展开并定位');
 input('字号');assert(hits.length===1&&hits[0][3]==='globalfont'&&!$panel.hidden,'字号只给真实存在的单一入口');
 input('胶囊字号');key($query,'Enter');
 assert(!el('page-appearance').hidden&&document.activeElement===$font&&$font.value==='125'&&$font.min==='80'&&$font.max==='125'&&$font.step==='5','胶囊字号直达真实范围的单一示例滑杆');
 $font.value=110;$font.dispatchEvent(new Event('input',{bubbles:true}));
 assert(el('font-value-readout').value==='110%'&&$font.getAttribute('aria-valuetext')==='110%'&&el('font-sample').style.fontSize==='14.3px','字号百分比能实际调整演示预览');
 showPage('display');el('content').open=true;el('font-jump').click();
 assert(document.activeElement===$font&&$font.value==='110','旧胶囊路径导到同一控件和演示值');
 input('歌词来源');el('hit-0').click();assert(!el('page-lyrics').hidden&&document.activeElement===el('sources'),'来源位置可直达');
 assert(!el('winbtn').hidden&&el('highlightstate').textContent.includes('当前不生效'),'逐字开启时说明真实系统限制');
 el('highlight').click();assert(el('winbtn').hidden&&el('highlightstate').textContent==='已关闭。','关闭逐字高亮不提示改系统');
 el('highlight').click();el('showlyrics').click();assert(el('winbtn').hidden&&el('highlightstate').textContent.includes('歌词显示已关闭'),'主歌词关闭时也不提示改系统');
 el('showlyrics').click();
 input('下一句');assert($query.hasAttribute('aria-activedescendant'),'存在命中时选择明确');
 input('找不到这项123');
 assert(!$empty.hidden&&!el('page-lyrics').hidden&& !$query.hasAttribute('aria-activedescendant')&&el('live').textContent.includes('没有找到'),'无匹配保留页，清理失效焦点并发布状态');
 el('clear').focus();key(el('clear'),'Escape');
 assert($panel.hidden&&document.activeElement===$query&&$query.value==='找不到这项123','清空按钮内 Esc 回输入且保留查询');
 input('开源许可');key($query,'Enter');
 assert(!el('page-lyrics').hidden&&$query.value==='开源许可'&&!$query.hasAttribute('aria-activedescendant')&&el('live').textContent.includes('已保留查询'),'未演示入口不跳空、不清查询、不保留失效焦点');
 el('clear').click();assert(!$query.value&&document.activeElement===$query,'清空动作回到输入框');
 input('下一句');el('hit-0').click();assert(el('lyricadvanced').open&&document.activeElement===el('nextline'),'高级项能从搜索打开');
 showPage('display');const matte=by('input[name="material"]').find(x=>x.value==='matte');matte.click();
 assert(el('materialhint').textContent===material.matte,'材质帮助随当前选择');
 const clearMaterial=document.querySelector('[name="material"][value="clear"]');clearMaterial.click();
 assert(el('materialhint').textContent==='不另外绘制底色，保留任务栏原有背景。','透明只解释底色，不承诺第三方兼容');
 showView('compare');assert(!el('beforePane').hidden&&!el('afterPane').hidden,'对照可切换');
 showView('after');assert(document.documentElement.scrollWidth<=innerWidth,'页面无水平溢出');
 const out=document.createElement('div');out.id='ci-audit';out.dataset.result=checks.every(x=>x.ok)?'pass':'fail';out.textContent=JSON.stringify(checks);document.body.append(out);
}
</script>
</html>
'@
for($i=0;$i -lt 4;$i++) {
    $token=@('__BEFORE_CAPSULE__','__BEFORE_LYRICS__','__BEFORE_SEARCH__','__BEFORE_NARROW__')[$i]
    $b64=[Convert]::ToBase64String([IO.File]::ReadAllBytes((Join-Path $root $required[$i])))
    $review=$review.Replace($token,$b64)
}
$htmlPath=Join-Path $root 'Melos-settings-review.html'
$review | Set-Content -LiteralPath $htmlPath -Encoding utf8
@'
Melos 设置面板审查 · 2026-12-09 · 正式 V1.4.2
只看设置、侧栏、搜索和分组。目标：第一次打开能知道在哪改任务栏外观与歌词，使用搜索能直接看到命中的选项。未修改应用。

实拍环境
固定官方产品包 SHA-256 5a702d404d0a52b92c833f502c80c3fa4452a7b2ba741b3e1ad749b3dc0f5bc1（正式 V1.4.2 同包）；Windows Server 2025 10.0.26100，单屏 1024×768，96 DPI，干净设置。先实拍英语，再通过应用内语言选项改为简体中文；其它选项未修改。截图文件都来自当前这条审查路径。

1｜进入设置：可用。01、02。任务栏待机图标右键菜单确实有「Settings」，点击进入真实窗口。菜单项靠下，但不改控制菜单；先保留用户已熟悉的入口。
2｜显示/胶囊：能找到，但位置次要。03、04。正常宽度时，预览下四种材质解释并在左列通读，右列提供四选一。可以把说明改成只说当前选项，保留自动宽度与透明等真实默认；把位置和胶囊内容提到首屏。点菜单标题「胶囊」看不出入口涵盖显示位置，用「显示与布局」作入口，旧名继续能搜。
3｜歌词：有预览，第一页文字偏多。05。系统动画关了时顶部解释很长，逐字高亮设置仍为开。把系统状态和动作移到高亮那一行（已开启，但当前不生效）；高亮关闭或歌词不显示时不提示改系统动画。保留歌词开关、语言和预览；提供「来源与匹配」短入口，不把常用词源埋进高级。
4｜由搜索进入：有跨页跳转，欠直接。06、07。输入「字号」可从歌词页看见两个候选；回车确实到「胶囊内容」并展开，但开头是间距／宽松度／对齐，字号并未马上出现。复查正式版后确认：旧「胶囊内容」结果来自遗留别名，唯一真实项是「外观 › 媒体栏文字 › 媒体文字大小」。建议「字号／胶囊字号」直达同一滑杆，胶囊内容保留入口。滑杆 80%–125%、每步 5 个百分点；只更改任务栏静置时的标题、歌手、歌词字号。建议稿只改当页预览。
5｜无结果：不白屏。08。应用显示「没有找到匹配的设置」，Esc 关闭弹层。建议保留该行为，补清空操作；没有匹配或深链失效时，保留当前页与查询，取消无效结果引用并公告状态。Esc 从结果或清空按钮返回输入框。
6｜窄窗和折叠：结构还在，字的负担变大。09、10。实际缩到 720×496 时侧栏还在，歌词系统提示多换一行，首屏语言组未完整露出。保留侧栏与滚动；让右侧控件在空间不足时下移，文字不用挤成窄柱。04→07 已证实搜索能展开默认合上的「胶囊内容」；若 09b 现于证据包，那是手动折回同一组的补证。不要由未证实的可选步骤推断每个歌词折叠项均已测试。

方向：一版就够
1. 页名、组标题、选项名、短说明四层；主标题和开关用字重与间距分工，颜色只给选择、定位与需要用户动作的状态。
2. 留现有导航、设定键和值；改名仅是呈现。更换分组/排序前，以稳定 Page/Mode/Section/Row 标识保持旧深链与同义词，并给失效落点恢复路径。既有 #054 的许可证、桌面卡片→其他模式和隐藏封面作为独立回归基线，不改其修复。
3. 折叠只收纳低频项，不能变更配置默认值、依赖、当前选择、禁用规则或「恢复本页默认」。搜索命中低频子项时，展开正确的祖先，再定位。原型的米色皮肤只是背景，不代表主题提案或代码落地。
4. 互动建议稿只演示找、读与展开。原型用简中、图标与文本为演示内容；不等同 Spike4、不接入真实设置，不发布网页或候选包。

实施前核验清单
A. 真实启动、任务栏菜单／托盘菜单、默认设置、从显示进歌词；导航名称中英繁切换一致。
B. 「字号／位置／歌词来源／下句／开源许可／其他模式／隐藏封面」，逐个留截图：结果→正确父组→具体行；模式归属与错误恢复；Esc 与结果关闭不丢当前页。
C. 840×640、720×496，125%／175% DPI、英/繁体最长文案、Windows 高对比或动画关闭，文字、控件与焦点都看得见；任何样式不改实际设置值。
D. 真机键盘 Tab、Shift+Tab、Ctrl+F、方向键、Enter、Esc；屏幕阅读器播报标题、当前值、禁用原因、折叠状态、搜索选中与错误。键盘顺序、朗读、对比规范、真实使用难度尚未做完整验证。
E. 已有用户配置从正式版升级：主题、各模式宽度/材质、歌词显示语言/来源排序及关闭高级项后原值不变；首轮冷启动、无播放状态、低性能模式不新增耗时或后台状态。

'@ | Set-Content -LiteralPath (Join-Path $root 'design-audit.txt') -Encoding utf8
$chrome=@(
    (Join-Path $env:ProgramFiles 'Google\Chrome\Application\chrome.exe'),
    (Join-Path ([Environment]::GetEnvironmentVariable('ProgramFiles(x86)')) 'Microsoft\Edge\Application\msedge.exe')
) | Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
if(!$chrome) { throw 'A browser is required to verify and render the offline prototype.' }
$browserProfile=Join-Path $env:RUNNER_TEMP 'MelosSettingsPrototypeProfile'
$uri=[Uri]::new($htmlPath).AbsoluteUri
function RunBrowser([string]$tag,[string]$suffix,[string[]]$extra) {
    $stdout=Join-Path $env:RUNNER_TEMP ("settings-preview-" + $tag + ".stdout")
    $stderr=Join-Path $env:RUNNER_TEMP ("settings-preview-" + $tag + ".stderr")
    $argsList=@('--headless=new','--no-first-run','--disable-gpu','--disable-background-networking',
        ('--user-data-dir=' + $browserProfile + '-' + $tag),'--disable-extensions','--disable-component-update','--timeout=9000') + $extra + @($uri+$suffix)
    $p=Start-Process -FilePath $chrome -ArgumentList $argsList -RedirectStandardOutput $stdout -RedirectStandardError $stderr -PassThru
    if(!$p.WaitForExit(46000)) { Stop-Process -Id $p.Id -Force; if(Test-Path $stderr){Get-Content $stderr -Tail 15}; throw "Preview browser timed out for $tag." }
    if($p.ExitCode -ne 0) { Get-Content $stderr -Tail 12; throw "Preview browser exit $($p.ExitCode) for $tag." }
    $stdout
}
foreach($geometry in @('930,768','720,640')) {
    $out=RunBrowser ("qa-" + $geometry.Replace(',','-')) '?qa=1' @("--window-size=$geometry",'--dump-dom')
    $dom=Get-Content -LiteralPath $out -Raw
    $match=[regex]::Match($dom,'<div id="ci-audit" data-result="(pass|fail)">(.*?)</div>')
    if(!$match.Success -or $match.Groups[1].Value -ne 'pass') { throw "Prototype test $geometry did not pass: $($match.Value)" }
    $result="Prototype UI event checks at $geometry : $($match.Groups[2].Value)"
    Write-Host $result
    Add-Content -LiteralPath (Join-Path $root 'prototype-verification.txt') -Value $result -Encoding utf8
}
& (Join-Path $PSScriptRoot 'Test-SettingsDesignKeyboard.ps1') -Chrome $chrome -Uri $uri -EvidenceFolder $root
Add-Type -AssemblyName System.Drawing
foreach($shot in @(
    @{Tag='13-review-display';Suffix='?view=after';Geometry='930,768'},
    @{Tag='14-review-lyrics';Suffix='?page=lyrics';Geometry='930,768'},
    @{Tag='15-review-comparison';Suffix='?view=compare';Geometry='1740,780'},
    @{Tag='17-review-font-slider';Suffix='?page=appearance';Geometry='930,768'}
)) {
    $tmp=Join-Path $env:RUNNER_TEMP ($shot.Tag+'.png')
    RunBrowser $shot.Tag $shot.Suffix @(("--window-size="+$shot.Geometry),("--screenshot="+$tmp)) | Out-Null
    if(!(Test-Path -LiteralPath $tmp)) { throw "Preview screenshot missing: $($shot.Tag)" }
    $bitmap=[Drawing.Bitmap]::new($tmp)
    $jpg=Join-Path $root ($shot.Tag+'.jpg')
    try {
        $counts=[Collections.Generic.HashSet[int]]::new()
        for($y=0;$y -lt $bitmap.Height;$y+=8) { for($x=0;$x -lt $bitmap.Width;$x+=8) { [void]$counts.Add($bitmap.GetPixel($x,$y).ToArgb()) } }
        if($counts.Count -lt 20) { throw "Blank preview $($shot.Tag)." }
        $bitmap.Save($jpg,[Drawing.Imaging.ImageFormat]::Jpeg)
    } finally {$bitmap.Dispose()}
    $encoded=[Convert]::ToBase64String([IO.File]::ReadAllBytes($jpg))
    for($i=0;$i -lt $encoded.Length;$i+=5200) { Write-Host ('FRAME_' + $shot.Tag + ':' + $encoded.Substring($i,[Math]::Min(5200,$encoded.Length-$i))) }
}
