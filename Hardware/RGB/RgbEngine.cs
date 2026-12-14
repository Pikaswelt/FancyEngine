using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Media;
using Microsoft.Win32;
using WF = System.Windows.Forms;

namespace FancyEngine;

/// <summary>
/// Steuert die PC-Beleuchtung direkt über den MSI Mystic Light USB-HID-Controller (VID 0x0DB0, 761-Byte-Protokoll,
/// u. a. MSI PRO B850-S WIFI6E / MS-7E80 &amp; 800er-Serie) – ohne MSI Center und ohne Adminrechte.
/// Unterstützt Statische Farben, Akzent-Sync, weiche Verläufe, Atmen, Regenbogen und Live-Gaming-Mode.
/// </summary>
public static class RgbEngine
{
    public static readonly (string Key, string Name, Color[] Stops)[] GradientPresets =
    [
        ("cyberpunk", "Cyberpunk Neon", [C(0xFF, 0x2A, 0x85), C(0xBF, 0x5A, 0xF2), C(0x00, 0xE5, 0xFF)]),
        ("sakura",    "Sakura Night",   [C(0xFF, 0x6F, 0xAE), C(0xFF, 0xB8, 0xD9), C(0x9D, 0x6B, 0xFF)]),
        ("ocean",     "Deep Ocean",     [C(0x00, 0x48, 0xFF), C(0x00, 0xC6, 0xFF), C(0x00, 0xFF, 0xC8)]),
        ("sunset",    "Miami Sunset",   [C(0xFF, 0x3B, 0x30), C(0xFF, 0x8C, 0x00), C(0xFF, 0x2E, 0x93)]),
        ("aurora",    "Aurora Borealis",[C(0x00, 0xFF, 0x87), C(0x00, 0xD2, 0xFF), C(0x7C, 0x5C, 0xFF)]),
        ("fire",      "Inferno",        [C(0xFF, 0x10, 0x00), C(0xFF, 0x6A, 0x00), C(0xFF, 0xD4, 0x00)]),
        ("rainbow",   "Regenbogen",     [C(0xFF, 0x00, 0x40), C(0xFF, 0x99, 0x00), C(0x30, 0xFF, 0x50), C(0x00, 0xD0, 0xFF), C(0x88, 0x30, 0xFF)]),
        ("custom",    "Eigener Verlauf",[]),
    ];

    static Color C(byte r, byte g, byte b) => Color.FromRgb(r, g, b);

    static readonly object SyncLock = new();
    static MsiHid761? _hid;
    static Thread? _worker;
    static volatile bool _running;
    static volatile bool _dirty = true;
    static readonly AutoResetEvent _wake = new(false);

    public static bool HardwareFound { get; private set; }
    public static string DeviceLabel { get; private set; } = "Suche MSI-Controller …";
    public static int ActiveZoneCount { get; private set; }
    public static bool MsiConflictActive { get; private set; }
    public static bool GamingActiveNow { get; private set; }
    public static string? ActiveGameProcess { get; private set; }
    public static Color[] LivePreviewColors { get; private set; } = [C(0xBF, 0x5A, 0xF2), C(0x7C, 0x5C, 0xFF), C(0x38, 0xC6, 0xF4)];

    public static event Action? StateChanged;

