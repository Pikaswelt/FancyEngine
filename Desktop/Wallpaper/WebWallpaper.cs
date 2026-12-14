using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using Windows.Media.Control;

namespace FancyEngine;

public sealed class WebWallpaperManifest
{
    public string Type { get; set; } = "web"; // "web", "scene", "video-web", "gif", "application"
    public string Title { get; set; } = "";
    public string? Entry { get; set; }        // z. B. "index.html"
    public string? Url { get; set; }          // für Online-Web-Wallpaper (https://...)
    public string? Preview { get; set; }      // z. B. "preview.jpg"
    public string? Media { get; set; }        // für video-web / gif
    public string? Executable { get; set; }   // für application (.exe)
    public string? Arguments { get; set; }    // optionale Start-Argumente für application
    public string? SourceId { get; set; }     // Steam Workshop ID / Projektordnername
    public string? SourceFolder { get; set; } // Original-Quellordner für automatische Re-Konvertierung bei Updates
    public string? UserPropertiesJson { get; set; } // Preset-/User-Property-Overrides
    public bool HasModelRendererUpdate { get; set; }
    public int ConverterVersion { get; set; } = 1;  // Konverter-Generation (alt < aktuell -> automatisch neu konvertieren)
}

/// <summary>
/// GPU-beschleunigtes WebView2-Hintergrundfenster für Web-, Szenen-, WebM-/AV1-/HEVC-Video- &amp; GIF-Wallpaper.
/// Unterstützt echte Desktop-Verankerung, Live-Audio-Spektrum (wallpaperRegisterAudioListener),
/// Desktop-Maus-Weiterleitung für Parallax/WebGL, vollständige wallpaperPropertyListener-Bridge
/// und automatisches Pausieren (Suspend) bei Spielen/Vollbild.
/// </summary>
public sealed class WebWallpaperWindow : Window, IVideoSurface
{
    static readonly string UserDataDir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "FancyEngine", "WebView2", "Wallpaper");

    readonly WebView2 _web = new() { DefaultBackgroundColor = System.Drawing.Color.Black };
    readonly DispatcherTimer _bridgeTimer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(33) };
    readonly float[] _audioLeft = new float[2048];
    readonly float[] _audioRight = new float[2048];
    readonly NAudio.Dsp.Complex[] _fftL = new NAudio.Dsp.Complex[2048];
    readonly NAudio.Dsp.Complex[] _fftR = new NAudio.Dsp.Complex[2048];
    readonly float[] _spectrum128 = new float[128];
    static readonly float[] HannWindow = BuildHann(2048);

    bool _ready;
    bool _initializing;
    bool _disposed;
    bool _suspended;
    bool _pauseSyncing;
    bool _pausePending;
    bool _audioSubscribedByPage;
    bool _audioStartedByMe;
    bool _mediaSubscribedByPage;
    bool _bridgeBusy;
    int _processCrashCount;
    DateTime _lastProcessCrashUtc = DateTime.MinValue;
    int _lastCursorX = int.MinValue, _lastCursorY = int.MinValue;
    string? _pendingTarget;
    bool _muted = true;
    double _volume = 0.65;
    string? _loadedTarget;
    DateTime _loadedWriteUtc;
    uint _browserPid;
    IntPtr _mouseHook;
    Native.LowLevelMouseProc? _mouseProc;
    IntPtr _keyHook;
    Native.LowLevelKeyboardProc? _keyProc;
    DateTime _lastLeftClickUtc = DateTime.MinValue;
    GlobalSystemMediaTransportControlsSessionManager? _mediaMgr;
    GlobalSystemMediaTransportControlsSession? _mediaSession;
    string _lastMediaTrackKey = "";
    string _lastMediaThumbKey = "";
    int _lastMediaState = -1;
    DateTime _lastTimelinePushUtc = DateTime.MinValue;

    static float[] BuildHann(int n)
    {
        var w = new float[n];
        for (int i = 0; i < n; i++) w[i] = (float)(0.5 - 0.5 * Math.Cos(2 * Math.PI * i / (n - 1)));
        return w;
    }

    System.Drawing.Rectangle _bounds;
    readonly bool _isPrimary;

    public WebWallpaperWindow(System.Drawing.Rectangle? targetBounds = null, bool isPrimary = true)
    {
        _bounds = targetBounds ?? Native.PrimaryScreenBounds();
        _isPrimary = isPrimary;
        Title = "FancyEngine Web Wallpaper";
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        ShowActivated = false;
        Background = Brushes.Black;
        Content = _web;
        Left = Top = -32000;
        Width = Height = 10;

        _bridgeTimer.Tick += (_, _) => _ = PushLiveBridgeAsync();

        SourceInitialized += (_, _) =>
        {
            Native.AddExStyle(this, Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE);
            Native.ClearOwner(this);
            Native.PlaceOn(this, _bounds, topmost: false);
            DesktopLayer.LockZOrder(this, noActivate: true);
            DesktopLayer.Attach(this, bottom: true, embed: DesktopLayer.CanEmbed, bounds: _bounds);
            InstallMouseHook();
        };
        Loaded += (_, _) =>
        {
            if (!DesktopLayer.IsWindowEmbedded(this))
                Native.PlaceOn(this, _bounds, topmost: false);
            DesktopLayer.Restack();
            _ = EnsureInitAsync();
        };
        DesktopLayer.CoveredChanged += OnCovered;
        Microsoft.Win32.SystemEvents.PowerModeChanged += OnPower;
        Closed += (_, _) =>
        {
            _disposed = true;
            UninstallMouseHook();
            _bridgeTimer.Stop();
            if (_audioStartedByMe)
            {
                _audioStartedByMe = false;
                if (ProfileManager.Current.PauseWidgets || !Config.Current.Widget("visualizer").Enabled) AudioMonitor.Instance.Stop();
            }
            DesktopLayer.CoveredChanged -= OnCovered;
            Microsoft.Win32.SystemEvents.PowerModeChanged -= OnPower;
            WallpaperAudioDucking.UnregisterOwnPid(_browserPid);
            _browserPid = 0;
            DetachMediaBridge();
            DesktopLayer.Detach(this);
            try { _web.Dispose(); } catch { }
        };
    }

    async Task EnsureInitAsync()
    {
        if (_ready || _initializing || _disposed) return;
        _initializing = true;
        try
        {
            var env = await WebViewShared.GetEnvironmentAsync();
            if (_disposed) return;
            await _web.EnsureCoreWebView2Async(env);
            if (_disposed)
            {
                try { _web.Dispose(); } catch { }
                return;
            }

            var core = _web.CoreWebView2;
            _browserPid = core.BrowserProcessId;
            WallpaperAudioDucking.RegisterOwnPid(_browserPid);
            core.Settings.AreDefaultContextMenusEnabled = false;
            core.Settings.AreDevToolsEnabled = false;
            core.Settings.IsStatusBarEnabled = false;
            core.Settings.IsZoomControlEnabled = false;
            core.Settings.IsBuiltInErrorPageEnabled = false;
            core.NewWindowRequested += (_, e) => e.Handled = true;
            core.ProcessFailed += (_, e) =>
            {
                if (!string.IsNullOrEmpty(_loadedTarget))
                    ParityLog.RecordRuntime(_loadedTarget, "ERROR", "WEBVIEW", "WEBVIEW_PROCESS_FAILED", $"WebView2-Renderer-Prozess abgestürzt ({e.ProcessFailedKind}).");
                if (App.Exiting || _disposed || string.IsNullOrEmpty(_loadedTarget)) return;
                var now = DateTime.UtcNow;
                if ((now - _lastProcessCrashUtc).TotalSeconds > 30) _processCrashCount = 0;
                _lastProcessCrashUtc = now;
                if (++_processCrashCount > 3)
                {
                    ParityLog.RecordRuntime(_loadedTarget, "ERROR", "WEBVIEW", "WEBVIEW_CRASH_LOOP", "WebView2-Prozess wiederholt abgestürzt — automatischer Neustart gestoppt.");
                    return;
                }
                Dispatcher.BeginInvoke(() => { if (!_disposed && !string.IsNullOrEmpty(_loadedTarget)) NavigateTarget(_loadedTarget); });
            };
            core.WebMessageReceived += (_, e) =>
            {
                try
                {
                    var msg = e.TryGetWebMessageAsString();
                    if (msg == "fe:audio-register")
                    {
                        _audioSubscribedByPage = true;
                        if (!DesktopLayer.IsBoundsCovered(_bounds))
                        {
                            AudioMonitor.Instance.Start();
                            _audioStartedByMe = true;
                        }
                    }
                    else if (msg == "fe:media-register")
                    {
                        _mediaSubscribedByPage = true;
                        _ = EnsureMediaBridgeAsync();
                    }
                    else if (msg.StartsWith("fe:diag:", StringComparison.Ordinal) && !string.IsNullOrEmpty(_loadedTarget))
                    {
                        using var doc = JsonDocument.Parse(msg.AsMemory(8));
                        var r = doc.RootElement;
                        string sev = r.TryGetProperty("severity", out var sEl) ? (sEl.GetString() ?? "WARN") : "WARN";
                        string cat = r.TryGetProperty("category", out var cEl) ? (cEl.GetString() ?? "RUNTIME") : "RUNTIME";
                        string code = r.TryGetProperty("code", out var cdEl) ? (cdEl.GetString() ?? "JS_DIAG") : "JS_DIAG";
                        string text = r.TryGetProperty("message", out var mEl) ? (mEl.GetString() ?? "") : "";
                        string? obj = r.TryGetProperty("obj", out var oEl) && oEl.ValueKind == JsonValueKind.String ? oEl.GetString() : null;
                        string? srcRef = r.TryGetProperty("ref", out var rfEl) && rfEl.ValueKind == JsonValueKind.String ? rfEl.GetString() : null;
                        string? details = r.TryGetProperty("details", out var dEl) && dEl.ValueKind == JsonValueKind.String ? dEl.GetString() : null;
                        ParityLog.RecordRuntime(_loadedTarget, sev, cat, code, text, obj, srcRef, details);
                    }
                    else if (msg.StartsWith("fe:env:", StringComparison.Ordinal) && !string.IsNullOrEmpty(_loadedTarget))
                    {
                        using var doc = JsonDocument.Parse(msg.AsMemory(7));
                        if (doc.RootElement.ValueKind == JsonValueKind.Object)
                        {
                            var env = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                            foreach (var p in doc.RootElement.EnumerateObject())
                                env[p.Name] = p.Value.ValueKind == JsonValueKind.String ? (p.Value.GetString() ?? "") : p.Value.ToString();
                            ParityLog.RecordRuntimeEnv(_loadedTarget, env);
                        }
                    }
                }
                catch { }
            };

            // Vollständige Wallpaper-Engine-Kompatibilitäts-Bridge (Audio-Spektrum, Media-SMTC, Maus-Parallax, Properties, Volume, Pause)
            string initMuted = _muted ? "true" : "false";
            string initVol = _volume.ToString("0.###", CultureInfo.InvariantCulture);
            await core.AddScriptToExecuteOnDocumentCreatedAsync($$"""
                window.__feVolume = {{initVol}};
                window.__feMuted = {{initMuted}};
                window.__feCursor = { nx: 0.5, ny: 0.5, x: 960, y: 540 };
                window.__feAudioCbs = [];
                window.__feMediaStatusCbs = [];
                window.__feMediaPropsCbs = [];
                window.__feMediaPlaybackCbs = [];
                window.__feMediaTimelineCbs = [];
                window.__feMediaThumbCbs = [];
                window.__fePendingGeneralProps = null;
                window.__fePendingUserProps = null;
                window.__feDirFiles = {};
                window.__fePropsDelivered = false;
                window.PLAYBACK_STOPPED = 0;
                window.PLAYBACK_PLAYING = 1;
                window.PLAYBACK_PAUSED = 2;
                window.__feDeliverProps = function(gen, user) {
                  if (gen) window.__fePendingGeneralProps = gen;
                  if (user) window.__fePendingUserProps = user;
                  const l = window.__fePropListenerValue || window.wallpaperPropertyListener;
                  if (!l) return false;
                  try { if (window.__fePendingGeneralProps && l.applyGeneralProperties) l.applyGeneralProperties(window.__fePendingGeneralProps); } catch (e) {}
                  try { if (window.__fePendingUserProps && l.applyUserProperties) l.applyUserProperties(window.__fePendingUserProps); } catch (e) {}
                  window.__fePropsDelivered = true;
                  return true;
                };
                try {
                  let _propListener = window.wallpaperPropertyListener;
                  Object.defineProperty(window, 'wallpaperPropertyListener', {
                    configurable: true,
                    enumerable: true,
                    get() { return _propListener; },
                    set(v) {
                      _propListener = v;
                      window.__fePropListenerValue = v;
                      if (v && (window.__fePendingGeneralProps || window.__fePendingUserProps)) {
                        setTimeout(() => window.__feDeliverProps(), 0);
                      }
                    }
                  });
                } catch (e) {}
                (function watchPropListener() {
                  let tries = 0;
                  const iv = setInterval(() => {
                    tries++;
                    if (window.wallpaperPropertyListener && !window.__fePropsDelivered && (window.__fePendingGeneralProps || window.__fePendingUserProps)) {
                      window.__feDeliverProps();
                    }
                    if (window.__fePropsDelivered || tries > 120) clearInterval(iv);
                  }, 150);
                })();
                window.__feAudioContexts = [];
                try {
                  ['AudioContext', 'webkitAudioContext'].forEach(k => {
                    const Orig = window[k];
                    if (typeof Orig !== 'function') return;
                    window[k] = new Proxy(Orig, {
                      construct(target, args, newTarget) {
                        const ctx = Reflect.construct(target, args, newTarget);
                        try { window.__feAudioContexts.push(ctx); if (!window.__feMuted && ctx.state === 'suspended') ctx.resume().catch(() => {}); } catch (e) {}
                        return ctx;
                      }
                    });
                  });
                } catch (e) {}
                function applyMediaEl(el) {
                  if (!el) return;
                  try {
                    const base = Number(el.dataset.baseVolume ?? 1);
                    el.muted = window.__feMuted;
                    el.volume = Math.max(0, Math.min(1, window.__feVolume * (isFinite(base) ? base : 1)));
                    el.dataset.feApplied = '1';
                    if (!window.__feMuted && el.paused && !el.ended && el.dataset.feManual !== '1') {
                      el.play().catch(() => {});
                    }
                  } catch (e) {}
                }
                window.__feApplyVolume = function(muted, vol) {
                  window.__feMuted = !!muted;
                  window.__feVolume = Math.max(0, Math.min(1, Number(vol) || 0));
                  try { document.querySelectorAll('audio, video').forEach(applyMediaEl); } catch (e) {}
                  try {
                    if (!window.__feMuted) {
                      for (const ctx of window.__feAudioContexts) {
                        if (ctx && ctx.state === 'suspended') ctx.resume().catch(() => {});
                      }
                    }
                  } catch (e) {}
                  try {
                    for (let i = 0; i < window.frames.length; i++) {
                      try { window.frames[i].postMessage({ __feAudio: 1, muted: window.__feMuted, vol: window.__feVolume }, '*'); } catch (e) {}
                    }
                  } catch (e) {}
                  try {
                    if (typeof window.__feOnVolumeChange === 'function')
                      window.__feOnVolumeChange(window.__feMuted, window.__feVolume);
                  } catch (e) {}
                };
                window.addEventListener('message', e => {
                  try {
                    if (e.data && e.data.__feAudio === 1)
                      window.__feApplyVolume(e.data.muted, e.data.vol);
                  } catch (err) {}
                });
                try {
                  const origPlay = HTMLMediaElement.prototype.play;
                  HTMLMediaElement.prototype.play = function() {
                    if (this.dataset.feManual !== '1' && this.dataset.feApplied !== '1') applyMediaEl(this);
                    return origPlay.apply(this, arguments);
                  };
                } catch (e) {}
                try {
                  const mo = new MutationObserver(muts => {
                    for (const m of muts) {
                      for (const node of m.addedNodes) {
                        if (!node || node.nodeType !== 1) continue;
                        if (node.matches && node.matches('audio, video')) applyMediaEl(node);
                        if (node.querySelectorAll) node.querySelectorAll('audio, video').forEach(applyMediaEl);
                      }
                    }
                  });
                  const startObs = () => {
                    if (document.documentElement) mo.observe(document.documentElement, { childList: true, subtree: true });
                  };
                  if (document.documentElement) startObs();
                  else document.addEventListener('DOMContentLoaded', startObs, { once: true });
                } catch (e) {}
                window.__feResumeMedia = function() {
                  try {
                    document.querySelectorAll('video, audio').forEach(el => {
                      if (el.paused && !el.ended && el.dataset.feManual !== '1') {
                        el.play().catch(() => {});
                      }
                    });
                  } catch (e) {}
                  try {
                    if (typeof window.__feOnResume === 'function') window.__feOnResume();
                  } catch (e) {}
                };
                window.__feMouseMove = function(nx, ny, x, y) {
                  window.__feCursor = { nx, ny, x, y };
                  try {
                    const ev = new MouseEvent('mousemove', { clientX: x, clientY: y, screenX: x, screenY: y, bubbles: true });
                    const pev = typeof PointerEvent === 'function'
                      ? new PointerEvent('pointermove', { clientX: x, clientY: y, screenX: x, screenY: y, bubbles: true, pointerId: 1, pointerType: 'mouse' })
                      : null;
                    const el = document.elementFromPoint ? document.elementFromPoint(x, y) : null;
                    if (el && el.dispatchEvent) { el.dispatchEvent(ev); if (pev) el.dispatchEvent(pev); }
                    else { document.dispatchEvent(ev); if (pev) document.dispatchEvent(pev); }
                    window.dispatchEvent(ev);
                  } catch (e) {}
                };
                window.__feMouseEvent = function(type, btn, x, y, deltaY) {
                  try {
                    const el = (document.elementFromPoint && document.elementFromPoint(x, y)) || document.body || document;
                    if (type === 'wheel') {
                      const wev = new WheelEvent('wheel', { clientX: x, clientY: y, deltaY: deltaY || 0, bubbles: true, cancelable: true });
                      el.dispatchEvent(wev);
                      window.dispatchEvent(wev);
                      return;
                    }
                    const init = { clientX: x, clientY: y, screenX: x, screenY: y, button: btn || 0, buttons: type === 'mousedown' ? (btn === 2 ? 2 : 1) : 0, bubbles: true, cancelable: true };
                    if (typeof PointerEvent === 'function' && (type === 'mousedown' || type === 'mouseup')) {
                      el.dispatchEvent(new PointerEvent(type === 'mousedown' ? 'pointerdown' : 'pointerup', Object.assign({ pointerId: 1, pointerType: 'mouse' }, init)));
                    }
                    const ev = new MouseEvent(type, init);
                    el.dispatchEvent(ev);
                    window.dispatchEvent(ev);
                  } catch (e) {}
                };
                window.__feKeyEvent = function(type, key, code, keyCode) {
                  try {
                    const ev = new KeyboardEvent(type, { key, code, keyCode, which: keyCode, bubbles: true, cancelable: true });
                    document.dispatchEvent(ev);
                    window.dispatchEvent(ev);
                  } catch (e) {}
                };
                window.wallpaperPluginListener = {
                  onPluginLoaded() {}
                };
                window.__fePushAudio = function(arr) {
                  for (const cb of window.__feAudioCbs) {
                    try { cb(arr); } catch (e) {}
                  }
                };
                window.__fePushMedia = function(kind, payload) {
                  const list = kind === 'status' ? window.__feMediaStatusCbs
                    : kind === 'props' ? window.__feMediaPropsCbs
                    : kind === 'playback' ? window.__feMediaPlaybackCbs
                    : kind === 'timeline' ? window.__feMediaTimelineCbs
                    : window.__feMediaThumbCbs;
                  for (const cb of list) { try { cb(payload); } catch (e) {} }
                };
                window.wallpaperRegisterAudioListener = function(cb) {
                  if (typeof cb === 'function') {
                    window.__feAudioCbs.push(cb);
                    try { window.chrome && window.chrome.webview && window.chrome.webview.postMessage('fe:audio-register'); } catch (e) {}
                  }
                };
                function regMedia(arr, cb) {
                  if (typeof cb === 'function') {
                    arr.push(cb);
                    try { window.chrome && window.chrome.webview && window.chrome.webview.postMessage('fe:media-register'); } catch (e) {}
                  }
                }
                window.wallpaperRegisterMediaStatusListener = cb => regMedia(window.__feMediaStatusCbs, cb);
                window.wallpaperRegisterMediaPropertiesListener = cb => regMedia(window.__feMediaPropsCbs, cb);
                window.wallpaperRegisterMediaPlaybackListener = cb => regMedia(window.__feMediaPlaybackCbs, cb);
                window.wallpaperRegisterMediaTimelineListener = cb => regMedia(window.__feMediaTimelineCbs, cb);
                window.wallpaperRegisterMediaThumbnailListener = cb => regMedia(window.__feMediaThumbCbs, cb);
                window.wallpaperRequestRandomFileForProperty = function(prop, cb) {
                  let picked = '';
                  try {
                    const list = window.__feDirFiles && window.__feDirFiles[prop];
                    if (Array.isArray(list) && list.length > 0) {
                      picked = list[Math.floor(Math.random() * list.length)] || '';
                    }
                  } catch (e) {}
                  if (typeof cb === 'function') try { cb(prop, picked); } catch (e) {}
                };
                // 1:1 Paritäts- & Laufzeit-Diagnose-Bridge
                window.__feDiagSent = 0;
                window.__feDiagSeen = Object.create(null);
                window.__feReportParity = function(category, severity, code, message, details, obj, ref) {
                  try {
                    const key = (category||'') + '|' + (code||'') + '|' + (obj||'') + '|' + (ref||'') + '|' + String(message||'').slice(0, 120);
                    const n = (window.__feDiagSeen[key] || 0) + 1;
                    window.__feDiagSeen[key] = n;
                    if (n > 3 && n !== 10 && n !== 50 && n !== 200) return;
                    if (window.__feDiagSent >= 240) return;
                    window.__feDiagSent++;
                    const payload = JSON.stringify({
                      category: String(category || 'RUNTIME'),
                      severity: String(severity || 'WARN'),
                      code: String(code || 'RUNTIME_ISSUE'),
                      message: String(message || ''),
                      details: details ? String(details).slice(0, 1200) : undefined,
                      obj: obj ? String(obj).slice(0, 100) : undefined,
                      ref: ref ? String(ref).slice(0, 200) : undefined
                    });
                    if (window.chrome && window.chrome.webview) window.chrome.webview.postMessage('fe:diag:' + payload);
                  } catch (e) {}
                };
                window.__feReportEnv = function(envObj) {
                  try {
                    if (window.chrome && window.chrome.webview && envObj)
                      window.chrome.webview.postMessage('fe:env:' + JSON.stringify(envObj));
                  } catch (e) {}
                };
                window.addEventListener('error', function(ev) {
                  try {
                    const t = ev && ev.target;
                    if (t && t !== window && t.tagName) {
                      const tag = String(t.tagName).toUpperCase();
                      if (tag === 'IMG' || tag === 'VIDEO' || tag === 'AUDIO' || tag === 'SCRIPT' || tag === 'LINK') {
                        const src = t.currentSrc || t.src || t.href || '';
                        if (src) window.__feReportParity('ASSETS', 'ERROR', 'RESOURCE_LOAD_FAILED', tag + '-Asset konnte zur Laufzeit nicht geladen werden.', null, tag, src);
                        return;
                      }
                    }
                    if (ev && ev.message) {
                      window.__feReportParity('RUNTIME', 'ERROR', 'JS_UNCAUGHT_ERROR', ev.message, (ev.filename || '') + ':' + (ev.lineno || 0) + ':' + (ev.colno || 0));
                    }
                  } catch (e) {}
                }, true);
                window.addEventListener('unhandledrejection', function(ev) {
                  try {
                    const r = ev && ev.reason;
                    const msg = r && r.message ? r.message : String(r || 'Unhandled Promise Rejection');
                    window.__feReportParity('RUNTIME', 'ERROR', 'JS_UNHANDLED_REJECTION', msg, r && r.stack ? String(r.stack).slice(0, 600) : null);
                  } catch (e) {}
                });
                window.addEventListener('webglcontextlost', function() {
                  window.__feReportParity('WEBGL', 'ERROR', 'WEBGL_CONTEXT_LOST', 'WebGL-Kontext ging zur Laufzeit verloren.');
                }, true);
                """);

            core.DOMContentLoaded += async (_, _) =>
            {
                core.IsMuted = _muted;
                await ApplyAudioJsAsync();
            };

            core.NavigationCompleted += async (_, e) =>
            {
                if (_disposed) return;
                if (!e.IsSuccess && !string.IsNullOrEmpty(_loadedTarget))
                    ParityLog.RecordRuntime(_loadedTarget, "ERROR", "WEBVIEW", "NAVIGATION_FAILED", $"WebView2-Navigation fehlgeschlagen ({e.WebErrorStatus}).", sourceRef: _loadedTarget);
                else if (e.IsSuccess)
                    _processCrashCount = 0;
                core.IsMuted = _muted;
                await ApplyAudioJsAsync();
                await PushProjectPropertiesAsync(_loadedTarget);
                await UpdatePauseAsync();
                if (!_disposed && !_suspended && !_bridgeTimer.IsEnabled) _bridgeTimer.Start();
            };

            if (_disposed) return;
            _ready = true;
            if (!string.IsNullOrEmpty(_pendingTarget))
            {
                var target = _pendingTarget;
                _pendingTarget = null;
                NavigateTarget(target);
            }
        }
        catch (Exception ex)
        {
            Config.Log(ex);
        }
        finally
        {
            _initializing = false;
        }
    }

    public void Play(string file, bool muted, double volume)
    {
        _muted = muted;
        _volume = Math.Clamp(volume, 0, 1);

        if (!_ready)
        {
            _pendingTarget = file;
            _ = EnsureInitAsync();
            return;
        }

        var writeUtc = File.Exists(file) ? File.GetLastWriteTimeUtc(file) : DateTime.MinValue;
        if (!string.Equals(_loadedTarget, file, StringComparison.OrdinalIgnoreCase) || writeUtc != _loadedWriteUtc)
        {
            _loadedWriteUtc = writeUtc;
            NavigateTarget(file);
        }
        else
        {
            SetAudio(muted, volume);
        }
    }

    public void SetAudio(bool muted, double volume)
    {
        _muted = muted;
        _volume = Math.Clamp(volume, 0, 1);
        if (_ready && !_suspended && _web.CoreWebView2 != null)
        {
            _web.CoreWebView2.IsMuted = _muted;
            _ = ApplyAudioJsAsync();
        }
    }

    /// <summary>Überträgt geänderte Wallpaper-Engine-Benutzereigenschaften live an das laufende Web-/Scene-Wallpaper.</summary>
    public void ApplyUserPropertiesOverride(string? target)
    {
        if (!_ready || _web.CoreWebView2 == null) return;
        _ = PushProjectPropertiesAsync(target ?? _loadedTarget);
    }

    void InstallMouseHook()
    {
        if (_mouseHook == IntPtr.Zero)
        {
            _mouseProc = OnLowLevelMouse;
            _mouseHook = Native.SetWindowsHookEx(Native.WH_MOUSE_LL, _mouseProc, Native.GetModuleHandle(null), 0);
        }
        if (_keyHook == IntPtr.Zero)
        {
            _keyProc = OnLowLevelKey;
            _keyHook = Native.SetWindowsHookEx(Native.WH_KEYBOARD_LL, _keyProc, Native.GetModuleHandle(null), 0);
        }
    }

    void UninstallMouseHook()
    {
        if (_mouseHook != IntPtr.Zero)
        {
            Native.UnhookWindowsHookEx(_mouseHook);
            _mouseHook = IntPtr.Zero;
        }
        _mouseProc = null;
        if (_keyHook != IntPtr.Zero)
        {
            Native.UnhookWindowsHookEx(_keyHook);
            _keyHook = IntPtr.Zero;
        }
        _keyProc = null;
    }

    public void UpdateBounds(System.Drawing.Rectangle bounds)
    {
        if (_bounds == bounds) return;
        _bounds = bounds;
        if (!IsLoaded) return;
        if (DesktopLayer.IsWindowEmbedded(this))
            DesktopLayer.UpdateEmbeddedBounds(this, _bounds);
        else
            Native.PlaceOn(this, _bounds, topmost: false);
    }

    IntPtr OnLowLevelKey(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0 && _ready && !_suspended && !DesktopLayer.IsBoundsCovered(_bounds) && _web.CoreWebView2 != null)
        {
            int msg = wParam.ToInt32();
            if (msg is Native.WM_KEYDOWN or Native.WM_KEYUP)
            {
                try
                {
                    var hostHwnd = Native.Handle(this);
                    if (Native.IsDesktopForeground(hostHwnd))
                    {
                        var kb = Marshal.PtrToStructure<Native.KBDLLHOOKSTRUCT>(lParam);
                        (string Key, string Code, int Vk) mapped = kb.vkCode switch
                        {
                            0x20 => (" ", "Space", 32),
                            0x26 => ("ArrowUp", "ArrowUp", 38),
                            0x28 => ("ArrowDown", "ArrowDown", 40),
                            0x25 => ("ArrowLeft", "ArrowLeft", 37),
                            0x27 => ("ArrowRight", "ArrowRight", 39),
                            0x57 => ("w", "KeyW", 87),
                            0x41 => ("a", "KeyA", 65),
                            0x53 => ("s", "KeyS", 83),
                            0x44 => ("d", "KeyD", 68),
                            0x0D => ("Enter", "Enter", 13),
                            0x52 => ("r", "KeyR", 82),
                            _ => default((string Key, string Code, int Vk))
                        };
                        if (!string.IsNullOrEmpty(mapped.Code))
                        {
                            string evType = msg == Native.WM_KEYDOWN ? "keydown" : "keyup";
                            string js = $"window.__feKeyEvent&&window.__feKeyEvent('{evType}',{JsonSerializer.Serialize(mapped.Key)},'{mapped.Code}',{mapped.Vk});";
                            Dispatcher.BeginInvoke(() => { try { _ = _web.CoreWebView2?.ExecuteScriptAsync(js); } catch { } });
                        }
                    }
                }
                catch { }
            }
        }
        return Native.CallNextHookEx(_keyHook, nCode, wParam, lParam);
    }

    IntPtr OnLowLevelMouse(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0 && _ready && !_suspended && !DesktopLayer.IsBoundsCovered(_bounds) && _web.CoreWebView2 != null)
        {
            int msg = wParam.ToInt32();
            if (msg is Native.WM_LBUTTONDOWN or Native.WM_LBUTTONUP or Native.WM_RBUTTONDOWN or Native.WM_RBUTTONUP
                or Native.WM_MBUTTONDOWN or Native.WM_MBUTTONUP or Native.WM_MOUSEWHEEL)
            {
                try
                {
                    var info = Marshal.PtrToStructure<Native.MSLLHOOKSTRUCT>(lParam);
                    var hostHwnd = Native.Handle(this);
                    if (_bounds.Contains(info.pt.x, info.pt.y) && Native.IsPointOverDesktop(info.pt.x, info.pt.y, hostHwnd))
                    {
                        var scr = _bounds;
                        int lx = Math.Clamp(info.pt.x - scr.Left, 0, scr.Width);
                        int ly = Math.Clamp(info.pt.y - scr.Top, 0, scr.Height);
                        string? js = null;
                        if (msg == Native.WM_LBUTTONDOWN) js = $"window.__feMouseEvent&&window.__feMouseEvent('mousedown',0,{lx},{ly},0);";
                        else if (msg == Native.WM_LBUTTONUP)
                        {
                            var now = DateTime.UtcNow;
                            bool dbl = (now - _lastLeftClickUtc).TotalMilliseconds < 360;
                            _lastLeftClickUtc = now;
                            js = $"window.__feMouseEvent&&(window.__feMouseEvent('mouseup',0,{lx},{ly},0),window.__feMouseEvent('click',0,{lx},{ly},0)"
                                 + (dbl ? $",window.__feMouseEvent('dblclick',0,{lx},{ly},0)" : "") + ");";
                        }
                        else if (msg == Native.WM_RBUTTONDOWN) js = $"window.__feMouseEvent&&window.__feMouseEvent('mousedown',2,{lx},{ly},0);";
                        else if (msg == Native.WM_RBUTTONUP) js = $"window.__feMouseEvent&&window.__feMouseEvent('mouseup',2,{lx},{ly},0);";
                        else if (msg == Native.WM_MBUTTONDOWN) js = $"window.__feMouseEvent&&window.__feMouseEvent('mousedown',1,{lx},{ly},0);";
                        else if (msg == Native.WM_MBUTTONUP) js = $"window.__feMouseEvent&&window.__feMouseEvent('mouseup',1,{lx},{ly},0);";
                        else if (msg == Native.WM_MOUSEWHEEL)
                        {
                            short wheelDelta = unchecked((short)((info.mouseData >> 16) & 0xFFFF));
                            int dy = wheelDelta > 0 ? -120 : 120;
                            js = $"window.__feMouseEvent&&window.__feMouseEvent('wheel',0,{lx},{ly},{dy});";
                        }
                        if (js != null)
                            Dispatcher.BeginInvoke(() => { try { _ = _web.CoreWebView2?.ExecuteScriptAsync(js); } catch { } });
                    }
                }
                catch { }
            }
        }
        return Native.CallNextHookEx(_mouseHook, nCode, wParam, lParam);
    }

    static string VirtualHostForDir(string dir)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(dir).ToLowerInvariant()));
        var hex = Convert.ToHexString(hash)[..12].ToLowerInvariant();
        return $"wp-{hex}.local";
    }

    void NavigateTarget(string target)
    {
        if (!_ready || _web.CoreWebView2 == null) return;
        _loadedTarget = target;
        ParityLog.ResetRuntimeSession(target);
        _loadedWriteUtc = File.Exists(target) ? File.GetLastWriteTimeUtc(target) : DateTime.MinValue;
        _audioSubscribedByPage = false;
        _mediaSubscribedByPage = false;
        _lastMediaTrackKey = "";
        _lastMediaThumbKey = "";
        _lastMediaState = -1;
        var core = _web.CoreWebView2;
        core.IsMuted = _muted;

        try
        {
            if (_suspended)
            {
                _web.Visibility = Visibility.Visible;
                core.Resume();
                _suspended = false;
            }

            // 1) Direkte HTTP/HTTPS-URL
            if (target.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
                target.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
            {
                core.Navigate(target);
                return;
            }

            // 2) Manifest-Datei (fancy.wallpaper.json oder .fancyweb)
            if (target.EndsWith(".json", StringComparison.OrdinalIgnoreCase) ||
                target.EndsWith(".fancyweb", StringComparison.OrdinalIgnoreCase))
            {
                var m = TryReadManifest(target);
                if (m != null)
                {
                    if (!string.IsNullOrWhiteSpace(m.Url))
                    {
                        if (Uri.TryCreate(m.Url, UriKind.Absolute, out var webUri) &&
                            (webUri.Scheme == Uri.UriSchemeHttp || webUri.Scheme == Uri.UriSchemeHttps))
                        {
                            core.Navigate(m.Url);
                        }
                        return;
                    }
                    var dir = Path.GetDirectoryName(target)!;
                    var host = VirtualHostForDir(dir);
                    var entry = string.IsNullOrWhiteSpace(m.Entry) ? "index.html" : m.Entry.Replace('\\', '/').TrimStart('/');
                    core.SetVirtualHostNameToFolderMapping(host, dir, CoreWebView2HostResourceAccessKind.Allow);
                    core.Navigate($"https://{host}/{EscapeRelativeUrlPath(entry)}");
                    if (string.Equals(m.Type, "scene", StringComparison.OrdinalIgnoreCase) &&
                        m.ConverterVersion < SceneWallpaper.CurrentConverterVersion)
                    {
                        TryUpgradeSceneInBackground(target, dir, m);
                    }
                    return;
                }
            }

            // Standbilder direkt laden, ohne den JPEG-Cache des Windows-Desktops.
            if (File.Exists(target) && WallpaperEngine.IsImage(target))
            {
                var dir = Path.GetDirectoryName(target)!;
                var host = VirtualHostForDir(dir);
                core.SetVirtualHostNameToFolderMapping(host, dir, CoreWebView2HostResourceAccessKind.DenyCors);
                var url = $"https://{host}/{Uri.EscapeDataString(Path.GetFileName(target))}?v={_loadedWriteUtc.Ticks}";
                core.NavigateToString($"<!doctype html><style>body{{margin:0;background:black}}img{{display:block;width:100vw;height:100vh;object-fit:cover}}</style><img src=\"{url}\">");
                return;
            }

            // 3) Direkte Video-/GIF-Datei (z. B. .webm, .gif oder Runtime-Fallback für HEVC/AV1/VP9-MP4)
            if (File.Exists(target) && (WallpaperEngine.IsVideo(target) || target.EndsWith(".gif", StringComparison.OrdinalIgnoreCase)))
            {
                var dir = Path.GetDirectoryName(target)!;
                var fileName = Path.GetFileName(target);
                var host = VirtualHostForDir(dir);
                core.SetVirtualHostNameToFolderMapping(host, dir, CoreWebView2HostResourceAccessKind.Allow);
                var mediaUrl = $"https://{host}/{Uri.EscapeDataString(fileName)}";
                bool isGif = fileName.EndsWith(".gif", StringComparison.OrdinalIgnoreCase);
                string muteAttr = _muted ? " muted" : "";
                string html = isGif
                    ? $"<!DOCTYPE html><html><head><style>*{{margin:0;padding:0}}html,body{{width:100%;height:100%;overflow:hidden;background:#000}}img{{position:fixed;inset:0;width:100%;height:100%;object-fit:cover}}</style></head><body><img src=\"{mediaUrl}\"/></body></html>"
                    : $"<!DOCTYPE html><html><head><style>*{{margin:0;padding:0}}html,body{{width:100%;height:100%;overflow:hidden;background:#000}}video{{position:fixed;inset:0;width:100%;height:100%;object-fit:cover}}</style></head><body><video id=\"v\" src=\"{mediaUrl}\" autoplay loop playsinline{muteAttr}></video><script>const v=document.getElementById('v');v.muted=!!window.__feMuted;v.volume=window.__feVolume??0.65;v.play().catch(()=>{{if(window.__feMuted){{v.muted=true;v.play().catch(()=>{{}});}}}});</script></body></html>";
                core.NavigateToString(html);
                return;
            }

            // 4) Lokale .html / .htm Datei
            if (File.Exists(target))
            {
                var dir = Path.GetDirectoryName(target)!;
                var fileName = Path.GetFileName(target);
                var host = VirtualHostForDir(dir);
                core.SetVirtualHostNameToFolderMapping(host, dir, CoreWebView2HostResourceAccessKind.Allow);
                core.Navigate($"https://{host}/{Uri.EscapeDataString(fileName)}");
                return;
            }

            // 5) Ordner mit index.html
            if (Directory.Exists(target))
            {
                var entry = File.Exists(Path.Combine(target, "index.html")) ? "index.html" : "index.htm";
                var host = VirtualHostForDir(target);
                core.SetVirtualHostNameToFolderMapping(host, target, CoreWebView2HostResourceAccessKind.Allow);
                core.Navigate($"https://{host}/{entry}");
            }
        }
        catch (Exception ex) { Config.Log(ex); }
    }

    static readonly HashSet<string> AutoUpgradedManifests = new(StringComparer.OrdinalIgnoreCase);

    void TryUpgradeSceneInBackground(string manifestPath, string targetDir, WebWallpaperManifest manifest)
    {
        lock (AutoUpgradedManifests)
        {
            if (!AutoUpgradedManifests.Add(manifestPath)) return;
        }
        _ = Task.Run(async () =>
        {
            string? stageDir = null;
            try
            {
                string? src = !string.IsNullOrWhiteSpace(manifest.SourceFolder) && Directory.Exists(manifest.SourceFolder)
                    ? manifest.SourceFolder
                    : null;
                IReadOnlyList<string>? libs = null;
                if (src == null && !string.IsNullOrWhiteSpace(manifest.SourceId))
                {
                    libs = WallpaperEngineImporter.DiscoverSteamLibraries();
                    foreach (var lib in libs)
                    {
                        var cand = Path.Combine(lib, "steamapps", "workshop", "content", "431960", manifest.SourceId);
                        if (Directory.Exists(cand)) { src = cand; break; }
                    }
                }
                if (src == null) return;

                var parentDir = Path.GetDirectoryName(targetDir);
                if (string.IsNullOrWhiteSpace(parentDir)) return;
                stageDir = Path.Combine(parentDir, Path.GetFileName(targetDir) + ".__upgrade");
                try { if (Directory.Exists(stageDir)) Directory.Delete(stageDir, true); } catch { }

                var stageManifestPath = await SceneWallpaper.ImportSceneAsync(
                    src,
                    string.IsNullOrWhiteSpace(manifest.Title) ? Path.GetFileName(targetDir) : manifest.Title,
                    pkgRelative: null,
                    previewFile: null,
                    System.Threading.CancellationToken.None,
                    sourceId: manifest.SourceId,
                    userPropertiesOverrideJson: manifest.UserPropertiesJson,
                    steamLibraries: libs,
                    explicitTargetDir: stageDir);

                if (string.IsNullOrWhiteSpace(stageManifestPath) ||
                    !File.Exists(Path.Combine(stageDir, "index.html")))
                    return;

                bool wasActive = false;
                await Dispatcher.InvokeAsync(() =>
                {
                    try
                    {
                        wasActive = _ready && _web.CoreWebView2 != null &&
                            string.Equals(_loadedTarget, manifestPath, StringComparison.OrdinalIgnoreCase);
                        if (wasActive) _web.CoreWebView2!.Navigate("about:blank");
                    }
                    catch { }
                });
                if (wasActive) await Task.Delay(120);

                var stageAssets = Path.Combine(stageDir, "assets");
                var targetAssets = Path.Combine(targetDir, "assets");
                try { if (Directory.Exists(targetAssets)) Directory.Delete(targetAssets, true); } catch { }
                if (Directory.Exists(stageAssets))
                {
                    if (!Directory.Exists(targetAssets))
                    {
                        Directory.Move(stageAssets, targetAssets);
                    }
                    else
                    {
                        foreach (var srcFile in Directory.EnumerateFiles(stageAssets, "*", SearchOption.AllDirectories))
                        {
                            var rel = Path.GetRelativePath(stageAssets, srcFile);
                            var dstFile = Path.Combine(targetAssets, rel);
                            Directory.CreateDirectory(Path.GetDirectoryName(dstFile)!);
                            try { File.Copy(srcFile, dstFile, true); } catch { }
                        }
                    }
                }

                File.Copy(Path.Combine(stageDir, "index.html"), Path.Combine(targetDir, "index.html"), true);

                var stagedManifest = TryReadManifest(stageManifestPath);
                if (stagedManifest != null)
                {
                    if (!string.IsNullOrWhiteSpace(manifest.Preview) &&
                        !manifest.Preview.StartsWith("assets/", StringComparison.OrdinalIgnoreCase) &&
                        File.Exists(Path.Combine(targetDir, manifest.Preview)))
                    {
                        stagedManifest.Preview = manifest.Preview;
                    }
                    File.WriteAllText(manifestPath, JsonSerializer.Serialize(stagedManifest, new JsonSerializerOptions { WriteIndented = true }));
                }

                _ = Dispatcher.BeginInvoke(() =>
                {
                    try
                    {
                        if (!_disposed && _ready && _web.CoreWebView2 != null &&
                            string.Equals(_loadedTarget, manifestPath, StringComparison.OrdinalIgnoreCase))
                        {
                            var host = VirtualHostForDir(targetDir);
                            var entryRaw = stagedManifest?.Entry ?? manifest.Entry;
                            var entry = string.IsNullOrWhiteSpace(entryRaw) ? "index.html" : entryRaw.Replace('\\', '/').TrimStart('/');
                            _web.CoreWebView2.SetVirtualHostNameToFolderMapping(host, targetDir, CoreWebView2HostResourceAccessKind.Allow);
                            _web.CoreWebView2.Navigate($"https://{host}/{EscapeRelativeUrlPath(entry)}");
                        }
                    }
                    catch { }
                });
            }
            catch (Exception ex) { Config.Log(ex); }
            finally
            {
                if (!string.IsNullOrWhiteSpace(stageDir))
                    try { if (Directory.Exists(stageDir)) Directory.Delete(stageDir, true); } catch { }
            }
        });
    }

    static string EscapeRelativeUrlPath(string rel)
    {
        string pathPart = rel;
        string suffix = "";
        int qIdx = rel.IndexOfAny(['?', '#']);
        if (qIdx >= 0)
        {
            pathPart = rel[..qIdx];
            suffix = rel[qIdx..];
        }
        return string.Join("/", pathPart.Split('/', StringSplitOptions.RemoveEmptyEntries)
            .Where(seg => seg != "." && seg != "..")
            .Select(Uri.EscapeDataString)) + suffix;
    }

    async Task PushLiveBridgeAsync()
    {
        if (_disposed || _bridgeBusy || !_ready || _suspended || _web.CoreWebView2 == null || DesktopLayer.IsBoundsCovered(_bounds)) return;
        _bridgeBusy = true;
        try
        {
            var sb = new StringBuilder();

            // 1) Mausposition nur senden, wenn sich der Zeiger wirklich bewegt hat (0 Last im Leerlauf)
            if (Native.GetCursorPos(out var pt) && (pt.x != _lastCursorX || pt.y != _lastCursorY))
            {
                _lastCursorX = pt.x;
                _lastCursorY = pt.y;
                var scr = _bounds;
                double nx = Math.Clamp((pt.x - scr.Left) / (double)Math.Max(1, scr.Width), 0, 1);
                double ny = Math.Clamp((pt.y - scr.Top) / (double)Math.Max(1, scr.Height), 0, 1);
                int lx = Math.Clamp(pt.x - scr.Left, 0, scr.Width);
                int ly = Math.Clamp(pt.y - scr.Top, 0, scr.Height);
                sb.Append(FormattableString.Invariant($"window.__feMouseMove&&window.__feMouseMove({nx:0.####},{ny:0.####},{lx},{ly});"));
            }

            // 2) Live 128-Band Audio-Spektrum nur senden, wenn das Wallpaper einen Audio-Listener registriert hat
            if (_audioSubscribedByPage && AudioMonitor.Instance.IsActive)
            {
                var spectrum = Compute128BandSpectrum();
                sb.Append("window.__fePushAudio&&window.__fePushAudio([");
                for (int i = 0; i < 128; i++)
                {
                    if (i > 0) sb.Append(',');
                    sb.Append(spectrum[i].ToString("0.###", CultureInfo.InvariantCulture));
                }
                sb.Append("]);");
            }

            if (sb.Length > 0)
                await _web.CoreWebView2.ExecuteScriptAsync(sb.ToString());

            // 3) Media-Timeline jede Sekunde aktualisieren, wenn Seite Media-Listener nutzt
            if (_mediaSubscribedByPage && _mediaSession != null && (DateTime.UtcNow - _lastTimelinePushUtc).TotalMilliseconds >= 1000)
            {
                _lastTimelinePushUtc = DateTime.UtcNow;
                await PushMediaTimelineAsync();
            }
        }
        catch { }
        finally { _bridgeBusy = false; }
    }

    // ---------- Wallpaper Engine Media Integration (Windows SMTC) ----------
    async Task EnsureMediaBridgeAsync()
    {
        try
        {
            if (_mediaMgr == null)
            {
                _mediaMgr = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
                _mediaMgr.SessionsChanged += OnMediaSessionsChanged;
                _mediaMgr.CurrentSessionChanged += OnMediaCurrentSessionChanged;
            }
            await PushMediaEventAsync("status", new { enabled = true });
            PickMediaSession();
        }
        catch
        {
            await PushMediaEventAsync("status", new { enabled = false });
        }
    }

    void OnMediaSessionsChanged(GlobalSystemMediaTransportControlsSessionManager sender, SessionsChangedEventArgs args) =>
        Dispatcher.BeginInvoke(PickMediaSession);

    void OnMediaCurrentSessionChanged(GlobalSystemMediaTransportControlsSessionManager sender, CurrentSessionChangedEventArgs args) =>
        Dispatcher.BeginInvoke(PickMediaSession);

    void PickMediaSession()
    {
        if (_mediaMgr == null || !_mediaSubscribedByPage) return;
        var pick = _mediaMgr.GetCurrentSession() ?? _mediaMgr.GetSessions().FirstOrDefault();
        if (pick?.SourceAppUserModelId != _mediaSession?.SourceAppUserModelId)
        {
            if (_mediaSession != null)
            {
                _mediaSession.MediaPropertiesChanged -= OnMediaPropsChanged;
                _mediaSession.PlaybackInfoChanged -= OnMediaPlaybackChanged;
                _mediaSession.TimelinePropertiesChanged -= OnMediaTimelineChanged;
            }
            _mediaSession = pick;
            _lastMediaTrackKey = "";
            _lastMediaState = -1;
            if (_mediaSession != null)
            {
                _mediaSession.MediaPropertiesChanged += OnMediaPropsChanged;
                _mediaSession.PlaybackInfoChanged += OnMediaPlaybackChanged;
                _mediaSession.TimelinePropertiesChanged += OnMediaTimelineChanged;
            }
        }
        _ = PushFullMediaStateAsync();
    }

    void OnMediaPropsChanged(GlobalSystemMediaTransportControlsSession s, MediaPropertiesChangedEventArgs e) =>
        Dispatcher.BeginInvoke(() => _ = PushFullMediaStateAsync());

    void OnMediaPlaybackChanged(GlobalSystemMediaTransportControlsSession s, PlaybackInfoChangedEventArgs e) =>
        Dispatcher.BeginInvoke(() => _ = PushMediaPlaybackAsync());

    void OnMediaTimelineChanged(GlobalSystemMediaTransportControlsSession s, TimelinePropertiesChangedEventArgs e) =>
        Dispatcher.BeginInvoke(() => _ = PushMediaTimelineAsync());

    async Task PushFullMediaStateAsync()
    {
        if (!_mediaSubscribedByPage || !_ready || _web.CoreWebView2 == null) return;
        var s = _mediaSession;
        if (s == null)
        {
            await PushMediaEventAsync("playback", new { state = 0 });
            return;
        }
        try
        {
            var p = await s.TryGetMediaPropertiesAsync();
            if (p != null)
            {
                string key = $"{p.Title}|{p.Artist}|{p.AlbumTitle}";
                if (key != _lastMediaTrackKey)
                {
                    _lastMediaTrackKey = key;
                    await PushMediaEventAsync("props", new
                    {
                        title = p.Title ?? "",
                        artist = p.Artist ?? "",
                        subTitle = p.Subtitle ?? "",
                        albumTitle = p.AlbumTitle ?? "",
                        albumArtist = p.AlbumArtist ?? "",
                        genres = p.Genres != null ? string.Join(", ", p.Genres) : "",
                        contentType = "music"
                    });
                }
                if (p.Thumbnail != null && key != _lastMediaThumbKey)
                {
                    _lastMediaThumbKey = key;
                    try
                    {
                        using var stream = await p.Thumbnail.OpenReadAsync();
                        using var netStream = stream.AsStreamForRead();
                        using var ms = new MemoryStream();
                        await netStream.CopyToAsync(ms);
                        var bytes = ms.ToArray();
                        var b64 = Convert.ToBase64String(bytes);
                        var mime = string.IsNullOrWhiteSpace(stream.ContentType) ? "image/png" : stream.ContentType;
                        var (cPrimary, cSecondary, cTertiary, cText, cContrast) = ExtractThumbnailColors(bytes);
                        await PushMediaEventAsync("thumb", new
                        {
                            thumbnail = $"data:{mime};base64,{b64}",
                            primaryColor = cPrimary,
                            secondaryColor = cSecondary,
                            tertiaryColor = cTertiary,
                            textColor = cText,
                            highContrastColor = cContrast
                        });
                    }
                    catch { }
                }
            }
            await PushMediaPlaybackAsync();
            await PushMediaTimelineAsync();
        }
        catch { }
    }

    async Task PushMediaPlaybackAsync()
    {
        var s = _mediaSession;
        if (s == null || !_mediaSubscribedByPage) return;
        try
        {
            var st = s.GetPlaybackInfo()?.PlaybackStatus;
            int code = st == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing ? 1
                : (st == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Paused ? 2 : 0);
            if (code != _lastMediaState)
            {
                _lastMediaState = code;
                await PushMediaEventAsync("playback", new { state = code });
            }
        }
        catch { }
    }

    async Task PushMediaTimelineAsync()
    {
        var s = _mediaSession;
        if (s == null || !_mediaSubscribedByPage) return;
        try
        {
            var tl = s.GetTimelineProperties();
            if (tl == null) return;
            double dur = Math.Max(0, (tl.EndTime - tl.StartTime).TotalSeconds);
            double pos = Math.Clamp((tl.Position - tl.StartTime).TotalSeconds, 0, Math.Max(0, dur));
            await PushMediaEventAsync("timeline", new { position = pos, duration = dur });
        }
        catch { }
    }

    async Task PushMediaEventAsync(string kind, object payload)
    {
        if (!_ready || _suspended || _web.CoreWebView2 == null) return;
        try
        {
            var json = JsonSerializer.Serialize(payload);
            await _web.CoreWebView2.ExecuteScriptAsync($"window.__fePushMedia&&window.__fePushMedia({JsonSerializer.Serialize(kind)},{json});");
        }
        catch { }
    }

    void DetachMediaBridge()
    {
        try
        {
            if (_mediaSession != null)
            {
                _mediaSession.MediaPropertiesChanged -= OnMediaPropsChanged;
                _mediaSession.PlaybackInfoChanged -= OnMediaPlaybackChanged;
                _mediaSession.TimelinePropertiesChanged -= OnMediaTimelineChanged;
                _mediaSession = null;
            }
            if (_mediaMgr != null)
            {
                _mediaMgr.SessionsChanged -= OnMediaSessionsChanged;
                _mediaMgr.CurrentSessionChanged -= OnMediaCurrentSessionChanged;
                _mediaMgr = null;
            }
        }
        catch { }
    }

    static (string Primary, string Secondary, string Tertiary, string Text, string Contrast) ExtractThumbnailColors(byte[] imageBytes)
    {
        try
        {
            using var ms = new MemoryStream(imageBytes);
            using var bmp = new System.Drawing.Bitmap(ms);
            int w = bmp.Width, h = bmp.Height;
            if (w <= 0 || h <= 0) return ("#ffffff", "#cccccc", "#888888", "#ffffff", "#ffffff");
            int stepX = Math.Max(1, w / 16), stepY = Math.Max(1, h / 16);
            long rSum = 0, gSum = 0, bSum = 0, cnt = 0;
            int bestSat = -1;
            System.Drawing.Color vibrant = System.Drawing.Color.White;
            for (int y = 0; y < h; y += stepY)
            for (int x = 0; x < w; x += stepX)
            {
                var px = bmp.GetPixel(x, y);
                rSum += px.R; gSum += px.G; bSum += px.B; cnt++;
                int max = Math.Max(px.R, Math.Max(px.G, px.B));
                int min = Math.Min(px.R, Math.Min(px.G, px.B));
                int sat = max - min;
                if (sat > bestSat && max > 40) { bestSat = sat; vibrant = px; }
            }
            if (cnt == 0) return ("#ffffff", "#cccccc", "#888888", "#ffffff", "#ffffff");
            var avg = System.Drawing.Color.FromArgb((int)(rSum / cnt), (int)(gSum / cnt), (int)(bSum / cnt));
            var pri = bestSat > 24 ? vibrant : avg;
            var sec = avg;
            var ter = System.Drawing.Color.FromArgb(Math.Clamp(avg.R / 2, 0, 255), Math.Clamp(avg.G / 2, 0, 255), Math.Clamp(avg.B / 2, 0, 255));
            double lum = (0.299 * pri.R + 0.587 * pri.G + 0.114 * pri.B) / 255.0;
            string txt = lum > 0.62 ? "#111111" : "#ffffff";
            string hi = lum > 0.62 ? "#000000" : "#ffffff";
            static string Hex(System.Drawing.Color c) => $"#{c.R:X2}{c.G:X2}{c.B:X2}";
            return (Hex(pri), Hex(sec), Hex(ter), txt, hi);
        }
        catch
        {
            return ("#ffffff", "#cccccc", "#888888", "#ffffff", "#ffffff");
        }
    }

    float[] Compute128BandSpectrum()
    {
        int n = AudioMonitor.Instance.CopyLatestStereo(_audioLeft, _audioRight);
        for (int i = 0; i < 2048; i++)
        {
            float w = HannWindow[i];
            _fftL[i].X = i < n ? _audioLeft[i] * w : 0;
            _fftL[i].Y = 0;
            _fftR[i].X = i < n ? _audioRight[i] * w : 0;
            _fftR[i].Y = 0;
        }
        NAudio.Dsp.FastFourierTransform.FFT(true, 11, _fftL);
        NAudio.Dsp.FastFourierTransform.FFT(true, 11, _fftR);

        var outArr = _spectrum128;
        double binHz = AudioMonitor.Instance.SampleRate / 2048.0;
        const double lo = 30, hi = 15000;
        for (int b = 0; b < 64; b++)
        {
            double f0 = lo * Math.Pow(hi / lo, b / 64.0);
            double f1 = lo * Math.Pow(hi / lo, (b + 1) / 64.0);
            int i0 = Math.Max(1, (int)(f0 / binHz));
            int i1 = Math.Min(1023, Math.Max(i0, (int)(f1 / binHz)));
            double peakL = 0, peakR = 0;
            for (int i = i0; i <= i1; i++)
            {
                double magL = Math.Sqrt(_fftL[i].X * _fftL[i].X + _fftL[i].Y * _fftL[i].Y);
                double magR = Math.Sqrt(_fftR[i].X * _fftR[i].X + _fftR[i].Y * _fftR[i].Y);
                if (magL > peakL) peakL = magL;
                if (magR > peakR) peakR = magR;
            }
            outArr[b] = (float)Math.Clamp(peakL * 14.0, 0, 1.5);
            outArr[64 + b] = (float)Math.Clamp(peakR * 14.0, 0, 1.5);
        }
        return outArr;
    }

    async Task ApplyAudioJsAsync()
    {
        if (!_ready || _web.CoreWebView2 == null) return;
        try
        {
            if (_browserPid != 0)
            {
                float mixerVol = _muted ? 0f : 1f;
                foreach (var pid in Native.GetProcessTreePids(_browserPid))
                    VolumeEngine.SetApp((int)pid, mixerVol);
            }
            string m = _muted ? "true" : "false";
            string v = _volume.ToString("0.###", CultureInfo.InvariantCulture);
            await _web.CoreWebView2.ExecuteScriptAsync($"window.__feApplyVolume && window.__feApplyVolume({m}, {v});");
        }
        catch { }
    }

    async Task PushProjectPropertiesAsync(string? target)
    {
        if (!_ready || _web.CoreWebView2 == null || string.IsNullOrWhiteSpace(target)) return;
        try
        {
            var lang = CultureInfo.CurrentUICulture.Name.ToLowerInvariant();
            var scr = _bounds;
            var genJson = JsonSerializer.Serialize(new
            {
                fps = 60,
                language = lang,
                audioprocessing = true,
                resolution = new { width = scr.Width, height = scr.Height }
            });

            var dir = Directory.Exists(target) ? target : Path.GetDirectoryName(target);
            if (string.IsNullOrEmpty(dir))
            {
                await _web.CoreWebView2.ExecuteScriptAsync($"window.__feDeliverProps&&window.__feDeliverProps({genJson},null);");
                return;
            }

            var parseOpts = new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };
            var merged = new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase);

            var proj = Path.Combine(dir, "project.json");
            if (File.Exists(proj))
            {
                using var doc = JsonDocument.Parse(await File.ReadAllTextAsync(proj), parseOpts);
                if (doc.RootElement.TryGetProperty("general", out var gen) &&
                    gen.TryGetProperty("properties", out var props) &&
                    props.ValueKind == JsonValueKind.Object)
                {
                    foreach (var p in props.EnumerateObject())
                        merged[p.Name] = p.Value.Clone();
                }
            }

            // Preset- / Benutzer-Überschreibungen anwenden, dabei project.json-Metadaten (type, min, max, options) erhalten
            var mf = TryReadManifest(target);
            if (!string.IsNullOrWhiteSpace(mf?.UserPropertiesJson))
            {
                using var udoc = JsonDocument.Parse(mf.UserPropertiesJson, parseOpts);
                if (udoc.RootElement.ValueKind == JsonValueKind.Object)
                {
                    foreach (var p in udoc.RootElement.EnumerateObject())
                    {
                        JsonElement valEl = p.Value.ValueKind == JsonValueKind.Object && p.Value.TryGetProperty("value", out var innerV)
                            ? innerV : p.Value;
                        if (merged.TryGetValue(p.Name, out var existingObj) && existingObj.ValueKind == JsonValueKind.Object)
                        {
                            var dict = new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase);
                            foreach (var ep in existingObj.EnumerateObject()) dict[ep.Name] = ep.Value.Clone();
                            dict["value"] = valEl.Clone();
                            using var rebuilt = JsonDocument.Parse(JsonSerializer.Serialize(dict));
                            merged[p.Name] = rebuilt.RootElement.Clone();
                        }
                        else if (p.Value.ValueKind == JsonValueKind.Object && p.Value.TryGetProperty("value", out _))
                        {
                            merged[p.Name] = p.Value.Clone();
                        }
                        else
                        {
                            using var wrapped = JsonDocument.Parse($"{{\"value\":{valEl.GetRawText()}}}");
                            merged[p.Name] = wrapped.RootElement.Clone();
                        }
                    }
                }
            }

            // Directory-Properties für wallpaperRequestRandomFileForProperty auflösen
            var dirFilesMap = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            var host = VirtualHostForDir(dir);
            var dirBase = Path.GetFullPath(dir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
            foreach (var (propName, propEl) in merged)
            {
                if (propEl.ValueKind != JsonValueKind.Object) continue;
                var pType = propEl.TryGetProperty("type", out var tEl) && tEl.ValueKind == JsonValueKind.String ? tEl.GetString() : null;
                if (!string.Equals(pType, "directory", StringComparison.OrdinalIgnoreCase)) continue;
                var pVal = propEl.TryGetProperty("value", out var vEl) && vEl.ValueKind == JsonValueKind.String ? vEl.GetString() : null;
                string searchDir = dir;
                if (!string.IsNullOrWhiteSpace(pVal) && !Path.IsPathRooted(pVal))
                {
                    var cand = Path.GetFullPath(Path.Combine(dir, pVal.Replace('/', '\\').TrimStart('\\')));
                    if ((cand.StartsWith(dirBase, StringComparison.OrdinalIgnoreCase) || string.Equals(cand, Path.GetFullPath(dir), StringComparison.OrdinalIgnoreCase)) && Directory.Exists(cand))
                        searchDir = cand;
                }
                try
                {
                    var files = Directory.EnumerateFiles(searchDir)
                        .Where(f => WallpaperEngine.IsImage(f) || WallpaperEngine.IsVideo(f) || f.EndsWith(".gif", StringComparison.OrdinalIgnoreCase))
                        .Take(256)
                        .Select(f => $"https://{host}/{EscapeRelativeUrlPath(Path.GetRelativePath(dir, f).Replace('\\', '/'))}")
                        .ToList();
                    if (files.Count > 0) dirFilesMap[propName] = files;
                }
                catch { }
            }
            if (dirFilesMap.Count > 0)
                await _web.CoreWebView2.ExecuteScriptAsync($"window.__feDirFiles={JsonSerializer.Serialize(dirFilesMap)};");

            var propsJson = merged.Count > 0 ? JsonSerializer.Serialize(merged) : "null";
            await _web.CoreWebView2.ExecuteScriptAsync($"window.__feDeliverProps&&window.__feDeliverProps({genJson},{propsJson});");
        }
        catch { }
    }

    bool ShouldPause()
    {
        var s = Config.Current;
        return PerformanceManager.PauseWallpaper || (DesktopLayer.IsBoundsCovered(_bounds) && s.WallpaperPauseWhenCovered) ||
               (s.WallpaperPauseOnBatterySaver && Native.BatterySaverOn());
    }

    void OnCovered(bool covered)
    {
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(() => _ = UpdatePauseAsync()); return; }
        _ = UpdatePauseAsync();
    }

    void OnPower(object? sender, Microsoft.Win32.PowerModeChangedEventArgs e)
    {
        if (e.Mode == Microsoft.Win32.PowerModes.StatusChange)
            Dispatcher.BeginInvoke(() => _ = UpdatePauseAsync());
    }

    async Task UpdatePauseAsync()
    {
        if (_disposed || !_ready || _web.CoreWebView2 == null) return;
        if (_pauseSyncing) { _pausePending = true; return; }
        _pauseSyncing = true;
        try
        {
            do
            {
                _pausePending = false;
                if (_disposed || !_ready || _web.CoreWebView2 == null) break;
                bool pause = ShouldPause();
                if (pause && !_suspended)
                {
                    _bridgeTimer.Stop();
                    if (_audioStartedByMe)
                    {
                        _audioStartedByMe = false;
                        if (ProfileManager.Current.PauseWidgets || !Config.Current.Widget("visualizer").Enabled) AudioMonitor.Instance.Stop();
                    }
                    try
                    {
                        await _web.CoreWebView2.ExecuteScriptAsync(
                            "try { if (window.wallpaperPropertyListener && window.wallpaperPropertyListener.setPaused) window.wallpaperPropertyListener.setPaused(true); } catch(e) {}");
                    }
                    catch { }
                    if (_disposed) break;
                    _web.CoreWebView2.MemoryUsageTargetLevel = CoreWebView2MemoryUsageTargetLevel.Low;
                    _web.CoreWebView2.IsMuted = true;
                    _web.Visibility = Visibility.Hidden;
                    _suspended = true;
                    try { await _web.CoreWebView2.TrySuspendAsync(); } catch { }
                }
                else if (!pause && _suspended)
                {
                    _web.Visibility = Visibility.Visible;
                    _web.CoreWebView2.Resume();
                    _web.CoreWebView2.MemoryUsageTargetLevel = CoreWebView2MemoryUsageTargetLevel.Normal;
                    _suspended = false;
                    _web.CoreWebView2.IsMuted = _muted;
                    if (_audioSubscribedByPage && !AudioMonitor.Instance.IsActive)
                    {
                        AudioMonitor.Instance.Start();
                        _audioStartedByMe = true;
                    }
                    await ApplyAudioJsAsync();
                    if (_disposed) break;
                    try
                    {
                        await _web.CoreWebView2.ExecuteScriptAsync(
                            "try { window.__feResumeMedia && window.__feResumeMedia(); if (window.wallpaperPropertyListener && window.wallpaperPropertyListener.setPaused) window.wallpaperPropertyListener.setPaused(false); } catch(e) {}");
                    }
                    catch { }
                    if (!_disposed && !_suspended) _bridgeTimer.Start();
                }
                if (!pause && !_disposed)
                {
                    bool economy = PerformanceManager.ReduceScenes;
                    _bridgeTimer.Interval = TimeSpan.FromMilliseconds(economy ? 66 : 33);
                    await _web.CoreWebView2.ExecuteScriptAsync("window.__feSceneEconomy?.(" + (economy ? "true" : "false") + ")");
                }
            } while (_pausePending && !_disposed);
        }
        catch { }
        finally { _pauseSyncing = false; }
    }

    public static WebWallpaperManifest? TryReadManifest(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            return JsonSerializer.Deserialize<WebWallpaperManifest>(File.ReadAllText(path),
                new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
        }
        catch { return null; }
    }
}
