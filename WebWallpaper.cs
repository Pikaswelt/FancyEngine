using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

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
    public string? UserPropertiesJson { get; set; } // Preset-/User-Property-Overrides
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
    readonly float[] _audioSamples = new float[2048];
    readonly NAudio.Dsp.Complex[] _fft = new NAudio.Dsp.Complex[2048];
    static readonly float[] HannWindow = BuildHann(2048);

    bool _ready;
    bool _initializing;
    bool _suspended;
    bool _audioSubscribedByPage;
    bool _audioStartedByMe;
    bool _bridgeBusy;
    int _lastCursorX = int.MinValue, _lastCursorY = int.MinValue;
    string? _pendingTarget;
    bool _muted = true;
    double _volume = 0.65;
    string? _loadedTarget;
    DateTime _loadedWriteUtc;

    static float[] BuildHann(int n)
    {
        var w = new float[n];
        for (int i = 0; i < n; i++) w[i] = (float)(0.5 - 0.5 * Math.Cos(2 * Math.PI * i / (n - 1)));
        return w;
    }

    public WebWallpaperWindow()
    {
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
            Native.PlaceOn(this, Native.PrimaryScreenBounds(), topmost: false);
            DesktopLayer.LockZOrder(this, noActivate: true);
            DesktopLayer.Attach(this, bottom: true, embed: DesktopLayer.CanEmbed);
        };
        Loaded += (_, _) =>
        {
            if (!DesktopLayer.IsEmbedded)
                Native.PlaceOn(this, Native.PrimaryScreenBounds(), topmost: false);
            DesktopLayer.Restack();
            _ = EnsureInitAsync();
        };
        DesktopLayer.CoveredChanged += OnCovered;
        Microsoft.Win32.SystemEvents.PowerModeChanged += OnPower;
        Closed += (_, _) =>
        {
            _bridgeTimer.Stop();
            if (_audioStartedByMe)
            {
                _audioStartedByMe = false;
                if (!Config.Current.Widget("visualizer").Enabled) AudioMonitor.Instance.Stop();
            }
            DesktopLayer.CoveredChanged -= OnCovered;
            Microsoft.Win32.SystemEvents.PowerModeChanged -= OnPower;
            DesktopLayer.Detach(this);
            try { _web.Dispose(); } catch { }
        };
    }

    async Task EnsureInitAsync()
    {
        if (_ready || _initializing) return;
        _initializing = true;
        try
        {
            Directory.CreateDirectory(UserDataDir);
            var opts = new CoreWebView2EnvironmentOptions(
                "--autoplay-policy=no-user-gesture-required --disable-background-timer-throttling --disable-backgrounding-occluded-windows --disable-renderer-backgrounding --disable-features=CalculateNativeWinOcclusion --enable-gpu-rasterization --ignore-gpu-blocklist");
            var env = await CoreWebView2Environment.CreateAsync(null, UserDataDir, opts);
            await _web.EnsureCoreWebView2Async(env);

            var core = _web.CoreWebView2;
            core.Settings.AreDefaultContextMenusEnabled = false;
            core.Settings.AreDevToolsEnabled = false;
            core.Settings.IsStatusBarEnabled = false;
            core.Settings.IsZoomControlEnabled = false;
            core.Settings.IsBuiltInErrorPageEnabled = false;
            core.NewWindowRequested += (_, e) => e.Handled = true;
            core.ProcessFailed += (_, _) =>
            {
                if (!App.Exiting && !string.IsNullOrEmpty(_loadedTarget))
                    Dispatcher.BeginInvoke(() => NavigateTarget(_loadedTarget));
            };
            core.WebMessageReceived += (_, e) =>
            {
                try
                {
                    if (e.TryGetWebMessageAsString() == "fe:audio-register")
                    {
                        _audioSubscribedByPage = true;
                        if (!DesktopLayer.Covered)
                        {
                            AudioMonitor.Instance.Start();
                            _audioStartedByMe = true;
                        }
                    }
                }
                catch { }
            };

            // Vollständige Wallpaper-Engine-Kompatibilitäts-Bridge (Audio-Spektrum, Maus-Parallax, Properties, Volume, Pause)
            string initMuted = _muted ? "true" : "false";
            string initVol = _volume.ToString("0.###", CultureInfo.InvariantCulture);
            await core.AddScriptToExecuteOnDocumentCreatedAsync($$"""
                window.__feVolume = {{initVol}};
                window.__feMuted = {{initMuted}};
                window.__feCursor = { nx: 0.5, ny: 0.5, x: 960, y: 540 };
                window.__feAudioCbs = [];
                window.__feApplyVolume = function(muted, vol) {
                  window.__feMuted = !!muted;
                  window.__feVolume = Math.max(0, Math.min(1, Number(vol) || 0));
                  try {
                    document.querySelectorAll('audio, video').forEach(el => {
                      const base = Number(el.dataset.baseVolume ?? 1);
                      el.muted = window.__feMuted;
                      el.volume = Math.max(0, Math.min(1, window.__feVolume * (isFinite(base) ? base : 1)));
                      if (!window.__feMuted && el.paused && !el.ended && el.dataset.feManual !== '1') {
                        el.play().catch(() => {});
                      }
                    });
                  } catch (e) {}
                  try {
                    if (typeof window.__feOnVolumeChange === 'function')
                      window.__feOnVolumeChange(window.__feMuted, window.__feVolume);
                  } catch (e) {}
                };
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
                    window.dispatchEvent(ev);
                    document.dispatchEvent(ev);
                  } catch (e) {}
                };
                window.__fePushAudio = function(arr) {
                  for (const cb of window.__feAudioCbs) {
                    try { cb(arr); } catch (e) {}
                  }
                };
                window.wallpaperRegisterAudioListener = function(cb) {
                  if (typeof cb === 'function') {
                    window.__feAudioCbs.push(cb);
                    try { window.chrome && window.chrome.webview && window.chrome.webview.postMessage('fe:audio-register'); } catch (e) {}
                  }
                };
                """);

            core.NavigationCompleted += async (_, _) =>
            {
                core.IsMuted = _muted;
                await ApplyAudioJsAsync();
                await PushProjectPropertiesAsync(_loadedTarget);
                await UpdatePauseAsync();
                if (!_suspended && !_bridgeTimer.IsEnabled) _bridgeTimer.Start();
            };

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
        if (_ready && _web.CoreWebView2 != null)
        {
            _web.CoreWebView2.IsMuted = _muted;
            _ = ApplyAudioJsAsync();
        }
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
        _loadedWriteUtc = File.Exists(target) ? File.GetLastWriteTimeUtc(target) : DateTime.MinValue;
        _audioSubscribedByPage = false;
        var core = _web.CoreWebView2;
        core.IsMuted = _muted;

        try
        {
            if (_suspended)
            {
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
                        core.Navigate(m.Url);
                        return;
                    }
                    var dir = Path.GetDirectoryName(target)!;
                    var host = VirtualHostForDir(dir);
                    var entry = string.IsNullOrWhiteSpace(m.Entry) ? "index.html" : m.Entry.Replace('\\', '/').TrimStart('/');
                    core.SetVirtualHostNameToFolderMapping(host, dir, CoreWebView2HostResourceAccessKind.Allow);
                    core.Navigate($"https://{host}/{EscapeRelativeUrlPath(entry)}");
                    return;
                }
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
                string html = isGif
                    ? $"<!DOCTYPE html><html><head><style>*{{margin:0;padding:0}}html,body{{width:100%;height:100%;overflow:hidden;background:#000}}img{{position:fixed;inset:0;width:100%;height:100%;object-fit:cover}}</style></head><body><img src=\"{mediaUrl}\"/></body></html>"
                    : $"<!DOCTYPE html><html><head><style>*{{margin:0;padding:0}}html,body{{width:100%;height:100%;overflow:hidden;background:#000}}video{{position:fixed;inset:0;width:100%;height:100%;object-fit:cover}}</style></head><body><video id=\"v\" src=\"{mediaUrl}\" autoplay loop playsinline muted></video><script>const v=document.getElementById('v');v.muted=window.__feMuted??true;v.volume=window.__feVolume??0.65;v.play().catch(()=>{{v.muted=true;v.play().catch(()=>{{}});}});</script></body></html>";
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

    static string EscapeRelativeUrlPath(string rel) =>
        string.Join("/", rel.Split('/', StringSplitOptions.RemoveEmptyEntries).Select(Uri.EscapeDataString));

    async Task PushLiveBridgeAsync()
    {
        if (_bridgeBusy || !_ready || _suspended || _web.CoreWebView2 == null || DesktopLayer.Covered) return;
        _bridgeBusy = true;
        try
        {
            var sb = new StringBuilder();

            // 1) Mausposition nur senden, wenn sich der Zeiger wirklich bewegt hat (0 Last im Leerlauf)
            if (Native.GetCursorPos(out var pt) && (pt.x != _lastCursorX || pt.y != _lastCursorY))
            {
                _lastCursorX = pt.x;
                _lastCursorY = pt.y;
                var scr = Native.PrimaryScreenBounds();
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
        }
        catch { }
        finally { _bridgeBusy = false; }
    }

    float[] Compute128BandSpectrum()
    {
        int n = AudioMonitor.Instance.CopyLatest(_audioSamples);
        for (int i = 0; i < 2048; i++)
        {
            _fft[i].X = i < n ? _audioSamples[i] * HannWindow[i] : 0;
            _fft[i].Y = 0;
        }
        NAudio.Dsp.FastFourierTransform.FFT(true, 11, _fft);

        var outArr = new float[128];
        double binHz = AudioMonitor.Instance.SampleRate / 2048.0;
        const double lo = 30, hi = 15000;
        for (int b = 0; b < 64; b++)
        {
            double f0 = lo * Math.Pow(hi / lo, b / 64.0);
            double f1 = lo * Math.Pow(hi / lo, (b + 1) / 64.0);
            int i0 = Math.Max(1, (int)(f0 / binHz));
            int i1 = Math.Min(1023, Math.Max(i0, (int)(f1 / binHz)));
            double peak = 0;
            for (int i = i0; i <= i1; i++)
            {
                double mag = Math.Sqrt(_fft[i].X * _fft[i].X + _fft[i].Y * _fft[i].Y);
                if (mag > peak) peak = mag;
            }
            float val = (float)Math.Clamp(peak * 14.0, 0, 1.5);
            outArr[b] = val;
            outArr[64 + b] = val;
        }
        return outArr;
    }

    async Task ApplyAudioJsAsync()
    {
        if (!_ready || _web.CoreWebView2 == null) return;
        try
        {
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
            await _web.CoreWebView2.ExecuteScriptAsync(
                "try { if (window.wallpaperPropertyListener && window.wallpaperPropertyListener.applyGeneralProperties) window.wallpaperPropertyListener.applyGeneralProperties({ fps: 60 }); } catch(e) {}");

            var dir = Directory.Exists(target) ? target : Path.GetDirectoryName(target);
            if (string.IsNullOrEmpty(dir)) return;

            var merged = new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase);

            var proj = Path.Combine(dir, "project.json");
            if (File.Exists(proj))
            {
                using var doc = JsonDocument.Parse(await File.ReadAllTextAsync(proj));
                if (doc.RootElement.TryGetProperty("general", out var gen) &&
                    gen.TryGetProperty("properties", out var props) &&
                    props.ValueKind == JsonValueKind.Object)
                {
                    foreach (var p in props.EnumerateObject())
                        merged[p.Name] = p.Value.Clone();
                }
            }

            // Preset- / Benutzer-Überschreibungen aus fancy.wallpaper.json anwenden
            var mf = TryReadManifest(target);
            if (!string.IsNullOrWhiteSpace(mf?.UserPropertiesJson))
            {
                using var udoc = JsonDocument.Parse(mf.UserPropertiesJson);
                if (udoc.RootElement.ValueKind == JsonValueKind.Object)
                {
                    foreach (var p in udoc.RootElement.EnumerateObject())
                        merged[p.Name] = p.Value.Clone();
                }
            }

            if (merged.Count > 0)
            {
                var propsJson = JsonSerializer.Serialize(merged);
                await _web.CoreWebView2.ExecuteScriptAsync(
                    $"try {{ if (window.wallpaperPropertyListener && window.wallpaperPropertyListener.applyUserProperties) window.wallpaperPropertyListener.applyUserProperties({propsJson}); }} catch(e) {{}}");
            }
        }
        catch { }
    }

    static bool ShouldPause()
    {
        var s = Config.Current;
        return (DesktopLayer.Covered && s.WallpaperPauseWhenCovered) ||
               (s.WallpaperPauseOnBatterySaver && Native.BatterySaverOn());
    }

    void OnCovered(bool covered) { _ = UpdatePauseAsync(); }

    void OnPower(object? sender, Microsoft.Win32.PowerModeChangedEventArgs e)
    {
        if (e.Mode == Microsoft.Win32.PowerModes.StatusChange)
            Dispatcher.BeginInvoke(() => _ = UpdatePauseAsync());
    }

    async Task UpdatePauseAsync()
    {
        if (!_ready || _web.CoreWebView2 == null) return;
        bool pause = ShouldPause();
        try
        {
            if (pause && !_suspended)
            {
                _bridgeTimer.Stop();
                try
                {
                    await _web.CoreWebView2.ExecuteScriptAsync(
                        "try { if (window.wallpaperPropertyListener && window.wallpaperPropertyListener.setPaused) window.wallpaperPropertyListener.setPaused(true); } catch(e) {}");
                }
                catch { }
                _web.CoreWebView2.MemoryUsageTargetLevel = CoreWebView2MemoryUsageTargetLevel.Low;
                await _web.CoreWebView2.TrySuspendAsync();
                _suspended = true;
            }
            else if (!pause && _suspended)
            {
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
                try
                {
                    await _web.CoreWebView2.ExecuteScriptAsync(
                        "try { window.__feResumeMedia && window.__feResumeMedia(); if (window.wallpaperPropertyListener && window.wallpaperPropertyListener.setPaused) window.wallpaperPropertyListener.setPaused(false); } catch(e) {}");
                }
                catch { }
                _bridgeTimer.Start();
            }
        }
        catch { }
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
