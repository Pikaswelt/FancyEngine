using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows.Media;

namespace FancyEngine;

/// <summary>
/// Färbt die Titelleisten aller Programme passend zu FancyEngine ein (Windows 11, über DWM):
/// dunkle Leiste, aktives Fenster mit Akzent-Rand und heller Schrift, inaktive Fenster gedimmt.
/// Ereignisgesteuert – nur wenn ein Fenster erscheint oder aktiv wird, kein Abfragen.
/// </summary>
public static class TitlebarEngine
{
    const int DWMWA_BORDER_COLOR = 34, DWMWA_CAPTION_COLOR = 35, DWMWA_TEXT_COLOR = 36, DWMWA_DARK = 20;
    const uint DWM_DEFAULT = 0xFFFFFFFF, EVENT_OBJECT_SHOW = 0x8002;
    const int WS_CAPTION = 0x00C00000, WS_SYSMENU = 0x00080000;

    // Apps mit eigener Frameless-/Electron-Titelleiste (z. B. Discord/Spotify/Steam) niemals überschreiben,
    // sonst können Eingaben, Overlay oder Rendering dort hängenbleiben.
    static readonly HashSet<string> ExcludedProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "Discord", "DiscordPTB", "DiscordCanary", "Spotify", "msedgewebview2", "obs64", "steamwebhelper"
    };

    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr h, int attr, ref uint value, int size);
    [DllImport("user32.dll")] static extern IntPtr GetAncestor(IntPtr h, uint flags);

    static readonly HashSet<IntPtr> Touched = new();
    static readonly List<IntPtr> Hooks = new();
    static Native.WinEventProc? _proc;
    static IntPtr _active;
    static bool _on;
    static uint _caption, _text, _textDim, _border, _borderDim;

    static bool Supported => Environment.OSVersion.Version.Build >= 22000;

    public static void Apply()
    {
        var s = Config.Current;
        if (!s.TitlebarEnabled || !Supported || Preview.Active) { Stop(); return; }
        _caption = Ref(s.TitlebarColor, Color.FromRgb(0x17, 0x17, 0x1D));
        _text = Ref("#FFFFFF", Colors.White);
        _textDim = Ref("#8A8A99", Colors.Gray);
        _border = s.TitlebarAccentBorder ? Ref(s.Accent, Colors.White) : Ref("#34343E", Colors.Gray);
        _borderDim = Ref("#2A2A33", Colors.Gray);
        _on = true;
        if (_proc == null)
        {
            _proc = OnEvent;
            const uint flags = Native.WINEVENT_OUTOFCONTEXT | Native.WINEVENT_SKIPOWNPROCESS;
            Hooks.Add(Native.SetWinEventHook(EVENT_OBJECT_SHOW, EVENT_OBJECT_SHOW, IntPtr.Zero, _proc, 0, 0, flags));
            Hooks.Add(Native.SetWinEventHook(Native.EVENT_SYSTEM_FOREGROUND, Native.EVENT_SYSTEM_FOREGROUND, IntPtr.Zero, _proc, 0, 0, flags));
        }
        _active = Native.GetForegroundWindow();
        // alle offenen Fenster sofort einfärben
        Native.EnumWindows((h, _) => { Style(h); return true; }, IntPtr.Zero);
    }

    public static void Stop()
    {
        foreach (var h in Hooks) if (h != IntPtr.Zero) Native.UnhookWinEvent(h);
        Hooks.Clear();
        _proc = null;
        if (!_on) return;
        _on = false;
        foreach (var h in Touched)
        {
            if (!Native.IsWindow(h)) continue;
            uint d = DWM_DEFAULT;
            DwmSetWindowAttribute(h, DWMWA_CAPTION_COLOR, ref d, 4);
            DwmSetWindowAttribute(h, DWMWA_TEXT_COLOR, ref d, 4);
            DwmSetWindowAttribute(h, DWMWA_BORDER_COLOR, ref d, 4);
        }
        Touched.Clear();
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
                if (old != IntPtr.Zero && old != hwnd) Style(old);
            }
            Style(hwnd);
        }
        catch (Exception ex) { Config.Log(ex); }
    }

    static void Style(IntPtr h)
    {
        if (!Native.IsWindowVisible(h) || GetAncestor(h, 2 /* GA_ROOT */) != h) return;
        int st = Native.GetWindowLong(h, -16 /* GWL_STYLE */);
        if ((st & (WS_CAPTION | WS_SYSMENU)) != (WS_CAPTION | WS_SYSMENU)) return; // nur echte Titelleisten
        if ((st & Native.WS_POPUP) != 0) return;
        if (IsExcludedProcess(h)) return;
        bool active = h == _active;
        uint dark = 1, caption = _caption, text = active ? _text : _textDim, border = active ? _border : _borderDim;
        DwmSetWindowAttribute(h, DWMWA_DARK, ref dark, 4);
        if (DwmSetWindowAttribute(h, DWMWA_CAPTION_COLOR, ref caption, 4) != 0) return; // z. B. Admin-Fenster
        DwmSetWindowAttribute(h, DWMWA_TEXT_COLOR, ref text, 4);
        DwmSetWindowAttribute(h, DWMWA_BORDER_COLOR, ref border, 4);
        if (Touched.Count > 2000) Touched.RemoveWhere(x => !Native.IsWindow(x));
        Touched.Add(h);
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
    static uint Ref(string hex, Color fallback)
    {
        var c = Theme.TryParse(hex, out var p) ? p : fallback;
        return (uint)(c.B << 16 | c.G << 8 | c.R);
    }
}
