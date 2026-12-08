using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using SD = System.Drawing;

namespace FancyEngine;

/// <summary>
/// Linux Wobbly / Smooth Jelly Windows (wie KDE Plasma, Compiz &amp; Hyprland):
/// Beim Bewegen normaler Windows-Fenster (Titelleiste oder Linux-Alt+Ziehen) übernimmt ein
/// GPU-beschleunigtes 2D-Feder-Masse-Mesh (Viewport3D, 60–240 Hz VSync) die Darstellung,
/// sodass Fenster weich mitziehen, leicht nachfedern und beim Loslassen geschmeidig einpendeln.
/// Im Leerlauf: 0 % CPU und 0 % GPU.
/// </summary>
public static class WobblyWindowEngine
{
    const uint EVENT_SYSTEM_MOVESIZESTART = 0x000A;
    const uint EVENT_SYSTEM_MOVESIZEEND = 0x000B;
    const int GWL_EXSTYLE = -20;
    const int WS_EX_LAYERED = 0x00080000;
    const uint LWA_ALPHA = 0x00000002;
    const uint PW_RENDERFULLCONTENT = 0x00000002;
    const int VK_LBUTTON = 0x01;
    const int DWMWA_CLOAK = 13;

    static readonly HashSet<string> ExcludedClasses = new(StringComparer.OrdinalIgnoreCase)
    {
        "Progman", "WorkerW", "Shell_TrayWnd", "Shell_SecondaryTrayWnd",
        "NotifyIconOverflowWindow", "TaskListThumbnailWnd", "MultitaskingViewFrame",
        "Xaml_WindowedPopupClass", "Windows.UI.Core.CoreWindow", "SysShadow",
        "tooltips_class32", "#32768", "ForegroundStaging"
    };