    // Bekannte Nicht-Spiele im Vollbild (Browser, Explorer, Lockscreen usw.) für Auto-Gaming-Switch ignorieren
    static readonly HashSet<string> NonGameProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "explorer", "FancyEngine", "LockApp", "SearchHost", "StartMenuExperienceHost",
        "ShellExperienceHost", "ApplicationFrameHost", "dwm", "Taskmgr"
    };

    public static void Init()
    {
        RefreshMsiConflict();
        if (Config.Current.RgbEnabled && !string.Equals(Config.Current.RgbMode, "off", StringComparison.OrdinalIgnoreCase) && MsiConflictActive)
            TryStopMsiConflict(allowElevation: false);

        lock (SyncLock)
        {
            ProbeHardwareLocked();
            if (!_running)
            {
                _running = true;
                SystemEvents.PowerModeChanged += OnPowerModeChanged;
                _worker = new Thread(Loop) { IsBackground = true, Name = "FancyEngine.RGB", Priority = ThreadPriority.BelowNormal };
                _worker.Start();
            }
        }
        Apply();
    }

    public static void Reprobe()
    {
        if (App.Exiting) return;
        RefreshMsiConflict();
        lock (SyncLock)
        {
            if (App.Exiting) return;
            _hid?.Dispose();
            _hid = null;
            ProbeHardwareLocked();
        }
        Apply();
        NotifyUi();
    }

    /// <summary>Prüft, ob MSI Mystic Light (LEDKeeper2) im Hintergrund läuft und Farben überschreiben könnte.</summary>
    public static bool RefreshMsiConflict()
    {
        try
        {
            var procs = Process.GetProcessesByName("LEDKeeper2");
            bool running = procs.Length > 0;
            foreach (var p in procs) p.Dispose();
            bool changed = running != MsiConflictActive;
            MsiConflictActive = running;
            return changed;
        }
        catch { return false; }
    }

    /// <summary>
    /// Stoppt MSI Mystic Light (LightKeeperService, Mystic_Light_Service, LEDKeeper2), damit FancyEngine
    /// exklusiv die Mainboard-LEDs steuern kann. Mit allowElevation=true wird bei fehlenden Rechten einmalig per UAC gefragt
    /// und beide Dienste werden auf Starttyp "Manuell" gestellt, damit sie nach Neustart nicht wieder stören.
    /// </summary>
    public static bool TryStopMsiConflict(bool allowElevation)
    {
        // 1. Direktversuch (klappt sofort, wenn FancyEngine bereits mit Adminrechten läuft)
        try
        {
            foreach (var p in Process.GetProcessesByName("LEDKeeper2"))
            {
                try { p.Kill(); } catch { }
                finally { p.Dispose(); }
            }
            if (!RefreshMsiConflict() && !MsiConflictActive)
            {
                // Dienste im Hintergrund ebenfalls stoppen & auf Manuell setzen, falls Rechte reichen
                RunScQuiet("stop Mystic_Light_Service");
                RunScQuiet("stop LightKeeperService");
                if (allowElevation)
                {
                    RunScQuiet("config Mystic_Light_Service start= demand");
                    RunScQuiet("config LightKeeperService start= demand");
                }
                Reprobe();
                return true;
            }
        }
        catch { }

        if (!allowElevation) return !MsiConflictActive;

        // 2. UAC-Elevation (nur auf expliziten Klick des Nutzers)
        try
        {
            var cmd = "Stop-Service Mystic_Light_Service, LightKeeperService -Force -ErrorAction SilentlyContinue; " +
                      "Set-Service Mystic_Light_Service, LightKeeperService -StartupType Manual -ErrorAction SilentlyContinue; " +
                      "Stop-Process -Name LEDKeeper2 -Force -ErrorAction SilentlyContinue";
            var psi = new ProcessStartInfo("powershell.exe", $"-NoProfile -WindowStyle Hidden -Command \"{cmd}\"")
            {
                UseShellExecute = true,
                Verb = "runas",
                WindowStyle = ProcessWindowStyle.Hidden
            };
            using var proc = Process.Start(psi);
            proc?.WaitForExit(10000);
        }
        catch { return false; }

        Thread.Sleep(400);
        RefreshMsiConflict();
        Reprobe();
        return !MsiConflictActive;
    }

    static void RunScQuiet(string args)
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo("sc.exe", args)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            });
            p?.WaitForExit(3000);
        }
        catch { }
    }

    public static void Apply()
    {
        _dirty = true;
        _wake.Set();
    }

    public static void Shutdown()
    {
        _running = false;
        SystemEvents.PowerModeChanged -= OnPowerModeChanged;
        _wake.Set();
        try { _worker?.Join(800); } catch { }
        lock (SyncLock)
        {
            _hid?.Dispose();
            _hid = null;
        }
    }

    static void OnPowerModeChanged(object? sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode == PowerModes.Resume)
        {
            // Nach Standby kurz warten, bis USB-Controller wieder wach ist
            ThreadPool.QueueUserWorkItem(_ =>
            {
                Thread.Sleep(2500);
                Reprobe();
            });
        }
    }

    static void ProbeHardwareLocked()
    {
        if (_hid is { IsOpen: true }) return;
        _hid?.Dispose();
        _hid = MsiHid761.TryOpen();
        if (_hid != null)
        {
            HardwareFound = true;
            ActiveZoneCount = _hid.Zones.Length;
            DeviceLabel = $"{_hid.ProductName} (VID 0x{_hid.VendorId:X4} · PID 0x{_hid.ProductId:X4} · {ActiveZoneCount} Zonen)";
        }
        else
        {
            HardwareFound = false;
            ActiveZoneCount = 0;
            DeviceLabel = "Kein MSI Mystic Light HID-Controller gefunden";
        }
    }

    static void NotifyUi()
    {
        var app = System.Windows.Application.Current;
        if (app == null || App.Exiting) return;
        app.Dispatcher.BeginInvoke(() => StateChanged?.Invoke());
    }

    static void Loop()
    {
        using var sampler = new ScreenColorSampler();
        var sw = Stopwatch.StartNew();
        double phase = 0;
        double lastTime = 0;
        long lastGameCheck = 0;
        long lastConflictCheck = 0;
        long lastUiPush = 0;
        bool lastGamingState = false;
        string? lastGameName = null;

        // Geglättete Live-Farben für Gaming Mode (4 Zonen: Links, Oben, Rechts, Unten)
        var smoothR = new double[6];
        var smoothG = new double[6];
        var smoothB = new double[6];
        bool smoothInit = false;
        var rawZones = new Color[4];
        var zoneColors = new Color[6];
        var previewA = new Color[3];
        var previewB = new Color[3];
        bool usePreviewA = true;

        while (_running)
        {
            var s = Config.Current;
            if (!s.RgbEnabled)
            {
                if (GamingActiveNow || ActiveGameProcess != null)
                {
                    GamingActiveNow = false;
                    ActiveGameProcess = null;
                    NotifyUi();
                }
                _wake.WaitOne();
                if (!_running) break;
                lastTime = sw.Elapsed.TotalSeconds;
                continue;
            }

            lock (SyncLock)
            {
                if (!_running) break;
                if (_hid == null || !_hid.IsOpen) ProbeHardwareLocked();
            }

            double now = sw.Elapsed.TotalSeconds;
            double dt = Math.Clamp(now - lastTime, 0.005, 0.25);
            lastTime = now;

            // Prüfen, ob gerade ein Vollbild-Spiel läuft (alle 600 ms)
            long tick = Environment.TickCount64;
            if (tick - lastGameCheck > 600)
            {
                lastGameCheck = tick;
                ActiveGameProcess = PerformanceManager.ForegroundGame();
            }

            // Alle 4 Sekunden prüfen, ob MSI Mystic Light (LEDKeeper2) gestartet wurde
            if (tick - lastConflictCheck > 4000)
            {
                lastConflictCheck = tick;
                if (RefreshMsiConflict()) NotifyUi();
            }

            string mode = s.RgbMode ?? "gradient";
            string lighting = ProfileManager.Current.Lighting;
            if (lighting is "off" or "accent" or "gaming") mode = lighting;
            bool autoGaming = string.IsNullOrEmpty(lighting) && s.RgbGamingAutoSwitch && ActiveGameProcess != null && mode != "off";
            bool isGaming = mode == "gaming" || autoGaming;
            GamingActiveNow = isGaming;

            if (isGaming != lastGamingState || !string.Equals(lastGameName, ActiveGameProcess, StringComparison.Ordinal))
            {
                lastGamingState = isGaming;
                lastGameName = ActiveGameProcess;
                smoothInit = false;
                _dirty = true;
                NotifyUi();
            }

            double bright = Math.Clamp(s.RgbBrightness, 0.05, 1.0);
            double speed = Math.Clamp(s.RgbSpeed, 0.2, 3.0);
            int zoneCount = Math.Max(1, ActiveZoneCount == 0 ? 6 : ActiveZoneCount);
            if (zoneColors.Length != zoneCount) zoneColors = new Color[zoneCount];
            bool turnOff = mode == "off" && !autoGaming;
            bool animated = false;

            if (turnOff)
            {
                for (int i = 0; i < zoneCount; i++) zoneColors[i] = Colors.Black;
            }
            else if (isGaming)
            {
                animated = true;
                sampler.SampleZonesInto(Math.Clamp(s.RgbGamingSaturation, 0.8, 2.2), rawZones);
                // Easing: je kleiner Smoothness-Wert, desto weicher; Config 0.1..0.85 -> alpha
                double alpha = Math.Clamp(1.0 - s.RgbGamingSmoothness, 0.12, 0.85);
                for (int i = 0; i < zoneCount; i++)
                {
                    var target = rawZones[i % rawZones.Length];
                    int si = i % 6;
                    if (!smoothInit)
                    {
                        smoothR[si] = target.R;
                        smoothG[si] = target.G;
                        smoothB[si] = target.B;
                    }
                    else
                    {
                        smoothR[si] += (target.R - smoothR[si]) * alpha;
                        smoothG[si] += (target.G - smoothG[si]) * alpha;
                        smoothB[si] += (target.B - smoothB[si]) * alpha;
                    }
                    zoneColors[i] = ScaleColor(
                        (byte)Math.Clamp(smoothR[si], 0, 255),
                        (byte)Math.Clamp(smoothG[si], 0, 255),
                        (byte)Math.Clamp(smoothB[si], 0, 255),
                        bright);
                }
                smoothInit = true;
            }
            else if (mode == "static")
            {
                var c = ScaleColor(ParseOrDefault(s.RgbColor1, C(0xBF, 0x5A, 0xF2)), bright);
                for (int i = 0; i < zoneCount; i++) zoneColors[i] = c;
            }
            else if (mode == "accent")
            {
                var c = ScaleColor(Theme.Accent, bright);
                for (int i = 0; i < zoneCount; i++) zoneColors[i] = c;
            }
            else if (mode == "breathing")
            {
                animated = true;
                phase = (phase + dt * 0.42 * speed) % 2.0;
                var c1 = ParseOrDefault(s.RgbColor1, C(0xBF, 0x5A, 0xF2));
                var c2 = ParseOrDefault(s.RgbColor2, c1);
                // Halbe Welle = Farbe 1, zweite Hälfte = Farbe 2
                double wave = 0.5 - 0.5 * Math.Cos(phase * Math.PI * 2.0);
                double pulse = 0.08 + 0.92 * wave;
                var baseCol = phase < 1.0 ? c1 : c2;
                var c = ScaleColor(baseCol, bright * pulse);
                for (int i = 0; i < zoneCount; i++) zoneColors[i] = c;
            }
            else if (mode == "rainbow")
            {
                animated = true;
                phase = (phase + dt * 0.14 * speed) % 1.0;
                for (int i = 0; i < zoneCount; i++)
                {
                    double h = (phase + i * 0.14) % 1.0;
                    zoneColors[i] = ScaleColor(HsvToColor(h, 1.0, 1.0), bright);
                }
            }
            else // "gradient"
            {
                animated = true;
                phase = (phase + dt * 0.12 * speed) % 1.0;
                var stops = ResolveGradientStops(s);
                for (int i = 0; i < zoneCount; i++)
                {
                    double t = (phase + i * 0.16) % 1.0;
                    zoneColors[i] = ScaleColor(SampleGradient(stops, t), bright);
                }
            }

            // Vorschaufarben für das Einstellungsfenster aktualisieren (Double-Buffer ohne Heap-Allokation)
            var pv = usePreviewA ? previewA : previewB;
            usePreviewA = !usePreviewA;
            if (zoneCount >= 3)
            {
                pv[0] = zoneColors[0];
                pv[1] = zoneColors[1];
                pv[2] = zoneColors[2];
            }
            else
            {
                pv[0] = pv[1] = pv[2] = zoneColors[0];
            }
            LivePreviewColors = pv;

            if (_dirty || animated)
            {
                _dirty = false;
                lock (SyncLock)
                {
                    if (_running && _hid is { IsOpen: true })
                    {
                        if (!_hid.SendColors(zoneColors, turnOff))
                        {
                            // Verbindung verloren -> beim nächsten Zyklus neu öffnen
                            _hid.Dispose();
                            _hid = null;
                            HardwareFound = false;
                        }
                    }
                }
            }

            if (tick - lastUiPush > (animated ? 160 : 500))
            {
                lastUiPush = tick;
                NotifyUi();
            }

            if (animated)
                _wake.WaitOne(isGaming ? 50 : 40); // ~20-25 FPS flüssig, minimalste CPU-Last
            else
                _wake.WaitOne(350);
            if (!_running) break;
        }
    }

    static Color[] ResolveGradientStops(ShellSettings s)
    {
        if (!string.Equals(s.RgbGradientPreset, "custom", StringComparison.OrdinalIgnoreCase))
        {
            var found = GradientPresets.FirstOrDefault(p => string.Equals(p.Key, s.RgbGradientPreset, StringComparison.OrdinalIgnoreCase));
            if (found.Stops is { Length: > 0 }) return found.Stops;
        }
        var c1 = ParseOrDefault(s.RgbColor1, C(0xBF, 0x5A, 0xF2));
        var c2 = ParseOrDefault(s.RgbColor2, C(0x38, 0xC6, 0xF4));
        return [c1, c2];
    }

    internal static Color SampleGradient(Color[] stops, double t)
    {
        if (stops.Length == 0) return Colors.White;
        if (stops.Length == 1) return stops[0];
        // Nahtlose Schleife (letzte Farbe zurück zur ersten)
        double scaled = (t % 1.0) * stops.Length;
        int i0 = (int)scaled % stops.Length;
        int i1 = (i0 + 1) % stops.Length;
        double f = scaled - Math.Floor(scaled);
        // Smoothstep für organische Übergänge
        f = f * f * (3 - 2 * f);
        return Color.FromRgb(
            (byte)Math.Round(stops[i0].R + (stops[i1].R - stops[i0].R) * f),
            (byte)Math.Round(stops[i0].G + (stops[i1].G - stops[i0].G) * f),
            (byte)Math.Round(stops[i0].B + (stops[i1].B - stops[i0].B) * f));
    }

    internal static Color ParseOrDefault(string? hex, Color fallback) =>
        !string.IsNullOrWhiteSpace(hex) && Theme.TryParse(hex, out var c) ? c : fallback;

    internal static Color ScaleColor(Color c, double k) => ScaleColor(c.R, c.G, c.B, k);

    internal static Color ScaleColor(byte r, byte g, byte b, double k) =>
        Color.FromRgb(
            (byte)Math.Clamp(Math.Round(r * k), 0, 255),
            (byte)Math.Clamp(Math.Round(g * k), 0, 255),
            (byte)Math.Clamp(Math.Round(b * k), 0, 255));

    internal static Color HsvToColor(double h, double s, double v)
    {
        double hh = (h % 1.0) * 6.0;
        int sector = (int)Math.Floor(hh);
        double f = hh - sector;
        double p = v * (1 - s);
        double q = v * (1 - s * f);
        double t = v * (1 - s * (1 - f));
        (double r, double g, double b) = sector switch
        {
            0 => (v, t, p),
            1 => (q, v, p),
            2 => (p, v, t),
            3 => (p, q, v),
            4 => (t, p, v),
            _ => (v, p, q),
        };
        return Color.FromRgb((byte)(r * 255), (byte)(g * 255), (byte)(b * 255));
    }

    /// <summary>Erkennt, ob gerade ein Vollbild-Spiel im Vordergrund läuft (liefert Prozessname oder null).</summary>
    internal static string? DetectFullscreenGame()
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

