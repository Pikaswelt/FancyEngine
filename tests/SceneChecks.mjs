import { readFileSync } from 'node:fs';
import { strict as assert } from 'node:assert';
import { Script, runInNewContext } from 'node:vm';

const renderer = readFileSync(new URL('../Desktop/Wallpaper/SceneRenderer.cs', import.meta.url), 'utf8');
const js = renderer.slice(renderer.indexOf('<script>') + 8, renderer.indexOf('</script>'));
new Script(js);
const resize = js.slice(js.indexOf('  let cw ='), js.indexOf('  // ---- Audio-Reaktivität'));
const frame = js.slice(js.indexOf('  function frame(ts)'), js.indexOf('    const dt = Math.min(0.05', js.indexOf('  function frame(ts)')));
assert.ok(resize.length && frame.length);
for (const hz of [60, 120, 144, 240]) {
  const state = {
    glCanvas: {}, uiCanvas: {}, count: 0,
    window: { innerWidth: 1920, innerHeight: 1080, devicePixelRatio: 1, addEventListener() {} }
  };
  runInNewContext(resize + frame + 'count++; } finally {} }', state);
  assert.equal(state.glCanvas.width, 1920);
  state.window.__feSceneEconomy(true);
  assert.equal(state.glCanvas.width, 1440);
  assert.equal(state.uiCanvas.height, 810);
  for (let i = 0; i < hz; i++) state.frame(i * 1000 / hz);
  assert.equal(state.count, 30);
  state.window.__feSceneEconomy(false);
  assert.equal(state.glCanvas.width, 1920);
  for (let i = 0; i < hz; i++) state.frame(1000 + i * 1000 / hz);
  assert.equal(state.count, 30 + hz);
}
console.log('Szenenprüfung bei 60, 120, 144 und 240 Hz erfolgreich.');
