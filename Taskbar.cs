using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Windows.Media;
using System.Windows.Threading;

namespace FancyEngine;

/// <summary>
/// Taskleiste durchsichtig / Unschärfe / Acryl – wie TranslucentTB.
/// Der Zustand wird bei Fensterereignissen neu bestimmt; ein leichter Timer setzt den
/// Effekt erneut, weil Explorer ihn sonst bei manchen Aktionen zurücksetzt.
/// </summary>
public static class TaskbarEngine
{
    // Kompakter Takt hält den Transparenz-/Blur-/Acryl-Effekt stabil, wenn Explorer die Leiste neu zeichnet.
    static readonly DispatcherTimer Timer = new(DispatcherPriority.Background)
    {
        Interval = TimeSpan.FromMilliseconds(Environment.OSVersion.Version.Build >= 22000 ? 220 : 100)
    };
    const int DWMWA_BORDER_COLOR = 34;
    const int DWMWA_SYSTEMBACKDROP_TYPE = 38;
    const int DWMSBT_AUTO = 0;
    const int DWMSBT_NONE = 1;
    const int DWMWA_COLOR_NONE = unchecked((int)0xFFFFFFFE);
    const int DWMWA_COLOR_DEFAULT = unchecked((int)0xFFFFFFFF);
    static readonly bool IsWin11 = Environment.OSVersion.Version.Build >= 22000;
    static bool _running;
    static readonly Dictionary<IntPtr, string> CurrentState = new();

    /// <summary>1-Klick-Preset für die gesamte Taskleiste (wie TranslucentTB): "clear", "blur", "acrylic", "normal".</summary>
    public static void ApplyQuickPreset(string mode)
    {
        var s = Config.Current;
        if (mode == "normal")
        {
            s.TaskbarEnabled = false;
            return;
        }

        s.TaskbarEnabled = true;
        s.TaskbarCompletelyHidden = false;
        string color = mode switch
        {
            "acrylic" => "#5512121A",
            "blur" => "#22101018",
            _ => "#00000000"
        };
        foreach (var (key, _, _) in TaskbarAppearance.States)
        {
            var a = s.TaskbarStates.TryGetValue(key, out var existing) ? existing : s.TaskbarStates[key] = new TaskbarAppearance();
            a.Accent = mode;
            a.Color = color;
            a.Enabled = key is "desktop" or "visible" or "maximized";
        }
    }

    public static bool IsTranslucentTbRunning()
    {
        try { return Process.GetProcessesByName("TranslucentTB").Length > 0; }
        catch { return false; }
    }

    public static int StopTranslucentTb()
    {
        int stopped = 0;
        try
        {
            foreach (var p in Process.GetProcessesByName("TranslucentTB"))
            {
                try { p.Kill(); stopped++; } catch { }
                finally { p.Dispose(); }
            }
        }
        catch { }
        return stopped;
    }

    public static void Apply()
    {
        if (Config.Current.TaskbarEnabled)
        {
            if (!_running)
            {
                _running = true;
                Timer.Tick -= OnTimerTick;
                Timer.Tick += OnTimerTick;
                DesktopLayer.WindowsChanged += Update;
            }
            Update();
            Timer.Start();
        }
        else Stop();
    }

    static void OnTimerTick(object? sender, EventArgs e) => Reapply();

    public static void Stop()
    {
        Timer.Stop();
        Timer.Tick -= OnTimerTick;
        if (_running) DesktopLayer.WindowsChanged -= Update;
        _running = false;
        foreach (var tb in Taskbars()) Restore(tb);
        CurrentState.Clear();
    }

    /// <summary>Zustand jeder Taskleiste bestimmen (Start offen, maximiert, …).</summary>
    static void Update()
    {
        if (!_running) return;
        var fgKind = ForegroundKind();
        bool battery = Native.BatterySaverOn();
        var live = new HashSet<IntPtr>();
        foreach (var tb in Taskbars())
        {
            live.Add(tb);
            string state = Pick(fgKind, battery, tb);
            if (!CurrentState.TryGetValue(tb, out var old) || old != state)
            {
                CurrentState[tb] = state;
                if (Appearance(state).Accent == "normal") Restore(tb);
            }
        }
        foreach (var dead in CurrentState.Keys.Where(k => !live.Contains(k)).ToList())
            CurrentState.Remove(dead);
        Reapply();
    }