/// <summary>
/// Direkter USB-HID-Treiber für MSI Mystic Light 761-Byte-Controller (VID 0x0DB0, z. B. PID 0x0076 MS-7E80).
/// Liest beim Start die aktiven Mainboard-Zonen aus Report 0x50 und aktualisiert Farben flüchtig im RAM (kein Flash-Verschleiß).
/// </summary>
internal sealed class MsiHid761 : IDisposable
{
    const ushort MsiVid = 0x0DB0;
    const int ReportLen = 761;
    const int StoreFlagOffset = 289; // Byte 289 = NVRAM Store Flag bei Report 0x50 (1 + 18*16)
    const byte ModeOff = 0x00;
    const byte ModeSteady = 0x02;    // MSI 800er-Serie: 0=Off, 1=Wave, 2=Steady, 4=Breathing
    const byte Option2UserColor = 0x35; // Bit7 SelectAll=0, Bit6 Dir=0, Bit5 UserColor=1, Bit4-2 Bright=5 (100%), Bit1-0 Speed=1

    IntPtr _handle;
    readonly byte[] _template = new byte[ReportLen];
    readonly byte[] _frame = new byte[ReportLen];
    readonly byte[] _lastSent = new byte[ReportLen];
    bool _hasSent;

    public ushort VendorId { get; }
    public ushort ProductId { get; }
    public string ProductName { get; }
    public int[] Zones { get; }
    public bool IsOpen => _handle != IntPtr.Zero && _handle != new IntPtr(-1);

