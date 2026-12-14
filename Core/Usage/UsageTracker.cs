using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows.Threading;
using Microsoft.Win32;

namespace FancyEngine;

/// <summary>Nur Vordergrundzeit nach Prozessname. Keine Titel, Pfade, Tastendrücke oder Prozesslisten.</summary>
internal static class UsageTracker
{
    static readonly DispatcherTimer timer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(30) };
    static readonly string file = Path.Combine(Config.Dir, "usage.json");
    static UsageLedger data = new();
    static bool loaded, running, idle, locked, sleeping, game;
    static long last, savedAt;
    static uint pid;
    static IntPtr previousWindow;
    static string? name;
    static Task writer = Task.CompletedTask;
    internal static string? Error { get; private set; }

    [DllImport("kernel32.dll")] static extern bool QueryUnbiasedInterruptTime(out ulong time);
    static long Now => QueryUnbiasedInterruptTime(out var ticks) ? (long)(ticks / 10_000) : Environment.TickCount64;

    static void Load()
    {
        if (loaded) return;
        loaded = true;
        try
        {
            if (!File.Exists(file)) return;
            var saved = JsonSerializer.Deserialize<UsageLedger>(File.ReadAllText(file));
            if (saved?.Total?.Apps == null || saved.Daily == null || saved.Categories == null || saved.Games == null ||
                saved.Daily.Values.Any(d => d?.Apps == null)) throw new InvalidDataException();
            data = saved;
            data.Prune(DateOnly.FromDateTime(DateTime.Now));
        }
        catch (Exception ex)
        {
            Config.Log(ex);
            Error = "Statistik nicht lesbar. Die vorhandene Datei bleibt bis zum Zurücksetzen erhalten.";
        }
    }

    internal static void Apply()
    {
        if (Preview.Active || App.Exiting || running == Config.Current.TrackUsage) return;
        if (running) { Stop(); return; }
        Load();
        running = true;
        savedAt = last = Now;
        idle = Native.IdleTime().TotalMinutes >= 5;
        timer.Tick += Checkpoint;
        DesktopLayer.ForegroundChanged += Focus;
        App.Current.Activated += Activated;
        SystemEvents.SessionSwitch += Session;
        SystemEvents.PowerModeChanged += Power;
        timer.Start();
        Focus();
    }

    static void Activated(object? sender, EventArgs e) => Focus();

    static void Session(object sender, SessionSwitchEventArgs e)
    {
        if (e.Reason is not (SessionSwitchReason.SessionLock or SessionSwitchReason.SessionUnlock or
            SessionSwitchReason.ConsoleConnect or SessionSwitchReason.ConsoleDisconnect or
            SessionSwitchReason.RemoteConnect or SessionSwitchReason.RemoteDisconnect)) return;
        timer.Dispatcher.BeginInvoke(() =>
        {
            locked = e.Reason is SessionSwitchReason.SessionLock or SessionSwitchReason.ConsoleDisconnect or SessionSwitchReason.RemoteDisconnect;
            Focus();
            if (running && locked) Save();
        });
    }

    static void Power(object sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode == PowerModes.StatusChange) return;
        timer.Dispatcher.BeginInvoke(() =>
        {
            sleeping = e.Mode == PowerModes.Suspend;
            Focus();
            if (running && sleeping) Save();
        });
    }

    static void Tick()
    {
        long now = Now;
        long elapsed = Math.Max(0, now - last);
        last = now;
        long inactivity = (long)Native.IdleTime().TotalMilliseconds;
        data.Record(DateTime.Now, elapsed, name, UsageLedger.ActiveMs(elapsed, inactivity, idle), game, idle);
        idle = inactivity >= 300_000;
    }

    internal static void Focus()
    {
        if (!running) return;
        Tick();
        var window = Native.GetForegroundWindow();
        Native.GetWindowThreadProcessId(window, out uint id);
        if (locked || sleeping || App.Current.IsCovered || id == 0 || id == Environment.ProcessId)
        {
            name = null;
            pid = 0;
            return;
        }
        if (id != pid || previousWindow != window)
        {
            previousWindow = window;
            pid = id;
            name = null;
            try
            {
                using var process = Process.GetProcessById((int)id);
                string key = process.ProcessName.ToLowerInvariant();
                if (key is not ("" or "lockapp" or "logonui" or "searchhost" or "startmenuexperiencehost" or "shellexperiencehost")
                    && !(key == "explorer" && DesktopLayer.ClassName(window) is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd"))
                    name = key;
            }
            catch { pid = 0; }
        }
        game = name != null && string.Equals(PerformanceManager.ForegroundGame(), name, StringComparison.OrdinalIgnoreCase);
    }

    static void Checkpoint(object? sender, EventArgs e)
    {
        Focus();
        if (last - savedAt >= 120_000 && writer.IsCompleted) Save();
    }

    internal static UsageLedger Snapshot()
    {
        Load();
        if (running) Tick();
        return data;
    }

    internal static void SetCategory(string app, bool? isGame)
    {
        if (isGame.HasValue) data.Categories[app] = isGame.Value;
        else data.Categories.Remove(app);
        Save();
    }

    static void Save()
    {
        if (!loaded || Error != null) return;
        savedAt = last;
        data.Prune(DateOnly.FromDateTime(DateTime.Now));
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(data);
        writer = writer.ContinueWith(_ =>
        {
            try
            {
                Directory.CreateDirectory(Config.Dir);
                File.WriteAllBytes(file + ".tmp", bytes);
                File.Move(file + ".tmp", file, true);
            }
            catch (Exception ex) { Config.Log(ex); Error = "Statistik konnte nicht gespeichert werden."; }
        }, TaskScheduler.Default);
    }

    internal static void Reset()
    {
        writer.GetAwaiter().GetResult();
        try
        {
            File.Delete(file);
            File.Delete(file + ".tmp");
            Error = null;
            loaded = true;
            data = new();
            savedAt = last = Now;
        }
        catch (Exception ex) { Config.Log(ex); Error = "Statistik konnte nicht gelöscht werden."; }
    }

    internal static void Stop()
    {
        if (running)
        {
            Tick();
            running = false;
            timer.Stop();
            timer.Tick -= Checkpoint;
            DesktopLayer.ForegroundChanged -= Focus;
            App.Current.Activated -= Activated;
            SystemEvents.SessionSwitch -= Session;
            SystemEvents.PowerModeChanged -= Power;
            pid = 0;
            name = null;
            locked = sleeping = false;
            Save();
        }
        if (App.Exiting) writer.GetAwaiter().GetResult();
    }
}
