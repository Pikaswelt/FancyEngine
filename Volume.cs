using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using Microsoft.Win32;
using NAudio.CoreAudioApi;
using NAudio.Wasapi.CoreAudioApi;

namespace FancyEngine;

/// <summary>
/// Lautstärke des ganzen PCs: Ausgabe (Headset/Lautsprecher), jede App einzeln und das Mikrofon
/// inklusive Mikrofon-Verstärkung (Boost). Optional hält ein Hintergrund-Timer alles auf Maximum.
/// </summary>
public static class VolumeEngine
{
    public sealed record AppVolume(string Name, int Pid, float Volume, bool Muted);
    public sealed record BoostInfo(string Name, float Db, float MinDb, float MaxDb);

    static Timer? _keep;

    // ---------------- Ausgabe ----------------
    public static string OutputName() => WithDefault(DataFlow.Render, d => d.FriendlyName) ?? "Kein Ausgabegerät";
    public static float GetOutput() => WithDefault(DataFlow.Render, d => d.AudioEndpointVolume.MasterVolumeLevelScalar);

    public static void SetOutput(float v) => WithDefault(DataFlow.Render, d =>
    {
        d.AudioEndpointVolume.MasterVolumeLevelScalar = Math.Clamp(v, 0f, 1f);
        if (v > 0) d.AudioEndpointVolume.Mute = false;
        return true;
    });