    MsiHid761(IntPtr handle, ushort vid, ushort pid, string name, byte[] initialReport, int[] zones)
    {
        _handle = handle;
        VendorId = vid;
        ProductId = pid;
        ProductName = name;
        Zones = zones;
        Buffer.BlockCopy(initialReport, 0, _template, 0, ReportLen);
        _template[0] = 0x50;
        _template[StoreFlagOffset] = 0x00; // nie Flash (NVRAM) überschreiben bei Live-Updates
        _template[ReportLen - 1] = 0x00;
    }

    public static MsiHid761? TryOpen()
    {
        HidD_GetHidGuid(out var guid);
        IntPtr info = SetupDiGetClassDevs(ref guid, IntPtr.Zero, IntPtr.Zero, 0x12 /* PRESENT | DEVICEINTERFACE */);
        if (info == IntPtr.Zero || info == new IntPtr(-1)) return null;

        try
        {
            var ifData = new SP_DEVICE_INTERFACE_DATA { cbSize = (uint)Marshal.SizeOf<SP_DEVICE_INTERFACE_DATA>() };
            uint minReq = (uint)(IntPtr.Size == 8 ? 8 : 6);
            for (uint i = 0; SetupDiEnumDeviceInterfaces(info, IntPtr.Zero, ref guid, i, ref ifData); i++)
            {
                SetupDiGetDeviceInterfaceDetail(info, ref ifData, IntPtr.Zero, 0, out uint req, IntPtr.Zero);
                if (req < minReq || req > 65536) continue;
                IntPtr mem = Marshal.AllocHGlobal((int)req);
                try
                {
                    Marshal.WriteInt32(mem, (int)minReq);
                    if (!SetupDiGetDeviceInterfaceDetail(info, ref ifData, mem, req, out _, IntPtr.Zero)) continue;
                    string? path = Marshal.PtrToStringAuto(IntPtr.Add(mem, 4));
                    if (string.IsNullOrEmpty(path) || !path.Contains("vid_0db0", StringComparison.OrdinalIgnoreCase)) continue;

                    IntPtr h = CreateFile(path, 0xC0000000u /* RW */, 3u /* SHARE_RW */, IntPtr.Zero, 3u /* OPEN_EXISTING */, 0u, IntPtr.Zero);
                    if (h == IntPtr.Zero || h == new IntPtr(-1)) continue;

                    bool transferred = false;
                    try
                    {
                        var attr = new HIDD_ATTRIBUTES { Size = (uint)Marshal.SizeOf<HIDD_ATTRIBUTES>() };
                        if (!HidD_GetAttributes(h, ref attr) || attr.VendorID != MsiVid) continue;

                        if (!HidD_GetPreparsedData(h, out var ppd)) continue;
                        int capStatus = HidP_GetCaps(ppd, out var caps);
                        HidD_FreePreparsedData(ppd);
                        if (capStatus != 0x00110000 /* HIDP_STATUS_SUCCESS */) continue;

                        if (caps.FeatureReportByteLength != ReportLen) continue;

                        var prodSb = new StringBuilder(128);
                        string prod = HidD_GetProductString(h, prodSb, 256) && prodSb.Length > 0 ? prodSb.ToString().Trim() : "MSI Mystic Light";

                        var init = new byte[ReportLen];
                        init[0] = 0x50;
                        bool got = HidD_GetFeature(h, init, init.Length);

                        // Hardware-GlobalSwitch sicher einschalten (MSI 800er-Serie Report 0x01, Cmd 0xBB, Byte 6: 0=An, 1=Aus)
                        if (caps.OutputReportByteLength == 64)
                            EnsureGlobalSwitchOn(h);

                        var zones = DiscoverZones(init, got);
                        var dev = new MsiHid761(h, attr.VendorID, attr.ProductID, prod, init, zones);
                        transferred = true;
                        return dev;
                    }
                    finally
                    {
                        if (!transferred) CloseHandle(h);
                    }
                }
                finally { Marshal.FreeHGlobal(mem); }
            }
        }
        catch (Exception ex) { Config.Log(ex); }
        finally { SetupDiDestroyDeviceInfoList(info); }
        return null;
    }

