import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import test from 'node:test';

function player(cues) {
  const window = {};
  const url = new URL('../src/AFMediaBar/Assets/Focus/gold-music.js', import.meta.url);
  new Function('window', readFileSync(url, 'utf8'))(window);
  const engine = window.focusGoldMusic;
  const media = { isPlaying: true, trackId: 3 };
  const requests = [];
  const host = { postMessage: m => requests.push(m) };
  const lines = (cues ?? ['听风就好', '让光流过', '天刚亮', '去远方', '听风，就好！', '让光流过', '听风就好'])
    .map((cue, i) => typeof cue === 'string' ? { text: cue, start: i * 4, end: i * 4 + 4 } : cue);
  const draw = (now, index, low, position) => engine.frame(host, media, lines, index, now, low, position);
  const reply = (now, pulse, trackId = media.trackId) => engine.accept({ trackId, pulse }, now);
  return { media, draw, reply, requests };
}

const beat = { energy: .8, kick: .9, spark: .6, lift: 0 };

function listen(cues, index, sound = beat) {
  const { draw, reply } = player(cues);
  for (let i = 0; i < 50; i++) {
    draw(i * 34, index);
    reply(i * 34 + 1, sound);
  }
  return draw(1700, index);
}

test('the first and later refrain respond to music, isolated repeats and silence stay at cruise', () => {
  for (const i of [0, 1, 4, 5]) assert.ok(listen(undefined, i).drive > .8);
  for (const i of [2, 3, 6]) assert.equal(listen(undefined, i).drive, 0);
  assert.equal(listen(undefined, 0, { energy: 0 }).drive, 0);
  assert.ok(listen([], undefined, { ...beat, lift: 1 }).drive > .9);
});

test('slightly changed words still identify both renditions, including the first chorus', () => {
  const cn = ['我在等你经过', '等到天色放晴', '一只白鸽', '掠过屋顶', '我在等你走过', '等到天空放晴'];
  const en = ['Across the bay', 'I see the light', 'Midnight', 'The street is quiet',
    'Across a bay', 'I see those lights!'];
  const short = ['风吹柳梢', '月映窗前', '夜里', '人归来', '春风吹柳梢', '月照窗前'];
  for (const cues of [cn, en, short]) {
    for (const i of [0, 1, 4, 5]) assert.ok(listen(cues, i).drive > .65, cues[i]);
    for (const i of [2, 3]) assert.equal(listen(cues, i).drive, 0);
  }
});

test('an inserted backing line belongs to the matching phrase; inconsistent timing does not', () => {
  const cues = ['窗外下起了雨', '我在听风说话', '整座城市', '晚点的火车', '窗外下起了雨', '啊', '我在听风说话']
    .map((text, i) => ({ text, start: i * 4, end: i * 4 + 4 }));
  cues[4].end = 19;
  cues[5] = { text: '啊', start: 19, end: 20 };
  cues[6] = { ...cues[6], start: 20, end: 24 };
  for (const i of [0, 1, 4, 5, 6]) assert.ok(listen(cues, i).drive > .8);
  cues[6].start = 22.5;
  assert.equal(listen(cues, 0).drive, 0);
  cues[6].start = 20;
  cues[0].end = .8;
  assert.equal(listen(cues, 0).drive, 0);
});

test('honour section labels, ignoring a repeated verse and limiting changes from loudness alone', () => {
  const lines = ['[Verse 1]', '水从山前过', '人向北方走', '【副歌】', '风来时请听我说', '[Verse 2]', '水从山前过', '人向北方走'];
  assert.ok(listen(lines, 4).drive > .92);
  assert.equal(listen(lines, 1).drive, 0);
  assert.ok(listen(lines, 6, { ...beat, lift: 1 }).drive < .3);
  assert.ok(listen(['[Chorus: solo]', 'An unrepeated coda'], 1).drive > .92);
  assert.ok(listen(['A loud verse'], 0, { ...beat, lift: 1 }).drive < .6);
});

test('a chant, a lone lyric or a duplicated long verse should not look like a full chorus', () => {
  for (const lines of [
    ['啦啦啦', '哒哒哒', '哦', '啦啦啦', '哒哒哒'],
    ['我坐在车站', '一个人看海', '我等一片云', '又过了一天', '我坐在车站', '晚风带着沙', '我等一片云'],
    ['转角遇见你', '沿着路灯走', '空空的路口', '转角遇见你', '今夜一个人']
  ]) assert.equal(listen(lines, 0).drive, 0);
  const verse = Array.from({ length: 16 }, (_, i) => 'The memory of autumn ' + i);
  assert.ok(listen([...verse, ...verse], 7).drive < .35);
});

test('smooth energy follows playback, seeks discard the prior pose, silent samples cannot move the stage', () => {
  const { draw, reply } = player();
  draw(0, 0, false, 0);
  reply(1, beat);
  const frame = draw(34, 0, false, .034);
  assert.ok(frame.energy > 0 && frame.energy < beat.energy && frame.kick > frame.energy);
  for (const value of Object.values(draw(68, 3, false, 12))) assert.equal(value, 0);
  const muted = listen(undefined, 0, { ...beat, lift: 1, energy: 0 });
  for (const value of Object.values(muted)) assert.equal(value, 0);
});

test('one audio read in flight, late and wrong-song replies cannot energize another track', () => {
  const { draw, reply, requests, media } = player();
  for (let t = 0; t < 250; t += 8) draw(t, 0);
  assert.deepEqual(requests, [{ type: 'focusPulse', trackId: 3 }]);
  reply(248, beat);
  assert.equal(draw(260, 0).kick, 0);
  reply(261, beat, 22);
  assert.equal(draw(268, 0).kick, 0);
  reply(269, beat);
  const active = draw(282, 0);
  assert.ok(active.kick > .2 && active.spark > .1);
  media.isPlaying = false;
  const n = requests.length;
  assert.deepEqual(draw(1200, 1), active);
  assert.equal(requests.length, n);
  media.isPlaying = true;
  assert.equal(draw(1300, 1).kick, 0);
  media.trackId++;
  reply(1306, beat, 3);
  assert.equal(draw(1310, 1).kick, 0);
});

test('low tier limits sampling and a stalled host coasts down to the original flight', () => {
  const { draw, reply, requests } = player();
  for (let t = 0; t < 1000; t += 10) {
    draw(t, 0, true);
    reply(t + 1, beat);
  }
  assert.equal(requests.length, 20);
  assert.ok(draw(1000, 0, true).drive > .6);
  for (let t = 1050; t < 2600; t += 50) draw(t, 0, true);
  assert.ok(draw(2600, 0, true).drive < .01);
});

test('BUG-948 unsupported players send no pulse messages and can hand off to a music player', () => {
  const { media, draw, requests, reply } = player();
  media.canFollowAudio = false;
  for (let i = 0; i < 300; i++) assert.equal(draw(i * 16, 0, false, 0).energy, 0);
  assert.equal(requests.length, 0);
  media.canFollowAudio = true;
  draw(4800, 0, false, 0);
  assert.equal(requests.length, 1);
  reply(4805, beat);
  assert.ok(draw(4816, 0, false, 0).energy > 0);
  media.canFollowAudio = false;
  assert.equal(draw(4832, 0, false, 0).energy, 0);
  assert.equal(requests.length, 1);
});
