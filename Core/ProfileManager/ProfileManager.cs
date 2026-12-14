using System;
using System.Diagnostics;
using System.Linq;

namespace FancyEngine;

internal static class ProfileManager
{
    internal static volatile DesktopProfile Current = new();
    public static string Active { get; private set; } = "";
    public static string? Manual { get; private set; }
    public static event Action? Changed;
    static string foreground = "";
    static bool game;
    static bool busy;
    static bool? adaptive;
    static ProfileOptions? lastOptions;

    internal static void Choose(string? id)
    {
        Manual = id;
        Evaluate();
    }

    internal static void Evaluate()
    {
        if (busy || App.Exiting || App.Current.IsCovered || Preview.Active) return;
        busy = true;
        try
        {
            var options = Config.Current.Profiles;
            if (lastOptions != null && !ReferenceEquals(options, lastOptions)) Manual = null;
            lastOptions = options;
            DesktopEvents.Listen(options.Automatic && Manual == null);
            var context = options.Automatic && Manual == null ? ReadContext(options) : default;
            string next = ProfileRules.Select(options, Manual, context);
            var effects = next == "" ? new DesktopProfile() : options.Profiles[next] with { };
            bool adaptiveChanged = adaptive != options.AdaptiveScenes;
            adaptive = options.AdaptiveScenes;
            if (next == Active && Current == effects)
            {
                if (adaptiveChanged) DesktopLayer.RefreshSurfaces();
                return;
            }

            var before = Current;
            bool switching = next != Active;
            Active = next;
            Current = effects;
            if (switching || before.OutputId != effects.OutputId || before.Volume != effects.Volume)
                Run(() => ProfileAudio.Apply(effects));
            if (switching || before.WindowApps != effects.WindowApps || before.Monitor != effects.Monitor || before.Split != effects.Split)
                Run(() => ProfileWindows.Apply(effects, switching));
            if (before.PauseWidgets != effects.PauseWidgets || before.HideDock != effects.HideDock)
                Run(App.Current.ApplyWidgets);
            if (effects.Quiet) Run(ToastHost.CloseAll);
            Run(DesktopLayer.RefreshSurfaces);
            Run(WindowSwipeEngine.Apply);
            Run(WobblyWindowEngine.Apply);
            RgbEngine.Apply();
            KeyboardRgbEngine.Apply();
            Changed?.Invoke();
        }
        catch (Exception ex) { Config.Log(ex); }
        finally { busy = false; }
    }

    static ProfileContext ReadContext(ProfileOptions options)
    {
        Native.GetWindowThreadProcessId(Native.GetForegroundWindow(), out var pid);
        // Die eigene Oberfläche darf das zuletzt aktive Profil nicht verdrängen.
        if (pid != Environment.ProcessId)
        {
            foreground = "";
            try
            {
                using var process = Process.GetProcessById((int)pid);
                foreground = process.ProcessName;
            }
            catch (ArgumentException) { }
            game = PerformanceManager.ForegroundGame() != null;
        }
        int battery = Native.GetSystemPowerStatus(out var power) && power.ACLineStatus == 0 ? power.BatteryLifePercent : -1;
        string audio = options.Rules.Any(r => r.Enabled && r.Trigger == "audio")
            ? string.Join("\n", VolumeEngine.Outputs().Select(x => x.Name)) : "";
        return new(foreground, game, battery, TimeOnly.FromDateTime(DateTime.Now), audio);
    }

    static void Run(Action action)
    {
        try { action(); } catch (Exception ex) { Config.Log(ex); }
    }

    internal static void Stop()
    {
        DesktopEvents.Listen(false);
        Run(ProfileWindows.Restore);
        Run(ProfileAudio.Restore);
    }
}