    static void Reapply()
    {
        // Nach Explorer-Neustart oder neuem Monitor Taskleisten neu einsammeln
        if (CurrentState.Count == 0 || CurrentState.Keys.Any(tb => !Native.IsWindow(tb)))
        {
            Update();
            return;
        }
        foreach (var (tb, state) in CurrentState)
        {
            var a = Appearance(state);
            if (a.Accent == "normal" || !Native.IsWindow(tb) || !Native.IsWindowVisible(tb)) continue;
            ApplyToHandle(tb, a);
        }
    }

    static void ApplyToHandle(IntPtr tb, TaskbarAppearance a)
    {
        int code = AccentCode(a.Accent);
        int flags = a.Accent is "clear" or "blur" ? 0 : 2;
        uint abgr = Abgr(a.Color, a.Accent);
        if (IsWin11)
        {
            // Windows 11 System-Backdrop & obere 1px-Trennlinie entfernen
            Native.SetDwmAttributeInt(tb, DWMWA_SYSTEMBACKDROP_TYPE, DWMSBT_NONE);
            Native.SetDwmAttributeInt(tb, DWMWA_BORDER_COLOR, a.Accent is "clear" or "blur" or "acrylic" ? DWMWA_COLOR_NONE : DWMWA_COLOR_DEFAULT);
        }
        Native.SetAccent(tb, code, abgr, flags);
    }

    static TaskbarAppearance Appearance(string state) =>
        Config.Current.TaskbarStates.TryGetValue(state, out var a) ? a : new TaskbarAppearance { Accent = "normal" };

    /// <summary>Reihenfolge wie TranslucentTB: Start/Suche/Aufgabenansicht vor Energiesparen vor maximiert vor sichtbar vor Desktop.</summary>
    static string Pick(string fgKind, bool battery, IntPtr taskbar)
    {
        var s = Config.Current.TaskbarStates;
        bool On(string k) => s.TryGetValue(k, out var a) && a.Enabled;
        if (fgKind != "" && On(fgKind)) return fgKind;
        if (battery && On("battery")) return "battery";
        if (On("maximized") || On("visible"))
        {
            var (visible, maximized) = WindowsOnMonitor(taskbar);
            if (maximized && On("maximized")) return "maximized";
            if (visible && On("visible")) return "visible";
        }
        return "desktop";
    }

    internal static string ForegroundKind()
    {
        var fg = Native.GetForegroundWindow();
        if (fg == IntPtr.Zero) return "";
        var cls = ClassName(fg);
        if (cls is "XamlExplorerHostIslandWindow" or "MultitaskingViewFrame") return "taskview";
        Native.GetWindowThreadProcessId(fg, out var pid);
        try
        {
            using var p = Process.GetProcessById((int)pid);
            return p.ProcessName switch
            {
                "StartMenuExperienceHost" => "start",
                "SearchHost" or "SearchApp" or "SearchUI" => "search",
                _ => ""
            };
        }
        catch { return ""; }
    }

