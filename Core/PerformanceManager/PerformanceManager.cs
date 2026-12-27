using System;
using System.Collections.Generic;
using System.Diagnostics;
using WF = System.Windows.Forms;

namespace FancyEngine;

internal static class PerformanceManager
{
    public static bool PauseWallpaper => ProfileManager.Current.PauseWallpaper;
    public static bool ReduceMotion => ProfileManager.Current.ReduceMotion;
    public static bool ReduceScenes => Config.Current.Profiles.AdaptiveScenes &&
        (ReduceMotion || Native.BatterySaverOn() || Native.GetSystemPowerStatus(out var power) && power.ACLineStatus == 0);

    public static TimeSpan EdgeInterval(bool near, bool moving) =>
        TimeSpan.FromMilliseconds(near ? 16 : moving ? 40 : 100);

    static readonly object gameLock = new();
    static long until;
    static string? game;

    public static string? ForegroundGame()
    {
        lock (gameLock)
        {
            long now = Environment.TickCount64;
            if (now >= until)
            {
                game = DetectFullscreenGame();
                until = now + 150;
            }
            return game;
        }
    }

    // Bekannte Nicht-Spiele im Vollbild (Browser, Explorer, Lockscreen usw.) für Auto-Gaming-Switch ignorieren
    static readonly HashSet<string> NonGameProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "explorer", "FancyEngine", "LockApp", "SearchHost", "StartMenuExperienceHost",
        "ShellExperienceHost", "ApplicationFrameHost", "dwm", "Taskmgr"
    };

    /// <summary>Erkennt, ob gerade ein Vollbild-Spiel im Vordergrund läuft (liefert Prozessname oder null).</summary>
    static string? DetectFullscreenGame()
    {
        try
        {
            var fg = Native.GetForegroundWindow();
            if (fg == IntPtr.Zero || !Native.GetWindowRect(fg, out var r)) return null;
            var b = WF.Screen.FromHandle(fg).Bounds;
            if (r.left > b.Left + 2 || r.top > b.Top + 2 || r.right < b.Right - 2 || r.bottom < b.Bottom - 2)
                return null;

            Native.GetWindowThreadProcessId(fg, out uint pid);
            if (pid == 0 || pid == (uint)Environment.ProcessId) return null;

            using var proc = Process.GetProcessById((int)pid);
            var name = proc.ProcessName;
            if (string.IsNullOrWhiteSpace(name) || NonGameProcesses.Contains(name)) return null;
            // Browser nur als Spiel werten, falls der Nutzer explizit Gaming-Mode wählt – beim Auto-Switch nicht bei YouTube-Vollbild stören
            if (name.Equals("chrome", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("msedge", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("firefox", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("opera", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("brave", StringComparison.OrdinalIgnoreCase))
                return null;
            return name;
        }
        catch { return null; }
    }
}
