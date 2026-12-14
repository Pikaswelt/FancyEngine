using System;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace FancyEngine;

/// <summary>
/// Gemeinsame WebView2-Umgebung für Wallpaper, Sperrbildschirm und Startmenü,
/// damit nur ein einziger Chromium-Prozess läuft (minimaler RAM-Verbrauch, keine Profil-Konflikte).
/// </summary>
internal static class WebViewShared
{
    public static readonly string UserDataDir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "FancyEngine", "WebView2", "Wallpaper");

    public const string BrowserArgs =
        "--autoplay-policy=no-user-gesture-required --disable-background-timer-throttling --disable-backgrounding-occluded-windows --disable-renderer-backgrounding --disable-features=CalculateNativeWinOcclusion --enable-gpu-rasterization --ignore-gpu-blocklist";

    static readonly object EnvLock = new();
    static Task<CoreWebView2Environment>? _envTask;

    public static Task<CoreWebView2Environment> GetEnvironmentAsync()
    {
        lock (EnvLock)
        {
            if (_envTask != null && !_envTask.IsFaulted && !_envTask.IsCanceled)
                return _envTask;
            Directory.CreateDirectory(UserDataDir);
            var opts = new CoreWebView2EnvironmentOptions(BrowserArgs);
            _envTask = CoreWebView2Environment.CreateAsync(null, UserDataDir, opts);
            return _envTask;
        }
    }

    public static string VirtualHostForDir(string dir)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(dir).ToLowerInvariant()));
        var hex = Convert.ToHexString(hash)[..12].ToLowerInvariant();
        return $"wp-{hex}.local";
    }
}