    static int[] DiscoverZones(byte[] report, bool valid)
    {
        var list = new List<int>();
        if (valid)
        {
            // Report 0x50 hat 18 Zonen-Records à 16 Bytes ab Offset 1 (Bytes 1..288, Byte 289 = Store-Flag)
            for (int z = 0; z < 18; z++)
            {
                int off = 1 + z * 16;
                if (off + 15 >= report.Length) break;
                bool any = false;
                for (int k = 0; k < 16; k++) if (report[off + k] != 0) { any = true; break; }
                if (any) list.Add(z);
            }
        }
        if (list.Count == 0)
        {
            // Standard-Zonen für MS-7E80 (JARGB_V2_1..3, JAF, JRGB1, SelectAll)
            int[] defaults = [0, 1, 2, 3, 9, 17];
            foreach (int z in defaults)
            {
                int off = 1 + z * 16;
                report[off] = ModeSteady;
                report[off + 13] = 0x00;
                report[off + 14] = Option2UserColor;
                report[off + 15] = (byte)(z < 4 ? 0x1E : 0x00);
                list.Add(z);
            }
        }
        return list.ToArray();
    }

    public bool SendColors(Color[] zoneColors, bool turnOff)
    {
        if (!IsOpen) return false;
        Buffer.BlockCopy(_template, 0, _frame, 0, ReportLen);
        _frame[0] = 0x50;
        _frame[StoreFlagOffset] = 0x00;
        _frame[ReportLen - 1] = 0x00;

        for (int i = 0; i < Zones.Length; i++)
        {
            int z = Zones[i];
            int off = 1 + z * 16;
            var c = zoneColors[i % zoneColors.Length];
            if (turnOff)
            {
                _frame[off] = ModeOff;
                for (int k = 1; k <= 12; k++) _frame[off + k] = 0;
                _frame[off + 13] = 0x00;
                _frame[off + 14] = Option2UserColor;
            }
            else
            {
                _frame[off] = ModeSteady; // 0x02 = Steady (per-frame Farbe für flüssige Verläufe & Gaming-Mode)
                // Color_1..Color_4 (Bytes 1..12) konsistent setzen
                for (int slot = 0; slot < 4; slot++)
                {
                    int cOff = off + 1 + slot * 3;
                    _frame[cOff] = c.R;
                    _frame[cOff + 1] = c.G;
                    _frame[cOff + 2] = c.B;
                }
                _frame[off + 13] = 0x00;             // Option1: ColorCount = 1 Farbe
                _frame[off + 14] = Option2UserColor; // Option2: User-Farbe (Bit5=1), SelectAll=0, Brightness=100%, Speed=Med
                if (z < 4 && _frame[off + 15] == 0) _frame[off + 15] = 0x1E; // Standard 30 LEDs für ARGB-Header
            }
        }

        // Identisches Frame nicht erneut senden
        if (_hasSent && _frame.AsSpan().SequenceEqual(_lastSent)) return true;

        bool ok = HidD_SetFeature(_handle, _frame, ReportLen);
        if (ok)
        {
            Buffer.BlockCopy(_frame, 0, _lastSent, 0, ReportLen);
            _hasSent = true;
        }
        return ok;
    }

