using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows.Threading;

namespace FancyEngine;

internal static class ProfileWindows
{
    const uint Flags = Native.SWP_NOZORDER | Native.SWP_NOACTIVATE | Native.SWP_ASYNCWINDOWPOS;
    static readonly Dictionary<IntPtr, (uint Pid, Native.RECT Original)> moved = new();
    static DispatcherTimer? retry;

    internal static void Apply(DesktopProfile profile, bool launch)
    {
        Restore();
        if (launch && !string.IsNullOrWhiteSpace(profile.Launch) && File.Exists(profile.Launch) &&
            Path.IsPathFullyQualified(profile.Launch) && profile.Launch.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            var running = Process.GetProcessesByName(Path.GetFileNameWithoutExtension(profile.Launch));
            foreach (var process in running) process.Dispose();
            if (running.Length == 0)
            {
                try { Process.Start(new ProcessStartInfo(profile.Launch) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(profile.Launch)! })?.Dispose(); }
                catch (Exception ex) { Config.Log(ex); }
            }
        }
        var names = ProfileRules.Names(profile.WindowApps).Take(8).ToArray();
        if (names.Length == 0) return;
        int attempts = 0;
        retry = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(1) };
        retry.Tick += (_, _) => Place();
        retry.Start();
        Place();

        void Place()
        {
            if (++attempts >= 8) retry?.Stop();
            if (App.Current.IsCovered) return;
            var monitor = MonitorHelper.GetMonitors().FirstOrDefault(m => m.Index == profile.Monitor);
            if (monitor == null) { retry?.Stop(); return; }
            var area = monitor.WorkingArea;
            for (int i = 0; i < names.Length; i++)
            {
                foreach (var process in Process.GetProcessesByName(names[i]))
                using (process)
                {
                    try
                    {
                        var h = process.MainWindowHandle;
                        if (h == IntPtr.Zero || moved.ContainsKey(h) || process.Id == Environment.ProcessId ||
                            Native.IsIconic(h) || Native.IsZoomed(h) || !Native.GetWindowRect(h, out var r)) continue;
                        int width = profile.Split ? area.Width / names.Length : Math.Min(area.Width, r.right - r.left);
                        int height = profile.Split ? area.Height : Math.Min(area.Height, r.bottom - r.top);
                        int x = area.Left + (profile.Split ? width * i : (area.Width - width) / 2);
                        if (width > 0 && height > 0 && Native.SetWindowPos(h, IntPtr.Zero, x, area.Top + (area.Height - height) / 2, width, height, Flags))
                            moved[h] = ((uint)process.Id, r);
                    }
                    catch (Exception ex) { Config.Log(ex); }
                }
            }
        }
    }

    internal static void Restore()
    {
        retry?.Stop();
        retry = null;
        foreach (var (h, entry) in moved)
        {
            Native.GetWindowThreadProcessId(h, out var pid);
            if (pid != entry.Pid || Native.IsIconic(h) || Native.IsZoomed(h)) continue;
            var r = entry.Original;
            Native.SetWindowPos(h, IntPtr.Zero, r.left, r.top, r.right - r.left, r.bottom - r.top, Flags);
        }
        moved.Clear();
    }
}
