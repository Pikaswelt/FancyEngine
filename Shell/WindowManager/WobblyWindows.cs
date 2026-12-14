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
using System.Windows.Threading;
using SD = System.Drawing;

namespace FancyEngine;

/// <summary>
/// Wobbly Windows (elastische Fenster-Physik beim Verschieben):
/// - Erkennt Resize-Kanten zuverlässig per WM_NCHITTEST + Rahmen-Check, sodass Größenänderungen und
///   Minimieren/Verkleinern per Randziehen jederzeit zu 100 % funktionieren.
/// - Stellt beim Beenden den exakten Fenster- und DWM-Rahmenzustand per SWP_FRAMECHANGED + RedrawWindow wieder her.
/// - Extrem schnell &amp; ohne Lag: vorab aufgewärmtes Overlay, kompakte Bounding-Box statt Vollbild-Layered-Window,
///   BitBlt-Direktcapture (~1 ms statt langsamer PrintWindow-Kopie) und gebatchte Mesh-Updates.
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
    const int DWMWA_EXTENDED_FRAME_BOUNDS = 9;
    const int WM_NCHITTEST = 0x0084;
    const uint SMTO_ABORTIFHUNG = 0x0002;
    const int HTCAPTION = 2;
    const int HTLEFT = 10;
    const int HTBORDER = 18;
    const uint RDW_INVALIDATE = 0x0001;
    const uint RDW_ALLCHILDREN = 0x0080;
    const uint RDW_UPDATENOW = 0x0100;
    const uint RDW_FRAME = 0x0400;
    const int SRCCOPY = 0x00CC0020;
    const int BI_RGB = 0;

    static readonly HashSet<string> ExcludedClasses = new(StringComparer.OrdinalIgnoreCase)
    {
        "Progman", "WorkerW", "Shell_TrayWnd", "Shell_SecondaryTrayWnd",
        "NotifyIconOverflowWindow", "TaskListThumbnailWnd", "MultitaskingViewFrame",
        "Xaml_WindowedPopupClass", "Windows.UI.Core.CoreWindow", "SysShadow",
        "tooltips_class32", "#32768", "#32770", "ForegroundStaging",
        "UnitySplashWindow", "UnitySplashBack", "UnityContainerWndClass",
        "UnityGUIViewWndClass", "UnityWndClass", "UnrealWindow",
        "GHOST_WindowClass", "SplashScreen"
    };

    // 3D-Engines / DXGI-/OpenGL-/Splash-Prozesse: WS_EX_LAYERED-Umschaltung zerstört Swapchain / Loading-Fenster (schwarzes Fenster!)
    static readonly HashSet<string> ExcludedProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "Unity", "Unity Hub", "UnityBugReporter", "UnityCrashHandler64",
        "UnrealEditor", "UE4Editor", "UE5Editor", "blender", "godot",
        "obs64", "obs32"
    };

    [DllImport("user32.dll")] static extern bool IsHungAppWindow(IntPtr hwnd);

    [DllImport("user32.dll")] static extern bool PrintWindow(IntPtr hwnd, IntPtr hdcBlt, uint nFlags);
    [DllImport("user32.dll")] static extern bool SetLayeredWindowAttributes(IntPtr hwnd, uint crKey, byte bAlpha, uint dwFlags);
    [DllImport("user32.dll")] static extern bool GetLayeredWindowAttributes(IntPtr hwnd, out uint crKey, out byte bAlpha, out uint dwFlags);
    [DllImport("user32.dll")] static extern bool RedrawWindow(IntPtr hwnd, IntPtr lprcUpdate, IntPtr hrgnUpdate, uint flags);
    [DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr hwnd);
    [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr hwnd, IntPtr hdc);
    [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr hdc);
    [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr hdc);
    [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr hdc, IntPtr h);
    [DllImport("gdi32.dll")] static extern bool BitBlt(IntPtr hdcDest, int xDest, int yDest, int w, int h, IntPtr hdcSrc, int xSrc, int ySrc, int rop);
    [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr hwnd, int attr, out Native.RECT rect, int size);

    readonly record struct SavedWindowState(bool HadLayered, uint ColorKey, byte Alpha, uint Flags);
    static readonly Dictionary<IntPtr, SavedWindowState> SavedStates = new();

    static IntPtr _hook;
    static Native.WinEventProc? _proc;
    static bool _running;
    static bool _exitHooked;

    // Vorstufe: Move vs. Resize trennen (Wobble startet erst bei echter Positionsänderung bei identischer Größe)
    static IntPtr _pendingHwnd;
    static Native.RECT _pendingWinRect;
    static Native.RECT _pendingVisRect;
    static bool _pendingExternal;

    // Aktives Wobbly-Fenster
    static IntPtr _activeHwnd;
    static bool _settling;
    static long _settleStartTicks;
    static long _lastRenderTicks;
    static double _grabU = 0.5, _grabV = 0.08;
    static double _winW, _winH;
    static int _startWinPxW, _startWinPxH;
    static int _visOffsetLeftPx, _visOffsetTopPx, _visPxW, _visPxH;
    static double _targetX, _targetY;

    // Feder-Masse-Gitter (7x7 Vertices = 72 Dreiecke -> flüssig & sehr leichtgewichtig)
    const int GridN = 6;
    const int VertCount = (GridN + 1) * (GridN + 1);
    const double PadDip = 128.0;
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
        if (PerformanceManager.ReduceMotion || !Config.Current.WobblyWindowsEnabled || Preview.Active)
        {
            Stop();
            return;
        }
        if (!_exitHooked)
        {
            _exitHooked = true;
            AppDomain.CurrentDomain.ProcessExit += (_, _) => RestoreAllSavedWindows();
        }
        if (_running) return;
        _running = true;
        _proc = OnWinEvent;
        const uint flags = Native.WINEVENT_OUTOFCONTEXT | Native.WINEVENT_SKIPOWNPROCESS;
        _hook = Native.SetWinEventHook(EVENT_SYSTEM_MOVESIZESTART, EVENT_SYSTEM_MOVESIZEEND, IntPtr.Zero, _proc, 0, 0, flags);

        // Overlay im Leerlauf vorwärmen -> kein Lag beim allerersten Fensterziehen!
        Application.Current?.Dispatcher.BeginInvoke(() =>
        {
            if (!_running || _overlay != null) return;
            try
            {
                _overlay = new WobblyOverlayWindow();
                _overlay.Prewarm();
            }
            catch (Exception ex) { Config.Log(ex); }
        }, DispatcherPriority.ApplicationIdle);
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
        RestoreAllSavedWindows();
        if (_overlay != null)
        {
            try { _overlay.Close(); } catch { }
            _overlay = null;
        }
    }

    /// <summary>Kann direkt vom Alt+Ziehen (LinuxWindowDragEngine) ausgelöst werden.</summary>
    public static void BeginExternalDrag(IntPtr hwnd)
    {
        if (!_running || !Config.Current.WobblyWindowsEnabled) return;
        CancelAll(restoreWindow: true);
        if (!IsEligibleWindow(hwnd, out var wr, out var vr)) return;
        _pendingHwnd = hwnd;
        _pendingWinRect = wr;
        _pendingVisRect = vr;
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
                if (!_running) return;
                // Falls noch ein altes Fenster am Auspendeln ist: sofort sauber wiederherstellen, damit kein neuer Drag/Resize blockiert wird!
                if (_activeHwnd != IntPtr.Zero)
                    CancelAll(restoreWindow: true);

                if (!IsEligibleWindow(hwnd, out var wr, out var vr)) return;
                // Resize-Kanten & Ecken sofort ausschließen -> Größenänderung funktioniert immer 100 % nativ!
                if (IsCursorOnResizeBorder(hwnd, wr, vr)) return;

                _pendingHwnd = hwnd;
                _pendingWinRect = wr;
                _pendingVisRect = vr;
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

    static bool IsCursorOnResizeBorder(IntPtr hwnd, Native.RECT winRect, Native.RECT visRect)
    {
        if (!Native.GetCursorPos(out var pt)) return false;

        // 1) Exakte Windows-Hit-Test-Abfrage (mit kurzem 25-ms-Timeout gegen hängende Apps)
        IntPtr lParam = new((pt.y << 16) | (pt.x & 0xFFFF));
        if (Native.SendMessageTimeout(hwnd, WM_NCHITTEST, IntPtr.Zero, lParam, SMTO_ABORTIFHUNG, 25, out var hitPtr) != IntPtr.Zero)
        {
            int hit = unchecked((int)hitPtr.ToInt64());
            if (hit >= HTLEFT && hit <= HTBORDER)
                return true; // Eindeutig ein Resize-Griff!
            if (hit == HTCAPTION)
                return false; // Eindeutig Titelleiste (Verschieben)
        }

        // 2) Geometrie-Sicherheitsprüfung für Rahmen/Ecken (falls die App nicht geantwortet oder HTCLIENT geliefert hat)
        const int edgeMargin = 12;
        const int topMargin = 8;
        bool nearLeft = pt.x <= visRect.left + edgeMargin || pt.x <= winRect.left + edgeMargin;
        bool nearRight = pt.x >= visRect.right - edgeMargin || pt.x >= winRect.right - edgeMargin;
        bool nearBottom = pt.y >= visRect.bottom - edgeMargin || pt.y >= winRect.bottom - edgeMargin;
        bool nearTop = pt.y <= visRect.top + topMargin;
        return nearLeft || nearRight || nearBottom || nearTop;
    }

    /// <summary>
    /// Prüft, ob WS_EX_LAYERED-Manipulation (Wobbly / Transparenz) für dieses Fenster sicher ist.
    /// Schließt Unity-, Splash-, Lade-/Fortschrittsdialoge (#32770), rahmenlose Popups,
    /// UpdateLayeredWindow-Fenster sowie blockierte/ladende UI-Threads aus, damit diese niemals schwarz werden.
    /// </summary>
    public static bool IsLayeredSafe(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero || !Native.IsWindow(hwnd) || !Native.IsWindowVisible(hwnd))
            return false;

        var cls = ClassName(hwnd);
        if (ExcludedClasses.Contains(cls) ||
            cls.StartsWith("Unity", StringComparison.OrdinalIgnoreCase) ||
            cls.Contains("Splash", StringComparison.OrdinalIgnoreCase) ||
            cls.Contains("Loading", StringComparison.OrdinalIgnoreCase))
            return false;

        int style = Native.GetWindowLong(hwnd, Native.GWL_STYLE);
        int ex = Native.GetWindowLong(hwnd, GWL_EXSTYLE);
        if ((style & Native.WS_CHILD) != 0) return false;
        if ((ex & (Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE)) != 0) return false;

        // Rahmenlose Splash-/Popup-Fenster ohne Titelleiste oder besessene Lade-/Fortschrittsdialoge niemals anfassen
        bool hasCaption = (style & Native.WS_CAPTION) == Native.WS_CAPTION;
        if (!hasCaption) return false;
        if ((style & Native.WS_POPUP) != 0 && (style & Native.WS_THICKFRAME) == 0) return false;
        if (Native.GetWindow(hwnd, Native.GW_OWNER) != IntPtr.Zero) return false;

        // Fenster mit UpdateLayeredWindow (WS_EX_LAYERED ohne LayeredAttributes) niemals anfassen!
        if ((ex & WS_EX_LAYERED) != 0 && !GetLayeredWindowAttributes(hwnd, out _, out _, out _))
            return false;

        Native.GetWindowThreadProcessId(hwnd, out uint pid);
        if (pid == 0 || pid == (uint)Environment.ProcessId) return false;
        try
        {
            using var p = Process.GetProcessById((int)pid);
            if (ExcludedProcesses.Contains(p.ProcessName)) return false;
        }
        catch { }

        // Blockierte / stark beschäftigte Fenster (z. B. Unity „Opening Project“ / Asset-Import) niemals auf Layered umschalten
        if (IsHungAppWindow(hwnd)) return false;
        if (Native.SendMessageTimeout(hwnd, 0 /* WM_NULL */, IntPtr.Zero, IntPtr.Zero, SMTO_ABORTIFHUNG, 40, out _) == IntPtr.Zero)
            return false;

        return true;
    }

    static bool IsEligibleWindow(IntPtr hwnd, out Native.RECT winRect, out Native.RECT visRect)
    {
        winRect = default;
        visRect = default;
        if (!Native.IsWindow(hwnd) || !Native.IsWindowVisible(hwnd) || Native.IsIconic(hwnd) || Native.IsZoomed(hwnd))
            return false;

        if (!IsLayeredSafe(hwnd)) return false;

        if (!Native.GetWindowRect(hwnd, out winRect)) return false;
        visRect = GetVisibleBounds(hwnd, winRect);

        int w = visRect.right - visRect.left;
        int h = visRect.bottom - visRect.top;
        if (w < 160 || h < 90 || w > 3800 || h > 2200) return false;

        return true;
    }

    static Native.RECT GetVisibleBounds(IntPtr hwnd, Native.RECT fallbackWinRect)
    {
        if (DwmGetWindowAttribute(hwnd, DWMWA_EXTENDED_FRAME_BOUNDS, out var ext, Marshal.SizeOf<Native.RECT>()) == 0)
        {
            int ew = ext.right - ext.left;
            int eh = ext.bottom - ext.top;
            if (ew >= 80 && eh >= 60) return ext;
        }
        return fallbackWinRect;
    }

    static bool StartWobble(IntPtr hwnd, Native.RECT curWinRect)
    {
        var visRect = GetVisibleBounds(hwnd, curWinRect);
        int pw = visRect.right - visRect.left;
        int ph = visRect.bottom - visRect.top;
        if (pw <= 0 || ph <= 0) return false;

        var bmp = CaptureWindowFast(hwnd, curWinRect, visRect);
        if (bmp == null) return false;

        if (!HideRealWindow(hwnd)) return false;

        _overlay ??= new WobblyOverlayWindow();
        var (dpiX, dpiY) = _overlay.GetDpiScale();

        double xDip = visRect.left / dpiX;
        double yDip = visRect.top / dpiY;
        double wDip = pw / dpiX;
        double hDip = ph / dpiY;

        Native.GetCursorPos(out var pt);
        _grabU = Math.Clamp((pt.x - visRect.left) / (double)pw, 0.05, 0.95);
        _grabV = Math.Clamp((pt.y - visRect.top) / (double)ph, 0.02, 0.95);

        _activeHwnd = hwnd;
        _settling = false;
        _winW = wDip;
        _winH = hDip;
        _startWinPxW = curWinRect.right - curWinRect.left;
        _startWinPxH = curWinRect.bottom - curWinRect.top;
        _visOffsetLeftPx = visRect.left - curWinRect.left;
        _visOffsetTopPx = visRect.top - curWinRect.top;
        _visPxW = pw;
        _visPxH = ph;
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

        _overlay.BeginMesh(bmp, xDip, yDip, wDip, hDip, PadDip, Px, Py, GridN);
        _lastRenderTicks = Stopwatch.GetTimestamp();
        return true;
    }

    /// <summary>
    /// Ultraschnelles Capture (~1–2 ms): nutzt direktes Bildschirm-BitBlt in eine 32-Bit-Bgr32-DIBSection
    /// (kein GDI+ Bitmap, kein GetHbitmap, kein PrintWindow-Stutter). Fällt nur bei abgeschnittenen Fenstern
    /// auf PrintWindow zurück.
    /// </summary>
    static BitmapSource? CaptureWindowFast(IntPtr hwnd, Native.RECT winRect, Native.RECT visRect)
    {
        int w = visRect.right - visRect.left;
        int h = visRect.bottom - visRect.top;
        if (w <= 0 || h <= 0) return null;

        var vs = System.Windows.Forms.SystemInformation.VirtualScreen;
        bool fullyOnScreen =
            visRect.left >= vs.Left &&
            visRect.top >= vs.Top &&
            visRect.right <= vs.Right &&
            visRect.bottom <= vs.Bottom;

        if (fullyOnScreen)
        {
            var fast = CaptureViaScreenBitBlt(visRect.left, visRect.top, w, h);
            if (fast != null) return fast;
        }

        return CaptureViaPrintWindow(hwnd, winRect, visRect);
    }

    static BitmapSource? CaptureViaScreenBitBlt(int left, int top, int w, int h)
    {
        IntPtr screenDc = IntPtr.Zero;
        IntPtr memDc = IntPtr.Zero;
        IntPtr hDib = IntPtr.Zero;
        IntPtr oldObj = IntPtr.Zero;
        try
        {
            screenDc = GetDC(IntPtr.Zero);
            if (screenDc == IntPtr.Zero) return null;
            memDc = CreateCompatibleDC(screenDc);
            if (memDc == IntPtr.Zero) return null;

            var bmi = new Native.BITMAPINFOHEADER
            {
                biSize = (uint)Marshal.SizeOf<Native.BITMAPINFOHEADER>(),
                biWidth = w,
                biHeight = -h, // top-down DIB -> direkt für WPF BitmapSource.Create ohne Flip!
                biPlanes = 1,
                biBitCount = 32,
                biCompression = BI_RGB
            };

            hDib = Native.CreateDIBSection(memDc, ref bmi, 0, out IntPtr bitsPtr, IntPtr.Zero, 0);
            if (hDib == IntPtr.Zero || bitsPtr == IntPtr.Zero) return null;

            oldObj = SelectObject(memDc, hDib);
            if (!BitBlt(memDc, 0, 0, w, h, screenDc, left, top, SRCCOPY))
                return null;

            int stride = w * 4;
            int totalBytes = stride * h;
            var src = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgr32, null, bitsPtr, totalBytes, stride);
            src.Freeze();
            return src;
        }
        catch { return null; }
        finally
        {
            if (oldObj != IntPtr.Zero && memDc != IntPtr.Zero) SelectObject(memDc, oldObj);
            if (hDib != IntPtr.Zero) Native.DeleteObject(hDib);
            if (memDc != IntPtr.Zero) DeleteDC(memDc);
            if (screenDc != IntPtr.Zero) ReleaseDC(IntPtr.Zero, screenDc);
        }
    }

    static BitmapSource? CaptureViaPrintWindow(IntPtr hwnd, Native.RECT winRect, Native.RECT visRect)
    {
        int ww = winRect.right - winRect.left;
        int wh = winRect.bottom - winRect.top;
        if (ww <= 0 || wh <= 0) return null;

        IntPtr screenDc = IntPtr.Zero;
        IntPtr memDc = IntPtr.Zero;
        IntPtr hDib = IntPtr.Zero;
        IntPtr oldObj = IntPtr.Zero;
        try
        {
            screenDc = GetDC(IntPtr.Zero);
            memDc = CreateCompatibleDC(screenDc);
            var bmi = new Native.BITMAPINFOHEADER
            {
                biSize = (uint)Marshal.SizeOf<Native.BITMAPINFOHEADER>(),
                biWidth = ww,
                biHeight = -wh,
                biPlanes = 1,
                biBitCount = 32,
                biCompression = BI_RGB
            };
            hDib = Native.CreateDIBSection(memDc, ref bmi, 0, out IntPtr bitsPtr, IntPtr.Zero, 0);
            if (hDib == IntPtr.Zero || bitsPtr == IntPtr.Zero) return null;
            oldObj = SelectObject(memDc, hDib);

            bool ok = PrintWindow(hwnd, memDc, PW_RENDERFULLCONTENT);
            if (!ok) ok = PrintWindow(hwnd, memDc, 0);
            if (!ok) return null;

            int stride = ww * 4;
            var full = BitmapSource.Create(ww, wh, 96, 96, PixelFormats.Bgr32, null, bitsPtr, stride * wh, stride);
            int cx = Math.Clamp(visRect.left - winRect.left, 0, Math.Max(0, ww - 1));
            int cy = Math.Clamp(visRect.top - winRect.top, 0, Math.Max(0, wh - 1));
            int cw = Math.Clamp(visRect.right - visRect.left, 1, ww - cx);
            int ch = Math.Clamp(visRect.bottom - visRect.top, 1, wh - cy);
            BitmapSource result = (cx == 0 && cy == 0 && cw == ww && ch == wh)
                ? full
                : new CroppedBitmap(full, new Int32Rect(cx, cy, cw, ch));
            result.Freeze();
            return result;
        }
        catch { return null; }
        finally
        {
            if (oldObj != IntPtr.Zero && memDc != IntPtr.Zero) SelectObject(memDc, oldObj);
            if (hDib != IntPtr.Zero) Native.DeleteObject(hDib);
            if (memDc != IntPtr.Zero) DeleteDC(memDc);
            if (screenDc != IntPtr.Zero) ReleaseDC(IntPtr.Zero, screenDc);
        }
    }

    static bool HideRealWindow(IntPtr hwnd)
    {
        try
        {
            int ex = Native.GetWindowLong(hwnd, GWL_EXSTYLE);
            bool hadLayered = (ex & WS_EX_LAYERED) != 0;
            uint key = 0, flags = LWA_ALPHA;
            byte alpha = 255;

            if (hadLayered)
            {
                if (!GetLayeredWindowAttributes(hwnd, out key, out alpha, out flags))
                    return false; // UpdateLayeredWindow-Fenster nicht anfassen
            }

            if (!SavedStates.ContainsKey(hwnd))
                SavedStates[hwnd] = new SavedWindowState(hadLayered, key, alpha, flags);

            if (!hadLayered)
                Native.SetWindowLong(hwnd, GWL_EXSTYLE, ex | WS_EX_LAYERED);

            if (!SetLayeredWindowAttributes(hwnd, 0, 1, LWA_ALPHA))
            {
                RestoreRealWindow(hwnd);
                return false;
            }
            return true;
        }
        catch
        {
            RestoreRealWindow(hwnd);
            return false;
        }
    }

    static void RestoreRealWindow(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return;
        bool hadSaved = SavedStates.Remove(hwnd, out var saved);
        if (!Native.IsWindow(hwnd)) return;
        try
        {
            if (hadSaved && saved.HadLayered)
            {
                SetLayeredWindowAttributes(hwnd, saved.ColorKey, saved.Alpha, saved.Flags == 0 ? LWA_ALPHA : saved.Flags);
            }
            else
            {
                SetLayeredWindowAttributes(hwnd, 0, 255, LWA_ALPHA);
                int ex = Native.GetWindowLong(hwnd, GWL_EXSTYLE);
                if ((ex & WS_EX_LAYERED) != 0)
                    Native.SetWindowLong(hwnd, GWL_EXSTYLE, ex & ~WS_EX_LAYERED);

                // KRITISCH: DWM-Rahmen & unsichtbare Resize-Kanten sofort neu berechnen lassen (ohne RDW_ERASE,
                // damit träge/GPU-Fenster nicht schwarz gelöscht werden!)
                Native.SetWindowPos(hwnd, IntPtr.Zero, 0, 0, 0, 0,
                    Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOZORDER | Native.SWP_NOACTIVATE | Native.SWP_FRAMECHANGED);
                RedrawWindow(hwnd, IntPtr.Zero, IntPtr.Zero, RDW_INVALIDATE | RDW_FRAME | RDW_ALLCHILDREN | RDW_UPDATENOW);
            }
        }
        catch { }
    }

    static void RestoreAllSavedWindows()
    {
        var keys = new List<IntPtr>(SavedStates.Keys);
        foreach (var h in keys)
            RestoreRealWindow(h);
        SavedStates.Clear();
    }

    static void HookRendering()
    {
        if (_renderHooked) return;
        _renderHooked = true;
        _lastRenderTicks = Stopwatch.GetTimestamp();
        AnimationEngine.Frame += OnRender;
    }

    static void UnhookRendering()
    {
        if (!_renderHooked) return;
        _renderHooked = false;
        AnimationEngine.Frame -= OnRender;
    }

    static void OnRender(object? sender, EventArgs e)
    {
        // Phase 1: Warten auf erste echte Positionsänderung bei unveränderter Fenstergröße (trennt Move 100 % von Resize!)
        if (_activeHwnd == IntPtr.Zero)
        {
            if (_pendingHwnd == IntPtr.Zero || !Native.IsWindow(_pendingHwnd))
            {
                _pendingHwnd = IntPtr.Zero;
                UnhookRendering();
                return;
            }
            if ((Native.GetAsyncKeyState(VK_LBUTTON) & 0x8000) == 0 || Native.IsZoomed(_pendingHwnd))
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
            int oldW = _pendingWinRect.right - _pendingWinRect.left;
            int oldH = _pendingWinRect.bottom - _pendingWinRect.top;
            int newW = r.right - r.left;
            int newH = r.bottom - r.top;

            if (newW != oldW || newH != oldH)
            {
                // Größenänderung statt Verschieben -> sofort abbrechen, niemals anfassen
                _pendingHwnd = IntPtr.Zero;
                UnhookRendering();
                return;
            }
            if (Math.Abs(r.left - _pendingWinRect.left) >= 3 || Math.Abs(r.top - _pendingWinRect.top) >= 3)
            {
                var h = _pendingHwnd;
                _pendingHwnd = IntPtr.Zero;
                if (!StartWobble(h, r)) UnhookRendering();
            }
            return;
        }

        // Phase 2: Aktive Feder-Masse-Simulation
        if (!Native.IsWindow(_activeHwnd) || Native.IsIconic(_activeHwnd) || Native.IsZoomed(_activeHwnd) || _overlay == null)
        {
            CancelAll(restoreWindow: true);
            return;
        }

        if (!Native.GetWindowRect(_activeHwnd, out var cur))
        {
            CancelAll(restoreWindow: true);
            return;
        }

        // Sobald Windows das Fenster während des Ziehens in der Größe ändert (z. B. Snap / Resize): sofort nativ freigeben!
        int curPxW = cur.right - cur.left;
        int curPxH = cur.bottom - cur.top;
        if (Math.Abs(curPxW - _startWinPxW) > 2 || Math.Abs(curPxH - _startWinPxH) > 2)
        {
            CancelAll(restoreWindow: true);
            return;
        }

        // Maustaste losgelassen -> Auspendeln starten
        if (!_settling && (Native.GetAsyncKeyState(VK_LBUTTON) & 0x8000) == 0)
        {
            _settling = true;
            _settleStartTicks = Stopwatch.GetTimestamp();
        }

        var (dpiX, dpiY) = _overlay.DpiScale;
        _targetX = (cur.left + _visOffsetLeftPx) / dpiX;
        _targetY = (cur.top + _visOffsetTopPx) / dpiY;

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

        _overlay.UpdateFrame(_targetX, _targetY, Px, Py);

        if (_settling)
        {
            double elapsedMs = (now - _settleStartTicks) * 1000.0 / Stopwatch.Frequency;
            if ((maxDisp < 0.85 && maxSpeed < 22.0) || elapsedMs > 260.0)
            {
                CancelAll(restoreWindow: true);
            }
        }
    }

    static (double MaxDisp, double MaxSpeed) StepSmoothGlide(double dt, double strength)
    {
        double k = (_settling ? 420.0 : 240.0) / Math.Sqrt(strength);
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

        double maxOff = PadDip - 16.0;
        _smoothX = Math.Clamp(_smoothX, _targetX - maxOff, _targetX + maxOff);
        _smoothY = Math.Clamp(_smoothY, _targetY - maxOff, _targetY + maxOff);

        double dx = _targetX - _smoothX;
        double dy = _targetY - _smoothY;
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
        double maxOffset = Math.Min(PadDip - 8.0, Math.Min(_winW, _winH) * (extraJelly ? 0.36 : 0.26));

        double baseNear = extraJelly ? 460.0 : 580.0;
        double baseFar = (extraJelly ? 78.0 : 128.0) / strength;
        double kNeighbor = extraJelly ? 155.0 : 210.0;
        double damp = extraJelly ? 11.8 : 17.2;
        if (_settling)
        {
            baseFar *= 2.1;
            damp *= 1.35;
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

                    double du = u - _grabU;
                    double dv = v - _grabV;
                    double dist = Math.Min(1.0, Math.Sqrt(du * du + dv * dv) / 1.15);
                    double kAnchor = baseNear + (baseFar - baseNear) * Math.Pow(dist, 0.72);

                    double fx = (restX - Px[idx]) * kAnchor;
                    double fy = (restY - Py[idx]) * kAnchor;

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
/// Klickdurchlässiges, kompaktes GPU-3D-Overlay (nur so groß wie das gezogene Fenster + Wobble-Puffer),
/// statt eines riesigen Vollbild-Layered-Windows -> drastisch weniger GPU/CPU-Transfer und butterweiche 60–240 FPS!
/// </summary>
internal sealed class WobblyOverlayWindow : Window
{
    const int DWMWA_CLOAK = 13;
    const uint MoveFlags = Native.SWP_NOSIZE | Native.SWP_NOACTIVATE | Native.SWP_NOOWNERZORDER;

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
    double _padDip = 128.0;
    double _boxW, _boxH;
    int _lastBoxPxX = int.MinValue, _lastBoxPxY = int.MinValue;
    bool _meshTopologyReady;
    int _meshGridN;

    public (double DpiX, double DpiY) DpiScale => (_dpiX, _dpiY);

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
        Width = 64;
        Height = 64;
        Left = -32000;
        Top = -32000;

        RenderOptions.SetBitmapScalingMode(_brush, BitmapScalingMode.LowQuality);
        RenderOptions.SetEdgeMode(_viewport, EdgeMode.Aliased);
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
            EnsureClickThroughStyles();
            Native.SetDwmAttributeInt(Native.Handle(this), DWMWA_CLOAK, 1);
            Native.ClearOwner(this);
        };
    }

    void EnsureClickThroughStyles()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;
        int ex = Native.GetWindowLong(hwnd, Native.GWL_EXSTYLE);
        int want = ex | Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE | Native.WS_EX_TRANSPARENT;
        if (want != ex)
            Native.SetWindowLong(hwnd, Native.GWL_EXSTYLE, want);
    }

    /// <summary>Erstellt HWND &amp; 3D-Renderpipeline unsichtbar im Leerlauf -> 0 ms Lag beim ersten Ziehen.</summary>
    public void Prewarm()
    {
        var helper = new WindowInteropHelper(this);
        if (helper.Handle == IntPtr.Zero) helper.EnsureHandle();
        EnsureClickThroughStyles();
        Native.SetDwmAttributeInt(helper.Handle, DWMWA_CLOAK, 1);
        RefreshDpi();
    }

    public (double DpiX, double DpiY) GetDpiScale()
    {
        RefreshDpi();
        return (_dpiX, _dpiY);
    }

    void RefreshDpi()
    {
        var vs = System.Windows.Forms.SystemInformation.VirtualScreen;
        double dipW = SystemParameters.VirtualScreenWidth;
        double dipH = SystemParameters.VirtualScreenHeight;
        _dpiX = dipW > 10 ? vs.Width / dipW : 1.0;
        _dpiY = dipH > 10 ? vs.Height / dipH : 1.0;
    }

    public void BeginMesh(BitmapSource bmp, double targetX, double targetY, double winW, double winH, double padDip, double[] px, double[] py, int gridN)
    {
        _padDip = padDip;
        _boxW = Math.Ceiling(winW + padDip * 2.0);
        _boxH = Math.Ceiling(winH + padDip * 2.0);
        _brush.ImageSource = bmp;

        double boxLeftDip = targetX - padDip;
        double boxTopDip = targetY - padDip;

        if (!_meshTopologyReady || _meshGridN != gridN)
        {
            _meshGridN = gridN;
            _meshTopologyReady = true;
            int stride = gridN + 1;
            var uvs = new PointCollection(stride * stride);
            var tris = new Int32Collection(gridN * gridN * 6);
            for (int iy = 0; iy <= gridN; iy++)
            {
                double v = (double)iy / gridN;
                for (int ix = 0; ix <= gridN; ix++)
                    uvs.Add(new Point((double)ix / gridN, v));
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
            uvs.Freeze();
            tris.Freeze();
            _mesh.TextureCoordinates = uvs;
            _mesh.TriangleIndices = tris;
        }

        _camera.Position = new Point3D(_boxW / 2.0, -_boxH / 2.0, 200);
        _camera.Width = _boxW;

        Left = boxLeftDip;
        Top = boxTopDip;
        Width = _boxW;
        Height = _boxH;
        _lastBoxPxX = (int)Math.Round(boxLeftDip * _dpiX);
        _lastBoxPxY = (int)Math.Round(boxTopDip * _dpiY);

        PushLocalPositions(boxLeftDip, boxTopDip, px, py);

        if (!IsVisible)
        {
            ShowActivated = false;
            Show();
        }
        EnsureClickThroughStyles();

        var hwnd = Native.Handle(this);
        if (hwnd != IntPtr.Zero)
        {
            int pxW = (int)Math.Round(_boxW * _dpiX);
            int pxH = (int)Math.Round(_boxH * _dpiY);
            Native.SetWindowPos(hwnd, Native.HWND_TOPMOST, _lastBoxPxX, _lastBoxPxY, pxW, pxH,
                Native.SWP_NOACTIVATE | Native.SWP_NOOWNERZORDER);
            Native.SetDwmAttributeInt(hwnd, DWMWA_CLOAK, 0);
        }
    }

    public void UpdateFrame(double targetX, double targetY, double[] px, double[] py)
    {
        double boxLeftDip = targetX - _padDip;
        double boxTopDip = targetY - _padDip;
        int pxX = (int)Math.Round(boxLeftDip * _dpiX);
        int pxY = (int)Math.Round(boxTopDip * _dpiY);

        if (pxX != _lastBoxPxX || pxY != _lastBoxPxY)
        {
            _lastBoxPxX = pxX;
            _lastBoxPxY = pxY;
            var hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd != IntPtr.Zero)
                Native.SetWindowPos(hwnd, Native.HWND_TOPMOST, pxX, pxY, 0, 0, MoveFlags);
        }

        // Tatsächliche gerundete Box-Position für pixelgenaue lokale Mesh-Koordinaten verwenden (0 Jitter!)
        double actualBoxLeftDip = pxX / _dpiX;
        double actualBoxTopDip = pxY / _dpiY;
        PushLocalPositions(actualBoxLeftDip, actualBoxTopDip, px, py);
    }

    void PushLocalPositions(double boxLeftDip, double boxTopDip, double[] px, double[] py)
    {
        // Ein einziger Batched-Swap statt N einzelner CollectionChanged-Events pro Frame!
        var next = new Point3DCollection(px.Length);
        for (int i = 0; i < px.Length; i++)
            next.Add(new Point3D(px[i] - boxLeftDip, -(py[i] - boxTopDip), 0));
        next.Freeze();
        _mesh.Positions = next;
    }

    public void HideOverlay()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd != IntPtr.Zero)
            Native.SetDwmAttributeInt(hwnd, DWMWA_CLOAK, 1);
        if (IsVisible) Hide();
        _brush.ImageSource = null;
        _lastBoxPxX = _lastBoxPxY = int.MinValue;
    }
}