    static void EnsureGlobalSwitchOn(IntPtr h)
    {
        try
        {
            var cmd = new byte[64];
            cmd[0] = 0x01; // ReportID_General
            cmd[1] = 0xBB; // CMD.Set_GlobalSwitch
            cmd[6] = 0x00; // 0x00 = An, 0x01 = Aus (invertiert in MSI-800er-Firmware)
            WriteFile(h, cmd, (uint)cmd.Length, out _, IntPtr.Zero);
        }
        catch { }
    }

    public void Dispose()
    {
        if (IsOpen) { CloseHandle(_handle); _handle = IntPtr.Zero; }
    }

    [StructLayout(LayoutKind.Sequential)] struct SP_DEVICE_INTERFACE_DATA { public uint cbSize; public Guid InterfaceClassGuid; public uint Flags; public IntPtr Reserved; }
    [StructLayout(LayoutKind.Sequential)] struct HIDD_ATTRIBUTES { public uint Size; public ushort VendorID, ProductID, VersionNumber; }
    [StructLayout(LayoutKind.Sequential)] struct HIDP_CAPS
    {
        public ushort Usage, UsagePage, InputReportByteLength, OutputReportByteLength, FeatureReportByteLength;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 17)] public ushort[] Reserved;
        public ushort NumberLinkCollectionNodes, NumberInputButtonCaps, NumberInputValueCaps, NumberInputDataIndices;
        public ushort NumberOutputButtonCaps, NumberOutputValueCaps, NumberOutputDataIndices;
        public ushort NumberFeatureButtonCaps, NumberFeatureValueCaps, NumberFeatureDataIndices;
    }

    [DllImport("hid.dll")] static extern void HidD_GetHidGuid(out Guid g);
    [DllImport("hid.dll")] static extern bool HidD_GetAttributes(IntPtr h, ref HIDD_ATTRIBUTES a);
    [DllImport("hid.dll")] static extern bool HidD_GetPreparsedData(IntPtr h, out IntPtr ppd);
    [DllImport("hid.dll")] static extern bool HidD_FreePreparsedData(IntPtr ppd);
    [DllImport("hid.dll")] static extern int HidP_GetCaps(IntPtr ppd, out HIDP_CAPS caps);
    [DllImport("hid.dll", CharSet = CharSet.Unicode)] static extern bool HidD_GetProductString(IntPtr h, StringBuilder buf, int len);
    [DllImport("hid.dll")] static extern bool HidD_GetFeature(IntPtr h, byte[] buf, int len);
    [DllImport("hid.dll")] static extern bool HidD_SetFeature(IntPtr h, byte[] buf, int len);
    [DllImport("setupapi.dll", CharSet = CharSet.Auto)] static extern IntPtr SetupDiGetClassDevs(ref Guid g, IntPtr e, IntPtr hw, uint flags);
    [DllImport("setupapi.dll")] static extern bool SetupDiEnumDeviceInterfaces(IntPtr info, IntPtr data, ref Guid g, uint idx, ref SP_DEVICE_INTERFACE_DATA ifData);
    [DllImport("setupapi.dll", CharSet = CharSet.Auto)] static extern bool SetupDiGetDeviceInterfaceDetail(IntPtr info, ref SP_DEVICE_INTERFACE_DATA ifData, IntPtr detail, uint size, out uint req, IntPtr devInfo);
    [DllImport("setupapi.dll")] static extern bool SetupDiDestroyDeviceInfoList(IntPtr info);
    [DllImport("kernel32.dll", CharSet = CharSet.Auto)] static extern IntPtr CreateFile(string name, uint access, uint share, IntPtr sec, uint disp, uint flags, IntPtr tmpl);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool WriteFile(IntPtr h, byte[] buf, uint len, out uint written, IntPtr overlapped);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
}

