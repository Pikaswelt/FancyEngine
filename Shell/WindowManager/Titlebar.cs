using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Media;
using Microsoft.Win32;

namespace FancyEngine;

/// <summary>
/// Färbt die Titelleisten aller Programme passend zu FancyEngine ein (Windows 11, über DWM + System-Akzent-Sync):
/// direkte Titelleisten-Farbe für klassische Fenster UND Windows-DWM-Farbsync für Tab-Leisten (Chrome, Edge, Brave,
/// Explorer, Editor usw.). Beim Deaktivieren oder Beenden wird der ursprüngliche Windows-Zustand sauber wiederhergestellt.
/// </summary>
public static class TitlebarEngine
{
    const int DWMWA_BORDER_COLOR = 34, DWMWA_CAPTION_COLOR = 35, DWMWA_TEXT_COLOR = 36, DWMWA_DARK = 20;
    const uint DWM_DEFAULT = 0xFFFFFFFF, EVENT_OBJECT_SHOW = 0x8002;
    const int WS_CAPTION = 0x00C00000, WS_SYSMENU = 0x00080000;
    const int WM_SETTINGCHANGE = 0x001A, WM_DWMCOLORIZATIONCOLORCHANGED = 0x0320;
    const uint SMTO_ABORTIFHUNG = 0x0002;
    const string DwmRegPath = @"Software\Microsoft\Windows\DWM";

