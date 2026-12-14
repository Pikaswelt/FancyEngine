using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;
using WF = System.Windows.Forms;

namespace FancyEngine;

/// <summary>
/// Steuert die Intro-Swipe-Animation beim Öffnen und Wiederherstellen von Fenstern –
/// sowohl für FancyEngine-eigene Fenster als auch optional für alle Windows-Programmfenster
/// inklusive maximierter/Vollbild- und Bild-in-Bild-Fenster (VSync-synchronisiert mit 60–240 Hz).
/// </summary>
public static class WindowSwipeEngine
{
    const uint EVENT_OBJECT_DESTROY = 0x8001;
    const uint EVENT_OBJECT_SHOW = 0x8002;
    const uint EVENT_OBJECT_HIDE = 0x8003;
    const uint EVENT_SYSTEM_MINIMIZEEND = 0x0017;
    const int DWMWA_CLOAKED = 14;
    const int VK_LBUTTON = 0x01;
    const uint SlideFlags = Native.SWP_NOSIZE | Native.SWP_NOZORDER | Native.SWP_NOACTIVATE | Native.SWP_NOOWNERZORDER | Native.SWP_NOSENDCHANGING;

    static readonly HashSet<string> ExcludedClasses = new(StringComparer.OrdinalIgnoreCase)
    {
        "Progman", "WorkerW", "Shell_TrayWnd", "Shell_SecondaryTrayWnd",
        "NotifyIconOverflowWindow", "TaskListThumbnailWnd", "TaskListOverlayWnd", "MultitaskingViewFrame",
        "Xaml_WindowedPopupClass", "TopLevelWindowForOverflowXamlIsland", "XamlExplorerHostIslandWindow",
        "LivePreview", "ThumbnailDeviceHelperWnd", "Shell_InputSwitchTopLevelWindow", "Shell_Dim",
        "Windows.UI.Composition.DesktopWindowContentBridge", "NativeHWNDHost", "EdgeUiInputTopWndClass",
        "ForegroundStaging", "SysShadow", "tooltips_class32", "#32768",
        "ComboLBox", "DropDown", "IME", "MSCTFIME UI", "Windows.UI.Core.CoreWindow",
        "MozillaDropShadowWindowClass", "#32770",
        "UnitySplashWindow", "UnitySplashBack", "UnityContainerWndClass",
        "UnityGUIViewWndClass", "UnityWndClass", "UnrealWindow",
        "GHOST_WindowClass", "SplashScreen"
    };

    static readonly HashSet<string> TaskbarPreviewClasses = new(StringComparer.OrdinalIgnoreCase)
    {
        "Shell_TrayWnd", "Shell_SecondaryTrayWnd", "TaskListThumbnailWnd", "TaskListOverlayWnd",
        "Xaml_WindowedPopupClass", "TopLevelWindowForOverflowXamlIsland", "LivePreview",
        "ThumbnailDeviceHelperWnd", "NotifyIconOverflowWindow"
    };