    [DllImport("user32.dll")] static extern bool PrintWindow(IntPtr hwnd, IntPtr hdcBlt, uint nFlags);
    [DllImport("user32.dll")] static extern bool SetLayeredWindowAttributes(IntPtr hwnd, uint crKey, byte bAlpha, uint dwFlags);
    [DllImport("user32.dll")] static extern bool GetLayeredWindowAttributes(IntPtr hwnd, out uint crKey, out byte bAlpha, out uint dwFlags);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr hObject);

    static IntPtr _hook;
    static Native.WinEventProc? _proc;
    static bool _running;

    // Vorstufe: Move vs. Resize unterscheiden (Wobble startet erst, wenn sich Position bei gleicher Größe ändert)
    static IntPtr _pendingHwnd;
    static Native.RECT _pendingRect;
    static bool _pendingExternal;

    // Aktives Wobbly-Fenster
    static IntPtr _activeHwnd;
    static bool _settling;
    static long _settleStartTicks;
    static long _lastRenderTicks;
    static double _grabU = 0.5, _grabV = 0.1;
    static double _winW, _winH;
    static double _targetX, _targetY;

    // Gesicherter Originalzustand des echten Fensters (wird IMMER wiederhergestellt!)
    static bool _origHadLayered;
    static uint _origKey, _origFlags;
    static byte _origAlpha = 255;

    // Feder-Masse-Gitter (9x9 Vertices = 128 Dreiecke)
    const int GridN = 8; // 0..8 -> 9 Vertices pro Achse
    const int VertCount = (GridN + 1) * (GridN + 1);
    static readonly double[] Px = new double[VertCount];
    static readonly double[] Py = new double[VertCount];
    static readonly double[] Vx = new double[VertCount];
    static readonly double[] Vy = new double[VertCount];
    static double _smoothX, _smoothY, _smoothVx, _smoothVy;

    static WobblyOverlayWindow? _overlay;
    static bool _renderHooked;

    public static bool IsActive => _activeHwnd != IntPtr.Zero;

    public static void Apply()
    {
        if (!Config.Current.WobblyWindowsEnabled || Preview.Active)
        {
            Stop();
            return;
        }
        if (_running) return;
        _running = true;
        _proc = OnWinEvent;
        const uint flags = Native.WINEVENT_OUTOFCONTEXT | Native.WINEVENT_SKIPOWNPROCESS;
        _hook = Native.SetWinEventHook(EVENT_SYSTEM_MOVESIZESTART, EVENT_SYSTEM_MOVESIZEEND, IntPtr.Zero, _proc, 0, 0, flags);
    }

    public static void Stop()
    {
        if (_hook != IntPtr.Zero)
        {
            Native.UnhookWinEvent(_hook);
            _hook = IntPtr.Zero;
        }
        _proc = null;
        _running = false;
        CancelAll(restoreWindow: true);
        if (_overlay != null)
        {
            try { _overlay.Close(); } catch { }
            _overlay = null;
        }
    }

    /// <summary>Kann auch direkt vom Linux-Alt+Ziehen (LinuxWindowDragEngine) ausgelöst werden.</summary>
    public static void BeginExternalDrag(IntPtr hwnd)
    {
        if (!_running || !Config.Current.WobblyWindowsEnabled) return;
        if (!IsEligibleWindow(hwnd, out var r)) return;
        CancelAll(restoreWindow: true);
        _pendingHwnd = hwnd;
        _pendingRect = r;
        _pendingExternal = true;
        HookRendering();
    }

    public static void EndExternalDrag()
    {
        if (_pendingExternal) _pendingHwnd = IntPtr.Zero;
        if (_activeHwnd != IntPtr.Zero && !_settling)
        {
            _settling = true;
            _settleStartTicks = Stopwatch.GetTimestamp();
        }
    }

    static void OnWinEvent(IntPtr hWinEventHook, uint ev, IntPtr hwnd, int idObject, int idChild, uint dwEventThread, uint dwmsEventTime)
    {
        if (!_running || idObject != 0 || idChild != 0 || hwnd == IntPtr.Zero) return;
        if (ev == EVENT_SYSTEM_MOVESIZESTART)
        {
            Application.Current?.Dispatcher.BeginInvoke(() =>
            {
                if (!_running || _activeHwnd != IntPtr.Zero) return;
                if (!IsEligibleWindow(hwnd, out var r)) return;
                _pendingHwnd = hwnd;
                _pendingRect = r;
                _pendingExternal = false;
                HookRendering();
            });
        }
        else if (ev == EVENT_SYSTEM_MOVESIZEEND)
        {
            Application.Current?.Dispatcher.BeginInvoke(() =>
            {
                if (_pendingHwnd == hwnd)
                {
                    _pendingHwnd = IntPtr.Zero;
                    if (_activeHwnd == IntPtr.Zero) UnhookRendering();
                }
                if (_activeHwnd == hwnd && !_settling)
                {
                    _settling = true;
                    _settleStartTicks = Stopwatch.GetTimestamp();
                }
            });
        }
    }

    static bool IsEligibleWindow(IntPtr hwnd, out Native.RECT rect)
    {
        rect = default;
        if (!Native.IsWindow(hwnd) || !Native.IsWindowVisible(hwnd) || Native.IsIconic(hwnd) || Native.IsZoomed(hwnd))
            return false;

        var cls = ClassName(hwnd);
        if (ExcludedClasses.Contains(cls)) return false;

        Native.GetWindowThreadProcessId(hwnd, out uint pid);
        if (pid == (uint)Environment.ProcessId) return false;

        if (!Native.GetWindowRect(hwnd, out rect)) return false;
        int w = rect.right - rect.left;
        int h = rect.bottom - rect.top;
        if (w < 160 || h < 90 || w > 3800 || h > 2200) return false;

        return true;
    }

    static bool StartWobble(IntPtr hwnd, Native.RECT curRect)
    {
        int pw = curRect.right - curRect.left;
        int ph = curRect.bottom - curRect.top;
        if (pw <= 0 || ph <= 0) return false;

        var bmp = CaptureWindowBitmap(hwnd, pw, ph);
        if (bmp == null) return false;

        _overlay ??= new WobblyOverlayWindow();
        var (dpiX, dpiY, vsLeftPx, vsTopPx) = _overlay.PrepareForScreen();

        double xDip = (curRect.left - vsLeftPx) / dpiX;
        double yDip = (curRect.top - vsTopPx) / dpiY;
        double wDip = pw / dpiX;
        double hDip = ph / dpiY;

        // Greifpunkt (UV 0..1) aus aktueller Mausposition bestimmen
        Native.GetCursorPos(out var pt);
        _grabU = Math.Clamp((pt.x - curRect.left) / (double)pw, 0.05, 0.95);
        _grabV = Math.Clamp((pt.y - curRect.top) / (double)ph, 0.02, 0.95);

        _activeHwnd = hwnd;
        _settling = false;
        _winW = wDip;
        _winH = hDip;
        _targetX = xDip;
        _targetY = yDip;
        _smoothX = xDip;
        _smoothY = yDip;
        _smoothVx = _smoothVy = 0;

        for (int iy = 0; iy <= GridN; iy++)
        {
            double v = (double)iy / GridN;
            for (int ix = 0; ix <= GridN; ix++)
            {
                double u = (double)ix / GridN;
                int idx = iy * (GridN + 1) + ix;
                Px[idx] = xDip + u * wDip;
                Py[idx] = yDip + v * hDip;
                Vx[idx] = 0;
                Vy[idx] = 0;
            }
        }

        // Echtes Fenster temporär auf Alpha=1 (unsichtbar, bleibt aber 100 % zieh- & snapfähig!)
        HideRealWindow(hwnd);
        _overlay.ShowMesh(bmp, Px, Py, GridN);
        _lastRenderTicks = Stopwatch.GetTimestamp();
        return true;
    }

    static BitmapSource? CaptureWindowBitmap(IntPtr hwnd, int w, int h)
    {
        try
        {
            using var gdiBmp = new SD.Bitmap(w, h, SD.Imaging.PixelFormat.Format32bppPArgb);
            using (var g = SD.Graphics.FromImage(gdiBmp))
            {
                g.Clear(SD.Color.Transparent);
                var hdc = g.GetHdc();
                try
                {
                    bool ok = PrintWindow(hwnd, hdc, PW_RENDERFULLCONTENT);
                    if (!ok) ok = PrintWindow(hwnd, hdc, 0);
                    if (!ok) return null;
                }
                finally { g.ReleaseHdc(hdc); }
            }

            // Schnellcheck gegen komplett leere/DRM-geschützte Fenster (6 Stichprobenpunkte)
            bool hasVisiblePixel = false;
            int[] xs = [w / 4, w / 2, (w * 3) / 4];
            int[] ys = [h / 3, (h * 2) / 3];
            foreach (int sx in xs)
            {
                foreach (int sy in ys)
                {
                    var c = gdiBmp.GetPixel(Math.Clamp(sx, 0, w - 1), Math.Clamp(sy, 0, h - 1));
                    if (c.A > 16 && (c.R > 3 || c.G > 3 || c.B > 3)) { hasVisiblePixel = true; break; }
                }
                if (hasVisiblePixel) break;
            }
            if (!hasVisiblePixel) return null;

            var hBmp = gdiBmp.GetHbitmap();
            try
            {
                var src = Imaging.CreateBitmapSourceFromHBitmap(hBmp, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                src.Freeze();
                return src;
            }
            finally { DeleteObject(hBmp); }
        }
        catch { return null; }
    }

    static void HideRealWindow(IntPtr hwnd)
    {
        int ex = Native.GetWindowLong(hwnd, GWL_EXSTYLE);
        _origHadLayered = (ex & WS_EX_LAYERED) != 0;
        if (_origHadLayered)
        {
            if (!GetLayeredWindowAttributes(hwnd, out _origKey, out _origAlpha, out _origFlags))
            {
                _origAlpha = 255;
                _origFlags = LWA_ALPHA;
                _origKey = 0;
            }
        }
        else
        {
            Native.SetWindowLong(hwnd, GWL_EXSTYLE, ex | WS_EX_LAYERED);
        }
        SetLayeredWindowAttributes(hwnd, 0, 1, LWA_ALPHA);
    }

    static void RestoreRealWindow(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero || !Native.IsWindow(hwnd)) return;
        try
        {
            if (_origHadLayered)
            {
                SetLayeredWindowAttributes(hwnd, _origKey, _origAlpha, _origFlags == 0 ? LWA_ALPHA : _origFlags);
            }
            else
            {
                SetLayeredWindowAttributes(hwnd, 0, 255, LWA_ALPHA);
                int ex = Native.GetWindowLong(hwnd, GWL_EXSTYLE);
                if ((ex & WS_EX_LAYERED) != 0)
                    Native.SetWindowLong(hwnd, GWL_EXSTYLE, ex & ~WS_EX_LAYERED);
            }
        }
        catch { }
    }

    static void HookRendering()
    {
        if (_renderHooked) return;
        _renderHooked = true;
        _lastRenderTicks = Stopwatch.GetTimestamp();
        CompositionTarget.Rendering += OnRender;
    }

    static void UnhookRendering()
    {
        if (!_renderHooked) return;
        _renderHooked = false;
        CompositionTarget.Rendering -= OnRender;
    }

    static void OnRender(object? sender, EventArgs e)
    {
        // Phase 1: Warten auf erste echte Positionsänderung (trennt Move sicher von Resize!)
        if (_activeHwnd == IntPtr.Zero)
        {
            if (_pendingHwnd == IntPtr.Zero || !Native.IsWindow(_pendingHwnd))
            {
                _pendingHwnd = IntPtr.Zero;
                UnhookRendering();
                return;
            }
            if ((Native.GetAsyncKeyState(VK_LBUTTON) & 0x8000) == 0)
            {
                _pendingHwnd = IntPtr.Zero;
                UnhookRendering();
                return;
            }
            if (!Native.GetWindowRect(_pendingHwnd, out var r))
            {
                _pendingHwnd = IntPtr.Zero;
                UnhookRendering();
                return;
            }
            int oldW = _pendingRect.right - _pendingRect.left;
            int oldH = _pendingRect.bottom - _pendingRect.top;
            int newW = r.right - r.left;
            int newH = r.bottom - r.top;

            if (newW != oldW || newH != oldH)
            {
                // Größenänderung statt Verschieben -> sofort abbrechen
                _pendingHwnd = IntPtr.Zero;
                UnhookRendering();
                return;
            }
            if (Math.Abs(r.left - _pendingRect.left) >= 2 || Math.Abs(r.top - _pendingRect.top) >= 2)
            {
                var h = _pendingHwnd;
                _pendingHwnd = IntPtr.Zero;
                if (!StartWobble(h, r)) UnhookRendering();
            }
            return;
        }

        // Phase 2: Aktive Feder-Masse-Simulation
        if (!Native.IsWindow(_activeHwnd) || Native.IsIconic(_activeHwnd) || _overlay == null)
        {
            CancelAll(restoreWindow: true);
            return;
        }

        if (!Native.GetWindowRect(_activeHwnd, out var cur))
        {
            CancelAll(restoreWindow: true);
            return;
        }

        // Falls während des Ziehens die Maustaste losgelassen wurde (z. B. ohne EVENT_SYSTEM_MOVESIZEEND)
        if (!_settling && (Native.GetAsyncKeyState(VK_LBUTTON) & 0x8000) == 0)
        {
            _settling = true;
            _settleStartTicks = Stopwatch.GetTimestamp();
        }

        var (dpiX, dpiY, vsLeftPx, vsTopPx) = _overlay.ScreenMetrics;
        _targetX = (cur.left - vsLeftPx) / dpiX;
        _targetY = (cur.top - vsTopPx) / dpiY;
        double curW = (cur.right - cur.left) / dpiX;
        double curH = (cur.bottom - cur.top) / dpiY;
        if (curW > 40 && curH > 40)
        {
            _winW = curW;
            _winH = curH;
        }

        long now = Stopwatch.GetTimestamp();
        double dt = (now - _lastRenderTicks) / (double)Stopwatch.Frequency;
        _lastRenderTicks = now;
        dt = Math.Clamp(dt, 0.001, 0.025);

        string style = (Config.Current.WobblyStyle ?? "wobbly").ToLowerInvariant();
        double strength = Math.Clamp(Config.Current.WobblyStrength, 0.3, 2.0);

        double maxDisp, maxSpeed;
        if (style == "smooth")
        {
            (maxDisp, maxSpeed) = StepSmoothGlide(dt, strength);
        }
        else
        {
            bool jelly = style == "jelly";
            (maxDisp, maxSpeed) = StepWobblyMesh(dt, strength, jelly);
        }

        _overlay.UpdatePositions(Px, Py);

        if (_settling)
        {
            double elapsedMs = (now - _settleStartTicks) * 1000.0 / Stopwatch.Frequency;
            if ((maxDisp < 0.75 && maxSpeed < 18.0) || elapsedMs > 420.0)
            {
                CancelAll(restoreWindow: true);
            }
        }
    }

    static (double MaxDisp, double MaxSpeed) StepSmoothGlide(double dt, double strength)
    {
        // Kritisch gedämpfte Feder für das gesamte Fenster (Hyprland-Trägheit ohne Verbiegen)
        double k = (_settling ? 340.0 : 220.0) / Math.Sqrt(strength);
        double damp = 2.0 * Math.Sqrt(k) * 0.88;

        const int sub = 2;
        double h = dt / sub;
        for (int s = 0; s < sub; s++)
        {
            double ax = (_targetX - _smoothX) * k - _smoothVx * damp;
            double ay = (_targetY - _smoothY) * k - _smoothVy * damp;
            _smoothVx += ax * h;
            _smoothVy += ay * h;
            _smoothX += _smoothVx * h;
            _smoothY += _smoothVy * h;
        }

        double dx = _targetX - _smoothX;
        double dy = _targetY - _smoothY;
        // Dezente dynamische Neigung durch Geschwindigkeit (vermittelt fühlbare Masse!)
        double skewX = Math.Clamp(_smoothVx * 0.008 * strength, -18, 18);

        for (int iy = 0; iy <= GridN; iy++)
        {
            double v = (double)iy / GridN;
            double rowSkew = (v - _grabV) * skewX;
            for (int ix = 0; ix <= GridN; ix++)
            {
                double u = (double)ix / GridN;
                int idx = iy * (GridN + 1) + ix;
                Px[idx] = _smoothX + u * _winW - rowSkew;
                Py[idx] = _smoothY + v * _winH;
            }
        }

        return (Math.Sqrt(dx * dx + dy * dy), Math.Sqrt(_smoothVx * _smoothVx + _smoothVy * _smoothVy));
    }

    static (double MaxDisp, double MaxSpeed) StepWobblyMesh(double dt, double strength, bool extraJelly)
    {
        const int sub = 2;
        double h = dt / sub;
        double cellW = _winW / GridN;
        double cellH = _winH / GridN;
        double maxOffset = Math.Min(_winW, _winH) * (extraJelly ? 0.42 : 0.30);

        double baseNear = extraJelly ? 460.0 : 580.0;
        double baseFar = (extraJelly ? 72.0 : 120.0) / strength;
        double kNeighbor = extraJelly ? 155.0 : 210.0;
        double damp = extraJelly ? 11.2 : 16.8;
        if (_settling)
        {
            baseFar *= 1.65;
            damp *= 1.25;
        }

        int stride = GridN + 1;
        for (int s = 0; s < sub; s++)
        {
            for (int iy = 0; iy <= GridN; iy++)
            {
                double v = (double)iy / GridN;
                for (int ix = 0; ix <= GridN; ix++)
                {
                    double u = (double)ix / GridN;
                    int idx = iy * stride + ix;

                    double restX = _targetX + u * _winW;
                    double restY = _targetY + v * _winH;

                    // Abstand zum Greifpunkt -> Ecken weit weg von der Maus ziehen weich nach!
                    double du = u - _grabU;
                    double dv = v - _grabV;
                    double dist = Math.Min(1.0, Math.Sqrt(du * du + dv * dv) / 1.15);
                    double kAnchor = baseNear + (baseFar - baseNear) * Math.Pow(dist, 0.72);

                    double fx = (restX - Px[idx]) * kAnchor;
                    double fy = (restY - Py[idx]) * kAnchor;

                    // Struktur-Federn zu Nachbarn halten das Fenster als geschmeidige elastische Fläche zusammen
                    if (ix > 0)
                    {
                        int n = idx - 1;
                        fx += ((Px[n] + cellW) - Px[idx]) * kNeighbor;
                        fy += (Py[n] - Py[idx]) * kNeighbor;
                    }
                    if (ix < GridN)
                    {
                        int n = idx + 1;
                        fx += ((Px[n] - cellW) - Px[idx]) * kNeighbor;
                        fy += (Py[n] - Py[idx]) * kNeighbor;
                    }
                    if (iy > 0)
                    {
                        int n = idx - stride;
                        fx += (Px[n] - Px[idx]) * kNeighbor;
                        fy += ((Py[n] + cellH) - Py[idx]) * kNeighbor;
                    }
                    if (iy < GridN)
                    {
                        int n = idx + stride;
                        fx += (Px[n] - Px[idx]) * kNeighbor;
                        fy += ((Py[n] - cellH) - Py[idx]) * kNeighbor;
                    }

                    fx -= Vx[idx] * damp;
                    fy -= Vy[idx] * damp;

                    Vx[idx] += fx * h;
                    Vy[idx] += fy * h;
                    Px[idx] += Vx[idx] * h;
                    Py[idx] += Vy[idx] * h;

                    // Sicherheits-Clamp gegen extreme Sprünge
                    double ox = Px[idx] - restX;
                    double oy = Py[idx] - restY;
                    if (ox > maxOffset) { Px[idx] = restX + maxOffset; Vx[idx] *= 0.5; }
                    else if (ox < -maxOffset) { Px[idx] = restX - maxOffset; Vx[idx] *= 0.5; }
                    if (oy > maxOffset) { Py[idx] = restY + maxOffset; Vy[idx] *= 0.5; }
                    else if (oy < -maxOffset) { Py[idx] = restY - maxOffset; Vy[idx] *= 0.5; }
                }
            }
        }

        double maxDisp = 0, maxSpeed = 0;
        for (int iy = 0; iy <= GridN; iy++)
        {
            double v = (double)iy / GridN;
            for (int ix = 0; ix <= GridN; ix++)
            {
                double u = (double)ix / GridN;
                int idx = iy * stride + ix;
                double dx = Px[idx] - (_targetX + u * _winW);
                double dy = Py[idx] - (_targetY + v * _winH);
                double d = Math.Sqrt(dx * dx + dy * dy);
                double sp = Math.Sqrt(Vx[idx] * Vx[idx] + Vy[idx] * Vy[idx]);
                if (d > maxDisp) maxDisp = d;
                if (sp > maxSpeed) maxSpeed = sp;
            }
        }
        return (maxDisp, maxSpeed);
    }

    static void CancelAll(bool restoreWindow)
    {
        UnhookRendering();
        _pendingHwnd = IntPtr.Zero;
        _settling = false;
        if (_activeHwnd != IntPtr.Zero)
        {
            var h = _activeHwnd;
            _activeHwnd = IntPtr.Zero;
            if (restoreWindow) RestoreRealWindow(h);
        }
        _overlay?.HideOverlay();
    }

    static string ClassName(IntPtr h)
    {
        var sb = new StringBuilder(64);
        Native.GetClassName(h, sb, sb.Capacity);
        return sb.ToString();
    }
}