    // Apps mit eigener Frameless-/Electron-Titelleiste (z. B. Discord/Spotify/Steam) niemals per DWM überschreiben,
    // sonst können Eingaben, Overlay oder Rendering dort hängenbleiben.
    static readonly HashSet<string> ExcludedProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "Discord", "DiscordPTB", "DiscordCanary", "Spotify", "msedgewebview2", "obs64", "steamwebhelper"
    };

    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr h, int attr, ref uint value, int size);
    [DllImport("user32.dll")] static extern IntPtr GetAncestor(IntPtr h, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern IntPtr SendMessageTimeout(IntPtr hWnd, int msg, IntPtr wParam, string lParam, uint flags, uint timeout, out IntPtr result);

    static readonly HashSet<IntPtr> Touched = new();
    static readonly List<IntPtr> Hooks = new();
    static Native.WinEventProc? _proc;
    static IntPtr _active;
    static volatile bool _on;

    // Fremde Fenster antworten beliebig langsam. Alles, was auf sie wartet, läuft deshalb nacheinander
    // im Hintergrund – im UI-Thread fror FancyEngine beim Start sekundenlang ein ("antwortet nicht").
    static readonly object WorkLock = new();
    static Task _work = Task.CompletedTask;
    static volatile int _styleRun;

    static void Queue(Action work)
    {
        lock (WorkLock)
            _work = _work.ContinueWith(_ =>
            {
                try { work(); }
                catch (Exception ex) { Config.Log(ex); }
            }, TaskScheduler.Default);
    }
    static uint _caption, _text, _textDim, _border, _borderDim, _darkFlag;

    // Gesicherter Originalzustand der Windows-DWM-Titelleisten-Registry
    static bool _dwmSaved;
    static object? _origColorPrevalence;
    static object? _origAccentColor;
    static object? _origAccentColorInactive;
    static uint _lastSyncedDwmColor;

    static bool Supported => Environment.OSVersion.Version.Build >= 22000;

    public static void Apply()
    {
        var s = Config.Current;
        if (!s.TitlebarEnabled || !Supported || Preview.Active) { Stop(); return; }

        var capCol = Theme.TryParse(s.TitlebarColor, out var parsedCap) ? parsedCap : Color.FromRgb(0x17, 0x17, 0x1D);
        double lum = (0.299 * capCol.R + 0.587 * capCol.G + 0.114 * capCol.B) / 255.0;
        bool isLight = lum > 0.58;

        _caption = ToColorRef(capCol);
        _darkFlag = isLight ? 0u : 1u;
        _text = isLight ? Ref("#101014", Colors.Black) : Ref("#FFFFFF", Colors.White);
        _textDim = isLight ? Ref("#4A4A55", Colors.DimGray) : Ref("#9A9AA8", Colors.Gray);
        _border = s.TitlebarAccentBorder ? Ref(s.Accent, Colors.White) : Ref("#34343E", Colors.Gray);
        _borderDim = Ref("#2A2A33", Colors.Gray);
        _on = true;

        // Tab-Leisten in Chrome, Edge, Brave, Explorer & Editor färben: Windows-DWM-Farbe synchronisieren
        if (s.TitlebarSyncWindowsAccent)
            ApplyDwmRegistryColor(capCol);
        else
            RestoreDwmRegistryColor();

        if (_proc == null)
        {
            _proc = OnEvent;
            const uint flags = Native.WINEVENT_OUTOFCONTEXT | Native.WINEVENT_SKIPOWNPROCESS;
            Hooks.Add(Native.SetWinEventHook(EVENT_OBJECT_SHOW, EVENT_OBJECT_SHOW, IntPtr.Zero, _proc, 0, 0, flags));
            Hooks.Add(Native.SetWinEventHook(Native.EVENT_SYSTEM_FOREGROUND, Native.EVENT_SYSTEM_FOREGROUND, IntPtr.Zero, _proc, 0, 0, flags));
        }
        _active = Native.GetForegroundWindow();
        // alle offenen Fenster einfärben und Rahmen neu zeichnen; ein neuerer Durchlauf löst den alten ab
        int run = ++_styleRun;
        Queue(() => Native.EnumWindows((h, _) =>
        {
            if (!_on || run != _styleRun) return false;
            Style(h, forceRepaint: true);
            return true;
        }, IntPtr.Zero));
    }

    public static void Stop()
    {
        foreach (var h in Hooks) if (h != IntPtr.Zero) Native.UnhookWinEvent(h);
        Hooks.Clear();
        _proc = null;
        if (_on)
        {
            _on = false;
            _styleRun++;
            Queue(ResetTouched);
        }
        RestoreDwmRegistryColor();
        // Beim Beenden kurz warten, damit die Fenster ihre normale Farbe zurückbekommen
        if (App.Exiting)
        {
            Task pending;
            lock (WorkLock) pending = _work;
            pending.Wait(TimeSpan.FromSeconds(3));
        }
    }

    static void ResetTouched()
    {
        IntPtr[] windows;
        lock (Touched)
        {
            windows = [.. Touched];
            Touched.Clear();
        }
        foreach (var h in windows)
        {
            if (_on) return; // inzwischen wieder eingeschaltet
            if (!Native.IsWindow(h)) continue;
            uint d = DWM_DEFAULT;
            DwmSetWindowAttribute(h, DWMWA_CAPTION_COLOR, ref d, 4);
            DwmSetWindowAttribute(h, DWMWA_TEXT_COLOR, ref d, 4);
            DwmSetWindowAttribute(h, DWMWA_BORDER_COLOR, ref d, 4);
            ForceFrameRepaint(h);
        }
    }

    static void ApplyDwmRegistryColor(Color capCol)
    {
        uint abgr = (uint)(0xFF << 24 | capCol.B << 16 | capCol.G << 8 | capCol.R);
        if (_dwmSaved && _lastSyncedDwmColor == abgr) return;

        try
        {
            using var k = Registry.CurrentUser.CreateSubKey(DwmRegPath);
            if (k == null) return;
            if (!_dwmSaved)
            {
                _origColorPrevalence = k.GetValue("ColorPrevalence");
                _origAccentColor = k.GetValue("AccentColor");
                _origAccentColorInactive = k.GetValue("AccentColorInactive");
                _dwmSaved = true;
            }
            var dim = Color.FromRgb((byte)(capCol.R * 0.72), (byte)(capCol.G * 0.72), (byte)(capCol.B * 0.72));
            uint abgrInactive = (uint)(0xFF << 24 | dim.B << 16 | dim.G << 8 | dim.R);
            k.SetValue("ColorPrevalence", 1, RegistryValueKind.DWord);
            k.SetValue("AccentColor", unchecked((int)abgr), RegistryValueKind.DWord);
            k.SetValue("AccentColorInactive", unchecked((int)abgrInactive), RegistryValueKind.DWord);
            _lastSyncedDwmColor = abgr;
            Queue(() => BroadcastThemeChange(capCol));
        }
        catch (Exception ex) { Config.Log(ex); }
    }

    static void RestoreDwmRegistryColor()
    {
        if (!_dwmSaved) return;
        _dwmSaved = false;
        _lastSyncedDwmColor = 0;
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(DwmRegPath, writable: true);
            if (k == null) return;
            RestoreVal(k, "ColorPrevalence", _origColorPrevalence);
            RestoreVal(k, "AccentColor", _origAccentColor);
            RestoreVal(k, "AccentColorInactive", _origAccentColorInactive);
            Queue(() => BroadcastThemeChange(null));
        }
        catch (Exception ex) { Config.Log(ex); }
    }

    static void RestoreVal(RegistryKey k, string name, object? val)
    {
        if (val == null) k.DeleteValue(name, false);
        else k.SetValue(name, val, RegistryValueKind.DWord);
    }

    static void BroadcastThemeChange(Color? col)
    {
        try
        {
            var broadcast = new IntPtr(0xFFFF);
            if (col is { } c)
            {
                uint argb = (uint)(0xFF << 24 | c.R << 16 | c.G << 8 | c.B);
                Native.SendMessageTimeout(broadcast, WM_DWMCOLORIZATIONCOLORCHANGED, new IntPtr(unchecked((int)argb)), new IntPtr(1), SMTO_ABORTIFHUNG, 120, out _);
            }
            SendMessageTimeout(broadcast, WM_SETTINGCHANGE, IntPtr.Zero, "ImmersiveColorSet", SMTO_ABORTIFHUNG, 120, out _);
        }
        catch { }
    }

    static void OnEvent(IntPtr hook, uint evt, IntPtr hwnd, int idObject, int idChild, uint thread, uint time)
    {
        try
        {
            if (!_on || idObject != 0 || hwnd == IntPtr.Zero) return;
            if (evt == Native.EVENT_SYSTEM_FOREGROUND)
            {
                var old = _active;
                _active = hwnd;
                if (old != IntPtr.Zero && old != hwnd) Style(old, forceRepaint: false);
            }
            Style(hwnd, forceRepaint: false);
        }
        catch (Exception ex) { Config.Log(ex); }
    }

    static void Style(IntPtr h, bool forceRepaint)
    {
        if (!Native.IsWindowVisible(h) || GetAncestor(h, 2 /* GA_ROOT */) != h) return;
        int st = Native.GetWindowLong(h, -16 /* GWL_STYLE */);
        if ((st & (WS_CAPTION | WS_SYSMENU)) != (WS_CAPTION | WS_SYSMENU)) return; // nur echte Titelleisten
        if ((st & Native.WS_POPUP) != 0) return;
        if (IsExcludedProcess(h)) return;
        bool active = h == _active;
        uint dark = _darkFlag, caption = _caption, text = active ? _text : _textDim, border = active ? _border : _borderDim;
        DwmSetWindowAttribute(h, DWMWA_DARK, ref dark, 4);
        if (DwmSetWindowAttribute(h, DWMWA_CAPTION_COLOR, ref caption, 4) != 0) return; // z. B. Admin-Fenster
        DwmSetWindowAttribute(h, DWMWA_TEXT_COLOR, ref text, 4);
        DwmSetWindowAttribute(h, DWMWA_BORDER_COLOR, ref border, 4);
        if (forceRepaint) ForceFrameRepaint(h);
        lock (Touched)
        {
            if (Touched.Count > 2000) Touched.RemoveWhere(x => !Native.IsWindow(x));
            Touched.Add(h);
        }
    }

    static void ForceFrameRepaint(IntPtr h)
    {
        Native.SetWindowPos(h, IntPtr.Zero, 0, 0, 0, 0,
            Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOZORDER | Native.SWP_NOACTIVATE | Native.SWP_FRAMECHANGED | Native.SWP_ASYNCWINDOWPOS);
    }

    static bool IsExcludedProcess(IntPtr h)
    {
        try
        {
            Native.GetWindowThreadProcessId(h, out var pid);
            if (pid == 0 || pid == (uint)Environment.ProcessId) return true;
            using var p = System.Diagnostics.Process.GetProcessById((int)pid);
            return ExcludedProcesses.Contains(p.ProcessName);
        }
        catch { return false; }
    }

    /// <summary>Farbe als COLORREF (0x00BBGGRR).</summary>
    static uint ToColorRef(Color c) => (uint)(c.B << 16 | c.G << 8 | c.R);

    static uint Ref(string hex, Color fallback) => ToColorRef(Theme.TryParse(hex, out var p) ? p : fallback);
}