/// <summary>
/// Ultraschneller Live-Bildschirm-Farbabtaster für den Gaming-Mode:
/// skaliert den Bildschirm per GDI StretchBlt direkt auf winzige 32×18 Pixel in eine wiederverwendete DIB-Section
/// (0 Heap-Allokationen pro Frame) und extrahiert lebendige Farben für 4 Bildschirmbereiche (Links, Oben, Rechts, Unten).
/// </summary>
internal sealed class ScreenColorSampler : IDisposable
{
    const int W = 32, H = 18;
    IntPtr _memDc;
    IntPtr _bmp;
    IntPtr _oldBmp;
    IntPtr _bits;
    readonly byte[] _buf = new byte[W * H * 4];
    bool _ready;

    void EnsureReady()
    {
        if (_ready) return;
        var screenDc = GetDC(IntPtr.Zero);
        if (screenDc == IntPtr.Zero) return;
        try
        {
            _memDc = CreateCompatibleDC(screenDc);
            if (_memDc == IntPtr.Zero) return;
            var bmi = new BITMAPINFO
            {
                biSize = 40,
                biWidth = W,
                biHeight = -H, // top-down
                biPlanes = 1,
                biBitCount = 32,
                biCompression = 0 // BI_RGB
            };
            _bmp = CreateDIBSection(_memDc, ref bmi, 0, out _bits, IntPtr.Zero, 0);
            if (_bmp == IntPtr.Zero || _bits == IntPtr.Zero)
            {
                Dispose();
                return;
            }
            _oldBmp = SelectObject(_memDc, _bmp);
            SetStretchBltMode(_memDc, 3 /* COLORONCOLOR */);
            _ready = true;
        }
        finally
        {
            ReleaseDC(IntPtr.Zero, screenDc);
        }
    }

    static readonly byte[] shared = new byte[W * H * 4];
    static long validUntil;

    bool CaptureFrame()
    {
        lock (shared)
        {
            if (Environment.TickCount64 < validUntil)
            {
                shared.CopyTo(_buf, 0);
                return true;
            }
            if (!ReadDesktop()) return false;
            _buf.CopyTo(shared, 0);
            validUntil = Environment.TickCount64 + 32;
            return true;
        }
    }

    bool ReadDesktop()
    {
        EnsureReady();
        if (!_ready) return false;

        var scr = WF.Screen.PrimaryScreen?.Bounds ?? new System.Drawing.Rectangle(0, 0, 1920, 1080);
        if (scr.Width <= 0 || scr.Height <= 0) return false;
        var screenDc = GetDC(IntPtr.Zero);
        if (screenDc == IntPtr.Zero) return false;
        try
        {
            if (!StretchBlt(_memDc, 0, 0, W, H, screenDc, scr.Left, scr.Top, scr.Width, scr.Height, 0x00CC0020 /* SRCCOPY */)) return false;
        }
        finally { ReleaseDC(IntPtr.Zero, screenDc); }

        Marshal.Copy(_bits, _buf, 0, _buf.Length);
        return true;
    }

    public Color[] SampleZones(double saturationBoost)
    {
        var zones = new Color[4];
        SampleZonesInto(saturationBoost, zones);
        return zones;
    }

    public void SampleZonesInto(double saturationBoost, Color[] dst4)
    {
        try
        {
            if (!CaptureFrame())
            {
                dst4[0] = Colors.MediumPurple; dst4[1] = Colors.DeepSkyBlue;
                dst4[2] = Colors.MediumPurple; dst4[3] = Colors.DeepSkyBlue;
                return;
            }

            // 4 Regionen (Links, Oben, Rechts, Unten) + lebendige Sättigungs-Gewichtung
            dst4[0] = ExtractRegion(0, 0, W / 2, H, saturationBoost);
            dst4[1] = ExtractRegion(W / 4, 0, W * 3 / 4, H / 2, saturationBoost);
            dst4[2] = ExtractRegion(W / 2, 0, W, H, saturationBoost);
            dst4[3] = ExtractRegion(W / 4, H / 2, W * 3 / 4, H, saturationBoost);
        }
        catch
        {
            dst4[0] = Colors.MediumPurple; dst4[1] = Colors.DeepSkyBlue;
            dst4[2] = Colors.MediumPurple; dst4[3] = Colors.DeepSkyBlue;
        }
    }

