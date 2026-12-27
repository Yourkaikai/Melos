import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
const read = file => readFileSync(new URL('../website/src/' + file, import.meta.url), 'utf8');

test('Bug1144: wheel deltas accumulate and reach exact mute, starting the water at the prior value', () => {
  const source = read('components/MelosCapsule.tsx');
  const body = source.slice(source.indexOf('let remainder'), source.indexOf('clearTimeout(timer)'));
  const first = [];
  const current = {current:{volume:.15, changeVolume() {}}};
  const wheel = Function('current','scrollChoreographer','hasText','setWaterStart',
    body.replace('e: WheelEvent', 'e') + '} return wheel;')(current, {}, true, fn => first.push(fn()));
  const event = {deltaX:0,deltaY:1,deltaMode:0,timeStamp:10,shiftKey:false,preventDefault(){}};
  for(let i=0; i<99; i++) wheel(event);
  assert.equal(first.length,0);
  for(let i=0; i<201; i++) wheel(event);
  assert.deepEqual(first,[15,10,5]);
  assert.equal(current.current.volume,0);
  assert.match(read('components/WaterOpticsVolume.tsx'), /triggerVolume\(initialVolume, 0, true\)/);
});

test('Bug1145: progress hit area and errors remain clear of transport', () => {
  assert.match(read('styles/horizon.css'), /\.native-progress \{\s*cursor: pointer;\s*top: 84%/);
  assert.match(read('styles/tokens.css'), /dock-note\[data-error="true"\][^}]+100% \+ 12px/);
  const dock = read('components/PersistentTaskbar.tsx');
  assert.match(dock, /hidden=\{hidden\}/);
  assert.match(dock, /if \(!hidden\) return;\s*if \(expanded\) onCloseExpanded\(\);\s*if \(startOpen\) setStartOpen\(false\)/);
});
