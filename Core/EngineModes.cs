using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;

namespace FancyEngine;

/// <summary>
/// Wechselt zwischen Standard (dieses Programm) und Performance (natives FancyEngine 2 im Unterordner "Performance").
/// Beide lesen dieselbe settings.json, es läuft immer nur einer. Gestartet wird immer FancyEngine.exe:
/// Ist Performance gewählt, reicht sie den Start weiter und beendet sich.
/// </summary>
public static class EngineModes
{
    const string PerformanceProcess = "FancyEngine2";
    static string PerformanceExe => Path.Combine(AppContext.BaseDirectory, "Performance", PerformanceProcess + ".exe");

    /// <summary>Welche Aufgabe dieser Prozess ohne eigenen Desktop erledigt, während Performance läuft.</summary>
    public static SoloTask Solo { get; private set; }
    /// <summary>Performance wollte nicht starten; dieser Start läuft ersatzweise im Standard-Modus.</summary>
    public static bool StartFailed { get; private set; }

    public static bool Available => File.Exists(PerformanceExe);
    public static bool PerformanceRunning => WithPerformance(_ => true);

    /// <summary>Privater Speicher des laufenden Modus in MB, 0 = läuft nicht.</summary>
    public static int MeasureMb(string mode)
    {
        if (mode == EngineModeRules.Performance) return WithPerformance(Mb);
        using var self = Process.GetCurrentProcess();
        return Mb(self);
    }

    static int Mb(Process p) => (int)(p.PrivateMemorySize64 / (1024 * 1024));

    static T? WithPerformance<T>(Func<Process, T> read)
    {
        var all = Process.GetProcessesByName(PerformanceProcess);
        try { return all.Length > 0 ? read(all[0]) : default; }
        catch { return default; } // gerade beendet
        finally { foreach (var p in all) p.Dispose(); }
    }

    /// <summary>
    /// Beantwortet einen Start, bevor WPF hochfährt. False: Dieser Prozess hat nichts mehr zu tun.
    /// </summary>
    public static bool Prepare(string[] args, ref Mutex? instance)
    {
        Config.Load();
        var action = EngineModeRules.Decide(Config.Current.EngineMode, Available, PerformanceRunning,
            WithPerformance(p => DateTime.Now - p.StartTime), args);
        if (action == StartAction.Standard)
        {
            // Installiert oder von Hand gestartet, obwohl Performance noch läuft: nie beide zugleich
            if (PerformanceRunning) StopPerformance();
            return true;
        }

        // FancyEngine 2 startet nur, wenn Version 1 nicht läuft
        try { instance?.ReleaseMutex(); } catch { }
        instance?.Dispose();
        instance = null;

        switch (action)
        {
            case StartAction.Nothing: return false;
            case StartAction.Update: return BeginSolo(SoloTask.UpdateCheck);
            case StartAction.Picker: return BeginSolo(SoloTask.Picker);
            case StartAction.TaskManager:
                if (!PerformanceRunning) StartPerformance();
                return BeginSolo(SoloTask.TaskManager);
        }
        if (StartPerformance()) return false; // nach Updates sucht FancyEngine 2 selbst

        StartFailed = true;
        Config.Current.EngineMode = EngineModeRules.Standard;
        Config.Save();
        instance = new Mutex(true, @"Local\FancyEngine.SingleInstance", out bool owns);
        return owns;
    }

    static bool BeginSolo(SoloTask task)
    {
        Solo = task;
        return true;
    }

    /// <summary>Startet FancyEngine 2 und wartet kurz ab, ob sie auch läuft.</summary>
    static bool StartPerformance()
    {
        try
        {
            // Der Autostart kommt oft vor dem Explorer; ohne ihn gibt es keinen Desktop zum Einhängen.
            for (int i = 0; i < 4500 && (Native.FindWindow("Progman", null) == IntPtr.Zero || Native.FindWindow("Shell_TrayWnd", null) == IntPtr.Zero); i++)
                Thread.Sleep(20);
            using var p = Process.Start(new ProcessStartInfo(PerformanceExe)
            { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(PerformanceExe)! });
            if (p == null) return false;
            try { p.PriorityClass = ProcessPriorityClass.Normal; } catch { }
            if (p.WaitForExit(6000) && p.ExitCode != 0) return false;
            Autostart.PointTo(PerformanceExe); // ab der nächsten Anmeldung ohne diesen Zwischenschritt
            return true;
        }
        catch (Exception ex) { Config.Log(ex); return false; }
    }