    internal static (bool visible, bool maximized) WindowsOnMonitor(IntPtr taskbar)
    {
        var mon = Native.MonitorFromWindow(taskbar, 2);
        uint me = (uint)Environment.ProcessId;
        bool visible = false, maximized = false;
        Native.EnumWindows((h, _) =>
        {
            if (!Native.IsWindowVisible(h) || Native.IsIconic(h)) return true;
            if (Native.DwmGetWindowAttribute(h, 14, out int cloaked, sizeof(int)) == 0 && cloaked != 0) return true;
            int ex = Native.GetWindowLong(h, Native.GWL_EXSTYLE);
            if ((ex & Native.WS_EX_TOOLWINDOW) != 0) return true;
            int style = Native.GetWindowLong(h, -16 /* GWL_STYLE */);
            if ((style & 0x00C00000 /* WS_CAPTION */) == 0 && !Native.IsZoomed(h)) return true;
            Native.GetWindowThreadProcessId(h, out var pid);
            if (pid == me) return true;
            if (Native.MonitorFromWindow(h, 2) != mon) return true;
            var cls = ClassName(h);
            if (cls is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd") return true;
            visible = true;
            if (Native.IsZoomed(h)) { maximized = true; return false; }
            return true;
        }, IntPtr.Zero);
        return (visible, maximized);
    }

    internal static IEnumerable<IntPtr> Taskbars()
    {
        var main = Native.FindWindow("Shell_TrayWnd", null);
        if (main != IntPtr.Zero) yield return main;
        IntPtr sec = IntPtr.Zero;
        while ((sec = Native.FindWindowEx(IntPtr.Zero, sec, "Shell_SecondaryTrayWnd", null)) != IntPtr.Zero)
            yield return sec;
    }

    /// <summary>Explorer sein normales Aussehen zurückgeben lassen.</summary>
    static void Restore(IntPtr tb)
    {
        if (IsWin11)
        {
            Native.SetDwmAttributeInt(tb, DWMWA_SYSTEMBACKDROP_TYPE, DWMSBT_AUTO);
            Native.SetDwmAttributeInt(tb, DWMWA_BORDER_COLOR, DWMWA_COLOR_DEFAULT);
        }
        Native.SetAccent(tb, 0, 0, 0);
        Native.PostMessage(tb, 0x031E /* WM_DWMCOMPOSITIONCHANGED */, new IntPtr(1), IntPtr.Zero);
    }

    static int AccentCode(string accent) => accent switch
    {
        "opaque" => 1,  // ACCENT_ENABLE_GRADIENT
        "clear" => 2,   // ACCENT_ENABLE_TRANSPARENTGRADIENT
        "blur" => 3,    // ACCENT_ENABLE_BLURBEHIND
        "acrylic" => 4, // ACCENT_ENABLE_ACRYLICBLURBEHIND
        _ => 0
    };

    static uint Abgr(string hex, string accent)
    {
        if (!Theme.TryParse(hex, out var c)) c = Colors.Transparent;
        byte a = c.A;
        if (accent == "acrylic" && a == 0) a = 1; // Acryl braucht etwas Deckkraft
        return (uint)(a << 24 | c.B << 16 | c.G << 8 | c.R);
    }

    internal static string ClassName(IntPtr h)
    {
        var sb = new StringBuilder(64);
        Native.GetClassName(h, sb, sb.Capacity);
        return sb.ToString();
    }

    /// <summary>Übernimmt eine TranslucentTB-settings.json (Farben dort: #RRGGBBAA).</summary>
    public static bool ImportTranslucentTB(string path)
    {
        try
        {
            var text = string.Join('\n', File.ReadAllLines(path).Where(l => !l.TrimStart().StartsWith("//")));
            using var doc = JsonDocument.Parse(text);
            var map = new Dictionary<string, string>
            {
                ["desktop_appearance"] = "desktop", ["visible_window_appearance"] = "visible",
                ["maximized_window_appearance"] = "maximized", ["start_opened_appearance"] = "start",
                ["search_opened_appearance"] = "search", ["task_view_opened_appearance"] = "taskview",
                ["battery_saver_appearance"] = "battery",
            };
            foreach (var (json, key) in map)
            {
                if (!doc.RootElement.TryGetProperty(json, out var e)) continue;
                var a = new TaskbarAppearance
                {
                    Enabled = !e.TryGetProperty("enabled", out var en) || en.GetBoolean(),
                    Accent = e.TryGetProperty("accent", out var ac) ? ac.GetString() ?? "normal" : "normal",
                };
                if (e.TryGetProperty("color", out var col) && col.GetString() is { Length: 9 } rgba)
                    a.Color = "#" + rgba[7..9] + rgba[1..7];
                Config.Current.TaskbarStates[key] = a;
            }
            return true;
        }
        catch (Exception ex) { Config.Log(ex); return false; }
    }
}
