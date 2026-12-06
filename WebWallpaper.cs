using System;
using System.IO;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using WF = System.Windows.Forms;

namespace FancyEngine;

public sealed class WebWallpaperManifest
{
    public string Type { get; set; } = "web"; // "web" oder "scene"
    public string Title { get; set; } = "";
    public string? Entry { get; set; }        // z. B. "index.html"
    public string? Url { get; set; }          // für Online-Web-Wallpaper (https://...)
    public string? Preview { get; set; }      // z. B. "preview.jpg"
}

/// <summary>
/// GPU-beschleunigtes WebView2-Hintergrundfenster für Web- &amp; Szenen-Wallpaper (HTML5, WebGL, Canvas, CSS, Audio).
/// Liegt in derselben Desktop-Ebene wie VideoWallpaperWindow und pausiert (Suspend) automatisch bei Spielen/Vollbild.
/// </summary>
public sealed class WebWallpaperWindow : Window, IVideoSurface
{
    const string VirtualHost = "wallpaper.local";
    static readonly string UserDataDir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "FancyEngine", "WebView2");

    readonly WebView2 _web = new() { DefaultBackgroundColor = System.Drawing.Color.Black };
    bool _ready;
    bool _initializing;
    bool _suspended;
    string? _pendingTarget;
    bool _muted = true;
    double _volume = 0.65;
    string? _loadedTarget;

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

        SourceInitialized += (_, _) =>
        {
            Native.AddExStyle(this, Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE);
            Native.ClearOwner(this);
            Native.PlaceOn(this, WF.Screen.PrimaryScreen!.Bounds, topmost: false);
            DesktopLayer.LockZOrder(this, noActivate: true);
            DesktopLayer.Attach(this, bottom: true, embed: false);
        };
        Loaded += (_, _) =>
        {
            Native.PlaceOn(this, WF.Screen.PrimaryScreen!.Bounds, topmost: false);
            DesktopLayer.Restack();
            _ = EnsureInitAsync();
        };
        DesktopLayer.CoveredChanged += OnCovered;
        Microsoft.Win32.SystemEvents.PowerModeChanged += OnPower;
        Closed += (_, _) =>
        {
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
            var opts = new CoreWebView2EnvironmentOptions("--autoplay-policy=no-user-gesture-required --disable-background-timer-throttling");
            var env = await CoreWebView2Environment.CreateAsync(null, UserDataDir, opts);
            await _web.EnsureCoreWebView2Async(env);

            var core = _web.CoreWebView2;
            core.Settings.AreDefaultContextMenusEnabled = false;
            core.Settings.AreDevToolsEnabled = false;
            core.Settings.IsStatusBarEnabled = false;
            core.Settings.IsZoomControlEnabled = false;
            core.Settings.IsBuiltInErrorPageEnabled = false;
            core.NewWindowRequested += (_, e) => e.Handled = true;

            // Wallpaper-Engine-Kompatibilitäts-Bridge (Properties + Volume + Audio-Listener-Stub)
            await core.AddScriptToExecuteOnDocumentCreatedAsync("""
                window.__feVolume = 0.65;
                window.__feMuted = true;
                window.__feApplyVolume = function(muted, vol) {
                  window.__feMuted = !!muted;
                  window.__feVolume = Math.max(0, Math.min(1, Number(vol) || 0));
                  try {
                    document.querySelectorAll('audio, video').forEach(el => {
                      el.muted = window.__feMuted;
                      el.volume = window.__feVolume;
                    });
                  } catch (e) {}
                };
                if (!window.wallpaperRegisterAudioListener) {
                  window.wallpaperRegisterAudioListener = function(cb) { window.__feAudioCb = cb; };
                }
                """);

            core.NavigationCompleted += async (_, _) =>
            {
                await ApplyAudioJsAsync();
                await PushProjectPropertiesAsync(_loadedTarget);
                await UpdatePauseAsync();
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

        if (!string.Equals(_loadedTarget, file, StringComparison.OrdinalIgnoreCase))
            NavigateTarget(file);
        else
            SetAudio(muted, volume);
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

    void NavigateTarget(string target)
    {
        if (!_ready || _web.CoreWebView2 == null) return;
        _loadedTarget = target;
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
                    var entry = string.IsNullOrWhiteSpace(m.Entry) ? "index.html" : m.Entry.Replace('\\', '/').TrimStart('/');
                    core.SetVirtualHostNameToFolderMapping(VirtualHost, dir, CoreWebView2HostResourceAccessKind.Allow);
                    core.Navigate($"https://{VirtualHost}/{entry}");
                    return;
                }
            }

            // 3) Lokale .html / .htm Datei
            if (File.Exists(target))
            {
                var dir = Path.GetDirectoryName(target)!;
                var fileName = Path.GetFileName(target);
                core.SetVirtualHostNameToFolderMapping(VirtualHost, dir, CoreWebView2HostResourceAccessKind.Allow);
                core.Navigate($"https://{VirtualHost}/{Uri.EscapeDataString(fileName)}");
                return;
            }

            // 4) Ordner mit index.html
            if (Directory.Exists(target))
            {
                var entry = File.Exists(Path.Combine(target, "index.html")) ? "index.html" : "index.htm";
                core.SetVirtualHostNameToFolderMapping(VirtualHost, target, CoreWebView2HostResourceAccessKind.Allow);
                core.Navigate($"https://{VirtualHost}/{entry}");
            }
        }
        catch (Exception ex) { Config.Log(ex); }
    }

    async Task ApplyAudioJsAsync()
    {
        if (!_ready || _web.CoreWebView2 == null) return;
        try
        {
            string m = _muted ? "true" : "false";
            string v = _volume.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);
            await _web.CoreWebView2.ExecuteScriptAsync($"window.__feApplyVolume && window.__feApplyVolume({m}, {v});");
        }
        catch { }
    }

    async Task PushProjectPropertiesAsync(string? target)
    {
        if (!_ready || _web.CoreWebView2 == null || string.IsNullOrWhiteSpace(target)) return;
        try
        {
            var dir = Directory.Exists(target) ? target : Path.GetDirectoryName(target);
            if (string.IsNullOrEmpty(dir)) return;
            var proj = Path.Combine(dir, "project.json");
            if (!File.Exists(proj)) return;

            using var doc = JsonDocument.Parse(await File.ReadAllTextAsync(proj));
            if (doc.RootElement.TryGetProperty("general", out var gen) &&
                gen.TryGetProperty("properties", out var props) &&
                props.ValueKind == JsonValueKind.Object)
            {
                var propsJson = props.GetRawText();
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
                _web.CoreWebView2.MemoryUsageTargetLevel = CoreWebView2MemoryUsageTargetLevel.Low;
                await _web.CoreWebView2.TrySuspendAsync();
                _suspended = true;
            }
            else if (!pause && _suspended)
            {
                _web.CoreWebView2.Resume();
                _web.CoreWebView2.MemoryUsageTargetLevel = CoreWebView2MemoryUsageTargetLevel.Normal;
                _suspended = false;
                await ApplyAudioJsAsync();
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
