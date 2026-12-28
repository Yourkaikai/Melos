(() => {
  'use strict';

  // Only localize the interface and built-in examples. Media and user input stay verbatim.
  // Columns are zh-Hans, zh-Hant, en. Catalog records already contain the zh-Hans column.
  const copy = {
    face: ['歌词字体', '歌詞字體', 'Typeface'],
    typeAuto: ['随场景', '隨場景', 'Scene'],
    typeSans: ['黑体', '黑體', 'Sans'],
    typeSerif: ['宋体', '宋體', 'Serif'],
    typeKai: ['楷体', '楷體', 'Kai'],
    typeSize: ['歌词字号', '歌詞字級', 'Text size'],
    typeSmall: ['小', '小', 'Small'],
    typeNormal: ['标准', '標準', 'Default'],
    typeLarge: ['大', '大', 'Large'],
    verses: ['多句歌词', '多句歌詞', 'Multiple lines'],
    longBreak: ['长间奏', '長間奏', 'Long breaks'],
    restDots: ['圆点', '圓點', 'Dots'],
    restCover: ['封面', '封面', 'Cover'],
    layout: ['歌词行数', '歌詞行數', 'Lyric layout'],
    singleLine: ['单句', '單句', 'Single'],
    multiLine: ['多句', '多句', 'Multiple'],
    verseToggle: ['多句', '多句', 'Lines'],
    verseKey: ['切换单句与多句歌词 (V)', '切換單句與多句歌詞 (V)', 'Toggle multiple lines (V)'],
    moreControls: ['更多控制', '更多控制', 'More controls'],
    backControls: ['返回播放控制', '返回播放控制', 'Back to playback'],
    progress: ['播放进度', '播放進度', 'Playback position'],
    pageTitle: ['Melos 专注歌词', 'Melos 專注歌詞', 'Melos Focus Lyrics'],
    window: ['窗口控制', '視窗控制', 'Window controls'],
    windowActions: ['窗口操作', '視窗操作', 'Window actions'],
    minimize: ['最小化', '最小化', 'Minimize'],
    maximize: ['最大化', '最大化', 'Maximize'],
    closeWindow: ['关闭窗口', '關閉視窗', 'Close window'],
    stage: ['歌词舞台', '歌詞舞台', 'Lyrics'],
    controlsHint: ['全屏时移动鼠标、点一下画面或按 Tab 可显示播放控件。', '全螢幕時移動滑鼠、點一下畫面或按 Tab 可顯示播放控制項。', 'Move the mouse in fullscreen, click the stage, or press Tab to show playback controls.'],
    seekUnavailable: ['当前播放器不支持跳转', '目前的播放器不支援跳轉', 'Seeking is unavailable in this player'],
    seekFailed: ['播放器未能跳转，请重试', '播放器無法跳轉，請重試', 'The player could not seek. Try again.'],
    seekBackground: ['网易云暂时无法在后台跳转', '網易雲暫時無法在背景跳轉', 'NetEase Music cannot seek in the background right now'],
    chooseScene: ['选择背景', '選擇背景', 'Choose a background'],
    previousSceneKey: ['上一个背景 ([)', '上一個背景 ([)', 'Previous background ([)'],
    previousScene: ['上一个背景', '上一個背景', 'Previous background'],
    nextSceneKey: ['下一个背景 (])', '下一個背景 (])', 'Next background (])'],
    nextScene: ['下一个背景', '下一個背景', 'Next background'],
    sceneMode: ['背景选择', '背景選擇', 'Background'],
    albumLight: ['专辑配色', '專輯配色', 'Album colors'],
    albumHint: ['用当前专辑的颜色照亮背景，没有封面时保留原色', '用目前專輯的顏色照亮背景，沒有封面時保留原色', 'Use album colors across scenes. Keep original colors without artwork.'],
    photo: ['定格拍照', '定格拍照', 'Hold for a photo'],
    photoKey: ['定格拍照 (P) · 左右键换句，轻点返回，音乐继续', '定格拍照 (P) · 左右鍵換句，輕點返回，音樂繼續', 'Hold for a photo (P) · Arrows change lines. Tap to return. Music keeps playing.'],

    fixed: ['固定', '固定', 'Fixed'],
    song: ['随歌曲', '隨歌曲', 'By song'],
    rotate: ['定时轮换', '定時輪替', 'Rotate'],
    songHint: ['根据歌名和歌词选景，每首歌选一次', '依歌名和歌詞選擇背景，每首歌選一次', 'Pick a background once per song using its title and lyrics'],
    rotateHint: ['每 16 秒切换到下一个背景', '每 16 秒切換到下一個背景', 'Change backgrounds every 16 seconds'],
    series: ['背景系列', '背景系列', 'Collections'],
    curated: ['副屏精选', '副螢幕精選', 'Essentials'],
    assistant: ['动态光影', '動態光影', 'Light effects'],
    lyricsButton: ['歌词', '歌詞', 'Lyrics'],
    previewInk: ['预览 · {0}', '預覽 · {0}', 'Preview · {0}'],
    studio: ['专注设置', '專注設定', 'Focus settings'],
    scenery: ['背景', '背景', 'Scene'],
    custom: ['自定义', '自訂', 'Custom'],
    holdPreview: ['按住预览', '按住預覽', 'Hold to preview'],
    peek: ['按住预览完整画面', '按住預覽完整畫面', 'Hold to preview the full view'],
    done: ['完成', '完成', 'Done'],
    doneKey: ['完成 (Esc)', '完成 (Esc)', 'Done (Esc)'],
    mood: ['歌词氛围', '歌詞氛圍', 'Lyric style'],
    moodOptions: ['三种视觉氛围', '三種視覺氛圍', 'Style presets'],
    moonlight: ['月光轻落', '月光輕落', 'Moonlight'],
    vivid: ['灵动', '靈動', 'Playful'],
    vividHint: ['逐字 · 字间彩蛋', '逐字 · 文字彩蛋', 'Words · Emoji'],
    poetic: ['诗意', '詩意', 'Poetic'],
    poeticHint: ['逐字 · 光影呼应', '逐字 · 光影呼應', 'Words · Light'],
    calm: ['纯净', '純淨', 'Simple'],
    calmHint: ['整句 · 柔焦背景', '整句 · 柔焦背景', 'Lines · Blur'],
    tune: ['字体与动效', '字體與動效', 'Type & motion'],
    rhythm: ['歌词节奏', '歌詞節奏', 'Timing'],
    animation: ['歌词出现节奏', '歌詞出現節奏', 'Lyric timing'],
    letters: ['逐字流动', '逐字流動', 'By word'],
    line: ['整句浮现', '整句浮現', 'By line'],
    depth: ['背景景深', '背景景深', 'Focus'],
    backgroundMotion: ['背景动效', '背景動效', 'Motion'],
    gentleFlow: ['轻缓流动', '輕緩流動', 'Gentle flow'],
    followBeat: ['跟随节奏', '跟隨節奏', 'Follow the beat'],
    blur: ['背景柔焦景深', '背景柔焦景深', 'Background focus'],
    smart: ['智能适配', '智慧調整', 'Auto'],
    soft: ['电影柔焦', '電影柔焦', 'Soft'],
    crisp: ['原生清晰', '原始清晰', 'Sharp'],
    ink: ['歌词笔触', '歌詞筆觸', 'Brush'],
    inkType: ['歌词笔触', '歌詞筆觸', 'Brush'],
    tryLine: ['试一句歌词', '試一句歌詞', 'Try a line'],
    browse: ['浏览内容', '瀏覽內容', 'Browse'],
    samples: ['例句', '例句', 'Samples'],
    emoji: ['表情库', '表情庫', 'Emoji'],
    enter: ['输入一句歌词', '輸入一句歌詞', 'Enter a line'],
    example: ['写一句歌词，如「晚风拂过海面」', '寫一句歌詞，如「晚風拂過海面」', 'Try “Wind over the sea”'],
    playLine: ['播放这句', '播放這句', 'Preview'],
    shuffle: ['随机一句', '隨機一句', 'Random'],
    shuffleHint: ['随机播放一句示例歌词', '隨機播放一句範例歌詞', 'Preview a random sample'],
    useEmoji: ['启用灵动表情', '啟用靈動表情', 'Enable emoji'],
    emojiTheme: ['表情主题', '表情主題', 'Emoji themes'],
    shortLines: ['精选字意彩蛋短句', '精選文字彩蛋短句', 'Featured sample lines'],
    previewHint: ['试播结束后会回到实时歌词', '試播結束後會回到即時歌詞', 'Live lyrics resume after the preview.'],
    goLive: ['返回实时歌词', '返回即時歌詞', 'Back to live lyrics'],
    dock: ['副屏歌词控制', '副螢幕歌詞控制', 'Focus lyrics controls'],
    backgroundButton: ['换背景', '換背景', 'Background'],
    personalScene: ['我的背景', '我的背景', 'My photo'],
    picturePick: ['选本地图片', '選本機圖片', 'Choose photo'],
    pictureRemove: ['移除', '移除', 'Remove'],
    pictureHint: ['仅在此设备保存一张图片，重新选择会替换原图', '僅在此裝置保留一張圖片，重新選擇會取代原圖', 'One photo is kept on this device. Choosing another replaces it.'],
    pictureError: ['未能保存，请选一张 20 MB 以内的 JPG、PNG 或 WebP 图片', '無法儲存，請選擇 20 MB 以內的 JPG、PNG 或 WebP 圖片', 'Could not save. Choose a JPG, PNG or WebP image up to 20 MB.'],
    pictureStoreError: ['暂时无法访问本地背景', '暫時無法存取本機背景', 'Local photo storage is unavailable.'],
    changeScene: ['切换动态背景 (G / [ / ])', '切換動態背景 (G / [ / ])', 'Change background (G / [ / ])'],
    transport: ['播放控制', '播放控制', 'Playback controls'],
    previousTrack: ['上一首', '上一首', 'Previous track'],
    resume: ['继续播放', '繼續播放', 'Resume'],
    resumeKey: ['继续播放 (Space)', '繼續播放 (Space)', 'Resume (Space)'],
    nextTrack: ['下一首', '下一首', 'Next track'],
    effects: ['彩蛋与氛围', '彩蛋與氛圍', 'Effects and styles'],
    exitPreview: ['退出试播', '結束試播', 'End preview'],
    exitPreviewKey: ['退出试播 (Esc)', '結束試播 (Esc)', 'End preview (Esc)'],
    lab: ['试一句', '試一句', 'Try a line'],
    labKey: ['试一句歌词彩蛋 (L)', '試一句歌詞彩蛋 (L)', 'Try a lyric effect (L)'],
    bilingualKey: ['切换双语译文显示 (T)', '切換雙語譯文顯示 (T)', 'Toggle bilingual translation (T)'],
    bilingual: ['双语歌词', '雙語歌詞', 'Bilingual lyrics'],
    glyph: ['译', '譯', 'Bi'],
    styleKey: ['歌词样式 (A)', '歌詞樣式 (A)', 'Lyric style (A)'],
    style: ['歌词样式', '歌詞樣式', 'Lyric style'],
    monitor: ['切换主/副屏', '切換主副螢幕', 'Move to another display'],
    fullscreenKey: ['切换全屏 (F)', '切換全螢幕 (F)', 'Toggle full screen (F)'],
    fullscreen: ['全屏', '全螢幕', 'Full screen'],
    exitKey: ['退出专注模式 (Esc)', '離開專注模式 (Esc)', 'Exit focus mode (Esc)'],
    exit: ['退出专注模式', '離開專注模式', 'Exit focus mode'],
    count: ['{0} 款', '{0} 款', '{0}'],
    emojiThemeLabel: ['{0}表情', '{0}表情', '{0} emoji'],
    sampleThemeLabel: ['{0}例句', '{0}例句', '{0} samples'],
    playSample: ['试播「{0}」', '試播「{0}」', 'Preview “{0}”'],
    plain: ['这句按原文播放', '這句按原文播放', 'No emoji for this line'],
    choosing: ['正在为本曲选景', '正在為本曲選景', 'Choosing a background…'],
    waiting: ['等待播放器提供曲目', '等待播放器提供曲目', 'Waiting for a song'],
    titleMatch: ['歌名里的「{0}」', '歌名裡的「{0}」', 'Inspired by “{0}” in the title'],
    lyricMatch: ['歌词里的「{0}」', '歌詞裡的「{0}」', 'Inspired by “{0}” in the lyrics'],
    relaxed: ['为这首歌选用舒缓背景', '為這首歌選用舒緩背景', 'A gentle background for this song'],
    fast: ['歌词换句较快，搭配流动光影', '歌詞換句較快，搭配流動光影', 'Moving light follows the quick lines'],
    slow: ['歌词留白较多，搭配舒缓背景', '歌詞留白較多，搭配舒緩背景', 'A calm scene for the pauses between lines'],
    autoInk: ['随场景自动匹配 · {0}', '隨場景自動搭配 · {0}', 'Auto · {0}'],
    manualInk: ['当前笔触 · {0}', '目前筆觸 · {0}', 'Selected · {0}'],
    previewing: ['正在试播：「{0}」', '正在試播「{0}」', 'Previewing “{0}”'],
    lightOnly: ['诗意氛围仅显示光影', '詩意氛圍僅顯示光影', 'Poetic uses light without emoji'],
    textOnly: ['纯净氛围仅显示歌词', '純淨氛圍僅顯示歌詞', 'Simple shows lyrics only'],
    pausePreview: ['暂停试播', '暫停試播', 'Pause preview'],
    resumePreview: ['继续试播', '繼續試播', 'Resume preview'],
    pause: ['暂停播放', '暫停播放', 'Pause'],
    play: ['播放', '播放', 'Play'],
    now: ['当前曲目', '目前曲目', 'Current track'],
    disconnected: ['播放音乐后，歌词会出现在这里', '播放音樂後，歌詞會顯示在這裡', 'Play music to see lyrics here'],
    noLyrics: ['暂无同步歌词', '暫無同步歌詞', 'No synced lyrics'],
    exitError: ['未能退出全屏，可按 Esc 退出。', '無法離開全螢幕，請按 Esc 離開。', 'Press Esc to exit full screen.'],
    embedError: ['当前预览未能全屏。', '目前的預覽無法全螢幕顯示。', 'This preview can’t open in full screen.'],
    newTab: ['在新标签页打开', '在新分頁開啟', 'Open in a new tab'],
    fullscreenError: ['当前窗口未能全屏，可在浏览器中按 F11。', '目前的視窗無法全螢幕顯示，可在瀏覽器中按 F11。', 'Press F11 in the browser to enter full screen.'],
    exitFullscreen: ['退出全屏', '離開全螢幕', 'Exit full screen'],
    restore: ['向下还原', '還原視窗', 'Restore'],
    limit: ['最多 {0} 个字或表情', '最多 {0} 個字或表情', 'Up to {0} characters or emoji'],
    reload: ['重新载入', '重新載入', 'Reload'],
    initError: ['歌词舞台未能初始化。', '歌詞舞台無法啟動。', 'Couldn’t start Focus Lyrics.'],
  };

  // [name, texture, description] for zh-Hant, then en.
  const scenes = {
    cyber: ['賽博藍綢', '絲綢', '絲緞細紋沿藍綢收束，映出筆畫間的冷光', 'Blue silk', 'Satin', 'Cool light gathers in the folds of blue silk.'],
    cosmic: ['宇宙靛綢', '絲綢', '深靛紫綢起伏，銀灰字跡沿著綢紋舒展', 'Indigo', 'Satin', 'Silver letters unfurl along ripples of indigo silk.'],
    matrix: ['幽青矩陣', '絲綢', '翡翠青緞流動，玉灰筆畫映出青絲光澤', 'Jade', 'Satin', 'Jade silk casts a green sheen on the words.'],
    plasma: ['熾焰流綢', '絲綢', '金紅熾綢流動，暖灰字跡映著火光', 'Embers', 'Satin', 'Flame-red silk casts a glow inside each letter.'],
    neon: ['霓虹夜流', '流體', '橙藍交會的夜色在字緣映出冷暖雙光', 'Neon', 'Fluid', 'Orange and blue meet along the edges of the letters.'],
    inferno: ['熔炎潮浪', '波浪', '三重熔浪斜向湧動，字跡隨浪峰泛起暖光', 'Lava', 'Waves', 'Three waves of lava light the edges of the words.'],
    mystic: ['秘境紫煙', '煙霧', '紫煙層層迴旋，字跡自煙雲凝實再輕散', 'Violet', 'Smoke', 'Letters gather in violet smoke and fade into it.'],
    mono: ['墨韻素煙', '煙霧', '灰階煙墨卷舒，字跡映出宣紙上的墨色濃淡', 'Ink wash', 'Smoke', 'Grey ink drifts like smoke across rice paper.'],
    dream: ['夢境粉藍', '網格', '粉藍水彩柔霧，深色字跡如墨滴暈入紙面', 'Pastel', 'Mesh', 'Dark ink blooms on a soft pink and blue wash.'],
    borealis: ['北境極光', '極光', '青綠與靛藍光幕交疊，筆畫沿極光垂落', 'Aurora', 'Light', 'Strokes descend with folds of blue and green light.'],
    magma: ['熔核日蝕', '日蝕', '黑曜邊緣襯出字跡，熔金光弧與日冕一同旋轉', 'Eclipse', 'Corona', 'A golden arc circles the dark edges of the letters.'],
    lagoon: ['潟湖水紋', '水紋', '深海光斑嵌入筆畫，刻出清透的邊緣', 'Lagoon', 'Water', 'Pools of refracted light ripple through the words.'],
    andromeda: ['仙女星雲', '星雲', '星雲塵帶聚散成細粒，偶爾閃出雙色星芒', 'Nebula', 'Stars', 'Dust gathers and scatters in a two-tone star field.'],
    cathedral: ['穹頂光束', '光束', '光束自穹頂灑落，字頂隨光源移動泛起柔金', 'Skylight', 'Rays', 'Moving rays gild the tops of the letters.'],
    atlas: ['地形圖譜', '等高線', '銅金等高線嵌入筆畫，隨地勢浮現', 'Atlas', 'Contours', 'Fine copper contours trace the shape of each letter.'],
    reeded: ['長虹玻璃', '玻璃', '透亮玻璃映著白字', 'Fluted glass', 'Glass', 'White letters above luminous glass'],
    icecloud: ['冰藍雲煙', '煙霧', '雲煙凝成字，再輕輕散開', 'Blue smoke', 'Smoke', 'Smoke gathers into words and drifts away'],
    maelstrom: ['漩渦折光', '折面', '藍寶石切面滑合，筆畫保留冰晶稜光', 'Sapphire', 'Facets', 'Blue facets slide together with an icy glint.'],
    newsprint: ['報紙網點', '網點', '斜向網點暈開，留下鉛印般的字跡', 'Newsprint', 'Halftone', 'Halftone dots bleed into the grain of printed type.'],
    spectrum: ['色散稜鏡', '稜鏡', '三色光線聚焦，停留時映出淡淡珠光', 'Spectrum', 'Prism', 'Split colours merge into a pearly sheen.'],
    sahara: ['撒哈拉沙丘', '沙丘', '流沙沿沙脊聚成字，退場時隨風遠去', 'Sahara', 'Dunes', 'Fine sand gathers into words and blows away.'],
    twilight: ['暮色地平線', '地平線', '字跡自暮色地平線升起，下緣映出紫光', 'Twilight', 'Horizon', 'Letters rise above the horizon with a violet glow.'],
    mist: ['薄霧', '薄霧', '深藍霧團緩緩翻湧，灰白筆畫從霧中浮現', 'Mist', 'Mist', 'Pale strokes surface in rolling blue mist.'],
    gold: ['星塵', '星塵', '星塵染上專輯的顏色，換句時從字間飛掠而過', 'Stardust', 'Stardust', 'Stars take on the album colours and streak past as each line changes.'],
    photon: ['銀塵', '銀纖', '銀絲斜斜織成筆畫，換句時沿原路抽離', 'Silver', 'Threads', 'Fine silver threads weave and unravel with each line.'],
    dusk: ['餘暉', '流體', '紅橙流光疊出斜向光帶，暖灰字跡沿光邊浮現', 'Sunset', 'Fluid', 'Letters appear at the edge of orange and red light.'],
    tide: ['夜潮', '流體', '青藍水光從兩側漫入，分開的筆畫緩緩合攏', 'Night tide', 'Fluid', 'Teal light rolls in as split strokes come together.'],
    amber: ['琥珀', '水紋', '琥珀色水紋掃過字面，留下深色刻痕', 'Amber', 'Water', 'Amber ripples sweep over dark, etched letters.'],
    sea: ['海光', '淺海實景', '柔光掠過清藍淺海，水紋緩緩拂過海底', 'Sunlit sea', 'Film', 'Sunlight ripples across a clear, shallow seabed.'],
  };

  // Short zh-Hans label, then [short label, full label, description] per locale.
  const inks = {
    auto: ['自动匹配', '自動搭配', '場景搭配', '依場景選擇字體材質和進出場效果', 'Auto', 'By scene', 'Match the texture and motion to the background'],
    silk: ['织绸', '織綢', '織綢流韻', '絲緞細紋隨綢浪收束，映出流光', 'Silk', 'Silk', 'Shimmering strokes follow the folds of silk'],
    stardust: ['星尘', '星塵', '星塵粒子', '粒子散開，再聚成下一句', 'Dust', 'Stardust', 'Particles scatter and form the next line'],
    mist: ['雾凝', '霧凝', '霧凝煙散', '層層霧氣凝實，退場時散成柔霧', 'Mist', 'Mist', 'Words emerge from mist and dissolve into it'],
    prism: ['折光', '折光', '折光玻璃', '玻璃稜紋、切面與水紋映入筆畫', 'Glass', 'Glass', 'Strokes refract light like glass and water'],
    curtain: ['光帘', '光簾', '光簾垂瀑', '極光垂落，光線沿字頂流動', 'Rays', 'Light rays', 'A curtain of light falls across the words'],
    corona: ['蚀环', '蝕環', '蝕環等高', '日蝕金弧旋轉，刻出銅色等高線', 'Halo', 'Halo', 'Golden arcs trace copper contours'],
    press: ['活版', '活版', '活版網點', '斜向網點暈染成鉛印字跡', 'Print', 'Letterpress', 'Halftone dots blend into printed letters'],
    fiber: ['银纤', '銀纖', '銀纖織縷', '銀絲斜向織字，退場時抽離', 'Thread', 'Threads', 'Silver threads weave and unravel'],
  };

  const collections = {
    sky: ['星空與天光', 'Sky'],
    nature: ['花草與天氣', 'Nature'],
    daily: ['日常與生靈', 'Everyday'],
    music: ['旋律與舞步', 'Music'],
    feelings: ['心事與時光', 'Feelings'],
  };

  const motifs = {
    meteor: ['流星', 'Meteor'],
    wish: ['許願', 'Make a wish'],
    fireworks: ['煙花', 'Fireworks'],
    sparkler: ['仙女棒', 'Sparkler'],
    rainbow: ['彩虹', 'Rainbow'],
    neon: ['霓虹燈', 'Neon lights'],
    planet: ['星球', 'Planet'],
    galaxy: ['銀河', 'Galaxy'],
    space: ['宇宙', 'Universe'],
    stars: ['星星', 'Stars'],
    starlight: ['星光', 'Starlight'],
    brighten: ['點亮', 'Light up'],
    beam: ['光束', 'Beam'],
    sunlight: ['陽光', 'Sunlight'],
    moonlight: ['月光', 'Moonlight'],
    aurora: ['極光', 'Aurora'],
    sunrise: ['日出', 'Sunrise'],
    sunset: ['日落', 'Sunset'],
    sun: ['太陽', 'Sun'],
    moon: ['月亮', 'Moon'],
    'full-moon': ['圓月', 'Full moon'],
    night: ['夜色', 'Night'],
    lightning: ['閃電', 'Lightning'],
    thunder: ['雷聲', 'Thunder'],
    butterfly: ['蝴蝶', 'Butterfly'],
    wings: ['翅膀', 'Wings'],
    wind: ['風', 'Wind'],
    leaves: ['落葉', 'Autumn leaves'],
    rose: ['玫瑰', 'Rose'],
    sunflower: ['向日葵', 'Sunflower'],
    'cherry-blossom': ['櫻花', 'Cherry blossom'],
    tulip: ['鬱金香', 'Tulip'],
    lotus: ['荷花', 'Lotus'],
    flower: ['花開', 'Bloom'],
    bouquet: ['花束', 'Bouquet'],
    snow: ['雪花', 'Snowflake'],
    snowman: ['雪人', 'Snowman'],
    rain: ['雨', 'Rain'],
    tears: ['眼淚', 'Tears'],
    umbrella: ['雨傘', 'Umbrella'],
    cloud: ['雲朵', 'Cloud'],
    fog: ['霧', 'Fog'],
    waves: ['海浪', 'Waves'],
    seashell: ['貝殼', 'Seashell'],
    drop: ['水滴', 'Water drop'],
    fall: ['飄落', 'Drifting down'],
    flame: ['火焰', 'Flame'],
    candle: ['燭火', 'Candle'],
    lantern: ['燈籠', 'Lantern'],
    lamplight: ['燈火', 'Lamplight'],
    coffee: ['咖啡', 'Coffee'],
    'milk-tea': ['奶茶', 'Milk tea'],
    tea: ['茶', 'Tea'],
    wine: ['紅酒', 'Wine'],
    toast: ['乾杯', 'Cheers'],
    beer: ['啤酒', 'Beer'],
    bubbles: ['泡泡', 'Bubbles'],
    soda: ['汽水', 'Soda'],
    lemon: ['檸檬', 'Lemon'],
    summer: ['盛夏', 'Summer'],
    cat: ['貓', 'Cat'],
    dog: ['狗', 'Dog'],
    rabbit: ['兔子', 'Rabbit'],
    bear: ['小熊', 'Teddy bear'],
    music: ['旋律', 'Melody'],
    headphones: ['耳機', 'Headphones'],
    guitar: ['吉他', 'Guitar'],
    piano: ['鋼琴', 'Piano'],
    violin: ['小提琴', 'Violin'],
    microphone: ['麥克風', 'Microphone'],
    'ferris-wheel': ['摩天輪', 'Ferris wheel'],
    carousel: ['旋轉木馬', 'Carousel'],
    dance: ['跳舞', 'Dance'],
    spin: ['轉圈', 'Spin'],
    hug: ['擁抱', 'Hug'],
    hands: ['牽手', 'Hold hands'],
    heartbreak: ['心碎', 'Heartbreak'],
    glass: ['碎玻璃', 'Broken glass'],
    'paper-plane': ['紙飛機', 'Paper plane'],
    'love-letter': ['情書', 'Love letter'],
    letter: ['信封', 'Envelope'],
    dream: ['夢境', 'Dream'],
    sleep: ['晚安', 'Good night'],
    phone: ['來電', 'Phone call'],
    bell: ['鈴聲', 'Bell'],
    message: ['訊息', 'Text message'],
    secret: ['秘密', 'Secret'],
    luck: ['好運', 'Good luck'],
    koi: ['錦鯉', 'Koi'],
    'red-packet': ['紅包', 'Red envelope'],
    heartbeat: ['心跳', 'Heartbeat'],
    love: ['心動', 'Love'],
    clock: ['時鐘', 'Clock'],
    time: ['時光', 'Time'],
  };

  const samples = {
    meteor: [
      ['流星 · 煙花', '流星掠過，煙花接力綻放。', ['流星從屋頂劃過，', '遠處的煙花才剛醒來']],
      ['Meteor · Fireworks', 'A meteor passes before the fireworks bloom.', ['A meteor skims the roof, ', 'then fireworks wake the town']],
    ],
    sunrise: [
      ['日出 · 日落', '日出和日落共用暖陽效果，各有自己的表情。', ['日出時你還在，', '日落後只剩我的影子']],
      ['Sunrise · Sunset', 'Watch the light change from sunrise to sunset.', ['At sunrise you were here, ', 'at sunset just my shadow']],
    ],
    brighten: [
      ['點亮 · 燈火', '先點亮文字，遠處再升起燈火。', ['遠方亮起', '微弱卻篤定的燈火']],
      ['Light up · Lamplight', 'The letters light up before the lamp appears.', ['You light up the room, ', 'I stay in the lamplight']],
    ],
    beam: [
      ['光束 · 星光', '光束沿著字落下，星光隨後閃動。', ['那束光落在你肩上，', '把星光留在我眼裡']],
      ['Beam · Starlight', 'A beam falls and the stars begin to blink.', ['A beam on your shoulder, ', 'starlight in my eyes']],
    ],
    wind: [
      ['晚風 · 雲朵 · 海浪', '晚風先拂過文字，雲朵和海浪接著出現。', ['晚風掠過雲朵，', '我在海浪裡聽見你']],
      ['Wind · Clouds · Waves', 'Wind, clouds and waves appear in sequence.', ['Wind moves the clouds, ', 'I hear you in the waves']],
    ],
    rose: [
      ['玫瑰 · 向日葵', '兩朵花共用花瓣飄落的效果，各有自己的表情。', ['我把玫瑰別在衣襟，', '向日葵還朝著你']],
      ['Rose · Sunflower', 'Two flowers share the same falling petals.', ['A rose on my coat, ', 'a sunflower turned to you']],
    ],
    rainbow: [
      ['彩虹 · 蝴蝶', '彩虹展開，蝴蝶隨後飛過指尖。', ['彩虹升過街角，', '蝴蝶停在你指尖']],
      ['Rainbow · Butterfly', 'A butterfly follows the arc of the rainbow.', ['A rainbow over town, ', 'a butterfly on your hand']],
    ],
    milkTea: [
      ['奶茶 · 咖啡', '奶茶帶著小珍珠，咖啡杯口升起熱氣。', ['奶茶捧在手裡，', '窗邊的咖啡剛剛沖好']],
      ['Milk tea · Coffee', 'Watch the tea pearls and the steam from the cup.', ['Milk tea in my hands, ', 'fresh coffee by the window']],
    ],
    cat: [
      ['小貓 · 小狗 · 燈籠', '貓狗分別出現，燈籠隨後亮起。', ['小貓追著小狗，', '一路跑到燈籠下面']],
      ['Cat · Dog · Lantern', 'The lantern lights up after the pets appear.', ['The cat chased the dog ', 'under a lantern']],
    ],
    guitar: [
      ['吉他 · 鋼琴', '吉他和鋼琴各自帶出一段音符。', ['吉他彈過這一段，', '鋼琴留給沒說的那句']],
      ['Guitar · Piano', 'Each instrument plays its own notes.', ['The guitar takes this verse, ', 'the piano gets my silence']],
    ],
    piano: [
      ['Piano · Guitar', '在同一句英文歌詞中觸發鋼琴和吉他。', ['The piano keeps your place, ', 'my guitar keeps the tune']],
      ['Piano · Guitar', 'Try the same instruments in reverse order.', ['The piano keeps your place, ', 'my guitar keeps the tune']],
    ],
    wheel: [
      ['摩天輪 · 跳舞', '摩天輪和舞者各自旋轉。', ['摩天輪還沒停，', '我陪你在月台跳舞']],
      ['Ferris wheel · Dance', 'The wheel and the dancer each turn in time.', ['The Ferris wheel turns ', 'as we dance on the platform']],
    ],
    letter: [
      ['情書 · 紙飛機', '情書和紙飛機隨歌詞依序飛出。', ['把情書悄悄折成', '紙飛機，', '明天再寄給你']],
      ['Love letter · Paper plane', 'The letter flies first, then the paper plane.', ['Fold my love letter ', 'into a paper plane ', 'for tomorrow']],
    ],
    tears: [
      ['眼淚 · 細雨', '眼淚和細雨共用滴落的效果，各有自己的表情。', ['眼淚落在袖口，', '細雨落在沒人的街']],
      ['Tears · Rain', 'Two different drops fall in the same rhythm.', ['Tears on my sleeve, ', 'rain on the empty street']],
    ],
    heart: [
      ['心跳 · 時鐘', '先看到心跳，再看到歌詞裡的時鐘。', ['心跳比時鐘要慢，', '像你還會回來']],
      ['Heartbeat · Clock', 'Compare the pulse with the ticking clock.', ['My heartbeat trails the clock ', 'as if you might return']],
    ],
    planet: [
      ['星球 · 擁抱', '星球繞行後接上擁抱。', ['在另一顆星球上，', '你有沒有擁抱過我']],
      ['Planet · Hug', 'A spinning planet gives way to a hug.', ['On another planet ', 'did you hug me once']],
    ],
    snow: [
      ['初雪 · 櫻花', '初雪飄落，櫻花接著散開。', ['初雪先落在月台，', '櫻花再替你回來']],
      ['Snow · Cherry blossom', 'Snow falls before the petals drift apart.', ['Snow falls on the platform, ', 'cherry blossoms come back']],
    ],
    flame: [
      ['火焰 · 燈籠', '火焰和燈籠各自升起。', ['火焰熄在窗前，', '燈籠還和昨晚一樣紅']],
      ['Flame · Lantern', 'A flame and a lantern rise in turn.', ['The flame went out, ', 'the lantern still hangs red']],
    ],
    headphones: [
      ['耳機 · 晚安', '耳機帶出音符，晚安輕輕收尾。', ['分我一隻耳機，', '把最後一首留給晚安']],
      ['Headphones · Good night', 'A musical note fades into a good night wish.', ['Share your headphones, ', 'let me say good night']],
    ],
    heartbreak: [
      ['心碎 · 電話', '心碎的碎片散開，電話隨後響起。', ['把心碎藏在抽屜裡，', '等你的電話陷入寂靜']],
      ['Heartbreak · Phone', 'A phone rings after the pieces scatter.', ['I hid my heartbreak away ', 'and waited by the phone']],
    ],
  };

  let language = 0;

  function setLanguage(value) {
    const next = /^en(?:-|$)/i.test(value) ? 2 : /^zh-(Hant|TW|HK|MO)(?:-|$)/i.test(value) ? 1 : 0;
    if (next === language) return false;
    language = next;
    return true;
  }

  function t(key, value) {
    const template = copy[key]?.[language] ?? key;
    return value === undefined ? template : template.replace('{0}', () => String(value));
  }

  function localizeDocument(root) {
    root.documentElement.lang = ['zh-Hans', 'zh-Hant', 'en'][language];
    for (const el of root.querySelectorAll('[data-i18n]')) el.textContent = t(el.dataset.i18n);
    for (const attr of ['title', 'aria-label', 'aria-description', 'placeholder']) {
      const key = 'data-i18n-' + attr;
      for (const el of root.querySelectorAll('[' + key + ']')) el.setAttribute(attr, t(el.getAttribute(key)));
    }
  }

  function stage(item) {
    const labels = scenes[item.id];
    if (!language || !labels) return item;
    const i = language === 1 ? 0 : 3;
    return { name: labels[i], texture: labels[i + 1], note: labels[i + 2] };
  }

  function ink(item) {
    const labels = inks[item.id];
    if (!language || !labels) return { ...item, short: labels?.[0] || item.label };
    const i = language === 1 ? 1 : 4;
    return { short: labels[i], label: labels[i + 1], desc: labels[i + 2] };
  }

  function collection(item) {
    return collections[item.id]?.[language - 1] || item.label;
  }

  function motif(item) {
    return motifs[item.id]?.[language - 1] || item.label;
  }

  function sample(item) {
    const localized = samples[item.id]?.[language - 1];
    if (!localized) return item;
    const [label, description, parts] = localized;
    return { label, description, parts };
  }

  window.focusText = { setLanguage, t, localizeDocument, stage, ink, collection, motif, sample };
})();