/// <summary>
/// Klickdurchlässiges GPU-3D-Overlay über den virtuellen Desktop für das Wobbly-Mesh.
/// </summary>
internal sealed class WobblyOverlayWindow : Window
{
    const int DWMWA_CLOAK = 13;
    readonly Viewport3D _viewport = new() { IsHitTestVisible = false };
    readonly OrthographicCamera _camera = new()
    {
        LookDirection = new Vector3D(0, 0, -1),
        UpDirection = new Vector3D(0, 1, 0),
        NearPlaneDistance = 1,
        FarPlaneDistance = 1000
    };
    readonly MeshGeometry3D _mesh = new();
    readonly GeometryModel3D _model;
    readonly ImageBrush _brush = new() { Stretch = Stretch.Fill };

    double _dpiX = 1.0, _dpiY = 1.0;
    int _vsLeftPx, _vsTopPx;

    public (double DpiX, double DpiY, int VsLeftPx, int VsTopPx) ScreenMetrics => (_dpiX, _dpiY, _vsLeftPx, _vsTopPx);

    public WobblyOverlayWindow()
    {
        Title = "FancyEngine Wobbly Overlay";
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        IsHitTestVisible = false;

        RenderOptions.SetBitmapScalingMode(_brush, BitmapScalingMode.Linear);
        var mat = new DiffuseMaterial(_brush);
        _model = new GeometryModel3D(_mesh, mat);
        var group = new Model3DGroup();
        group.Children.Add(new AmbientLight(Colors.White));
        group.Children.Add(_model);

        _viewport.Camera = _camera;
        _viewport.Children.Add(new ModelVisual3D { Content = group });
        Content = _viewport;

        SourceInitialized += (_, _) =>
        {
            Native.AddExStyle(this, Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE | Native.WS_EX_TRANSPARENT);
            Native.SetDwmAttributeInt(Native.Handle(this), DWMWA_CLOAK, 1);
            Native.ClearOwner(this);
        };
    }