    public static List<AppVolume> GetApps()
    {
        var list = new List<AppVolume>();
        WithDefault(DataFlow.Render, d =>
        {
            var mgr = d.AudioSessionManager;
            mgr.RefreshSessions();
            var seen = new HashSet<int>();
            for (int i = 0; i < mgr.Sessions.Count; i++)
            {
                try
                {
                    var s = mgr.Sessions[i];
                    if (s.State == NAudio.CoreAudioApi.Interfaces.AudioSessionState.AudioSessionStateExpired) continue;
                    int pid = (int)s.GetProcessID;
                    if (!seen.Add(pid)) continue;
                    list.Add(new AppVolume(SessionName(s, pid), pid, s.SimpleAudioVolume.Volume, s.SimpleAudioVolume.Mute));
                }
                catch { }
            }
            return true;
        });
        list.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase));
        return list;
    }

    public static void SetApp(int pid, float v) => WithDefault(DataFlow.Render, d =>
    {
        var mgr = d.AudioSessionManager;
        mgr.RefreshSessions();
        for (int i = 0; i < mgr.Sessions.Count; i++)
        {
            try
            {
                var s = mgr.Sessions[i];
                if ((int)s.GetProcessID != pid) continue;
                s.SimpleAudioVolume.Volume = Math.Clamp(v, 0f, 1f);
                if (v > 0) s.SimpleAudioVolume.Mute = false;
            }
            catch { }
        }
        return true;
    });

    /// <summary>Alle Ausgabegeräte und alle Apps darauf auf 100 % und Stummschaltung aus.</summary>
    public static int MaxAllOutputs()
    {
        int apps = 0;
        ForEachActive(DataFlow.Render, d =>
        {
            d.AudioEndpointVolume.MasterVolumeLevelScalar = 1f;
            d.AudioEndpointVolume.Mute = false;
            try
            {
                var mgr = d.AudioSessionManager;
                mgr.RefreshSessions();
                for (int i = 0; i < mgr.Sessions.Count; i++)
                {
                    try
                    {
                        var s = mgr.Sessions[i].SimpleAudioVolume;
                        if (s.Volume < 0.999f) s.Volume = 1f;
                        if (s.Mute) s.Mute = false;
                        apps++;
                    }
                    catch { }
                }
            }
            catch { }
        });
        return apps;
    }

    // ---------------- Mikrofon ----------------
    public static string MicName() => WithDefault(DataFlow.Capture, d => d.FriendlyName) ?? "Kein Mikrofon";
    public static float GetMic() => WithDefault(DataFlow.Capture, d => d.AudioEndpointVolume.MasterVolumeLevelScalar);

    public static void SetMic(float v) => WithDefault(DataFlow.Capture, d =>
    {
        d.AudioEndpointVolume.MasterVolumeLevelScalar = Math.Clamp(v, 0f, 1f);
        if (v > 0) d.AudioEndpointVolume.Mute = false;
        return true;
    });

    /// <summary>Verstärkungs-Stufen (z. B. „Mikrofonverstärkung“ +10/+20/+30 dB) des Standard-Mikrofons.</summary>
    public static List<BoostInfo> GetMicBoost()
    {
        var list = new List<BoostInfo>();
        WithDefault(DataFlow.Capture, d =>
        {
            foreach (var (name, lvl) in Levels(d))
            {
                try
                {
                    lvl.GetLevelRange(0, out var min, out var max, out _);
                    list.Add(new BoostInfo(name, lvl.GetLevel(0), min, max));
                }
                catch { }
            }
            return true;
        });
        return list;
    }

    public static void SetMicBoost(string name, float db) => WithDefault(DataFlow.Capture, d =>
    {
        foreach (var (n, lvl) in Levels(d))
            if (n == name) try { lvl.SetLevelUniform(db); } catch { }
        return true;
    });

    /// <summary>Alle Mikrofone auf 100 % und jede Verstärkungsstufe auf ihr Maximum.</summary>
    public static void MaxAllMics(bool boost)
    {
        ForEachActive(DataFlow.Capture, d =>
        {
            if (d.AudioEndpointVolume.MasterVolumeLevelScalar < 0.999f) d.AudioEndpointVolume.MasterVolumeLevelScalar = 1f;
            if (d.AudioEndpointVolume.Mute) d.AudioEndpointVolume.Mute = false;
            if (!boost) return;
            foreach (var (_, lvl) in Levels(d))
            {
                try
                {
                    lvl.GetLevelRange(0, out _, out var max, out _);
                    if (lvl.GetLevel(0) < max - 0.01f) lvl.SetLevelUniform(max);
                }
                catch { }
            }
        });
    }

    // ---------------- Windows-Absenkung bei Anrufen ----------------
    const string DuckKey = @"Software\Microsoft\Multimedia\Audio";

    /// <summary>true = Windows senkt andere Töne bei Anrufen NICHT ab („Nichts unternehmen“).</summary>
    public static bool DuckingOff
    {
        get
        {
            try
            {
                using var k = Registry.CurrentUser.OpenSubKey(DuckKey);
                return k?.GetValue("UserDuckingPreference") is int v && v == 3;
            }
            catch { return false; }
        }
        set
        {
            try
            {
                using var k = Registry.CurrentUser.CreateSubKey(DuckKey);
                k.SetValue("UserDuckingPreference", value ? 3 : 1, RegistryValueKind.DWord);
            }
            catch (Exception ex) { Config.Log(ex); }
        }
    }

    // ---------------- Booster über 100 % (Equalizer APO) ----------------
    public const float BoostMaxDb = 24f;
    const string BoostFile = "fancyengine-boost.txt";

    /// <summary>Konfigurationsordner von Equalizer APO oder null, wenn es nicht installiert ist.</summary>
    public static string? ApoConfigDir()
    {
        try
        {
            using var k = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64).OpenSubKey(@"SOFTWARE\EqualizerAPO");
            var dir = k?.GetValue("ConfigPath") as string;
            if (!string.IsNullOrWhiteSpace(dir) && System.IO.Directory.Exists(dir)) return dir;
        }
        catch { }
        var def = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "EqualizerAPO", "config");
        return System.IO.Directory.Exists(def) ? def : null;
    }

    /// <summary>Prüft, ob Equalizer APO auf dem aktuellen Standard-Gerät überhaupt eingehängt ist.</summary>
    public static bool IsApoEnabledOnDefault(DataFlow flow = DataFlow.Render)
    {
        try
        {
            var id = WithDefault(flow, d => d.ID);
            if (string.IsNullOrWhiteSpace(id)) return false;
            var guid = id[(id.LastIndexOf('.') + 1)..];
            using var k = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64)
                .OpenSubKey($@"SOFTWARE\EqualizerAPO\Child APOs\{guid}");
            return k != null;
        }
        catch { return false; }
    }

    /// <summary>Öffnet den Equalizer-APO-Configurator, um ein neues Headset/Gerät anzuhaken.</summary>
    public static void OpenApoConfigurator()
    {
        try
        {
            var dir = ApoConfigDir();
            var root = dir != null ? System.IO.Path.GetDirectoryName(dir) : System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "EqualizerAPO");
            var exe = System.IO.Path.Combine(root ?? "", "Configurator.exe");
            if (System.IO.File.Exists(exe))
                Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true, Verb = "runas" });
        }
        catch (Exception ex) { Config.Log(ex); }
    }

    /// <summary>
    /// Schreibt die Verstärkung für alle Ausgabegeräte (Stage: post-mix) und Mikrofone (Stage: capture).
    /// Equalizer APO lädt die Datei sofort neu – auch nach Gerätewechsel ohne GUID-Probleme.
    /// Rückgabe: null = ok, sonst Fehlermeldung.
    /// </summary>
    public static string? ApplyBoost()
    {
        var dir = ApoConfigDir();
        if (dir == null) return "Equalizer APO ist nicht installiert.";
        var s = Config.Current;
        try
        {
            float outDb = Math.Clamp(s.BoostOutputDb, 0, BoostMaxDb);
            float micDb = Math.Clamp(s.BoostMicDb, 0, BoostMaxDb);
            var sb = new System.Text.StringBuilder();
            sb.AppendLine("# Von FancyEngine verwaltet (Einstellungen -> Lautstärke -> Booster). Nicht von Hand ändern.");

            if (outDb > 0.05f || s.BoostLoudness)
            {
                sb.AppendLine("Stage: post-mix");
                sb.AppendLine("Device: all");
                if (outDb > 0.05f)
                    sb.AppendLine(FormattableString.Invariant($"Preamp: {outDb:0.0} dB"));
                if (s.BoostLoudness)
                {
                    // Hebt Stimmen, Präsenz und leise YouTube-Videos an, damit sie ähnlich laut wirken wie Musik
                    sb.AppendLine("Filter: ON PK Fc 120 Hz Gain 2.0 dB Q 0.7");
                    sb.AppendLine("Filter: ON PK Fc 1200 Hz Gain 3.0 dB Q 0.8");
                    sb.AppendLine("Filter: ON PK Fc 3500 Hz Gain 3.5 dB Q 0.9");
                    sb.AppendLine("Filter: ON HS Fc 8000 Hz Gain 1.5 dB");
                }
            }
            if (micDb > 0.05f)
            {
                sb.AppendLine("Stage: capture");
                sb.AppendLine("Device: all");
                sb.AppendLine(FormattableString.Invariant($"Preamp: {micDb:0.0} dB"));
            }
            sb.AppendLine("Stage: post-mix");
            sb.AppendLine("Device: all");
            System.IO.File.WriteAllText(System.IO.Path.Combine(dir, BoostFile), sb.ToString());

            // Einmalig in die Haupt-Konfiguration einhängen
            var main = System.IO.Path.Combine(dir, "config.txt");
            var text = System.IO.File.Exists(main) ? System.IO.File.ReadAllText(main) : "";
            if (!text.Contains(BoostFile, StringComparison.OrdinalIgnoreCase))
            {
                var add = (text.Length > 0 && !text.EndsWith("\n") ? Environment.NewLine : "") + "Include: " + BoostFile + Environment.NewLine;
                System.IO.File.AppendAllText(main, add);
            }
            return null;
        }
        catch (UnauthorizedAccessException) { return "Kein Schreibzugriff auf den Equalizer-APO-Ordner."; }
        catch (Exception ex) { Config.Log(ex); return ex.Message; }
    }

    /// <summary>Gibt Benutzern einmalig Schreibrechte auf den Konfigurationsordner (Windows fragt nach Admin-Rechten).</summary>
    public static void GrantApoAccess()
    {
        var dir = ApoConfigDir();
        if (dir == null) return;
        try
        {
            var p = Process.Start(new ProcessStartInfo("icacls.exe", $"\"{dir}\" /grant *S-1-5-32-545:(OI)(CI)M")
            { UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden });
            p?.WaitForExit(15000);
        }
        catch (Exception ex) { Config.Log(ex); }
    }

    /// <summary>Spielt einen kurzen Windows-Klang ab, damit man den Booster sofort hören kann.</summary>
    public static void PlayTestTone()
    {
        try { System.Media.SystemSounds.Asterisk.Play(); } catch { }
    }

    // ---------------- Automatik ----------------
    /// <summary>Startet/stoppt den Timer, der Ausgabe, Apps und Mikrofon auf Maximum hält, und wendet den Booster an.</summary>
    public static void Apply()
    {
        var s = Config.Current;
        if (ApoConfigDir() != null) ApplyBoost();
        bool on = s.VolumeKeepMax || s.VolumeKeepMicMax;
        if (on && _keep == null) _keep = new Timer(_ => Keep(), null, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(4));
        else if (!on && _keep != null) { _keep.Dispose(); _keep = null; }
    }

    static int _keeping;
    static void Keep()
    {
        if (Interlocked.Exchange(ref _keeping, 1) == 1) return;
        try
        {
            var s = Config.Current;
            if (s.VolumeKeepMax) MaxAllOutputs();
            if (s.VolumeKeepMicMax) MaxAllMics(s.VolumeKeepMicBoost);
        }
        catch (Exception ex) { Config.Log(ex); }
        finally { _keeping = 0; }
    }

    // ---------------- Helfer ----------------
    static T? WithDefault<T>(DataFlow flow, Func<MMDevice, T> f)
    {
        try
        {
            using var en = new MMDeviceEnumerator();
            if (!en.HasDefaultAudioEndpoint(flow, Role.Multimedia)) return default;
            using var d = en.GetDefaultAudioEndpoint(flow, Role.Multimedia);
            return f(d);
        }
        catch (Exception ex) { Config.Log(ex); return default; }
    }

    static void ForEachActive(DataFlow flow, Action<MMDevice> f)
    {
        try
        {
            using var en = new MMDeviceEnumerator();
            foreach (var d in en.EnumerateAudioEndPoints(flow, DeviceState.Active))
            {
                try { f(d); } catch (Exception ex) { Config.Log(ex); }
                finally { d.Dispose(); }
            }
        }
        catch (Exception ex) { Config.Log(ex); }
    }

    static string SessionName(AudioSessionControl s, int pid)
    {
        if (s.IsSystemSoundsSession) return "Systemklänge";
        try
        {
            using var p = Process.GetProcessById(pid);
            string name = p.ProcessName;
            try
            {
                var desc = p.MainModule?.FileVersionInfo.FileDescription;
                if (!string.IsNullOrWhiteSpace(desc)) name = desc!;
            }
            catch { } // z. B. Prozess mit Admin-Rechten
            return name;
        }
        catch { }
        var dn = s.DisplayName;
        return string.IsNullOrWhiteSpace(dn) || dn.StartsWith("@") ? $"App {pid}" : dn;
    }

    /// <summary>Lautstärke-Knoten im Signalweg des Geräts (beim Mikrofon u. a. die Verstärkung).</summary>
    static List<(string Name, AudioVolumeLevel Level)> Levels(MMDevice d)
    {
        var list = new List<(string, AudioVolumeLevel)>();
        try
        {
            var topo = d.DeviceTopology;
            if (topo.ConnectorCount == 0) return list;
            var conn = topo.GetConnector(0);
            if (!conn.IsConnected) return list;
            var start = conn.ConnectedTo.Part;
            var seen = new HashSet<string>();
            var stack = new Stack<Part>();
            stack.Push(start);
            while (stack.Count > 0 && seen.Count < 64)
            {
                var p = stack.Pop();
                string id;
                try { id = p.GlobalId; } catch { continue; }
                if (!seen.Add(id)) continue;
                try
                {
                    var lvl = p.AudioVolumeLevel;
                    if (lvl != null && lvl.ChannelCount > 0)
                    {
                        var name = string.IsNullOrWhiteSpace(p.Name) ? "Pegel" : p.Name;
                        list.Add((name, lvl));
                    }
                }
                catch { }
                try
                {
                    var inc = p.PartsIncoming;
                    for (uint i = 0; i < inc.Count; i++) stack.Push(inc[i]);
                }
                catch { }
            }
        }
        catch { }
        return list;
    }
}
