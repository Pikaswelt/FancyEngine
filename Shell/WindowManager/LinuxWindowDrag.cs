using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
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

    enum DragMode { Move, Resize }

    static volatile bool _on;
    static bool _renderingHooked;

    /// <summary>Laufender Drag. Entsteht fertig auf dem Hook-Thread und ändert sich nie: der Render-Tick sieht nie halbe Werte.</summary>
    /// <param name="DirX">-1 = links, 0 = Mitte, +1 = rechts</param>
    /// <param name="DirY">-1 = oben, 0 = Mitte, +1 = unten</param>
    sealed record Drag(DragMode Mode, IntPtr Hwnd, int MouseX, int MouseY, int Left, int Top, int Width, int Height, int DirX, int DirY);

    static volatile Drag? _drag;
    static long _mousePos; // x und y in einem Wert, vom Hook-Thread beschrieben
    static volatile bool _dirty;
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
        InputHooks.AddMouse(OnMouse);
    }

    public static void Stop()
    {
        _on = false;
        InputHooks.RemoveMouse(OnMouse);
        _drag = null;
        FinishDrag();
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

    static bool OnMouse(int msg, in Native.MSLLHOOKSTRUCT info)
    {
        if (!_on || App.Current.IsCovered) return false;
        var drag = _drag;
        switch (msg)
        {
            // Klick schlucken, damit die App darunter nichts auslöst (rechts: kein Kontextmenü)
            case Native.WM_LBUTTONDOWN when drag == null && IsModifierPressed():
                return TryBeginDrag(info.pt, DragMode.Move);
            case Native.WM_RBUTTONDOWN when drag == null && Config.Current.LinuxDragRightResize && IsModifierPressed():
                return TryBeginDrag(info.pt, DragMode.Resize);
            case Native.WM_MOUSEMOVE when drag != null:
                Volatile.Write(ref _mousePos, Pack(info.pt));
                _dirty = true;
                return false;
            case Native.WM_LBUTTONUP when drag?.Mode == DragMode.Move:
            case Native.WM_RBUTTONUP when drag?.Mode == DragMode.Resize:
                _drag = null;
                Application.Current?.Dispatcher.BeginInvoke(FinishDrag);
                return true;
            default:
                return false;
        }
    }

    static long Pack(Native.POINT pt) => ((long)pt.x << 32) | (uint)pt.y;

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

        int width = Math.Max(160, rect.right - rect.left);
        int height = Math.Max(100, rect.bottom - rect.top);
        int dirX = 0, dirY = 0;
        if (mode == DragMode.Resize)
        {
            // 3×3-Quadranten wie KDE/Hyprland: nächste Ecke oder Kante greifen
            double rx = (double)(pt.x - rect.left) / width;
            double ry = (double)(pt.y - rect.top) / height;
            dirX = rx < 0.33 ? -1 : rx > 0.67 ? 1 : 0;
            dirY = ry < 0.33 ? -1 : ry > 0.67 ? 1 : 0;
            if (dirX == 0 && dirY == 0) dirX = dirY = 1; // Mitte angeklickt -> Standard: rechts unten skalieren
        }

        var drag = new Drag(mode, root, pt.x, pt.y, rect.left, rect.top, width, height, dirX, dirY);
        Volatile.Write(ref _mousePos, Pack(pt));
        _dirty = false;
        _drag = drag;
        Application.Current?.Dispatcher.BeginInvoke(() =>
        {
            if (_drag == drag)
            {
                if (mode == DragMode.Move && Config.Current.WobblyWindowsEnabled)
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

    /// <summary>Räumt nach dem Loslassen auf (UI-Thread).</summary>
    static void FinishDrag()
    {
        RestoreDragTranslucency();
        WobblyWindowEngine.EndExternalDrag();
        StopRendering();
    }

    static void EnsureRendering()
    {
        if (_renderingHooked) return;
        _renderingHooked = true;
        AnimationEngine.Frame += OnRenderFrame;
    }

    static void StopRendering()
    {
        if (!_renderingHooked) return;
        _renderingHooked = false;
        AnimationEngine.Frame -= OnRenderFrame;
    }

    static void OnRenderFrame(object? sender, EventArgs e)
    {
        var drag = _drag;
        if (drag == null)
        {
            RestoreDragTranslucency();
            StopRendering();
            return;
        }
        if (!Native.IsWindow(drag.Hwnd))
        {
            Interlocked.CompareExchange(ref _drag, null, drag);
            FinishDrag();
            return;
        }
        if (!_dirty) return;
        _dirty = false;

        long mouse = Volatile.Read(ref _mousePos);
        int dx = (int)(mouse >> 32) - drag.MouseX;
        int dy = (int)mouse - drag.MouseY;

        if (drag.Mode == DragMode.Move)
        {
            Native.SetWindowPos(drag.Hwnd, IntPtr.Zero, drag.Left + dx, drag.Top + dy, 0, 0, MoveFlags);
        }
        else
        {
            const int minW = 240, minH = 140;
            int left = drag.Left, top = drag.Top, width = drag.Width, height = drag.Height;

            if (drag.DirX < 0)
            {
                width = Math.Max(minW, drag.Width - dx);
                left = drag.Left + (drag.Width - width);
            }
            else if (drag.DirX > 0)
            {
                width = Math.Max(minW, drag.Width + dx);
            }

            if (drag.DirY < 0)
            {
                height = Math.Max(minH, drag.Height - dy);
                top = drag.Top + (drag.Height - height);
            }
            else if (drag.DirY > 0)
            {
                height = Math.Max(minH, drag.Height + dy);
            }

            Native.SetWindowPos(drag.Hwnd, IntPtr.Zero, left, top, width, height, ResizeFlags);
        }
    }

    static string GetClassName(IntPtr hwnd)
    {
        var sb = new StringBuilder(128);
        return Native.GetClassName(hwnd, sb, sb.Capacity) > 0 ? sb.ToString() : "";
    }
}
