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
    bool _mediaSubscribedByPage;
    bool _bridgeBusy;
    int _lastCursorX = int.MinValue, _lastCursorY = int.MinValue;
    string? _pendingTarget;
    bool _muted = true;
    double _volume = 0.65;
    string? _loadedTarget;
    DateTime _loadedWriteUtc;
    GlobalSystemMediaTransportControlsSessionManager? _mediaMgr;
    GlobalSystemMediaTransportControlsSession? _mediaSession;
    string _lastMediaTrackKey = "";
    int _lastMediaState = -1;
    DateTime _lastTimelinePushUtc = DateTime.MinValue;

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
            DetachMediaBridge();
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
                    var msg = e.TryGetWebMessageAsString();
                    if (msg == "fe:audio-register")
                    {
                        _audioSubscribedByPage = true;
                        if (!DesktopLayer.Covered)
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
                window.__fePropsDelivered = false;
                window.PLAYBACK_STOPPED = 0;
                window.PLAYBACK_PLAYING = 1;
                window.PLAYBACK_PAUSED = 2;
                window.__feDeliverProps = function(gen, user) {
                  if (gen) window.__fePendingGeneralProps = gen;
                  if (user) window.__fePendingUserProps = user;
                  const l = window.wallpaperPropertyListener;
                  if (!l) return false;
                  try { if (window.__fePendingGeneralProps && l.applyGeneralProperties) l.applyGeneralProperties(window.__fePendingGeneralProps); } catch (e) {}
                  try { if (window.__fePendingUserProps && l.applyUserProperties) l.applyUserProperties(window.__fePendingUserProps); } catch (e) {}
                  window.__fePropsDelivered = true;
                  return true;
                };
                (function watchPropListener() {
                  let tries = 0;
                  const iv = setInterval(() => {
                    tries++;
                    if (window.wallpaperPropertyListener && !window.__fePropsDelivered && (window.__fePendingGeneralProps || window.__fePendingUserProps)) {
                      window.__feDeliverProps();
                    }
                    if (window.__fePropsDelivered || tries > 40) clearInterval(iv);
                  }, 150);
                })();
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
                  if (typeof cb === 'function') try { cb(prop, ''); } catch (e) {}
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
        _mediaSubscribedByPage = false;
        _lastMediaTrackKey = "";
        _lastMediaState = -1;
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
        return string.Join("/", pathPart.Split('/', StringSplitOptions.RemoveEmptyEntries).Select(Uri.EscapeDataString)) + suffix;
    }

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
                    if (p.Thumbnail != null)
                    {
                        try
                        {
                            using var stream = await p.Thumbnail.OpenReadAsync();
                            using var netStream = stream.AsStreamForRead();
                            using var ms = new MemoryStream();
                            await netStream.CopyToAsync(ms);
                            var b64 = Convert.ToBase64String(ms.ToArray());
                            var mime = string.IsNullOrWhiteSpace(stream.ContentType) ? "image/png" : stream.ContentType;
                            await PushMediaEventAsync("thumb", new
                            {
                                thumbnail = $"data:{mime};base64,{b64}",
                                primaryColor = "#ffffff",
                                secondaryColor = "#cccccc",
                                tertiaryColor = "#888888",
                                textColor = "#ffffff",
                                highContrastColor = "#ffffff"
                            });
                        }
                        catch { }
                    }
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
            var lang = CultureInfo.CurrentUICulture.Name.ToLowerInvariant();
            var genJson = JsonSerializer.Serialize(new { fps = 60, language = lang });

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

            // Preset- / Benutzer-Überschreibungen aus fancy.wallpaper.json anwenden (immer im { value: ... } WE-Format)
            var mf = TryReadManifest(target);
            if (!string.IsNullOrWhiteSpace(mf?.UserPropertiesJson))
            {
                using var udoc = JsonDocument.Parse(mf.UserPropertiesJson, parseOpts);
                if (udoc.RootElement.ValueKind == JsonValueKind.Object)
                {
                    foreach (var p in udoc.RootElement.EnumerateObject())
                    {
                        if (p.Value.ValueKind == JsonValueKind.Object && p.Value.TryGetProperty("value", out _))
                        {
                            merged[p.Name] = p.Value.Clone();
                        }
                        else
                        {
                            using var wrapped = JsonDocument.Parse($"{{\"value\":{p.Value.GetRawText()}}}");
                            merged[p.Name] = wrapped.RootElement.Clone();
                        }
                    }
                }
            }

            var propsJson = merged.Count > 0 ? JsonSerializer.Serialize(merged) : "null";
            await _web.CoreWebView2.ExecuteScriptAsync($"window.__feDeliverProps&&window.__feDeliverProps({genJson},{propsJson});");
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
