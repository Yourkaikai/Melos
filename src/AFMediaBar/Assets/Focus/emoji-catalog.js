(() => {
  'use strict';

  const graphemeSegmenter = typeof Intl.Segmenter === 'function'
    ? new Intl.Segmenter('zh-CN', { granularity: 'grapheme' })
    : null;
  const wordSegmenter = graphemeSegmenter && new Intl.Segmenter('zh-CN', { granularity: 'word' });
  const han = /^\p{Script=Han}/u;
  const wordChar = /^(?!\p{Script=Han})[\p{L}\p{N}_]/u;
  const pictograph = /\p{Extended_Pictographic}|\p{Regional_Indicator}|\u20e3/u;
  const space = /^\s+$/u;

  function splitGraphemes(text) {
    if (!text) return [];
    if (graphemeSegmenter) return Array.from(graphemeSegmenter.segment(text), ({ segment }) => segment);
    // Older embedded browsers still need to keep flag pairs, keycaps, skin tones and ZWJ families together.
    return text.match(/\r\n|\p{Regional_Indicator}{2}|[\s\S][\p{Mark}\p{Emoji_Modifier}\u{e0020}-\u{e007f}]*(?:\u200d[\s\S][\p{Mark}\p{Emoji_Modifier}\u{e0020}-\u{e007f}]*)*/gu) || [];
  }

  // Fold the traditional forms used by this catalog, one grapheme at a time.
  const traditional = new Map(('煙烟 燈灯 燭烛 蠟蜡 籠笼 霧雾 靄霭 雲云 風风 閃闪 電电'
    + ' 鳴鸣 銀银 陽阳 驕骄 曉晓 飛飞 楓枫 葉叶 櫻樱 蓮莲'
    + ' 聲声 淚泪 傷伤 濤涛 貝贝 華华 燒烧 頭头 牽牵 擁拥 緊紧'
    + ' 書书 寫写 紙纸 機机 鐵铁 濃浓 檸柠 蘇苏 檯台 臺台 樂乐'
    + ' 節节 鋼钢 鍵键 夢梦 貓猫 轉转 輪轮 爾尔 茲兹 話话 響响 鈴铃'
    + ' 鐘钟 訊讯 讀读 鯉鲤 運运 財财 愛爱 戀恋 動动 時时 間间 墜坠'
    + ' 萬万 險险 綠绿 紅红 裡里 裏里 後后 點点 語语 開开 費费 氣气'
    + ' 計计 發发 獎奖 馬马 烏乌 傘伞 報报 盤盘 噓嘘 願愿 舉举 麥麦 證证'
    + ' 妳你 單单 細细 陣阵 滿满 顆颗 邊边 殼壳 層层 漲涨 錦锦 撐撑'
    + ' 箋笺 靜静 暫暂 儲储 務务 臨临 顧顾 陰阴 標标 纖纤 許许 雙双'
    + ' 驚惊 鏡镜 錶表 撲扑 著着 說说').split(' ').map(pair => Array.from(pair)));

  function fold(grapheme) {
    if (space.test(grapheme)) return ' ';
    if (/^[’‘ʼ]$/u.test(grapheme)) return "'";
    if (/^[‐‑]$/u.test(grapheme)) return '-';
    return traditional.get(grapheme) || grapheme.normalize('NFC').toLowerCase();
  }

  // Each image keeps its own name, emoji and aliases while sharing its type's animation.
  function image(id, label, emoji, words, weak = '', alternatives = '') {
    return { id, label, emoji, words, weak, alternatives };
  }

  const archetypes = {
    meteor: [11,
      image('meteor', '流星', '💫', '流星雨|流星|shooting star|shooting stars|shooting-star|meteor shower|meteor showers|meteor|meteors', '', '🌠'),
      image('wish', '许愿', '🤞', '许下心愿|许个愿|许愿|make a wish|made a wish', '心愿', '💫'),
    ],
    firework: [11,
      image('fireworks', '烟花', '🎆', '焰火|烟花|烟火|花火|fireworks|firework'),
      image('sparkler', '仙女棒', '🪄', '仙女棒|手持烟花|sparkler|sparklers', '', '🎇'),
    ],
    rainbow: [11,
      image('rainbow', '彩虹', '🌈', '彩虹|虹桥|双彩虹|rainbow|rainbows', '虹'),
      image('neon', '霓虹灯', '💡', '霓虹灯|霓虹|neon light|neon lights|neon glow|neon signs', '', '🌃'),
    ],
    bolt: [10,
      image('lightning', '闪电', '⚡', '闪电|电闪雷鸣|触电|lightning|lightning bolt|lightning bolts', '雷|电'),
      image('thunder', '雷声', '⛈️', '打雷|雷鸣|雷声|惊雷|雷雨|thunder|thunderstorm|thunderstorms'),
    ],
    planet: [10,
      image('planet', '星球', '🪐', '一颗星球|那颗星球|星球|行星|土星|planet|planets|saturn'),
      image('galaxy', '银河', '✨', '银河系|银河|星河|星系|galaxy|galaxies|milky way', '', '🌌'),
      image('space', '宇宙', '🛰️', '宇宙|太空|外太空|universe|outer space|deep space|cosmos', '', '🌌'),
    ],
    star: [10,
      image('stars', '星星', '⭐', '星星|繁星|星辰|星空|群星|一颗星|满天星|night stars|stars|star', '星', '🌟'),
      image('starlight', '星光', '🌟', '星光|星芒|starlight|twinkling stars', '', '⭐'),
    ],
    bright: [9,
      image('brighten', '点亮', '🔆', '亮起来|亮起|点亮|照亮|发亮|闪亮|亮晶晶|light up|lit up|glows|glowing|shine bright', '亮|明亮|天亮|glow|shine|bright', '💡'),
    ],
    beam: [9,
      image('beam', '光束', '🔦', '那一束光|那束光|这束光|一束光|一道光|光束|追光灯|追光|聚光灯|beam of light|ray of light|spotlight|spotlights', '光|微光|流光|light|beam'),
      image('sunlight', '阳光', '🌤️', '阳光|日光|阳光下|sunlight|sunbeam|sunbeams'),
      image('moonlight', '月光', '🌔', '月光|月华|moonlight|moonlit', '', '🌙|🌕'),
      image('aurora', '极光', '🌌', '极光|北极光|南极光|aurora|northern lights|southern lights'),
    ],
    sun: [10,
      image('sunrise', '日出', '🌅', '日出|朝阳|晨曦|曙光|破晓|sunrise|sunrises|daybreak|first light'),
      image('sunset', '日落', '🌇', '日落|落日|夕阳|红霞|霞光|晚霞|sunset|sunsets'),
      image('sun', '太阳', '☀️', '太阳|暖阳|骄阳|晴天|the sun|sunshine|sunny day|sun'),
    ],
    butterfly: [10,
      image('butterfly', '蝴蝶', '🦋', '蝴蝶|蝶翼|蝶影|彩蝶|butterfly|butterflies'),
      image('wings', '翅膀', '🪽', '翅膀|双翼|舒展羽翼|张开翅膀|振翅|wingbeats|spread my wings|spread your wings|wings'),
    ],
    wind: [9,
      image('wind', '风', '🍃', '晚风|微风|清风|海风|山风|夜风|春风|秋风|凉风|冷风|逆风|风吹过|风吹来|breeze|breezes|the wind|wind', '风'),
      image('leaves', '落叶', '🍂', '落叶|枯叶|枫叶|秋叶|falling leaves|fallen leaves|autumn leaves|maple leaves'),
    ],
    flower: [10,
      image('rose', '玫瑰', '🌹', '玫瑰花|玫瑰|a rose|red rose|red roses|wild rose|roses|rose'),
      image('sunflower', '向日葵', '🌻', '向日葵|sunflowers|sunflower'),
      image('cherry-blossom', '樱花', '🌸', '樱花|樱花瓣|cherry blossoms|cherry blossom|sakura'),
      image('tulip', '郁金香', '🌷', '郁金香|鬱金香|tulip|tulips'),
      image('lotus', '荷花', '🪷', '荷花|莲花|睡莲|lotus flower|lotus blossoms|lotus|water lily|water lilies'),
      image('flower', '花开', '🌼', '花开|开花|花瓣|花海|野花|桃花|花朵|flower|flowers|petal|petals|blooming', '花|bloom', '🌺|🌸'),
      image('bouquet', '花束', '💐', '一束花|一捧花|花束|一束满天星|满天星花束|bouquet|bouquets'),
    ],
    snow: [10,
      image('snow', '雪花', '❄️', '初雪|下雪|飞雪|雪花|暴雪|白雪|飘雪|落雪|snow|snowflakes|snowflake|snowing|雪'),
      image('snowman', '雪人', '⛄', '堆雪人|雪人|snowman|snowmen', '', '☃️'),
    ],
    rain: [9,
      image('rain', '雨', '🌧️', '细雨|大雨|小雨|下雨|落雨|雨滴|雨后|雨声|阵雨|阵阵雨|秋雨|暴雨|rain|raining|rainfall|raindrops|raindrop|pouring rain|雨', '', '☔'),
      image('tears', '眼泪', '💧', '眼泪|落泪|泪滴|泪光|泪珠|流泪|一滴泪|tear drops|teardrops|teardrop|tears|a tear|tear', '泪', '😢'),
      image('umbrella', '雨伞', '☂️', '雨伞|撑伞|一把伞|umbrella|umbrellas', '', '☔'),
    ],
    fire: [10,
      image('flame', '火焰', '🔥', '火焰|烈焰|火光|火苗|火花|燃烧|着火|flame|flames|campfire|bonfire|fire|on fire|篝火', '火'),
      image('candle', '烛火', '🕯️', '烛火|烛光|蜡烛|烛影|一支烛|candle|candles|candlelight'),
      image('lantern', '灯笼', '🏮', '灯笼|花灯|红灯笼|纸灯笼|lantern|lanterns|paper lantern|paper lanterns'),
      image('lamplight', '灯火', '🪔', '灯火|灯影|万家灯火|灯光|灯盏|street lamps|street lamp|lamplight', '灯|lamp|lamps'),
    ],
    cloud: [8,
      image('cloud', '云朵', '☁️', '白云|浮云|云朵|乌云|云海|云层|云彩|卷云|cloud|clouds|cloudy|云', '云端'),
      image('fog', '雾', '🌫️', '薄雾|迷雾|晨雾|雾气|雾霭|fog|mist|sea mist', '雾', '💨'),
    ],
    wave: [9,
      image('waves', '海浪', '🌊', '海面|大海|海洋|海浪|海边|海岸|浪花|巨浪|波涛|海波|潮汐|涨潮|退潮|ocean|the sea|sea|ocean wave|ocean waves|seashore|tide|tides', '海|潮|浪|wave|waves'),
      image('seashell', '贝壳', '🐚', '贝壳|拾贝|海螺|seashell|seashells|conch shell'),
    ],
    night: [8,
      image('moon', '月亮', '🌙', '月亮|月色|明月|弯月|月牙|新月|the moon|moon|crescent moon', '月', '🌛|🌜|🌕'),
      image('full-moon', '圆月', '🌕', '圆月|满月|圆圆的月亮|full moon|harvest moon', '', '🌙'),
      image('night', '夜色', '🌜', '夜空|夜晚|深夜|夜色|夜幕|黑夜|the night|nightfall', '夜|夜里|夜间|night', '🌙|🌛|🌉'),
    ],
    hug: [9,
      image('hug', '拥抱', '🫂', '拥抱|抱紧|抱抱|相拥|依偎|拥入怀|hug|hugs|hugging|hold me close|hold you close', '', '🤗'),
      image('hands', '牵手', '🤝', '牵手|牵着手|牵你的手|握住我的手|握手|十指相扣|hold hands|holding hands|held hands|hand in hand', '', '🫶'),
    ],
    shatter: [10,
      image('heartbreak', '心碎', '💔', '心碎|碎了心|碎了的心|心都碎了|心都碎|heartbreak|heartbroken|broken heart|my heart broke'),
      image('glass', '碎玻璃', '🪞', '碎玻璃|玻璃碎了|镜子碎了|碎镜|shattered glass|broken glass|broken mirror', '玻璃|破碎|碎成|shatter|shattered'),
    ],
    letter: [10,
      image('paper-plane', '纸飞机', '🛩️', '纸飞机|纸折飞机|paper plane|paper planes|paper airplane|paper airplanes', '', '✈️'),
      image('love-letter', '情书', '💌', '情书|love letter|love letters'),
      image('letter', '信封', '✉️', '信封|写信|回信|一封信|寄信|来信|信笺|寄一封信|寄出一封信|envelope|envelopes|write a letter|wrote a letter', 'letter|letters', '📩|📨'),
    ],
    coffee: [10,
      image('coffee', '咖啡', '☕', '冰咖啡|冰拿铁|冰美式|冷萃咖啡|热咖啡|咖啡|拿铁|摩卡咖啡|卡布奇诺|美式咖啡|浓缩咖啡|coffee|latte|lattes|cappuccino|espresso|iced coffee|iced latte|cold coffee|cold brew coffee'),
      image('milk-tea', '奶茶', '🧋', '珍珠奶茶|波霸奶茶|冰奶茶|奶茶|奶盖茶|bubble tea|boba tea|milk tea|boba'),
      image('tea', '茶', '🍵', '热茶|冰茶|冰红茶|冰绿茶|冷泡茶|红茶|绿茶|乌龙茶|花茶|抹茶|茶杯|茶香|一杯茶|hot tea|green tea|black tea|iced tea|iced green tea|iced black tea|cold tea|matcha|oolong|tea', '茶'),
      image('wine', '红酒', '🍷', '红酒|葡萄酒|红葡萄酒|一杯酒|red wine|wine|glass of wine'),
      image('toast', '干杯', '🥂', '干杯|乾杯|香槟|举杯|碰杯|cheers|champagne|clink glasses'),
      image('beer', '啤酒', '🍺', '啤酒|beer|beers', '', '🍻'),
    ],
    bubble: [10,
      image('bubbles', '泡泡', '🫧', '气泡|泡泡|吹泡泡|冒泡|bubble|bubbles|soap bubbles'),
      image('soda', '汽水', '🥤', '汽水|可乐|苏打水|柠檬汽水|soda|colas|cola|lemon soda|fizzy drink|soft drink'),
      image('lemon', '柠檬', '🍋', '柠檬|柠檬片|lemon|lemons'),
      image('summer', '盛夏', '🏖️', '', '盛夏|夏天|夏日|summer|summertime'),
    ],
    music: [10,
      image('music', '旋律', '🎵', '旋律|音乐|节奏|节拍|副歌|唱歌|歌声|哼唱|melody|melodies|music|song|songs|chorus|sing a song', '歌', '🎶|🎼'),
      image('headphones', '耳机', '🎧', '耳机|耳麦|headphones|earphones|earbuds'),
      image('guitar', '吉他', '🎸', '吉他|木吉他|电吉他|guitar|guitars|acoustic guitar|electric guitar'),
      image('piano', '钢琴', '🎹', '钢琴|琴键|piano|pianos|piano keys'),
      image('violin', '小提琴', '🎻', '小提琴|violin|violins'),
      image('microphone', '麦克风', '🎤', '麦克风|话筒|microphone|microphones|sing into the mic|拿起麦克风', '', '🎙️'),
    ],
    dream: [9,
      image('dream', '梦境', '💭', '做梦|梦境|梦里|梦见|美梦|一场梦|sweet dream|sweet dreams|daydream|dreams|dreamed|dream', '梦'),
      image('sleep', '晚安', '💤', '晚安|入睡|睡着|失眠|睡意|goodnight|good night|fast asleep|sleep|asleep|insomnia', '睡'),
    ],
    pet: [10,
      image('cat', '猫', '🐱', '小猫|猫咪|猫猫|喵喵|喵|黑猫|橘猫|花猫|猫|cat|cats|kitty|kitties|kitten|kittens|meow|meows', '', '🐈|🐈‍⬛'),
      image('dog', '狗', '🐶', '小狗|狗狗|汪汪|狗|dog|dogs|puppy|puppies|pup|pups', '', '🐕|🦮|🐕‍🦺|🐩'),
      image('rabbit', '兔子', '🐰', '兔子|小兔|小白兔|白兔|rabbit|rabbits|bunny|bunnies', '', '🐇'),
      image('bear', '小熊', '🧸', '小熊|泰迪熊|玩具熊|抱抱熊|teddy bear|teddy bears'),
    ],
    spin: [9,
      image('ferris-wheel', '摩天轮', '🎡', '摩天轮|ferris wheel|ferris-wheel|observation wheel'),
      image('carousel', '旋转木马', '🎠', '旋转木马|carousel|carousels|merry-go-round'),
      image('dance', '跳舞', '💃', '跳舞|跳支舞|华尔兹|起舞|舞步|舞动|跳一支舞|slow dance|dance|dancing|waltz|waltzing', '舞', '🕺'),
      image('spin', '转圈', '🌀', '旋转|转圈|兜圈|spin|spinning|twirl|twirling'),
    ],
    ring: [9,
      image('phone', '来电', '📞', '电话|来电|打给我|拨通|手机响了|phone call|phone calls|telephone|phone|call me|call you', '', '☎️|📱'),
      image('bell', '铃声', '🔔', '铃声|响铃|铃铛|敲钟|钟声|bell|bells|doorbell|school bell'),
      image('message', '消息', '💬', '未读消息|发消息|短信|短讯|一条消息|text message|text messages|send a text|unread message', '消息', '✉️'),
    ],
    secret: [9,
      image('secret', '秘密', '🤫', '秘密|说悄悄话|悄悄话|低语|耳语|嘘|secret|secrets|whisper|whispers|whispered|in a whisper|hush', '偷偷藏起|藏起'),
    ],
    lucky: [10,
      image('luck', '好运', '🍀', '幸运|好运|四叶草|走运|good luck|lucky|four-leaf clover|four leaf clover'),
      image('koi', '锦鲤', '🎏', '锦鲤|koi fish|koi'),
      image('red-packet', '红包', '🧧', '红包|发红包|发财|暴富|中奖|red envelope|red envelopes|lucky money'),
    ],
    heart: [8,
      image('heartbeat', '心跳', '💓', '心跳|扑通扑通|怦怦|心脏跳动|heartbeat|heartbeats|heart beats|my heart beats|racing heart', '', '💗'),
      image('love', '心动', '💗', '心动|爱你|爱上你|恋爱|告白|love you|in love|fall in love|love at first sight', '想你|喜欢|心|爱|love|heart', '❤️|♥️|💕|💖'),
    ],
    time: [7,
      image('clock', '时钟', '🕰️', '时钟|钟表|挂钟|座钟|clock|clocks|ticking clock|clock hands', '', '🕐|🕑|🕒|🕓|🕔|🕕|🕖|🕗|🕘|🕙|🕚|🕛'),
      image('time', '时光', '⏳', '时光|沙漏|时光倒流|时间静止|时间暂停|hourglass|hourglasses|turn back time', '时间|此刻|瞬间|慢一点|time', '⌛'),
    ],
    drop: [7,
      image('drop', '水滴', '💦', '水滴|水珠|水花|溅起|泛起涟漪|涟漪|水中|落水|落入水中|drop of water|water drop|ripples|splash|splashes', '', '💧'),
      image('fall', '飘落', '🪶', '飘落|坠落|drifting down|drifted down|falling down', '落下'),
    ],
  };

  // These compounds and idioms use an alias in a different sense.
  const exclusions = [
    '风格|作风|风采|风俗|风景|风声走漏|风声鹤唳|风花雪月|春风化雨|风华正茂|捕风捉影|风雨同舟|呼风唤雨|无风不起浪',
    '风险|中风|风干|云计算|云端计算|云盘|云储存|云存储|云服务器|云音乐|人云亦云|雷区|扫雷|地雷|雷达|电池|电源|电梯|充电|停电|电信|来电显示',
    '灯红酒绿|烟火气|烟火气息|军火|发火|火了|火星|火锅|火车|火眼金睛|火花塞',
    '白雪公主|暴雪公司|雪中送炭|雪上加霜|下海经商|出海业务|海量|海王星|银河证券',
    '花了|花费|花钱|花时间|花心|眼花|眼花缭乱|花生|花椒|花样|花名|玫瑰金',
    '月薪|月租|月份|月报|星巴克|明星|卫星图|行星齿轮|夜以继日|夜班|晴天霹雳',
    '光盘|光纤|光标|光头|光滑|光顾|光临|光阴|光年|目光|光宗耀祖|不光|精光|曝光',
    '留个心眼|用心|精心|身心|中心|开心|伤心|小心|放心|操心|心里|走心|担心|爱好|爱国|友爱|喜爱|碍手碍脚',
    '猫眼石|猫眼电影|猫眼票房|猫耳耳机|猫抓板|招财猫|熊猫|狸猫换太子|狗尾巴草|狗血|单身狗|热狗|狗熊|汪洋|马拉松|小兔崽子',
    '抹茶色|花茶色|奶茶色|咖啡色|茶余饭后|粗茶淡饭|可乐瓶盖|泡泡糖|泡泡纸|冒泡排序|泡泡玛特|柠檬精|咖啡因',
    '舞台剧|舞台|舞弊|图书|说明书|教科书|平信|相信|信任|中奖率|歌手|歌单|酒精',
    'hot dog|hot dogs|hot-dog|hot-dogs|dog days|cat scan|cat scans|tea tree|tea trees|tea party|tea set|bubble sort|bubble wrap|bubble gum',
    'she rose|he rose|we rose|they rose|i rose|you rose|smoke rose|prices rose|temperature rose|sun rose|moon rose|rose up|rose from|rose above|rose gold',
    'tear up|tear down|tear apart|tear away|wear and tear|wind up|wind down|wind the clock|second wind|wind instrument|wind instruments',
    'star rating|star ratings|movie star|movie stars|rock star|rock stars|star wars|light switch|light rail|light lunch|light weight|light-weight|glowing review',
    'fire up|fire away|fire drill|fire button|cease fire|fire department|cloud computing|cloud storage|cloud service|cloud services|phone case',
    'bell pepper|bell peppers|clock in|clock out|game time|prime time|time zone|time zones|wave goodbye|wave hello|wave your hand|give me a wave|heat wave|heat waves',
    'capital letter|capital letters|uppercase letter|uppercase letters|lowercase letter|lowercase letters|letter grade|letter grades',
    'piano black|piano finish|violin plot|violin plots|sun microsystems|love handle|love handles|dream team|dream teams|night shift|night shifts',
  ].join('|');

  const trie = { children: new Map(), terms: [] };

  function addTerms(words, entry, weak = false) {
    if (!words) return;
    for (const alias of words.split('|')) {
      const key = splitGraphemes(alias).map(fold);
      let node = trie;
      for (const unit of key) {
        if (!node.children.has(unit)) node.children.set(unit, { children: new Map(), terms: [] });
        node = node.children.get(unit);
      }
      node.terms.push({
        entry,
        weak,
        english: wordChar.test(key[0]),
        singleHan: key.length === 1 && han.test(key[0]),
      });
    }
  }

  function emojiKey(emoji) {
    return emoji.replace(/[\ufe0e\ufe0f]|\p{Emoji_Modifier}/gu, '');
  }

  for (const [type, [priority, ...images]] of Object.entries(archetypes)) {
    for (const { words, weak, alternatives, ...imageData } of images) {
      const entry = {
        ...imageData,
        type,
        priority,
        emojiKeys: [imageData.emoji, ...alternatives.split('|').filter(Boolean)].map(emojiKey),
      };
      addTerms(words, entry);
      addTerms(weak, entry, true);
    }
  }
  addTerms(exclusions, null);

  function hasEnglishBoundary(units, start, end) {
    const before = units[start - 1] || '';
    const after = units[end + 1] || '';
    if (wordChar.test(before) || wordChar.test(after)) return false;
    if (before === "'" && wordChar.test(units[start - 2] || '')) return false;
    if (after === "'" && wordChar.test(units[end + 2] || '')) {
      return units[end + 2] === 's' && !wordChar.test(units[end + 3] || '');
    }
    return true;
  }

  function singleHanIsWord(units, index, offsets, wordBoundaries) {
    if (wordBoundaries) {
      return wordBoundaries.has(offsets[index]) && wordBoundaries.has(offsets[index + 1]);
    }
    return !han.test(units[index - 1] || '') && !han.test(units[index + 1] || '');
  }

  const focusGlyphs = { beam: '光', bright: '亮', wind: '风' };
  function findFocus(units, start, end, type) {
    const focusGlyph = focusGlyphs[type];
    if (focusGlyph) {
      for (let i = start; i <= end; i++) {
        if (units[i] === focusGlyph) return i;
      }
    }
    return Math.floor((start + end) / 2);
  }

  function findCandidates(chars, units) {
    const text = chars.join('');
    const offsets = [0];
    for (const char of chars) offsets.push(offsets[offsets.length - 1] + char.length);
    const wordBoundaries = wordSegmenter
      ? new Set([...wordSegmenter.segment(text)].map(({ index }) => index).concat(text.length))
      : null;
    const candidates = [];
    const exclusions = [];

    for (let start = 0; start < units.length; start++) {
      let node = trie;
      for (let end = start; end < units.length; end++) {
        const unit = units[end];
        node = node.children.get(unit);
        if (!node) break;
        if (unit === ' ') {
          while (units[end + 1] === ' ') end++;
        }
        for (const { entry, weak, english, singleHan } of node.terms) {
          if (english && !hasEnglishBoundary(units, start, end)) continue;
          if (singleHan && !singleHanIsWord(units, start, offsets, wordBoundaries)) continue;
          if (!entry) {
            exclusions.push({ start, end });
            continue;
          }
          const { type, id, label, emoji, emojiKeys, priority } = entry;
          candidates.push({
            type, id, label, emoji, emojiKeys, weak, start, end,
            word: text.slice(offsets[start], offsets[end + 1]),
            focusIndex: findFocus(units, start, end, type),
            priority: priority + Math.min(7, end - start) * 0.1,
          });
        }
      }
    }

    // Resolve the phrase before looking at sticker spacing or existing emoji.
    const phraseOwners = new Set();
    return candidates
      .filter(hit => !exclusions.some(range => range.start <= hit.start && hit.end <= range.end))
      .sort((a, b) => Number(a.weak) - Number(b.weak)
        || (b.end - b.start) - (a.end - a.start)
        || b.priority - a.priority || a.start - b.start)
      .filter(({ start, end }) => {
        for (let i = start; i <= end; i++) {
          if (phraseOwners.has(i)) return false;
        }
        for (let i = start; i <= end; i++) phraseOwners.add(i);
        return true;
      });
  }

  function displayUnits(char) {
    if (han.test(char) || pictograph.test(char)) return 100;
    return wordChar.test(char) ? 62 : 42;
  }

  function select(charsOrText) {
    const chars = Array.isArray(charsOrText) ? charsOrText : splitGraphemes(charsOrText);
    if (!chars.length) return [];
    const units = chars.map(fold);
    const sourceEmoji = new Set(chars.filter(char => pictograph.test(char)).map(emojiKey));
    const centers = chars.map(() => 0);
    let width = 0;
    for (let i = 0; i < chars.length; i++) {
      const advance = displayUnits(chars[i]);
      centers[i] = width + advance * 0.5;
      width += advance;
    }
    const maxMotifs = width >= 2200 ? 4 : width >= 1150 ? 3 : width >= 300 ? 2 : 1;
    const candidates = findCandidates(chars, units);
    candidates.sort((a, b) => Number(a.weak) - Number(b.weak)
      || b.priority - a.priority || a.start - b.start);

    const selected = [];
    const usedImages = new Set();
    let selectedWeak = false;
    for (const { emojiKeys, weak, ...hit } of candidates) {
      if (selected.length >= maxMotifs) break;
      if (weak && selectedWeak) continue;
      if (usedImages.has(hit.id) || emojiKeys.some(emoji => sourceEmoji.has(emoji))) continue;
      const center = centers[hit.focusIndex];
      const minGap = weak ? 270 : 200;
      if (selected.some(other => emojiKey(other.emoji) === emojiKey(hit.emoji)
          || Math.abs(centers[other.focusIndex] - center) < minGap)) continue;
      selected.push(hit);
      usedImages.add(hit.id);
      selectedWeak ||= weak;
    }
    return selected.sort((a, b) => a.start - b.start);
  }

  const collectionDefinitions = [
    { id: 'sky', label: '星空与天光', types: ['meteor', 'firework', 'rainbow', 'planet', 'star', 'bright', 'beam', 'sun', 'night'] },
    { id: 'nature', label: '花草与天气', types: ['bolt', 'butterfly', 'wind', 'flower', 'snow', 'rain', 'cloud', 'wave', 'drop'] },
    { id: 'daily', label: '日常与生灵', types: ['fire', 'coffee', 'bubble', 'pet'] },
    { id: 'music', label: '旋律与舞步', types: ['music', 'spin'] },
    { id: 'feelings', label: '心事与时光', types: ['hug', 'shatter', 'letter', 'dream', 'ring', 'secret', 'lucky', 'heart', 'time'] },
  ];
  const collections = collectionDefinitions.map(({ id, label }) => ({ id, label }));
  const entries = collectionDefinitions.flatMap(({ id: group, types }) => types.flatMap(type => {
    const [, ...images] = archetypes[type];
    return images.map(({ id, label, emoji }) => ({ id, type, group, label, emoji, word: label }));
  }));

  const presets = [
    { group: 'sky', label: '流星 · 烟花', description: '流星掠过，烟花接力绽放。', parts: ['流星从屋顶划过，', '远处的烟花才刚醒来'] },
    { group: 'sky', label: '日出 · 日落', description: '日出和日落共用暖阳动效，各带自己的表情。', parts: ['日出时你还在，', '日落后只剩我的影子'] },
    { group: 'sky', label: '点亮 · 灯火', description: '亮字先点亮，远处再升起灯火。', parts: ['远方亮起', '微弱却笃定的灯火'] },
    { group: 'sky', label: '光束 · 星光', description: '光束沿字落下，星光随后眨眼。', parts: ['那束光落在你肩上，', '把星光留在我眼里'] },
    { group: 'nature', label: '晚风 · 云朵 · 海浪', description: '晚风先拂字，云朵和海浪依次出现。', parts: ['晚风掠过云朵，', '我在海浪里听见你'] },
    { group: 'nature', label: '玫瑰 · 向日葵', description: '两朵花共用飘落花瓣，各带自己的表情。', parts: ['我把玫瑰别在衣襟，', '向日葵还朝着你'] },
    { group: 'nature', label: '彩虹 · 蝴蝶', description: '彩虹铺开，蝴蝶随后飞过指尖。', parts: ['彩虹升过街角，', '蝴蝶停在你指尖'] },
    { group: 'daily', label: '奶茶 · 咖啡', description: '奶茶带着小珍珠，咖啡杯口升起热气。', parts: ['奶茶捧在手里，', '窗边的咖啡刚刚冲好'] },
    { group: 'daily', label: '小猫 · 小狗 · 灯笼', description: '猫狗的表情分别出现，灯笼随后亮起。', parts: ['小猫追着小狗，', '一路跑到灯笼下面'] },
    { group: 'music', label: '吉他 · 钢琴', description: '吉他和钢琴各自带出一段音符。', parts: ['吉他弹过这一段，', '钢琴留给没说的那句'] },
    { group: 'music', label: 'Piano · Guitar', description: '在同一条英文歌词中触发钢琴和吉他。', parts: ['The piano keeps your place, ', 'my guitar keeps the tune'] },
    { group: 'music', label: '摩天轮 · 跳舞', description: '摩天轮和舞者各自旋转。', parts: ['摩天轮还没停，', '我陪你在站台跳舞'] },
    { group: 'feelings', label: '情书 · 纸飞机', description: '情书和纸飞机按歌词顺序飞出。', parts: ['把情书悄悄折成', '纸飞机，', '明天再寄给你'] },
    { group: 'feelings', label: '眼泪 · 细雨', description: '眼泪和细雨共用滴落动效，表情各自对应。', parts: ['眼泪落在袖口，', '细雨落在没人的街'] },
    { group: 'feelings', label: '心跳 · 时钟', description: '先看到心跳，再听见歌词里的时钟。', parts: ['心跳比时钟要慢，', '像你还会回来'] },
  ];

  const randomPool = [
    ...presets,
    { group: 'sky', label: '星球 · 拥抱', description: '星球绕行后接上拥抱。', parts: ['在另一颗星球上，', '你有没有拥抱过我'] },
    { group: 'nature', label: '初雪 · 樱花', description: '初雪飘落，樱花接着散开。', parts: ['初雪先落在站台，', '樱花再替你回来'] },
    { group: 'daily', label: '火焰 · 灯笼', description: '火焰和灯笼各自升起。', parts: ['火焰熄在窗前，', '灯笼还和昨晚一样红'] },
    { group: 'music', label: '耳机 · 晚安', description: '耳机带出音符，晚安轻轻收尾。', parts: ['分我一只耳机，', '把最后一首留给晚安'] },
    { group: 'feelings', label: '心碎 · 电话', description: '心碎的碎屑散开，电话随后振响。', parts: ['把心碎藏在抽屉里，', '等你的电话陷入寂静'] },
  ];

  window.focusEmojiCatalog = {
    splitGraphemes,
    select,
    collections,
    entries,
    presets,
    randomPool,
    archetypeCount: Object.keys(archetypes).length,
  };
})();