    /// <summary>Beendet FancyEngine 2 sauber (Desktopsymbole kommen zurück) und liefert ihren letzten Speicherwert.</summary>
    public static int StopPerformance()
    {
        int mb = MeasureMb(EngineModeRules.Performance);
        try
        {
            if (Available)
                using (var quit = Process.Start(new ProcessStartInfo(PerformanceExe, "--quit") { UseShellExecute = false }))
                    quit?.WaitForExit(3000);
        }
        catch (Exception ex) { Config.Log(ex); }
        foreach (var p in Process.GetProcessesByName(PerformanceProcess))
            using (p)
                try { if (!p.WaitForExit(8000)) p.Kill(); } catch { }
        return mb;
    }

    /// <summary>"--switched PID": wartet, bis der alte Prozess weg ist. "--switch-to-standard": löst FancyEngine 2 ab.</summary>
    public static void HandleSwitch(string[] args)
    {
        int at = Array.IndexOf(args, "--switched");
        if (at >= 0 && at + 1 < args.Length && int.TryParse(args[at + 1], out int pid))
            try { using var old = Process.GetProcessById(pid); old.WaitForExit(30000); } catch { }

        if (args.Contains("--switch-to-standard"))
        {
            int mb = StopPerformance();
            Config.Load();
            if (mb > 0) Config.Current.EngineMemory[EngineModeRules.Performance] = mb;
            Config.Current.EngineMode = EngineModeRules.Standard;
            Config.Save();
        }
    }

    /// <summary>Startet FancyEngine 2 nur zur Probe ("--check"): kein Fenster, nichts wird gespeichert.</summary>
    static string? ProbePerformance()
    {
        if (!Available) return EngineModeRules.Blocker(false, null);
        using var p = Process.Start(new ProcessStartInfo(PerformanceExe, "--check") { UseShellExecute = false });
        if (p == null) return EngineModeRules.Blocker(true, null);
        if (p.WaitForExit(15000)) return EngineModeRules.Blocker(true, p.ExitCode);
        try { p.Kill(); } catch { }
        return EngineModeRules.Blocker(true, null);
    }

    static bool _switching;

    public static string Current => Solo != SoloTask.None ? EngineModeRules.Performance : EngineModeRules.Standard;

    /// <summary>Wechselt den Modus. FancyEngine startet dafür kurz neu, aber erst wenn feststeht, dass der andere Modus läuft.</summary>
    public static async void Switch(string mode)
    {
        if (_switching || mode == Current || App.Current.IsLocked) return;
        _switching = true;
        try
        {
            var exe = Environment.ProcessPath!;
            if (mode == EngineModeRules.Standard)
            {
                Process.Start(new ProcessStartInfo(exe, "--switch-to-standard --no-boot") { UseShellExecute = false })?.Dispose();
            }
            else
            {
                if (await Task.Run(ProbePerformance) is { } blocker)
                {
                    MessageBox.Show($"{blocker}\n\nFancyEngine V1 läuft weiter.", "FancyEngine", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }
                if (App.Exiting || App.Current.IsLocked) return;
                Config.Current.EngineMemory[Current] = MeasureMb(Current);
                Config.Current.EngineMode = mode;
                Config.Save();
                Process.Start(new ProcessStartInfo(exe, $"--switched {Environment.ProcessId}") { UseShellExecute = false })?.Dispose();
            }
            App.Current.Quit();
        }
        catch (Exception ex)
        {
            Config.Log(ex);
            Config.Current.EngineMode = Current;
            Config.Save();
            MessageBox.Show($"Der Modus konnte nicht gewechselt werden.\n{ex.Message}", "FancyEngine", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally { _switching = false; }
    }

    /// <summary>Umschalter unten im Dock: öffnet die Auswahl zwischen V1 und V2.</summary>
    public static void OpenSwitch()
    {
        if (Available) ShowPicker();
        else MessageBox.Show(EngineModeRules.Blocker(false, null), "FancyEngine", MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    static EngineModeWindow? _window;

    public static EngineModeWindow ShowPicker()
    {
        if (_window == null)
        {
            _window = new EngineModeWindow();
            _window.Closed += (_, _) => _window = null;
            _window.Show();
        }
        _window.Activate();
        return _window;
    }

    /// <summary>Zeigt die Auswahl einmal nach dem Update bzw. der Installation, sobald nichts anderes im Weg ist.</summary>
    public static void OfferOnce(Func<bool> free)
    {
        if (Preview.Active || !Available || (Config.Current.EngineModeOffered && !StartFailed)) return;
        var timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(1.5) };
        timer.Tick += (_, _) =>
        {
            if (App.Exiting) { timer.Stop(); return; }
            if (!free()) return;
            timer.Stop();
            Config.Current.EngineModeOffered = true;
            Config.Save();
            ShowPicker();
        };
        timer.Start();
    }
}