    static readonly HashSet<string> ExcludedProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "FancyEngine", "SearchHost", "StartMenuExperienceHost", "ShellExperienceHost",
        "LockApp", "TextInputHost", "ScreenClippingHost", "dwm", "ShellHost",
        "Unity", "Unity Hub", "UnityBugReporter", "UnityCrashHandler64",
        "UnrealEditor", "UE4Editor", "UE5Editor", "blender", "godot"
    };

    static readonly string[] CardinalDirections = ["left", "right", "top", "bottom"];

    [DllImport("user32.dll")] static extern IntPtr GetAncestor(IntPtr hWnd, uint flags);
    [DllImport("user32.dll")] static extern IntPtr WindowFromPoint(Native.POINT pt);
    [DllImport("user32.dll")] static extern bool IsHungAppWindow(IntPtr hwnd);

    sealed class ExternalAnim
    {
        public long StartTicks;
        public double DurationMs;
        public int StartX, StartY, TargetX, TargetY, LastX, LastY;
        public string Easing = "smooth";
    }

    static readonly Dictionary<IntPtr, ExternalAnim> ActiveAnims = new();
    static readonly HashSet<IntPtr> KnownVisible = new();
    static readonly Dictionary<IntPtr, long> RecentAnimTicks = new();
    static readonly List<IntPtr> Hooks = new();
    static Native.WinEventProc? _proc;
    static bool _on;
    static bool _renderingHooked;
    static HashSet<uint> _ownPids = new();
    static long _ownPidsTicks;

    public static void Apply()
    {
        var s = Config.Current;
        if (PerformanceManager.ReduceMotion || !s.WindowSwipeExternalEnabled || Preview.Active)
        {
            Stop();
            return;
        }

        if (_on) return;
        _on = true;
        RefreshOwnPids();
        SeedVisibleWindows();

        if (_proc == null)
        {
            _proc = OnWinEvent;
            const uint flags = Native.WINEVENT_OUTOFCONTEXT | Native.WINEVENT_SKIPOWNPROCESS;
            Hooks.Add(Native.SetWinEventHook(EVENT_SYSTEM_MINIMIZEEND, EVENT_SYSTEM_MINIMIZEEND, IntPtr.Zero, _proc, 0, 0, flags));
            Hooks.Add(Native.SetWinEventHook(EVENT_OBJECT_DESTROY, EVENT_OBJECT_HIDE, IntPtr.Zero, _proc, 0, 0, flags));
        }
    }

    public static void Stop()
    {
        foreach (var h in Hooks)
            if (h != IntPtr.Zero) Native.UnhookWinEvent(h);
        Hooks.Clear();
        _proc = null;
        _on = false;

        foreach (var (hwnd, anim) in ActiveAnims.ToArray())
        {
            if (Native.IsWindow(hwnd))
                Native.SetWindowPos(hwnd, IntPtr.Zero, anim.TargetX, anim.TargetY, 0, 0, SlideFlags);
        }
        ActiveAnims.Clear();
        KnownVisible.Clear();
        RecentAnimTicks.Clear();
        StopRendering();
    }

    /// <summary>Animiert ein eigenes FancyEngine-WPF-Fenster entsprechend der Intro-Swipe-Einstellungen.</summary>
    public static void AnimateWpf(Window w, bool centerOnWorkArea = false)
    {
        var s = Config.Current;
        var wa = SystemParameters.WorkArea;
        double width = w.ActualWidth > 40 ? w.ActualWidth : (double.IsNaN(w.Width) ? 600 : w.Width);
        double height = w.ActualHeight > 40 ? w.ActualHeight : (double.IsNaN(w.Height) ? 500 : w.Height);

        double targetX = centerOnWorkArea ? wa.Left + Math.Max(0, (wa.Width - width) / 2) : w.Left;
        double targetY = centerOnWorkArea ? wa.Top + Math.Max(0, (wa.Height - height) / 2) : w.Top;
        if (double.IsNaN(targetX)) targetX = wa.Left + Math.Max(0, (wa.Width - width) / 2);
        if (double.IsNaN(targetY)) targetY = wa.Top + Math.Max(0, (wa.Height - height) / 2);

        w.BeginAnimation(Window.LeftProperty, null);
        w.BeginAnimation(Window.TopProperty, null);
        w.BeginAnimation(UIElement.OpacityProperty, null);

        if (PerformanceManager.ReduceMotion || !s.WindowSwipeOwnEnabled)
        {
            w.Left = targetX;
            w.Top = targetY;
            w.Opacity = 1;
            return;
        }

        string dir = ResolveDirection(s.WindowSwipeDirection);
        double distPct = Math.Clamp(s.WindowSwipeDistancePercent, 10, 100) / 100.0;
        double dx = dir switch
        {
            "left" => -Math.Max(140, wa.Width * distPct),
            "right" => Math.Max(140, wa.Width * distPct),
            _ => 0
        };
        double dy = dir switch
        {
            "top" => -Math.Max(120, wa.Height * distPct),
            "bottom" => Math.Max(120, wa.Height * distPct),
            _ => 0
        };

        double startX = targetX + dx;
        double startY = targetY + dy;
        double durMs = Math.Clamp(s.WindowSwipeDurationMs, 120, 1500);
        IEasingFunction? ease = BuildWpfEasing(s.WindowSwipeEasing);

        w.Left = startX;
        w.Top = startY;
        w.Opacity = s.WindowSwipeFade ? 0 : 1;

        if (Math.Abs(dx) > 0.5)
        {
            var animX = new DoubleAnimation(startX, targetX, TimeSpan.FromMilliseconds(durMs)) { EasingFunction = ease };
            Timeline.SetDesiredFrameRate(animX, 120);
            animX.Completed += (_, _) => { w.BeginAnimation(Window.LeftProperty, null); w.Left = targetX; };
            w.BeginAnimation(Window.LeftProperty, animX);
        }
        if (Math.Abs(dy) > 0.5)
        {
            var animY = new DoubleAnimation(startY, targetY, TimeSpan.FromMilliseconds(durMs)) { EasingFunction = ease };
            Timeline.SetDesiredFrameRate(animY, 120);
            animY.Completed += (_, _) => { w.BeginAnimation(Window.TopProperty, null); w.Top = targetY; };
            w.BeginAnimation(Window.TopProperty, animY);
        }
        if (s.WindowSwipeFade)
        {
            var fadeMs = Math.Max(90, durMs * 0.68);
            var fade = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(fadeMs)) { EasingFunction = ease };
            Timeline.SetDesiredFrameRate(fade, 120);
            fade.Completed += (_, _) => { w.BeginAnimation(UIElement.OpacityProperty, null); w.Opacity = 1; };
            w.BeginAnimation(UIElement.OpacityProperty, fade);
        }
    }

    static string ResolveDirection(string? dir)
    {
        var d = (dir ?? "left").Trim().ToLowerInvariant();
        if (d == "random") return CardinalDirections[Random.Shared.Next(CardinalDirections.Length)];
        return d is "left" or "right" or "top" or "bottom" ? d : "left";
    }

    static IEasingFunction? BuildWpfEasing(string? style) => (style ?? "smooth").ToLowerInvariant() switch
    {
        "linear" => null,
        "snappy" => new QuarticEase { EasingMode = EasingMode.EaseOut },
        "bounce" => new BackEase { Amplitude = 0.28, EasingMode = EasingMode.EaseOut },
        _ => new CubicEase { EasingMode = EasingMode.EaseOut }
    };

    static double EvalEase(string style, double t) => style switch
    {
        "linear" => t,
        "snappy" => 1.0 - Math.Pow(1.0 - t, 4),
        "bounce" => EvalBackOut(t, 1.35),
        _ => 1.0 - Math.Pow(1.0 - t, 3)
    };

    static double EvalBackOut(double t, double s)
    {
        double p = t - 1.0;
        return p * p * ((s + 1.0) * p + s) + 1.0;
    }

    static void RefreshOwnPids()
    {
        long now = Stopwatch.GetTimestamp();
        if (now - _ownPidsTicks < Stopwatch.Frequency * 5 && _ownPids.Count > 0) return;
        _ownPidsTicks = now;
        _ownPids = Native.GetOwnProcessTreePids();
    }

    static void SeedVisibleWindows()
    {
        KnownVisible.Clear();
        Native.EnumWindows((h, _) =>
        {
            if (Native.IsWindowVisible(h)) KnownVisible.Add(h);
            return true;
        }, IntPtr.Zero);
    }

    static void OnWinEvent(IntPtr hook, uint evt, IntPtr hwnd, int idObject, int idChild, uint thread, uint time)
    {
        try
        {
            if (!_on || idObject != 0 || idChild != 0 || hwnd == IntPtr.Zero) return;

            if (evt is EVENT_OBJECT_HIDE or EVENT_OBJECT_DESTROY)
            {
                KnownVisible.Remove(hwnd);
                ActiveAnims.Remove(hwnd);
                if (ActiveAnims.Count == 0) StopRendering();
                return;
            }

            if (!Config.Current.WindowSwipeExternalEnabled || Preview.Active || App.Current.IsCovered) return;
            if (!Native.IsWindow(hwnd) || !Native.IsWindowVisible(hwnd)) return;

            bool isRestore = evt == EVENT_SYSTEM_MINIMIZEEND;
            if (!isRestore && KnownVisible.Contains(hwnd)) return;
            KnownVisible.Add(hwnd);

            // Niemals beim Überfahren der Taskleisten-Tab-Vorschau / Aero Peek Fenster verschieben oder weg-swipen!
            if (!isRestore && IsTaskbarHoverOrPreviewActive()) return;

            // Cooldown gegen doppelte SHOW+MINIMIZEEND-Events derselben Sekunde
            long now = Stopwatch.GetTimestamp();
            if (RecentAnimTicks.TryGetValue(hwnd, out long lastTicks) && (now - lastTicks) < (long)(Stopwatch.Frequency * 0.65))
                return;

            if (!IsEligibleExternalWindow(hwnd, isRestore, out var rect, out var monitorBounds)) return;
            RecentAnimTicks[hwnd] = now;
            if (RecentAnimTicks.Count > 512) RecentAnimTicks.Clear();

            StartExternalSwipe(hwnd, rect, monitorBounds);
        }
        catch (Exception ex) { Config.Log(ex); }
    }

    static bool IsTaskbarHoverOrPreviewActive()
    {
        // 1) Windows-Taskleisten-Vorschau oder Aero Peek sichtbar?
        var thumb = Native.FindWindow("TaskListThumbnailWnd", null);
        if (thumb != IntPtr.Zero && Native.IsWindowVisible(thumb)) return true;
        var peek = Native.FindWindow("LivePreview", null);
        if (peek != IntPtr.Zero && Native.IsWindowVisible(peek)) return true;

        // 2) Mauszeiger steht gerade über Taskleiste oder einer Tab-Vorschau (Win10 & Win11 XAML-Popup)
        if (Native.GetCursorPos(out var pt))
        {
            var under = WindowFromPoint(pt);
            if (under != IntPtr.Zero)
            {
                var root = GetAncestor(under, 2 /* GA_ROOT */);
                if (root != IntPtr.Zero && TaskbarPreviewClasses.Contains(GetClassName(root)))
                    return true;
                if (TaskbarPreviewClasses.Contains(GetClassName(under)))
                    return true;
            }
        }
        return false;
    }

    static bool IsEligibleExternalWindow(IntPtr hwnd, bool isRestore, out Native.RECT rect, out System.Drawing.Rectangle monitorBounds)
    {
        rect = default;
        monitorBounds = default;

        if (GetAncestor(hwnd, 2 /* GA_ROOT */) != hwnd) return false;
        if (Native.IsIconic(hwnd)) return false;

        int style = Native.GetWindowLong(hwnd, Native.GWL_STYLE);
        int exStyle = Native.GetWindowLong(hwnd, Native.GWL_EXSTYLE);
        if ((style & Native.WS_CHILD) != 0) return false;
        if ((exStyle & Native.WS_EX_NOACTIVATE) != 0) return false;
        if ((exStyle & Native.WS_EX_TRANSPARENT) != 0) return false;

        // Unsichtbare/vorgewärmte UWP- oder andere Virtual-Desktop-Fenster ignorieren
        if (Native.DwmGetWindowAttribute(hwnd, DWMWA_CLOAKED, out int cloaked, sizeof(int)) == 0 && cloaked != 0)
            return false;

        if (!Native.GetWindowRect(hwnd, out rect)) return false;
        if (rect.left <= -16000 || rect.top <= -16000) return false;
        int w = rect.right - rect.left;
        int h = rect.bottom - rect.top;
        if (w < 160 || h < 100) return false;

        var cls = GetClassName(hwnd);
        if (ExcludedClasses.Contains(cls) ||
            cls.StartsWith("Unity", StringComparison.OrdinalIgnoreCase) ||
            cls.Contains("Splash", StringComparison.OrdinalIgnoreCase) ||
            cls.Contains("Loading", StringComparison.OrdinalIgnoreCase))
            return false;
        if (IsHungAppWindow(hwnd)) return false;

        RefreshOwnPids();
        Native.GetWindowThreadProcessId(hwnd, out uint pid);
        if (pid == 0 || _ownPids.Contains(pid)) return false;
        string procName = "";
        try
        {
            using var p = Process.GetProcessById((int)pid);
            procName = p.ProcessName;
            if (ExcludedProcesses.Contains(procName)) return false;
        }
        catch { }

        // Explorer.exe: NUR echte Datei-Explorer-Fenster (CabinetWClass/ExploreWClass) – niemals Taskleisten-Vorschauen/Flyouts!
        if (string.Equals(procName, "explorer", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(cls, "CabinetWClass", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(cls, "ExploreWClass", StringComparison.OrdinalIgnoreCase))
            return false;

        var title = GetWindowTitle(hwnd);
        bool isPip = LooksLikePipWindow(title);

        // Besessene Hilfs-/Hover-/Tab-Vorschau-Popups (z. B. Browser-Tab-Vorschaukarten, Tooltips, Menüs) niemals swipen!
        if (Native.GetWindow(hwnd, Native.GW_OWNER) != IntPtr.Zero && !isPip)
            return false;

        monitorBounds = WF.Screen.FromHandle(hwnd).Bounds;
        bool isMaximized = Native.IsZoomed(hwnd);
        bool isFullscreen = isMaximized ||
                            (rect.left <= monitorBounds.Left + 2 &&
                             rect.top <= monitorBounds.Top + 2 &&
                             rect.right >= monitorBounds.Right - 2 &&
                             rect.bottom >= monitorBounds.Bottom - 2);

        if (isFullscreen)
            return Config.Current.WindowSwipeIncludeFullscreen;

        bool hasTitlebarFrame = (style & (Native.WS_CAPTION | Native.WS_SYSMENU)) == (Native.WS_CAPTION | Native.WS_SYSMENU);
        bool hasMinOrMax = (style & (Native.WS_MINIMIZEBOX | Native.WS_MAXIMIZEBOX)) != 0;
        bool isToolOrPopup = (exStyle & Native.WS_EX_TOOLWINDOW) != 0 || ((style & Native.WS_POPUP) != 0 && !hasTitlebarFrame);

        if (isToolOrPopup)
            return Config.Current.WindowSwipeIncludePip && isPip;

        // Browser-/Electron-Hover-Vorschaukarten haben keinen Fenstertitel -> ignorieren
        if (!isRestore && string.IsNullOrWhiteSpace(title) && !hasMinOrMax)
            return false;

        return hasTitlebarFrame || hasMinOrMax;
    }

    static bool LooksLikePipWindow(string title)
    {
        if (string.IsNullOrWhiteSpace(title)) return false;
        return title.Contains("picture-in-picture", StringComparison.OrdinalIgnoreCase) ||
               title.Contains("picture in picture", StringComparison.OrdinalIgnoreCase) ||
               title.Contains("bild-in-bild", StringComparison.OrdinalIgnoreCase) ||
               title.Contains("mini-player", StringComparison.OrdinalIgnoreCase) ||
               title.Contains("miniplayer", StringComparison.OrdinalIgnoreCase) ||
               title.Contains("video-popout", StringComparison.OrdinalIgnoreCase);
    }

    static void StartExternalSwipe(IntPtr hwnd, Native.RECT rect, System.Drawing.Rectangle mon)
    {
        var s = Config.Current;
        string dir = ResolveDirection(s.WindowSwipeDirection);
        double distPct = Math.Clamp(s.WindowSwipeDistancePercent, 10, 100) / 100.0;
        int w = Math.Max(1, rect.right - rect.left);
        int h = Math.Max(1, rect.bottom - rect.top);
        bool isZoomed = Native.IsZoomed(hwnd);

        // Auf Multi-Monitor-Setups oder bei maximierten Fenstern niemals über den Rand auf einen anderen Monitor schieben
        // (sonst lösen WM_DPICHANGED / Windows-Snap das Fenster aus und lassen es am anderen Bildschirmrand hängen!)
        bool hasLeftNeighbor = WF.Screen.AllScreens.Any(sc => sc.Bounds != mon && sc.Bounds.Right <= mon.Left + 8 && sc.Bounds.Bottom > mon.Top && sc.Bounds.Top < mon.Bottom);
        bool hasRightNeighbor = WF.Screen.AllScreens.Any(sc => sc.Bounds != mon && sc.Bounds.Left >= mon.Right - 8 && sc.Bounds.Bottom > mon.Top && sc.Bounds.Top < mon.Bottom);
        bool hasTopNeighbor = WF.Screen.AllScreens.Any(sc => sc.Bounds != mon && sc.Bounds.Bottom <= mon.Top + 8 && sc.Bounds.Right > mon.Left && sc.Bounds.Left < mon.Right);
        bool hasBottomNeighbor = WF.Screen.AllScreens.Any(sc => sc.Bounds != mon && sc.Bounds.Top >= mon.Bottom - 8 && sc.Bounds.Right > mon.Left && sc.Bounds.Left < mon.Right);

        int maxDx = (int)Math.Round(mon.Width * (isZoomed ? 0.30 : 0.45));
        int maxDy = (int)Math.Round(mon.Height * (isZoomed ? 0.30 : 0.45));
        int rawDx = (int)Math.Round(Math.Max(120, mon.Width * distPct));
        int rawDy = (int)Math.Round(Math.Max(100, mon.Height * distPct));

        int dx = dir switch
        {
            "left" => -Math.Min(rawDx, hasLeftNeighbor || isZoomed ? maxDx : rawDx),
            "right" => Math.Min(rawDx, hasRightNeighbor || isZoomed ? maxDx : rawDx),
            _ => 0
        };
        int dy = dir switch
        {
            "top" => -Math.Min(rawDy, hasTopNeighbor || isZoomed ? maxDy : rawDy),
            "bottom" => Math.Min(rawDy, hasBottomNeighbor || isZoomed ? maxDy : rawDy),
            _ => 0
        };

        int targetX = rect.left;
        int targetY = rect.top;
        int startX = targetX + dx;
        int startY = targetY + dy;

        // Sicherstellen, dass der Fenstermittelpunkt immer auf demselben Monitor bleibt
        int minStartX = mon.Left - (hasLeftNeighbor ? 0 : Math.Min(w / 2, mon.Width / 2));
        int maxStartX = mon.Right - Math.Min(w, mon.Width) + (hasRightNeighbor ? 0 : Math.Min(w / 2, mon.Width / 2));
        int minStartY = mon.Top - (hasTopNeighbor ? 0 : Math.Min(h / 2, mon.Height / 2));
        int maxStartY = mon.Bottom - Math.Min(h, mon.Height) + (hasBottomNeighbor ? 0 : Math.Min(h / 2, mon.Height / 2));
        if (minStartX <= maxStartX) startX = Math.Clamp(startX, minStartX, maxStartX);
        if (minStartY <= maxStartY) startY = Math.Clamp(startY, minStartY, maxStartY);
        if (Math.Abs(startX - targetX) < 12 && Math.Abs(startY - targetY) < 12) return;

        if (!Native.SetWindowPos(hwnd, IntPtr.Zero, startX, startY, 0, 0, SlideFlags))
            return;

        ActiveAnims[hwnd] = new ExternalAnim
        {
            StartTicks = Stopwatch.GetTimestamp(),
            DurationMs = Math.Clamp(s.WindowSwipeDurationMs, 120, 1500),
            StartX = startX,
            StartY = startY,
            TargetX = targetX,
            TargetY = targetY,
            LastX = startX,
            LastY = startY,
            Easing = (s.WindowSwipeEasing ?? "smooth").ToLowerInvariant()
        };
        EnsureRendering();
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
        if (ActiveAnims.Count == 0) { StopRendering(); return; }

        long now = Stopwatch.GetTimestamp();
        double tickToMs = 1000.0 / Stopwatch.Frequency;

        foreach (var (hwnd, a) in ActiveAnims.ToArray())
        {
            if (!Native.IsWindow(hwnd) || !Native.IsWindowVisible(hwnd) || Native.IsIconic(hwnd))
            {
                ActiveAnims.Remove(hwnd);
                continue;
            }

            // Falls der Nutzer das Fenster aktiv per Maus zieht: Animation abbrechen.
            // Falls die App/DPI das Fenster dagegen selbst begrenzt hat: sauber auf die Zielposition zurücksetzen (nie am Rand hängen lassen!).
            if (Native.GetWindowRect(hwnd, out var cur) &&
                (Math.Abs(cur.left - a.LastX) > 36 || Math.Abs(cur.top - a.LastY) > 36))
            {
                bool mouseDown = (Native.GetAsyncKeyState(VK_LBUTTON) & 0x8000) != 0;
                ActiveAnims.Remove(hwnd);
                if (!mouseDown)
                    Native.SetWindowPos(hwnd, IntPtr.Zero, a.TargetX, a.TargetY, 0, 0, SlideFlags);
                continue;
            }

            double t = Math.Clamp((now - a.StartTicks) * tickToMs / a.DurationMs, 0, 1);
            double eased = EvalEase(a.Easing, t);
            int x = (int)Math.Round(a.StartX + (a.TargetX - a.StartX) * eased);
            int y = (int)Math.Round(a.StartY + (a.TargetY - a.StartY) * eased);

            if (x != a.LastX || y != a.LastY)
            {
                a.LastX = x;
                a.LastY = y;
                Native.SetWindowPos(hwnd, IntPtr.Zero, x, y, 0, 0, SlideFlags);
            }

            if (t >= 1.0)
            {
                ActiveAnims.Remove(hwnd);
                Native.SetWindowPos(hwnd, IntPtr.Zero, a.TargetX, a.TargetY, 0, 0, SlideFlags);
            }
        }

        if (ActiveAnims.Count == 0) StopRendering();
    }

    static string GetClassName(IntPtr hwnd)
    {
        var sb = new StringBuilder(128);
        return Native.GetClassName(hwnd, sb, sb.Capacity) > 0 ? sb.ToString() : "";
    }

    static string GetWindowTitle(IntPtr hwnd)
    {
        int len = Native.GetWindowTextLength(hwnd);
        if (len <= 0 || len > 256) return "";
        var sb = new StringBuilder(len + 1);
        return Native.GetWindowText(hwnd, sb, sb.Capacity) > 0 ? sb.ToString() : "";
    }
}
