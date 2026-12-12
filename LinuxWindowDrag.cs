using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Media;
using WF = System.Windows.Forms;

namespace FancyEngine;

/// <summary>
/// Linux-Fensterziehen (wie KDE Plasma, GNOME, Hyprland &amp; Xfce):
/// Modifier + Linksklick überall im Fenster = Fenster frei verschieben (inkl. automatischem Ent-Maximieren),
/// Modifier + Rechtsklick überall im Fenster = Fenstergröße direkt an der nächsten Ecke/Kante ändern,
/// optional mit sanfter KDE-Transparenz während des Ziehens.
/// Der Low-Level-Maus-Hook blockiert niemals – das eigentliche Verschieben läuft VSync-synchronisiert.
/// </summary>
public static class LinuxWindowDragEngine
{
    const int VK_CONTROL = 0x11, VK_MENU = 0x12, VK_LWIN = 0x5B, VK_RWIN = 0x5C;
    const int SW_RESTORE = 9;
    const uint LWA_ALPHA = 0x2;
    const uint MoveFlags = Native.SWP_NOSIZE | Native.SWP_NOZORDER | Native.SWP_NOACTIVATE | Native.SWP_ASYNCWINDOWPOS;
    const uint ResizeFlags = Native.SWP_NOZORDER | Native.SWP_NOACTIVATE | Native.SWP_ASYNCWINDOWPOS;

    const uint RDW_INVALIDATE = 0x0001;
    const uint RDW_ALLCHILDREN = 0x0080;
    const uint RDW_UPDATENOW = 0x0100;
    const uint RDW_FRAME = 0x0400;

    static readonly HashSet<string> ExcludedClasses = new(StringComparer.OrdinalIgnoreCase)
    {
        "Progman", "WorkerW", "Shell_TrayWnd", "Shell_SecondaryTrayWnd",
        "NotifyIconOverflowWindow", "TaskListThumbnailWnd", "Xaml_WindowedPopupClass",
        "TopLevelWindowForOverflowXamlIsland", "MultitaskingViewFrame", "LivePreview",
        "Windows.UI.Core.CoreWindow", "ForegroundStaging",
        "UnitySplashWindow", "UnitySplashBack", "SplashScreen"
    };

    [DllImport("user32.dll")] static extern IntPtr WindowFromPoint(Native.POINT pt);
    [DllImport("user32.dll")] static extern IntPtr GetAncestor(IntPtr hWnd, uint flags);
    [DllImport("user32.dll")] static extern bool RedrawWindow(IntPtr hwnd, IntPtr lprcUpdate, IntPtr hrgnUpdate, uint flags);
    [DllImport("user32.dll")] static extern bool IsHungAppWindow(IntPtr hwnd);

    enum DragMode { None, Move, Resize }

    static Native.LowLevelMouseProc? _proc;
    static IntPtr _hook;
    static bool _on;
    static bool _renderingHooked;

    // Aktiver Drag-Zustand (vom Maus-Hook beschrieben, im Render-Tick angewendet)
    static DragMode _mode;
    static IntPtr _hwnd;
    static int _startMouseX, _startMouseY;
    static int _curMouseX, _curMouseY;
    static int _origLeft, _origTop, _origWidth, _origHeight;
    static int _resizeDirX, _resizeDirY; // -1 = links/oben, 0 = Mitte, +1 = rechts/unten
    static bool _dirty;
    static bool _addedLayered;
    static IntPtr _translucentHwnd;
    static HashSet<uint> _ownPids = new();
    static long _ownPidsTicks;

    public static void Apply()
    {
        var s = Config.Current;
        if (!s.LinuxDragEnabled || Preview.Active)
        {
            Stop();
            return;
        }
        if (_on) return;
        _on = true;
        _proc ??= MouseHookCallback;
        _hook = Native.SetWindowsHookEx(Native.WH_MOUSE_LL, _proc, Native.GetModuleHandle(null), 0);
        if (_hook == IntPtr.Zero) _on = false;
    }

    public static void Stop()
    {
        _on = false;
        EndDrag(restoreOnly: true);
        if (_hook != IntPtr.Zero)
        {
            Native.UnhookWindowsHookEx(_hook);
            _hook = IntPtr.Zero;
        }
        StopRendering();
    }