/// <summary>
/// GPU-beschleunigtes, klickdurchlässiges WebView2-Videofenster direkt HINTER einem transparenten WPF-Fenster
/// (Sperrbildschirm oder Custom-Startmenü). Löst sowohl WPF-MediaElement-Codec-Grenzen (4K60, HEVC, AV1, VP9, WebM)
/// als auch das WPF-Airspace-Problem sauber ohne Flackern – bei 0 % Idle-CPU im pausierten Zustand.
/// </summary>
internal sealed class WebVideoBackdropWindow : Window
{
    [DllImport("user32.dll", SetLastError = true)]
    static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);
    [DllImport("gdi32.dll")]
    static extern IntPtr CreateRoundRectRgn(int x1, int y1, int x2, int y2, int cx, int cy);
    [DllImport("user32.dll")]
    static extern int SetWindowRgn(IntPtr hWnd, IntPtr hRgn, bool bRedraw);

    const uint SWP_NOACTIVATE = 0x0010;
    const uint SWP_SHOWWINDOW = 0x0040;
    const uint SWP_HIDEWINDOW = 0x0080;
    const uint SWP_NOSENDCHANGING = 0x0400;
    const int DWMWA_CLOAK = 13;

    readonly WebView2 _web = new() { DefaultBackgroundColor = System.Drawing.Color.Black };
    bool _ready;
    bool _initializing;
    bool _closed;
    string? _pendingFile;
    string? _loadedFile;
    bool _muted = true;
    bool _wantPlaying = true;
    double _scale = 1.0, _shiftX, _shiftY, _blurPx;
    int _rgnW = -1, _rgnH = -1, _rgnR = -1;

    public event Action? FirstFrameReady;
    public bool IsVideoReady { get; private set; }

    public WebVideoBackdropWindow()
    {
        Title = "FancyEngine Video Backdrop";
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        Background = Brushes.Black;
        Content = _web;
        Left = -32000;
        Top = -32000;
        Width = 10;
        Height = 10;

        SourceInitialized += (_, _) =>
        {
            Native.AddExStyle(this, Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE | Native.WS_EX_TRANSPARENT);
            Native.SetDwmAttributeInt(Native.Handle(this), DWMWA_CLOAK, 1);
            Native.ClearOwner(this);
        };
        Closed += (_, _) =>
        {
            _closed = true;
            try { _web.Dispose(); } catch { }
        };
    }

    public void EnsureHandleAndInit()
    {
        if (_closed) return;
        if (new WindowInteropHelper(this).Handle == IntPtr.Zero)
        {
            Show();
            Hide();
        }
        _ = EnsureInitAsync();
    }

    async Task EnsureInitAsync()
    {
        if (_ready || _initializing || _closed) return;
        _initializing = true;
        try
        {
            var env = await WebViewShared.GetEnvironmentAsync();
            if (_closed) return;
            await _web.EnsureCoreWebView2Async(env);
            if (_closed || _web.CoreWebView2 == null) return;

            var core = _web.CoreWebView2;
            core.Settings.AreDefaultContextMenusEnabled = false;
            core.Settings.AreDevToolsEnabled = false;
            core.Settings.IsStatusBarEnabled = false;
            core.Settings.IsZoomControlEnabled = false;
            core.Settings.IsBuiltInErrorPageEnabled = false;
            core.NewWindowRequested += (_, e) => e.Handled = true;
            core.WebMessageReceived += (_, e) =>
            {
                try
                {
                    var msg = e.TryGetWebMessageAsString();
                    if (msg is "fe:playing" or "fe:ready")
                    {
                        IsVideoReady = true;
                        FirstFrameReady?.Invoke();
                    }
                }
                catch { }
            };

            _ready = true;
            if (!string.IsNullOrEmpty(_pendingFile))
            {
                var f = _pendingFile;
                _pendingFile = null;
                NavigateVideo(f);
            }
        }
        catch (Exception ex) { Config.Log(ex); }
        finally { _initializing = false; }
    }

    public void Load(string filePath, bool muted, bool autoplay)
    {
        if (_closed) return;
        _muted = muted;
        _wantPlaying = autoplay;
        var full = Path.GetFullPath(filePath);

        if (string.Equals(_loadedFile, full, StringComparison.OrdinalIgnoreCase) && _ready)
        {
            SetMuted(muted);
            if (autoplay) PlayVideoJs();
            else PauseVideoJs();
            return;
        }

        IsVideoReady = false;
        _loadedFile = null;
        EnsureHandleAndInit();

        if (!_ready)
        {
            _pendingFile = full;
            return;
        }
        NavigateVideo(full);
    }

    void NavigateVideo(string fullPath)
    {
        if (_closed || !_ready || _web.CoreWebView2 == null || !File.Exists(fullPath)) return;
        try
        {
            _loadedFile = fullPath;
            var core = _web.CoreWebView2;
            core.IsMuted = _muted;
            var dir = Path.GetDirectoryName(fullPath)!;
            var fileName = Path.GetFileName(fullPath);
            var host = WebViewShared.VirtualHostForDir(dir);
            core.SetVirtualHostNameToFolderMapping(host, dir, CoreWebView2HostResourceAccessKind.Allow);
            var mediaUrl = $"https://{host}/{Uri.EscapeDataString(fileName)}";
            bool isGif = fileName.EndsWith(".gif", StringComparison.OrdinalIgnoreCase);

            string tx = FormatTransformCss();
            string filter = _blurPx > 0.1 ? $"blur({_blurPx.ToString("0.#", CultureInfo.InvariantCulture)}px)" : "none";
            string html;
            if (isGif)
            {
                html = $"<!DOCTYPE html><html><head><style>*{{margin:0;padding:0}}html,body{{width:100%;height:100%;overflow:hidden;background:#000}}#v{{position:fixed;inset:0;width:100%;height:100%;object-fit:cover;transform-origin:center;transform:{tx};filter:{filter};transition:filter .32s ease,transform .42s ease}}</style></head><body><img id=\"v\" src=\"{mediaUrl}\" onload=\"window.chrome?.webview?.postMessage('fe:playing')\"/></body></html>";
            }
            else
            {
                string wantPlay = _wantPlaying ? "true" : "false";
                string muteJs = _muted ? "true" : "false";
                string muteAttr = _muted ? " muted" : "";
                html = $$"""
                    <!DOCTYPE html><html><head><style>
                    *{margin:0;padding:0}
                    html,body{width:100%;height:100%;overflow:hidden;background:#000}
                    #v{position:fixed;inset:0;width:100%;height:100%;object-fit:cover;transform-origin:center;transform:{{tx}};filter:{{filter}};transition:filter .32s ease,transform .42s ease;will-change:transform,filter}
                    </style></head><body>
                    <video id="v" src="{{mediaUrl}}" loop playsinline preload="auto"{{muteAttr}}></video>
                    <script>
                    const v=document.getElementById('v');
                    let signaled=false;
                    function notify(tag){ if(signaled) return; signaled=true; try{window.chrome&&window.chrome.webview&&window.chrome.webview.postMessage(tag);}catch(e){} }
                    v.muted={{muteJs}};
                    v.addEventListener('playing',()=>notify('fe:playing'));
                    v.addEventListener('loadeddata',()=>{
                      if({{wantPlay}}){
                        v.play().catch(()=>{ v.muted=true; v.play().catch(()=>{}); });
                      } else {
                        try{ v.currentTime=0.001; }catch(e){}
                        v.pause();
                        notify('fe:ready');
                      }
                    });
                    if({{wantPlay}}){
                      v.play().catch(()=>{ v.muted=true; v.play().catch(()=>{}); });
                    }
                    window.__fePlay=()=>{ v.muted=window.__feMuted??{{muteJs}}; v.play().catch(()=>{ v.muted=true; v.play().catch(()=>{}); }); };
                    window.__fePause=()=>{ try{v.pause();}catch(e){} };
                    window.__feMute=(m)=>{ window.__feMuted=!!m; v.muted=!!m; };
                    window.__feStyle=(tx,fl)=>{ v.style.transform=tx; if(fl!==null) v.style.filter=fl; };
                    </script></body></html>
                    """;
            }
            core.NavigateToString(html);
        }
        catch (Exception ex) { Config.Log(ex); }
    }

    string FormatTransformCss()
    {
        var ic = CultureInfo.InvariantCulture;
        return $"translate3d({_shiftX.ToString("0.#", ic)}px,{_shiftY.ToString("0.#", ic)}px,0) scale({_scale.ToString("0.###", ic)})";
    }

    public void SetMuted(bool muted)
    {
        _muted = muted;
        if (_closed || !_ready || _web.CoreWebView2 == null) return;
        try
        {
            _web.CoreWebView2.IsMuted = muted;
            _ = _web.CoreWebView2.ExecuteScriptAsync($"window.__feMute&&window.__feMute({(muted ? "true" : "false")});");
        }
        catch { }
    }

    public void Play()
    {
        _wantPlaying = true;
        PlayVideoJs();
    }

    void PlayVideoJs()
    {
        if (_closed || !_ready || _web.CoreWebView2 == null) return;
        try { _ = _web.CoreWebView2.ExecuteScriptAsync("window.__fePlay&&window.__fePlay();"); } catch { }
    }

    public void PauseAndHide()
    {
        _wantPlaying = false;
        PauseVideoJs();
        if (_closed) return;
        try
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd != IntPtr.Zero)
            {
                Native.SetDwmAttributeInt(hwnd, DWMWA_CLOAK, 1);
                SetWindowPos(hwnd, IntPtr.Zero, -32000, -32000, 10, 10, SWP_NOACTIVATE | SWP_HIDEWINDOW);
            }
            if (IsVisible) Hide();
        }
        catch { }
    }

    void PauseVideoJs()
    {
        if (_closed || !_ready || _web.CoreWebView2 == null) return;
        try { _ = _web.CoreWebView2.ExecuteScriptAsync("window.__fePause&&window.__fePause();"); } catch { }
    }

    public void SetTransform(double scale, double shiftPxX, double shiftPxY)
    {
        _scale = Math.Clamp(scale, 0.5, 3.0);
        _shiftX = shiftPxX;
        _shiftY = shiftPxY;
        PushStyleJs(includeFilter: false);
    }

    public void SetBlur(double blurPx, double scale = 1.0)
    {
        _blurPx = Math.Max(0, blurPx);
        _scale = Math.Clamp(scale, 0.5, 3.0);
        PushStyleJs(includeFilter: true);
    }

    void PushStyleJs(bool includeFilter)
    {
        if (_closed || !_ready || _web.CoreWebView2 == null) return;
        string tx = FormatTransformCss();
        string fl = includeFilter
            ? (_blurPx > 0.1 ? $"'blur({_blurPx.ToString("0.#", CultureInfo.InvariantCulture)}px)'" : "'none'")
            : "null";
        try { _ = _web.CoreWebView2.ExecuteScriptAsync($"window.__feStyle&&window.__feStyle('{tx}',{fl});"); } catch { }
    }

    public void SyncToRect(int x, int y, int w, int h, IntPtr insertAfterHwnd, int cornerRadiusPx = 0, bool show = true)
    {
        if (_closed || w <= 0 || h <= 0) return;

        // WPF-Größe & Sichtbarkeit mit aktualisieren, damit WebView2 Controller.Bounds & IsVisible wirklich 100 % auf Vollbild stehen!
        if (show)
        {
            var dpi = VisualTreeHelper.GetDpi(this);
            double dx = Math.Max(0.5, dpi.DpiScaleX);
            double dy = Math.Max(0.5, dpi.DpiScaleY);
            Left = x / dx;
            Top = y / dy;
            Width = w / dx;
            Height = h / dy;
            if (!IsVisible)
            {
                ShowActivated = false;
                Show();
            }
            UpdateLayout();
        }

        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero)
        {
            ShowActivated = false;
            Show();
            hwnd = new WindowInteropHelper(this).Handle;
        }
        if (hwnd == IntPtr.Zero) return;

        uint flags = SWP_NOACTIVATE | SWP_NOSENDCHANGING | (show ? SWP_SHOWWINDOW : SWP_HIDEWINDOW);
        SetWindowPos(hwnd, insertAfterHwnd, x, y, w, h, flags);
        Native.SetDwmAttributeInt(hwnd, DWMWA_CLOAK, show ? 0 : 1);

        int r = Math.Max(0, cornerRadiusPx);
        if (w != _rgnW || h != _rgnH || r != _rgnR)
        {
            _rgnW = w; _rgnH = h; _rgnR = r;
            if (r > 0)
            {
                var rgn = CreateRoundRectRgn(0, 0, w + 1, h + 1, r * 2, r * 2);
                if (rgn != IntPtr.Zero) SetWindowRgn(hwnd, rgn, true);
            }
            else
            {
                SetWindowRgn(hwnd, IntPtr.Zero, true);
            }
        }
    }

    public void CloseBackdrop()
    {
        if (_closed) return;
        _closed = true;
        try { PauseVideoJs(); } catch { }
        try { _web.Dispose(); } catch { }
        try { Close(); } catch { }
    }
}
