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
public static partial class VolumeEngine
{
    public sealed record AppVolume(string Name, int Pid, float Volume, bool Muted);
    public sealed record BoostInfo(string Name, float Db, float MinDb, float MaxDb);

    static Timer? _keep;
    static readonly object EnumLock = new();
    static readonly object KeepLock = new();
    static readonly object ApoLock = new();
    static volatile bool _shuttingDown;
    static MMDeviceEnumerator? _sharedEnum;

    static MMDeviceEnumerator GetEnumeratorLocked() => _sharedEnum ??= new MMDeviceEnumerator();

    public static void Shutdown()
    {
        _shuttingDown = true;
        lock (KeepLock)
        {
            _keep?.Dispose();
            _keep = null;
        }
        lock (EnumLock)
        {
            try { _sharedEnum?.Dispose(); } catch { }
            _sharedEnum = null;
        }
    }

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

    /// <summary>Liest Lautstärke &amp; Mute einer App nach Namen (z. B. „Spotify“), sonst Gesamtlautstärke.</summary>
    public static (float Volume, bool Muted, bool MatchedApp) GetPlayerVolume(string? appHint)
    {
        (float Volume, bool Muted, bool MatchedApp) res = (GetOutput(), false, false);
        WithDefault(DataFlow.Render, d =>
        {
            if (!string.IsNullOrWhiteSpace(appHint))
            {
                var mgr = d.AudioSessionManager;
                mgr.RefreshSessions();
                for (int i = 0; i < mgr.Sessions.Count; i++)
                {
                    try
                    {
                        var s = mgr.Sessions[i];
                        if (s.State == NAudio.CoreAudioApi.Interfaces.AudioSessionState.AudioSessionStateExpired) continue;
                        var name = SessionName(s, (int)s.GetProcessID);
                        if (name.Contains(appHint, StringComparison.OrdinalIgnoreCase))
                        {
                            res = (s.SimpleAudioVolume.Volume, s.SimpleAudioVolume.Mute, true);
                            return true;
                        }
                    }
                    catch { }
                }
            }
            res = (d.AudioEndpointVolume.MasterVolumeLevelScalar, d.AudioEndpointVolume.Mute, false);
            return true;
        });
        return res;
    }