    static bool IsDown(int vk) => (Native.GetAsyncKeyState(vk) & 0x8000) != 0;

    static bool IsModifierPressed()
    {
        var mod = (Config.Current.LinuxDragModifier ?? "alt").Trim().ToLowerInvariant();
        return mod switch
        {
            "ctrl-alt" => IsDown(VK_CONTROL) && IsDown(VK_MENU),
            "win" => IsDown(VK_LWIN) || IsDown(VK_RWIN),
            _ => IsDown(VK_MENU) && !IsDown(VK_CONTROL)
        };
    }

    static IntPtr MouseHookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0 && _on && !App.Current.IsCovered)
        {
            int msg = (int)wParam;
            var info = Marshal.PtrToStructure<Native.MSLLHOOKSTRUCT>(lParam);

            if (msg == Native.WM_LBUTTONDOWN && _mode == DragMode.None && IsModifierPressed())
            {
                if (TryBeginDrag(info.pt, DragMode.Move))
                    return new IntPtr(1); // Klick schlucken, damit die App darunter nichts auslöst
            }
            else if (msg == Native.WM_RBUTTONDOWN && _mode == DragMode.None &&
                     Config.Current.LinuxDragRightResize && IsModifierPressed())
            {
                if (TryBeginDrag(info.pt, DragMode.Resize))
                    return new IntPtr(1); // Rechtsklick schlucken (kein Kontextmenü)
            }
            else if (msg == Native.WM_MOUSEMOVE && _mode != DragMode.None)
            {
                _curMouseX = info.pt.x;
                _curMouseY = info.pt.y;
                _dirty = true;
            }
            else if (msg == Native.WM_LBUTTONUP && _mode == DragMode.Move)
            {
                EndDrag(restoreOnly: false);
                return new IntPtr(1);
            }
            else if (msg == Native.WM_RBUTTONUP && _mode == DragMode.Resize)
            {
                EndDrag(restoreOnly: false);
                return new IntPtr(1);
            }
        }
        return Native.CallNextHookEx(_hook, nCode, wParam, lParam);
    }

    static bool TryBeginDrag(Native.POINT pt, DragMode mode)
    {
        var under = WindowFromPoint(pt);
        if (under == IntPtr.Zero) return false;
        var root = GetAncestor(under, 2 /* GA_ROOT */);
        if (root == IntPtr.Zero || !Native.IsWindow(root) || !Native.IsWindowVisible(root)) return false;

        if (!IsDraggableWindow(root, mode == DragMode.Resize, out var rect))
            return false;

        // Maximiertes Fenster beim Verschieben automatisch ent-maximieren (wie in KDE/GNOME)
        if (Native.IsZoomed(root))
        {
            if (mode == DragMode.Resize) return false;
            int oldW = Math.Max(1, rect.right - rect.left);
            double relX = Math.Clamp((double)(pt.x - rect.left) / oldW, 0.1, 0.9);
            Native.ShowWindow(root, SW_RESTORE);
            if (!Native.GetWindowRect(root, out rect)) return false;
            int newW = Math.Max(200, rect.right - rect.left);
            int newLeft = (int)Math.Round(pt.x - newW * relX);
            int newTop = Math.Max(WF.Screen.FromPoint(new System.Drawing.Point(pt.x, pt.y)).WorkingArea.Top, pt.y - 24);
            Native.SetWindowPos(root, IntPtr.Zero, newLeft, newTop, 0, 0, MoveFlags);
            rect.left = newLeft;
            rect.top = newTop;
            rect.right = newLeft + newW;
        }

        _hwnd = root;
        _mode = mode;
        _startMouseX = _curMouseX = pt.x;
        _startMouseY = _curMouseY = pt.y;
        _origLeft = rect.left;
        _origTop = rect.top;
        _origWidth = Math.Max(160, rect.right - rect.left);
        _origHeight = Math.Max(100, rect.bottom - rect.top);

        if (mode == DragMode.Resize)
        {
            // 3×3-Quadranten wie KDE/Hyprland: nächste Ecke oder Kante greifen
            double rx = (double)(pt.x - _origLeft) / _origWidth;
            double ry = (double)(pt.y - _origTop) / _origHeight;
            _resizeDirX = rx < 0.33 ? -1 : rx > 0.67 ? 1 : 0;
            _resizeDirY = ry < 0.33 ? -1 : ry > 0.67 ? 1 : 0;
            if (_resizeDirX == 0 && _resizeDirY == 0)
            {
                // Mitte angeklickt -> Standard: rechts unten skalieren
                _resizeDirX = 1;
                _resizeDirY = 1;
            }
        }

        _dirty = false;
        Application.Current?.Dispatcher.BeginInvoke(() =>
        {
            if (_hwnd == root && _mode != DragMode.None)
            {
                if (_mode == DragMode.Move && Config.Current.WobblyWindowsEnabled)
                    WobblyWindowEngine.BeginExternalDrag(root);
                else
                    ApplyDragTranslucency(root);
                EnsureRendering();
            }
        });
        return true;
    }

    static bool IsDraggableWindow(IntPtr hwnd, bool needResizable, out Native.RECT rect)
    {
        rect = default;
        var cls = GetClassName(hwnd);
        if (ExcludedClasses.Contains(cls) ||
            cls.Contains("Splash", StringComparison.OrdinalIgnoreCase) ||
            cls.Contains("Loading", StringComparison.OrdinalIgnoreCase))
            return false;
        if (IsHungAppWindow(hwnd)) return false;

        int style = Native.GetWindowLong(hwnd, Native.GWL_STYLE);
        if ((style & Native.WS_CHILD) != 0) return false;
        if ((style & Native.WS_POPUP) != 0 && (style & Native.WS_CAPTION) == 0) return false;
        if (needResizable && (style & Native.WS_THICKFRAME) == 0) return false;

        // Eigene Desktop-Widgets / Wallpaper niemals per Linux-Drag verschieben (dafür gibt es den Anordnen-Modus)
        long now = Environment.TickCount64;
        if (now - _ownPidsTicks > 4000 || _ownPids.Count == 0)
        {
            _ownPidsTicks = now;
            _ownPids = Native.GetOwnProcessTreePids();
        }
        Native.GetWindowThreadProcessId(hwnd, out uint pid);
        if (pid == 0) return false;
        if (_ownPids.Contains(pid))
        {
            int ex = Native.GetWindowLong(hwnd, Native.GWL_EXSTYLE);
            // Nur normale FancyEngine-Fenster (z. B. Einstellungen), keine Tool/NoActivate-Widgets
            if ((ex & Native.WS_EX_NOACTIVATE) != 0 || (ex & Native.WS_EX_TOOLWINDOW) != 0) return false;
        }

        if (!Native.GetWindowRect(hwnd, out rect)) return false;
        int w = rect.right - rect.left;
        int h = rect.bottom - rect.top;
        if (w < 120 || h < 80) return false;

        // Exklusive Vollbild-Spiele / Vollbild-Videos schützen
        if (Config.Current.LinuxDragIgnoreFullscreen && !Native.IsZoomed(hwnd))
        {
            var mon = WF.Screen.FromHandle(hwnd).Bounds;
            bool coversAll = rect.left <= mon.Left && rect.top <= mon.Top &&
                             rect.right >= mon.Right && rect.bottom >= mon.Bottom;
            bool borderless = (style & Native.WS_CAPTION) == 0;
            if (coversAll && borderless) return false;
        }

        return true;
    }

    static void ApplyDragTranslucency(IntPtr hwnd)
    {
        RestoreDragTranslucency();
        double op = Math.Clamp(Config.Current.LinuxDragOpacity, 0.45, 1.0);
        if (op >= 0.99 || !Native.IsWindow(hwnd)) return;

        // Unity-/GPU-/Lade-/Splash-Fenster niemals per WS_EX_LAYERED halbtransparent schalten (führt zu schwarzem Fenster!)
        if (!WobblyWindowEngine.IsLayeredSafe(hwnd)) return;

        int ex = Native.GetWindowLong(hwnd, Native.GWL_EXSTYLE);
        // Bereits transparente/layered Fenster nicht anfassen (z. B. WPF AllowsTransparency)
        if ((ex & Native.WS_EX_LAYERED) != 0) return;

        Native.SetWindowLong(hwnd, Native.GWL_EXSTYLE, ex | Native.WS_EX_LAYERED);
        Native.SetLayeredWindowAttributes(hwnd, 0, (byte)Math.Round(op * 255), LWA_ALPHA);
        _addedLayered = true;
        _translucentHwnd = hwnd;
    }

    static void RestoreDragTranslucency()
    {
        var h = _translucentHwnd;
        bool added = _addedLayered;
        _translucentHwnd = IntPtr.Zero;
        _addedLayered = false;
        if (h == IntPtr.Zero || !Native.IsWindow(h)) return;
        try
        {
            Native.SetLayeredWindowAttributes(h, 0, 255, LWA_ALPHA);
            if (added)
            {
                int ex = Native.GetWindowLong(h, Native.GWL_EXSTYLE);
                Native.SetWindowLong(h, Native.GWL_EXSTYLE, ex & ~Native.WS_EX_LAYERED);
                Native.SetWindowPos(h, IntPtr.Zero, 0, 0, 0, 0,
                    Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOZORDER | Native.SWP_NOACTIVATE | Native.SWP_FRAMECHANGED);
                RedrawWindow(h, IntPtr.Zero, IntPtr.Zero, RDW_INVALIDATE | RDW_FRAME | RDW_ALLCHILDREN | RDW_UPDATENOW);
            }
        }
        catch { }
    }

    static void EndDrag(bool restoreOnly)
    {
        _mode = DragMode.None;
        _hwnd = IntPtr.Zero;
        _dirty = false;
        if (restoreOnly)
        {
            RestoreDragTranslucency();
            WobblyWindowEngine.EndExternalDrag();
            StopRendering();
        }
        else
        {
            Application.Current?.Dispatcher.BeginInvoke(() =>
            {
                RestoreDragTranslucency();
                WobblyWindowEngine.EndExternalDrag();
                StopRendering();
            });
        }
    }

    static void EnsureRendering()
    {
        if (_renderingHooked) return;
        _renderingHooked = true;
        CompositionTarget.Rendering += OnRenderFrame;
    }

    static void StopRendering()
    {
        if (!_renderingHooked) return;
        _renderingHooked = false;
        CompositionTarget.Rendering -= OnRenderFrame;
    }

    static void OnRenderFrame(object? sender, EventArgs e)
    {
        if (_mode == DragMode.None || _hwnd == IntPtr.Zero)
        {
            RestoreDragTranslucency();
            StopRendering();
            return;
        }
        if (!Native.IsWindow(_hwnd))
        {
            EndDrag(restoreOnly: true);
            return;
        }
        if (!_dirty) return;
        _dirty = false;

        int dx = _curMouseX - _startMouseX;
        int dy = _curMouseY - _startMouseY;

        if (_mode == DragMode.Move)
        {
            Native.SetWindowPos(_hwnd, IntPtr.Zero, _origLeft + dx, _origTop + dy, 0, 0, MoveFlags);
        }
        else if (_mode == DragMode.Resize)
        {
            const int minW = 240, minH = 140;
            int left = _origLeft, top = _origTop, width = _origWidth, height = _origHeight;

            if (_resizeDirX < 0)
            {
                int newW = Math.Max(minW, _origWidth - dx);
                left = _origLeft + (_origWidth - newW);
                width = newW;
            }
            else if (_resizeDirX > 0)
            {
                width = Math.Max(minW, _origWidth + dx);
            }

            if (_resizeDirY < 0)
            {
                int newH = Math.Max(minH, _origHeight - dy);
                top = _origTop + (_origHeight - newH);
                height = newH;
            }
            else if (_resizeDirY > 0)
            {
                height = Math.Max(minH, _origHeight + dy);
            }

            Native.SetWindowPos(_hwnd, IntPtr.Zero, left, top, width, height, ResizeFlags);
        }
    }

    static string GetClassName(IntPtr hwnd)
    {
        var sb = new StringBuilder(128);
        return Native.GetClassName(hwnd, sb, sb.Capacity) > 0 ? sb.ToString() : "";
    }
}
