using System.Text;
using System.Text.Json;

namespace FancyEngine;

public static partial class SceneWallpaper
{
    // ---------- Hardware-Accelerated WebGL2 + Canvas2D Scene Renderer ----------
    static string BuildMultiLayerSceneHtml(SceneRenderData data)
    {
        var opts = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull
        };
        string dataJson = JsonSerializer.Serialize(data, opts);
        string safeTitle = System.Net.WebUtility.HtmlEncode(data.Title);

        var fontCss = new StringBuilder();
        foreach (var f in data.Fonts)
        {
            fontCss.Append("@font-face{font-family:'").Append(f.Family).Append("';src:url('").Append(f.Src).Append("');font-display:swap;}\n");
        }

        const string template = """
<!DOCTYPE html>
<html lang="de">
<head>
<meta charset="utf-8"/>
<title>__TITLE__</title>
<style>
  __FONT_FACES__
  * { margin: 0; padding: 0; box-sizing: border-box; }
  html, body { width: 100%; height: 100%; overflow: hidden; background: __CLEAR__; }
  #videos { position: fixed; inset: 0; overflow: hidden; }
  #videos video { position: absolute; inset: -3%; width: 106%; height: 106%; object-fit: cover; pointer-events: none; }
  #gl, #ui { position: fixed; inset: 0; width: 100%; height: 100%; display: block; pointer-events: none; }
</style>
</head>
<body>
<div id="videos"></div>
<canvas id="gl"></canvas>
<canvas id="ui"></canvas>
<script>
(() => {
  const scene = __SCENE_JSON__;
  __WE_SHADER_TRANSPILER__
  __MODEL_RENDERER__
  let drawModels = null;
  const glCanvas = document.getElementById('gl');
  const uiCanvas = document.getElementById('ui');
  const uiCtx = uiCanvas.getContext('2d');
  const videoHost = document.getElementById('videos');

  let cw = window.innerWidth || 1920, ch = window.innerHeight || 1080, dpr = 1;
  let economy = false, nextFrame = 0;
  window.__feSceneEconomy = enabled => {
    if (economy === enabled) return;
    economy = enabled;
    nextFrame = 0;
    resize();
  };
  function resize() {
    dpr = Math.min(window.devicePixelRatio || 1, 2) * (economy ? 0.75 : 1);
    cw = window.innerWidth || 1920;
    ch = window.innerHeight || 1080;
    glCanvas.width = Math.round(cw * dpr);
    glCanvas.height = Math.round(ch * dpr);
    uiCanvas.width = Math.round(cw * dpr);
    uiCanvas.height = Math.round(ch * dpr);
  }
  window.addEventListener('resize', resize);
  resize();

  // ---- Audio-Reaktivität aus FancyEngine WASAPI Loopback ----
  let audioBass = 0, audioMid = 0, audioHigh = 0;
  let audioSpectrum128 = new Float32Array(128);
  const audioBufferSubs = [];
  if (window.wallpaperRegisterAudioListener) {
    window.wallpaperRegisterAudioListener(arr => {
      if (!arr || arr.length < 16) return;
      for (let i = 0; i < Math.min(128, arr.length); i++) audioSpectrum128[i] = arr[i] || 0;
      let b = 0, m = 0, hi = 0;
      for (let i = 0; i < 8; i++) b += (arr[i] || 0);
      for (let i = 8; i < 28; i++) m += (arr[i] || 0);
      for (let i = 28; i < 56; i++) hi += (arr[i] || 0);
      audioBass = audioBass * 0.72 + Math.min(1, b / 4) * 0.28;
      audioMid = audioMid * 0.72 + Math.min(1, m / 12) * 0.28;
      audioHigh = audioHigh * 0.72 + Math.min(1, hi / 16) * 0.28;
      for (const sub of audioBufferSubs) {
        const res = sub.res, step = Math.max(1, Math.floor(64 / res));
        for (let k = 0; k < res; k++) {
          let l = 0, r = 0;
          for (let j = 0; j < step; j++) { l += audioSpectrum128[k * step + j] || 0; r += audioSpectrum128[64 + k * step + j] || 0; }
          l /= step; r /= step;
          sub.left[k] = l; sub.right[k] = r; sub.average[k] = (l + r) * 0.5;
        }
      }
    });
  }

  // ---- Audio-Playlist-Manager (keine Überlappung innerhalb derselben Playlist, sofortiges Unmute & Resume!) ----
  const soundGroups = (scene.soundGroups || []).map(g => {
    const a = document.createElement('audio');
    a.preload = 'auto';
    a.dataset.feManual = '1';
    a.dataset.baseVolume = String(g.volume ?? 0.85);
    document.body.appendChild(a);
    const state = {
      spec: g,
      el: a,
      idx: g.mode === 'random' && g.tracks.length > 1 ? Math.floor(Math.random() * g.tracks.length) : 0,
      timer: null,
      started: false
    };
    function applyVol() {
      const m = !!window.__feMuted;
      const v = Math.max(0, Math.min(1, Number(window.__feVolume ?? 0.65) * (g.volume ?? 0.85)));
      a.muted = m;
      a.volume = v;
    }
    function playCurrent() {
      if (!g.tracks || g.tracks.length === 0) return;
      clearTimeout(state.timer);
      const src = g.tracks[state.idx % g.tracks.length];
      if (!a.getAttribute('src') || a.getAttribute('src') !== src) a.src = src;
      else a.currentTime = 0;
      a.loop = (g.tracks.length === 1 && g.mode !== 'single' && !(g.maxTime > 0));
      applyVol();
      state.started = true;
      if (!a.muted) a.play().catch(() => {});
    }
    const ctrl = {
      state, applyVol, playCurrent,
      play() { playCurrent(); },
      pause() { clearTimeout(state.timer); try { a.pause(); } catch {} },
      stop() { clearTimeout(state.timer); try { a.pause(); a.currentTime = 0; } catch {} },
      isPlaying() { return !a.paused && !a.ended; },
      get volume() { return g.volume ?? 0.85; },
      set volume(v) { g.volume = Math.max(0, Math.min(1, Number(v) || 0)); applyVol(); }
    };
    a.addEventListener('ended', () => {
      if (g.mode === 'single') return;
      if (g.tracks.length > 1) {
        if (g.mode === 'random') {
          let next = Math.floor(Math.random() * g.tracks.length);
          if (next === state.idx) next = (next + 1) % g.tracks.length;
          state.idx = next;
        } else {
          state.idx = (state.idx + 1) % g.tracks.length;
        }
      }
      const wait = (g.minTime || 0) + Math.random() * Math.max(0, (g.maxTime || 0) - (g.minTime || 0));
      if (wait > 0.05) state.timer = setTimeout(playCurrent, wait * 1000);
      else playCurrent();
    });
    if (g.startSilent && g.maxTime > 0) {
      const wait = (g.minTime || 0) + Math.random() * Math.max(0, g.maxTime - (g.minTime || 0));
      state.timer = setTimeout(playCurrent, wait * 1000);
    } else if (!g.startSilent) {
      playCurrent();
    }
    return ctrl;
  });

  function syncAllMediaAudio() {
    for (const sg of soundGroups) {
      sg.applyVol();
      if (!window.__feMuted && sg.state.started && sg.state.el.paused && !sg.state.el.ended) {
        sg.playCurrent();
      }
    }
    for (const l of runtimeLayers) {
      const v = l.domVideo || l.video;
      if (!v) continue;
      v.muted = !!window.__feMuted;
      v.volume = Math.max(0, Math.min(1, Number(window.__feVolume ?? 0.65)));
      if (v.paused) v.play().catch(() => { v.muted = true; v.play().catch(() => {}); });
    }
  }
  window.__feOnVolumeChange = syncAllMediaAudio;
  window.__feOnResume = syncAllMediaAudio;

  // ---- Wallpaper Engine SceneScript Runtime (Uhren, Datum, Audio-Skripte, dynamische Eigenschaften) ----
  class Vec2 {
    constructor(x = 0, y = 0) {
      if (typeof x === 'string') { const p = x.trim().split(/\s+/); this.x = +p[0] || 0; this.y = +p[1] || 0; }
      else if (x && typeof x === 'object') { this.x = +x.x || 0; this.y = +x.y || 0; }
      else { this.x = +x || 0; this.y = +y || 0; }
    }
    copy() { return new Vec2(this.x, this.y); }
    add(o) { return typeof o === 'number' ? new Vec2(this.x + o, this.y + o) : new Vec2(this.x + (o.x || 0), this.y + (o.y || 0)); }
    subtract(o) { return typeof o === 'number' ? new Vec2(this.x - o, this.y - o) : new Vec2(this.x - (o.x || 0), this.y - (o.y || 0)); }
    multiply(o) { return typeof o === 'number' ? new Vec2(this.x * o, this.y * o) : new Vec2(this.x * (o.x || 0), this.y * (o.y || 0)); }
    divide(o) { return typeof o === 'number' ? new Vec2(this.x / (o || 1), this.y / (o || 1)) : new Vec2(this.x / (o.x || 1), this.y / (o.y || 1)); }
    dot(o) { return this.x * (o.x || 0) + this.y * (o.y || 0); }
    distance(o) { return Math.hypot(this.x - (o.x || 0), this.y - (o.y || 0)); }
    mix(o, t) { return new Vec2(this.x + ((o.x || 0) - this.x) * t, this.y + ((o.y || 0) - this.y) * t); }
    lerp(o, t) { return this.mix(o, t); }
    rotate(rad) { const c = Math.cos(rad), s = Math.sin(rad); return new Vec2(this.x * c - this.y * s, this.x * s + this.y * c); }
    length() { return Math.hypot(this.x, this.y); }
    normalize() { const l = this.length() || 1; return new Vec2(this.x / l, this.y / l); }
    equals(o) { return !!o && Math.abs(this.x - (+o.x || 0)) < 1e-5 && Math.abs(this.y - (+o.y || 0)) < 1e-5; }
    toString() { return `${this.x} ${this.y}`; }
  }
  class Vec3 {
    constructor(x = 0, y = 0, z = 0) {
      if (typeof x === 'string') { const p = x.trim().split(/\s+/); this.x = +p[0] || 0; this.y = +p[1] || 0; this.z = +p[2] || 0; }
      else if (x && typeof x === 'object') { this.x = +x.x || 0; this.y = +x.y || 0; this.z = +x.z || 0; }
      else { this.x = +x || 0; this.y = +y || 0; this.z = +z || 0; }
    }
    copy() { return new Vec3(this.x, this.y, this.z); }
    add(o) { return typeof o === 'number' ? new Vec3(this.x + o, this.y + o, this.z + o) : new Vec3(this.x + (o.x || 0), this.y + (o.y || 0), this.z + (o.z || 0)); }
    subtract(o) { return typeof o === 'number' ? new Vec3(this.x - o, this.y - o, this.z - o) : new Vec3(this.x - (o.x || 0), this.y - (o.y || 0), this.z - (o.z || 0)); }
    multiply(o) { return typeof o === 'number' ? new Vec3(this.x * o, this.y * o, this.z * o) : new Vec3(this.x * (o.x || 0), this.y * (o.y || 0), this.z * (o.z || 0)); }
    divide(o) { return typeof o === 'number' ? new Vec3(this.x / (o || 1), this.y / (o || 1), this.z / (o || 1)) : new Vec3(this.x / (o.x || 1), this.y / (o.y || 1), this.z / (o.z || 1)); }
    dot(o) { return this.x * (o.x || 0) + this.y * (o.y || 0) + this.z * (o.z || 0); }
    cross(o) { return new Vec3(this.y * (o.z || 0) - this.z * (o.y || 0), this.z * (o.x || 0) - this.x * (o.z || 0), this.x * (o.y || 0) - this.y * (o.x || 0)); }
    distance(o) { return Math.hypot(this.x - (o.x || 0), this.y - (o.y || 0), this.z - (o.z || 0)); }
    mix(o, t) { return new Vec3(this.x + ((o.x || 0) - this.x) * t, this.y + ((o.y || 0) - this.y) * t, this.z + ((o.z || 0) - this.z) * t); }
    lerp(o, t) { return this.mix(o, t); }
    length() { return Math.hypot(this.x, this.y, this.z); }
    normalize() { const l = this.length() || 1; return new Vec3(this.x / l, this.y / l, this.z / l); }
    equals(o) { return !!o && Math.abs(this.x - (+o.x || 0)) < 1e-5 && Math.abs(this.y - (+o.y || 0)) < 1e-5 && Math.abs(this.z - (+o.z || 0)) < 1e-5; }
    toString() { return `${this.x} ${this.y} ${this.z}`; }
  }
  class Vec4 {
    constructor(x = 0, y = 0, z = 0, w = 1) {
      if (typeof x === 'string') { const p = x.trim().split(/\s+/); this.x = +p[0]||0; this.y = +p[1]||0; this.z = +p[2]||0; this.w = p[3]!=null?+p[3]:1; }
      else if (x && typeof x === 'object') { this.x = +x.x||0; this.y = +x.y||0; this.z = +x.z||0; this.w = x.w!=null?+x.w:1; }
      else { this.x = +x||0; this.y = +y||0; this.z = +z||0; this.w = +w; }
    }
    copy() { return new Vec4(this.x, this.y, this.z, this.w); }
    toString() { return `${this.x} ${this.y} ${this.z} ${this.w}`; }
  }
  const WEMath = {
    deg2rad: Math.PI / 180,
    rad2deg: 180 / Math.PI,
    mix: (a, b, t) => a + (b - a) * t,
    clamp: (v, lo, hi) => Math.max(lo, Math.min(hi, v)),
    smoothStep: (e0, e1, x) => { const t = Math.max(0, Math.min(1, (x - e0) / ((e1 - e0) || 1))); return t * t * (3 - 2 * t); },
    fract: x => x - Math.floor(x)
  };
  const WEColor = {
    rgb2hsv: c => {
      const r = c.x ?? c.r ?? 0, g = c.y ?? c.g ?? 0, b = c.z ?? c.b ?? 0;
      const max = Math.max(r, g, b), min = Math.min(r, g, b), d = max - min;
      let h = 0;
      if (d > 1e-6) {
        if (max === r) h = ((g - b) / d + (g < b ? 6 : 0)) / 6;
        else if (max === g) h = ((b - r) / d + 2) / 6;
        else h = ((r - g) / d + 4) / 6;
      }
      return new Vec3(h, max > 1e-6 ? d / max : 0, max);
    },
    hsv2rgb: c => {
      const h = (c.x ?? 0) * 6, s = c.y ?? 0, v = c.z ?? 0;
      const i = Math.floor(h), f = h - i, p = v * (1 - s), q = v * (1 - f * s), t = v * (1 - (1 - f) * s);
      const m = ((i % 6) + 6) % 6;
      const rgb = [[v,t,p],[q,v,p],[p,v,t],[p,q,v],[t,p,v],[v,p,q]][m];
      return new Vec3(rgb[0], rgb[1], rgb[2]);
    },
    normalizeColor: (r, g, b) => new Vec3(r / 255, g / 255, b / 255)
  };
  const scriptShared = {};
  const allCompiledScripts = [];
  const scriptUserProps = Object.assign({}, scene.userProps || {});
  const scriptStorage = {
    get(k, def) { try { const v = localStorage.getItem('fe_sc_' + k); return v != null ? JSON.parse(v) : def; } catch { return def; } },
    set(k, v) { try { localStorage.setItem('fe_sc_' + k, JSON.stringify(v)); } catch {} },
    delete(k) { try { localStorage.removeItem('fe_sc_' + k); } catch {} }
  };
  const scriptEngine = {
    frametime: 0.016,
    runtime: 0,
    timeOfDay: 0,
    canvasSize: new Vec2(scene.orthoW || 1920, scene.orthoH || 1080),
    screenResolution: new Vec2(window.innerWidth || 1920, window.innerHeight || 1080),
    userProperties: scriptUserProps,
    AUDIO_RESOLUTION_16: 16,
    AUDIO_RESOLUTION_32: 32,
    AUDIO_RESOLUTION_64: 64,
    registerAudioBuffers(res) {
      const r = res === 64 ? 64 : (res === 32 ? 32 : 16);
      const buf = { res: r, left: new Float32Array(r), right: new Float32Array(r), average: new Float32Array(r) };
      audioBufferSubs.push(buf);
      return buf;
    },
    setTimeout: (cb, ms) => window.setTimeout(cb, ms),
    setInterval: (cb, ms) => window.setInterval(cb, ms),
    clearTimeout: id => window.clearTimeout(id),
    clearInterval: id => window.clearInterval(id),
    isWallpaper: () => true,
    isRunningInEditor: () => false
  };
  const scriptInput = { cursorScreenPosition: new Vec2(0.5, 0.5), cursorWorldPosition: new Vec3(960, 540, 0), cursorLeftDown: false };
  const nodeNameMap = new Map();
  const nodeIdLayerMap = new Map();
  const scriptScene = {
    getLayer: nameOrId => {
      if (typeof nameOrId === 'number') return nodeIdLayerMap.get(nameOrId) || null;
      const n = nodeNameMap.get(nameOrId);
      return n ? (n._layerObj || n) : null;
    },
    enumerateLayers: () => Array.from(nodeIdLayerMap.values()),
    getLayerCount: () => nodeIdLayerMap.size,
    get bloom() { return !!scene.bloom; },
    set bloom(v) { scene.bloom = !!v; },
    get bloomstrength() { return scene.bloomStrength ?? 1.5; },
    set bloomstrength(v) { scene.bloomStrength = Number(v) || 0; },
    get bloomthreshold() { return scene.bloomThreshold ?? 0.65; },
    set bloomthreshold(v) { scene.bloomThreshold = Number(v) || 0; },
    get clearcolor() { return scene.clearColor || '#000000'; },
    set clearcolor(v) { if (typeof v === 'string') scene.clearColor = v; }
  };
  function createScriptProperties() {
    const props = {};
    const builder = {
      addCheckbox: (o, _l, v) => {
        const cfg = (typeof o === 'object' && o) ? o : { name: o, value: v };
        if (cfg.name) props[cfg.name] = Boolean(cfg.name in scriptUserProps ? scriptUserProps[cfg.name] : (cfg.value ?? false));
        return builder;
      },
      addSlider: (o, _l, v) => {
        const cfg = (typeof o === 'object' && o) ? o : { name: o, value: v };
        if (cfg.name) props[cfg.name] = Number(cfg.name in scriptUserProps ? scriptUserProps[cfg.name] : (cfg.value ?? cfg.min ?? 0));
        return builder;
      },
      addText: (o, _l, v) => {
        const cfg = (typeof o === 'object' && o) ? o : { name: o, value: v };
        if (cfg.name) props[cfg.name] = String(cfg.name in scriptUserProps ? scriptUserProps[cfg.name] : (cfg.value ?? ''));
        return builder;
      },
      addCombo: (o, _l, v) => {
        const cfg = (typeof o === 'object' && o) ? o : { name: o, value: v };
        if (cfg.name) {
          let val = cfg.name in scriptUserProps ? scriptUserProps[cfg.name] : cfg.value;
          if (val === undefined && Array.isArray(cfg.options) && cfg.options.length) val = cfg.options[0].value ?? cfg.options[0];
          props[cfg.name] = val ?? 0;
        }
        return builder;
      },
      addColor: (o, _l, v) => {
        const cfg = (typeof o === 'object' && o) ? o : { name: o, value: v };
        if (cfg.name) {
          const raw = cfg.name in scriptUserProps ? scriptUserProps[cfg.name] : (cfg.value ?? new Vec3(1, 1, 1));
          if (typeof raw === 'string') {
            const parts = raw.trim().split(/[ ,]+/).map(Number);
            props[cfg.name] = (parts.length >= 3 && parts.every(Number.isFinite))
              ? new Vec3(parts[0], parts[1], parts[2])
              : new Vec3(...parseHexRgb(raw));
          } else {
            props[cfg.name] = raw;
          }
        }
        return builder;
      },
      addFile: (o, _l, v) => {
        const cfg = (typeof o === 'object' && o) ? o : { name: o, value: v };
        if (cfg.name) props[cfg.name] = cfg.name in scriptUserProps ? scriptUserProps[cfg.name] : (cfg.value ?? '');
        return builder;
      },
      finish: () => props
    };
    return builder;
  }
  function compileSceneScript(src, layerObj) {
    if (!src || typeof src !== 'string') return null;
    try {
      const cleaned = src
        .replace(/^\s*['"]use strict['"];?/gm, '')
        .replace(/^\s*import\s+[\s\S]*?\s+from\s+['"][^'"]+['"];?/gm, '')
        .replace(/^\s*import\s+['"][^'"]+['"];?/gm, '')
        .replace(/\bexport\s+(async\s+)?function\b/g, '$1function')
        .replace(/\bexport\s+(let|var|const|class)\b/g, '$1')
        .replace(/\bexport\s+default\b/g, '');
      const fn = new Function('engine', 'input', 'thisLayer', 'thisScene', 'thisObject', 'shared', 'storage', 'localStorage', 'Vec2', 'Vec3', 'Vec4', 'WEColor', 'WEMath', 'createScriptProperties',
        `${cleaned}\nreturn {
          init: typeof init === 'function' ? init : null,
          update: typeof update === 'function' ? update : null,
          cursorEnter: typeof cursorEnter === 'function' ? cursorEnter : null,
          cursorLeave: typeof cursorLeave === 'function' ? cursorLeave : null,
          cursorMove: typeof cursorMove === 'function' ? cursorMove : null,
          cursorDown: typeof cursorDown === 'function' ? cursorDown : null,
          cursorUp: typeof cursorUp === 'function' ? cursorUp : null,
          cursorClick: typeof cursorClick === 'function' ? cursorClick : null,
          applyUserProperties: typeof applyUserProperties === 'function' ? applyUserProperties : null,
          mediaStatusChanged: typeof mediaStatusChanged === 'function' ? mediaStatusChanged : null,
          mediaPropertiesChanged: typeof mediaPropertiesChanged === 'function' ? mediaPropertiesChanged : null,
          mediaPlaybackChanged: typeof mediaPlaybackChanged === 'function' ? mediaPlaybackChanged : null,
          mediaTimelineChanged: typeof mediaTimelineChanged === 'function' ? mediaTimelineChanged : null,
          mediaThumbnailChanged: typeof mediaThumbnailChanged === 'function' ? mediaThumbnailChanged : null
        };`);
      const inst = fn(scriptEngine, scriptInput, layerObj, scriptScene, layerObj, scriptShared, scriptStorage, scriptStorage, Vec2, Vec3, Vec4, WEColor, WEMath, createScriptProperties);
      if (!inst) return null;
      const hasAny = Object.values(inst).some(v => typeof v === 'function');
      if (!hasAny) return null;
      const sc = Object.assign({ layerObj, inited: false, dead: false }, inst);
      allCompiledScripts.push(sc);
      return sc;
    } catch (e) {
      if (window.__feReportParity) window.__feReportParity('SCRIPT', 'ERROR', 'SCENESCRIPT_COMPILE_ERROR', 'SceneScript konnte nicht kompiliert werden.', e && e.message ? e.message : String(e), layerObj && layerObj.name ? layerObj.name : null);
      return null;
    }
  }
  function runSceneScript(sc, val) {
    if (!sc || sc.dead) return val;
    try {
      if (!sc.inited) { sc.inited = true; if (sc.init) { const iv = sc.init(val); if (iv !== undefined) val = iv; } }
      if (sc.update) { const uv = sc.update(val); if (uv !== undefined) val = uv; }
      return val;
    } catch (e) {
      sc.dead = true;
      if (window.__feReportParity) window.__feReportParity('SCRIPT', 'ERROR', 'SCENESCRIPT_RUNTIME_ERROR', 'SceneScript zur Laufzeit abgestürzt (deaktiviert).', e && e.message ? e.message : String(e), sc.layerObj && sc.layerObj.name ? sc.layerObj.name : null);
      return val;
    }
  }
  function broadcastScriptEvent(hook, payload) {
    for (const sc of allCompiledScripts) {
      if (sc.dead || !sc[hook]) continue;
      try { sc[hook](payload); } catch (e) {
        if (window.__feReportParity) window.__feReportParity('SCRIPT', 'WARN', 'SCENESCRIPT_HOOK_ERROR', 'SceneScript-Hook "' + hook + '" fehlgeschlagen.', e && e.message ? e.message : String(e), sc.layerObj && sc.layerObj.name ? sc.layerObj.name : null);
      }
    }
  }
  // Wire live WE property & media events into SceneScript!
  window.wallpaperPropertyListener = {
    applyUserProperties(props) {
      if (!props) return;
      const flat = {};
      for (const [k, v] of Object.entries(props)) {
        const val = (v && typeof v === 'object' && 'value' in v) ? v.value : v;
        scriptUserProps[k] = val;
        flat[k] = val;
      }
      broadcastScriptEvent('applyUserProperties', flat);
    },
    applyGeneralProperties() {}
  };
  if (window.wallpaperRegisterMediaStatusListener) window.wallpaperRegisterMediaStatusListener(e => broadcastScriptEvent('mediaStatusChanged', e));
  if (window.wallpaperRegisterMediaPropertiesListener) window.wallpaperRegisterMediaPropertiesListener(e => broadcastScriptEvent('mediaPropertiesChanged', e));
  if (window.wallpaperRegisterMediaPlaybackListener) window.wallpaperRegisterMediaPlaybackListener(e => broadcastScriptEvent('mediaPlaybackChanged', e));
  if (window.wallpaperRegisterMediaTimelineListener) window.wallpaperRegisterMediaTimelineListener(e => broadcastScriptEvent('mediaTimelineChanged', e));
  if (window.wallpaperRegisterMediaThumbnailListener) window.wallpaperRegisterMediaThumbnailListener(e => broadcastScriptEvent('mediaThumbnailChanged', e));

  // ---- Keyframe-Timeline-Auswertung (exakte 2D kubische Bezier-Kurve mit Newton-Raphson für fx/bx!) ----
  function evalChannel(keys, frame) {
    if (!keys || keys.length === 0) return null;
    if (frame <= keys[0].f) return keys[0].v;
    const last = keys[keys.length - 1];
    if (frame >= last.f) return last.v;
    let lo = 0, hi = keys.length - 1;
    while (lo + 1 < hi) {
      const mid = (lo + hi) >> 1;
      if (keys[mid].f <= frame) lo = mid; else hi = mid;
    }
    const k0 = keys[lo], k1 = keys[hi];
    const span = Math.max(0.0001, k1.f - k0.f);
    let u = (frame - k0.f) / span;
    if (k0.fx === 0 && k0.fy === 0 && k1.bx === 0 && k1.by === 0) {
      return k0.v + (k1.v - k0.v) * u;
    }
    const x0 = k0.f, x1 = k0.f + k0.fx, x2 = k1.f + k1.bx, x3 = k1.f;
    for (let it = 0; it < 5; it++) {
      const omt = 1 - u;
      const bx = omt * omt * omt * x0 + 3 * omt * omt * u * x1 + 3 * omt * u * u * x2 + u * u * u * x3;
      const dx = 3 * omt * omt * (x1 - x0) + 6 * omt * u * (x2 - x1) + 3 * u * u * (x3 - x2);
      if (Math.abs(dx) < 1e-6) break;
      u = Math.max(0, Math.min(1, u - (bx - frame) / dx));
    }
    const p0 = k0.v, p1 = k0.v + k0.fy, p2 = k1.v + k1.by, p3 = k1.v;
    const omt = 1 - u;
    return omt * omt * omt * p0 + 3 * omt * omt * u * p1 + 3 * omt * u * u * p2 + u * u * u * p3;
  }

  function evalTrack(track, tSec, def0, def1, def2) {
    if (!track) return [def0, def1, def2];
    const fps = track.fps || 30;
    const len = Math.max(1, track.length || 30);
    let f = tSec * fps;
    if (track.mode === 'single') {
      f = Math.min(len, f);
    } else if (track.mode === 'mirror') {
      const cyc = f % (len * 2);
      f = cyc <= len ? cyc : (len * 2 - cyc);
    } else {
      f = f % len;
    }
    const v0 = track.c0 ? evalChannel(track.c0, f) : null;
    const v1 = track.c1 ? evalChannel(track.c1, f) : null;
    const v2 = track.c2 ? evalChannel(track.c2, f) : null;
    return [v0 ?? def0, v1 ?? def1, v2 ?? def2];
  }

  function parseHexRgb(hex) {
    if (!hex || hex.length < 7) return [1, 1, 1];
    return [
      parseInt(hex.slice(1, 3), 16) / 255,
      parseInt(hex.slice(3, 5), 16) / 255,
      parseInt(hex.slice(5, 7), 16) / 255
    ];
  }

  // ---- Hierarchie-Knoten (Parent-Child-Transformationen 2D & 3D + SceneScript + Sound-Layer) ----
  const nodeMap = new Map();
  const soundById = new Map();
  for (const sg of soundGroups) {
    if (sg.state?.spec?.id != null) soundById.set(sg.state.spec.id, sg);
  }
  for (const n of (scene.nodes || [])) {
    const sg = soundById.get(n.id);
    const lo = {
      id: n.id,
      name: n.name || '',
      origin: new Vec3(n.x, n.y, n.z || 0),
      scale: new Vec3(n.scaleX, n.scaleY, n.scaleZ ?? 1),
      angles: new Vec3(n.angleX || 0, n.angleY || 0, n.angleRad || 0),
      alpha: n.alpha,
      visible: n.visible,
      color: n.color ? new Vec3(...parseHexRgb(n.color)) : new Vec3(1, 1, 1),
      size: new Vec2(0, 0),
      getParent: () => n.parentId != null ? (nodeIdLayerMap.get(n.parentId) || null) : null,
      getChildren: () => Array.from(nodeMap.values()).filter(c => c.parentId === n.id).map(c => c._layerObj),
      play: () => sg && sg.play(),
      pause: () => sg && sg.pause(),
      stop: () => sg && sg.stop(),
      isPlaying: () => sg ? sg.isPlaying() : false,
      get volume() { return sg ? sg.volume : 1; },
      set volume(v) { if (sg) sg.volume = v; }
    };
    n._layerObj = lo;
    n._baseOrigin = new Vec3(n.x, n.y, n.z || 0);
    n._baseScale = new Vec3(n.scaleX, n.scaleY, n.scaleZ ?? 1);
    n._baseAngles = new Vec3(n.angleX || 0, n.angleY || 0, n.angleRad || 0);
    n._baseAlpha = n.alpha;
    n._baseVisible = n.visible;
    n._originSc = compileSceneScript(n.originScript, lo);
    n._scaleSc = compileSceneScript(n.scaleScript, lo);
    n._angleSc = compileSceneScript(n.angleScript, lo);
    n._alphaSc = compileSceneScript(n.alphaScript, lo);
    n._colorSc = compileSceneScript(n.colorScript, lo);
    n._visSc = compileSceneScript(n.visibleScript, lo);
    nodeMap.set(n.id, n);
    nodeIdLayerMap.set(n.id, lo);
    if (n.name) nodeNameMap.set(n.name, n);
  }
  const worldCache = new Map();

  function getWorldTransform(nodeId, tSec, depth) {
    if (nodeId == null) return { x: 0, y: 0, z: 0, sx: 1, sy: 1, sz: 1, ax: 0, ay: 0, ang: 0, alpha: 1, vis: true };
    const cached = worldCache.get(nodeId);
    if (cached) return cached;
    if ((depth || 0) > 32) return { x: 0, y: 0, z: 0, sx: 1, sy: 1, sz: 1, ax: 0, ay: 0, ang: 0, alpha: 1, vis: true };
    const n = nodeMap.get(nodeId);
    if (!n) return { x: 0, y: 0, z: 0, sx: 1, sy: 1, sz: 1, ax: 0, ay: 0, ang: 0, alpha: 1, vis: true };

    const lo = n._layerObj;
    const vecDiff = (v, b) => !!v && typeof v === 'object' &&
      (Math.abs((+v.x || 0) - b.x) > 1e-5 || Math.abs((+v.y || 0) - b.y) > 1e-5 || Math.abs((+v.z || 0) - b.z) > 1e-5);
    const originChanged = vecDiff(lo.origin, n._baseOrigin);
    const scaleChanged = vecDiff(lo.scale, n._baseScale);
    const angChanged = vecDiff(lo.angles, n._baseAngles);
    const numOr = (v, fb) => { const n = +v; return Number.isFinite(n) ? n : fb; };
    const baseOx = originChanged ? numOr(lo.origin.x, 0) : n.x;
    const baseOy = originChanged ? numOr(lo.origin.y, 0) : n.y;
    const baseOz = originChanged ? numOr(lo.origin.z, 0) : (n.z || 0);
    const baseSx = scaleChanged ? numOr(lo.scale.x, 1) : n.scaleX;
    const baseSy = scaleChanged ? numOr(lo.scale.y, 1) : n.scaleY;
    const baseSz = scaleChanged ? numOr(lo.scale.z, 1) : (n.scaleZ ?? 1);
    const baseAx = angChanged ? numOr(lo.angles.x, 0) : (n.angleX || 0);
    const baseAy = angChanged ? numOr(lo.angles.y, 0) : (n.angleY || 0);
    const baseAng = angChanged ? numOr(lo.angles.z, 0) : (n.angleRad || 0);
    const baseAl = lo.alpha !== n._baseAlpha ? Math.max(0, Math.min(1, numOr(lo.alpha, 0))) : n.alpha;
    const baseVis = lo.visible !== n._baseVisible ? !!lo.visible : n.visible;

    let [lx, ly, lz] = evalTrack(n.originAnim, tSec, baseOx, baseOy, baseOz);
    let [lsx, lsy, lsz] = evalTrack(n.scaleAnim, tSec, baseSx, baseSy, baseSz);
    let [lax, lay, lang] = evalTrack(n.angleAnim, tSec, baseAx, baseAy, baseAng);
    let [la] = evalTrack(n.alphaAnim, tSec, baseAl, 1, 1);
    let lvis = baseVis;

    if (n._originSc) { const r = runSceneScript(n._originSc, new Vec3(lx, ly, lz)); if (r && typeof r === 'object') { lx = numOr(r.x, 0); ly = numOr(r.y, 0); lz = numOr(r.z, 0); } }
    if (n._scaleSc) { const r = runSceneScript(n._scaleSc, new Vec3(lsx, lsy, lsz)); if (r && typeof r === 'object') { lsx = numOr(r.x, 1); lsy = numOr(r.y, 1); lsz = numOr(r.z, 1); } }
    if (n._angleSc) { const r = runSceneScript(n._angleSc, new Vec3(lax, lay, lang)); if (r && typeof r === 'object') { lax = numOr(r.x, 0); lay = numOr(r.y, 0); lang = numOr(r.z, 0); } else if (typeof r === 'number' && Number.isFinite(r)) lang = r; }
    if (n._alphaSc) { const r = runSceneScript(n._alphaSc, la); if (typeof r === 'number' && isFinite(r)) la = Math.max(0, Math.min(1, r)); }
    if (n._colorSc) { const r = runSceneScript(n._colorSc, lo.color); if (r && typeof r === 'object') lo.color = new Vec3(+r.x || 0, +r.y || 0, +r.z || 0); }
    if (n._visSc) { const r = runSceneScript(n._visSc, lvis); lvis = !!r; }

    if (lo.origin instanceof Vec3) { lo.origin.x = lx; lo.origin.y = ly; lo.origin.z = lz; } else lo.origin = new Vec3(lx, ly, lz);
    n._baseOrigin.x = lx; n._baseOrigin.y = ly; n._baseOrigin.z = lz;
    if (lo.scale instanceof Vec3) { lo.scale.x = lsx; lo.scale.y = lsy; lo.scale.z = lsz; } else lo.scale = new Vec3(lsx, lsy, lsz);
    n._baseScale.x = lsx; n._baseScale.y = lsy; n._baseScale.z = lsz;
    if (lo.angles instanceof Vec3) { lo.angles.x = lax; lo.angles.y = lay; lo.angles.z = lang; } else lo.angles = new Vec3(lax, lay, lang);
    n._baseAngles.x = lax; n._baseAngles.y = lay; n._baseAngles.z = lang;
    lo.alpha = la; n._baseAlpha = la;
    lo.visible = lvis; n._baseVisible = lvis;

    let res;
    if (n.parentId != null && n.parentId !== nodeId && nodeMap.has(n.parentId)) {
      const p = getWorldTransform(n.parentId, tSec, (depth || 0) + 1);
      const ca = Math.cos(p.ang), sa = Math.sin(p.ang);
      const rx = lx * p.sx, ry = ly * p.sy;
      res = {
        x: p.x + rx * ca - ry * sa,
        y: p.y + rx * sa + ry * ca,
        z: p.z + lz * p.sz,
        sx: p.sx * lsx,
        sy: p.sy * lsy,
        sz: p.sz * lsz,
        ax: p.ax + lax,
        ay: p.ay + lay,
        ang: p.ang + lang,
        alpha: p.alpha * la,
        vis: p.vis && lvis
      };
    } else {
      res = { x: lx, y: ly, z: lz, sx: lsx, sy: lsy, sz: lsz, ax: lax, ay: lay, ang: lang, alpha: la, vis: lvis };
    }
    worldCache.set(nodeId, res);
    return res;
  }

  function getNodeTransform3D(nodeId, tSec) {
    if (!nodeMap.has(nodeId)) return null;
    const w = getWorldTransform(nodeId, tSec);
    return { origin: [w.x, w.y, w.z], scale: [w.sx, w.sy, w.sz], angles: [w.ax, w.ay, w.ang], alpha: w.alpha, vis: w.vis };
  }
  try { if (scene.meshes && scene.meshes.length) drawModels = renderModels(scene, getNodeTransform3D); } catch (error) {
    console.warn(error);
    if (window.__feReportParity) window.__feReportParity('MODEL_3D', 'ERROR', 'MODEL_INIT_ERROR', '3D-Modell-Renderer konnte nicht initialisiert werden.', error && error.message ? error.message : String(error));
  }

  // ---- 1:1 Wallpaper Engine Puppet (.mdl) Skelett-Animator & Matrix-Mathematik ----
  function mat4Mul(a, b, out) {
    const r = out || new Float32Array(16);
    for (let c = 0; c < 4; c++) {
      const b0 = b[c * 4], b1 = b[c * 4 + 1], b2 = b[c * 4 + 2], b3 = b[c * 4 + 3];
      r[c * 4]     = a[0] * b0 + a[4] * b1 + a[8]  * b2 + a[12] * b3;
      r[c * 4 + 1] = a[1] * b0 + a[5] * b1 + a[9]  * b2 + a[13] * b3;
      r[c * 4 + 2] = a[2] * b0 + a[6] * b1 + a[10] * b2 + a[14] * b3;
      r[c * 4 + 3] = a[3] * b0 + a[7] * b1 + a[11] * b2 + a[15] * b3;
    }
    return r;
  }
  function mat4Invert(m) {
    const inv = new Float32Array(16);
    inv[0]  =  m[5]*m[10]*m[15] - m[5]*m[11]*m[14] - m[9]*m[6]*m[15] + m[9]*m[7]*m[14] + m[13]*m[6]*m[11] - m[13]*m[7]*m[10];
    inv[4]  = -m[4]*m[10]*m[15] + m[4]*m[11]*m[14] + m[8]*m[6]*m[15] - m[8]*m[7]*m[14] - m[12]*m[6]*m[11] + m[12]*m[7]*m[10];
    inv[8]  =  m[4]*m[9]*m[15]  - m[4]*m[11]*m[13] - m[8]*m[5]*m[15] + m[8]*m[7]*m[13] + m[12]*m[5]*m[11] - m[12]*m[7]*m[9];
    inv[12] = -m[4]*m[9]*m[14]  + m[4]*m[10]*m[13] + m[8]*m[5]*m[14] - m[8]*m[6]*m[13] - m[12]*m[5]*m[10] + m[12]*m[6]*m[9];
    inv[1]  = -m[1]*m[10]*m[15] + m[1]*m[11]*m[14] + m[9]*m[2]*m[15] - m[9]*m[3]*m[14] - m[13]*m[2]*m[11] + m[13]*m[3]*m[10];
    inv[5]  =  m[0]*m[10]*m[15] - m[0]*m[11]*m[14] - m[8]*m[2]*m[15] + m[8]*m[3]*m[14] + m[12]*m[2]*m[11] - m[12]*m[3]*m[10];
    inv[9]  = -m[0]*m[9]*m[15]  + m[0]*m[11]*m[13] + m[8]*m[1]*m[15] - m[8]*m[3]*m[13] - m[12]*m[1]*m[11] + m[12]*m[3]*m[9];
    inv[13] =  m[0]*m[9]*m[14]  - m[0]*m[10]*m[13] - m[8]*m[1]*m[14] + m[8]*m[2]*m[13] + m[12]*m[1]*m[10] - m[12]*m[2]*m[9];
    inv[2]  =  m[1]*m[6]*m[15]  - m[1]*m[7]*m[14]  - m[5]*m[2]*m[15] + m[5]*m[3]*m[14] + m[13]*m[2]*m[7]  - m[13]*m[3]*m[6];
    inv[6]  = -m[0]*m[6]*m[15]  + m[0]*m[7]*m[14]  + m[4]*m[2]*m[15] - m[4]*m[3]*m[14] - m[12]*m[2]*m[7]  + m[12]*m[3]*m[6];
    inv[10] =  m[0]*m[5]*m[15]  - m[0]*m[7]*m[13]  - m[4]*m[1]*m[15] + m[4]*m[3]*m[13] + m[12]*m[1]*m[7]  - m[12]*m[3]*m[5];
    inv[14] = -m[0]*m[5]*m[14]  + m[0]*m[6]*m[13]  + m[4]*m[1]*m[14] - m[4]*m[2]*m[13] - m[12]*m[1]*m[6]  + m[12]*m[2]*m[5];
    inv[3]  = -m[1]*m[6]*m[11]  + m[1]*m[7]*m[10]  + m[5]*m[2]*m[11] - m[5]*m[3]*m[10] - m[9]*m[2]*m[7]   + m[9]*m[3]*m[6];
    inv[7]  =  m[0]*m[6]*m[11]  - m[0]*m[7]*m[10]  - m[4]*m[2]*m[11] + m[4]*m[3]*m[10] + m[8]*m[2]*m[7]   - m[8]*m[3]*m[6];
    inv[11] = -m[0]*m[5]*m[11]  + m[0]*m[7]*m[9]   + m[4]*m[1]*m[11] - m[4]*m[3]*m[9]  - m[8]*m[1]*m[7]   + m[8]*m[3]*m[5];
    inv[15] =  m[0]*m[5]*m[10]  - m[0]*m[6]*m[9]   - m[4]*m[1]*m[10] + m[4]*m[2]*m[9]  + m[8]*m[1]*m[6]   - m[8]*m[2]*m[5];
    let det = m[0]*inv[0] + m[1]*inv[4] + m[2]*inv[8] + m[3]*inv[12];
    if (Math.abs(det) < 1e-8) return new Float32Array([1,0,0,0, 0,1,0,0, 0,0,1,0, 0,0,0,1]);
    det = 1 / det;
    for (let i = 0; i < 16; i++) inv[i] *= det;
    return inv;
  }
  function eulerToQuat(ex, ey, ez) {
    const cx = Math.cos(ex * 0.5), sx = Math.sin(ex * 0.5);
    const cy = Math.cos(ey * 0.5), sy = Math.sin(ey * 0.5);
    const cz = Math.cos(ez * 0.5), sz = Math.sin(ez * 0.5);
    return [
      sx * cy * cz - cx * sy * sz,
      cx * sy * cz + sx * cy * sz,
      cx * cy * sz - sx * sy * cz,
      cx * cy * cz + sx * sy * sz
    ];
  }
  function qMul(a, b) {
    return [
      a[3]*b[0] + a[0]*b[3] + a[1]*b[2] - a[2]*b[1],
      a[3]*b[1] - a[0]*b[2] + a[1]*b[3] + a[2]*b[0],
      a[3]*b[2] + a[0]*b[1] - a[1]*b[0] + a[2]*b[3],
      a[3]*b[3] - a[0]*b[0] - a[1]*b[1] - a[2]*b[2]
    ];
  }
  function qConj(q) { return [-q[0], -q[1], -q[2], q[3]]; }
  function qSlerp(a, b, t) {
    let bx = b[0], by = b[1], bz = b[2], bw = b[3];
    let dot = a[0]*bx + a[1]*by + a[2]*bz + a[3]*bw;
    if (dot < 0) { dot = -dot; bx = -bx; by = -by; bz = -bz; bw = -bw; }
    if (dot > 0.9995) {
      const rx = a[0] + (bx - a[0]) * t, ry = a[1] + (by - a[1]) * t, rz = a[2] + (bz - a[2]) * t, rw = a[3] + (bw - a[3]) * t;
      const l = Math.hypot(rx, ry, rz, rw) || 1;
      return [rx/l, ry/l, rz/l, rw/l];
    }
    const th0 = Math.acos(Math.max(-1, Math.min(1, dot)));
    const s0 = Math.sin((1 - t) * th0) / Math.sin(th0);
    const s1 = Math.sin(t * th0) / Math.sin(th0);
    return [a[0]*s0 + bx*s1, a[1]*s0 + by*s1, a[2]*s0 + bz*s1, a[3]*s0 + bw*s1];
  }
  function mat4FromTRS(tx, ty, tz, q, sx, sy, sz) {
    const x = q[0], y = q[1], z = q[2], w = q[3];
    const x2 = x + x, y2 = y + y, z2 = z + z;
    const xx = x * x2, xy = x * y2, xz = x * z2;
    const yy = y * y2, yz = y * z2, zz = z * z2;
    const wx = w * x2, wy = w * y2, wz = w * z2;
    return new Float32Array([
      (1 - (yy + zz)) * sx, (xy + wz) * sx, (xz - wy) * sx, 0,
      (xy - wz) * sy, (1 - (xx + zz)) * sy, (yz + wx) * sy, 0,
      (xz + wy) * sz, (yz - wx) * sz, (1 - (xx + yy)) * sz, 0,
      tx, ty, tz, 1
    ]);
  }
  function initPuppetRuntime(pup) {
    if (!pup || !pup.bones || !pup.bones.length || !pup.pos || !pup.idx) return null;
    const bones = pup.bones;
    const combined = [];
    const invBind = [];
    for (let i = 0; i < bones.length; i++) {
      const bm = new Float32Array(bones[i].mat);
      const p = bones[i].parent;
      combined[i] = (p >= 0 && p < i) ? mat4Mul(combined[p], bm) : bm;
      invBind[i] = mat4Invert(combined[i]);
    }
    const animMap = new Map();
    for (const a of (pup.anims || [])) {
      const qFrames = a.boneFrames.map(bf => {
        const cnt = Math.floor(bf.length / 9);
        const qList = [];
        for (let f = 0; f < cnt; f++) qList.push(eulerToQuat(bf[f*9+3], bf[f*9+4], bf[f*9+5]));
        return qList;
      });
      animMap.set(a.id, { spec: a, qFrames });
    }
    let totalBlend = 0;
    for (const al of (pup.animLayers || [])) if (al.visible) totalBlend += al.blend;
    let remBlend = 1.0;
    const layers = new Array((pup.animLayers || []).length);
    for (let i = layers.length - 1; i >= 0; i--) {
      const al = pup.animLayers[i];
      const anim = animMap.get(al.animId) || null;
      let lb = 0;
      if (anim && al.visible) {
        if (totalBlend > 1.0) { lb = al.blend / totalBlend; remBlend = 0; }
        else { lb = remBlend * al.blend; remBlend = Math.max(0, remBlend * (1 - al.blend)); }
      }
      layers[i] = { al, anim, blend: lb, curTime: 0 };
    }
    const vCount = Math.floor(pup.pos.length / 3);
    const skinnedPos = new Float32Array(vCount * 2);
    let posBuf = null, uvBuf = null, idxBuf = null;
    if (useGl) {
      posBuf = gl.createBuffer();
      gl.bindBuffer(gl.ARRAY_BUFFER, posBuf);
      gl.bufferData(gl.ARRAY_BUFFER, skinnedPos, gl.DYNAMIC_DRAW);
      uvBuf = gl.createBuffer();
      gl.bindBuffer(gl.ARRAY_BUFFER, uvBuf);
      gl.bufferData(gl.ARRAY_BUFFER, new Float32Array(pup.uv), gl.STATIC_DRAW);
      idxBuf = gl.createBuffer();
      gl.bindBuffer(gl.ELEMENT_ARRAY_BUFFER, idxBuf);
      gl.bufferData(gl.ELEMENT_ARRAY_BUFFER, new Uint16Array(pup.idx), gl.STATIC_DRAW);
    }
    return {
      pup, bones, invBind, layers, globalBlend: remBlend, vCount,
      idxCount: pup.idx.length, skinnedPos, posBuf, uvBuf, idxBuf,
      worldMats: bones.map(() => new Float32Array(16)),
      skinMats: bones.map(() => new Float32Array(16)),
      simState: bones.map(() => ({ ang: 0, vel: 0 })),
      lastMx: 0.5, lastMy: 0.5
    };
  }
  function updatePuppetSkin(pr, dt, curMx, curMy, tNow) {
    const identQ = [0, 0, 0, 1];
    const dmx = ((curMx ?? 0.5) - pr.lastMx) / Math.max(0.008, dt);
    const dmy = ((curMy ?? 0.5) - pr.lastMy) / Math.max(0.008, dt);
    pr.lastMx = curMx ?? 0.5; pr.lastMy = curMy ?? 0.5;
    const mouseImpulse = Math.max(-2.5, Math.min(2.5, (dmx + dmy * 0.4) * 0.12));
    for (const l of pr.layers) {
      if (!l.anim) continue;
      const a = l.anim.spec;
      const fps = a.fps || 30, len = Math.max(1, a.length || 1);
      const maxT = len / fps;
      l.curTime += dt * (l.al.rate ?? 1);
      if (a.mode === 'mirror') {
        const cyc = ((l.curTime % (maxT * 2)) + maxT * 2) % (maxT * 2);
        const r = cyc * fps;
        let fa = Math.floor(r) % (len * 2), fb = (fa + 1) % (len * 2);
        const mapF = f => f >= len ? (len - 1) - (f - len) : f;
        l.fa = Math.max(0, Math.min(len - 1, mapF(fa)));
        l.fb = Math.max(0, Math.min(len - 1, mapF(fb)));
        l.ft = r - Math.floor(r);
      } else if (a.mode === 'single') {
        const c = Math.min(maxT - 1e-4, Math.max(0, l.curTime));
        const r = c * fps;
        l.fa = Math.min(len - 1, Math.floor(r));
        l.fb = Math.min(len - 1, l.fa + 1);
        l.ft = r - Math.floor(r);
      } else {
        const c = ((l.curTime % maxT) + maxT) % maxT;
        const r = c * fps;
        l.fa = Math.floor(r) % len;
        l.fb = (l.fa + 1) % len;
        l.ft = r - Math.floor(r);
      }
    }
    const gb = pr.globalBlend;
    for (let i = 0; i < pr.bones.length; i++) {
      const b = pr.bones[i];
      let tx = b.mat[12] * gb, ty = b.mat[13] * gb, tz = b.mat[14] * gb;
      let sx = gb, sy = gb, sz = gb;
      let q = [0, 0, 0, 1];
      for (const l of pr.layers) {
        if (!l.anim || !l.al.visible) continue;
        const bf = l.anim.spec.boneFrames[i];
        const qf = l.anim.qFrames[i];
        if (!bf || !qf || qf.length === 0) continue;
        const maxIdx = qf.length - 1;
        const ia = Math.min(l.fa, maxIdx), ib = Math.min(l.fb, maxIdx);
        const t = l.ft, omt = 1 - t;
        const lb = l.blend, ab = l.al.blend;
        const q0 = qf[0], qa = qf[ia], qb = qf[ib], q0c = qConj(q0);
        const dqa = qMul(qa, q0c), dqb = qMul(qb, q0c);
        const dq = qSlerp(qSlerp(dqa, dqb, t), identQ, 1 - ab);
        const bq = qSlerp(q0, identQ, 1 - lb);
        q = qMul(q, qMul(dq, bq));
        const b0 = 0, a0 = ia * 9, c0 = ib * 9;
        tx += lb * bf[b0]   + ab * ((bf[a0]   - bf[b0])   * omt + (bf[c0]   - bf[b0])   * t);
        ty += lb * bf[b0+1] + ab * ((bf[a0+1] - bf[b0+1]) * omt + (bf[c0+1] - bf[b0+1]) * t);
        tz += lb * bf[b0+2] + ab * ((bf[a0+2] - bf[b0+2]) * omt + (bf[c0+2] - bf[b0+2]) * t);
        sx += lb * bf[b0+6] + ab * ((bf[a0+6] - bf[b0+6]) * omt + (bf[c0+6] - bf[b0+6]) * t);
        sy += lb * bf[b0+7] + ab * ((bf[a0+7] - bf[b0+7]) * omt + (bf[c0+7] - bf[b0+7]) * t);
        sz += lb * bf[b0+8] + ab * ((bf[a0+8] - bf[b0+8]) * omt + (bf[c0+8] - bf[b0+8]) * t);
      }
      let qFinal = qSlerp(q, identQ, gb);
      // Bone Spring Physics (Haare / Kleidung / Bänder mit b.sim!)
      if (b.sim) {
        const st = pr.simState[i];
        const stiff = b.sim.stiffness ?? 25;
        const damp = Math.max(0.1, Math.min(0.99, b.sim.damping ?? 0.85));
        const grav = (b.sim.gravity ?? 0) * 0.004;
        const breeze = Math.sin((tNow || 0) * 1.7 + i * 0.65) * 0.04;
        const force = -stiff * st.ang + mouseImpulse / Math.max(0.2, b.sim.mass ?? 1) + grav + breeze;
        st.vel = (st.vel + force * dt) * Math.pow(damp, dt * 60);
        st.ang = Math.max(b.sim.minAngle ?? -0.6, Math.min(b.sim.maxAngle ?? 0.6, st.ang + st.vel * dt));
        qFinal = qMul(qFinal, eulerToQuat(0, 0, st.ang));
      }
      const localM = mat4FromTRS(tx, ty, tz, qFinal, sx, sy, sz);
      if (b.parent >= 0 && b.parent < i) mat4Mul(pr.worldMats[b.parent], localM, pr.worldMats[i]);
      else pr.worldMats[i].set(localM);
      mat4Mul(pr.worldMats[i], pr.invBind[i], pr.skinMats[i]);
    }
    const pos = pr.pup.pos, bi = pr.pup.bi, bw = pr.pup.bw, out = pr.skinnedPos, sm = pr.skinMats;
    const bLen = sm.length;
    for (let v = 0; v < pr.vCount; v++) {
      const px = pos[v*3], py = pos[v*3+1], pz = pos[v*3+2];
      let ox = 0, oy = 0, wSum = 0;
      for (let k = 0; k < 4; k++) {
        const w = bw[v*4+k];
        if (w <= 1e-5) continue;
        const idx = bi[v*4+k];
        if (idx < 0 || idx >= bLen) continue;
        const m = sm[idx];
        ox += (m[0]*px + m[4]*py + m[8]*pz + m[12]) * w;
        oy += (m[1]*px + m[5]*py + m[9]*pz + m[13]) * w;
        wSum += w;
      }
      if (wSum > 1e-5) { out[v*2] = ox / wSum; out[v*2+1] = oy / wSum; }
      else { out[v*2] = px; out[v*2+1] = py; }
    }
    if (useGl && pr.posBuf) {
      gl.bindBuffer(gl.ARRAY_BUFFER, pr.posBuf);
      gl.bufferSubData(gl.ARRAY_BUFFER, 0, out);
    }
  }

  // ---- WebGL2 GPU Shader Engine ----
  const gl = glCanvas.getContext('webgl2', { alpha: true, premultipliedAlpha: true, antialias: true, powerPreference: 'high-performance' });
  const weShaderRt = gl ? createWeShaderRuntime(gl) : null;
  let glProg = null, glUniforms = null, glQuadBuf = null, glUvBuf = null, whiteTex = null, neutralFlowTex = null;

  function createGlTex(imgOrCanvas, wrapRepeat, nearest) {
    if (!gl) return null;
    const tex = gl.createTexture();
    gl.bindTexture(gl.TEXTURE_2D, tex);
    const wrap = wrapRepeat ? gl.REPEAT : gl.CLAMP_TO_EDGE;
    const filt = nearest ? gl.NEAREST : gl.LINEAR;
    gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_WRAP_S, wrap);
    gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_WRAP_T, wrap);
    gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_MIN_FILTER, filt);
    gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_MAG_FILTER, filt);
    if (imgOrCanvas) {
      gl.texImage2D(gl.TEXTURE_2D, 0, gl.RGBA, gl.RGBA, gl.UNSIGNED_BYTE, imgOrCanvas);
    } else {
      gl.texImage2D(gl.TEXTURE_2D, 0, gl.RGBA, 1, 1, 0, gl.RGBA, gl.UNSIGNED_BYTE, new Uint8Array([255, 255, 255, 255]));
    }
    return tex;
  }

  function initWebGL() {
    if (!gl) {
      if (window.__feReportParity) window.__feReportParity('WEBGL', 'ERROR', 'WEBGL2_UNAVAILABLE', 'WebGL2-Kontext nicht verfügbar — Szene fällt auf eingeschränkten 2D-Renderer zurück.');
      return false;
    }
    try {
      const dbg = gl.getExtension('WEBGL_debug_renderer_info');
      if (window.__feReportEnv) window.__feReportEnv({
        webgl2: 'true',
        renderer: dbg ? String(gl.getParameter(dbg.UNMASKED_RENDERER_WEBGL)) : String(gl.getParameter(gl.RENDERER)),
        vendor: dbg ? String(gl.getParameter(dbg.UNMASKED_VENDOR_WEBGL)) : String(gl.getParameter(gl.VENDOR)),
        maxTextureSize: String(gl.getParameter(gl.MAX_TEXTURE_SIZE)),
        viewport: window.innerWidth + 'x' + window.innerHeight + '@' + (window.devicePixelRatio || 1)
      });
    } catch {}
    const vsSrc = `#version 300 es
      in vec2 aPos;
      in vec2 aUv;
      uniform vec2 uRes;
      uniform vec2 uCenter;
      uniform vec2 uSize;
      uniform vec2 uBaseSize;
      uniform int uIsMesh;
      uniform float uAngle;
      uniform float uFlipY;
      out vec2 vUv;
      out vec2 vLocal;
      void main() {
        vec2 p;
        if (uIsMesh > 0) {
          vec2 sc = uSize / max(uBaseSize, vec2(1.0));
          p = vec2(aPos.x * sc.x, -aPos.y * sc.y);
          vLocal = vec2(aPos.x / max(uBaseSize.x, 1.0) + 0.5, 0.5 - aPos.y / max(uBaseSize.y, 1.0));
        } else {
          p = aPos * uSize;
          vLocal = aPos + 0.5;
        }
        float c = cos(uAngle), s = sin(uAngle);
        vec2 rp = vec2(p.x * c - p.y * s, p.x * s + p.y * c) + uCenter;
        vec2 clip = vec2((rp.x / uRes.x) * 2.0 - 1.0, 1.0 - (rp.y / uRes.y) * 2.0);
        if (uFlipY > 0.5) clip.y = -clip.y;
        gl_Position = vec4(clip, 0.0, 1.0);
        vUv = aUv;
      }
    `;
    const fsSrc = `#version 300 es
      precision highp float;
      in vec2 vUv;
      in vec2 vLocal;
      uniform sampler2D uTex;
      uniform sampler2D uMask;
      uniform sampler2D uFlow;
      uniform sampler2D uBlendTex;
      uniform int uHasMask;
      uniform int uHasFlow;
      uniform int uHasBlendTex;
      uniform int uIsSolid;
      uniform int uPremul;
      uniform vec3 uTint;
      uniform float uAlpha;
      uniform float uTime;
      uniform float uAudio;
      uniform vec2 uUvMin;
      uniform vec2 uUvSize;
      uniform vec4 uWaterWaves;   // x=strength, y=speed, z=scale, w=angle
      uniform vec4 uWaterRipple;  // x=strength, y=speed, z=scale, w=active
      uniform vec4 uWaterFlow;    // x=strength, y=speed, z=phase, w=active
      uniform vec4 uShake;        // x=strength, y=speed, z=scale, w=phase
      uniform vec4 uSway;         // x=strength, y=speed, z=scale, w=power
      uniform vec4 uSwayDir;      // x=dirX, y=dirY, z=phase, w=friction
      uniform vec4 uScroll;       // x=speedX, y=speedY, z=active, w=isBaseLayer
      uniform vec4 uPulseGlow;    // x=pulseAmt, y=pulseSpd, z=glowStr, w=godrayStr
      uniform vec4 uPulseExtra;   // x=min, y=max, z=phase, w=flags(bit0=alpha,bit1=color)
      uniform vec4 uColorFx;      // x=hueShift, y=chromatic, z=glitchStr, w=vignetteStr
      uniform vec4 uExtraFx;      // x=fireStr, y=cloudStr, z=blurStr, w=audioStr
      uniform vec4 uOpacityFx;    // x=active, y=amount, z=invert, w=0
      uniform vec4 uBlendFx;      // x=active, y=amount, z=modeId, w=0
      uniform vec4 uTintFx;       // xyz=color, w=amount(>0 active)
      uniform vec4 uColorAdj;     // x=bright, y=contrast, z=sat, w=hue
      uniform vec4 uColorKey;     // xyz=keyColor, w=tolerance(<0 inactive)
      uniform vec4 uReflRefr;     // x=reflAmt, y=reflOffY, z=reflAxis(0=Y,1=X), w=refrStr
      uniform vec4 uUvXform;      // x=offX, y=offY, z=scaleX, w=scaleY
      uniform vec4 uMouseFx;      // x=mx, y=my, z=rippleStr, w=rippleSpd
      uniform vec4 uBloomPass;    // x=active, y=threshold, z=strength, w=uvRot
      uniform vec4 uNewFx;        // x=depthParallax, y=edgeGlow, z=fisheye, w=swirl
      uniform vec4 uNewFx2;       // x=scanlines, y=filmGrain, z=pixelate, w=radialBlur
      uniform vec4 uGlint;        // x=glintStr, y=glintSpd, z=spinInsideMask, w=0
      uniform vec4 uExtraFx2;     // x=colorMode(1=inv,2=gray,3=sepia,4=xray), y=posterize/emboss/sharpen, z=kaleidoscope/halftone, w=caustics/iris
      uniform vec3 uFxColor;
      uniform vec2 uRes;
      out vec4 outColor;

      float hash21(vec2 p) {
        p = fract(p * vec2(123.34, 456.21));
        p += dot(p, p + 45.32);
        return fract(p.x * p.y);
      }

      float noise2(vec2 p) {
        vec2 i = floor(p);
        vec2 f = fract(p);
        f = f * f * (3.0 - 2.0 * f);
        float a = hash21(i);
        float b = hash21(i + vec2(1.0, 0.0));
        float c = hash21(i + vec2(0.0, 1.0));
        float d = hash21(i + vec2(1.0, 1.0));
        return mix(mix(a, b, f.x), mix(c, d, f.x), f.y);
      }

      float fbm(vec2 p) {
        float v = 0.0, a = 0.5;
        for (int i = 0; i < 3; i++) {
          v += a * noise2(p);
          p = p * 2.03 + vec2(17.1, 31.7);
          a *= 0.5;
        }
        return v;
      }

      vec3 hueRotate(vec3 col, float angle) {
        const vec3 k = vec3(0.57735, 0.57735, 0.57735);
        float cosA = cos(angle);
        return col * cosA + cross(k, col) * sin(angle) + k * dot(k, col) * (1.0 - cosA);
      }

      vec3 applyBlendMode(vec3 base, vec3 top, int mode) {
        if (mode == 1) return min(base, top); // darken
        if (mode == 2) return base * top;     // multiply
        if (mode == 3) return max(base, top); // lighten
        if (mode == 4) return 1.0 - (1.0 - base) * (1.0 - top); // screen
        if (mode == 5) return min(vec3(1.0), base / max(vec3(0.001), 1.0 - top)); // colordodge
        if (mode == 6) return min(vec3(1.0), base + top); // add
        if (mode == 7) return mix(2.0 * base * top, 1.0 - 2.0 * (1.0 - base) * (1.0 - top), step(0.5, base)); // overlay
        if (mode == 8) return (1.0 - 2.0 * top) * base * base + 2.0 * top * base; // softlight
        if (mode == 9) return max(vec3(0.0), base - top); // subtract
        return top; // normal
      }

      void main() {
        vec2 uv = vUv;
        vec4 maskSample = uHasMask > 0 ? texture(uMask, clamp(vLocal, 0.0, 1.0)) : vec4(1.0);
        float mask = maskSample.r * maskSample.a;

        // 0) UV Transform (offset, scale, rotation + masked UV spin)
        float uvRotAngle = uBloomPass.w + uGlint.z * uTime;
        if (abs(uUvXform.x) > 0.0001 || abs(uUvXform.y) > 0.0001 || abs(uUvXform.z - 1.0) > 0.0001 || abs(uUvXform.w - 1.0) > 0.0001 || abs(uvRotAngle) > 0.0001) {
          vec2 rel = (uv - uUvMin) / max(uUvSize, vec2(0.0001)) - 0.5;
          float ca = cos(uvRotAngle), sa = sin(uvRotAngle);
          rel = vec2(rel.x * ca - rel.y * sa, rel.x * sa + rel.y * ca);
          rel = rel / max(vec2(abs(uUvXform.z), abs(uUvXform.w)), vec2(0.001));
          rel += 0.5 - vec2(uUvXform.x, -uUvXform.y);
          uv = uUvMin + clamp(rel, 0.0, 1.0) * uUvSize;
        }

        // 0b) Pixelate / Fisheye / Swirl / DepthParallax
        if (uNewFx2.z > 1.5 && uIsSolid == 0) {
          float pxCount = clamp(uNewFx2.z, 4.0, 512.0);
          vec2 rel = (uv - uUvMin) / max(uUvSize, vec2(0.0001));
          vec2 qRel = (floor(rel * pxCount) + 0.5) / pxCount;
          uv = mix(uv, uUvMin + qRel * uUvSize, mask);
        }
        if (abs(uNewFx.z) > 0.001 && uIsSolid == 0) {
          vec2 d = (uv - uUvMin) / max(uUvSize, vec2(0.0001)) - 0.5;
          float r = length(d);
          float bind = 0.7071;
          float fStr = clamp(uNewFx.z, -1.5, 1.5);
          vec2 fd = d;
          if (fStr > 0.001 && r > 0.0001) fd = normalize(d) * tan(r * fStr * 1.6) / max(0.001, tan(bind * fStr * 1.6)) * bind;
          else if (fStr < -0.001 && r > 0.0001) fd = normalize(d) * atan(r * -fStr * 4.0) / max(0.001, atan(bind * -fStr * 4.0)) * bind;
          uv = mix(uv, uUvMin + clamp(fd + 0.5, 0.0, 1.0) * uUvSize, mask);
        }
        if (abs(uNewFx.w) > 0.001 && uIsSolid == 0) {
          vec2 rel = (uv - uUvMin) / max(uUvSize, vec2(0.0001)) - 0.5;
          float dist = length(rel);
          float rad = 0.5;
          if (dist < rad) {
            float pct = (rad - dist) / rad;
            float ang = pct * pct * uNewFx.w * 4.0 * mask;
            float cs = cos(ang), sn = sin(ang);
            rel = vec2(rel.x * cs - rel.y * sn, rel.x * sn + rel.y * cs);
            uv = uUvMin + clamp(rel + 0.5, 0.0, 1.0) * uUvSize;
          }
        }
        if (abs(uNewFx.x) > 0.0001 && uHasFlow > 0 && uIsSolid == 0) {
          float depthVal = texture(uFlow, clamp(vLocal, 0.0, 1.0)).r;
          vec2 tilt = (uMouseFx.xy - 0.5) * 2.0;
          vec2 dOff = tilt * (depthVal - 0.5) * uNewFx.x * 0.085 * mask;
          uv += vec2(-dOff.x, -dOff.y);
        }

        // 0c) Kaleidoscope / Iris
        if (uExtraFx2.z > 1.5 && uExtraFx2.z < 50.0 && uIsSolid == 0) {
          vec2 kRel = (uv - uUvMin) / max(uUvSize, vec2(0.0001)) - 0.5;
          float kR = length(kRel);
          float kSeg = max(2.0, floor(uExtraFx2.z));
          float kAng = mod(atan(kRel.y, kRel.x) + 6.2831853, 6.2831853 / kSeg);
          kAng = abs(kAng - 3.1415926 / kSeg);
          vec2 kUv = uUvMin + clamp(vec2(cos(kAng), sin(kAng)) * kR + 0.5, 0.0, 1.0) * uUvSize;
          uv = mix(uv, kUv, mask);
        }
        if (uExtraFx2.w < -0.001 && uIsSolid == 0) {
          // Iris / Eye tracking towards cursor
          vec2 look = (uMouseFx.xy - 0.5) * abs(uExtraFx2.w) * 0.06 * mask;
          uv -= look;
        }

        // 1) Scroll (nie auf maskiertem Hintergrundfoto: sonst fliegt das ganze Bild durch den Himmel/Maske!)
        vec2 scrollUv = uv;
        if (uScroll.z > 0.5 && (uHasMask == 0 || uScroll.w < 0.5)) {
          vec2 delta = vec2(-uScroll.x, uScroll.y) * uTime;
          scrollUv = uUvMin + fract((uv - uUvMin) / max(uUvSize, vec2(0.0001)) + delta) * uUvSize;
          if (uHasMask == 0) uv = scrollUv;
        }

        // 2) Shake (sanfte organische Bewegung mit Flowmap & Maske)
        if (uShake.x > 0.0001) {
          float st = uTime * uShake.y + uShake.w;
          float mCurve = pow(clamp(mask, 0.0, 1.0), 1.15);
          vec2 dir = normalize(vec2(uSwayDir.x, -uSwayDir.y) + vec2(0.0001));
          bool usedFlow = false;
          if (uHasFlow > 0) {
            vec2 fv = texture(uFlow, clamp(vLocal, 0.0, 1.0)).rg * 2.0 - 1.0;
            fv.y = -fv.y;
            dir = fv;
            usedFlow = true;
          }
          float freq = clamp(uShake.z, 0.4, 6.0);
          float w1 = sin(st + vLocal.x * freq * 1.1 + vLocal.y * freq * 0.9);
          float w2 = sin(st * 1.47 + 1.2 + vLocal.y * freq * 1.3 - vLocal.x * freq * 0.8) * 0.35;
          float wave = (w1 + w2) / 1.35;
          float str = min(uShake.x, 1.8) * 0.0055 * mCurve;
          if (usedFlow) {
            uv -= dir * wave * str;
          } else {
            float perp = cos(st * 0.85 + vLocal.x * freq * 0.8) * 0.18;
            vec2 perpDir = vec2(-dir.y, dir.x);
            uv -= (dir * wave + perpDir * perp) * str;
          }
        }

        // 3) Foliage Sway (dezentes, natürliches Blatt- & Ast-Wiegen ohne Gummiband-Verzerrung)
        if (uSway.x > 0.0001) {
          float wt = uTime * uSway.y + uSwayDir.z;
          float mCurve = pow(clamp(mask, 0.0, 1.0), max(0.8, uSway.w));
          float freq = clamp(uSway.z, 0.5, 12.0) * 1.1;
          float gust = sin(wt + vLocal.x * freq + vLocal.y * freq * 0.65) * 0.72
                     + sin(wt * 1.53 + 1.3 + vLocal.y * freq * 0.85) * 0.28;
          float arc = cos(wt * 0.9 + vLocal.x * freq * 0.7) * 0.14;
          vec2 windDir = normalize(vec2(uSwayDir.x, -uSwayDir.y) + vec2(0.0001));
          vec2 windPerp = vec2(-windDir.y, windDir.x);
          uv -= (windDir * gust + windPerp * arc) * min(uSway.x, 1.8) * 0.0065 * mCurve;
        }

        // 4) Water Waves (inkl. Richtungsrotation uWaterWaves.w!)
        if (uWaterWaves.x > 0.0001) {
          float wt = uTime * uWaterWaves.y;
          float sc = clamp(uWaterWaves.z, 1.0, 28.0);
          float ca = cos(uWaterWaves.w), sa = sin(uWaterWaves.w);
          vec2 rLocal = vec2(vLocal.x * ca - vLocal.y * sa, vLocal.x * sa + vLocal.y * ca);
          float w1 = sin(rLocal.y * sc + wt) + cos(rLocal.x * sc * 0.7 + wt * 0.8) * 0.5;
          float w2 = cos(rLocal.x * sc * 0.9 - wt * 1.15) + sin(rLocal.y * sc * 0.6 + wt * 0.7) * 0.5;
          vec2 disp = vec2(w1 * ca + w2 * sa, -w1 * sa + w2 * ca);
          uv += disp * min(uWaterWaves.x, 1.5) * 0.016 * mask;
        }

        // 5) Water Ripple & Cursor Ripple
        if (uWaterRipple.w > 0.5) {
          float rt = uTime * uWaterRipple.y;
          float rsc = clamp(uWaterRipple.z, 1.0, 24.0);
          vec2 d = vLocal - 0.5;
          float dist = length(d) * rsc;
          float r1 = sin(dist * 3.0 - rt * 2.0);
          float r2 = cos(vLocal.x * rsc * 2.1 + rt * 1.3) * sin(vLocal.y * rsc * 2.1 - rt * 1.1);
          uv += (normalize(d + vec2(0.0001)) * r1 * 0.5 + vec2(r2, -r2) * 0.5) * min(uWaterRipple.x, 1.5) * 0.018 * mask;
        }
        if (uMouseFx.z > 0.0001) {
          vec2 md = vLocal - uMouseFx.xy;
          float mdist = length(md);
          float ring = sin(mdist * 32.0 - uTime * uMouseFx.w * 4.0) * exp(-mdist * 7.0);
          uv += normalize(md + vec2(0.0001)) * ring * uMouseFx.z * 0.025 * mask;
        }

        // 6) Refraction (Normalmap UV-Verzerrung)
        if (uReflRefr.w > 0.0001 && uHasFlow > 0) {
          vec2 nrm = texture(uFlow, clamp(vLocal, 0.0, 1.0)).rg * 2.0 - 1.0;
          nrm.y = -nrm.y;
          uv += nrm * min(uReflRefr.w, 1.5) * 0.06 * mask;
        }

        // 7) Glitch / VHS
        if (uColorFx.z > 0.0001) {
          float gt = floor(uTime * 14.0);
          float band = hash21(vec2(floor(vLocal.y * 28.0), gt));
          if (band > 0.88) {
            uv.x += (band - 0.94) * uColorFx.z * 0.25 * mask;
          }
        }

        vec2 uvClampLo = uUvMin + vec2(0.0005);
        vec2 uvClampHi = uUvMin + uUvSize - vec2(0.0005);
        if (uScroll.z < 0.5 && (uUvSize.x < 0.999 || uUvSize.y < 0.999)) {
          uv = clamp(uv, uvClampLo, uvClampHi);
        }

        // 8) Sampling: Solid / WaterFlow / 13-Tap Blur / RadialBlur / Masked Scroll / Bloom / Standard
        vec4 col;
        if (uIsSolid > 0) {
          col = vec4(1.0);
        } else if (uBloomPass.x > 0.5) {
          vec4 baseC = texture(uTex, uv);
          vec3 acc = vec3(0.0);
          float r = 0.0045;
          float aspect = uRes.y / max(1.0, uRes.x);
          for (int k = 0; k < 12; k++) {
            float a = float(k) * 0.52359877;
            vec2 off = vec2(cos(a) * aspect, sin(a));
            vec3 s1 = texture(uTex, clamp(uv + off * r, uvClampLo, uvClampHi)).rgb;
            vec3 s2 = texture(uTex, clamp(uv + off * r * 2.6, uvClampLo, uvClampHi)).rgb;
            float l1 = max(max(s1.r, s1.g), s1.b);
            float l2 = max(max(s2.r, s2.g), s2.b);
            acc += s1 * smoothstep(uBloomPass.y * 0.85, uBloomPass.y + 0.35, l1) * 0.062;
            acc += s2 * smoothstep(uBloomPass.y * 0.85, uBloomPass.y + 0.35, l2) * 0.042;
          }
          col = vec4(baseC.rgb + acc * uBloomPass.z * 0.18, baseC.a);
        } else if (uWaterFlow.w > 0.5 && uHasFlow > 0) {
          vec2 fRaw = texture(uFlow, clamp(vLocal, 0.0, 1.0)).rg * 2.0 - 1.0;
          fRaw.y = -fRaw.y;
          vec2 flow = fRaw * min(uWaterFlow.x, 1.5) * 0.055 * mask;
          float p0 = fract(uTime * uWaterFlow.y);
          float p1 = fract(uTime * uWaterFlow.y + 0.5);
          float blend = abs(2.0 * p0 - 1.0);
          vec2 uvLo = uUvMin + vec2(0.001);
          vec2 uvHi = uUvMin + uUvSize - vec2(0.001);
          vec4 c0 = texture(uTex, clamp(uv - flow * p0, uvLo, uvHi));
          vec4 c1 = texture(uTex, clamp(uv - flow * p1, uvLo, uvHi));
          col = mix(c0, c1, blend);
        } else if (uNewFx2.w > 0.001) {
          vec2 dir = (uv - (uUvMin + uUvSize * 0.5)) * uNewFx2.w * 0.025 * mask;
          col = vec4(0.0);
          for (int k = 0; k < 8; k++) {
            float fk = float(k) / 7.0;
            col += texture(uTex, clamp(uv - dir * fk, uvClampLo, uvClampHi)) * 0.125;
          }
        } else if (uExtraFx.z > 0.001) {
          float b = clamp(uExtraFx.z, 0.05, 4.0) * 0.009 * mask;
          float bx = b * (uRes.y / max(1.0, uRes.x));
          col = texture(uTex, uv) * 0.20
              + texture(uTex, clamp(uv + vec2( bx,  0.0), uvClampLo, uvClampHi)) * 0.11
              + texture(uTex, clamp(uv + vec2(-bx,  0.0), uvClampLo, uvClampHi)) * 0.11
              + texture(uTex, clamp(uv + vec2( 0.0,   b), uvClampLo, uvClampHi)) * 0.11
              + texture(uTex, clamp(uv + vec2( 0.0,  -b), uvClampLo, uvClampHi)) * 0.11
              + texture(uTex, clamp(uv + vec2( bx,    b), uvClampLo, uvClampHi)) * 0.06
              + texture(uTex, clamp(uv + vec2(-bx,    b), uvClampLo, uvClampHi)) * 0.06
              + texture(uTex, clamp(uv + vec2( bx,   -b), uvClampLo, uvClampHi)) * 0.06
              + texture(uTex, clamp(uv + vec2(-bx,   -b), uvClampLo, uvClampHi)) * 0.06
              + texture(uTex, clamp(uv + vec2( bx*2.0,  0.0), uvClampLo, uvClampHi)) * 0.03
              + texture(uTex, clamp(uv + vec2(-bx*2.0,  0.0), uvClampLo, uvClampHi)) * 0.03
              + texture(uTex, clamp(uv + vec2( 0.0,  b*2.0), uvClampLo, uvClampHi)) * 0.03
              + texture(uTex, clamp(uv + vec2( 0.0, -b*2.0), uvClampLo, uvClampHi)) * 0.03;
        } else if (uScroll.z > 0.5 && uHasMask > 0 && uScroll.w < 0.5) {
          col = mix(texture(uTex, uv), texture(uTex, scrollUv), mask);
        } else {
          col = texture(uTex, uv);
        }

        // 9) Reflection (planare Spiegelung)
        if (uReflRefr.x > 0.001 && uIsSolid == 0) {
          vec2 rUv = uv;
          if (uReflRefr.z < 0.5) rUv.y = clamp(2.0 * (uUvMin.y + uReflRefr.y * uUvSize.y) - uv.y, uvClampLo.y, uvClampHi.y);
          else rUv.x = clamp(2.0 * (uUvMin.x + uReflRefr.y * uUvSize.x) - uv.x, uvClampLo.x, uvClampHi.x);
          vec4 rc = texture(uTex, rUv);
          col.rgb = mix(col.rgb, rc.rgb, clamp(uReflRefr.x * mask, 0.0, 1.0));
        }

        // 10) Blend Effect (zweite Textur mit WE-Blend-Modus + Maske!)
        if (uBlendFx.x > 0.5 && uHasBlendTex > 0) {
          vec4 bt = texture(uBlendTex, clamp(vLocal, 0.0, 1.0));
          vec3 blended = applyBlendMode(col.rgb, bt.rgb, int(uBlendFx.z + 0.5));
          float bAmt = clamp(uBlendFx.y * bt.a * mask, 0.0, 1.0);
          col.rgb = mix(col.rgb, blended, bAmt);
        }

        // 11) Chromatic Aberration & EdgeGlow
        if (uColorFx.y > 0.0001 && uIsSolid == 0) {
          float ca = uColorFx.y * mask * (1.0 + uAudio * 0.6);
          col.r = texture(uTex, clamp(uv + vec2(ca, 0.0), uvClampLo, uvClampHi)).r;
          col.b = texture(uTex, clamp(uv - vec2(ca, 0.0), uvClampLo, uvClampHi)).b;
        }
        if (uNewFx.y > 0.001 && uIsSolid == 0) {
          vec2 eOff = vec2(0.0025 * (uRes.y / max(1.0, uRes.x)), 0.0025);
          vec3 cL = texture(uTex, clamp(uv - vec2(eOff.x, 0.0), uvClampLo, uvClampHi)).rgb;
          vec3 cR = texture(uTex, clamp(uv + vec2(eOff.x, 0.0), uvClampLo, uvClampHi)).rgb;
          vec3 cT = texture(uTex, clamp(uv - vec2(0.0, eOff.y), uvClampLo, uvClampHi)).rgb;
          vec3 cB = texture(uTex, clamp(uv + vec2(0.0, eOff.y), uvClampLo, uvClampHi)).rgb;
          float edge = length(cR - cL) + length(cB - cT);
          col.rgb += uFxColor * smoothstep(0.18, 0.75, edge) * uNewFx.y * mask;
        }

        // 12) Tint, Effect-Tint, Color Adjustment & HueShift
        col.rgb *= uTint;
        if (uTintFx.w > 0.001) {
          col.rgb = mix(col.rgb, col.rgb * uTintFx.rgb, clamp(uTintFx.w * mask, 0.0, 1.0));
        }
        if (abs(uColorAdj.x - 1.0) > 0.001 || abs(uColorAdj.y - 1.0) > 0.001 || abs(uColorAdj.z - 1.0) > 0.001 || abs(uColorAdj.w) > 0.001) {
          vec3 adj = col.rgb * uColorAdj.x;
          adj = (adj - 0.5) * uColorAdj.y + 0.5;
          float lum = dot(adj, vec3(0.299, 0.587, 0.114));
          adj = mix(vec3(lum), adj, uColorAdj.z);
          if (abs(uColorAdj.w) > 0.001) adj = hueRotate(adj, uColorAdj.w * 6.28318);
          col.rgb = mix(col.rgb, max(vec3(0.0), adj), mask);
        }
        if (abs(uColorFx.x) > 0.0001) {
          col.rgb = hueRotate(col.rgb, uTime * uColorFx.x * 3.14159 * mask);
        }

        // 13) Opacity Mask & ColorKey
        float alphaOut = col.a * uAlpha;
        if (uOpacityFx.x > 0.5) {
          float om = uOpacityFx.z > 0.5 ? (1.0 - mask) : mask;
          alphaOut *= clamp(om * uOpacityFx.y, 0.0, 1.0);
        }
        if (uColorKey.w >= 0.0) {
          float kd = distance(col.rgb, uColorKey.rgb);
          float ka = smoothstep(uColorKey.w, uColorKey.w + max(0.01, uMouseFx.w), kd);
          alphaOut *= mix(1.0, ka, mask);
        }

        // 14) Pulse (mit min/max/phase/alpha/color!) / Glow / GodRays / Fire / Clouds / Audio / Vignette
        if (uPulseGlow.x > 0.001) {
          float p = 0.5 + 0.5 * sin(uTime * uPulseGlow.y + uPulseExtra.z);
          float lo = uPulseExtra.x, hi = uPulseExtra.y;
          float pv = mix(lo, hi, p);
          int pFlags = int(uPulseExtra.w + 0.5);
          if ((pFlags & 2) != 0) {
            float cf = mix(1.0 - uPulseGlow.x * (1.0 - lo), 1.0 + uPulseGlow.x * 0.35 * hi, p);
            col.rgb *= mix(1.0, cf, mask);
          }
          if ((pFlags & 1) != 0 && uScroll.w < 0.5) {
            alphaOut *= mix(1.0, mix(1.0 - uPulseGlow.x * (1.0 - pv), 1.0, pv), mask);
          }
        }
        if (uPulseGlow.z > 0.001) {
          float g = (0.7 + 0.3 * sin(uTime * 2.2)) * uPulseGlow.z * mask;
          col.rgb += col.rgb * g * 0.65;
        }
        if (uPulseGlow.w > 0.001) {
          vec2 rayOrigin = vec2(0.5, 0.15);
          vec2 rd = vLocal - rayOrigin;
          float ang = atan(rd.y, rd.x);
          float dist = length(rd);
          float rays = pow(max(0.0, sin(ang * 14.0 + uTime * 0.55) * 0.5 + 0.5), 2.5) * 0.65
                     + pow(max(0.0, sin(ang * 23.0 - uTime * 0.35 + 1.4) * 0.5 + 0.5), 3.0) * 0.35;
          float falloff = smoothstep(1.2, 0.05, dist);
          col.rgb += uFxColor * rays * falloff * uPulseGlow.w * 0.38 * mask;
        }
        if (uExtraFx.x > 0.001) {
          float fn = fbm(vec2(vLocal.x * 5.5, vLocal.y * 5.5 + uTime * 2.4));
          float heat = smoothstep(0.32, 0.85, fn);
          col.rgb += mix(vec3(1.0, 0.25, 0.04), vec3(1.0, 0.78, 0.22), heat) * heat * uExtraFx.x * 0.45 * mask;
        }
        if (uExtraFx.y > 0.001) {
          float cn = fbm(vec2(vLocal.x * 3.5 + uTime * 0.18, vLocal.y * 3.5 + uTime * 0.06));
          col.rgb = mix(col.rgb, col.rgb + uFxColor * 0.30, smoothstep(0.28, 0.82, cn) * uExtraFx.y * mask);
        }
        if (uGlint.x > 0.001) {
          float gPos = fract(uTime * max(0.1, uGlint.y)) * 2.4 - 0.7;
          float gDist = abs((vLocal.x * 0.75 + vLocal.y * 0.55) - gPos);
          float glintBand = smoothstep(0.14, 0.0, gDist);
          col.rgb += uFxColor * glintBand * uGlint.x * 0.65 * mask;
        }
        if (uNewFx2.x > 0.001) {
          float sl = 0.5 + 0.5 * sin(vLocal.y * max(40.0, uRes.y * 0.45) * 3.14159);
          col.rgb *= mix(1.0, 0.55 + 0.45 * sl, clamp(uNewFx2.x * mask, 0.0, 1.0));
        }
        if (uNewFx2.y > 0.001) {
          float gr = hash21(vLocal * 512.0 + fract(uTime * 17.3) * 100.0) - 0.5;
          col.rgb += gr * uNewFx2.y * 0.45 * mask;
        }
        if (uExtraFx.w > 0.001) {
          col.rgb *= (1.0 + uAudio * uExtraFx.w * 0.85 * mask);
        }
        if (uColorFx.w > 0.001) {
          float vd = length(vLocal - 0.5) * 1.414;
          col.rgb *= 1.0 - smoothstep(0.45, 1.15, vd) * uColorFx.w;
        }
        // 15) Extended built-in effects: Invert, Grayscale, Sepia, X-Ray, Posterize, Emboss, Sharpen, Halftone, Caustics
        if (uExtraFx2.x > 0.5) {
          int cm = int(uExtraFx2.x + 0.5);
          float lum = dot(col.rgb, vec3(0.299, 0.587, 0.114));
          vec3 targetCol = col.rgb;
          if (cm == 1) targetCol = 1.0 - col.rgb; // invert
          else if (cm == 2) targetCol = vec3(lum); // grayscale
          else if (cm == 3) targetCol = vec3(dot(col.rgb, vec3(0.393,0.769,0.189)), dot(col.rgb, vec3(0.349,0.686,0.168)), dot(col.rgb, vec3(0.272,0.534,0.131))); // sepia
          else if (cm == 4) targetCol = mix(vec3(0.05, 0.25, 0.45), vec3(0.75, 0.95, 1.0), 1.0 - lum); // xray
          col.rgb = mix(col.rgb, clamp(targetCol, 0.0, 1.0), mask);
        }
        if (uExtraFx2.y > 1.5) {
          float lv = clamp(uExtraFx2.y, 2.0, 32.0);
          col.rgb = mix(col.rgb, floor(col.rgb * lv + 0.5) / lv, mask);
        } else if (uExtraFx2.y < -0.001 && uIsSolid == 0) {
          // Sharpen / Emboss kernel
          vec2 kOff = vec2(0.002 * (uRes.y / max(1.0, uRes.x)), 0.002);
          vec3 kA = texture(uTex, clamp(uv - kOff, uvClampLo, uvClampHi)).rgb;
          vec3 kB = texture(uTex, clamp(uv + kOff, uvClampLo, uvClampHi)).rgb;
          float kStr = abs(uExtraFx2.y);
          vec3 kOut = uExtraFx2.y < -2.0 ? vec3(0.5) + (kB - kA) * (kStr - 2.0) * 2.0 : col.rgb + (col.rgb * 2.0 - kA - kB) * kStr;
          col.rgb = mix(col.rgb, clamp(kOut, 0.0, 1.0), mask);
        }
        if (uExtraFx2.z >= 50.0) {
          // Halftone dot screen
          float freq = uExtraFx2.z;
          vec2 cell = fract(vLocal * freq) - 0.5;
          float lum = dot(col.rgb, vec3(0.299, 0.587, 0.114));
          float dotMask = smoothstep(0.52 * sqrt(lum), 0.48 * sqrt(lum), length(cell));
          col.rgb = mix(col.rgb, col.rgb * (0.35 + 0.65 * dotMask), mask);
        }
        if (uExtraFx2.w > 0.001) {
          // Water Caustics shimmer
          float c1 = fbm(vLocal * 7.0 + vec2(uTime * 0.35, uTime * 0.22));
          float c2 = fbm(vLocal * 7.0 - vec2(uTime * 0.28, -uTime * 0.31) + 4.2);
          float caus = pow(clamp(1.0 - abs(c1 - c2) * 3.5, 0.0, 1.0), 3.0);
          col.rgb += uFxColor * caus * uExtraFx2.w * 0.55 * mask;
        }

        float aFinal = clamp(alphaOut, 0.0, 1.0);
        vec3 rgbOut = uPremul > 0 ? col.rgb * aFinal : col.rgb;
        outColor = vec4(rgbOut, aFinal);
      }
    `;

    function compile(type, src) {
      const sh = gl.createShader(type);
      gl.shaderSource(sh, src);
      gl.compileShader(sh);
      if (!gl.getShaderParameter(sh, gl.COMPILE_STATUS)) {
        const log = gl.getShaderInfoLog(sh) || '';
        console.error('Shader compile error:', log);
        if (window.__feReportParity) window.__feReportParity('SHADER', 'ERROR', 'CORE_SHADER_COMPILE_ERROR', 'Basis-Szenen-Shader konnte nicht kompiliert werden.', log);
        return null;
      }
      return sh;
    }
    const vs = compile(gl.VERTEX_SHADER, vsSrc);
    const fs = compile(gl.FRAGMENT_SHADER, fsSrc);
    if (!vs || !fs) return false;
    glProg = gl.createProgram();
    gl.attachShader(glProg, vs);
    gl.attachShader(glProg, fs);
    gl.linkProgram(glProg);
    if (!gl.getProgramParameter(glProg, gl.LINK_STATUS)) {
      const log = gl.getProgramInfoLog(glProg) || '';
      console.error('Program link error:', log);
      if (window.__feReportParity) window.__feReportParity('SHADER', 'ERROR', 'CORE_SHADER_LINK_ERROR', 'Basis-Szenen-Shader-Programm konnte nicht gelinkt werden.', log);
      return false;
    }

    gl.useProgram(glProg);
    glQuadBuf = gl.createBuffer();
    gl.bindBuffer(gl.ARRAY_BUFFER, glQuadBuf);
    gl.bufferData(gl.ARRAY_BUFFER, new Float32Array([-0.5,-0.5, 0.5,-0.5, -0.5,0.5, 0.5,0.5]), gl.STATIC_DRAW);

    glUvBuf = gl.createBuffer();
    gl.bindBuffer(gl.ARRAY_BUFFER, glUvBuf);
    gl.bufferData(gl.ARRAY_BUFFER, new Float32Array([0,0, 1,0, 0,1, 1,1]), gl.DYNAMIC_DRAW);

    whiteTex = createGlTex(null, false);
    neutralFlowTex = gl.createTexture();
    gl.bindTexture(gl.TEXTURE_2D, neutralFlowTex);
    gl.texImage2D(gl.TEXTURE_2D, 0, gl.RGBA, 1, 1, 0, gl.RGBA, gl.UNSIGNED_BYTE, new Uint8Array([128, 128, 128, 255]));

    const names = [
      'uRes','uCenter','uSize','uBaseSize','uIsMesh','uAngle','uFlipY',
      'uTex','uMask','uFlow','uBlendTex','uHasMask','uHasFlow','uHasBlendTex','uIsSolid','uPremul',
      'uTint','uAlpha','uTime','uAudio','uUvMin','uUvSize',
      'uWaterWaves','uWaterRipple','uWaterFlow','uShake','uSway','uSwayDir','uScroll',
      'uPulseGlow','uPulseExtra','uColorFx','uExtraFx','uOpacityFx','uBlendFx','uTintFx',
      'uColorAdj','uColorKey','uReflRefr','uUvXform','uMouseFx','uBloomPass','uNewFx','uNewFx2','uGlint','uExtraFx2','uFxColor'
    ];
    glUniforms = {};
    for (const n of names) glUniforms[n] = gl.getUniformLocation(glProg, n);
    return true;
  }

  const useGl = initWebGL();

  // Gepoolte Ping-Pong-FBOs (kein 120x/s Neuanlegen von GPU-Texturen mehr!) + Scene-FBO für Postprocess/Bloom
  const fboPool = new Map();
  function createFboPair(fw, fh) {
    const slots = [0, 1].map(() => {
      const tex = gl.createTexture();
      gl.bindTexture(gl.TEXTURE_2D, tex);
      gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_WRAP_S, gl.CLAMP_TO_EDGE);
      gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_WRAP_T, gl.CLAMP_TO_EDGE);
      gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_MIN_FILTER, gl.LINEAR);
      gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_MAG_FILTER, gl.LINEAR);
      gl.texImage2D(gl.TEXTURE_2D, 0, gl.RGBA, fw, fh, 0, gl.RGBA, gl.UNSIGNED_BYTE, null);
      const fbo = gl.createFramebuffer();
      gl.bindFramebuffer(gl.FRAMEBUFFER, fbo);
      gl.framebufferTexture2D(gl.FRAMEBUFFER, gl.COLOR_ATTACHMENT0, gl.TEXTURE_2D, tex, 0);
      gl.bindFramebuffer(gl.FRAMEBUFFER, null);
      return { fbo, tex };
    });
    return { w: fw, h: fh, slots };
  }
  function ensureFbos(w, h) {
    if (!useGl) return null;
    const sw = Number.isFinite(w) && w > 0 ? w : 64;
    const sh = Number.isFinite(h) && h > 0 ? h : 64;
    const fw = Math.max(64, Math.min(1920, Math.ceil(sw / 64) * 64));
    const fh = Math.max(64, Math.min(1080, Math.ceil(sh / 64) * 64));
    const key = `${fw}x${fh}`;
    if (fboPool.has(key)) return fboPool.get(key);
    if (fboPool.size >= 6) {
      const oldestKey = fboPool.keys().next().value;
      const old = fboPool.get(oldestKey);
      for (const s of old.slots) { gl.deleteFramebuffer(s.fbo); gl.deleteTexture(s.tex); }
      fboPool.delete(oldestKey);
    }
    const pair = createFboPair(fw, fh);
    fboPool.set(key, pair);
    return pair;
  }
  let sceneFbo = null;
  function ensureSceneFbo(w, h) {
    if (!useGl) return null;
    const fw = Math.max(64, Math.round(w)), fh = Math.max(64, Math.round(h));
    if (sceneFbo && sceneFbo.w === fw && sceneFbo.h === fh) return sceneFbo;
    if (sceneFbo) { for (const s of sceneFbo.slots) { gl.deleteFramebuffer(s.fbo); gl.deleteTexture(s.tex); } }
    sceneFbo = createFboPair(fw, fh);
    return sceneFbo;
  }

  function loadTexObj(src, wrapRepeat, nearest) {
    const obj = { img: null, glTex: null, ready: false, wrapRepeat: !!wrapRepeat, nearest: !!nearest };
    if (!src) return obj;
    const img = new Image();
    img.onload = () => {
      obj.ready = true;
      if (useGl) obj.glTex = createGlTex(img, obj.wrapRepeat, obj.nearest);
    };
    img.src = src;
    obj.img = img;
    return obj;
  }

  // ---- 1:1 Custom WE Multi-Pass Shader Effect Compiler & Runner ----
  let customQuadVao = null;
  function ensureCustomQuadVao() {
    if (!useGl || customQuadVao) return customQuadVao;
    customQuadVao = gl.createVertexArray();
    gl.bindVertexArray(customQuadVao);
    const vb = gl.createBuffer();
    gl.bindBuffer(gl.ARRAY_BUFFER, vb);
    // interleaved pos3 (0) + uv2 (1) + uv4 (4) fullscreen clip quad (stride = 36 bytes)
    gl.bufferData(gl.ARRAY_BUFFER, new Float32Array([
      -1, -1, 0,  0, 0,  0, 0, 0, 0,
       1, -1, 0,  1, 0,  1, 0, 1, 0,
      -1,  1, 0,  0, 1,  0, 1, 0, 1,
       1,  1, 0,  1, 1,  1, 1, 1, 1
    ]), gl.STATIC_DRAW);
    gl.enableVertexAttribArray(0);
    gl.vertexAttribPointer(0, 3, gl.FLOAT, false, 36, 0);
    gl.enableVertexAttribArray(1);
    gl.vertexAttribPointer(1, 2, gl.FLOAT, false, 36, 12);
    gl.enableVertexAttribArray(4);
    gl.vertexAttribPointer(4, 4, gl.FLOAT, false, 36, 20);
    gl.bindVertexArray(null);
    return customQuadVao;
  }

  function compileCustomPipeline(cp) {
    if (!useGl || !weShaderRt || !cp || !cp.passes || !cp.passes.length) return null;
    try {
      const compiledPasses = cp.passes.map(ps => {
        const prog = weShaderRt.compileProgram(ps.vertex, ps.fragment, ps, false);
        const cache = new Map();
        const loc = k => { if (!cache.has(k)) cache.set(k, gl.getUniformLocation(prog, k)); return cache.get(k); };
        gl.useProgram(prog);
        for (let i = 0; i < 8; i++) gl.uniform1i(loc('g_Texture' + i), i);
        weShaderRt.applyAnnotatedUniforms(prog, loc, ps.vertex, ps.fragment, ps.values, ps);
        const textures = (ps.textures || []).map((src, slot) => {
          if (!src || src.startsWith('_rt_')) return src;
          const sl = src.toLowerCase();
          const wrapRep = slot >= 1 && !sl.includes('mask') && !sl.includes('opacity');
          return loadTexObj(src, wrapRep, false);
        });
        return { ps, prog, loc, textures };
      });
      return { spec: cp, passes: compiledPasses, namedFbos: new Map(), scratchFbos: null };
    } catch (e) {
      console.warn('Custom WE effect shader fallback:', cp.name, e.message);
      if (window.__feReportParity) window.__feReportParity('SHADER', 'ERROR', 'CUSTOM_EFFECT_SHADER_FAILED', 'Original-WE-Effekt-Shader fehlgeschlagen — Fallback auf Built-in-Effekt.', e && e.message ? e.message : String(e), cp && cp.name ? cp.name : null);
      return null;
    }
  }

  const identMat4 = new Float32Array([1,0,0,0, 0,1,0,0, 0,0,1,0, 0,0,0,1]);
  const uvProjMat4 = new Float32Array([0.5,0,0,0, 0,0.5,0,0, 0,0,1,0, 0.5,0.5,0,1]);
  const uvProjInvMat4 = new Float32Array([2,0,0,0, 0,2,0,0, 0,0,1,0, -1,-1,0,1]);
  let lastMouseNx = 0.5, lastMouseNy = 0.5;
  function runCustomPipeline(rt, inputTex, outFbo, outW, outH, t, dt, sceneBgTex) {
    ensureCustomQuadVao();
    const nowD = new Date();
    const daytime = (nowD.getHours() * 3600 + nowD.getMinutes() * 60 + nowD.getSeconds()) / 86400;
    // Ensure named FBOs
    for (const fSpec of (rt.spec.fbos || [])) {
      const fw = Math.max(16, Math.round(outW / Math.max(1, fSpec.scale || 1)));
      const fh = Math.max(16, Math.round(outH / Math.max(1, fSpec.scale || 1)));
      const cur = rt.namedFbos.get(fSpec.name);
      if (!cur || cur.w !== fw || cur.h !== fh) {
        if (cur) { gl.deleteFramebuffer(cur.fbo); gl.deleteTexture(cur.tex); }
        const tex = gl.createTexture();
        gl.bindTexture(gl.TEXTURE_2D, tex);
        gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_WRAP_S, gl.CLAMP_TO_EDGE);
        gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_WRAP_T, gl.CLAMP_TO_EDGE);
        gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_MIN_FILTER, gl.LINEAR);
        gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_MAG_FILTER, gl.LINEAR);
        gl.texImage2D(gl.TEXTURE_2D, 0, gl.RGBA, fw, fh, 0, gl.RGBA, gl.UNSIGNED_BYTE, null);
        const fbo = gl.createFramebuffer();
        gl.bindFramebuffer(gl.FRAMEBUFFER, fbo);
        gl.framebufferTexture2D(gl.FRAMEBUFFER, gl.COLOR_ATTACHMENT0, gl.TEXTURE_2D, tex, 0);
        rt.namedFbos.set(fSpec.name, { fbo, tex, w: fw, h: fh });
      }
    }

    let prevTex = inputTex;
    let prevW = outW, prevH = outH;
    gl.bindVertexArray(customQuadVao);
    for (let pi = 0; pi < rt.passes.length; pi++) {
      const cp = rt.passes[pi];
      const ps = cp.ps;
      const isLast = pi === rt.passes.length - 1;
      const targetNamed = ps.target ? rt.namedFbos.get(ps.target) : null;
      const dstW = targetNamed ? targetNamed.w : outW;
      const dstH = targetNamed ? targetNamed.h : outH;
      let scratchFbo = null;
      if (!targetNamed && !isLast) {
        if (!rt.scratchFbos || rt.scratchFbos.w !== dstW || rt.scratchFbos.h !== dstH) {
          if (rt.scratchFbos) { for (const s of rt.scratchFbos.slots) { gl.deleteFramebuffer(s.fbo); gl.deleteTexture(s.tex); } }
          rt.scratchFbos = createFboPair(dstW, dstH);
        }
        scratchFbo = rt.scratchFbos.slots[(pi + 1) % 2];
      }
      const dstFbo = targetNamed ? targetNamed.fbo : (scratchFbo ? scratchFbo.fbo : outFbo);

      gl.bindFramebuffer(gl.FRAMEBUFFER, dstFbo);
      gl.viewport(0, 0, dstW, dstH);
      gl.disable(gl.DEPTH_TEST);
      gl.disable(gl.CULL_FACE);
      setGlBlend(isLast ? 'opaque' : 'opaque');
      gl.useProgram(cp.prog);

      const bindSlot = (slot, texObj, tw, th) => {
        gl.activeTexture(gl.TEXTURE0 + slot);
        gl.bindTexture(gl.TEXTURE_2D, texObj || whiteTex);
        gl.uniform4f(cp.loc('g_Texture' + slot + 'Resolution'), tw, th, tw, th);
        gl.uniform4f(cp.loc('g_Texture' + slot + 'Rotation'), 1, 0, 0, 1);
        gl.uniform2f(cp.loc('g_Texture' + slot + 'Translation'), 0, 0);
      };

      bindSlot(0, prevTex, prevW, prevH);
      for (let slot = 1; slot < 8; slot++) {
        const entry = cp.textures[slot];
        if (typeof entry === 'string') {
          if (entry === '_rt_FullFrameBuffer' || entry === '_rt_MipMappedFrameBuffer')
            bindSlot(slot, sceneBgTex || prevTex, outW, outH);
          else if (rt.namedFbos.has(entry)) {
            const nf = rt.namedFbos.get(entry);
            bindSlot(slot, nf.tex, nf.w, nf.h);
          } else bindSlot(slot, whiteTex, 1, 1);
        } else if (entry && entry.ready && entry.glTex) {
          bindSlot(slot, entry.glTex, entry.img?.naturalWidth || 1, entry.img?.naturalHeight || 1);
        } else {
          bindSlot(slot, whiteTex, 1, 1);
        }
      }
      for (const b of (ps.binds || [])) {
        if (b.name === 'previous') bindSlot(b.index, prevTex, prevW, prevH);
        else if (b.name === '_rt_FullFrameBuffer' || b.name === '_rt_MipMappedFrameBuffer') bindSlot(b.index, sceneBgTex || prevTex, outW, outH);
        else if (rt.namedFbos.has(b.name)) {
          const nf = rt.namedFbos.get(b.name);
          bindSlot(b.index, nf.tex, nf.w, nf.h);
        }
      }

      gl.uniformMatrix4fv(cp.loc('g_ModelViewProjectionMatrix'), false, identMat4);
      gl.uniformMatrix4fv(cp.loc('g_EffectTextureProjectionMatrix'), false, uvProjMat4);
      gl.uniformMatrix4fv(cp.loc('g_EffectTextureProjectionMatrixInverse'), false, uvProjInvMat4);
      gl.uniformMatrix4fv(cp.loc('g_EffectModelViewProjectionMatrix'), false, identMat4);
      gl.uniform1f(cp.loc('g_Time'), t);
      gl.uniform1f(cp.loc('g_Frametime'), dt);
      gl.uniform1f(cp.loc('g_Daytime'), daytime);
      gl.uniform3f(cp.loc('g_Screen'), dstW, dstH, dstW / Math.max(1, dstH));
      gl.uniform2f(cp.loc('g_PointerPosition'), mouseNx, 1 - mouseNy);
      gl.uniform2f(cp.loc('g_PointerPositionLast'), lastMouseNx, 1 - lastMouseNy);
      gl.uniform2f(cp.loc('g_ParallaxPosition'), cx * 0.5 + 0.5, cy * 0.5 + 0.5);
      weShaderRt.bindAudioUniforms(cp.loc, audioSpectrum128);
      gl.vertexAttrib4f(7, 1, 1, 1, 1);
      gl.vertexAttrib4f(2, 0, 0, 1, 0);
      gl.drawArrays(gl.TRIANGLE_STRIP, 0, 4);

      if (targetNamed) { prevTex = targetNamed.tex; prevW = targetNamed.w; prevH = targetNamed.h; }
      else if (scratchFbo) { prevTex = scratchFbo.tex; prevW = dstW; prevH = dstH; }
    }
    gl.bindVertexArray(null);
  }

  // ---- Ebenen laden (Bilder, Videos, Puppet-.mdl, Custom-Shader, Multi-Atlas-Spritesheets, Effekt-Masken/Flowmaps/Blend-Texturen) ----
  const runtimeLayers = (scene.layers || []).map((l, idx) => {
    const effects = l.effects || [];
    const hasScroll = effects.some(e => e.kind === 'scroll');
    const hasShaderFx = effects.length > 0;
    const isBaseLayer = !!(l.fullCover || l.blend === 'opaque');
    const fxPasses = effects.map(ef => ({
      spec: ef,
      pack: packEffects([ef], isBaseLayer),
      customRt: ef.customPipeline ? compileCustomPipeline(ef.customPipeline) : null,
      maskTex: ef.maskSrc ? loadTexObj(ef.maskSrc, false, false) : null,
      flowTex: ef.flowSrc ? loadTexObj(ef.flowSrc, false, false) : null,
      blendTex: ef.blendSrc ? loadTexObj(ef.blendSrc, false, false) : null
    }));
    const puppetRt = l.puppet ? initPuppetRuntime(l.puppet) : null;
    const item = {
      kind: 'layer',
      zOrder: l.zOrder ?? idx,
      spec: l,
      tint: parseHexRgb(l.tint),
      tex: null,
      atlases: null,
      video: null,
      domVideo: null,
      videoGlTex: null,
      puppetRt,
      fxPasses,
      ready: !!(l.isSolid || l.isEffectLayer),
      frameIdx: 0,
      frameAcc: 0,
      seed: idx * 1.73,
      spinSpeed: fxPasses.reduce((a, p) => a + (p.maskTex ? 0 : (p.pack.spinSpeed || 0)), 0),
      audioScale: fxPasses.reduce((a, p) => Math.max(a, p.pack.audioScale || 0), 0)
    };

    if (l.isVideo) {
      const v = document.createElement('video');
      v.dataset.baseVolume = '1';
      v.src = l.src;
      v.autoplay = true;
      v.loop = true;
      v.playsInline = true;
      v.preload = 'auto';
      v.muted = !!window.__feMuted;
      v.volume = Math.max(0, Math.min(1, Number(window.__feVolume ?? 0.65)));
      v.addEventListener('loadeddata', () => { item.ready = true; });
      if (l.fullCover && idx === 0 && !hasShaderFx && !puppetRt && !l.originAnim && !l.scaleAnim && !l.angleAnim && !l.alphaAnim && !l.tint && (l.alpha ?? 1) >= 0.99 && l.parentId == null && (l.blend === 'normal' || l.blend === 'opaque') && !(scene.layers || []).some(x => x.isEffectLayer) && !scene.bloom) {
        videoHost.appendChild(v);
        item.domVideo = v;
      } else {
        v.style.cssText = 'position:fixed;left:-9999px;top:-9999px;width:1px;height:1px;opacity:0.001;pointer-events:none;';
        document.body.appendChild(v);
        item.video = v;
        if (useGl) item.videoGlTex = createGlTex(null, false);
      }
      v.play().catch(() => { v.muted = true; v.play().catch(() => {}); });
    } else if (!l.isSolid && !l.isEffectLayer) {
      const wrapRep = hasScroll && !l.clampUVs;
      if (l.atlasFiles && l.atlasFiles.length > 1) {
        item.atlases = l.atlasFiles.map(src => loadTexObj(src, false, l.nearest));
        item.tex = item.atlases[0];
      } else if (l.src) {
        item.tex = loadTexObj(l.src, wrapRep, l.nearest);
      }
    }
    const lo = nodeIdLayerMap.get(l.id);
    if (lo) {
      lo.size = new Vec2(l.width || 0, l.height || 0);
      lo.getEffectCount = () => fxPasses.length;
      lo.getEffect = k => typeof k === 'number' ? fxPasses[k]?.spec : fxPasses.find(p => p.spec.kind === k)?.spec || null;
      if (item.video || item.domVideo) {
        const vid = item.video || item.domVideo;
        lo.play = () => vid.play().catch(() => {});
        lo.pause = () => vid.pause();
        lo.stop = () => { vid.pause(); vid.currentTime = 0; };
        lo.isPlaying = () => !vid.paused && !vid.ended;
      }
    }
    return item;
  });

  function blendModeToId(m) {
    switch (m) {
      case 'darken': return 1;
      case 'multiply': return 2;
      case 'lighten': return 3;
      case 'screen': return 4;
      case 'colordodge': return 5;
      case 'add': case 'additive': return 6;
      case 'overlay': return 7;
      case 'softlight': return 8;
      case 'subtract': return 9;
      default: return 0;
    }
  }

  function packEffects(effects, isBaseLayer) {
    const p = {
      waterWaves: [0, 3, 20, 0],
      waterRipple: [0, 2, 12, 0],
      waterFlow: [0, 0.35, 0, 0],
      shake: [0, 2.5, 2.2, 0],
      sway: [0, 1.5, 2.0, 1.4],
      swayDir: [1.0, 0.25, 0, 0],
      scroll: [0, 0, 0, isBaseLayer ? 1 : 0],
      pulseGlow: [0, 2, 0, 0],
      pulseExtra: [0, 1, 0, 3],
      colorFx: [0, 0, 0, 0],
      extraFx: [0, 0, 0, 0],
      opacityFx: [0, 1, 0, 0],
      blendFx: [0, 1, 0, 0],
      tintFx: [1, 1, 1, 0],
      colorAdj: [1, 1, 1, 0],
      colorKey: [0, 0, 0, -1],
      reflRefr: [0, 0.5, 0, 0],
      uvXform: [0, 0, 1, 1],
      uvRot: 0,
      mouseFx: [0.5, 0.5, 0, 2],
      newFx: [0, 0, 0, 0],
      newFx2: [0, 0, 0, 0],
      glint: [0, 0.65, 0, 0],
      extraFx2: [0, 0, 0, 0],
      fxColor: [1, 1, 1],
      spinSpeed: 0,
      audioScale: 0
    };
    for (const e of effects) {
      if (e.color) p.fxColor = parseHexRgb(e.color);
      switch (e.kind) {
        case 'opacity':
          p.opacityFx = [1, Math.max(0, Math.min(2, e.amount ?? 1)), e.invert ? 1 : 0, 0];
          break;
        case 'blend':
          p.blendFx = [1, Math.max(0, Math.min(2, e.amount ?? 1)), blendModeToId(e.blendMode), 0];
          break;
        case 'tint': {
          const tc = parseHexRgb(e.color || '#ffffff');
          p.tintFx = [tc[0], tc[1], tc[2], Math.max(0, Math.min(1, e.amount ?? 1))];
          break;
        }
        case 'color':
          p.colorAdj = [e.brightness ?? 1, e.contrast ?? 1, e.saturation ?? 1, e.hue ?? 0];
          break;
        case 'colorkey': {
          const kc = parseHexRgb(e.color || '#000000');
          p.colorKey = [kc[0], kc[1], kc[2], Math.max(0, e.tolerance ?? 0.12)];
          p.mouseFx[3] = Math.max(0.01, e.fuzziness ?? 0.08);
          break;
        }
        case 'reflection':
          p.reflRefr[0] = Math.max(p.reflRefr[0], Math.max(0, Math.min(1, e.amount ?? 0.7)));
          p.reflRefr[1] = e.offsetY ?? 0.5;
          p.reflRefr[2] = Math.abs(e.dirX ?? 0) > Math.abs(e.dirY ?? 1) ? 1 : 0;
          break;
        case 'refraction':
          p.reflRefr[3] = Math.max(p.reflRefr[3], Math.abs(e.strength ?? 0.08));
          break;
        case 'transform':
          p.uvXform = [e.offsetX ?? 0, e.offsetY ?? 0, e.scaleX ?? 1, e.scaleY ?? 1];
          p.uvRot = e.angle ?? 0;
          break;
        case 'cursorripple':
        case 'fluidsimulation':
          p.mouseFx[2] = Math.max(p.mouseFx[2], Math.abs(e.strength ?? 0.08));
          p.mouseFx[3] = e.speed ?? 2.2;
          break;
        case 'invert': p.extraFx2[0] = 1; break;
        case 'grayscale': p.extraFx2[0] = 2; break;
        case 'sepia': p.extraFx2[0] = 3; break;
        case 'xray': p.extraFx2[0] = 4; break;
        case 'posterize': p.extraFx2[1] = Math.max(2, e.scale ?? 6); break;
        case 'sharpen': p.extraFx2[1] = -Math.max(0.2, Math.min(1.8, e.strength ?? 0.6)); break;
        case 'emboss': p.extraFx2[1] = -(2.0 + Math.max(0.2, Math.min(2.0, e.strength ?? 0.8))); break;
        case 'kaleidoscope': p.extraFx2[2] = Math.max(3, Math.min(24, e.scale ?? 6)); break;
        case 'halftone': p.extraFx2[2] = Math.max(50, Math.min(240, e.scale ?? 90)); break;
        case 'caustics': p.extraFx2[3] = Math.max(p.extraFx2[3], Math.abs(e.strength ?? 0.45)); break;
        case 'iris': p.extraFx2[3] = -Math.max(0.2, Math.abs(e.strength ?? 0.6)); break;
        case 'waterwaves':
          p.waterWaves = [Math.max(p.waterWaves[0], Math.abs(e.strength ?? 0.04)), e.speed ?? 3, e.scale ?? 20, e.angle ?? Math.atan2(e.dirY ?? 1, e.dirX ?? 0)];
          break;
        case 'waterripple':
          p.waterRipple = [Math.max(p.waterRipple[0], Math.abs(e.strength ?? 0.03)), e.speed ?? 2, e.scale ?? 12, 1];
          break;
        case 'waterflow':
          p.waterFlow = [Math.max(p.waterFlow[0], Math.abs(e.strength ?? 0.08)), e.speed ?? 0.35, e.phase ?? 0, 1];
          break;
        case 'shake':
          p.shake = [Math.max(p.shake[0], Math.abs(e.strength ?? 0.06)), e.speed ?? 2.2, e.scale ?? 2.2, e.phase ?? 0];
          p.swayDir = [e.dirX ?? 1.0, e.dirY ?? 0.35, e.phase ?? 0, e.friction ?? 0];
          break;
        case 'foliagesway':
          p.sway = [Math.max(p.sway[0], Math.abs(e.strength ?? 0.06)), e.speed ?? 1.5, e.scale ?? 2.0, e.power ?? 1.4];
          p.swayDir = [e.dirX ?? 1.0, e.dirY ?? 0.25, e.phase ?? 0, e.friction ?? 0];
          break;
        case 'scroll': {
          let sx = e.speedX ?? 0, sy = e.speedY ?? 0;
          if (!e.hasExplicitScroll && sx === 0 && sy === 0 && (e.speed ?? 0) !== 0) sx = e.speed * 0.06;
          p.scroll = [sx, sy, (sx !== 0 || sy !== 0) ? 1 : 0, isBaseLayer ? 1 : 0];
          break;
        }
        case 'pulse': {
          const flags = (e.pulseAlpha !== false ? 1 : 0) | (e.pulseColor !== false ? 2 : 0);
          p.pulseGlow[0] = Math.max(p.pulseGlow[0], Math.min(0.95, Math.abs(e.amount ?? 0.4)));
          p.pulseGlow[1] = e.speed ?? 2.0;
          p.pulseExtra = [e.min ?? 0, e.max ?? 1, e.phase ?? 0, flags];
          break;
        }
        case 'glow':
          p.pulseGlow[2] = Math.max(p.pulseGlow[2], Math.abs(e.strength ?? 0.45));
          break;
        case 'godrays':
          p.pulseGlow[3] = Math.max(p.pulseGlow[3], Math.abs(e.strength ?? 0.45));
          break;
        case 'fire':
          p.extraFx[0] = Math.max(p.extraFx[0], Math.abs(e.strength ?? 0.45));
          break;
        case 'clouds':
          p.extraFx[1] = Math.max(p.extraFx[1], Math.abs(e.strength ?? 0.35));
          break;
        case 'blur':
          p.extraFx[2] = Math.max(p.extraFx[2], Math.abs(e.strength ?? 0.5));
          break;
        case 'radialblur':
          p.newFx2[3] = Math.max(p.newFx2[3], Math.abs(e.strength ?? 0.35));
          break;
        case 'depthparallax':
          p.newFx[0] = Math.max(p.newFx[0], Math.abs(e.strength ?? 0.04) * Math.max(0.2, Math.abs(e.scale ?? 1)));
          break;
        case 'edgeglow':
          p.newFx[1] = Math.max(p.newFx[1], Math.abs(e.strength ?? 0.7));
          break;
        case 'fisheye':
          p.newFx[2] = e.strength ?? 0.35;
          break;
        case 'swirl':
          p.newFx[3] = e.strength ?? 1.2;
          break;
        case 'scanlines':
          p.newFx2[0] = Math.max(p.newFx2[0], Math.abs(e.strength ?? 0.35));
          break;
        case 'filmgrain':
          p.newFx2[1] = Math.max(p.newFx2[1], Math.abs(e.strength ?? 0.14));
          break;
        case 'pixelate':
          p.newFx2[2] = Math.max(p.newFx2[2], Math.max(4, e.scale ?? 96));
          break;
        case 'glint':
          p.glint[0] = Math.max(p.glint[0], Math.abs(e.strength ?? 0.55));
          p.glint[1] = e.speed ?? 0.65;
          break;
        case 'audio':
          p.extraFx[3] = Math.max(p.extraFx[3], Math.abs(e.strength ?? 0.35));
          p.audioScale = Math.max(p.audioScale, 0.08);
          break;
        case 'hueshift':
          p.colorFx[0] = e.speed ?? 0.25;
          break;
        case 'chromatic': {
          const cs = Math.abs(e.strength ?? 0.008);
          p.colorFx[1] = Math.max(p.colorFx[1], Math.min(0.014, cs > 0.03 ? cs * 0.008 : cs));
          break;
        }
        case 'glitch':
          p.colorFx[2] = Math.max(p.colorFx[2], Math.abs(e.strength ?? 0.25));
          break;
        case 'vignette':
          p.colorFx[3] = Math.max(p.colorFx[3], Math.abs(e.strength ?? 0.45));
          break;
        case 'spin':
          p.spinSpeed += (e.speed ?? 0.5);
          if (e.maskSrc) p.glint[2] += (e.speed ?? 0.5);
          break;
      }
    }
    return p;
  }

  // ---- Vollwertige 1:1 Partikel-Emitter (Rate, DistMin, Color/Alpha/SizeChange, Oscillate, Vortex, MouseAttract, Trails, 3D-Flutter) ----
  function lerpColor(c0, c1, t) {
    return [c0[0] + (c1[0] - c0[0]) * t, c0[1] + (c1[1] - c0[1]) * t, c0[2] + (c1[2] - c0[2]) * t];
  }
  function createParticleEmitter(p, idx) {
    let tex = null, atlases = null;
    if (p.atlasFiles && p.atlasFiles.length > 1) {
      atlases = p.atlasFiles.map(src => loadTexObj(src, false, false));
      tex = atlases[0];
    } else if (p.src) {
      tex = loadTexObj(p.src, false, false);
    }
    const c0 = parseHexRgb(p.colorMin), c1 = parseHexRgb(p.colorMax);
    const palette = p.colorList && p.colorList.length ? p.colorList.map(parseHexRgb) : null;
    const colStart = p.colorStart ? parseHexRgb(p.colorStart) : null;
    const colEnd = p.colorEnd ? parseHexRgb(p.colorEnd) : null;
    const maxCount = Math.min(p.count ?? 48, 4096);
    const speedMul = p.speedMult ?? 1;
    const frameCount = p.frames ? p.frames.length : 0;
    const avgLife = ((p.lifeMin ?? 2) + (p.lifeMax ?? 6)) * 0.5;
    const rate = p.rate ?? 12;
    const targetInitial = p.emitFollowMouse ? 0 : Math.min(maxCount, Math.max(p.instantaneous || 0, rate > 0 ? Math.ceil(rate * avgLife) : maxCount));
    const emitZones = (p.emitZones && p.emitZones.length)
      ? p.emitZones
      : [{ originX: p.emitOriginX ?? 0, originY: p.emitOriginY ?? 0, emitW: p.emitW ?? 0, emitH: p.emitH ?? 0, distMinX: p.distMinX ?? 0, distMinY: p.distMinY ?? 0, sphere: !!p.sphereEmitter, weight: 1 }];
    const totalZoneW = emitZones.reduce((a, z) => a + (z.weight || 1), 0) || 1;
    function pickZone() {
      if (emitZones.length === 1) return emitZones[0];
      let r = Math.random() * totalZoneW;
      for (const z of emitZones) { r -= (z.weight || 1); if (r <= 0) return z; }
      return emitZones[0];
    }

    function spawnDot(prewarm, overrideX, overrideY) {
      const z = pickZone();
      let sx, sy, radDirX = 0, radDirY = 0;
      if (overrideX != null && overrideY != null) {
        sx = overrideX; sy = overrideY;
      } else if (z.sphere) {
        const a = Math.random() * Math.PI * 2;
        radDirX = Math.cos(a); radDirY = Math.sin(a);
        const rxMax = (z.emitW ?? 0) * 0.5, ryMax = (z.emitH ?? 0) * 0.5;
        const rxMin = Math.min(rxMax, z.distMinX ?? 0), ryMin = Math.min(ryMax, z.distMinY ?? 0);
        const rf = Math.sqrt(Math.random());
        sx = (z.originX ?? 0) + radDirX * (rxMin + rf * (rxMax - rxMin));
        sy = (z.originY ?? 0) + radDirY * (ryMin + rf * (ryMax - ryMin));
      } else {
        let bx = (Math.random() - 0.5) * (z.emitW ?? 0);
        let by = (Math.random() - 0.5) * (z.emitH ?? 0);
        if ((z.distMinX ?? 0) > 0 && Math.abs(bx) < z.distMinX) bx = (bx < 0 ? -1 : 1) * (z.distMinX + Math.random() * Math.max(0, (z.emitW ?? 0) * 0.5 - z.distMinX));
        if ((z.distMinY ?? 0) > 0 && Math.abs(by) < z.distMinY) by = (by < 0 ? -1 : 1) * (z.distMinY + Math.random() * Math.max(0, (z.emitH ?? 0) * 0.5 - z.distMinY));
        sx = (z.originX ?? 0) + bx;
        sy = (z.originY ?? 0) + by;
      }
      const lifeMin = p.lifeMin ?? 2;
      const lifeMax = Math.max(lifeMin + 0.1, p.lifeMax ?? 6);
      const life = lifeMin + Math.random() * (lifeMax - lifeMin);
      const age = prewarm ? Math.random() * life : 0;

      // Lokale Geschwindigkeit (+ optional Radial-Geschwindigkeit für Sphere-Emitter!)
      let vx = ((p.vxMin ?? 0) + Math.random() * ((p.vxMax ?? 0) - (p.vxMin ?? 0))) * speedMul;
      let vy = ((p.vyMin ?? 0) + Math.random() * ((p.vyMax ?? 0) - (p.vyMin ?? 0))) * speedMul;
      if (Math.abs(p.radialSpeedMax ?? 0) > 0.01 || Math.abs(p.radialSpeedMin ?? 0) > 0.01) {
        const ra = (radDirX === 0 && radDirY === 0) ? Math.random() * Math.PI * 2 : Math.atan2(radDirY, radDirX);
        const rs = ((p.radialSpeedMin ?? 0) + Math.random() * ((p.radialSpeedMax ?? 0) - (p.radialSpeedMin ?? 0))) * speedMul;
        vx += Math.cos(ra) * rs;
        vy += Math.sin(ra) * rs;
      }
      const gxW = (p.gravityX ?? 0) * speedMul, gyW = (p.gravityY ?? 0) * speedMul;
      const ca0 = Math.cos(p.angleRad ?? 0), sa0 = Math.sin(p.angleRad ?? 0);
      const sx0 = Math.abs(p.scaleX ?? 1) > 1e-4 ? (p.scaleX ?? 1) : 1;
      const sy0 = Math.abs(p.scaleY ?? 1) > 1e-4 ? (p.scaleY ?? 1) : 1;
      const gx = (gxW * ca0 + gyW * sa0) / sx0;
      const gy = (-gxW * sa0 + gyW * ca0) / sy0;
      const drag = p.drag ?? 0;
      const hasDrag = drag > 0.05;
      const effT = hasDrag ? (1 - Math.exp(-drag * age)) / drag : age;
      const gravTerm = hasDrag ? (age - effT) / drag : 0.5 * effT * effT;
      const decay = hasDrag ? Math.exp(-drag * age) : 1;
      const curVx = vx * decay + gx * effT;
      const curVy = vy * decay + gy * effT;

      const sizeMin = p.sizeMin ?? 10;
      const sizeMax = Math.max(sizeMin, p.sizeMax ?? 28);
      const alphaMin = p.alphaMin ?? 1.0;
      const alphaMax = Math.max(alphaMin, p.alphaMax ?? 1.0);
      const rotMin = p.rotMin ?? 0, rotMax = p.rotMax ?? 0;
      const angMin = p.angVelMin ?? 0, angMax = p.angVelMax ?? 0;
      const col = palette ? palette[Math.floor(Math.random() * palette.length)] : lerpColor(c0, c1, Math.random());

      return {
        x: sx + vx * effT + gx * gravTerm,
        y: sy + vy * effT + gy * gravTerm,
        vx: curVx,
        vy: curVy,
        life, age,
        sz: sizeMin + Math.random() * (sizeMax - sizeMin),
        alpha: alphaMin + Math.random() * (alphaMax - alphaMin),
        rot: rotMin + Math.random() * (rotMax - rotMin),
        rotX: (p.rotXMin ?? 0) + Math.random() * ((p.rotXMax ?? 0) - (p.rotXMin ?? 0)),
        rotY: (p.rotYMin ?? 0) + Math.random() * ((p.rotYMax ?? 0) - (p.rotYMin ?? 0)),
        angVel: (angMin + Math.random() * (angMax - angMin)) * speedMul,
        angVelX: ((p.angVelXMin ?? 0) + Math.random() * ((p.angVelXMax ?? 0) - (p.angVelXMin ?? 0))) * speedMul,
        angVelY: ((p.angVelYMin ?? 0) + Math.random() * ((p.angVelYMax ?? 0) - (p.angVelYMin ?? 0))) * speedMul,
        col,
        framePick: frameCount > 1 ? Math.floor(Math.random() * frameCount) : 0,
        ph: Math.random() * Math.PI * 2
      };
    }
    const dots = Array.from({ length: targetInitial }, () => spawnDot(true));
    const childEmitters = (p.children || []).filter(c => c && c.particle).map((c, ci) => ({
      type: c.type || 'static',
      probability: c.probability ?? 1,
      emitter: createParticleEmitter(c.particle, idx * 10 + ci + 1)
    }));
    for (const ce of childEmitters) {
      if (ce.type !== 'static') ce.emitter.dots.length = 0;
    }
    return { kind: 'particle', zOrder: p.zOrder ?? (10000 + idx), spec: p, tex, atlases, colStart, colEnd, maxCount, rate, spawnAcc: 0, dots, spawnDot, childEmitters };
  }
  const emitters = (scene.particles || []).map((p, idx) => createParticleEmitter(p, idx));

  // Text-Objekte (mit SceneScript & exakter Z-Reihenfolge!)
  const runtimeTexts = (scene.texts || []).map((txt, idx) => {
    const item = {
      kind: 'text',
      zOrder: txt.zOrder ?? (20000 + idx),
      spec: txt,
      script: null,
      curText: txt.text || ''
    };
    const lo = nodeIdLayerMap.get(txt.id) || { id: txt.id, name: txt.name || '' };
    if (!Object.getOwnPropertyDescriptor(lo, 'text')) {
      Object.defineProperty(lo, 'text', {
        get: () => item.curText,
        set: v => { item.curText = String(v ?? ''); },
        configurable: true
      });
    }
    item.script = compileSceneScript(txt.textScript, lo);
    return item;
  });
  for (const sc of allCompiledScripts) {
    if (!sc.dead && sc.applyUserProperties) {
      try { sc.applyUserProperties(scriptUserProps); } catch {}
    }
  }

  // Exakte Z-Reihenfolge aus scene.json (Ebenen, Partikel & Texte gemischt in Original-Reihenfolge!)
  const renderQueue = [...runtimeLayers, ...emitters, ...runtimeTexts].sort((a, b) => a.zOrder - b.zOrder);
  const needsSceneFbo = useGl && (runtimeLayers.some(l => l.spec.isEffectLayer) || !!scene.bloom);

  // Maus-Parallax & SceneScript Interaktive Cursor-Events (Hit-Testing auf Ebenen!)
  let tx = 0, ty = 0, cx = 0, cy = 0, mouseNx = 0.5, mouseNy = 0.5;
  const hoveredLayers = new Set();
  function hitTestScriptLayers(sx, sy) {
    const hits = new Set();
    for (const item of runtimeLayers) {
      const b = item._lastBounds;
      if (!b) continue;
      if (sx >= b.x - b.w * 0.5 && sx <= b.x + b.w * 0.5 && sy >= b.y - b.h * 0.5 && sy <= b.y + b.h * 0.5)
        hits.add(item.spec.id);
    }
    return hits;
  }
  function dispatchLayerCursor(hook, sx, sy, hits) {
    const ev = { screenPosition: new Vec2(sx / Math.max(1, cw), 1 - sy / Math.max(1, ch)), worldPosition: scriptInput.cursorWorldPosition.copy() };
    for (const sc of allCompiledScripts) {
      if (sc.dead || !sc[hook]) continue;
      if (!hits || !sc.layerObj || sc.layerObj.id == null || hits.has(sc.layerObj.id)) {
        try { sc[hook](ev); } catch {}
      }
    }
  }
  window.addEventListener('mousemove', e => {
    mouseNx = e.clientX / Math.max(1, cw);
    mouseNy = e.clientY / Math.max(1, ch);
    tx = (mouseNx - 0.5) * 2;
    ty = (mouseNy - 0.5) * 2;
    if (allCompiledScripts.length > 0) {
      const hits = hitTestScriptLayers(e.clientX, e.clientY);
      const enterSet = new Set(), leaveSet = new Set();
      for (const id of hits) if (!hoveredLayers.has(id)) { hoveredLayers.add(id); enterSet.add(id); }
      for (const id of hoveredLayers) if (!hits.has(id)) { hoveredLayers.delete(id); leaveSet.add(id); }
      if (enterSet.size) dispatchLayerCursor('cursorEnter', e.clientX, e.clientY, enterSet);
      if (leaveSet.size) dispatchLayerCursor('cursorLeave', e.clientX, e.clientY, leaveSet);
      dispatchLayerCursor('cursorMove', e.clientX, e.clientY, hits);
    }
  });
  window.addEventListener('mousedown', e => {
    if (e.button === 0) scriptInput.cursorLeftDown = true;
    if (allCompiledScripts.length > 0) dispatchLayerCursor('cursorDown', e.clientX, e.clientY, hitTestScriptLayers(e.clientX, e.clientY));
  });
  window.addEventListener('mouseup', e => {
    if (e.button === 0) scriptInput.cursorLeftDown = false;
    if (allCompiledScripts.length > 0) dispatchLayerCursor('cursorUp', e.clientX, e.clientY, hitTestScriptLayers(e.clientX, e.clientY));
  });
  window.addEventListener('click', e => {
    if (allCompiledScripts.length > 0) dispatchLayerCursor('cursorClick', e.clientX, e.clientY, hitTestScriptLayers(e.clientX, e.clientY));
  });

  function setGlBlend(mode) {
    gl.enable(gl.BLEND);
    gl.blendEquation(gl.FUNC_ADD);
    if (mode === 'lighter') gl.blendFuncSeparate(gl.SRC_ALPHA, gl.ONE, gl.ONE, gl.ONE_MINUS_SRC_ALPHA);
    else if (mode === 'screen') gl.blendFuncSeparate(gl.ONE, gl.ONE_MINUS_SRC_COLOR, gl.ONE, gl.ONE_MINUS_SRC_ALPHA);
    else if (mode === 'multiply') gl.blendFuncSeparate(gl.DST_COLOR, gl.ONE_MINUS_SRC_ALPHA, gl.ONE, gl.ONE_MINUS_SRC_ALPHA);
    else if (mode === 'darken') { gl.blendEquation(gl.MIN); gl.blendFunc(gl.ONE, gl.ONE); }
    else if (mode === 'lighten') { gl.blendEquation(gl.MAX); gl.blendFunc(gl.ONE, gl.ONE); }
    else if (mode === 'subtract') { gl.blendEquation(gl.FUNC_REVERSE_SUBTRACT); gl.blendFuncSeparate(gl.SRC_ALPHA, gl.ONE, gl.ONE, gl.ONE_MINUS_SRC_ALPHA); }
    else if (mode === 'opaque') gl.disable(gl.BLEND);
    else gl.blendFuncSeparate(gl.SRC_ALPHA, gl.ONE_MINUS_SRC_ALPHA, gl.ONE, gl.ONE_MINUS_SRC_ALPHA);
  }

  function frameUvs(frame, atlasW, atlasH) {
    if (!frame || atlasW <= 0 || atlasH <= 0) {
      return { arr: [0, 0, 1, 0, 0, 1, 1, 1], min: [0, 0], size: [1, 1] };
    }
    const x0 = frame.x / atlasW, y0 = frame.y / atlasH;
    const ux = frame.w / atlasW, uy = frame.wy / atlasH;
    const vx = frame.hx / atlasW, vy = frame.h / atlasH;
    const tl = [x0, y0];
    const tr = [x0 + ux, y0 + uy];
    const bl = [x0 + vx, y0 + vy];
    const br = [x0 + ux + vx, y0 + uy + vy];
    const minX = Math.min(tl[0], tr[0], bl[0], br[0]);
    const minY = Math.min(tl[1], tr[1], bl[1], br[1]);
    const maxX = Math.max(tl[0], tr[0], bl[0], br[0]);
    const maxY = Math.max(tl[1], tr[1], bl[1], br[1]);
    return {
      arr: [tl[0], tl[1], tr[0], tr[1], bl[0], bl[1], br[0], br[1]],
      min: [minX, minY],
      size: [Math.max(0.0001, maxX - minX), Math.max(0.0001, maxY - minY)]
    };
  }

  const tmpUvArr = new Float32Array(8);
  function drawGlGeom(tex, maskTex, flowTex, blendTex, isSolid, centerX, centerY, drawW, drawH, angleRad, tint, alpha, blend, uvInfo, fxPack, t, resW, resH, flipY, puppetRt, baseW, baseH, bloomCfg) {
    setGlBlend(blend);
    gl.useProgram(glProg);

    const aPos = gl.getAttribLocation(glProg, 'aPos');
    const aUv = gl.getAttribLocation(glProg, 'aUv');
    if (puppetRt && puppetRt.posBuf && puppetRt.uvBuf && puppetRt.idxBuf) {
      gl.bindBuffer(gl.ARRAY_BUFFER, puppetRt.posBuf);
      gl.enableVertexAttribArray(aPos);
      gl.vertexAttribPointer(aPos, 2, gl.FLOAT, false, 0, 0);
      gl.bindBuffer(gl.ARRAY_BUFFER, puppetRt.uvBuf);
      gl.enableVertexAttribArray(aUv);
      gl.vertexAttribPointer(aUv, 2, gl.FLOAT, false, 0, 0);
      gl.bindBuffer(gl.ELEMENT_ARRAY_BUFFER, puppetRt.idxBuf);
      gl.uniform1i(glUniforms.uIsMesh, 1);
      gl.uniform2f(glUniforms.uBaseSize, baseW || drawW || 1, baseH || drawH || 1);
    } else {
      gl.bindBuffer(gl.ARRAY_BUFFER, glQuadBuf);
      gl.enableVertexAttribArray(aPos);
      gl.vertexAttribPointer(aPos, 2, gl.FLOAT, false, 0, 0);
      gl.bindBuffer(gl.ARRAY_BUFFER, glUvBuf);
      tmpUvArr.set(uvInfo.arr);
      gl.bufferSubData(gl.ARRAY_BUFFER, 0, tmpUvArr);
      gl.enableVertexAttribArray(aUv);
      gl.vertexAttribPointer(aUv, 2, gl.FLOAT, false, 0, 0);
      gl.uniform1i(glUniforms.uIsMesh, 0);
      gl.uniform2f(glUniforms.uBaseSize, 1, 1);
    }

    gl.activeTexture(gl.TEXTURE0);
    gl.bindTexture(gl.TEXTURE_2D, tex || whiteTex);
    gl.uniform1i(glUniforms.uTex, 0);

    gl.activeTexture(gl.TEXTURE1);
    const hasMask = maskTex && maskTex.ready && maskTex.glTex;
    gl.bindTexture(gl.TEXTURE_2D, hasMask ? maskTex.glTex : whiteTex);
    gl.uniform1i(glUniforms.uMask, 1);
    gl.uniform1i(glUniforms.uHasMask, hasMask ? 1 : 0);

    gl.activeTexture(gl.TEXTURE2);
    const hasFlow = flowTex && flowTex.ready && flowTex.glTex;
    gl.bindTexture(gl.TEXTURE_2D, hasFlow ? flowTex.glTex : neutralFlowTex);
    gl.uniform1i(glUniforms.uFlow, 2);
    gl.uniform1i(glUniforms.uHasFlow, hasFlow ? 1 : 0);

    gl.activeTexture(gl.TEXTURE3);
    const hasBlendTex = blendTex && blendTex.ready && blendTex.glTex;
    gl.bindTexture(gl.TEXTURE_2D, hasBlendTex ? blendTex.glTex : whiteTex);
    gl.uniform1i(glUniforms.uBlendTex, 3);
    gl.uniform1i(glUniforms.uHasBlendTex, hasBlendTex ? 1 : 0);

    gl.uniform1i(glUniforms.uIsSolid, isSolid ? 1 : 0);
    gl.uniform1i(glUniforms.uPremul, (blend === 'screen' || blend === 'multiply') ? 1 : 0);
    gl.uniform2f(glUniforms.uRes, resW ?? cw, resH ?? ch);
    gl.uniform2f(glUniforms.uCenter, centerX, centerY);
    gl.uniform2f(glUniforms.uSize, drawW, drawH);
    gl.uniform1f(glUniforms.uAngle, angleRad);
    gl.uniform1f(glUniforms.uFlipY, flipY ? 1.0 : 0.0);
    gl.uniform3f(glUniforms.uTint, tint[0], tint[1], tint[2]);
    gl.uniform1f(glUniforms.uAlpha, Math.max(0, Math.min(1, alpha)));
    gl.uniform1f(glUniforms.uTime, t);
    gl.uniform1f(glUniforms.uAudio, audioBass);
    gl.uniform2f(glUniforms.uUvMin, uvInfo.min[0], uvInfo.min[1]);
    gl.uniform2f(glUniforms.uUvSize, uvInfo.size[0], uvInfo.size[1]);

    if (fxPack) {
      gl.uniform4fv(glUniforms.uWaterWaves, fxPack.waterWaves);
      gl.uniform4fv(glUniforms.uWaterRipple, fxPack.waterRipple);
      gl.uniform4fv(glUniforms.uWaterFlow, fxPack.waterFlow);
      gl.uniform4fv(glUniforms.uShake, fxPack.shake);
      gl.uniform4fv(glUniforms.uSway, fxPack.sway);
      gl.uniform4fv(glUniforms.uSwayDir, fxPack.swayDir);
      gl.uniform4fv(glUniforms.uScroll, fxPack.scroll);
      gl.uniform4fv(glUniforms.uPulseGlow, fxPack.pulseGlow);
      gl.uniform4fv(glUniforms.uPulseExtra, fxPack.pulseExtra);
      gl.uniform4fv(glUniforms.uColorFx, fxPack.colorFx);
      gl.uniform4fv(glUniforms.uExtraFx, fxPack.extraFx);
      gl.uniform4fv(glUniforms.uOpacityFx, fxPack.opacityFx);
      gl.uniform4fv(glUniforms.uBlendFx, fxPack.blendFx);
      gl.uniform4fv(glUniforms.uTintFx, fxPack.tintFx);
      gl.uniform4fv(glUniforms.uColorAdj, fxPack.colorAdj);
      gl.uniform4fv(glUniforms.uColorKey, fxPack.colorKey);
      gl.uniform4fv(glUniforms.uReflRefr, fxPack.reflRefr);
      gl.uniform4fv(glUniforms.uUvXform, fxPack.uvXform);
      gl.uniform4f(glUniforms.uMouseFx, mouseNx, mouseNy, fxPack.mouseFx[2], fxPack.mouseFx[3]);
      gl.uniform4f(glUniforms.uBloomPass, bloomCfg ? 1 : 0, bloomCfg ? bloomCfg.th : 0.7, bloomCfg ? bloomCfg.str : 1.0, fxPack.uvRot || 0);
      gl.uniform4fv(glUniforms.uNewFx, fxPack.newFx);
      gl.uniform4fv(glUniforms.uNewFx2, fxPack.newFx2);
      gl.uniform4fv(glUniforms.uGlint, fxPack.glint);
      gl.uniform4fv(glUniforms.uExtraFx2, fxPack.extraFx2 || [0,0,0,0]);
      gl.uniform3fv(glUniforms.uFxColor, fxPack.fxColor);
    } else {
      gl.uniform4f(glUniforms.uWaterWaves, 0,0,1,0);
      gl.uniform4f(glUniforms.uWaterRipple, 0,0,1,0);
      gl.uniform4f(glUniforms.uWaterFlow, 0,0,0,0);
      gl.uniform4f(glUniforms.uShake, 0,0,1,0);
      gl.uniform4f(glUniforms.uSway, 0,0,1,1);
      gl.uniform4f(glUniforms.uSwayDir, 1,0,0,0);
      gl.uniform4f(glUniforms.uScroll, 0,0,0,0);
      gl.uniform4f(glUniforms.uPulseGlow, 0,0,0,0);
      gl.uniform4f(glUniforms.uPulseExtra, 0,1,0,3);
      gl.uniform4f(glUniforms.uColorFx, 0,0,0,0);
      gl.uniform4f(glUniforms.uExtraFx, 0,0,0,0);
      gl.uniform4f(glUniforms.uOpacityFx, 0,1,0,0);
      gl.uniform4f(glUniforms.uBlendFx, 0,1,0,0);
      gl.uniform4f(glUniforms.uTintFx, 1,1,1,0);
      gl.uniform4f(glUniforms.uColorAdj, 1,1,1,0);
      gl.uniform4f(glUniforms.uColorKey, 0,0,0,-1);
      gl.uniform4f(glUniforms.uReflRefr, 0,0.5,0,0);
      gl.uniform4f(glUniforms.uUvXform, 0,0,1,1);
      gl.uniform4f(glUniforms.uMouseFx, mouseNx, mouseNy, 0, 2);
      gl.uniform4f(glUniforms.uBloomPass, bloomCfg ? 1 : 0, bloomCfg ? bloomCfg.th : 0.7, bloomCfg ? bloomCfg.str : 1.0, 0);
      gl.uniform4f(glUniforms.uNewFx, 0,0,0,0);
      gl.uniform4f(glUniforms.uNewFx2, 0,0,0,0);
      gl.uniform4f(glUniforms.uGlint, 0,0.65,0,0);
      gl.uniform4f(glUniforms.uExtraFx2, 0,0,0,0);
      gl.uniform3f(glUniforms.uFxColor, 1,1,1);
    }

    if (puppetRt && puppetRt.idxBuf) {
      gl.drawElements(gl.TRIANGLES, puppetRt.idxCount, gl.UNSIGNED_SHORT, 0);
    } else {
      gl.drawArrays(gl.TRIANGLE_STRIP, 0, 4);
    }
  }

  function renderLayerGl(item, activeTex, uvInfo, screenX, screenY, drawW, drawH, rot, alpha, t, dt, targetFbo, targetW, targetH, targetFlipY, sceneBgTex) {
    const l = item.spec;
    const passes = item.fxPasses || [];
    const baseW = l.width || 1920, baseH = l.height || 1080;
    const pup = item.puppetRt;
    const hasAnyCustom = passes.some(p => !!p.customRt);
    const bindTarget = () => {
      gl.bindFramebuffer(gl.FRAMEBUFFER, targetFbo);
      gl.viewport(0, 0, targetW, targetH);
    };

    if (passes.length === 0) {
      bindTarget();
      drawGlGeom(activeTex, null, null, null, l.isSolid, screenX, screenY, drawW, drawH, rot, item.tint, alpha, l.blend, uvInfo, null, t, cw, ch, targetFlipY, pup, baseW, baseH, null);
      return;
    }
    if (passes.length === 1 && !pup && !hasAnyCustom) {
      const p0 = passes[0];
      bindTarget();
      drawGlGeom(activeTex, p0.maskTex, p0.flowTex, p0.blendTex, l.isSolid, screenX, screenY, drawW, drawH, rot, item.tint, alpha, l.blend, uvInfo, p0.pack, t, cw, ch, targetFlipY, null, baseW, baseH, null);
      return;
    }

    // Multi-Pass Ping-Pong FBO (unterstützt Puppet-Skinning, 1:1 Custom WE Shader Pipelines UND Built-in Fallback Passes!)
    const fbos = ensureFbos(Math.abs(drawW) * dpr, Math.abs(drawH) * dpr);
    let curTex = activeTex;
    let curUv = uvInfo;
    let curSolid = l.isSolid;
    const unitUv = { arr: [0, 0, 1, 0, 0, 1, 1, 1], min: [0, 0], size: [1, 1] };
    let slotIdx = 0;

    if (pup || (hasAnyCustom && (curSolid || curUv !== unitUvFull))) {
      const dst = fbos.slots[slotIdx++ % 2];
      gl.bindFramebuffer(gl.FRAMEBUFFER, dst.fbo);
      gl.viewport(0, 0, fbos.w, fbos.h);
      gl.clearColor(0, 0, 0, 0);
      gl.clear(gl.COLOR_BUFFER_BIT);
      drawGlGeom(curTex, null, null, null, curSolid, fbos.w * 0.5, fbos.h * 0.5, fbos.w, fbos.h, 0, [1, 1, 1], 1.0, 'opaque', curUv, null, t, fbos.w, fbos.h, true, pup, baseW, baseH, null);
      curTex = dst.tex;
      curUv = unitUv;
      curSolid = false;
    }

    for (let pi = 0; pi < passes.length; pi++) {
      const pass = passes[pi];
      const isLast = pi === passes.length - 1;
      if (pass.customRt) {
        const dst = fbos.slots[slotIdx++ % 2];
        runCustomPipeline(pass.customRt, curTex, dst.fbo, fbos.w, fbos.h, t, dt, sceneBgTex);
        curTex = dst.tex;
        curUv = unitUv;
        curSolid = false;
        if (isLast) {
          bindTarget();
          drawGlGeom(curTex, null, null, null, false, screenX, screenY, drawW, drawH, rot, item.tint, alpha, l.blend, unitUv, null, t, cw, ch, targetFlipY, null, baseW, baseH, null);
        }
        continue;
      }
      if (!isLast) {
        const dst = fbos.slots[slotIdx++ % 2];
        gl.bindFramebuffer(gl.FRAMEBUFFER, dst.fbo);
        gl.viewport(0, 0, fbos.w, fbos.h);
        gl.clearColor(0, 0, 0, 0);
        gl.clear(gl.COLOR_BUFFER_BIT);
        drawGlGeom(curTex, pass.maskTex, pass.flowTex, pass.blendTex, curSolid, fbos.w * 0.5, fbos.h * 0.5, fbos.w, fbos.h, 0, [1, 1, 1], 1.0, 'opaque', curUv, pass.pack, t, fbos.w, fbos.h, true, null, baseW, baseH, null);
        curTex = dst.tex;
        curUv = unitUv;
        curSolid = false;
      } else {
        bindTarget();
        drawGlGeom(curTex, pass.maskTex, pass.flowTex, pass.blendTex, curSolid, screenX, screenY, drawW, drawH, rot, item.tint, alpha, l.blend, curUv, pass.pack, t, cw, ch, targetFlipY, null, baseW, baseH, null);
      }
    }
  }

  let lastTs = performance.now();
  const unitUvFull = { arr: [0, 0, 1, 0, 0, 1, 1, 1], min: [0, 0], size: [1, 1] };
  function updateAndDrawParticleEmitter(em, isChildEvent, t, dt, ow, oh, offX, offY, coverScale, pAmt, curTargetFbo, curTargetW, curTargetH, curFlipY, parentPw) {
    const p = em.spec;
    const hasOwnNode = p.id != null && nodeMap.has(p.id);
    const pw = hasOwnNode
      ? getWorldTransform(p.id, t)
      : (parentPw || (p.parentId != null ? getWorldTransform(p.parentId, t) : { x: p.x, y: p.y, sx: 1, sy: 1, ang: 0, alpha: 1, vis: true }));
    if (!pw.vis || pw.alpha <= 0.005) return;
    const parAlpha = p.parentId != null ? getWorldTransform(p.parentId, t).alpha : 1;
    const effLayerAlpha = hasOwnNode ? pw.alpha : (parentPw ? parentPw.alpha : (p.layerAlpha ?? 1) * parAlpha);
    const baseX = (hasOwnNode || parentPw) ? pw.x : (p.parentId != null ? pw.x + p.x : p.x);
    const baseY = (hasOwnNode || parentPw) ? pw.y : (p.parentId != null ? pw.y + p.y : p.y);
    const speedMul = p.speedMult ?? 1;
    const pCa = Math.cos(pw.ang || 0), pSa = Math.sin(pw.ang || 0);
    const psx = Math.abs(pw.sx ?? 1) > 1e-4 ? (pw.sx ?? 1) : 1;
    const psy = Math.abs(pw.sy ?? 1) > 1e-4 ? (pw.sy ?? 1) : 1;
    const pScale = ((Math.abs(psx) + Math.abs(psy)) * 0.5) || 1;
    const gxW = (p.gravityX ?? 0) * speedMul;
    const gyW = (p.gravityY ?? 0) * speedMul;
    const gx = (gxW * pCa + gyW * pSa) / psx;
    const gy = (-gxW * pSa + gyW * pCa) / psy;
    const mouseWorldX = mouseNx * ow - baseX;
    const mouseWorldY = (1 - mouseNy) * oh - baseY;

    // Rate-gesteuertes Nachspawnen bis maxCount (+ Audio-Emission & Maus-ControlPoint!)
    if (!isChildEvent && em.rate > 0 && em.dots.length < em.maxCount) {
      const audioMul = (p.audioEmitMult ?? 0) > 0 ? (0.15 + Math.pow(audioBass, p.audioEmitMult) * 4.0) : 1.0;
      em.spawnAcc += em.rate * audioMul * dt;
      while (em.spawnAcc >= 1 && em.dots.length < em.maxCount) {
        em.spawnAcc -= 1;
        const dot = p.emitFollowMouse ? em.spawnDot(false, mouseWorldX, mouseWorldY) : em.spawnDot(false);
        em.dots.push(dot);
        for (const ce of (em.childEmitters || [])) {
          if (ce.type === 'eventspawn' && Math.random() <= ce.probability && ce.emitter.dots.length < ce.emitter.maxCount)
            ce.emitter.dots.push(ce.emitter.spawnDot(false, dot.x, dot.y));
        }
      }
    }

    if (useGl) {
      gl.bindFramebuffer(gl.FRAMEBUFFER, curTargetFbo);
      gl.viewport(0, 0, curTargetW, curTargetH);
    }

    const ropePts = p.ropeMode ? [] : null;
    for (let i = em.dots.length - 1; i >= 0; i--) {
      const d = em.dots[i];
      d.age += dt;
      if (d.age >= d.life) {
        for (const ce of (em.childEmitters || [])) {
          if (ce.type === 'eventdeath' && Math.random() <= ce.probability) {
            for (let k = 0; k < Math.min(8, Math.max(1, ce.emitter.spec.instantaneous || 3)); k++)
              if (ce.emitter.dots.length < ce.emitter.maxCount) ce.emitter.dots.push(ce.emitter.spawnDot(false, d.x, d.y));
          }
        }
        if (isChildEvent || em.rate > 0) em.dots.splice(i, 1);
        else em.dots[i] = p.emitFollowMouse ? em.spawnDot(false, mouseWorldX, mouseWorldY) : em.spawnDot(false);
        continue;
      }
      const dragMul = (p.drag ?? 0) > 0 ? Math.exp(-p.drag * dt) : 1;
      d.vx = (d.vx + gx * dt) * dragMul;
      d.vy = (d.vy + gy * dt) * dragMul;
      if ((p.turbScale ?? 0) > 0) {
        d.vx += Math.sin(t * (p.turbSpeed ?? 1.5) + d.ph + d.y * 0.01) * p.turbScale * dt;
        d.vy += Math.cos(t * (p.turbSpeed ?? 1.5) * 0.8 + d.ph + d.x * 0.01) * p.turbScale * dt;
      }
      if ((p.oscPosScale ?? 0) > 0) {
        d.vx += Math.sin(t * (p.oscPosFreq ?? 1.5) + d.ph) * p.oscPosScale * dt;
        d.vy += Math.cos(t * (p.oscPosFreq ?? 1.5) + d.ph) * p.oscPosScale * dt;
      }
      if (Math.abs(p.vortexSpeed ?? 0) > 0.1) {
        const vdx = d.x - (p.vortexOffX ?? 0), vdy = d.y - (p.vortexOffY ?? 0);
        const vd = Math.hypot(vdx, vdy) || 1;
        if (vd < (p.vortexDistOuter ?? 500)) {
          const vf = 1 - Math.max(0, (vd - (p.vortexDistInner ?? 0)) / Math.max(1, (p.vortexDistOuter ?? 500) - (p.vortexDistInner ?? 0)));
          d.vx += (-vdy / vd) * p.vortexSpeed * vf * dt;
          d.vy += (vdx / vd) * p.vortexSpeed * vf * dt;
        }
      }
      if (Math.abs(p.attractStrength ?? 0) > 0.1) {
        const txA = p.attractMouse ? mouseWorldX : 0;
        const tyA = p.attractMouse ? mouseWorldY : 0;
        const adx = txA - d.x, ady = tyA - d.y;
        const ad = Math.hypot(adx, ady) || 1;
        if (ad < (p.attractThreshold ?? 400)) {
          const af = 1 - ad / (p.attractThreshold ?? 400);
          d.vx += (adx / ad) * p.attractStrength * af * dt;
          d.vy += (ady / ad) * p.attractStrength * af * dt;
        }
      }
      if (Math.abs(p.forceStrength ?? 0) > 0.1) {
        if (p.forceMouse) {
          const fdx = d.x - mouseWorldX, fdy = d.y - mouseWorldY, fd = Math.hypot(fdx, fdy) || 1;
          if (fd < 380) { d.vx += (fdx / fd) * p.forceStrength * (1 - fd / 380) * dt; d.vy += (fdy / fd) * p.forceStrength * (1 - fd / 380) * dt; }
        } else {
          d.vx += (p.forceDirX ?? 0) * p.forceStrength * dt;
          d.vy += (p.forceDirY ?? 1) * p.forceStrength * dt;
        }
      }
      if ((p.boidsStrength ?? 0) > 0 && em.dots.length < 180) {
        const br2 = (p.boidsRadius ?? 60) ** 2;
        for (let j = Math.max(0, i - 12); j < Math.min(em.dots.length, i + 12); j++) {
          if (j === i) continue;
          const o = em.dots[j], bdx = d.x - o.x, bdy = d.y - o.y, d2 = bdx * bdx + bdy * bdy;
          if (d2 > 1 && d2 < br2) { const inv = 1 / Math.sqrt(d2); d.vx += bdx * inv * p.boidsStrength * dt; d.vy += bdy * inv * p.boidsStrength * dt; }
        }
      }
      if ((p.capVelocity ?? 0) > 0) {
        const sp = Math.hypot(d.vx, d.vy);
        if (sp > p.capVelocity) { const s = p.capVelocity / sp; d.vx *= s; d.vy *= s; }
      }
      d.x += d.vx * dt;
      d.y += d.vy * dt;
      if (p.collisionPlaneY != null && baseY + d.y < p.collisionPlaneY) {
        d.y = p.collisionPlaneY - baseY;
        d.vy = Math.abs(d.vy) * (p.collisionBounce ?? 0.6);
      }
      if (p.collisionBounds) {
        const bnc = p.collisionBounce ?? 0.6;
        if (baseX + d.x < 0) { d.x = -baseX; d.vx = Math.abs(d.vx) * bnc; }
        else if (baseX + d.x > ow) { d.x = ow - baseX; d.vx = -Math.abs(d.vx) * bnc; }
        if (baseY + d.y < 0) { d.y = -baseY; d.vy = Math.abs(d.vy) * bnc; }
        else if (baseY + d.y > oh) { d.y = oh - baseY; d.vy = -Math.abs(d.vy) * bnc; }
      }
      for (const ce of (em.childEmitters || [])) {
        if (ce.type === 'eventfollow' && Math.random() < Math.min(1, (ce.emitter.rate || 8) * dt * ce.probability) && ce.emitter.dots.length < ce.emitter.maxCount)
          ce.emitter.dots.push(ce.emitter.spawnDot(false, d.x, d.y));
      }
      const angDragMul = (p.angDrag ?? 0) > 0 ? Math.exp(-p.angDrag * dt) : 1;
      d.angVel *= angDragMul; d.angVelX *= angDragMul; d.angVelY *= angDragMul;
      d.rot += d.angVel * dt;
      d.rotX += d.angVelX * dt;
      d.rotY += d.angVelY * dt;

      const u = d.age / d.life;
      let fade = 1;
      if ((p.fadeIn ?? 0) > 0 && u < p.fadeIn) fade = u / p.fadeIn;
      else if ((p.fadeOut ?? 1) < 1 && u > p.fadeOut) fade = Math.max(0, 1 - (u - p.fadeOut) / Math.max(0.01, 1 - p.fadeOut));
      if (p.alphaStart != null && p.alphaEnd != null) {
        const au = Math.max(0, Math.min(1, (u - (p.alphaChangeStart ?? 0)) / Math.max(0.01, (p.alphaChangeEnd ?? 1) - (p.alphaChangeStart ?? 0))));
        fade *= p.alphaStart + (p.alphaEnd - p.alphaStart) * au;
      }
      if ((p.oscAlphaScale ?? 0) > 0) {
        fade *= Math.max(0.05, 1 - p.oscAlphaScale * (0.5 + 0.5 * Math.sin(t * (p.oscAlphaFreq ?? 2) + d.ph)));
      }

      const su = Math.max(0, Math.min(1, (u - (p.sizeChangeStart ?? 0)) / Math.max(0.01, (p.sizeChangeEnd ?? 1) - (p.sizeChangeStart ?? 0))));
      let szScale = (p.sizeStart ?? 1) + ((p.sizeEnd ?? 1) - (p.sizeStart ?? 1)) * su;
      if ((p.oscSizeScale ?? 0) > 0) {
        szScale *= 1 + p.oscSizeScale * Math.sin(t * (p.oscSizeFreq ?? 2) + d.ph);
      }

      let drawW = d.sz * szScale * pScale * coverScale;
      let drawH = drawW;
      let drawRot = -d.rot;
      if (p.trailMode) {
        const wvx = d.vx * psx * pCa - d.vy * psy * pSa;
        const wvy = d.vx * psx * pSa + d.vy * psy * pCa;
        const spd = Math.hypot(wvx, wvy);
        drawH = Math.max(drawW, spd * (p.trailLength ?? 0.08) * coverScale);
        drawRot = Math.atan2(wvx, wvy);
      } else if (Math.abs(d.rotX) > 0.001 || Math.abs(d.rotY) > 0.001) {
        drawW *= (0.25 + 0.75 * Math.abs(Math.cos(d.rotY)));
        drawH *= (0.25 + 0.75 * Math.abs(Math.cos(d.rotX)));
      }

      const pxLoc = d.x * (pw.sx ?? 1), pyLoc = d.y * (pw.sy ?? 1);
      const wxPos = baseX + (pxLoc * pCa - pyLoc * pSa);
      const wyPos = baseY + (pxLoc * pSa + pyLoc * pCa);
      const sxPos = offX + wxPos * coverScale - cx * pAmt * (p.parallaxX ?? 0.8);
      const syPos = offY + (oh - wyPos) * coverScale - cy * pAmt * (p.parallaxY ?? 0.8);
      const a = Math.max(0, Math.min(1, d.alpha * fade * effLayerAlpha));
      if (a <= 0.005) continue;

      let col = d.col;
      if (em.colStart && em.colEnd) {
        const cu = Math.max(0, Math.min(1, (u - (p.colorChangeStart ?? 0)) / Math.max(0.01, (p.colorChangeEnd ?? 1) - (p.colorChangeStart ?? 0))));
        col = lerpColor(em.colStart, em.colEnd, cu);
      }
      const br = p.brightness ?? 1;
      const tintCol = br !== 1 ? [col[0] * br, col[1] * br, col[2] * br] : col;

      if (ropePts) {
        ropePts.push({ x: sxPos, y: syPos, w: drawW, a, col: tintCol });
        continue;
      }

      const bound = Math.max(drawW, drawH) * 2;
      if (sxPos < -bound || sxPos > cw + bound || syPos < -bound || syPos > ch + bound) continue;

      let pTex = em.tex;
      let pUv = unitUvFull;
      if (p.frames && p.frames.length > 1) {
        const fi = p.animationMode === 'randomframe'
          ? d.framePick
          : (p.animationMode === 'once'
            ? Math.min(p.frames.length - 1, Math.floor(u * p.frames.length * (p.sequenceMult || 1)))
            : Math.floor(u * p.frames.length * (p.sequenceMult || 1)) % p.frames.length);
        const fr = p.frames[fi];
        pTex = em.atlases ? em.atlases[Math.max(0, Math.min(fr.imageId || 0, em.atlases.length - 1))] : em.tex;
        if (pTex && pTex.ready) pUv = frameUvs(fr, pTex.img.naturalWidth || p.atlasWidth, pTex.img.naturalHeight || p.atlasHeight);
      }

      if (useGl && pTex && pTex.ready && pTex.glTex) {
        drawGlGeom(pTex.glTex, null, null, null, false, sxPos, syPos, drawW, drawH, drawRot, tintCol, a, p.blend, pUv, null, t, cw, ch, curFlipY, null, 1, 1, null);
      } else {
        uiCtx.save();
        uiCtx.globalAlpha = a;
        uiCtx.globalCompositeOperation = p.blend === 'screen' ? 'screen' : (p.blend === 'normal' ? 'source-over' : 'lighter');
        if (pTex && pTex.ready && pTex.img) {
          uiCtx.translate(sxPos, syPos);
          if (drawRot) uiCtx.rotate(drawRot);
          uiCtx.drawImage(pTex.img, -drawW / 2, -drawH / 2, drawW, drawH);
        } else {
          uiCtx.beginPath();
          uiCtx.arc(sxPos, syPos, Math.max(1.2, drawW * 0.28), 0, Math.PI * 2);
          uiCtx.fillStyle = `rgb(${Math.min(255, Math.round(tintCol[0]*255))},${Math.min(255, Math.round(tintCol[1]*255))},${Math.min(255, Math.round(tintCol[2]*255))})`;
          uiCtx.fill();
        }
        uiCtx.restore();
      }
    }
    if (ropePts && ropePts.length >= 2) {
      uiCtx.save();
      uiCtx.globalCompositeOperation = p.blend === 'normal' ? 'source-over' : 'lighter';
      uiCtx.lineCap = 'round'; uiCtx.lineJoin = 'round';
      for (let ri = 1; ri < ropePts.length; ri++) {
        const r0 = ropePts[ri - 1], r1 = ropePts[ri];
        uiCtx.globalAlpha = (r0.a + r1.a) * 0.5;
        uiCtx.lineWidth = Math.max(1, (r0.w + r1.w) * 0.25);
        uiCtx.strokeStyle = `rgb(${Math.min(255, Math.round(r1.col[0]*255))},${Math.min(255, Math.round(r1.col[1]*255))},${Math.min(255, Math.round(r1.col[2]*255))})`;
        uiCtx.beginPath(); uiCtx.moveTo(r0.x, r0.y); uiCtx.lineTo(r1.x, r1.y); uiCtx.stroke();
      }
      uiCtx.restore();
    }
    for (const ce of (em.childEmitters || [])) {
      updateAndDrawParticleEmitter(ce.emitter, ce.type !== 'static', t, dt, ow, oh, offX, offY, coverScale, pAmt, curTargetFbo, curTargetW, curTargetH, curFlipY, pw);
    }
  }
  function frame(ts) {
    try {
    if (economy) {
      if (ts + 0.5 < nextFrame) return;
      nextFrame = Math.max(ts, nextFrame + 1000 / 30);
      if (nextFrame === ts) nextFrame += 1000 / 30;
    }
    const dt = Math.min(0.05, Math.max(0.001, (ts - lastTs) / 1000));
    lastTs = ts;
    const t = ts * 0.001;
    worldCache.clear();
    if (drawModels) { try { drawModels(t, mouseNx, mouseNy, audioSpectrum128); } catch (error) {
      console.warn(error);
      if (window.__feReportParity) window.__feReportParity('MODEL_3D', 'ERROR', 'MODEL_RENDER_ERROR', '3D-Modell-Rendering zur Laufzeit abgestürzt (deaktiviert).', error && error.message ? error.message : String(error));
      drawModels = null;
    } }

    const nowDate = new Date();
    scriptEngine.frametime = dt;
    scriptEngine.runtime = t;
    scriptEngine.timeOfDay = (nowDate.getHours() * 3600 + nowDate.getMinutes() * 60 + nowDate.getSeconds()) / 86400;

    if (window.__feCursor) {
      mouseNx = window.__feCursor.nx;
      mouseNy = window.__feCursor.ny;
      tx = (mouseNx - 0.5) * 2;
      ty = (mouseNy - 0.5) * 2;
    }
    const pDelay = Math.max(0.02, Math.min(1.0, 1 - Math.exp(-dt / Math.max(0.02, scene.parallaxDelay || 0.1))));
    const pInfl = scene.parallaxMouseInfluence ?? 1.0;
    cx += (tx * pInfl - cx) * pDelay;
    cy += (ty * pInfl - cy) * pDelay;

    const ow = scene.orthoW || 1920, oh = scene.orthoH || 1080;
    scriptInput.cursorScreenPosition.x = mouseNx;
    scriptInput.cursorScreenPosition.y = 1 - mouseNy;
    scriptInput.cursorWorldPosition.x = mouseNx * ow;
    scriptInput.cursorWorldPosition.y = (1 - mouseNy) * oh;

    let shakeX = 0, shakeY = 0;
    if (scene.cameraShake) {
      const spd = scene.cameraShakeSpeed ?? 1.0;
      const amp = (scene.cameraShakeAmplitude ?? 0.5) * 14;
      const rgh = scene.cameraShakeRoughness ?? 1.0;
      shakeX = (Math.sin(t * spd * 1.1) + Math.sin(t * spd * 2.3 * rgh) * 0.4) * amp;
      shakeY = (Math.cos(t * spd * 0.9) + Math.cos(t * spd * 1.9 * rgh) * 0.4) * amp;
    }

    const coverScale = Math.max(cw / ow, ch / oh) * ((scene.parallax || scene.cameraShake) ? 1.04 : 1.0);
    const offX = (cw - ow * coverScale) * 0.5 + shakeX;
    const offY = (ch - oh * coverScale) * 0.5 + shakeY;
    const pAmt = scene.parallax ? (scene.parallaxAmount || 0.5) * 34 : 0;

    let curSceneFbo = null, sceneSlot = 0;
    let curTargetFbo = null, curTargetW = glCanvas.width, curTargetH = glCanvas.height, curFlipY = false;
    const clearRgb = parseHexRgb(scene.clearColor || '#000000');
    if (useGl) {
      if (needsSceneFbo) {
        curSceneFbo = ensureSceneFbo(glCanvas.width, glCanvas.height);
        curTargetFbo = curSceneFbo.slots[0].fbo;
        curTargetW = curSceneFbo.w;
        curTargetH = curSceneFbo.h;
        curFlipY = true;
      }
      gl.bindFramebuffer(gl.FRAMEBUFFER, curTargetFbo);
      gl.viewport(0, 0, curTargetW, curTargetH);
      if (needsSceneFbo && !scene.meshes.length) gl.clearColor(clearRgb[0], clearRgb[1], clearRgb[2], 1);
      else gl.clearColor(0, 0, 0, 0);
      gl.clear(gl.COLOR_BUFFER_BIT);
    }
    uiCtx.setTransform(dpr, 0, 0, dpr, 0, 0);
    uiCtx.clearRect(0, 0, cw, ch);

    // 1) Alle Ebenen, Puppet-Meshes, Postprocess-Effekt-Ebenen, Partikel & Texte in exakter Z-Reihenfolge
    for (const node of renderQueue) {
      if (node.kind === 'layer') {
        const item = node;
        const l = item.spec;
        if (item.domVideo) {
          if (scene.parallax || scene.cameraShake) {
            const dx = (-cx * pAmt * (l.parallaxX ?? 0.5) + shakeX).toFixed(1);
            const dy = (-cy * pAmt * (l.parallaxY ?? 0.5) + shakeY).toFixed(1);
            item.domVideo.style.transform = `translate3d(${dx}px, ${dy}px, 0)`;
          }
          continue;
        }

        const wt = nodeMap.has(l.id) ? getWorldTransform(l.id, t) : { x: l.x, y: l.y, sx: l.scaleX, sy: l.scaleY, ang: l.angleRad, alpha: l.alpha, vis: true };
        if (!wt.vis || wt.alpha <= 0.005) continue;

        // Postprocess / Compose / Fullscreen Effect Layer (util/effect, composelayer, copybackground)
        if (l.isEffectLayer && useGl && curSceneFbo) {
          const srcTex = curSceneFbo.slots[sceneSlot].tex;
          const nextSlot = 1 - sceneSlot;
          const dstFbo = curSceneFbo.slots[nextSlot].fbo;
          gl.bindFramebuffer(gl.FRAMEBUFFER, dstFbo);
          gl.viewport(0, 0, curSceneFbo.w, curSceneFbo.h);
          gl.clearColor(0, 0, 0, 0);
          gl.clear(gl.COLOR_BUFFER_BIT);
          // Erst bisherigen Hintergrund übernehmen, dann Effekt-Passes drauf anwenden
          drawGlGeom(srcTex, null, null, null, false, cw * 0.5, ch * 0.5, cw, ch, 0, [1, 1, 1], 1.0, 'opaque', unitUvFull, null, t, cw, ch, true, null, cw, ch, null);
          renderLayerGl(item, srcTex, unitUvFull, cw * 0.5, ch * 0.5, cw, ch, 0, wt.alpha, t, dt, dstFbo, curSceneFbo.w, curSceneFbo.h, true, srcTex);
          sceneSlot = nextSlot;
          curTargetFbo = curSceneFbo.slots[sceneSlot].fbo;
          continue;
        }

        if (item.puppetRt) updatePuppetSkin(item.puppetRt, dt, mouseNx, mouseNy, t);

        let activeTex = null;
        let activeImg = null;
        let uvInfo = unitUvFull;

        if (l.isVideo) {
          if (!item.video || item.video.readyState < 2) continue;
          if (useGl && item.videoGlTex) {
            gl.bindTexture(gl.TEXTURE_2D, item.videoGlTex);
            gl.texImage2D(gl.TEXTURE_2D, 0, gl.RGBA, gl.RGBA, gl.UNSIGNED_BYTE, item.video);
            activeTex = item.videoGlTex;
          }
          activeImg = item.video;
        } else if (!l.isSolid) {
          let curFrame = null;
          if (l.frames && l.frames.length > 1) {
            item.frameAcc += dt;
            const f = l.frames[item.frameIdx % l.frames.length];
            if (item.frameAcc >= Math.max(0.016, f.duration || 0.05)) {
              item.frameAcc -= Math.max(0.016, f.duration || 0.05);
              item.frameIdx = (item.frameIdx + 1) % l.frames.length;
            }
            curFrame = l.frames[item.frameIdx];
            const texSlot = item.atlases ? item.atlases[Math.max(0, Math.min(curFrame.imageId || 0, item.atlases.length - 1))] : item.tex;
            if (!texSlot || !texSlot.ready) continue;
            activeTex = texSlot.glTex;
            activeImg = texSlot.img;
            uvInfo = frameUvs(curFrame, activeImg.naturalWidth || l.atlasWidth, activeImg.naturalHeight || l.atlasHeight);
          } else {
            if (!item.tex || !item.tex.ready) continue;
            activeTex = item.tex.glTex;
            activeImg = item.tex.img;
          }
        }

        const audioBoost = 1 + audioBass * (item.audioScale || 0);
        const drawW = (l.width || (activeImg && (activeImg.naturalWidth || activeImg.videoWidth)) || ow) * wt.sx * audioBoost * coverScale;
        const drawH = (l.height || (activeImg && (activeImg.naturalHeight || activeImg.videoHeight)) || oh) * wt.sy * audioBoost * coverScale;
        const dx = -cx * pAmt * (l.parallaxX ?? 0.5);
        const dy = -cy * pAmt * (l.parallaxY ?? 0.5);
        const rot = -wt.ang + (item.spinSpeed ? t * item.spinSpeed : 0);
        let ax = 0, ay = 0;
        const al = l.alignment || 'center';
        if (al.includes('left')) ax = Math.abs(drawW) * 0.5;
        else if (al.includes('right')) ax = -Math.abs(drawW) * 0.5;
        if (al.includes('top')) ay = Math.abs(drawH) * 0.5;
        else if (al.includes('bottom')) ay = -Math.abs(drawH) * 0.5;
        const rcos = Math.cos(rot), rsin = Math.sin(rot);
        const alignX = ax * rcos - ay * rsin;
        const alignY = ax * rsin + ay * rcos;
        const screenX = offX + wt.x * coverScale + dx + alignX;
        const screenY = offY + (oh - wt.y) * coverScale + dy + alignY;
        item._lastBounds = { x: screenX, y: screenY, w: Math.abs(drawW), h: Math.abs(drawH) };
        const loRef = nodeIdLayerMap.get(l.id);
        if (loRef && loRef.color) item.tint = [loRef.color.x, loRef.color.y, loRef.color.z];

        if (useGl) {
          const bgTex = curSceneFbo ? curSceneFbo.slots[sceneSlot].tex : null;
          renderLayerGl(item, activeTex, uvInfo, screenX, screenY, drawW, drawH, rot, wt.alpha, t, dt, curTargetFbo, curTargetW, curTargetH, curFlipY, bgTex);
        } else if (activeImg) {
          uiCtx.save();
          uiCtx.globalAlpha = Math.max(0, Math.min(1, wt.alpha));
          uiCtx.globalCompositeOperation = l.blend === 'lighter' ? 'lighter' : (l.blend === 'screen' ? 'screen' : (l.blend === 'multiply' ? 'multiply' : 'source-over'));
          uiCtx.translate(screenX, screenY);
          if (rot) uiCtx.rotate(rot);
          uiCtx.drawImage(activeImg, -drawW / 2, -drawH / 2, drawW, drawH);
          uiCtx.restore();
        }
      } else if (node.kind === 'particle') {
        updateAndDrawParticleEmitter(node, false, t, dt, ow, oh, offX, offY, coverScale, pAmt, curTargetFbo, curTargetW, curTargetH, curFlipY, null);
      } else if (node.kind === 'text') {
        const txt = node.spec;
        const wt = nodeMap.has(txt.id) ? getWorldTransform(txt.id, t) : { x: txt.x, y: txt.y, sx: 1, sy: 1, ang: 0, alpha: txt.alpha ?? 1, vis: true };
        if (!wt.vis || wt.alpha <= 0.005) continue;
        if (node.script) {
          const out = runSceneScript(node.script, node.curText);
          if (out != null) node.curText = String(out);
        }
        if (!node.curText) continue;
        uiCtx.save();
        uiCtx.globalAlpha = Math.max(0, Math.min(1, wt.alpha));
        const pxScale = Math.max(0.1, (Math.abs(wt.sx || 1) + Math.abs(wt.sy || 1)) * 0.5);
        const fz = Math.round((txt.fontSize || 42) * pxScale * coverScale);
        const fam = txt.fontFamily ? `'${txt.fontFamily}', "Segoe UI", sans-serif` : '"Segoe UI", sans-serif';
        uiCtx.font = `600 ${fz}px ${fam}`;
        uiCtx.textAlign = txt.alignment === 'left' ? 'left' : (txt.alignment === 'right' ? 'right' : 'center');
        uiCtx.textBaseline = 'middle';
        const dx = -cx * pAmt * (txt.parallaxX ?? 1.0);
        const dy = -cy * pAmt * (txt.parallaxY ?? 1.0);
        uiCtx.translate(offX + wt.x * coverScale + dx, offY + (oh - wt.y) * coverScale + dy);
        if (wt.ang) uiCtx.rotate(-wt.ang);
        let lines = String(node.curText).replace(/\r\n/g, '\n').split('\n');
        if (txt.maxWidth > 20) {
          const wrapped = [];
          const mw = txt.maxWidth * coverScale;
          for (const rawLine of lines) {
            const words = rawLine.split(' ');
            let cur = '';
            for (const w of words) {
              const cand = cur ? cur + ' ' + w : w;
              if (uiCtx.measureText(cand).width > mw && cur) { wrapped.push(cur); cur = w; }
              else cur = cand;
            }
            wrapped.push(cur);
          }
          lines = wrapped;
        }
        const lh = fz * 1.18;
        const totalH = lines.length * lh;
        const pad = (txt.padding || 0) * coverScale;
        const vOff = txt.verticalAlignment === 'top' ? totalH * 0.5 + pad
          : (txt.verticalAlignment === 'bottom' ? -(totalH * 0.5 + pad) : 0);
        if (txt.backgroundColor) {
          let maxLineW = 0;
          for (const l of lines) maxLineW = Math.max(maxLineW, uiCtx.measureText(l).width);
          const boxW = maxLineW + pad * 2 + 12;
          const boxH = totalH + pad * 2;
          const bx = txt.alignment === 'left' ? -pad : (txt.alignment === 'right' ? -boxW + pad : -boxW * 0.5);
          uiCtx.fillStyle = txt.backgroundColor;
          uiCtx.fillRect(bx, vOff - boxH * 0.5, boxW, boxH);
        }
        if (txt.dropShadow) {
          uiCtx.shadowColor = 'rgba(0,0,0,0.65)';
          uiCtx.shadowBlur = Math.max(3, fz * 0.12);
          uiCtx.shadowOffsetX = Math.max(1, fz * 0.04);
          uiCtx.shadowOffsetY = Math.max(1, fz * 0.06);
        }
        uiCtx.fillStyle = txt.color || '#ffffff';
        const yStart = vOff - ((lines.length - 1) * lh) * 0.5;
        for (let li = 0; li < lines.length; li++) {
          if (txt.outlineColor && (txt.outlineSize || 0) > 0) {
            uiCtx.strokeStyle = txt.outlineColor;
            uiCtx.lineWidth = txt.outlineSize * coverScale * 2;
            uiCtx.lineJoin = 'round';
            uiCtx.strokeText(lines[li], 0, yStart + li * lh);
          }
          uiCtx.fillText(lines[li], 0, yStart + li * lh);
        }
        uiCtx.restore();
      }
    }
    lastMouseNx = mouseNx; lastMouseNy = mouseNy;

    // Scene-FBO final auf den Bildschirm blitten (inkl. optionalem globalem Bloom!)
    if (useGl && curSceneFbo) {
      gl.bindFramebuffer(gl.FRAMEBUFFER, null);
      gl.viewport(0, 0, glCanvas.width, glCanvas.height);
      gl.clearColor(0, 0, 0, 0);
      gl.clear(gl.COLOR_BUFFER_BIT);
      const bloomCfg = scene.bloom ? { th: scene.bloomThreshold ?? 0.65, str: scene.bloomStrength ?? 1.2 } : null;
      drawGlGeom(curSceneFbo.slots[sceneSlot].tex, null, null, null, false, cw * 0.5, ch * 0.5, cw, ch, 0, [1, 1, 1], 1.0, 'opaque', unitUvFull, null, t, cw, ch, false, null, cw, ch, bloomCfg);
    }
    } catch (err) {
      console.error('Scene frame error:', err);
    } finally {
      requestAnimationFrame(frame);
    }
  }
  requestAnimationFrame(frame);
})();
</script>
</body>
</html>
""";
        return template
            .Replace("__FONT_FACES__", fontCss.ToString())
            .Replace("__WE_SHADER_TRANSPILER__", WeShaderTranspilerJs)
            .Replace("__MODEL_RENDERER__", ModelRenderer)
            .Replace("__TITLE__", safeTitle)
            .Replace("__CLEAR__", data.ClearColor)
            .Replace("__SCENE_JSON__", dataJson);
    }
}