    /// <summary>Setzt Lautstärke (und optional Mute) für eine App nach Namen (z. B. „Spotify“), sonst Gesamtlautstärke.</summary>
    public static void SetPlayerVolume(string? appHint, float? volume, bool? mute = null) => WithDefault(DataFlow.Render, d =>
    {
        bool found = false;
        if (!string.IsNullOrWhiteSpace(appHint))
        {
            var mgr = d.AudioSessionManager;
            mgr.RefreshSessions();
            for (int i = 0; i < mgr.Sessions.Count; i++)
            {
                try
                {
                    var s = mgr.Sessions[i];
                    if (s.State == NAudio.CoreAudioApi.Interfaces.AudioSessionState.AudioSessionStateExpired) continue;
                    var name = SessionName(s, (int)s.GetProcessID);
                    if (!name.Contains(appHint, StringComparison.OrdinalIgnoreCase)) continue;
                    if (volume.HasValue)
                    {
                        s.SimpleAudioVolume.Volume = Math.Clamp(volume.Value, 0f, 1f);
                        if (volume.Value > 0 && !mute.HasValue) s.SimpleAudioVolume.Mute = false;
                    }
                    if (mute.HasValue) s.SimpleAudioVolume.Mute = mute.Value;
                    found = true;
                }
                catch { }
            }
        }
        if (!found)
        {
            if (volume.HasValue)
            {
                d.AudioEndpointVolume.MasterVolumeLevelScalar = Math.Clamp(volume.Value, 0f, 1f);
                if (volume.Value > 0 && !mute.HasValue) d.AudioEndpointVolume.Mute = false;
            }
            if (mute.HasValue) d.AudioEndpointVolume.Mute = mute.Value;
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

    // ---------------- System-Sound-Booster (0 % – 600 %, wie Sound Ultimate für den ganzen PC) ----------------
    public const float BoostMaxDb = 24f;
    public const double SoundBoostMaxPercent = 600.0;
    const string BoostFile = "fancyengine-boost.txt";
    const string EqApoClsid = "{EACD2258-FCAC-4FF4-B36D-419E924A6D79}";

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

    /// <summary>
    /// Erkennt die exakte Equalizer-APO-Stage ("pre-mix" für SFX/LFX oder "post-mix" für MFX/EFX/GFX)
    /// auf dem aktuellen Standardgerät, damit Filter niemals ins Leere laufen.
    /// </summary>
    public static string? DetectApoStage(DataFlow flow = DataFlow.Render)
    {
        try
        {
            var id = WithDefault(flow, d => d.ID);
            if (string.IsNullOrWhiteSpace(id)) return null;
            var guid = id[(id.LastIndexOf('.') + 1)..];
            string sub = flow == DataFlow.Render ? "Render" : "Capture";
            using var fx = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64)
                .OpenSubKey($@"SOFTWARE\Microsoft\Windows\CurrentVersion\MMDevices\Audio\{sub}\{guid}\FxProperties");
            if (fx != null)
            {
                bool hasPre = IsEqApo(fx.GetValue("{d04e05a6-594b-4fb6-a80d-01af5eed7d1d},5")) ||
                              IsEqApo(fx.GetValue("{d04e05a6-594b-4fb6-a80d-01af5eed7d1d},1"));
                bool hasPost = IsEqApo(fx.GetValue("{d04e05a6-594b-4fb6-a80d-01af5eed7d1d},6")) ||
                               IsEqApo(fx.GetValue("{d04e05a6-594b-4fb6-a80d-01af5eed7d1d},7")) ||
                               IsEqApo(fx.GetValue("{d04e05a6-594b-4fb6-a80d-01af5eed7d1d},2"));
                if (flow == DataFlow.Capture) return (hasPre || hasPost) ? "capture" : null;
                if (hasPre) return "pre-mix";
                if (hasPost) return "post-mix";
            }

            // Fallback: Child-APOs-Schlüssel prüfen
            using var child = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64)
                .OpenSubKey($@"SOFTWARE\EqualizerAPO\Child APOs\{guid}");
            if (child != null)
            {
                if (flow == DataFlow.Capture) return "capture";
                var pre = child.GetValue("PreMixChild") as string;
                var post = child.GetValue("PostMixChild") as string;
                if (!string.IsNullOrEmpty(pre)) return "pre-mix";
                if (!string.IsNullOrEmpty(post)) return "post-mix";
                return "pre-mix";
            }
            return null;
        }
        catch { return null; }
    }

    static bool IsEqApo(object? val)
    {
        if (val is string s) return s.Contains(EqApoClsid, StringComparison.OrdinalIgnoreCase);
        if (val is string[] arr)
        {
            foreach (var item in arr)
                if (item.Contains(EqApoClsid, StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    /// <summary>Prüft, ob Equalizer APO auf dem aktuellen Standard-Gerät wirklich eingehängt ist.</summary>
    public static bool IsApoEnabledOnDefault(DataFlow flow = DataFlow.Render) => DetectApoStage(flow) != null;

    /// <summary>Öffnet den Equalizer-APO-DeviceSelector (v1.4+) bzw. Configurator, um ein neues Headset/Gerät anzuhaken.</summary>
    public static void OpenApoConfigurator()
    {
        try
        {
            var dir = ApoConfigDir();
            var root = dir != null ? System.IO.Path.GetDirectoryName(dir) : System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "EqualizerAPO");
            var exe = System.IO.Path.Combine(root ?? "", "DeviceSelector.exe");
            if (!System.IO.File.Exists(exe)) exe = System.IO.Path.Combine(root ?? "", "Configurator.exe");
            if (System.IO.File.Exists(exe))
                Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true, Verb = "runas" });
        }
        catch (Exception ex) { Config.Log(ex); }
    }

    /// <summary>Rechnet Prozent (0 % – 600 %) wie Web Audio GainNode in Dezibel um.</summary>
    public static double PercentToDb(double percent)
    {
        if (percent <= 0.5) return -120.0;
        return 20.0 * Math.Log10(percent / 100.0);
    }

    /// <summary>
    /// Schreibt den System-Sound-Booster für das aktuelle Ausgabegerät (exakte Stage: pre-mix oder post-mix)
    /// und Mikrofon (Stage: capture). Wirkt live innerhalb von Millisekunden für den gesamten PC.
    /// </summary>
    public static string? ApplyBoost()
    {
        var dir = ApoConfigDir();
        if (dir == null) return "Equalizer APO ist nicht installiert.";
        var s = Config.Current;
        lock (ApoLock)
        try
        {
            string renderStage = DetectApoStage(DataFlow.Render) ?? "pre-mix";
            double pct = Math.Clamp(s.SoundBoostPercent, 0, SoundBoostMaxPercent);
            double bassDb = Math.Clamp(s.SoundBassBoostDb, 0, 12);
            float micDb = Math.Clamp(s.BoostMicDb, 0, BoostMaxDb);

            var sb = new System.Text.StringBuilder();
            sb.AppendLine("# Von FancyEngine verwaltet (Einstellungen -> Lautstärke -> Sound-Booster). Nicht von Hand ändern.");

            if (s.SoundBoostEnabled)
            {
                sb.AppendLine($"Stage: {renderStage}");
                sb.AppendLine("Device: all");

                if (pct <= 0.5)
                {
                    sb.AppendLine("Preamp: -120.0 dB");
                }
                else
                {
                    double db = PercentToDb(pct);
                    if (Math.Abs(db) > 0.05)
                        sb.AppendLine(FormattableString.Invariant($"Preamp: {db:0.0} dB"));
                }

                if (bassDb > 0.1)
                {
                    sb.AppendLine(FormattableString.Invariant($"Filter: ON LS Fc 90 Hz Gain {bassDb:0.0} dB"));
                }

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

            sb.AppendLine($"Stage: {renderStage}");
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
        _shuttingDown = false;
        var s = Config.Current;
        if (ApoConfigDir() != null) ApplyBoost();
        bool on = s.VolumeKeepMax || s.VolumeKeepMicMax;
        lock (KeepLock)
        {
            if (on && _keep == null) _keep = new Timer(_ => Keep(), null, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(4));
            else if (!on && _keep != null) { _keep.Dispose(); _keep = null; }
        }
    }

    static int _keeping;
    static void Keep()
    {
        if (_shuttingDown || Interlocked.Exchange(ref _keeping, 1) == 1) return;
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
        lock (EnumLock)
        {
            try
            {
                var en = GetEnumeratorLocked();
                if (!en.HasDefaultAudioEndpoint(flow, Role.Multimedia)) return default;
                using var d = en.GetDefaultAudioEndpoint(flow, Role.Multimedia);
                return f(d);
            }
            catch (Exception ex)
            {
                try { _sharedEnum?.Dispose(); } catch { }
                _sharedEnum = null;
                Config.Log(ex);
                return default;
            }
        }
    }

    static void ForEachActive(DataFlow flow, Action<MMDevice> f)
    {
        lock (EnumLock)
        {
            try
            {
                var en = GetEnumeratorLocked();
                foreach (var d in en.EnumerateAudioEndPoints(flow, DeviceState.Active))
                {
                    try { f(d); } catch (Exception ex) { Config.Log(ex); }
                    finally { d.Dispose(); }
                }
            }
            catch (Exception ex)
            {
                try { _sharedEnum?.Dispose(); } catch { }
                _sharedEnum = null;
                Config.Log(ex);
            }
        }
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
