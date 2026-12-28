(() => {
  'use strict';

  // 29 stages split into 22 dynamic and 7 curated backgrounds.
  // - Kept 21 cohesive official GradFlow 0.4.0 presets from Mercury AI Assistant
  //   (Pruned `electric` for glaring washed-out white bottom half & `mercury` for harsh full-bleed white diagonal band;
  //    upgraded `borealis` to sculpted vertical-curtain Aurora & refined `twilight` bottom glow + `newsprint` clearing.)
  // - Preserved the 6 handoff originals and added Sea to the curated collection.

  function classifyBilingualScript(text) {
    if (!text) return 'latin';
    const cjkMatches = text.match(/[\p{Script=Han}\p{Script=Hiragana}\p{Script=Katakana}\p{Script=Hangul}]/gu);
    const latinMatches = text.match(/[\p{Script=Latin}]/gu);
    const cjkCount = cjkMatches ? cjkMatches.length : 0;
    const latinCount = latinMatches ? latinMatches.length : 0;
    return cjkCount > 0 && cjkCount * 2 >= latinCount ? 'cjk' : 'latin';
  }

  const FONT_STACKS = {
    kai: '"Georgia","Cambria","KaiTi","STKaiti","Kaiti SC","Noto Serif SC","SimSun",serif',
    serif: '"Georgia","Cambria","Noto Serif SC","Source Han Serif SC","Songti SC","SimSun",serif',
    sans: '"Inter","SF Pro Display","Segoe UI Variable Display","Segoe UI Variable Text","Segoe UI","Noto Sans SC","Microsoft YaHei UI",sans-serif',
    star: '"Inter","SF Pro Display","Segoe UI Variable Display","Segoe UI Variable Text","Segoe UI","Noto Sans SC","Microsoft YaHei UI",sans-serif',
  };

  const TEXTURE_NAMES = {
    silk: '丝绸',
    animated: '流体',
    wave: '波浪',
    smoke: '烟雾',
    mesh: '网格',
    aurora: '极光',
    eclipse: '日蚀',
    caustics: '水纹',
    nebula: '星云',
    rays: '光束',
    topo: '等高线',
    glass: '玻璃',
    billow: '烟雾',
    fold: '折面',
    halftone: '网点',
    prism: '棱镜',
    dunes: '沙丘',
    horizon: '地平线',
    fog: '薄雾',
    stardust: '星尘',
    fiber: '银纤',
    cover: '流体',
  };

  // Official GradFlow 0.4.0 preset parameters from Mercury AI Assistant
  const GRADFLOW_PRESETS = {
    cyber:     { color1: { r: 20, g: 70, b: 230 },   color2: { r: 4, g: 8, b: 30 },     color3: { r: 110, g: 220, b: 255 }, speed: 0.9,  scale: 2.0, type: 'silk',     noise: 0.20 },
    cosmic:    { color1: { r: 70, g: 50, b: 220 },   color2: { r: 160, g: 150, b: 255 }, color3: { r: 6, g: 6, b: 28 },      speed: 0.4,  scale: 1.2, type: 'silk',     noise: 0.10 },
    matrix:    { color1: { r: 4, g: 44, b: 48 },     color2: { r: 2, g: 8, b: 14 },     color3: { r: 40, g: 230, b: 180 },  speed: 0.8,  scale: 1.0, type: 'silk',     noise: 0.12 },
    plasma:    { color1: { r: 255, g: 80, b: 20 },   color2: { r: 40, g: 4, b: 10 },    color3: { r: 255, g: 190, b: 90 },  speed: 0.6,  scale: 1.2, type: 'silk',     noise: 0.18 },
    neon:      { color1: { r: 255, g: 90, b: 20 },   color2: { r: 8, g: 10, b: 30 },    color3: { r: 30, g: 90, b: 255 },   speed: 0.6,  scale: 1.6, type: 'animated', noise: 0.18 },
    inferno:   { color1: { r: 10, g: 16, b: 60 },    color2: { r: 255, g: 110, b: 30 }, color3: { r: 255, g: 225, b: 180 }, speed: 0.9,  scale: 1.1, type: 'wave',     noise: 0.20 },
    mystic:    { color1: { r: 170, g: 170, b: 255 }, color2: { r: 6, g: 6, b: 30 },     color3: { r: 40, g: 40, b: 160 },   speed: 0.7,  scale: 1.8, type: 'smoke',    noise: 0.16 },
    mono:      { color1: { r: 235, g: 235, b: 235 }, color2: { r: 10, g: 10, b: 10 },   color3: { r: 120, g: 120, b: 120 }, speed: 0.5,  scale: 1.4, type: 'smoke',    noise: 0.18 },
    dream:     { color1: { r: 110, g: 165, b: 255 }, color2: { r: 255, g: 200, b: 160 }, color3: { r: 240, g: 238, b: 255 }, speed: 0.5,  scale: 1.0, type: 'mesh',     noise: 0.06 },
    borealis:  { color1: { r: 60, g: 220, b: 200 },  color2: { r: 4, g: 8, b: 30 },     color3: { r: 70, g: 110, b: 255 },  speed: 0.5,  scale: 1.2, type: 'aurora',   noise: 0.07 },
    magma:     { color1: { r: 255, g: 90, b: 20 },   color2: { r: 8, g: 10, b: 36 },    color3: { r: 255, g: 225, b: 170 }, speed: 0.6,  scale: 1.2, type: 'eclipse',  noise: 0.14 },
    lagoon:    { color1: { r: 20, g: 150, b: 190 },  color2: { r: 4, g: 40, b: 80 },    color3: { r: 190, g: 255, b: 245 }, speed: 0.6,  scale: 1.0, type: 'caustics', noise: 0.08 },
    andromeda: { color1: { r: 50, g: 70, b: 230 },   color2: { r: 6, g: 6, b: 24 },     color3: { r: 255, g: 140, b: 70 },  speed: 0.5,  scale: 1.0, type: 'nebula',   noise: 0.10 },
    cathedral: { color1: { r: 255, g: 150, b: 60 },  color2: { r: 8, g: 12, b: 40 },    color3: { r: 255, g: 236, b: 200 }, speed: 0.6,  scale: 1.0, type: 'rays',     noise: 0.12 },
    atlas:     { color1: { r: 24, g: 70, b: 190 },   color2: { r: 8, g: 20, b: 64 },    color3: { r: 255, g: 170, b: 90 },  speed: 0.5,  scale: 1.0, type: 'topo',     noise: 0.06 },
    reeded:    { color1: { r: 31, g: 75, b: 255 },    color2: { r: 5, g: 8, b: 23 },     color3: { r: 237, g: 242, b: 255 }, speed: 1.0,  scale: 1.0, type: 'glass',    noise: 0 },
    icecloud:  { color1: { r: 31, g: 75, b: 255 },    color2: { r: 5, g: 8, b: 23 },     color3: { r: 237, g: 242, b: 255 }, speed: 1.0,  scale: 1.0, type: 'billow',   noise: 0 },
    maelstrom: { color1: { r: 30, g: 60, b: 200 },   color2: { r: 6, g: 8, b: 30 },     color3: { r: 150, g: 215, b: 255 }, speed: 0.5,  scale: 1.0, type: 'fold',     noise: 0.12 },
    newsprint: { color1: { r: 16, g: 24, b: 64 },    color2: { r: 243, g: 236, b: 222 }, color3: { r: 240, g: 80, b: 30 },  speed: 0.6,  scale: 1.0, type: 'halftone', noise: 0.00 },
    spectrum:  { color1: { r: 255, g: 90, b: 30 },   color2: { r: 40, g: 90, b: 255 },  color3: { r: 120, g: 210, b: 255 }, speed: 0.5,  scale: 1.0, type: 'prism',    noise: 0.10 },
    sahara:    { color1: { r: 244, g: 132, b: 62 },  color2: { r: 26, g: 16, b: 50 },   color3: { r: 255, g: 226, b: 176 }, speed: 0.6,  scale: 1.0, type: 'dunes',    noise: 0.14 },
    twilight:  { color1: { r: 91, g: 61, b: 245 },   color2: { r: 5, g: 4, b: 14 },     color3: { r: 244, g: 236, b: 255 }, speed: 0.5,  scale: 1.0, type: 'horizon',  noise: 0.12 },
    amber:     { color1: { r: 224, g: 85, b: 23 },   color2: { r: 43, g: 9, b: 17 },    color3: { r: 255, g: 192, b: 97 },  speed: 0.48, scale: 1.2, type: 'caustics', noise: 0.10 },
  };

  const INK_ENGINES = [
    { id: 'auto',     label: '景字共鸣', desc: '随场景选择字材与笔画进退场动效' },
    { id: 'stardust', label: '星尘粒子', desc: '粒子散开，再聚成下一句' },
    { id: 'silk',     label: '织绸流韵', desc: '丝缎微纹随绸浪收束并映出实时流光' },
    { id: 'mist',     label: '雾凝烟散', desc: '多层气韵原位凝实，退场化作柔雾远去' },
    { id: 'prism',    label: '折光玻璃', desc: '长虹棱柱、折面与水纹焦散实时嵌字' },
    { id: 'curtain',  label: '光帘垂瀑', desc: '极光竖丝垂落与天穹射线光沿字顶流淌' },
    { id: 'corona',   label: '蚀环等高', desc: '黑曜日蚀金弧旋转与海图等高铜纹蚀刻' },
    { id: 'press',    label: '活版网点', desc: '30° 旋转半调墨点晕染成铅印宋体' },
    { id: 'fiber',    label: '银纤织缕', desc: '斜向银色微纤织字与拉丝退场' },
  ];

  const rgbCss = ({ r, g, b }) => `rgb(${r} ${g} ${b})`;
  const swatchFromPreset = (p) => [rgbCss(p.color1), rgbCss(p.color2), rgbCss(p.color3)];

  function gfStage(id, name, extra) {
    const preset = GRADFLOW_PRESETS[id];
    return {
      id,
      name,
      en: id,
      group: extra.group || 'assistant',
      engine: 'gradflow',
      gradflowPreset: id,
      texture: TEXTURE_NAMES[preset.type] || preset.type,
      shaderType: preset.type,
      swatch: swatchFromPreset(preset),
      accent: extra.accent || rgbCss(preset.color3),
      polarity: extra.polarity || 'dark',
      inkStyle: extra.inkStyle,
      inkVariant: extra.inkVariant || preset.type,
      softFocus: extra.softFocus ?? 0,
      pocketStrength: extra.pocketStrength ?? 0.16,
      pocketTint: extra.pocketTint || [0.04, 0.05, 0.08],
      refractAlpha: extra.refractAlpha ?? 0.18,
      ink: extra.ink,
      type: extra.type || ['sans', 640, 0.082, 0.098, 0.492],
      poster: extra.poster,
      note: extra.note || '',
    };
  }

  const STAGES = [
    // Animated backgrounds. Timeline order is shared with the gallery atlas.
    gfStage('cyber', '赛博蓝绸', {
      inkStyle: 'silk', inkVariant: 'silk', softFocus: 10, pocketStrength: 0.15, refractAlpha: 0.22,
      accent: '#6edcff',
      ink: { stops: ['#eef3f8', '#d7e0ea', '#b6c4d4'], dust: ['#b8c6d4', '#cdd9e4', '#dee7f0', '#ebf2f8', '#f5f9fc', '#9dd4ec'], shadow: 'rgba(4,10,28,.66)', rim: '#cfefff', etch: 'rgba(6,16,44,.52)' },
      type: ['sans', 620, 0.082, 0.098, 0.492],
      note: '丝缎微纹笔画顺蓝绸收束，映出实时冷光',
    }),
    gfStage('cosmic', '宇宙靛绸', {
      inkStyle: 'silk', inkVariant: 'silk', softFocus: 10, pocketStrength: 0.22, refractAlpha: 0.20,
      accent: '#a096ff',
      ink: { stops: ['#f2f1f8', '#dcdbe8', '#bab8ce'], dust: ['#b9b8d1', '#cecde2', '#dfdef0', '#ecebf6', '#f6f5fc', '#c7bfff'], shadow: 'rgba(10,8,34,.70)', rim: '#e0daff', etch: 'rgba(16,12,48,.52)' },
      type: ['serif', 600, 0.092, 0.099, 0.492],
      note: '深靛紫绸起伏，银灰宋体沿绸纹舒展',
    }),
    gfStage('matrix', '幽青矩阵', {
      inkStyle: 'silk', inkVariant: 'silk', softFocus: 8, pocketStrength: 0.15, refractAlpha: 0.20,
      accent: '#28e6b4',
      ink: { stops: ['#edf3f1', '#d3dfdc', '#afc1bc'], dust: ['#a9c2bc', '#c2d6d1', '#d8e6e2', '#e8f1ee', '#f3f8f6', '#8ce0c8'], shadow: 'rgba(2,14,18,.72)', rim: '#b4f5df', etch: 'rgba(3,20,24,.56)' },
      type: ['sans', 620, 0.088, 0.097, 0.492],
      note: '翡翠幽青缎流，玉灰笔画微映青丝光泽',
    }),
    gfStage('plasma', '炽焰流绸', {
      inkStyle: 'silk', inkVariant: 'silk', softFocus: 10, pocketStrength: 0.24, refractAlpha: 0.22,
      accent: '#ffbe5a',
      ink: { stops: ['#f6f0e8', '#e3d9cc', '#c6b9a6'], dust: ['#cbb7a2', '#dccbba', '#eae0d4', '#f2ebe1', '#f9f4ed', '#f0c48a'], shadow: 'rgba(34,6,8,.76)', rim: '#ffe0b3', etch: 'rgba(42,10,12,.58)' },
      type: ['serif', 640, 0.085, 0.099, 0.491],
      note: '金红炽绸流动，暖灰宋体内映火焰缎辉',
    }),
    gfStage('neon', '霓虹夜流', {
      inkStyle: 'silk', inkVariant: 'neon', softFocus: 10, pocketStrength: 0.20, refractAlpha: 0.20,
      accent: '#ff7442',
      ink: { stops: ['#f3f0ee', '#dcd8d6', '#bcb7ba'], dust: ['#bab5bc', '#cfcace', '#e1dde0', '#eeeaea', '#f7f5f6', '#e6b29c'], shadow: 'rgba(9,10,32,.74)', rim: '#ffd4be', rimB: '#8cb8ff', etch: 'rgba(10,10,30,.58)' },
      type: ['sans', 640, 0.082, 0.098, 0.492],
      note: '左橙右蓝双极夜流，字缘分映冷暖双光',
    }),
    gfStage('inferno', '熔炎潮浪', {
      polarity: 'bright', inkStyle: 'silk', inkVariant: 'wave', softFocus: 8, pocketStrength: 0.28,
      pocketTint: [0.09, 0.06, 0.14], refractAlpha: 0.22, accent: '#ff8a3d',
      ink: { stops: ['#faf5ee', '#eae0d2', '#d2c2ad'], dust: ['#cfbaa4', '#e0d0be', '#ede2d5', '#f5ede2', '#fcf8f2', '#f4c48e'], shadow: 'rgba(24,10,22,.82)', rim: '#ffe8c8', etch: 'rgba(30,12,24,.64)' },
      type: ['serif', 660, 0.08, 0.099, 0.492],
      note: '斜向三叠熔浪，宋体随浪峰起伏映暖边',
    }),
    gfStage('mystic', '秘境紫烟', {
      inkStyle: 'mist', inkVariant: 'smoke', softFocus: 10, pocketStrength: 0.16,
      accent: '#aaaaff',
      ink: { stops: ['#f0eff8', '#d8d7e6', '#b7b6cc'], dust: ['#b5b4cf', '#cbc9e0', '#deddef', '#ecebf6', '#f6f5fc', '#c7c6f7'], shadow: 'rgba(8,7,32,.68)', rim: '#dcdbff' },
      type: ['serif', 600, 0.098, 0.098, 0.492],
      note: '十阶紫烟旋流，宋体自烟云凝实再轻散',
    }),
    gfStage('mono', '墨韵素烟', {
      inkStyle: 'mist', inkVariant: 'mono', softFocus: 8, pocketStrength: 0.24,
      pocketTint: [0.05, 0.05, 0.06], accent: '#d8d8dc',
      ink: { stops: ['#f4f3ef', '#dcdbd6', '#bbb9b4'], dust: ['#b3b3b2', '#c9c9c7', '#dcdcd9', '#ebebea', '#f6f6f4', '#cfcdc6'], shadow: 'rgba(6,6,8,.82)', rim: '#ffffff' },
      type: ['serif', 620, 0.10, 0.099, 0.492],
      note: '灰阶烟墨卷舒，素雅宋体自带宣墨浓淡',
    }),
    gfStage('dream', '梦境粉蓝', {
      polarity: 'light', inkStyle: 'mist', inkVariant: 'mesh', softFocus: 12, pocketStrength: 0.08,
      pocketTint: [0.95, 0.93, 0.96], accent: '#566b96',
      ink: { stops: ['#232738', '#31364a', '#44485e'], dust: ['#5b6078', '#464b62', '#353a4f', '#262b3e', '#1b1f30', '#6b5c78'], shadow: 'rgba(255,250,248,.68)', rim: '#ffffff' },
      type: ['serif', 620, 0.098, 0.099, 0.492],
      note: '粉蓝水彩柔雾，深黛宋体如墨滴晕入纸面',
    }),
    gfStage('borealis', '北境极光', {
      inkStyle: 'curtain', inkVariant: 'aurora', softFocus: 1.5, pocketStrength: 0.10, refractAlpha: 0.16,
      accent: '#3cdcc8',
      ink: { stops: ['#eef2ec', '#d7ddd6', '#b7c2bc'], dust: ['#aec2bc', '#c6d6d0', '#dae5e0', '#eaf0ec', '#f4f7f5', '#99e0d4'], shadow: 'rgba(4,12,24,.74)', rim: '#c4f8ec', etch: 'rgba(5,18,28,.55)' },
      type: ['sans', 620, 0.092, 0.097, 0.494],
      note: '青绿蓝靛折褶光幕，笔画由竖向极光丝垂落',
    }),
    gfStage('magma', '熔核日蚀', {
      inkStyle: 'corona', inkVariant: 'eclipse', softFocus: 2, pocketStrength: 0.08, refractAlpha: 0.14,
      accent: '#ff7a33',
      ink: { stops: ['#f3ede5', '#ddd5cb', '#bfb5a8'], dust: ['#bfa999', '#d2c0b0', '#e3d7ca', '#f0e8df', '#f8f4ee', '#f2b882'], shadow: 'rgba(6,6,18,.88)', rim: '#ffd496', etch: 'rgba(10,8,20,.88)' },
      type: ['sans', 660, 0.085, 0.098, 0.492],
      note: '黑曜蚀边护字，熔金光弧与日冕同频旋转',
    }),
    gfStage('lagoon', '泻湖水纹', {
      inkStyle: 'prism', inkVariant: 'caustics', softFocus: 1.5, pocketStrength: 0.22,
      pocketTint: [0.02, 0.12, 0.22], refractAlpha: 0.26, accent: '#7ce8de',
      ink: { stops: ['#eff5f3', '#d7e3e1', '#b7cac8'], dust: ['#a2c0c4', '#bdd4d7', '#d5e4e6', '#e7f1f2', '#f4fafa', '#97e6de'], shadow: 'rgba(4,24,46,.84)', rim: '#d4fff8', etch: 'rgba(4,26,48,.76)' },
      type: ['serif', 680, 0.075, 0.099, 0.493],
      note: '深海焦散光斑嵌于宋体笔画，蚀刻护边清透',
    }),
    gfStage('andromeda', '仙女星云', {
      inkStyle: 'stardust', inkVariant: 'nebula', softFocus: 0, pocketStrength: 0.12,
      accent: '#ff9a5a',
      ink: { stops: ['#f1ece5', '#dbd4cb', '#bfb8ae'], dust: ['#c1bacb', '#d4ced8', '#e3dde2', '#efe9e4', '#f8f3ec', '#ebb88b'], core: 'rgba(232,226,238,0.22)', shadow: 'rgba(6,6,22,.74)', rim: '#ffddb8' },
      type: ['serif', 740, 0.068, 0.099, 0.491],
      note: '星云对角尘带聚散成丝绒细粒，偶现双色星芒',
    }),
    gfStage('cathedral', '穹顶光束', {
      inkStyle: 'curtain', inkVariant: 'rays', softFocus: 3, pocketStrength: 0.14, refractAlpha: 0.18,
      accent: '#ffbe73',
      ink: { stops: ['#f5efe6', '#dfd7cc', '#c0b6a8'], dust: ['#c5b6a4', '#d7cab9', '#e6ddd1', '#f2ece2', '#faf7f1', '#f3cb94'], shadow: 'rgba(10,12,32,.78)', rim: '#ffe9c2', etch: 'rgba(14,14,34,.55)' },
      type: ['serif', 600, 0.106, 0.099, 0.492],
      note: '沿天穹光束角倾泻，字顶随漂移光源泛柔金',
    }),
    gfStage('atlas', '地形图谱', {
      inkStyle: 'corona', inkVariant: 'topo', softFocus: 0, pocketStrength: 0.24,
      pocketTint: [0.03, 0.08, 0.22], refractAlpha: 0.12, accent: '#ffaa5a',
      ink: { stops: ['#f1ece4', '#dcd5cb', '#bdb5a8'], dust: ['#b2bacb', '#c9cedb', '#dedfe6', '#eeece8', '#f8f5f0', '#f4be7c'], shadow: 'rgba(6,14,44,.84)', rim: '#ffc885', etch: 'rgba(8,18,52,.78)' },
      type: ['sans', 660, 0.092, 0.097, 0.492],
      note: '笔画内蚀刻铜金等高微纹，随海拔浮雕凝实',
    }),
    gfStage('reeded', '长虹玻璃', {
      inkStyle: 'prism', inkVariant: 'fluted', softFocus: 0, pocketStrength: 0, refractAlpha: 0,
      poster: 'reeded.webp?v=20261228-mode', accent: '#8db0ff',
      ink: { stops: ['#ffffff', '#edf2ff', '#d7e4ff'], dust: ['#94b8ff', '#c6dbff', '#e4edff', '#f4f7ff', '#fff', '#b6cfff'], shadow: 'rgba(3,6,18,.86)', rim: '#fff' },
      type: ['sans', 650, 0.082, 0.098, 0.492],
      note: '透亮玻璃映着白字',
    }),
    gfStage('maelstrom', '漩涡折光', {
      inkStyle: 'prism', inkVariant: 'fold', softFocus: 2.5, pocketStrength: 0.14, refractAlpha: 0.22,
      accent: '#96d7ff',
      ink: { stops: ['#eef3f8', '#d5dde8', '#b5c1d0'], dust: ['#aebcd0', '#c5d0df', '#dbe3ee', '#ecf1f7', '#f6f9fc', '#add8f7'], shadow: 'rgba(6,8,28,.76)', rim: '#d6efff', etch: 'rgba(8,12,36,.62)' },
      type: ['sans', 640, 0.085, 0.098, 0.492],
      note: '60° 蓝宝石折面滑合，笔画保留冰晶棱光',
    }),
    gfStage('newsprint', '报纸网点', {
      polarity: 'light', inkStyle: 'press', inkVariant: 'halftone', softFocus: 0, pocketStrength: 0.06,
      pocketTint: [0.953, 0.925, 0.871], accent: '#e6501e',
      ink: { stops: ['#131b3c', '#1e274a', '#2c3458'], dust: ['#4b5270', '#343c5c', '#222a4a', '#161e3e', '#0d132b', '#c94920'], shadow: 'rgba(243,236,222,.90)', rim: '#f0501e' },
      type: ['serif', 800, 0.082, 0.099, 0.492],
      note: '字底 30° 网点疏开留白，活版墨点晕成铅印宋体',
    }),
    gfStage('spectrum', '色散棱镜', {
      inkStyle: 'prism', inkVariant: 'prism', softFocus: 6, pocketStrength: 0.26,
      pocketTint: [0.06, 0.07, 0.14], refractAlpha: 0.22, accent: '#78d2ff',
      ink: { stops: ['#f6f5f4', '#e1e0df', '#c6c6c8'], dust: ['#bcbec9', '#d0d1d9', '#e2e3e8', '#f0f0f3', '#fafafa', '#bddfff'], shadow: 'rgba(10,14,38,.82)', rim: '#ffffff', etch: 'rgba(14,18,40,.66)' },
      type: ['sans', 640, 0.086, 0.098, 0.492],
      note: '三通道光学色散合焦，停留零色差微映珠光',
    }),
    gfStage('sahara', '撒哈拉沙丘', {
      polarity: 'bright', inkStyle: 'stardust', inkVariant: 'sand', softFocus: 2.5, pocketStrength: 0.24,
      pocketTint: [0.16, 0.09, 0.16], accent: '#f4843e',
      ink: { stops: ['#faf4ea', '#e9decb', '#d0c0aa'], dust: ['#d3be9f', '#e2d0b6', '#eee1cc', '#f6ede0', '#fcf8f2', '#f7be7e'], core: 'rgba(248,238,220,0.28)', shadow: 'rgba(28,14,34,.82)', rim: '#ffe8c2' },
      type: ['serif', 740, 0.072, 0.099, 0.488],
      note: '细润流沙顺风脊水平聚字，退场化沙随风远去',
    }),
    gfStage('twilight', '暮色地平线', {
      inkStyle: 'mist', inkVariant: 'horizon', softFocus: 10, pocketStrength: 0.14,
      accent: '#9174ff',
      ink: { stops: ['#f3eff9', '#dcd6e8', '#bdb5cf'], dust: ['#b8b0cf', '#cdc6df', '#e0daed', '#efeaf7', '#f8f5fc', '#cbbdff'], shadow: 'rgba(8,5,20,.74)', rim: '#d9ccff' },
      type: ['serif', 600, 0.10, 0.098, 0.486],
      note: '笔画自暮色地平线升腾，下缘微映紫辉反光',
    }),

    // ── 副屏原典精选 · 6 款交接保留与升华 ────────────────────────────────────
    {
      id: 'mist',
      name: '薄雾',
      en: 'mist',
      group: 'curated',
      engine: 'mist',
      texture: TEXTURE_NAMES.fog,
      shaderType: 'fog',
      swatch: ['#1f334a', '#101e2b', '#98aab6'],
      accent: '#98aab6',
      polarity: 'dark',
      inkStyle: 'mist',
      inkVariant: 'mist',
      softFocus: 0,
      pocketStrength: 0,
      refractAlpha: 0,
      ink: { stops: ['#e8e8e3', '#d7d6cf', '#bab9b1'], dust: ['#b0bec7', '#c7d2d9', '#dce2e6', '#ebeff0', '#f5f7f7', '#b8d1e0'], core: 'rgba(226,232,236,0.18)', shadow: 'rgba(9,20,34,.60)', rim: '#ddeaf2' },
      type: ['serif', 640, 0.10, 0.099, 0.492],
      note: '深蓝雾团缓缓翻涌，灰白笔画从雾中浮现',
    },
    {
      id: 'gold',
      name: '星尘',
      en: 'gold',
      group: 'curated',
      engine: 'gold',
      poster: 'gold.webp?v=20261228-mode',
      texture: TEXTURE_NAMES.stardust,
      shaderType: 'stardust',
      swatch: ['#120e0d', '#62473f', '#ffdb85'],
      accent: '#ffcf7c',
      semanticMode: 'off',
      polarity: 'dark',
      inkStyle: 'stardust',
      inkVariant: 'gold',
      softFocus: 0,
      pocketStrength: 0,
      refractAlpha: 0,
      ink: { stops: ['#fff1d5', '#ffdb83', '#efa756'], dust: ['#e99c48', '#ffd995', '#ffe6ad', '#ffefd3', '#fff8de', '#ffc85a'], core: 'rgba(235,227,212,0.16)', shadow: 'rgba(18,14,12,.58)', rim: '#fff0bf' },
      type: ['star', 900, 0.018, 0.108, 0.482],
      note: '星尘染上专辑的颜色，换句时从字间飞掠而过',
    },
    {
      id: 'photon',
      name: '银尘',
      en: 'photon',
      group: 'curated',
      engine: 'photon',
      texture: TEXTURE_NAMES.fiber,
      shaderType: 'fiber',
      swatch: ['#1c2933', '#111720', '#b8cbd4'],
      accent: '#b3c4ce',
      polarity: 'dark',
      inkStyle: 'fiber',
      inkVariant: 'photon',
      softFocus: 0,
      pocketStrength: 0,
      refractAlpha: 0,
      ink: { stops: ['#eceee9', '#d7dad8', '#b8bec0'], dust: ['#9ba1a1', '#c4c4bf', '#d3d2cb', '#e2dfd9', '#eeece5', '#afb7b8'], shadow: 'rgba(12,18,26,.60)', rim: '#dde8ee' },
      type: ['sans', 760, 0.075, 0.098, 0.493],
      note: '银丝斜斜织成笔画，换句时沿原路抽离',
    },
    {
      id: 'dusk',
      name: '余晖',
      en: 'dusk',
      group: 'curated',
      engine: 'amll',
      texture: TEXTURE_NAMES.cover,
      shaderType: 'cover',
      swatch: ['#d27e6d', '#302037', '#ffb478'],
      accent: '#e0937a',
      polarity: 'dark',
      inkStyle: 'curtain',
      inkVariant: 'film',
      softFocus: 0,
      pocketStrength: 0,
      refractAlpha: 0,
      ink: { stops: ['#efe6dc', '#dcd0c4', '#bfb1a4'], dust: ['#cbb8ab', '#dcd0c5', '#ebe1d9', '#f4ede6', '#faf5f0', '#efb592'], shadow: 'rgba(38,14,24,.64)', rim: '#ffd9b8' },
      type: ['serif', 660, 0.072, 0.100, 0.489],
      note: '红橙封面流体叠斜光带，暖灰宋体沿光边显影',
    },
    {
      id: 'tide',
      name: '夜潮',
      en: 'tide',
      group: 'curated',
      engine: 'amll',
      texture: TEXTURE_NAMES.cover,
      shaderType: 'cover',
      swatch: ['#466f8f', '#162638', '#89b7ce'],
      accent: '#7ea6c8',
      polarity: 'dark',
      inkStyle: 'prism',
      inkVariant: 'water',
      softFocus: 0,
      pocketStrength: 0,
      refractAlpha: 0,
      ink: { stops: ['#ebeeec', '#d6dad8', '#b8c0c2'], dust: ['#acc0cc', '#c4d2dc', '#dae2e8', '#eaeff2', '#f4f7f9', '#a6cfe0'], shadow: 'rgba(10,22,38,.66)', rim: '#cbe6f2' },
      type: ['sans', 610, 0.088, 0.098, 0.488],
      note: '青蓝水光从两侧漫入，折开的笔画慢慢合拢',
    },
    gfStage('amber', '琥珀', {
      group: 'curated', inkStyle: 'prism', inkVariant: 'caustics', softFocus: 0, pocketStrength: 0.22,
      pocketTint: [0.14, 0.04, 0.06], refractAlpha: 0.24, accent: '#dea563',
      ink: { stops: ['#f2ebdf', '#e1dace', '#cfc8ba'], dust: ['#cdb8a2', '#dfd0bf', '#ede2d5', '#f5ede3', '#faf5ee', '#f0c588'], shadow: 'rgba(30,12,12,.88)', rim: '#fff1d2', etch: 'rgba(38,14,12,.82)' },
      type: ['serif', 700, 0.068, 0.099, 0.493],
      note: '琥珀色水纹扫过字面，留下深色刻痕',
    }),
    {
      id: 'sea',
      name: '海光',
      en: 'sea',
      group: 'curated',
      engine: 'sea',
      texture: '浅海实拍',
      poster: 'sea/water.webp?v=20261228-mode',
      semanticMode: 'poetic',
      swatch: ['#b8e4ee', '#67b7cf', '#3888aa'],
      accent: '#4f9bb8',
      polarity: 'light',
      inkStyle: 'prism',
      inkVariant: 'sea',
      softFocus: 0,
      refractAlpha: 0.08,
      ink: { stops: ['#062742', '#051f36', '#041729'], shadow: 'rgba(196,232,242,.36)', rim: 'rgba(168,218,232,.48)' },
      type: ['serif', 680, 0.088, 0.098, 0.490],
      note: '柔光掠过清蓝浅海，水纹舒缓流过海底',
    },
    // Keep the previous atlas indices stable. This scene has its own poster.
    gfStage('icecloud', '冰蓝云烟', {
      inkStyle: 'mist', inkVariant: 'billow', softFocus: 0, pocketStrength: 0,
      poster: 'icecloud.webp?v=20261228-mode', accent: '#8db0ff',
      ink: { stops: ['#ffffff', '#eef4ff', '#d9e5ff'], dust: ['#aac4ff', '#ccdcff', '#e4edff', '#f5f8ff', '#ffffff', '#8db0ff'], shadow: 'rgba(5,8,23,.82)', rim: '#f2f7ff' },
      type: ['serif', 620, 0.098, 0.099, 0.492],
      note: '云烟凝成字，再轻轻散开',
    }),
  ];

  const STAGE_MAP = Object.fromEntries(STAGES.map(s => [s.id, s]));

  // Graceful aliases for legacy hashes & pruned stages
  const HASH_ALIASES = {
    aurora: 'borealis',
    caustics: 'amber',
    dust: 'gold',
    orbit: 'borealis',
    type: 'dusk',
    electric: 'cyber',
    mercury: 'photon',
  };

  function resolveStage(rawId) {
    const clean = String(rawId || '').trim().toLowerCase();
    const mapped = HASH_ALIASES[clean] || clean;
    return STAGE_MAP[mapped] || STAGE_MAP.cyber;
  }

  window.focusCatalog = {
    classifyBilingualScript,
    FONT_STACKS,
    TEXTURE_NAMES,
    GRADFLOW_PRESETS,
    INK_ENGINES,
    STAGES,
    STAGE_MAP,
    HASH_ALIASES,
    resolveStage,
  };
})();