    public (double DpiX, double DpiY, int VsLeftPx, int VsTopPx) PrepareForScreen()
    {
        var vs = System.Windows.Forms.SystemInformation.VirtualScreen;
        _vsLeftPx = vs.Left;
        _vsTopPx = vs.Top;

        double dipW = SystemParameters.VirtualScreenWidth;
        double dipH = SystemParameters.VirtualScreenHeight;
        _dpiX = dipW > 10 ? vs.Width / dipW : 1.0;
        _dpiY = dipH > 10 ? vs.Height / dipH : 1.0;

        Left = SystemParameters.VirtualScreenLeft;
        Top = SystemParameters.VirtualScreenTop;
        Width = dipW;
        Height = dipH;

        _camera.Position = new Point3D(dipW / 2.0, -dipH / 2.0, 200);
        _camera.Width = dipW;

        return (_dpiX, _dpiY, _vsLeftPx, _vsTopPx);
    }

    public void ShowMesh(BitmapSource bmp, double[] px, double[] py, int gridN)
    {
        _brush.ImageSource = bmp;
        int stride = gridN + 1;
        int count = stride * stride;

        if (_mesh.Positions.Count != count)
        {
            var pos = new Point3DCollection(count);
            var uvs = new PointCollection(count);
            var tris = new Int32Collection(gridN * gridN * 6);
            for (int iy = 0; iy <= gridN; iy++)
            {
                double v = (double)iy / gridN;
                for (int ix = 0; ix <= gridN; ix++)
                {
                    double u = (double)ix / gridN;
                    int idx = iy * stride + ix;
                    pos.Add(new Point3D(px[idx], -py[idx], 0));
                    uvs.Add(new Point(u, v));
                }
            }
            for (int iy = 0; iy < gridN; iy++)
            {
                for (int ix = 0; ix < gridN; ix++)
                {
                    int i00 = iy * stride + ix;
                    int i10 = i00 + 1;
                    int i01 = i00 + stride;
                    int i11 = i01 + 1;
                    tris.Add(i00); tris.Add(i01); tris.Add(i10);
                    tris.Add(i10); tris.Add(i01); tris.Add(i11);
                }
            }
            _mesh.Positions = pos;
            _mesh.TextureCoordinates = uvs;
            _mesh.TriangleIndices = tris;
        }
        else
        {
            UpdatePositions(px, py);
        }

        if (!IsVisible)
        {
            ShowActivated = false;
            Show();
        }
        var hwnd = Native.Handle(this);
        if (hwnd != IntPtr.Zero)
            Native.SetDwmAttributeInt(hwnd, DWMWA_CLOAK, 0);
    }

    public void UpdatePositions(double[] px, double[] py)
    {
        var pos = _mesh.Positions;
        int n = Math.Min(pos.Count, px.Length);
        for (int i = 0; i < n; i++)
            pos[i] = new Point3D(px[i], -py[i], 0);
    }

    public void HideOverlay()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd != IntPtr.Zero)
            Native.SetDwmAttributeInt(hwnd, DWMWA_CLOAK, 1);
        if (IsVisible) Hide();
        _brush.ImageSource = null;
    }
}
