$ErrorActionPreference='Stop'
$root=Join-Path $env:RUNNER_TEMP 'settings-design-evidence'
$required=@(
    '04-capsule.jpg','05-lyrics.jpg','07-search-target.jpg','10-narrow-lyrics.jpg','16-native-media-text-size.jpg','04b-native-short-capsule.jpg'
)
foreach($name in $required) { if(!(Test-Path (Join-Path $root $name))) { throw "Cannot build before/after without the native screenshot $name" } }
$review=@'
<!doctype html>
<html lang="zh-CN">
<meta charset="utf-8">
<meta name="viewport" content="width=device-width, initial-scale=1">
<title>Melos 设置 · 前后对照</title>
<style>
:root{color-scheme:light;--surface:__NATIVE_BG__;--tile:__NATIVE_CARD__;--ink:#191919;--muted:#474747;--edge:#e3e3e3;--select:#e2e2e2;--font:"Segoe UI","Microsoft YaHei UI","Microsoft YaHei","PingFang SC",sans-serif}
*{box-sizing:border-box}body{margin:0;background:#f7f7f7;color:var(--ink);font:13px/1.48 var(--font);scrollbar-width:none}html{scrollbar-width:none}html::-webkit-scrollbar,body::-webkit-scrollbar{display:none}
button,input,select{font:inherit;color:inherit}button,a,summary,select{cursor:pointer}button{border:1px solid transparent;background:none}button:focus-visible,input:focus-visible,summary:focus-visible,select:focus-visible{outline:2px solid #585858;outline-offset:2px}
[hidden]{display:none!important}p,h1,h2,h3,figure{margin:0}.only-sr{position:absolute;width:1px;height:1px;clip-path:inset(50%);overflow:hidden;white-space:nowrap}
.reviewbar{max-width:1704px;margin:0 auto;min-height:51px;padding:8px 12px;display:flex;align-items:center;justify-content:space-between;gap:9px;flex-wrap:wrap}.reviewtitle{font-weight:650}.viewmenu{display:flex;flex-wrap:wrap;gap:4px}
.viewmenu button,.sourcecmp button{font-weight:550;padding:4px 7px;white-space:nowrap;border-radius:4px}.viewmenu button[aria-pressed=true],.sourcecmp button[aria-pressed=true]{background:#fff;border-color:#d2d2d2}
.board{max-width:1704px;margin:auto;padding:0;display:grid;justify-content:center;gap:16px}.board.compare{grid-template-columns:minmax(0,840px) minmax(0,840px)}.board:not(.compare){grid-template-columns:minmax(0,840px)}.pane{min-width:0}
.specimen-label{font:550 12px/1.55 var(--font);color:#555;margin:0 0 5px 4px}.frame{min-width:0;overflow:hidden}.specimen-head{min-height:33px;display:flex;align-items:center;justify-content:space-between;gap:5px;flex-wrap:wrap}.specimen-head .specimen-label{margin-bottom:0}.sourcecmp{min-height:26px;margin:0;display:flex;align-items:center;justify-content:flex-end;gap:4px;font-size:12px;flex-wrap:wrap}.beforeimg{width:100%;display:block}.beforetext,.outerfoot{color:#545454;font-size:12px}.beforetext{padding:5px 4px}.outerfoot{max-width:840px;margin:8px auto 12px;padding:0 4px}
.mock-window{position:relative;width:100%;height:640px;background:var(--surface);border-radius:11px}.appbar{height:58px;position:relative;display:block}.native-title{position:absolute;left:18px;top:12px;width:86px;height:36px}.native-window-buttons{position:absolute;right:17px;top:12px;width:118px;height:36px}
.approws{height:calc(100% - 58px);display:grid;grid-template-columns:186px minmax(0,1fr);min-height:0}
.rail{padding:4px 0 0 18px;min-width:0}.searchwrap{height:36px;width:152px;display:flex;gap:5px;align-items:center;border:1px solid #e3e3e3;border-radius:11px;padding:0 7px 0 10px;position:relative;background:#fafafa;z-index:4}.searchwrap input{min-width:0;width:100%;border:0;background:transparent;padding:0;color:#151515;outline:0}.searchwrap:focus-within{border-color:#959595}.searchwrap input::placeholder{color:#4c4c4c;opacity:1}.search-icon{display:block;width:15px;height:15px;flex:none}
.searchpanel{position:absolute;top:calc(100% + 5px);left:0;z-index:5;width:min(322px,calc(100vw - 34px));border:1px solid #d9d9d9;border-radius:9px;background:#fff;box-shadow:0 7px 20px #0002;padding:5px}.results{display:grid}.result{border-radius:5px;padding:7px 9px;display:grid;text-align:left}.result[aria-selected=true]{background:#ebebeb;border-color:#ddd}.result strong{font-weight:650}.result small{color:#4d4d4d;font-size:12px}.empty{padding:8px;color:#4d4d4d}.empty button{border:1px solid #dedede;display:block;padding:3px 8px;margin-top:8px;border-radius:4px;background:#fff}
.rail nav{margin-top:14px;display:grid;grid-template-rows:repeat(8,36px);gap:4px;width:152px;height:316px;background-size:152px 316px;background-repeat:no-repeat;background-image:url("data:image/png;base64,__RAIL_CAPSULE__")}
.rail nav[data-active=lyrics]{background-image:url("data:image/png;base64,__RAIL_LYRICS__")}.rail nav[data-active=appearance]{background-image:url("data:image/png;base64,__RAIL_APPEARANCE__")}
.rail nav>button,.rail .native-inert{height:36px;min-width:0;padding:0;border:0;border-radius:11px;text-align:left;position:relative}.rail nav>button:focus-visible{outline-offset:-2px}
.page{padding:4px 19px 22px 0;overflow-y:scroll;min-width:0}
.page::-webkit-scrollbar{width:19px}.page::-webkit-scrollbar-track{background:transparent;margin-top:19px;margin-bottom:3px}.page::-webkit-scrollbar-thumb{background:#838383;background-clip:content-box;border-radius:13px;border-inline:8px solid transparent}.page::-webkit-scrollbar-button{display:none}
.panel-entry{display:block;width:101px;height:34px;margin:0 0 9px}
.section,.group-card{background:var(--tile);border:0;border-radius:17px;margin:0 0 13px}
.section{padding:17px 18px 16px 19px}.section h2{font-size:14px;font-weight:650;line-height:1.4;margin:0 0 10px}
.preview{height:95px;display:flex;align-items:center;justify-content:space-between;gap:8px;padding:10px 18px;background:#e5e5e5;border-radius:13px;margin:0 0 8px;overflow:hidden}.preview small{color:var(--muted);font-size:12px}
.hero,.native-lyrics-preview{padding:0}.hero{height:112px;margin-bottom:10px}.hero img,.native-lyrics-preview img{display:block;width:100%;height:100%;object-fit:cover;object-position:center center}.hero img{object-fit:none}.native-lyrics-preview picture{width:100%;height:100%}
.row{display:grid;grid-template-columns:minmax(0,1fr) auto;gap:3px 12px;align-items:center;padding:9px 0;min-height:43px;scroll-margin-top:9px}.row>label,.row .name{font-weight:600;line-height:1.4}.row small,.detailtext{color:var(--muted);font-size:12px;line-height:1.48;grid-column:1/-1}
.rowassist{display:flex;flex-wrap:wrap;align-items:center;justify-content:space-between;gap:5px 12px;grid-column:1/-1}.size-control{display:flex;align-items:center;gap:8px}.size-control input{appearance:none;width:clamp(80px,16vw,146px);height:16px;margin:0;background:transparent}.size-control input::-webkit-slider-runnable-track{height:4px;border-radius:2px;background:linear-gradient(to right,#444 0%,#444 var(--progress,100%),#d2d2d2 var(--progress,100%),#d2d2d2 100%)}.size-control input::-webkit-slider-thumb{appearance:none;margin-top:-5px;width:6px;height:14px;border-radius:4px;border:1px solid #c8c8c8;background:#fff;box-shadow:0 1px 2px #0002}.size-control output{min-width:41px;text-align:right;font-variant-numeric:tabular-nums}.font-preview{margin:9px 0 0}
.choice{display:flex;align-items:center;gap:1px;border-radius:12px;padding:4px;background:#e4e4e4;white-space:nowrap}.choice label{position:relative}.choice input{position:absolute;opacity:0;width:0;margin:0}.choice span{min-width:80px;text-align:center;padding:4px 8px;display:block;border-radius:8px;cursor:pointer;color:#343434}.choice input:checked+span{background:#fff;color:#151515;box-shadow:0 1px 4px #0002}.choice input:focus-visible+span{outline:2px solid #555}
details{scroll-margin-top:6px}.group-card>details>summary{padding:13px 18px}
summary{display:grid;grid-template-columns:1fr auto;gap:2px 6px;align-items:center;list-style:none;padding:9px 0}summary::-webkit-details-marker{display:none}.summarytitle{font-weight:650}.summaryhint{display:inline-block;margin-top:3px;color:var(--muted);font-size:12px}.chev::before{content:"⌄";font:18px/1 Arial,sans-serif;color:#494949}details[open]>summary .chev::before{content:"⌃"}.subgroup{padding:0 18px 10px}.section .subgroup{padding:0}
.switch{appearance:none;width:36px;height:20px;border-radius:10px;border:1px solid #ababab;background:#d9d9d9;position:relative;margin:0;cursor:pointer}.switch::before{content:"";position:absolute;left:2px;top:2px;width:14px;height:14px;border-radius:50%;background:#fff}.switch:checked{background:#383838;border-color:#383838}.switch:checked::before{left:18px}
.quiet{border:1px solid #e1e1e1;border-radius:9px;padding:4px 9px;background:#fdfdfd;color:#262626;white-space:nowrap}.hint{color:var(--muted);font-size:12px}.is-target{background:#eee;outline:1px solid #c8c8c8;outline-offset:3px}
.appearance-theme{margin:0 0 13px}.appearance-theme img{display:block;width:100%;height:auto;border-radius:17px}.font-samples{display:grid;grid-template-columns:1fr 1fr;gap:11px;margin-top:10px}.font-sample{height:66px;display:flex;flex-direction:column;justify-content:space-between;padding:10px 12px;border-radius:12px;color:#efefef;background:#151618}.font-sample.light{background:#e9eaeb;color:#222}.font-sample small{font-size:11px}.plain-select{display:inline-block;padding:5px 9px;min-width:160px;background:#f9f9f9;border:1px solid #e3e3e3;border-radius:8px}.group-card .detailtext{padding:0 18px 12px}.section .detailtext{padding:0}
:root[data-short=true] .mock-window{height:496px}
@media(max-width:1695px){.board.compare{grid-template-columns:minmax(0,840px)}}
@media(min-width:1456px){.board.compare.short{grid-template-columns:repeat(2,minmax(0,720px))}}
@media(max-width:810px){.mock-window{height:496px}.page{padding-right:20px} .choice span{min-width:80px;padding-inline:7px}}
@media(max-width:590px){.approws{grid-template-columns:165px minmax(0,1fr)}.rail{padding-left:8px}.section,.group-card{border-radius:13px}.section{padding-inline:9px}.page{padding-right:5px}.choice{flex-wrap:wrap;white-space:normal}.choice span{min-width:0}.row{grid-template-columns:1fr}.row .switch{grid-row:1;grid-column:1;justify-self:end}.row:has(.switch)>label{margin-right:40px}.rowassist{grid-column:1}}
@media(max-width:430px){.hero{overflow-x:auto;justify-content:center}.hero img{min-width:190px}.reviewbar{padding-inline:6px}}
@media(max-height:585px){.mock-window{height:496px}}
</style>
<header class="reviewbar"><div class="reviewtitle">Melos 设置前后对照</div><div class="viewmenu" aria-label="对照方式"><button type="button" data-view="after">建议稿</button><button type="button" data-view="before">正式版截图</button><button type="button" data-view="compare">前后并排</button></div></header>
<main class="board" id="board">
<section id="beforePane" class="pane" hidden><header class="specimen-head"><div class="specimen-label">实拍 · 正式 V1.4.2 · 96 DPI</div>
<div class="sourcecmp"><button data-shot="capsule" aria-pressed="true">胶囊</button><button data-shot="lyrics" aria-pressed="false">歌词</button><button data-shot="search" aria-pressed="false">搜索落点</button><button data-shot="narrow" aria-pressed="false">窄窗歌词</button><button data-shot="shortcapsule" aria-pressed="false">窄窗胶囊</button><button data-shot="font" aria-pressed="false">字号</button></div></header>
<figure class="frame"><img class="beforeimg" id="beforeimg" src="data:image/jpeg;base64,__BEFORE_CAPSULE__" alt="正式发布版胶囊设置的 Windows 实拍"><figcaption id="beforetext" class="beforetext">840×640；材质的四种说明同时占据左列，常用位置与内容组排到第一屏底部。</figcaption></figure></section>
<section id="afterPane" class="pane"><header class="specimen-head"><div class="specimen-label">修订建议 · 原版侧栏与卡片</div></header>
<div class="frame mock-window" id="mock-window" aria-label="Melos 设置演示">
<header class="appbar"><img class="native-title" alt="设置" src="data:image/png;base64,__NATIVE_TITLE__"><img class="native-window-buttons" alt="" src="data:image/png;base64,__NATIVE_WINCTRL__"></header>
<div class="approws">
<aside class="rail">
<div class="searchwrap" id="searchwrap"><img class="search-icon" alt="" src="data:image/png;base64,__NATIVE_SEARCH_ICON__"><input id="query" type="text" role="combobox" aria-controls="resultlist" aria-autocomplete="list" aria-expanded="false" aria-label="搜索设置" placeholder="搜索设置"><div class="searchpanel" id="searchpanel" hidden><div class="results" id="resultlist" role="listbox" aria-label="搜索结果"></div><div class="empty" id="empty" hidden><span id="emptytext"></span><button id="clear" type="button">清空搜索</button></div></div></div>
<nav aria-label="设置分区" id="navigation" data-active="display"><button type="button" data-page="display" aria-current="page"><span class="only-sr">胶囊</span></button><button type="button" data-page="lyrics"><span class="only-sr">歌词</span></button><button type="button" data-page="appearance"><span class="only-sr">外观</span></button><div class="native-inert"><span class="only-sr">交互（非本次演示范围）</span></div><div class="native-inert"><span class="only-sr">媒体与通知（非本次演示范围）</span></div><div class="native-inert"><span class="only-sr">应用（非本次演示范围）</span></div><div class="native-inert"><span class="only-sr">关于与更新（非本次演示范围）</span></div><div class="native-inert"><span class="only-sr">请喝奶茶（非本次演示范围）</span></div></nav></aside>
<div class="page" id="page-display" aria-label="胶囊">
<img class="panel-entry" alt="面板设置，保留原入口" src="data:image/png;base64,__NATIVE_PANEL__">
<section class="section"><h2>任务栏胶囊</h2>
<div class="preview hero"><img id="capsule-hero" alt="正式版预览：沿着长街，带封面、歌名和频谱的任务栏胶囊" src="data:image/png;base64,__NATIVE_HERO__"></div>
<div class="row" id="width" tabindex="-1"><span class="name">宽度</span><div class="choice" role="group" aria-label="胶囊宽度"><label><input type="radio" name="width" value="auto" checked><span>自动宽度</span></label><label><input type="radio" name="width" value="fixed"><span>固定宽度</span></label></div></div>
<div class="row" id="material" tabindex="-1"><span class="name">胶囊材质</span><div class="choice" role="group" aria-label="胶囊材质" aria-describedby="materialhint"><label><input type="radio" name="material" value="clear" checked><span>全透明</span></label><label><input type="radio" name="material" value="matte"><span>哑光磨砂</span></label><label><input type="radio" name="material" value="album"><span>封面取色</span></label><label><input type="radio" name="material" value="solid"><span>纯色</span></label></div><small id="materialhint">不另外绘制底色，保留任务栏原有背景。</small></div></section>
<div class="group-card">
<details id="position" tabindex="-1"><summary><span><span class="summarytitle">位置</span><br><span class="summaryhint">显示器、位置锁定与偏移</span></span><span class="chev" aria-hidden="true"></span></summary><div class="subgroup"><p class="hint">保留现有显示器、任务栏停靠和偏移设置；演示不切换显示器。</p></div></details>
<details id="content"><summary><span><span class="summarytitle">胶囊内容</span><br><span class="summaryhint">组件、顺序、间距与对齐</span></span><span class="chev" aria-hidden="true"></span></summary><div class="subgroup"><div class="row"><span class="name">胶囊文字大小</span><button type="button" class="quiet" id="font-jump">去外观调整</button></div><div class="row" id="hidecover" tabindex="-1"><label for="hide-cover-value">隐藏专辑封面</label><input id="hide-cover-value" type="checkbox" class="switch" role="switch"></div></div></details>
<details><summary><span><span class="summarytitle">悬停控件</span><br><span class="summaryhint">鼠标移入时的快捷控件</span></span><span class="chev" aria-hidden="true"></span></summary><p class="detailtext">保留当前悬停控件。</p></details>
<details><summary><span><span class="summarytitle">展开播放器</span><br><span class="summaryhint">点击媒体栏时是否展开</span></span><span class="chev" aria-hidden="true"></span></summary><p class="detailtext">保留当前展开设置。</p></details>
</div>
<div class="group-card"><details><summary><span><span class="summarytitle">其他显示模式</span><br><span class="summaryhint">任务栏胶囊与独立桌面音乐卡片</span></span><span class="chev" aria-hidden="true"></span></summary><p class="detailtext">演示不切换显示模式。</p></details></div>
</div>
<div class="page" id="page-lyrics" hidden aria-label="歌词">
<section class="section"><h2 id="lyricshow" tabindex="-1">显示</h2>
<div class="preview native-lyrics-preview"><picture><source media="(max-width:810px)" srcset="data:image/png;base64,__NATIVE_LYRIC_SHORT_PREVIEW__"><img alt="正式版歌词预览，示例文字和播放进度" src="data:image/png;base64,__NATIVE_LYRIC_PREVIEW__"></picture></div>
<div class="row" id="showrow" tabindex="-1"><label for="showlyrics">显示歌词</label><input id="showlyrics" type="checkbox" class="switch" role="switch" checked><small>关闭后显示歌名和歌手。</small></div>
<div class="row" id="word" tabindex="-1"><label for="highlight">逐字高亮</label><input id="highlight" type="checkbox" class="switch" role="switch" checked aria-describedby="highlightstate"><div class="rowassist"><small id="highlightstate">已开启，但当前不生效。Windows 系统动画已关闭。</small><button type="button" class="quiet" id="winbtn">打开视觉效果设置</button></div></div>
<div class="row" id="language" tabindex="-1"><span class="name">歌词语言显示</span><div class="choice" role="group" aria-label="歌词语言显示"><label><input type="radio" name="language" value="bilingual" checked><span>双语</span></label><label><input type="radio" name="language" value="original"><span>仅原文</span></label><label><input type="radio" name="language" value="chinese"><span>优先中文</span></label></div></div>
<div class="row"><label for="dswitch">展开卡片 3D 歌词滚轮</label><input id="dswitch" class="switch" type="checkbox" role="switch" checked><small>关闭后平面滚动。</small></div>
<div class="row" id="nextline" tabindex="-1"><label for="nextswitch">任务栏胶囊下句预告</label><input id="nextswitch" class="switch" type="checkbox" role="switch" checked><small>胶囊足够宽时，显示下一句。</small></div>
</section>
<section class="section"><h2>歌词对齐</h2><div class="row"><div class="choice" role="group" aria-label="歌词对齐"><label><input type="radio" name="alignment" value="left" checked><span>靠左</span></label><label><input type="radio" name="alignment" value="center"><span>居中</span></label><label><input type="radio" name="alignment" value="right"><span>靠右</span></label></div></div></section>
<section class="section"><h2 id="sources" tabindex="-1">歌词来源</h2><p class="hint">沿用原版词源顺序和匹配设置。</p></section>
</div>
<div class="page" id="page-appearance" hidden aria-label="外观">
<figure class="appearance-theme"><img alt="正式版的三个主题选项：跟随系统、浅色、深色" src="data:image/png;base64,__NATIVE_THEME_CARD__"></figure>
<section class="section"><h2>媒体栏文字</h2>
<div class="row"><span class="name">文字颜色</span><span class="plain-select">自动（根据背景）</span><small>按任务栏背景选择深色或浅色文字。</small></div>
<div class="row" id="globalfont" tabindex="-1"><label for="font-size-value">媒体文字大小</label><div class="size-control"><input type="range" id="font-size-value" data-target-focus min="80" max="125" step="5" value="125" aria-describedby="scope-font"><output id="font-value-readout" for="font-size-value">125%</output></div><small id="scope-font">按百分比缩放任务栏胶囊静置时的标题、歌手与歌词（80%–125%）。</small></div>
<div class="font-samples" aria-label="字号预览，仅演示"><div class="font-sample"><span id="font-sample">Melos</span><small>深色壁纸</small></div><div class="font-sample light"><span id="font-sample-light">Melos</span><small>浅色壁纸</small></div></div>
</section>
<div class="group-card"><details><summary><span class="summarytitle">字体</span><span class="chev" aria-hidden="true"></span></summary><p class="detailtext">保留现有设定。</p></details></div>
<div class="group-card"><details><summary><span class="summarytitle">颜色、材质与动效</span><span class="chev" aria-hidden="true"></span></summary><p class="detailtext">保留现有设定。</p></details></div>
</div>
</div></div>
<p class="only-sr" id="live" role="status" aria-live="polite"></p>
</section>
</main>
<footer class="outerfoot">仅演示胶囊、歌词与外观的改动；不会写入 Melos 配置或打开系统设置。</footer>
<script>
const el=id=>document.getElementById(id);
const by=(sel,root=document)=>Array.from(root.querySelectorAll(sel));
const $query=el('query'),$panel=el('searchpanel'),$list=el('resultlist'),$empty=el('empty');
const shots={
 capsule:{src:"data:image/jpeg;base64,__BEFORE_CAPSULE__",text:"840×640；材质的四种说明同时占据左列，常用位置与内容组排到第一屏底部。"},
 lyrics:{src:"data:image/jpeg;base64,__BEFORE_LYRICS__",text:"840×640；系统限制已提示，但开关的「设定已开」和「当前有效」没有就地分开。"},
 search:{src:"data:image/jpeg;base64,__BEFORE_SEARCH__",text:"字号命中胶囊内容后可自动展开，但落点先出现间距、对齐等其他控件。"},
 narrow:{src:"data:image/jpeg;base64,__BEFORE_NARROW__",text:"720×496；系统提示多换一行，首屏只露出语言设置的开头。"},
 font:{src:"data:image/jpeg;base64,__BEFORE_FONT__",text:"正式版只有这一处「媒体文字大小」，滑杆读取 125%，范围 80%–125%。"},
 shortcapsule:{src:"data:image/jpeg;base64,__BEFORE_SHORT_CAPSULE__",text:"真实 720×496；大预览保留原位，下面的材质说明在左列换行。"}
};
function showView(name){const cmp=name==='compare';el('beforePane').hidden=name==='after';el('afterPane').hidden=name==='before';el('board').classList.toggle('compare',cmp);
 by('[data-view]').forEach(b=>b.setAttribute('aria-pressed',String(b.dataset.view===name)));}
by('[data-view]').forEach(b=>b.addEventListener('click',()=>showView(b.dataset.view)));
by('[data-shot]').forEach(b=>b.addEventListener('click',()=>{const shot=shots[b.dataset.shot];el('beforeimg').src=shot.src;el('beforetext').textContent=shot.text;
 by('[data-shot]').forEach(x=>x.setAttribute('aria-pressed',String(x===b)));}));
const index=[
 ['媒体文字大小','外观 › 媒体栏文字','appearance','globalfont','字号 字級 字体大小 字體大小 font size 缩放 文字大小 胶囊字号 膠囊字級 胶囊 膠囊 任务栏胶囊字号'],
 ['宽度','胶囊 › 任务栏胶囊','display','width','自动宽度 固定宽度 width 胶囊 膠囊'],
 ['胶囊材质','胶囊 › 任务栏胶囊','display','material','透明 哑光 磨砂 封面 纯色 透明度 material 胶囊 膠囊'],
 ['任务栏位置','胶囊 › 位置','display','position','胶囊位置 膠囊位置 工作列膠囊位置 屏幕 停靠 显示器 dock position 边缘偏移'],
 ['歌词语言显示','歌词 › 显示','lyrics','language','语言 双语 原文 繁体 language bilingual'],
 ['逐字高亮','歌词 › 显示','lyrics','word','逐字 实时歌词 karaoke 显示 歌詞'],
 ['任务栏胶囊下句预告','歌词 › 显示','lyrics','nextline','下一句 下一行 双行 歌詞 翻译 preview'],
 ['歌词来源','歌词 › 歌词来源','lyrics','sources','来源 詞源 词源 歌詞 來源 source match 平台 获取'],
 ['隐藏专辑封面','胶囊 › 胶囊内容','display','hidecover','隐藏封面 隱藏封面 hide artwork'],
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
 el('navigation').dataset.active=page;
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
 $font.style.setProperty('--progress',((Number($font.value)-80)/45*100)+'%');
 const size=(13*Number($font.value)/100)+'px';
 el('font-sample').style.fontSize=el('font-sample-light').style.fontSize=size;
}
$font.addEventListener('input',updateFont);updateFont();
const params=new URLSearchParams(location.search);
if(params.get('window')==='short'){document.documentElement.dataset.short='true';el('board').classList.add('short');}
if(params.has('base')){const choice=by('[data-shot]').find(b=>b.dataset.shot===params.get('base'));if(choice)choice.click();}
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
 input('下一句');el('hit-0').click();assert(!el('page-lyrics').hidden&&document.activeElement===el('nextline'),'原版显示卡中的下一句能直接定位');
 showPage('display');el('content').open=false;
 input('隐藏封面');el('hit-0').click();assert(el('content').open&&document.activeElement===el('hidecover'),'折叠的原版胶囊内容可由搜索展开');
 showPage('display');const matte=by('input[name="material"]').find(x=>x.value==='matte');matte.click();
 assert(el('materialhint').textContent===material.matte,'材质帮助随当前选择');
 const clearMaterial=document.querySelector('[name="material"][value="clear"]');clearMaterial.click();
 assert(el('materialhint').textContent==='不另外绘制底色，保留任务栏原有背景。','透明只解释底色，不承诺第三方兼容');
 showView('compare');assert(!el('beforePane').hidden&&!el('afterPane').hidden,'对照可切换');
 showView('after');assert(document.documentElement.scrollWidth<=innerWidth,'页面无水平溢出');
 showPage('display');assert(el('navigation').dataset.active==='display'&&el('navigation').childElementCount===8&&Math.round(el('navigation').getBoundingClientRect().width)===152,'原版导航保持八项、宽度和当前项');
 const hero=el('capsule-hero');assert(Math.round(hero.getBoundingClientRect().height)===112&&getComputedStyle(hero).objectFit==='none','完整胶囊预览保留 112 高，窄窗不压缩胶囊');
 assert(by('.section,.group-card',el('page-display')).length===3&&by('.section,.group-card',el('page-display')).every(n=>getComputedStyle(n).borderTopWidth==='0px'&&parseInt(getComputedStyle(n).borderTopLeftRadius,10)>=13),'保留原版圆角分块，不画横分割线');
 const out=document.createElement('div');out.id='ci-audit';out.dataset.result=checks.every(x=>x.ok)?'pass':'fail';out.textContent=JSON.stringify(checks);document.body.append(out);
}
</script>
</html>
'@
for($i=0;$i -lt $required.Count;$i++) {
    $token=@('__BEFORE_CAPSULE__','__BEFORE_LYRICS__','__BEFORE_SEARCH__','__BEFORE_NARROW__','__BEFORE_FONT__','__BEFORE_SHORT_CAPSULE__')[$i]
    $b64=[Convert]::ToBase64String([IO.File]::ReadAllBytes((Join-Path $root $required[$i])))
    $review=$review.Replace($token,$b64)
}
# Use real release pixels for navigation, its states and large previews; no icon redraws.
Add-Type -AssemblyName System.Drawing
function CropNative([string]$shot,[int]$x,[int]$y,[int]$w,[int]$h) {
    $source=[Drawing.Bitmap]::new((Join-Path $root $shot))
    $rect=[Drawing.Rectangle]::new($x,$y,$w,$h)
    $bounds=[Drawing.Rectangle]::new(0,0,$source.Width,$source.Height)
    if(!$bounds.Contains($rect)) {
        $source.Dispose();throw "Reference crop out of bounds: $shot $rect"
    }
    $surface=$null;$ms=[IO.MemoryStream]::new()
    try {
        $surface=$source.Clone($rect,[Drawing.Imaging.PixelFormat]::Format32bppArgb)
        $surface.Save($ms,[Drawing.Imaging.ImageFormat]::Png)
        [Convert]::ToBase64String($ms.ToArray())
    } finally { if($surface){$surface.Dispose()};$source.Dispose();$ms.Dispose() }
}
$cuts=@(
    @('__NATIVE_TITLE__','04-capsule.jpg',18,12,86,36),
    @('__NATIVE_WINCTRL__','04-capsule.jpg',705,12,118,36),
    @('__NATIVE_SEARCH_ICON__','04-capsule.jpg',29,74,15,15),
    @('__NATIVE_PANEL__','04-capsule.jpg',185,62,102,34),
    @('__RAIL_CAPSULE__','04-capsule.jpg',18,112,152,316),
    @('__RAIL_LYRICS__','05-lyrics.jpg',18,112,152,316),
    @('__RAIL_APPEARANCE__','16-native-media-text-size.jpg',18,112,152,316),
    @('__NATIVE_HERO__','04-capsule.jpg',205,152,578,112),
    @('__NATIVE_LYRIC_PREVIEW__','05-lyrics.jpg',205,202,578,95),
    @('__NATIVE_LYRIC_SHORT_PREVIEW__','10-narrow-lyrics.jpg',205,220,458,96),
    @('__NATIVE_THEME_CARD__','16-native-media-text-size.jpg',186,62,616,188)
)
foreach($cut in $cuts) {
    $review=$review.Replace($cut[0],(CropNative $cut[1] $cut[2] $cut[3] $cut[4] $cut[5]))
}
$original=[Drawing.Bitmap]::new((Join-Path $root $required[0]))
try{
    foreach($reference in @(@('__NATIVE_BG__',14,517),@('__NATIVE_CARD__',241,278))) {
        $pixel=$original.GetPixel($reference[1],$reference[2])
        $color='#{0:x2}{1:x2}{2:x2}' -f $pixel.R,$pixel.G,$pixel.B
        $review=$review.Replace($reference[0],$color)
    }
} finally {$original.Dispose()}
if($review -match '__NATIVE_[A-Z_]+__|__RAIL_[A-Z_]+__|__BEFORE_[A-Z_]+__'){throw 'Unresolved release image or color token.'}
$htmlPath=Join-Path $root 'Melos-settings-review.html'
$review | Set-Content -LiteralPath $htmlPath -Encoding utf8
@'
Melos 设置面板审查 · 2026-12-09 · 正式 V1.4.2
只看设置、侧栏、搜索和分组。目标：第一次打开能知道在哪改任务栏外观与歌词，使用搜索能直接看到命中的选项。未修改应用。

先锁定 V1.4.2 的设计语言（03/04/05/16、09b/10）
• 黑白灰底：浅灰窗口与白色组卡区隔，主次靠字重和留白，不替换主题、标题栏或加彩色状态。
• 侧栏：左上搜索、原图标加原名称、淡灰选中块、八个入口的 36 高/40 间距节奏原样；原图尺寸直接用在建议稿。
• 大预览：真实胶囊约 578×112 的舞台，歌名、封面和频谱组成一体；不压低高度或做成微缩。歌词预览和外观的深浅示例仍保留。
• 圆角组卡：任务栏胶囊一张、位置/内容等一张、其他显示模式另张。沿用这个段落节奏，仅去掉组内淡横线，用上下留白让行自然区分。
• 行对齐：左名称及必要说明，右侧分段按钮、开关或滑杆。窄窗保持左栏和右侧滚动，不牺牲预览。

实拍环境
固定官方产品包 SHA-256 5a702d404d0a52b92c833f502c80c3fa4452a7b2ba741b3e1ad749b3dc0f5bc1（正式 V1.4.2 同包）；Windows Server 2025 10.0.26100，单屏 1024×768，96 DPI，干净设置。先实拍英语，再通过应用内语言选项改为简体中文；其它选项未修改。截图文件都来自当前这条审查路径。

1｜进入设置：可用。01、02。任务栏待机图标右键菜单确实有「Settings」，点击进入真实窗口。菜单项靠下，但不改控制菜单；先保留用户已熟悉的入口。
2｜胶囊。03、04 宽窗中同一行同时列四种材质说明，中文已占四行、英语更多。改为只解释当前选项；不动原名、控件、默认值、位置或胶囊内容次序；原版 578×112 预览保留。
3｜歌词：有预览，第一页文字偏多。05。系统动画关了时顶部解释很长，逐字高亮设置仍为开。把系统状态和动作移到高亮那一行（已开启，但当前不生效）；高亮关闭或歌词不显示时不提示改系统动画。保留歌词开关、语言、3D 滚轮、下句与大预览；「歌词来源」仍是原有独立组卡。
4｜由搜索进入：有跨页跳转，欠直接。06、07。输入「字号」可从歌词页看见两个候选；回车确实到「胶囊内容」并展开，但开头是间距／宽松度／对齐，字号并未马上出现。复查正式版后确认：旧「胶囊内容」结果来自遗留别名，唯一真实项是「外观 › 媒体栏文字 › 媒体文字大小」。建议「字号／胶囊字号」直达同一滑杆，胶囊内容保留入口。滑杆 80%–125%、每步 5 个百分点；只更改任务栏静置时的标题、歌手、歌词字号。建议稿只改当页预览。
5｜无结果：不白屏。08。应用显示「没有找到匹配的设置」，Esc 关闭弹层。建议保留该行为，补清空操作；没有匹配或深链失效时，保留当前页与查询，取消无效结果引用并公告状态。Esc 从结果或清空按钮返回输入框。
6｜窄窗和折叠：结构还在，字的负担变大。09、10。实际缩到 720×496 时侧栏还在，歌词系统提示多换一行，首屏语言组未完整露出。保留侧栏与滚动；让右侧控件在空间不足时下移，文字不用挤成窄柱。04→07 已证实搜索能展开默认合上的「胶囊内容」；若 09b 现于证据包，那是手动折回同一组的补证。不要由未证实的可选步骤推断每个歌词折叠项均已测试。

修订：留住原版，只改信息的拥挤与入口
1. 保留八项侧栏、搜索位置、图标和选中样式。保持现有卡片、控件与默认值；不改名称、不重分组、不使用横分割线。
2. 原版胶囊及歌词预览直接取自同版实照，不缩成一条；外观继续保留系统/浅色/深色方案预览和深浅壁纸示例。窄窗保留大预览高度，允许滚动。
3. 压缩当前材质说明，保留选项。逐字高亮的无效原因放在原开关下面，不另开警告卡；不宣称任意第三方工具兼容。
4. 字号同义词直达真实控件，失效时留在当前页。原版折叠、选项依赖、保存键、默认值均不变。独立 #054 / Spike4 不做变更。
5. 只有胶囊、歌词和外观的有限交互可试，调整字号仅更新示例；未接真实配置、未改或发布产品。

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
Add-Type -AssemblyName System.Drawing
foreach($shot in @(
    @{Tag='13-review-display';Suffix='?view=after';Geometry='930,768'},
    @{Tag='14-review-lyrics';Suffix='?page=lyrics';Geometry='930,768'},
    @{Tag='15-review-comparison';Suffix='?view=compare';Geometry='1740,780'},
    @{Tag='17-review-font-slider';Suffix='?page=appearance';Geometry='930,768'},
    @{Tag='18-review-short-capsule';Suffix='?window=short';Geometry='720,640'},
    @{Tag='19-review-short-lyrics';Suffix='?window=short&page=lyrics';Geometry='720,640'},
    @{Tag='20-review-short-comparison';Suffix='?view=compare&window=short&base=shortcapsule';Geometry='1470,640'}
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
& (Join-Path $PSScriptRoot 'Test-SettingsDesignKeyboard.ps1') -Chrome $chrome -Uri $uri -EvidenceFolder $root