    /// <summary>Liefert ein 2D-Farbraster (cols × rows) sowie die lebendigste Gesamtfarbe für Tastatur-Live-Gaming.</summary>
    public (Color Dominant, Color[] Grid) SampleKeyboardFrame(int cols, int rows, double saturationBoost)
    {
        var grid = new Color[Math.Max(1, cols * rows)];
        var dominant = SampleKeyboardFrameInto(cols, rows, saturationBoost, grid);
        return (dominant, grid);
    }

    public Color SampleKeyboardFrameInto(int cols, int rows, double saturationBoost, Color[] grid)
    {
        try
        {
            if (!CaptureFrame())
            {
                Array.Fill(grid, Colors.MediumPurple);
                return Colors.MediumPurple;
            }

            var dominant = ExtractRegion(0, 0, W, H, saturationBoost);
            for (int r = 0; r < rows; r++)
            {
                int y0 = r * H / rows;
                int y1 = Math.Max(y0 + 1, (r + 1) * H / rows);
                for (int c = 0; c < cols; c++)
                {
                    int x0 = c * W / cols;
                    int x1 = Math.Max(x0 + 1, (c + 1) * W / cols);
                    grid[r * cols + c] = ExtractRegion(x0, y0, x1, y1, saturationBoost);
                }
            }
            return dominant;
        }
        catch
        {
            Array.Fill(grid, Colors.MediumPurple);
            return Colors.MediumPurple;
        }
    }

    Color ExtractRegion(int x0, int y0, int x1, int y1, double satBoost)
    {
        double sumR = 0, sumG = 0, sumB = 0, totalW = 0;
        double avgR = 0, avgG = 0, avgB = 0;
        int count = 0;

        for (int y = y0; y < y1; y++)
        {
            int row = y * W * 4;
            for (int x = x0; x < x1; x++)
            {
                int i = row + x * 4;
                double b = _buf[i] / 255.0;
                double g = _buf[i + 1] / 255.0;
                double r = _buf[i + 2] / 255.0;
                avgR += r; avgG += g; avgB += b; count++;

                double max = Math.Max(r, Math.Max(g, b));
                double min = Math.Min(r, Math.Min(g, b));
                if (max < 0.08) continue; // sehr dunkle Pixel ignorieren

                double sat = (max - min) / max;
                // Kräftige Spielfarben (Explosionen, Neon, Himmel, Zauber) stark bevorzugen statt grauem HUD
                double w = (0.12 + sat * sat * 3.5) * (0.35 + max * 0.65);
                sumR += r * w;
                sumG += g * w;
                sumB += b * w;
                totalW += w;
            }
        }

        double fr, fg, fb;
        if (totalW > 0.001)
        {
            fr = sumR / totalW;
            fg = sumG / totalW;
            fb = sumB / totalW;
        }
        else if (count > 0)
        {
            fr = avgR / count;
            fg = avgG / count;
            fb = avgB / count;
        }
        else return Color.FromRgb(12, 12, 24);

        // Sättigung & Leuchtkraft für LEDs optimieren (LEDs wirken entsättigt schnell weißlich)
        double lum = 0.299 * fr + 0.587 * fg + 0.114 * fb;
        fr = Math.Clamp(lum + (fr - lum) * satBoost, 0, 1);
        fg = Math.Clamp(lum + (fg - lum) * satBoost, 0, 1);
        fb = Math.Clamp(lum + (fb - lum) * satBoost, 0, 1);

        // Sanft normalisieren, damit auch dunklere Spiele noch stimmungsvoll leuchten
        double peak = Math.Max(fr, Math.Max(fg, fb));
        if (peak > 0.06 && peak < 0.85)
        {
            double lift = Math.Min(1.9, 0.85 / peak);
            fr = Math.Min(1, fr * lift);
            fg = Math.Min(1, fg * lift);
            fb = Math.Min(1, fb * lift);
        }

        return Color.FromRgb((byte)(fr * 255), (byte)(fg * 255), (byte)(fb * 255));
    }

    public void Dispose()
    {
        if (_memDc != IntPtr.Zero)
        {
            if (_oldBmp != IntPtr.Zero) SelectObject(_memDc, _oldBmp);
            if (_bmp != IntPtr.Zero) DeleteObject(_bmp);
            DeleteDC(_memDc);
            _memDc = _bmp = _oldBmp = _bits = IntPtr.Zero;
            _ready = false;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    struct BITMAPINFO
    {
        public int biSize, biWidth, biHeight;
        public short biPlanes, biBitCount;
        public int biCompression, biSizeImage, biXPelsPerMeter, biYPelsPerMeter, biClrUsed, biClrImportant;
    }

    [DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr hwnd);
    [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr hwnd, IntPtr hdc);
    [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr hdc);
    [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr hdc);
    [DllImport("gdi32.dll")] static extern IntPtr CreateDIBSection(IntPtr hdc, ref BITMAPINFO pbmi, uint usage, out IntPtr ppvBits, IntPtr hSection, uint offset);
    [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr hdc, IntPtr h);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr h);
    [DllImport("gdi32.dll")] static extern int SetStretchBltMode(IntPtr hdc, int mode);
    [DllImport("gdi32.dll")] static extern bool StretchBlt(IntPtr hdcDest, int xDest, int yDest, int wDest, int hDest, IntPtr hdcSrc, int xSrc, int ySrc, int wSrc, int hSrc, uint rop);
}
