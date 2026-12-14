using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media;
using Microsoft.Win32;

namespace FancyEngine;

/// <summary>Unterstützungs-Status einer erkannten Tastatur.</summary>
public enum KeyboardSupportStatus
{
    /// <summary>Direkt nativ über USB-HID/Dongle/BLE unterstützt (z. B. MonsGeek FUN68 ISO HE, FUN60, Akko/Royuan).</summary>
    SupportedNative,
    /// <summary>Über das heruntergeladene OpenRGB-Ressourcenpaket aktiv unterstützt (500+ Tastaturen).</summary>
    SupportedViaResourcesReady,
    /// <summary>Bekannte RGB-Tastatur – unterstützt, benötigt aber zuerst den Download der Zusatz-Ressourcen.</summary>
    NeedsResourcesDownload,
    /// <summary>Keine bekannte RGB-Schnittstelle erkannt (Standard-/Office-Tastatur oder unbekanntes Protokoll).</summary>
    Unsupported
}

/// <summary>Informationen zu einer angeschlossenen Tastatur (für die Status-Anzeige in den Einstellungen).</summary>
public sealed class DetectedKeyboardInfo
{
    public ushort VendorId { get; init; }
    public ushort ProductId { get; init; }
    public uint DeviceId { get; init; }
    public string ProductName { get; init; } = "";
    public string Brand { get; init; } = "";
    public string ConnectionType { get; init; } = "USB";
    public string BackendName { get; init; } = "";
    public int LedCount { get; init; }
    public KeyboardSupportStatus Status { get; init; }
    public string StatusNote { get; init; } = "";
    public bool IsActiveController { get; init; }
}

/// <summary>Definition einer einzelnen Taste im visuellen 68-Tasten-Per-Key-Editor (FUN68 ISO HE / ANSI).</summary>
public sealed record KeyboardKeyDef(
    string Id,
    string LabelDe,
    string LabelUk,
    string LabelAnsi,
    int Row,          // 0..4 (visuelle Zeile)
    double X,         // X-Position in Key-Units (u)
    double Width,     // Breite in Key-Units (u)
    double Height,    // Höhe in Key-Units (1.0 oder 2.0 für ISO-Enter)
    int MatrixPos,    // MonsGeek/RY5088 Column-Major Matrix-Index (col*6 + row)
    int AltMatrixPos, // Optionaler zweiter Slot (z. B. ANSI-Enter/Backslash-Kompatibilität)
    string OpenRgbKeyName, // OpenRGB LED-Name z. B. "Key: W"
    bool IsoOnly = false,
    bool AnsiOnly = false)
{
    public string LabelFor(string layout) => layout switch
    {
        "iso_uk" => LabelUk,
        "ansi" => LabelAnsi,
        _ => LabelDe,
    };
}

/// <summary>
/// Steuert RGB-Tastaturen direkt aus FancyEngine:
/// 1) Nativ ohne Zusatz-Software: MonsGeek FUN68 ISO HE Magnetic Keyboard (VID 0x38EE PID 0x0009, dev_id 3429),
///    FUN68 ANSI (VID 0x3151), FUN60/FUN75, M1-M5 V5 HE/TMR &amp; 1.000+ MonsGeek/Akko/Royuan-Tastaturen
///    inkl. Per-Key-Editor (UserPicture 0x0C), 24 Onboard-Effekten (0x07) und Live-Gaming-Mode im RAM (ScreenSync 0x0E).
/// 2) Über das 1-Klick-Zusatzpaket (OpenRGB SDK TCP 6742): 500+ Tastaturen aller Marken
///    (Razer, Logitech, Corsair, SteelSeries, Wooting, Keychron, ASUS ROG, HyperX, Ducky, Glorious, Roccat, MSI, …).
/// </summary>
public static class KeyboardRgbEngine
{
    /// <summary>Verfügbare Onboard-Hardware-Effekte auf MonsGeek / Akko / FUN68 ISO HE (Opcode 0x07).</summary>
    public static readonly (int ModeId, string Name, string Desc)[] HardwareEffects =
    [
        (4,  "Welle",          "Fließende Farbwelle über alle Tasten"),
        (1,  "Konstant",       "Ruhige einfarbige Beleuchtung"),
        (2,  "Atmen",          "Sanftes Ein- und Ausblenden"),
        (3,  "Neon",           "Langsamer Spektrum-Farbwechsel"),
        (5,  "Ripple",         "Lichtwelle ab gedrückter Taste"),
        (8,  "Reaktiv",        "Tasten leuchten beim Tippen auf"),
        (17, "Aurora",         "Polarlicht-Farbspiel"),
        (16, "Sternenhimmel",  "Funkelnde Lichtpunkte"),
        (6,  "Regentropfen",   "Sanft fallende Regentropfen"),
        (10, "Sinuswelle",     "Rhythmische Sinus-Lichtwelle"),
        (11, "Kaleidoskop",    "Symmetrischer Farb-Wirbel"),
        (12, "Linienwelle",    "Horizontale Lichtlinien"),
        (14, "Laser",          "Laserstrahl beim Tastendruck"),
        (15, "Kreiswelle",     "Kreisförmiger Lichtimpuls"),
        (7,  "Schlange",       "Wandernde Lichtschlange"),
        (9,  "Konvergieren",   "Licht strömt zur Mitte"),
        (18, "Aufblitzen",     "Kurzer Blitz bei Tastenanschlag"),
        (19, "Ebenen",         "Mehrschichtiger Farbverlauf"),
        (23, "Zug",            "Durchlaufender Lichtzug"),
        (24, "Feuerwerk",      "Funken-Explosionen auf dem Board"),
    ];

    /// <summary>
    /// Exaktes 69-Tasten-Layout der MonsGeek FUN68 ISO HE (und 68-Tasten ANSI-Variante)
    /// mit verifizierten RY5088 Column-Major Matrix-Positionen (col*6 + row).
    /// </summary>
    public static readonly KeyboardKeyDef[] Fun68Keys =
    [
        // Zeile 0 (Matrix Row 1): Esc, 1..0, ß, ´, Backspace, Pos1
        new("esc",  "Esc",  "Esc",  "Esc",  0, 0.0,  1.0, 1.0,  1, -1, "Key: Escape"),
        new("1",    "1",    "1",    "1",    0, 1.0,  1.0, 1.0,  7, -1, "Key: 1"),
        new("2",    "2",    "2",    "2",    0, 2.0,  1.0, 1.0, 13, -1, "Key: 2"),
        new("3",    "3",    "3",    "3",    0, 3.0,  1.0, 1.0, 19, -1, "Key: 3"),
        new("4",    "4",    "4",    "4",    0, 4.0,  1.0, 1.0, 25, -1, "Key: 4"),
        new("5",    "5",    "5",    "5",    0, 5.0,  1.0, 1.0, 31, -1, "Key: 5"),
        new("6",    "6",    "6",    "6",    0, 6.0,  1.0, 1.0, 37, -1, "Key: 6"),
        new("7",    "7",    "7",    "7",    0, 7.0,  1.0, 1.0, 43, -1, "Key: 7"),
        new("8",    "8",    "8",    "8",    0, 8.0,  1.0, 1.0, 49, -1, "Key: 8"),
        new("9",    "9",    "9",    "9",    0, 9.0,  1.0, 1.0, 55, -1, "Key: 9"),
        new("0",    "0",    "0",    "0",    0, 10.0, 1.0, 1.0, 61, -1, "Key: 0"),
        new("minus","ß",    "-",    "-",    0, 11.0, 1.0, 1.0, 67, -1, "Key: -"),
        new("eq",   "´",    "=",    "=",    0, 12.0, 1.0, 1.0, 73, -1, "Key: ="),
        new("bsp",  "⌫",    "⌫",    "⌫",    0, 13.0, 2.0, 1.0, 79, -1, "Key: Backspace"),
        new("home", "Pos1", "Home", "Home", 0, 15.0, 1.0, 1.0, 85, -1, "Key: Home"),

        // Zeile 1 (Matrix Row 2): Tab, Q..+, ISO-Enter (2u hoch) / ANSI \, Entf
        new("tab",  "Tab",  "Tab",  "Tab",  1, 0.0,  1.5, 1.0,  2, -1, "Key: Tab"),
        new("q",    "Q",    "Q",    "Q",    1, 1.5,  1.0, 1.0,  8, -1, "Key: Q"),
        new("w",    "W",    "W",    "W",    1, 2.5,  1.0, 1.0, 14, -1, "Key: W"),
        new("e",    "E",    "E",    "E",    1, 3.5,  1.0, 1.0, 20, -1, "Key: E"),
        new("r",    "R",    "R",    "R",    1, 4.5,  1.0, 1.0, 26, -1, "Key: R"),
        new("t",    "T",    "T",    "T",    1, 5.5,  1.0, 1.0, 32, -1, "Key: T"),
        new("y",    "Z",    "Y",    "Y",    1, 6.5,  1.0, 1.0, 38, -1, "Key: Y"),
        new("u",    "U",    "U",    "U",    1, 7.5,  1.0, 1.0, 44, -1, "Key: U"),
        new("i",    "I",    "I",    "I",    1, 8.5,  1.0, 1.0, 50, -1, "Key: I"),
        new("o",    "O",    "O",    "O",    1, 9.5,  1.0, 1.0, 56, -1, "Key: O"),
        new("p",    "P",    "P",    "P",    1, 10.5, 1.0, 1.0, 62, -1, "Key: P"),
        new("lb",   "Ü",    "[",    "[",    1, 11.5, 1.0, 1.0, 68, -1, "Key: ["),
        new("rb",   "+",    "]",    "]",    1, 12.5, 1.0, 1.0, 74, -1, "Key: ]"),
        new("bsl",  "\\",   "\\",   "\\",   1, 13.5, 1.5, 1.0, 80, -1, "Key: \\ (ANSI)", AnsiOnly: true),
        new("enter_iso", "↵", "↵", "↵",    1, 13.5, 1.5, 2.0, 81, 80, "Key: Enter", IsoOnly: true),
        new("del",  "Entf", "Del",  "Del",  1, 15.0, 1.0, 1.0, 86, -1, "Key: Delete"),

        // Zeile 2 (Matrix Row 3): Caps, A..#, ANSI-Enter, Bild↑
        new("caps", "Caps", "Caps", "Caps", 2, 0.0,  1.75, 1.0,  3, -1, "Key: Caps Lock"),
        new("a",    "A",    "A",    "A",    2, 1.75, 1.0,  1.0,  9, -1, "Key: A"),
        new("s",    "S",    "S",    "S",    2, 2.75, 1.0,  1.0, 15, -1, "Key: S"),
        new("d",    "D",    "D",    "D",    2, 3.75, 1.0,  1.0, 21, -1, "Key: D"),
        new("f",    "F",    "F",    "F",    2, 4.75, 1.0,  1.0, 27, -1, "Key: F"),
        new("g",    "G",    "G",    "G",    2, 5.75, 1.0,  1.0, 33, -1, "Key: G"),
        new("h",    "H",    "H",    "H",    2, 6.75, 1.0,  1.0, 39, -1, "Key: H"),
        new("j",    "J",    "J",    "J",    2, 7.75, 1.0,  1.0, 45, -1, "Key: J"),
        new("k",    "K",    "K",    "K",    2, 8.75, 1.0,  1.0, 51, -1, "Key: K"),
        new("l",    "L",    "L",    "L",    2, 9.75, 1.0,  1.0, 57, -1, "Key: L"),
        new("semi", "Ö",    ";",    ";",    2, 10.75,1.0,  1.0, 63, -1, "Key: ;"),
        new("apos", "Ä",    "'",    "'",    2, 11.75,1.0,  1.0, 69, -1, "Key: '"),
        new("hash", "#",    "#",    "#",    2, 12.75,1.0,  1.0, 75, -1, "Key: #", IsoOnly: true),
        new("enter_ansi", "Enter", "Enter", "Enter", 2, 12.75, 2.25, 1.0, 81, -1, "Key: Enter", AnsiOnly: true),
        new("pgup", "Pg↑",  "PgUp", "PgUp", 2, 15.0, 1.0,  1.0, 87, -1, "Key: Page Up"),

        // Zeile 3 (Matrix Row 4): LShift, <>|, Y..-, RShift, ↑, Bild↓
        new("lshift_iso",  "⇧", "⇧", "⇧",   3, 0.0,  1.25, 1.0,  4, -1, "Key: Left Shift", IsoOnly: true),
        new("lshift_ansi", "⇧ Shift", "⇧ Shift", "⇧ Shift", 3, 0.0, 2.25, 1.0, 4, -1, "Key: Left Shift", AnsiOnly: true),
        new("iso_lt", "< >", "\\ |", "< >", 3, 1.25, 1.0,  1.0, 10, -1, "Key: \\ (ISO)", IsoOnly: true),
        new("z",    "Y",    "Z",    "Z",    3, 2.25, 1.0,  1.0, 16, -1, "Key: Z"),
        new("x",    "X",    "X",    "X",    3, 3.25, 1.0,  1.0, 22, -1, "Key: X"),
        new("c",    "C",    "C",    "C",    3, 4.25, 1.0,  1.0, 28, -1, "Key: C"),
        new("v",    "V",    "V",    "V",    3, 5.25, 1.0,  1.0, 34, -1, "Key: V"),
        new("b",    "B",    "B",    "B",    3, 6.25, 1.0,  1.0, 40, -1, "Key: B"),
        new("n",    "N",    "N",    "N",    3, 7.25, 1.0,  1.0, 46, -1, "Key: N"),
        new("m",    "M",    "M",    "M",    3, 8.25, 1.0,  1.0, 52, -1, "Key: M"),
        new("comm", ",",    ",",    ",",    3, 9.25, 1.0,  1.0, 58, -1, "Key: ,"),
        new("dot",  ".",    ".",    ".",    3, 10.25,1.0,  1.0, 64, -1, "Key: ."),
        new("slsh", "-",    "/",    "/",    3, 11.25,1.0,  1.0, 70, -1, "Key: /"),
        new("rshift","⇧",   "⇧",    "⇧",    3, 12.25,1.75, 1.0, 76, -1, "Key: Right Shift"),
        new("up",   "↑",    "↑",    "↑",    3, 14.0, 1.0,  1.0, 82, -1, "Key: Up Arrow"),
        new("pgdn", "Pg↓",  "PgDn", "PgDn", 3, 15.0, 1.0,  1.0, 88, -1, "Key: Page Down"),

        // Zeile 4 (Matrix Row 5): Strg, Win, Alt, Space, AltGr, Fn, Strg, ←, ↓, →
        new("lctrl","Strg", "Ctrl", "Ctrl", 4, 0.0,  1.25, 1.0,  5, -1, "Key: Left Control"),
        new("lwin", "Win",  "Win",  "Win",  4, 1.25, 1.25, 1.0, 11, -1, "Key: Left Windows"),
        new("lalt", "Alt",  "Alt",  "Alt",  4, 2.5,  1.25, 1.0, 17, -1, "Key: Left Alt"),
        new("space","Leertaste", "Space", "Space", 4, 3.75, 6.25, 1.0, 41, -1, "Key: Space"),
        new("ralt", "AltGr","AltGr","Alt",  4, 10.0, 1.0,  1.0, 59, -1, "Key: Right Alt"),
        new("fn",   "Fn",   "Fn",   "Fn",   4, 11.0, 1.0,  1.0, 65, -1, "Key: Right Fn"),
        new("rctrl","Strg", "Ctrl", "Ctrl", 4, 12.0, 1.0,  1.0, 71, -1, "Key: Right Control"),
        new("left", "←",    "←",    "←",    4, 13.0, 1.0,  1.0, 77, -1, "Key: Left Arrow"),
        new("down", "↓",    "↓",    "↓",    4, 14.0, 1.0,  1.0, 83, -1, "Key: Down Arrow"),
        new("right","→",    "→",    "→",    4, 15.0, 1.0,  1.0, 89, -1, "Key: Right Arrow"),
    ];

    public static IEnumerable<KeyboardKeyDef> KeysForLayout(string? layout)
    {
        bool isAnsi = string.Equals(layout, "ansi", StringComparison.OrdinalIgnoreCase);
        return Fun68Keys.Where(k => isAnsi ? !k.IsoOnly : !k.AnsiOnly);
    }

    static readonly object SyncLock = new();
    static MonsGeekHidDriver? _monsgeek;
    static OpenRgbSdkClient? _openRgb;
    static Thread? _worker;
    static volatile bool _running;
    static volatile bool _dirty = true;
    static volatile bool _perKeyUploadPending;
    static readonly AutoResetEvent _wake = new(false);

    public static List<DetectedKeyboardInfo> DetectedKeyboards { get; private set; } = new();
    public static bool HasSupportedKeyboard { get; private set; }
    public static bool ActiveControllerReady { get; private set; }
    public static bool ActiveIsNativeMonsGeek { get; private set; }
    public static bool NeedsResourcesToControl { get; private set; }
    public static string PrimaryDeviceLabel { get; private set; } = "Suche Tastaturen …";
    public static string ActiveBackendLabel { get; private set; } = "";
    public static bool GamingActiveNow { get; private set; }
    public static string? ActiveGameProcess { get; private set; }
    public static Color[] LivePreviewColors { get; private set; } =
        [Color.FromRgb(0xBF, 0x5A, 0xF2), Color.FromRgb(0x7C, 0x5C, 0xFF), Color.FromRgb(0x38, 0xC6, 0xF4)];
    public static string? LastStatusMessage { get; private set; }

    public static event Action? StateChanged;

    public static void Init()
    {
        lock (SyncLock)
        {
            KeyboardResourceManager.LoadExtendedDatabaseIfPresent();
            ProbeAllLocked(tryStartOpenRgb: Config.Current.KeyboardRgbEnabled && Config.Current.KeyboardRgbOpenRgbAutoStart);
            if (!_running)
            {
                _running = true;
                SystemEvents.PowerModeChanged += OnPowerModeChanged;
                _worker = new Thread(Loop) { IsBackground = true, Name = "FancyEngine.KeyboardRGB", Priority = ThreadPriority.BelowNormal };
                _worker.Start();
            }
        }
        Apply();
    }

    public static void Reprobe(bool tryStartOpenRgb = true)
    {
        if (App.Exiting) return;
        lock (SyncLock)
        {
            if (App.Exiting) return;
            KeyboardResourceManager.LoadExtendedDatabaseIfPresent();
            _monsgeek?.Dispose();
            _monsgeek = null;
            _openRgb?.Dispose();
            _openRgb = null;
            ProbeAllLocked(tryStartOpenRgb);
        }
        Apply();
        NotifyUi();
    }

    public static void Apply()
    {
        _dirty = true;
        _wake.Set();
    }

    /// <summary>Löst einen expliziten Upload der individuellen Per-Key-Farben auf die Tastatur aus.</summary>
    public static void UploadPerKeyNow()
    {
        _perKeyUploadPending = true;
        _dirty = true;
        _wake.Set();
    }

    public static void Shutdown()
    {
        _running = false;
        SystemEvents.PowerModeChanged -= OnPowerModeChanged;
        _wake.Set();
        try { _worker?.Join(900); } catch { }
        lock (SyncLock)
        {
            _monsgeek?.Dispose();
            _monsgeek = null;
            _openRgb?.Dispose();
            _openRgb = null;
        }
        KeyboardResourceManager.StopSpawnedOpenRgb();
    }

    static void OnPowerModeChanged(object? sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode == PowerModes.Resume)
        {
            ThreadPool.QueueUserWorkItem(_ =>
            {
                Thread.Sleep(2500);
                Reprobe(Config.Current.KeyboardRgbOpenRgbAutoStart);
            });
        }
    }

    static void NotifyUi()
    {
        var app = System.Windows.Application.Current;
        if (app == null || App.Exiting) return;
        app.Dispatcher.BeginInvoke(() => StateChanged?.Invoke());
    }

    static void ProbeAllLocked(bool tryStartOpenRgb)
    {
        var list = new List<DetectedKeyboardInfo>();

        // 1. Nativ: MonsGeek FUN68 ISO HE / Akko / Royuan direkt per USB-HID öffnen
        if (_monsgeek is not { IsOpen: true })
        {
            _monsgeek?.Dispose();
            _monsgeek = MonsGeekHidDriver.TryOpen();
        }

        // 2. OpenRGB SDK (localhost:6742) prüfen — und falls heruntergeladen & erwünscht, im Hintergrund starten
        bool openRgbInstalled = KeyboardResourceManager.IsOpenRgbInstalled;
        if (_openRgb is not { IsConnected: true })
        {
            _openRgb?.Dispose();
            _openRgb = OpenRgbSdkClient.TryConnect();
            if (_openRgb == null && openRgbInstalled && tryStartOpenRgb)
            {
                if (KeyboardResourceManager.EnsureOpenRgbServerRunning())
                    _openRgb = OpenRgbSdkClient.TryConnect();
            }
        }

        // 3. Alle angeschlossenen HID-Tastaturen inventarisieren und klassifizieren
        var hidKeyboards = HidKeyboardScanner.ScanConnectedKeyboards();

        if (_monsgeek is { IsOpen: true })
        {
            list.Add(new DetectedKeyboardInfo
            {
                VendorId = _monsgeek.VendorId,
                ProductId = _monsgeek.ProductId,
                DeviceId = _monsgeek.DeviceId,
                ProductName = _monsgeek.DisplayName,
                Brand = "MonsGeek / Akko",
                ConnectionType = _monsgeek.ConnectionType,
                BackendName = "Nativ (USB-HID)",
                LedCount = _monsgeek.KeyCount,
                Status = KeyboardSupportStatus.SupportedNative,
                StatusNote = _monsgeek.DeviceId > 0
                    ? $"Direkt unterstützt · dev_id {_monsgeek.DeviceId} · FW {_monsgeek.FirmwareVersion}"
                    : "Direkt unterstützt · MonsGeek/Akko-Protokoll",
                IsActiveController = true,
            });
        }

        if (_openRgb is { IsConnected: true })
        {
            foreach (var dev in _openRgb.Keyboards)
            {
                list.Add(new DetectedKeyboardInfo
                {
                    VendorId = 0,
                    ProductId = 0,
                    ProductName = dev.Name,
                    Brand = string.IsNullOrWhiteSpace(dev.Vendor) ? "OpenRGB" : dev.Vendor,
                    ConnectionType = "OpenRGB SDK",
                    BackendName = "OpenRGB Ressourcen-Engine",
                    LedCount = dev.LedCount,
                    Status = KeyboardSupportStatus.SupportedViaResourcesReady,
                    StatusNote = $"Unterstützt via OpenRGB · {dev.LedCount} LEDs",
                    IsActiveController = _monsgeek is not { IsOpen: true },
                });
            }
        }

        // Alle weiteren physischen HID-Tastaturen auflisten, damit der Nutzer IMMER sieht, ob seine Tastatur unterstützt wird
        foreach (var kb in hidKeyboards)
        {
            if (_monsgeek is { IsOpen: true } && kb.VendorId == _monsgeek.VendorId && kb.ProductId == _monsgeek.ProductId)
                continue;

            // Bereits über OpenRGB verbunden? (heuristischer Name/Hersteller-Abgleich)
            bool coveredByOpenRgb = _openRgb is { IsConnected: true } && _openRgb.Keyboards.Any(ok =>
                (!string.IsNullOrWhiteSpace(kb.ProductName) && ok.Name.Contains(kb.ProductName, StringComparison.OrdinalIgnoreCase)) ||
                (!string.IsNullOrWhiteSpace(kb.BrandHint) && ok.Name.Contains(kb.BrandHint, StringComparison.OrdinalIgnoreCase)));
            if (coveredByOpenRgb) continue;

            if (HidKeyboardScanner.IsMonsGeekOrRoyuanVid(kb.VendorId))
            {
                list.Add(new DetectedKeyboardInfo
                {
                    VendorId = kb.VendorId,
                    ProductId = kb.ProductId,
                    ProductName = kb.ProductName,
                    Brand = "MonsGeek / Akko",
                    ConnectionType = kb.ConnectionHint,
                    BackendName = "Nativ (USB-HID)",
                    Status = KeyboardSupportStatus.SupportedNative,
                    StatusNote = "MonsGeek/Akko-Tastatur erkannt – schließe ggf. MonsGeek Driver/WebHID und klicke auf „Neu suchen“",
                });
            }
            else if (HidKeyboardScanner.IsKnownOpenRgbBrand(kb.VendorId, out string brandName))
            {
                list.Add(new DetectedKeyboardInfo
                {
                    VendorId = kb.VendorId,
                    ProductId = kb.ProductId,
                    ProductName = kb.ProductName,
                    Brand = brandName,
                    ConnectionType = kb.ConnectionHint,
                    BackendName = "OpenRGB Ressourcen-Engine",
                    Status = openRgbInstalled ? KeyboardSupportStatus.Unsupported : KeyboardSupportStatus.NeedsResourcesDownload,
                    StatusNote = openRgbInstalled
                        ? $"{brandName} erkannt – OpenRGB meldet dieses Modell nicht (evtl. Hersteller-Software schließen & neu suchen)"
                        : $"{brandName} unterstützt! Lade zuerst die OpenRGB Tastatur-Ressourcen herunter.",
                });
            }
            else
            {
                list.Add(new DetectedKeyboardInfo
                {
                    VendorId = kb.VendorId,
                    ProductId = kb.ProductId,
                    ProductName = kb.ProductName,
                    Brand = string.IsNullOrWhiteSpace(kb.Manufacturer) ? "Standard-HID" : kb.Manufacturer,
                    ConnectionType = kb.ConnectionHint,
                    BackendName = "Kein Treiber",
                    Status = KeyboardSupportStatus.Unsupported,
                    StatusNote = openRgbInstalled
                        ? "Nicht unterstützt (keine kompatible RGB-Schnittstelle erkannt)"
                        : "Kein natives RGB-Protokoll erkannt – optional OpenRGB-Ressourcen herunterladen zum Prüfen",
                });
            }
        }

        DetectedKeyboards = list;
        ActiveIsNativeMonsGeek = _monsgeek is { IsOpen: true };
        ActiveControllerReady = ActiveIsNativeMonsGeek || (_openRgb is { IsConnected: true, Keyboards.Count: > 0 });
        NeedsResourcesToControl = !ActiveControllerReady && list.Any(d => d.Status == KeyboardSupportStatus.NeedsResourcesDownload);
        HasSupportedKeyboard = ActiveControllerReady || list.Any(d => d.Status != KeyboardSupportStatus.Unsupported);

        if (ActiveIsNativeMonsGeek && _monsgeek != null)
        {
            PrimaryDeviceLabel = $"{_monsgeek.DisplayName} ({_monsgeek.ConnectionType} · VID 0x{_monsgeek.VendorId:X4} · PID 0x{_monsgeek.ProductId:X4})";
            ActiveBackendLabel = "Direkt Nativ (USB-HID)";
        }
        else if (_openRgb is { IsConnected: true, Keyboards.Count: > 0 })
        {
            var first = _openRgb.Keyboards[0];
            PrimaryDeviceLabel = $"{first.Name} ({first.LedCount} LEDs)";
            ActiveBackendLabel = "OpenRGB Ressourcen-Engine";
        }
        else if (NeedsResourcesToControl)
        {
            var need = list.First(d => d.Status == KeyboardSupportStatus.NeedsResourcesDownload);
            PrimaryDeviceLabel = $"{need.ProductName} – Zusatz-Ressourcen erforderlich";
            ActiveBackendLabel = "Download erforderlich";
        }
        else if (list.Count > 0)
        {
            PrimaryDeviceLabel = $"{list[0].ProductName} – Nicht unterstützt";
            ActiveBackendLabel = "Nicht unterstützt";
        }
        else
        {
            PrimaryDeviceLabel = "Keine unterstützte RGB-Tastatur gefunden";
            ActiveBackendLabel = "";
        }
    }

    static void Loop()
    {
        using var sampler = new ScreenColorSampler();
        var sw = Stopwatch.StartNew();
        var audioBuf = new float[512];
        double phase = 0;
        double lastTime = 0;
        long lastGameCheck = 0;
        long lastUiPush = 0;
        long lastProbeCheck = 0;
        bool lastGamingState = false;
        string? lastGameName = null;
        string? lastAppliedStaticSig = null;
        bool monsGeekInScreenSync = false;

        // Geglättete Live-Farben für Gaming Mode (16x6 Raster + Gesamtfarbe)
        const int GridCols = 16, GridRows = 6;
        var smoothDomR = 0.0; var smoothDomG = 0.0; var smoothDomB = 0.0;
        var smoothGridR = new double[GridCols * GridRows];
        var smoothGridG = new double[GridCols * GridRows];
        var smoothGridB = new double[GridCols * GridRows];
        bool smoothInit = false;
        var rawGridBuf = new Color[GridCols * GridRows];
        var gridBuf = new Color[GridCols * GridRows];
        var pcStops = new Color[3];
        var previewA = new Color[3];
        var previewB = new Color[3];
        bool usePreviewA = true;

        while (_running)
        {
            var s = Config.Current;
            if (!s.KeyboardRgbEnabled)
            {
                if (GamingActiveNow || ActiveGameProcess != null)
                {
                    GamingActiveNow = false;
                    ActiveGameProcess = null;
                    NotifyUi();
                }
                monsGeekInScreenSync = false;
                lastAppliedStaticSig = null;
                _wake.WaitOne();
                if (!_running) break;
                lastTime = sw.Elapsed.TotalSeconds;
                continue;
            }

            long tick = Environment.TickCount64;

            // Falls noch kein Controller aktiv ist, alle 5 Sekunden sanft neu prüfen (z. B. nach Anstecken)
            if (!ActiveControllerReady && tick - lastProbeCheck > 5000)
            {
                lastProbeCheck = tick;
                lock (SyncLock)
                {
                    if (!_running) break;
                    ProbeAllLocked(tryStartOpenRgb: false);
                }
                if (ActiveControllerReady) NotifyUi();
            }

            double now = sw.Elapsed.TotalSeconds;
            double dt = Math.Clamp(now - lastTime, 0.005, 0.25);
            lastTime = now;

            // Vollbild-Spiel-Erkennung (alle 600 ms)
            if (tick - lastGameCheck > 600)
            {
                lastGameCheck = tick;
                ActiveGameProcess = PerformanceManager.ForegroundGame();
            }

            string mode = (s.KeyboardRgbMode ?? "gaming").ToLowerInvariant();
            string lighting = ProfileManager.Current.Lighting;
            if (lighting is "off" or "accent" or "gaming") mode = lighting;
            bool autoGaming = string.IsNullOrEmpty(lighting) && s.KeyboardRgbGamingAutoSwitch && ActiveGameProcess != null && mode != "off";
            bool isGaming = mode == "gaming" || autoGaming;
            GamingActiveNow = isGaming;

            if (isGaming != lastGamingState || !string.Equals(lastGameName, ActiveGameProcess, StringComparison.Ordinal))
            {
                lastGamingState = isGaming;
                lastGameName = ActiveGameProcess;
                smoothInit = false;
                _dirty = true;
                lastAppliedStaticSig = null;
                NotifyUi();
            }

            double bright = Math.Clamp(s.KeyboardRgbBrightness, 0.05, 1.0);
            double speed = Math.Clamp(s.KeyboardRgbSpeed, 0.2, 3.0);
            byte mgBright = (byte)Math.Clamp(Math.Round(bright * 4.0), 1, 4);
            byte mgSpeed = (byte)Math.Clamp(Math.Round((speed - 0.2) / 2.8 * 4.0), 0, 4);

            bool animated = false;
            Color primaryColor = RgbEngine.ParseOrDefault(s.KeyboardRgbColor1, Color.FromRgb(0xBF, 0x5A, 0xF2));
            var pv = usePreviewA ? previewA : previewB;
            usePreviewA = !usePreviewA;

            if (mode == "off" && !autoGaming)
            {
                primaryColor = Colors.Black;
                pv[0] = pv[1] = pv[2] = Colors.Black;
                string sig = "off";
                if (_dirty || lastAppliedStaticSig != sig)
                {
                    _dirty = false;
                    lastAppliedStaticSig = sig;
                    monsGeekInScreenSync = false;
                    SendStaticHardwareOrOpenRgb(0, 0, 0, Colors.Black, false, null, turnOff: true);
                }
            }
            else if (isGaming)
            {
                animated = true;
                var domRaw = sampler.SampleKeyboardFrameInto(GridCols, GridRows, Math.Clamp(s.KeyboardRgbGamingSaturation, 0.8, 2.2), rawGridBuf);
                double alpha = Math.Clamp(1.0 - s.KeyboardRgbGamingSmoothness, 0.12, 0.85);
                if (!smoothInit)
                {
                    smoothDomR = domRaw.R; smoothDomG = domRaw.G; smoothDomB = domRaw.B;
                    for (int i = 0; i < rawGridBuf.Length; i++)
                    {
                        smoothGridR[i] = rawGridBuf[i].R;
                        smoothGridG[i] = rawGridBuf[i].G;
                        smoothGridB[i] = rawGridBuf[i].B;
                    }
                    smoothInit = true;
                }
                else
                {
                    smoothDomR += (domRaw.R - smoothDomR) * alpha;
                    smoothDomG += (domRaw.G - smoothDomG) * alpha;
                    smoothDomB += (domRaw.B - smoothDomB) * alpha;
                    for (int i = 0; i < rawGridBuf.Length; i++)
                    {
                        smoothGridR[i] += (rawGridBuf[i].R - smoothGridR[i]) * alpha;
                        smoothGridG[i] += (rawGridBuf[i].G - smoothGridG[i]) * alpha;
                        smoothGridB[i] += (rawGridBuf[i].B - smoothGridB[i]) * alpha;
                    }
                }

                primaryColor = RgbEngine.ScaleColor((byte)Math.Clamp(smoothDomR, 0, 255), (byte)Math.Clamp(smoothDomG, 0, 255), (byte)Math.Clamp(smoothDomB, 0, 255), bright);
                for (int i = 0; i < gridBuf.Length; i++)
                {
                    gridBuf[i] = RgbEngine.ScaleColor(
                        (byte)Math.Clamp(smoothGridR[i], 0, 255),
                        (byte)Math.Clamp(smoothGridG[i], 0, 255),
                        (byte)Math.Clamp(smoothGridB[i], 0, 255),
                        bright);
                }

                pv[0] = gridBuf[2 * GridCols + 2];
                pv[1] = primaryColor;
                pv[2] = gridBuf[2 * GridCols + 13];
                SendRamLiveFrame(primaryColor, gridBuf, mgBright, ref monsGeekInScreenSync);
                lastAppliedStaticSig = null;
                _dirty = false;
            }
            else if (mode == "perkey")
            {
                var perKeyMap = s.KeyboardRgbPerKeyColors ?? new Dictionary<string, string>();
                var cLeft = GetPerKeyColorOrDefault(perKeyMap, "a", primaryColor);
                var cMid = GetPerKeyColorOrDefault(perKeyMap, "space", primaryColor);
                var cRight = GetPerKeyColorOrDefault(perKeyMap, "enter_iso", primaryColor);
                pv[0] = RgbEngine.ScaleColor(cLeft, bright);
                pv[1] = RgbEngine.ScaleColor(cMid, bright);
                pv[2] = RgbEngine.ScaleColor(cRight, bright);

                ulong mapHash = HashPerKeyColors(perKeyMap);
                string sig = $"perkey:{s.KeyboardRgbLayout}:{mgBright}:{perKeyMap.Count}:{mapHash:x16}";
                if (_perKeyUploadPending || (_dirty && lastAppliedStaticSig != sig))
                {
                    bool doFlashUpload = _perKeyUploadPending || lastAppliedStaticSig == null ||
                                         !lastAppliedStaticSig.StartsWith("perkey:", StringComparison.Ordinal) ||
                                         lastAppliedStaticSig != sig;
                    _perKeyUploadPending = false;
                    _dirty = false;
                    lastAppliedStaticSig = sig;
                    monsGeekInScreenSync = false;
                    ApplyPerKeyColors(perKeyMap, s.KeyboardRgbLayout, bright, mgBright, uploadMonsGeekFlash: doFlashUpload);
                }
                else
                {
                    _dirty = false;
                }
            }
            else if (mode == "hw_effect")
            {
                int fx = Math.Clamp(s.KeyboardRgbHwEffect, 1, 24);
                bool dazzle = s.KeyboardRgbHwDazzle;
                if (dazzle)
                {
                    pv[0] = RgbEngine.HsvToColor((now * 0.15) % 1.0, 1, bright);
                    pv[1] = RgbEngine.HsvToColor((now * 0.15 + 0.33) % 1.0, 1, bright);
                    pv[2] = RgbEngine.HsvToColor((now * 0.15 + 0.66) % 1.0, 1, bright);
                }
                else
                {
                    pv[0] = RgbEngine.ScaleColor(primaryColor, bright);
                    pv[1] = RgbEngine.ScaleColor(primaryColor, bright * 0.75);
                    pv[2] = pv[0];
                }

                string sig = $"hw:{fx}:{dazzle}:{mgSpeed}:{mgBright}:{primaryColor.R},{primaryColor.G},{primaryColor.B}";
                if (_dirty || lastAppliedStaticSig != sig)
                {
                    _dirty = false;
                    lastAppliedStaticSig = sig;
                    monsGeekInScreenSync = false;
                    SendStaticHardwareOrOpenRgb((byte)fx, mgSpeed, mgBright, primaryColor, dazzle, null, turnOff: false);
                }
                // Für OpenRGB-Tastaturen animieren wir einen weichen Fallback-Effekt, wenn kein nativer MonsGeek aktiv ist
                if (!ActiveIsNativeMonsGeek && HasOpenRgbConnection())
                {
                    animated = true;
                    phase = (phase + dt * 0.16 * speed) % 1.0;
                    Color[]? stops = null;
                    if (!dazzle)
                    {
                        pcStops[0] = primaryColor;
                        pcStops[1] = RgbEngine.ScaleColor(primaryColor, 0.3);
                        stops = [pcStops[0], pcStops[1]];
                    }
                    BuildRainbowOrGradientGridInto(GridCols, GridRows, phase, stops, bright, gridBuf);
                    SendOpenRgbGrid(gridBuf);
                }
            }
            else if (mode == "static")
            {
                var c = RgbEngine.ScaleColor(primaryColor, bright);
                pv[0] = pv[1] = pv[2] = c;
                string sig = $"static:{mgBright}:{primaryColor.R},{primaryColor.G},{primaryColor.B}";
                if (_dirty || lastAppliedStaticSig != sig)
                {
                    _dirty = false;
                    lastAppliedStaticSig = sig;
                    monsGeekInScreenSync = false;
                    Array.Fill(gridBuf, c);
                    SendStaticHardwareOrOpenRgb(1 /* Constant */, 2, mgBright, primaryColor, false, gridBuf, turnOff: false);
                }
            }
            else if (mode == "accent")
            {
                var c = RgbEngine.ScaleColor(Theme.Accent, bright);
                pv[0] = pv[1] = pv[2] = c;
                string sig = $"accent:{mgBright}:{Theme.Accent.R},{Theme.Accent.G},{Theme.Accent.B}";
                if (_dirty || lastAppliedStaticSig != sig)
                {
                    _dirty = false;
                    lastAppliedStaticSig = sig;
                    monsGeekInScreenSync = false;
                    Array.Fill(gridBuf, c);
                    SendStaticHardwareOrOpenRgb(1 /* Constant */, 2, mgBright, Theme.Accent, false, gridBuf, turnOff: false);
                }
            }
            else if (mode == "sync_pc")
            {
                animated = true;
                var pcCols = RgbEngine.LivePreviewColors;
                var c0 = pcCols.Length > 0 ? RgbEngine.ScaleColor(pcCols[0], bright) : primaryColor;
                var c1 = pcCols.Length > 1 ? RgbEngine.ScaleColor(pcCols[1], bright) : c0;
                var c2 = pcCols.Length > 2 ? RgbEngine.ScaleColor(pcCols[2], bright) : c0;
                pv[0] = c0; pv[1] = c1; pv[2] = c2;
                pcStops[0] = c0; pcStops[1] = c1; pcStops[2] = c2;
                BuildHorizontalStopsGridInto(GridCols, GridRows, pcStops, gridBuf);
                SendRamLiveFrame(c1, gridBuf, mgBright, ref monsGeekInScreenSync);
                lastAppliedStaticSig = null;
                _dirty = false;
            }
            else if (mode == "audio")
            {
                animated = true;
                AudioMonitor.Instance.Start();
                int n = AudioMonitor.Instance.CopyLatest(audioBuf);
                double sumSq = 0;
                for (int i = 0; i < n; i++) sumSq += audioBuf[i] * audioBuf[i];
                double rms = n > 0 ? Math.Sqrt(sumSq / n) : 0;
                double level = Math.Clamp(rms * 5.2, 0.08, 1.0);
                phase = (phase + dt * (0.08 + level * 0.45) * speed) % 1.0;
                var stops = ResolveGradientStops(s);
                var col = RgbEngine.ScaleColor(RgbEngine.SampleGradient(stops, phase), bright * level);
                pv[0] = RgbEngine.ScaleColor(RgbEngine.SampleGradient(stops, phase), bright * Math.Clamp(level * 0.85, 0.1, 1));
                pv[1] = col;
                pv[2] = RgbEngine.ScaleColor(RgbEngine.SampleGradient(stops, (phase + 0.3) % 1.0), bright * level);
                BuildAudioBarsGridInto(GridCols, GridRows, stops, phase, level, bright, gridBuf);
                SendRamLiveFrame(col, gridBuf, mgBright, ref monsGeekInScreenSync);
                lastAppliedStaticSig = null;
                _dirty = false;
            }
            else if (mode == "breathing")
            {
                animated = true;
                phase = (phase + dt * 0.40 * speed) % 2.0;
                var c1 = primaryColor;
                var c2 = RgbEngine.ParseOrDefault(s.KeyboardRgbColor2, c1);
                double wave = 0.5 - 0.5 * Math.Cos(phase * Math.PI * 2.0);
                double pulse = 0.08 + 0.92 * wave;
                var col = RgbEngine.ScaleColor(phase < 1.0 ? c1 : c2, bright * pulse);
                pv[0] = pv[1] = pv[2] = col;
                Array.Fill(gridBuf, col);
                SendRamLiveFrame(col, gridBuf, mgBright, ref monsGeekInScreenSync);
                lastAppliedStaticSig = null;
                _dirty = false;
            }
            else if (mode == "rainbow")
            {
                animated = true;
                phase = (phase + dt * 0.15 * speed) % 1.0;
                pv[0] = RgbEngine.ScaleColor(RgbEngine.HsvToColor(phase, 1.0, 1.0), bright);
                pv[1] = RgbEngine.ScaleColor(RgbEngine.HsvToColor((phase + 0.33) % 1.0, 1.0, 1.0), bright);
                pv[2] = RgbEngine.ScaleColor(RgbEngine.HsvToColor((phase + 0.66) % 1.0, 1.0, 1.0), bright);
                // Auf MonsGeek nativ läuft Hardware-Wave im Dazzle-Modus ultra-flüssig per-Key ohne USB-Traffic!
                if (ActiveIsNativeMonsGeek)
                {
                    string sig = $"rainbow_hw:{mgSpeed}:{mgBright}";
                    if (_dirty || lastAppliedStaticSig != sig)
                    {
                        _dirty = false;
                        lastAppliedStaticSig = sig;
                        monsGeekInScreenSync = false;
                        SendStaticHardwareOrOpenRgb(4 /* Wave */, mgSpeed, mgBright, Colors.White, dazzle: true, null, turnOff: false);
                    }
                }
                if (HasOpenRgbConnection())
                {
                    BuildRainbowOrGradientGridInto(GridCols, GridRows, phase, null, bright, gridBuf);
                    SendOpenRgbGrid(gridBuf);
                }
            }
            else // "gradient"
            {
                animated = true;
                phase = (phase + dt * 0.12 * speed) % 1.0;
                var stops = ResolveGradientStops(s);
                pv[0] = RgbEngine.ScaleColor(RgbEngine.SampleGradient(stops, phase), bright);
                pv[1] = RgbEngine.ScaleColor(RgbEngine.SampleGradient(stops, (phase + 0.25) % 1.0), bright);
                pv[2] = RgbEngine.ScaleColor(RgbEngine.SampleGradient(stops, (phase + 0.5) % 1.0), bright);
                BuildRainbowOrGradientGridInto(GridCols, GridRows, phase, stops, bright, gridBuf);
                SendRamLiveFrame(pv[1], gridBuf, mgBright, ref monsGeekInScreenSync);
                lastAppliedStaticSig = null;
                _dirty = false;
            }

            LivePreviewColors = pv;

            if (tick - lastUiPush > (animated ? 180 : 500))
            {
                lastUiPush = tick;
                NotifyUi();
            }

            if (animated)
                _wake.WaitOne(isGaming ? 40 : 45);
            else
                _wake.WaitOne(350);
            if (!_running) break;
        }
    }

    static ulong HashPerKeyColors(Dictionary<string, string> map)
    {
        ulong h = 14695981039346656037UL;
        foreach (var (k, v) in map.OrderBy(kv => kv.Key, StringComparer.Ordinal))
        {
            foreach (char ch in k) { h ^= ch; h *= 1099511628211UL; }
            h ^= 0xFF; h *= 1099511628211UL;
            if (v != null)
                foreach (char ch in v) { h ^= ch; h *= 1099511628211UL; }
            h ^= 0xFE; h *= 1099511628211UL;
        }
        return h;
    }

    static bool HasOpenRgbConnection()
    {
        lock (SyncLock) return _openRgb is { IsConnected: true };
    }

    static Color GetPerKeyColorOrDefault(Dictionary<string, string> map, string keyId, Color fallback)
    {
        if (map.TryGetValue(keyId, out var hex) && Theme.TryParse(hex, out var parsed))
            return parsed;
        return fallback;
    }

    static Color[] ResolveGradientStops(ShellSettings s)
    {
        if (!string.Equals(s.KeyboardRgbGradientPreset, "custom", StringComparison.OrdinalIgnoreCase))
        {
            var found = RgbEngine.GradientPresets.FirstOrDefault(p =>
                string.Equals(p.Key, s.KeyboardRgbGradientPreset, StringComparison.OrdinalIgnoreCase));
            if (found.Stops is { Length: > 0 }) return found.Stops;
        }
        var c1 = RgbEngine.ParseOrDefault(s.KeyboardRgbColor1, Color.FromRgb(0xBF, 0x5A, 0xF2));
        var c2 = RgbEngine.ParseOrDefault(s.KeyboardRgbColor2, Color.FromRgb(0x38, 0xC6, 0xF4));
        return [c1, c2];
    }

    static void BuildHorizontalStopsGridInto(int cols, int rows, Color[] stops, Color[] arr)
    {
        for (int c = 0; c < cols; c++)
        {
            double t = cols > 1 ? (double)c / (cols - 1) : 0;
            var col = RgbEngine.SampleGradient(stops, t * 0.66);
            for (int r = 0; r < rows; r++) arr[r * cols + c] = col;
        }
    }

    static void BuildRainbowOrGradientGridInto(int cols, int rows, double phase, Color[]? stops, double bright, Color[] arr)
    {
        for (int c = 0; c < cols; c++)
        {
            double t = (phase + (double)c / cols) % 1.0;
            var col = stops == null
                ? RgbEngine.ScaleColor(RgbEngine.HsvToColor(t, 1.0, 1.0), bright)
                : RgbEngine.ScaleColor(RgbEngine.SampleGradient(stops, t), bright);
            for (int r = 0; r < rows; r++) arr[r * cols + c] = col;
        }
    }

    static void BuildAudioBarsGridInto(int cols, int rows, Color[] stops, double phase, double level, double bright, Color[] arr)
    {
        double litRows = level * rows;
        for (int r = 0; r < rows; r++)
        {
            int fromBottom = rows - 1 - r;
            double rowGain = Math.Clamp(litRows - fromBottom, 0.08, 1.0);
            for (int c = 0; c < cols; c++)
            {
                double t = (phase + (double)c / cols * 0.5) % 1.0;
                arr[r * cols + c] = RgbEngine.ScaleColor(RgbEngine.SampleGradient(stops, t), bright * rowGain);
            }
        }
    }

    /// <summary>Sendet einen schnellen Live-RAM-Frame (MonsGeek Mode 21 ScreenSync 0x0E + OpenRGB 2D-Grid).</summary>
    static void SendRamLiveFrame(Color domColor, Color[] grid, byte mgBright, ref bool monsGeekInScreenSync)
    {
        lock (SyncLock)
        {
            if (_monsgeek is { IsOpen: true })
            {
                if (!monsGeekInScreenSync)
                {
                    if (_monsgeek.SetLedParams(21 /* ScreenSync */, 4, mgBright, domColor, dazzle: false, layer: 0))
                        monsGeekInScreenSync = true;
                }
                if (!_monsgeek.SendScreenColor(domColor.R, domColor.G, domColor.B))
                {
                    _monsgeek.Dispose();
                    _monsgeek = null;
                    monsGeekInScreenSync = false;
                    ActiveIsNativeMonsGeek = false;
                    ActiveControllerReady = _openRgb is { IsConnected: true, Keyboards.Count: > 0 };
                }
            }
            if (_openRgb is { IsConnected: true })
            {
                if (!_openRgb.SendGridColors(16, 6, grid))
                {
                    _openRgb.Dispose();
                    _openRgb = null;
                    ActiveControllerReady = _monsgeek is { IsOpen: true };
                }
            }
        }
    }

    static void SendOpenRgbGrid(Color[] grid)
    {
        lock (SyncLock)
        {
            if (_openRgb is { IsConnected: true })
            {
                if (!_openRgb.SendGridColors(16, 6, grid))
                {
                    _openRgb.Dispose();
                    _openRgb = null;
                    ActiveControllerReady = _monsgeek is { IsOpen: true };
                }
            }
        }
    }

    static void SendStaticHardwareOrOpenRgb(byte mgMode, byte mgSpeed, byte mgBright, Color color, bool dazzle, Color[]? openRgbGrid, bool turnOff)
    {
        lock (SyncLock)
        {
            if (_monsgeek is { IsOpen: true })
            {
                bool ok = _monsgeek.SetLedParams(turnOff ? (byte)0 : mgMode, mgSpeed, mgBright, color, dazzle, layer: 0);
                if (!ok)
                {
                    _monsgeek.Dispose();
                    _monsgeek = null;
                    ActiveIsNativeMonsGeek = false;
                    ActiveControllerReady = _openRgb is { IsConnected: true, Keyboards.Count: > 0 };
                }
            }
            if (_openRgb is { IsConnected: true } && openRgbGrid != null)
            {
                if (!_openRgb.SendGridColors(16, 6, openRgbGrid))
                {
                    _openRgb.Dispose();
                    _openRgb = null;
                    ActiveControllerReady = _monsgeek is { IsOpen: true };
                }
            }
        }
    }

    /// <summary>Schreibt individuelle Per-Key-Farben in die FUN68/MonsGeek UserPicture-Schicht (0x0C + Mode 13) und/oder OpenRGB.</summary>
    static void ApplyPerKeyColors(Dictionary<string, string> perKeyHex, string? layout, double bright, byte mgBright, bool uploadMonsGeekFlash)
    {
        var keys = KeysForLayout(layout).ToArray();
        var fb = new byte[MonsGeekHidDriver.UserPicBytes]; // 126 * 3 = 378 Bytes
        var openRgbByName = new Dictionary<string, Color>(StringComparer.OrdinalIgnoreCase);

        foreach (var k in keys)
        {
            var col = Colors.Black;
            if (perKeyHex.TryGetValue(k.Id, out var hex) && Theme.TryParse(hex, out var parsed))
                col = RgbEngine.ScaleColor(parsed, bright);

            void PutSlot(int pos)
            {
                if (pos < 0 || pos >= 126) return;
                int off = pos * 3;
                fb[off] = col.R;
                fb[off + 1] = col.G;
                fb[off + 2] = col.B;
            }

            PutSlot(k.MatrixPos);
            if (k.AltMatrixPos >= 0) PutSlot(k.AltMatrixPos);
            if (!string.IsNullOrEmpty(k.OpenRgbKeyName))
                openRgbByName[k.OpenRgbKeyName] = col;
        }

        lock (SyncLock)
        {
            if (_monsgeek is { IsOpen: true })
            {
                bool ok = uploadMonsGeekFlash
                    ? _monsgeek.UploadUserPicAndActivate(0, fb, mgBright)
                    : _monsgeek.SetLedParams(13 /* UserPicture */, 4, mgBright, Color.FromRgb(0, 200, 200), dazzle: false, layer: 0);

                LastStatusMessage = ok
                    ? $"✓ Per-Key-Profil auf {_monsgeek.DisplayName} übertragen"
                    : "⚠ Übertragung fehlgeschlagen – Tastatur prüfen";
                if (!ok)
                {
                    _monsgeek.Dispose();
                    _monsgeek = null;
                    ActiveIsNativeMonsGeek = false;
                    ActiveControllerReady = _openRgb is { IsConnected: true, Keyboards.Count: > 0 };
                }
            }

            if (_openRgb is { IsConnected: true })
            {
                if (_openRgb.SendPerKeyByName(openRgbByName, Colors.Black))
                    LastStatusMessage = "✓ Per-Key-Profil via OpenRGB angewendet";
            }
        }
        NotifyUi();
    }
}

// =========================================================================
//  1. Nativer USB-HID / 2.4GHz-Dongle / BLE Treiber für MonsGeek FUN68 ISO HE
//     & alle RongYuan RY5088 / Akko / MonsGeek Tastaturen
// =========================================================================
internal sealed class MonsGeekHidDriver : IDisposable
{
    public const int ReportSize = 65;      // 1 Byte Report-ID (0x00) + 64 Bytes Payload
    public const int UserPicBytes = 378;   // 126 LED-Matrix-Slots × 3 Bytes RGB

    const byte CmdSetLedParam = 0x07;
    const byte CmdSetUserPic = 0x0C;
    const byte CmdSetScreenColor = 0x0E;
    const byte CmdGetUsbVersion = 0x8F;
    const byte CmdGetDongleStatus = 0xF7;
    const byte CmdGetCachedResponse = 0xFC;

    // Bekannte 2.4GHz-Dongle-PIDs der MonsGeek/Akko-Familie
    static readonly HashSet<ushort> DonglePids = [0x5026, 0x502B, 0x5038, 0x503A, 0x503D, 0x5006];

    // Verifizierte dev_id -> Modellnamen (inkl. FUN68 ISO HE = 3429!)
    static readonly Dictionary<uint, (string Name, int KeyCount)> BuiltinDevIds = new()
    {
        [3429] = ("MonsGeek FUN68 ISO HE", 69),
        [2811] = ("MonsGeek FUN68 HE (Tri-Mode)", 68),
        [3091] = ("MonsGeek FUN68 HE (8K)", 68),
        [3147] = ("MonsGeek FUN68", 68),
        [2299] = ("MonsGeek FUN60 HE", 61),
        [2304] = ("MonsGeek FUN60 Pro HE", 61),
        [2305] = ("MonsGeek FUN60 Pro HE", 61),
        [2464] = ("MonsGeek FUN60 Pro HE", 61),
        [2600] = ("MonsGeek FUN60 Pro HE", 61),
        [2785] = ("MonsGeek FUN60 Pro HE", 61),
        [2306] = ("MonsGeek FUN60 Max HE", 61),
        [3299] = ("MonsGeek FUN60 Max HE", 61),
        [2307] = ("MonsGeek FUN60 Ultra HE", 61),
        [2352] = ("MonsGeek FUN60 Ultra HE", 61),
        [2381] = ("MonsGeek FUN60 Ultra HE", 61),
        [2387] = ("MonsGeek FUN60 Ultra HE", 61),
        [2648] = ("MonsGeek FUN75 HE", 82),
        [2819] = ("MonsGeek M1 V5 HE", 82),
        [2679] = ("MonsGeek M1 V5 TMR", 82),
        [2949] = ("MonsGeek M1 V5 TMR", 82),
        [2601] = ("MonsGeek M2 V5 HE", 98),
        [2845] = ("MonsGeek M2 V5 HE", 98),
        [2585] = ("MonsGeek M3 V5 HE", 87),
        [2874] = ("MonsGeek M3 V5 HE", 87),
        [2807] = ("Akko 5075B V2 HE", 82),
        [3129] = ("Akko 5075S HE", 82),
        [2829] = ("Akko 5087B V2 HE", 87),
        [3131] = ("Akko 5087S HE", 87),
        [3269] = ("MonsGeek Shine68 HE", 68),
        [3270] = ("MonsGeek Shine68 HE", 68),
    };

    IntPtr _handle;
    readonly bool _isBle;
    readonly bool _isDongle;
    readonly byte[] _txBuf = new byte[ReportSize];
    byte _lastScreenR = 255, _lastScreenG = 255, _lastScreenB = 255;
    bool _hasScreenColor;

    public ushort VendorId { get; }
    public ushort ProductId { get; }
    public uint DeviceId { get; }
    public string FirmwareVersion { get; }
    public string DisplayName { get; }
    public string ConnectionType { get; }
    public int KeyCount { get; }
    public bool IsOpen => _handle != IntPtr.Zero && _handle != new IntPtr(-1);

    MonsGeekHidDriver(IntPtr handle, ushort vid, ushort pid, uint devId, string fwVer, string displayName, string connType, int keyCount, bool isDongle, bool isBle)
    {
        _handle = handle;
        VendorId = vid;
        ProductId = pid;
        DeviceId = devId;
        FirmwareVersion = fwVer;
        DisplayName = displayName;
        ConnectionType = connType;
        KeyCount = keyCount;
        _isDongle = isDongle;
        _isBle = isBle;
    }

    public static MonsGeekHidDriver? TryOpen()
    {
        HidNative.HidD_GetHidGuid(out var guid);
        IntPtr info = HidNative.SetupDiGetClassDevs(ref guid, IntPtr.Zero, IntPtr.Zero, 0x12);
        if (info == IntPtr.Zero || info == new IntPtr(-1)) return null;

        try
        {
            var ifData = new HidNative.SP_DEVICE_INTERFACE_DATA { cbSize = (uint)Marshal.SizeOf<HidNative.SP_DEVICE_INTERFACE_DATA>() };
            uint minReq = (uint)(IntPtr.Size == 8 ? 8 : 6);
            for (uint i = 0; HidNative.SetupDiEnumDeviceInterfaces(info, IntPtr.Zero, ref guid, i, ref ifData); i++)
            {
                HidNative.SetupDiGetDeviceInterfaceDetail(info, ref ifData, IntPtr.Zero, 0, out uint req, IntPtr.Zero);
                if (req < minReq || req > 65536) continue;
                IntPtr mem = Marshal.AllocHGlobal((int)req);
                try
                {
                    Marshal.WriteInt32(mem, (int)minReq);
                    if (!HidNative.SetupDiGetDeviceInterfaceDetail(info, ref ifData, mem, req, out _, IntPtr.Zero)) continue;
                    string? path = Marshal.PtrToStringAuto(IntPtr.Add(mem, 4));
                    if (string.IsNullOrEmpty(path)) continue;

                    IntPtr h = HidNative.CreateFile(path, 0xC0000000u /* RW */, 3u /* SHARE_RW */, IntPtr.Zero, 3u, 0u, IntPtr.Zero);
                    if (h == IntPtr.Zero || h == new IntPtr(-1)) continue;

                    bool transferred = false;
                    try
                    {
                        var attr = new HidNative.HIDD_ATTRIBUTES { Size = (uint)Marshal.SizeOf<HidNative.HIDD_ATTRIBUTES>() };
                        if (!HidNative.HidD_GetAttributes(h, ref attr)) continue;

                        if (!HidNative.HidD_GetPreparsedData(h, out var ppd)) continue;
                        int capStatus = HidNative.HidP_GetCaps(ppd, out var caps);
                        HidNative.HidD_FreePreparsedData(ppd);
                        if (capStatus != 0x00110000 /* HIDP_STATUS_SUCCESS */) continue;

                        bool isUsbVendor = (caps.UsagePage == 0xFFFF || caps.UsagePage == 0xFF00)
                                           && caps.Usage == 0x02
                                           && caps.FeatureReportByteLength >= ReportSize;
                        bool isBleVendor = caps.UsagePage == 0xFF55 && caps.Usage == 0x0202 && caps.OutputReportByteLength >= ReportSize;

                        if (!isUsbVendor && !isBleVendor) continue;

                        string prod = HidNative.GetProductString(h);
                        bool knownVid = HidKeyboardScanner.IsMonsGeekOrRoyuanVid(attr.VendorID);
                        bool nameMatch = prod.Contains("MonsGeek", StringComparison.OrdinalIgnoreCase)
                                         || prod.Contains("Akko", StringComparison.OrdinalIgnoreCase)
                                         || prod.Contains("FUN68", StringComparison.OrdinalIgnoreCase)
                                         || prod.Contains("FUN60", StringComparison.OrdinalIgnoreCase);

                        if (!knownVid && !nameMatch) continue;

                        bool isDongle = !isBleVendor && (DonglePids.Contains(attr.ProductID) || LooksLikeDongle(prod));
                        uint devId = 0;
                        string fwVer = "—";

                        if (!isBleVendor)
                            TryQueryDeviceInfo(h, isDongle, out devId, out fwVer);

                        var (resolvedName, keyCount) = ResolveModelName(attr.VendorID, attr.ProductID, devId, prod);
                        string connType = isBleVendor ? "Bluetooth" : (isDongle ? "2.4 GHz Wireless" : "USB Kabel");
                        var drv = new MonsGeekHidDriver(h, attr.VendorID, attr.ProductID, devId, fwVer, resolvedName, connType, keyCount, isDongle, isBleVendor);
                        transferred = true;
                        return drv;
                    }
                    finally
                    {
                        if (!transferred) HidNative.CloseHandle(h);
                    }
                }
                finally { Marshal.FreeHGlobal(mem); }
            }
        }
        catch (Exception ex) { Config.Log(ex); }
        finally { HidNative.SetupDiDestroyDeviceInfoList(info); }
        return null;
    }

    static bool LooksLikeDongle(string prod)
    {
        if (string.IsNullOrWhiteSpace(prod)) return false;
        return prod.Contains("wireless", StringComparison.OrdinalIgnoreCase)
            || prod.Contains("2.4g", StringComparison.OrdinalIgnoreCase)
            || prod.Contains("dongle", StringComparison.OrdinalIgnoreCase)
            || prod.Contains("receiver", StringComparison.OrdinalIgnoreCase);
    }

    static (string Name, int KeyCount) ResolveModelName(ushort vid, ushort pid, uint devId, string usbProduct)
    {
        if (devId > 0 && BuiltinDevIds.TryGetValue(devId, out var built))
            return built;
        if (devId > 0 && KeyboardResourceManager.TryLookupExtendedDevice(devId, out var extName, out int extKeys))
            return (extName, extKeys > 0 ? extKeys : 68);
        // FUN68 ISO HE direkte VID/PID-Erkennung (0x38EE:0x0009 = ry5088_fun68_uk_dm_8k)
        if (vid == 0x38EE && pid == 0x0009)
            return ("MonsGeek FUN68 ISO HE", 69);
        if (!string.IsNullOrWhiteSpace(usbProduct))
            return (usbProduct, 68);
        return ($"MonsGeek / Akko Keyboard (0x{vid:X4}:0x{pid:X4})", 68);
    }

    /// <summary>Liest dev_id &amp; Firmware-Version über GET_USB_VERSION (0x8F).</summary>
    static bool TryQueryDeviceInfo(IntPtr h, bool isDongle, out uint devId, out string fwVer)
    {
        devId = 0;
        fwVer = "—";
        try
        {
            var req = BuildUsbReport(CmdGetUsbVersion, ReadOnlySpan<byte>.Empty, bit8Checksum: false);
            if (!HidNative.HidD_SetFeature(h, req, req.Length)) return false;

            if (isDongle)
            {
                Thread.Sleep(25);
                var flush = BuildUsbReport(CmdGetCachedResponse, ReadOnlySpan<byte>.Empty, bit8Checksum: false);
                HidNative.HidD_SetFeature(h, flush, flush.Length);
                Thread.Sleep(15);
            }
            else
            {
                Thread.Sleep(8);
            }

            var resp = new byte[ReportSize];
            resp[0] = 0x00;
            if (!HidNative.HidD_GetFeature(h, resp, resp.Length)) return false;
            if (resp[1] != CmdGetUsbVersion) return false;

            devId = BitConverter.ToUInt32(resp, 2);
            ushort verRaw = BitConverter.ToUInt16(resp, 8);
            if (verRaw > 0) fwVer = $"v{verRaw}";
            return true;
        }
        catch { return false; }
    }

    /// <summary>Baut einen 65-Byte USB-HID Feature-Report (Report-ID 0x00 + 64B Payload + Bit7/Bit8-Checksumme).</summary>
    public static byte[] BuildUsbReport(byte cmd, ReadOnlySpan<byte> data, bool bit8Checksum)
    {
        var buf = new byte[ReportSize];
        buf[0] = 0x00;
        buf[1] = cmd;
        int len = Math.Min(data.Length, ReportSize - 2);
        if (len > 0) data.Slice(0, len).CopyTo(buf.AsSpan(2));
        ApplyChecksum(buf.AsSpan(1, 64), bit8Checksum);
        return buf;
    }

    /// <summary>Baut einen 65-Byte BLE Vendor-Report (Report-ID 0x06, Marker 0x55, Cmd, Payload, Checksumme).</summary>
    public static byte[] BuildBleReport(byte cmd, ReadOnlySpan<byte> data, bool bit8Checksum)
    {
        var buf = new byte[ReportSize];
        buf[0] = 0x06;
        buf[1] = 0x55;
        buf[2] = cmd;
        int len = Math.Min(data.Length, ReportSize - 3);
        if (len > 0) data.Slice(0, len).CopyTo(buf.AsSpan(3));
        ApplyChecksum(buf.AsSpan(2, 63), bit8Checksum);
        return buf;
    }

    /// <summary>Verifizierte RongYuan/MonsGeek-Prüfsumme: Bit7 = Byte 7, Bit8 (LED 0x07/0x08) = Byte 8.</summary>
    public static void ApplyChecksum(Span<byte> frame, bool bit8Checksum)
    {
        int n = bit8Checksum ? 8 : 7;
        int sum = 0;
        for (int i = 0; i < n; i++) sum += frame[i];
        frame[n] = (byte)((255 - (sum & 0xFF)) & 0xFF);
    }

    bool SendCommand(byte cmd, ReadOnlySpan<byte> data, bool bit8Checksum)
    {
        if (!IsOpen) return false;
        try
        {
            Array.Clear(_txBuf);
            if (_isBle)
            {
                _txBuf[0] = 0x06;
                _txBuf[1] = 0x55;
                _txBuf[2] = cmd;
                int len = Math.Min(data.Length, ReportSize - 3);
                if (len > 0) data.Slice(0, len).CopyTo(_txBuf.AsSpan(3));
                ApplyChecksum(_txBuf.AsSpan(2, 63), bit8Checksum);
                return HidNative.WriteFile(_handle, _txBuf, (uint)_txBuf.Length, out _, IntPtr.Zero);
            }
            else
            {
                _txBuf[0] = 0x00;
                _txBuf[1] = cmd;
                int len = Math.Min(data.Length, ReportSize - 2);
                if (len > 0) data.Slice(0, len).CopyTo(_txBuf.AsSpan(2));
                ApplyChecksum(_txBuf.AsSpan(1, 64), bit8Checksum);
                return HidNative.HidD_SetFeature(_handle, _txBuf, _txBuf.Length);
            }
        }
        catch { return false; }
    }

    /// <summary>Setzt LED-Modus, Tempo (0..4), Helligkeit (0..4), Farbe &amp; Dazzle-Flag (Opcode 0x07, Bit8-Checksumme).</summary>
    public bool SetLedParams(byte mode, byte speedUser, byte brightness, Color color, bool dazzle, byte layer)
    {
        byte speedWire = (byte)(4 - Math.Min((int)speedUser, 4)); // Protokoll-Besonderheit: 0=schnell, 4=langsam
        byte br = (byte)Math.Min((int)brightness, 4);

        byte opt, r, g, b;
        if (mode == 13) // UserPicture
        {
            opt = (byte)(layer << 4);
            r = 0; g = 200; b = 200;
        }
        else
        {
            opt = dazzle ? (byte)7 : (byte)8;
            r = color.R; g = color.G; b = color.B;
        }

        ReadOnlySpan<byte> payload = [mode, speedWire, br, opt, r, g, b];
        _hasScreenColor = false;
        return SendCommand(CmdSetLedParam, payload, bit8Checksum: true);
    }

    /// <summary>Streamt Live-RGB direkt in den RAM der Tastatur (Mode 21 ScreenSync + Opcode 0x0E – kein Flash-Verschleiß).</summary>
    public bool SendScreenColor(byte r, byte g, byte b)
    {
        if (_hasScreenColor && _lastScreenR == r && _lastScreenG == g && _lastScreenB == b)
            return true;

        ReadOnlySpan<byte> payload = [r, g, b, 0, 0, 0];
        bool ok = SendCommand(CmdSetScreenColor, payload, bit8Checksum: false);
        if (ok)
        {
            _lastScreenR = r; _lastScreenG = g; _lastScreenB = b;
            _hasScreenColor = true;
        }
        return ok;
    }

    /// <summary>Überträgt den kompletten 378-Byte Per-Key-Framebuffer (7 Pakete à 56/42 Bytes, Opcode 0x0C) und aktiviert Mode 13.</summary>
    public bool UploadUserPicAndActivate(byte slot, byte[] rgb378, byte brightness)
    {
        if (!IsOpen || rgb378.Length < UserPicBytes) return false;

        const int chunkSize = 56;
        const int totalPages = 7; // 6*56 + 42 = 378

        for (int page = 0; page < totalPages; page++)
        {
            if (_isDongle) WaitDongleReady();

            int offset = page * chunkSize;
            int len = Math.Min(chunkSize, UserPicBytes - offset);
            bool isLast = page == totalPages - 1;

            // Payload hinter Cmd (0x0C): [slot, 0xFF, page, len, applyFlag, 0x00, checksumSlot(0), rgb...]
            var payload = new byte[7 + len];
            payload[0] = slot;
            payload[1] = 0xFF;
            payload[2] = (byte)page;
            payload[3] = (byte)len;
            payload[4] = (byte)(isLast ? 1 : 0);
            payload[5] = 0x00;
            payload[6] = 0x00; // wird durch ApplyChecksum (Bit7 = Byte 7 im Frame) überschrieben
            Buffer.BlockCopy(rgb378, offset, payload, 7, len);

            if (!SendCommand(CmdSetUserPic, payload, bit8Checksum: false))
                return false;

            Thread.Sleep(_isDongle ? 20 : 12);
        }

        Thread.Sleep(15);
        return SetLedParams(13 /* UserPicture */, 4, brightness, Color.FromRgb(0, 200, 200), dazzle: false, layer: slot);
    }

    void WaitDongleReady()
    {
        for (int attempt = 0; attempt < 8; attempt++)
        {
            try
            {
                var q = BuildUsbReport(CmdGetDongleStatus, ReadOnlySpan<byte>.Empty, bit8Checksum: false);
                if (!HidNative.HidD_SetFeature(_handle, q, q.Length)) return;
                var resp = new byte[ReportSize];
                resp[0] = 0x00;
                if (HidNative.HidD_GetFeature(_handle, resp, resp.Length) && resp[6] == 0x01)
                    return;
            }
            catch { return; }
            Thread.Sleep(8);
        }
    }

    public void Dispose()
    {
        if (IsOpen) { HidNative.CloseHandle(_handle); _handle = IntPtr.Zero; }
    }
}

// =========================================================================
//  2. OpenRGB SDK v3 TCP-Client (127.0.0.1:6742) für 500+ Tastaturen aller Marken
// =========================================================================
internal sealed class OpenRgbKeyboardDevice
{
    public int ControllerIndex { get; init; }
    public string Name { get; init; } = "";
    public string Vendor { get; init; } = "";
    public int LedCount { get; init; }
    public int MatrixWidth { get; init; }
    public int MatrixHeight { get; init; }
    public uint[]? MatrixMap { get; init; }
    public string[] LedNames { get; init; } = [];
    public int DirectModeIndex { get; init; } = -1;
}

internal sealed class OpenRgbSdkClient : IDisposable
{
    const string Host = "127.0.0.1";
    const int Port = 6742;
    const uint ProtocolVersion = 3;

    const uint PktRequestControllerCount = 0;
    const uint PktRequestControllerData = 1;
    const uint PktRequestProtocolVersion = 40;
    const uint PktSetClientName = 50;
    const uint PktUpdateLeds = 1050;
    const uint PktSetCustomMode = 1100;
    const int DeviceTypeKeyboard = 5;
    const int DeviceTypeKeypad = 18;
    const uint ModeFlagHasPerLedColor = 1u << 5;

    TcpClient? _tcp;
    NetworkStream? _stream;
    uint _negotiatedVersion = ProtocolVersion;
    Color[] _ledScratch = [];
    byte[] _payloadScratch = [];
    byte[] _frameScratch = [];
    public List<OpenRgbKeyboardDevice> Keyboards { get; } = new();
    public bool IsConnected => _tcp is { Connected: true } && _stream != null;

    public static OpenRgbSdkClient? TryConnect(int timeoutMs = 450)
    {
        TcpClient? tcp = null;
        try
        {
            tcp = new TcpClient();
            var ar = tcp.BeginConnect(Host, Port, null, null);
            using (ar.AsyncWaitHandle)
            {
                if (!ar.AsyncWaitHandle.WaitOne(timeoutMs)) { tcp.Close(); return null; }
            }
            tcp.EndConnect(ar);
            tcp.NoDelay = true;
            tcp.ReceiveTimeout = 1500;
            tcp.SendTimeout = 1500;

            var client = new OpenRgbSdkClient { _tcp = tcp, _stream = tcp.GetStream() };
            if (!client.Initialize())
            {
                client.Dispose();
                return null;
            }
            return client;
        }
        catch
        {
            try { tcp?.Dispose(); } catch { }
            return null;
        }
    }

    bool Initialize()
    {
        // 1. Protokollversion aushandeln (v3 kompatibel mit OpenRGB 0.9, 1.0 und 1.1)
        var verPayload = BitConverter.GetBytes(ProtocolVersion);
        if (!SendPacket(0, PktRequestProtocolVersion, verPayload)) return false;
        if (ReadPacket(out _, out uint respId, out var resp) && respId == PktRequestProtocolVersion && resp.Length >= 4)
            _negotiatedVersion = Math.Min(ProtocolVersion, BitConverter.ToUInt32(resp, 0));

        // 2. Client-Name senden
        var nameBytes = Encoding.UTF8.GetBytes("FancyEngine\0");
        if (!SendPacket(0, PktSetClientName, nameBytes)) return false;

        // 3. Controller-Anzahl abfragen
        if (!SendPacket(0, PktRequestControllerCount, ReadOnlySpan<byte>.Empty)) return false;
        if (!ReadPacket(out _, out respId, out resp) || respId != PktRequestControllerCount || resp.Length < 4) return false;
        uint count = Math.Min(BitConverter.ToUInt32(resp, 0), 64u);

        // 4. Tastatur-Controller auslesen
        var protoArg = BitConverter.GetBytes(_negotiatedVersion);
        for (uint idx = 0; idx < count; idx++)
        {
            if (!SendPacket(idx, PktRequestControllerData, protoArg)) break;
            if (!ReadPacket(out _, out uint dataPktId, out var data) || dataPktId != PktRequestControllerData) continue;

            var parsed = ParseControllerData((int)idx, data, _negotiatedVersion);
            if (parsed != null) Keyboards.Add(parsed);
        }
        foreach (var kb in Keyboards)
            SendPacket((uint)kb.ControllerIndex, PktSetCustomMode, ReadOnlySpan<byte>.Empty);
        return true;
    }

    public bool SendGridColors(int gridCols, int gridRows, Color[] grid)
    {
        if (!IsConnected || Keyboards.Count == 0) return false;
        foreach (var kb in Keyboards)
        {
            if (kb.LedCount <= 0) continue;
            if (_ledScratch.Length < kb.LedCount) _ledScratch = new Color[kb.LedCount];
            var colors = _ledScratch;
            if (kb.MatrixMap != null && kb.MatrixWidth > 0 && kb.MatrixHeight > 0)
            {
                var fallback = grid[grid.Length / 2];
                Array.Fill(colors, fallback, 0, kb.LedCount);
                for (int r = 0; r < kb.MatrixHeight; r++)
                {
                    int gr = Math.Clamp(r * gridRows / kb.MatrixHeight, 0, gridRows - 1);
                    for (int c = 0; c < kb.MatrixWidth; c++)
                    {
                        uint ledIdx = kb.MatrixMap[r * kb.MatrixWidth + c];
                        if (ledIdx < (uint)kb.LedCount)
                        {
                            int gc = Math.Clamp(c * gridCols / kb.MatrixWidth, 0, gridCols - 1);
                            colors[ledIdx] = grid[gr * gridCols + gc];
                        }
                    }
                }
            }
            else
            {
                for (int i = 0; i < kb.LedCount; i++)
                {
                    int gc = kb.LedCount > 1 ? i * (gridCols - 1) / (kb.LedCount - 1) : 0;
                    colors[i] = grid[(gridRows / 2) * gridCols + gc];
                }
            }
            if (!SendUpdateLeds(kb.ControllerIndex, colors.AsSpan(0, kb.LedCount))) return false;
        }
        return true;
    }

    public bool SendPerKeyByName(Dictionary<string, Color> keyColors, Color defaultColor)
    {
        if (!IsConnected || Keyboards.Count == 0) return false;
        foreach (var kb in Keyboards)
        {
            if (kb.LedCount <= 0) continue;
            if (_ledScratch.Length < kb.LedCount) _ledScratch = new Color[kb.LedCount];
            var colors = _ledScratch;
            for (int i = 0; i < kb.LedCount; i++)
            {
                string ledName = i < kb.LedNames.Length ? kb.LedNames[i] : "";
                if (!string.IsNullOrEmpty(ledName) && keyColors.TryGetValue(ledName, out var c))
                    colors[i] = c;
                else
                    colors[i] = defaultColor;
            }
            if (!SendUpdateLeds(kb.ControllerIndex, colors.AsSpan(0, kb.LedCount))) return false;
        }
        return true;
    }

    bool SendUpdateLeds(int controllerIdx, ReadOnlySpan<Color> colors)
    {
        int totalSize = 4 + 2 + colors.Length * 4;
        if (_payloadScratch.Length < totalSize) _payloadScratch = new byte[totalSize];
        var payload = _payloadScratch;
        BitConverter.TryWriteBytes(payload.AsSpan(0, 4), (uint)totalSize);
        BitConverter.TryWriteBytes(payload.AsSpan(4, 2), (ushort)colors.Length);
        int off = 6;
        for (int i = 0; i < colors.Length; i++)
        {
            payload[off++] = colors[i].R;
            payload[off++] = colors[i].G;
            payload[off++] = colors[i].B;
            payload[off++] = 0x00;
        }
        return SendPacket((uint)controllerIdx, PktUpdateLeds, payload.AsSpan(0, totalSize));
    }

    public static byte[] BuildPacketFrame(uint devId, uint pktId, ReadOnlySpan<byte> payload)
    {
        var frame = new byte[16 + payload.Length];
        frame[0] = (byte)'O'; frame[1] = (byte)'R'; frame[2] = (byte)'G'; frame[3] = (byte)'B';
        BitConverter.TryWriteBytes(frame.AsSpan(4, 4), devId);
        BitConverter.TryWriteBytes(frame.AsSpan(8, 4), pktId);
        BitConverter.TryWriteBytes(frame.AsSpan(12, 4), (uint)payload.Length);
        if (payload.Length > 0) payload.CopyTo(frame.AsSpan(16));
        return frame;
    }

    bool SendPacket(uint devId, uint pktId, ReadOnlySpan<byte> payload)
    {
        if (_stream == null) return false;
        try
        {
            int frameLen = 16 + payload.Length;
            if (_frameScratch.Length < frameLen) _frameScratch = new byte[frameLen];
            var frame = _frameScratch;
            frame[0] = (byte)'O'; frame[1] = (byte)'R'; frame[2] = (byte)'G'; frame[3] = (byte)'B';
            BitConverter.TryWriteBytes(frame.AsSpan(4, 4), devId);
            BitConverter.TryWriteBytes(frame.AsSpan(8, 4), pktId);
            BitConverter.TryWriteBytes(frame.AsSpan(12, 4), (uint)payload.Length);
            if (payload.Length > 0) payload.CopyTo(frame.AsSpan(16));
            _stream.Write(frame, 0, frameLen);
            return true;
        }
        catch { return false; }
    }

    bool ReadPacket(out uint devId, out uint pktId, out byte[] payload)
    {
        devId = 0; pktId = 0; payload = [];
        if (_stream == null) return false;
        try
        {
            var hdr = new byte[16];
            if (!ReadExact(_stream, hdr, 16)) return false;
            if (hdr[0] != (byte)'O' || hdr[1] != (byte)'R' || hdr[2] != (byte)'G' || hdr[3] != (byte)'B') return false;
            devId = BitConverter.ToUInt32(hdr, 4);
            pktId = BitConverter.ToUInt32(hdr, 8);
            uint size = BitConverter.ToUInt32(hdr, 12);
            if (size > 8 * 1024 * 1024) return false;
            payload = size == 0 ? [] : new byte[size];
            return size == 0 || ReadExact(_stream, payload, (int)size);
        }
        catch { return false; }
    }

    static bool ReadExact(NetworkStream s, byte[] buf, int count)
    {
        int read = 0;
        while (read < count)
        {
            int r = s.Read(buf, read, count - read);
            if (r <= 0) return false;
            read += r;
        }
        return true;
    }

    static OpenRgbKeyboardDevice? ParseControllerData(int idx, byte[] data, uint protoVer)
    {
        try
        {
            int pos = 0;
            uint ReadU32() { uint v = BitConverter.ToUInt32(data, pos); pos += 4; return v; }
            int ReadI32() { int v = BitConverter.ToInt32(data, pos); pos += 4; return v; }
            ushort ReadU16() { ushort v = BitConverter.ToUInt16(data, pos); pos += 2; return v; }
            string ReadStr()
            {
                ushort len = ReadU16();
                if (len == 0 || pos + len > data.Length) return "";
                string s = Encoding.UTF8.GetString(data, pos, len).TrimEnd('\0');
                pos += len;
                return s;
            }

            if (data.Length < 12) return null;
            _ = ReadU32(); // data_size
            int devType = ReadI32();
            if (devType != DeviceTypeKeyboard && devType != DeviceTypeKeypad) return null;

            string name = ReadStr();
            string vendor = protoVer >= 1 ? ReadStr() : "";
            _ = ReadStr(); // description
            _ = ReadStr(); // version
            _ = ReadStr(); // serial
            _ = ReadStr(); // location

            ushort numModes = ReadU16();
            _ = ReadI32(); // active_mode
            int directModeIdx = -1;
            for (int m = 0; m < numModes; m++)
            {
                string mName = ReadStr();
                _ = ReadI32(); // value
                uint flags = ReadU32();
                _ = ReadU32(); // speed_min
                _ = ReadU32(); // speed_max
                if (protoVer >= 3) { _ = ReadU32(); _ = ReadU32(); } // brightness_min/max
                _ = ReadU32(); // colors_min
                _ = ReadU32(); // colors_max
                _ = ReadU32(); // speed
                if (protoVer >= 3) { _ = ReadU32(); } // brightness
                _ = ReadU32(); // direction
                _ = ReadU32(); // color_mode
                ushort numColors = ReadU16();
                pos += numColors * 4;
                if (directModeIdx < 0 && (mName.Equals("Direct", StringComparison.OrdinalIgnoreCase) || (flags & ModeFlagHasPerLedColor) != 0))
                    directModeIdx = m;
            }

            ushort numZones = ReadU16();
            int matW = 0, matH = 0;
            uint[]? matMap = null;
            for (int z = 0; z < numZones; z++)
            {
                _ = ReadStr(); // zone name
                _ = ReadI32(); // zone type
                _ = ReadU32(); // leds_min
                _ = ReadU32(); // leds_max
                _ = ReadU32(); // leds_count
                ushort matLen = ReadU16();
                if (matLen >= 8 && pos + matLen <= data.Length)
                {
                    int h = (int)BitConverter.ToUInt32(data, pos);
                    int w = (int)BitConverter.ToUInt32(data, pos + 4);
                    if (w > 0 && h > 0 && w * h <= 512 && 8 + w * h * 4 <= matLen && matMap == null)
                    {
                        matH = h; matW = w;
                        matMap = new uint[w * h];
                        for (int k = 0; k < matMap.Length; k++)
                            matMap[k] = BitConverter.ToUInt32(data, pos + 8 + k * 4);
                    }
                }
                pos += matLen;
            }

            ushort numLeds = ReadU16();
            var ledNames = new string[numLeds];
            for (int l = 0; l < numLeds; l++)
            {
                ledNames[l] = ReadStr();
                _ = ReadU32(); // value
            }

            return new OpenRgbKeyboardDevice
            {
                ControllerIndex = idx,
                Name = string.IsNullOrWhiteSpace(name) ? $"OpenRGB Tastatur #{idx + 1}" : name,
                Vendor = vendor,
                LedCount = numLeds,
                MatrixWidth = matW,
                MatrixHeight = matH,
                MatrixMap = matMap,
                LedNames = ledNames,
                DirectModeIndex = directModeIdx,
            };
        }
        catch { return null; }
    }

    public void Dispose()
    {
        try { _stream?.Dispose(); } catch { }
        try { _tcp?.Dispose(); } catch { }
        _stream = null;
        _tcp = null;
    }
}

// =========================================================================
//  3. Extra-Ressourcen Manager (Download-Button für OpenRGB + Geräte-DB)
// =========================================================================
public static class KeyboardResourceManager
{
    public static string ResourceRoot => Path.Combine(Config.Dir, "KeyboardResources");
    public static string OpenRgbDir => Path.Combine(ResourceRoot, "OpenRGB");
    public static string DbDir => Path.Combine(ResourceRoot, "db");
    public static string DevicesDbPath => Path.Combine(DbDir, "devices.json");

    static readonly string[] FallbackOpenRgbUrls =
    [
        "https://codeberg.org/OpenRGB/OpenRGB/releases/download/release_1.1/OpenRGB_1.1_Windows_64_8e16de2.zip",
        "https://codeberg.org/OpenRGB/OpenRGB/releases/download/release_1.0/OpenRGB_1.0_Windows_64_81bbe18.zip",
    ];
    const string CodebergApiUrl = "https://codeberg.org/api/v1/repos/OpenRGB/OpenRGB/releases?limit=5";
    const string MonsGeekDevicesDbUrl = "https://raw.githubusercontent.com/echtzeit-solutions/monsgeek-akko-linux/master/data/devices.json";

    static readonly object DbLock = new();
    static readonly object OpenRgbStartLock = new();
    static Dictionary<uint, (string Name, int KeyCount)>? _extendedDb;
    static Process? _spawnedOpenRgb;
    static int _downloadingFlag;

    public static bool IsDownloading => Volatile.Read(ref _downloadingFlag) != 0;
    public static double DownloadProgress { get; private set; }
    public static string DownloadStatus { get; private set; } = "";

    public static string? FindOpenRgbExe()
    {
        if (!Directory.Exists(OpenRgbDir)) return null;
        try
        {
            return Directory.EnumerateFiles(OpenRgbDir, "OpenRGB.exe", SearchOption.AllDirectories).FirstOrDefault();
        }
        catch { return null; }
    }

    public static bool IsOpenRgbInstalled => FindOpenRgbExe() != null;
    public static bool IsExtendedDbInstalled => File.Exists(DevicesDbPath);
    public static bool AllResourcesInstalled => IsOpenRgbInstalled && IsExtendedDbInstalled;

    public static void LoadExtendedDatabaseIfPresent()
    {
        if (!File.Exists(DevicesDbPath)) return;
        lock (DbLock)
        {
            if (_extendedDb != null) return;
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(DevicesDbPath));
                var map = new Dictionary<uint, (string, int)>();
                JsonElement arr = doc.RootElement.ValueKind == JsonValueKind.Array
                    ? doc.RootElement
                    : (doc.RootElement.TryGetProperty("devices", out var d) ? d : default);
                if (arr.ValueKind == JsonValueKind.Array)
                {
                    foreach (var el in arr.EnumerateArray())
                    {
                        if (!el.TryGetProperty("id", out var idEl) || !idEl.TryGetUInt32(out uint id)) continue;
                        string disp = el.TryGetProperty("displayName", out var dn) ? (dn.GetString() ?? "") : "";
                        string comp = el.TryGetProperty("company", out var cp) ? (cp.GetString() ?? "") : "";
                        int kc = el.TryGetProperty("keyCount", out var kEl) && kEl.TryGetInt32(out int k) ? k : 68;
                        string full = string.IsNullOrWhiteSpace(comp) || disp.Contains(comp, StringComparison.OrdinalIgnoreCase)
                            ? disp : $"{comp} {disp}";
                        if (!string.IsNullOrWhiteSpace(full)) map[id] = (full.Trim(), kc);
                    }
                }
                _extendedDb = map;
            }
            catch (Exception ex) { Config.Log(ex); }
        }
    }

    public static bool TryLookupExtendedDevice(uint devId, out string name, out int keyCount)
    {
        lock (DbLock)
        {
            if (_extendedDb != null && _extendedDb.TryGetValue(devId, out var found))
            {
                name = found.Name;
                keyCount = found.KeyCount;
                return true;
            }
        }
        name = ""; keyCount = 0;
        return false;
    }

    /// <summary>Lädt OpenRGB Windows Portable + Erweiterte MonsGeek/Akko-Datenbank herunter und entpackt sie sauber.</summary>
    public static async Task<(bool Ok, string Message)> DownloadAllResourcesAsync(Action<double, string> onProgress, CancellationToken ct)
    {
        if (Interlocked.CompareExchange(ref _downloadingFlag, 1, 0) != 0)
            return (false, "Download läuft bereits …");
        DownloadProgress = 0;
        DownloadStatus = "Verbinde mit Download-Server …";
        onProgress(0.02, DownloadStatus);

        string staging = OpenRgbDir + "_staging";
        try
        {
            Directory.CreateDirectory(ResourceRoot);
            Directory.CreateDirectory(DbDir);

            using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(4) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("FancyEngine-KeyboardRGB/1.0");

            // Schritt 1: Erweiterte MonsGeek/Akko-Gerätedatenbank (ca. 0.5 MB)
            if (!IsExtendedDbInstalled)
            {
                Report(0.05, "Lade erweiterte Tastatur-Datenbank (1.100+ Modelle) …");
                try
                {
                    var dbBytes = await http.GetByteArrayAsync(MonsGeekDevicesDbUrl, ct);
                    if (dbBytes.Length > 1000)
                    {
                        var tmpDb = DevicesDbPath + ".tmp";
                        await File.WriteAllBytesAsync(tmpDb, dbBytes, ct);
                        File.Move(tmpDb, DevicesDbPath, overwrite: true);
                        lock (DbLock) { _extendedDb = null; }
                        LoadExtendedDatabaseIfPresent();
                    }
                }
                catch (Exception ex) { Config.Log(ex); }
            }

            // Schritt 2: OpenRGB Windows 64-bit Portable Engine (~15–25 MB)
            if (!IsOpenRgbInstalled)
            {
                Report(0.12, "Suche aktuelles OpenRGB Windows-Paket …");
                string? zipUrl = await ResolveLatestOpenRgbUrlAsync(http, ct);
                var urlsToTry = new List<string>();
                if (!string.IsNullOrWhiteSpace(zipUrl)) urlsToTry.Add(zipUrl);
                foreach (var fb in FallbackOpenRgbUrls)
                    if (!urlsToTry.Contains(fb, StringComparer.OrdinalIgnoreCase)) urlsToTry.Add(fb);

                string tmpZip = Path.Combine(ResourceRoot, "openrgb_download.zip.tmp");
                bool downloaded = false;
                Exception? lastErr = null;

                foreach (var url in urlsToTry)
                {
                    ct.ThrowIfCancellationRequested();
                    try
                    {
                        using var resp = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
                        if (!resp.IsSuccessStatusCode) continue;

                        long total = resp.Content.Headers.ContentLength ?? -1;
                        await using var netStream = await resp.Content.ReadAsStreamAsync(ct);
                        await using (var fs = File.Create(tmpZip))
                        {
                            var buffer = new byte[65536];
                            long done = 0;
                            int read;
                            while ((read = await netStream.ReadAsync(buffer, ct)) > 0)
                            {
                                await fs.WriteAsync(buffer.AsMemory(0, read), ct);
                                done += read;
                                double frac = total > 0 ? 0.15 + 0.70 * Math.Clamp((double)done / total, 0, 1) : 0.45;
                                string mb = total > 0
                                    ? $"{done / 1048576.0:0.0} / {total / 1048576.0:0.0} MB"
                                    : $"{done / 1048576.0:0.0} MB";
                                Report(frac, $"Lade OpenRGB Tastatur-Engine herunter ({mb}) …");
                            }
                        }
                        downloaded = true;
                        break;
                    }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception ex) { lastErr = ex; }
                }

                if (!downloaded)
                {
                    try { if (File.Exists(tmpZip)) File.Delete(tmpZip); } catch { }
                    return (false, $"Download fehlgeschlagen: {lastErr?.Message ?? "Server nicht erreichbar"}");
                }

                Report(0.88, "Entpacke Tastatur-Ressourcen …");
                if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true);
                ZipFile.ExtractToDirectory(tmpZip, staging, overwriteFiles: true);
                try { File.Delete(tmpZip); } catch { }

                StopSpawnedOpenRgb();
                if (Directory.Exists(OpenRgbDir)) Directory.Delete(OpenRgbDir, recursive: true);
                Directory.Move(staging, OpenRgbDir);
            }

            Report(0.95, "Starte Tastatur-Engine & suche angeschlossene Tastaturen …");
            EnsureOpenRgbServerRunning();
            KeyboardRgbEngine.Reprobe(tryStartOpenRgb: true);

            Report(1.0, "✓ Alle Tastatur-Ressourcen installiert & bereit!");
            return (true, "Alle Tastatur-Ressourcen wurden erfolgreich heruntergeladen.");
        }
        catch (OperationCanceledException)
        {
            return (false, "Download abgebrochen.");
        }
        catch (Exception ex)
        {
            Config.Log(ex);
            return (false, $"Fehler beim Laden: {ex.Message}");
        }
        finally
        {
            try { if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true); } catch { }
            Volatile.Write(ref _downloadingFlag, 0);
        }

        void Report(double frac, string text)
        {
            DownloadProgress = frac;
            DownloadStatus = text;
            onProgress(frac, text);
        }
    }

    static async Task<string?> ResolveLatestOpenRgbUrlAsync(HttpClient http, CancellationToken ct)
    {
        try
        {
            string json = await http.GetStringAsync(CodebergApiUrl, ct);
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Array) return null;
            foreach (var rel in doc.RootElement.EnumerateArray())
            {
                if (!rel.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array) continue;
                foreach (var a in assets.EnumerateArray())
                {
                    string name = a.TryGetProperty("name", out var n) ? (n.GetString() ?? "") : "";
                    string url = a.TryGetProperty("browser_download_url", out var u) ? (u.GetString() ?? "") : "";
                    if (name.Contains("Windows_64", StringComparison.OrdinalIgnoreCase) &&
                        name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) &&
                        url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                        return url;
                }
            }
        }
        catch { }
        return null;
    }

    public static bool EnsureOpenRgbServerRunning()
    {
        lock (OpenRgbStartLock)
        {
            // Läuft bereits ein OpenRGB-Server auf Port 6742?
            if (IsPortOpen(6742)) return true;

            string? exe = FindOpenRgbExe();
            if (exe == null) return false;

            try
            {
                var psi = new ProcessStartInfo(exe, "--server --startminimized --server-port 6742")
                {
                    WorkingDirectory = Path.GetDirectoryName(exe)!,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    WindowStyle = ProcessWindowStyle.Hidden,
                };
                _spawnedOpenRgb = Process.Start(psi);
                for (int i = 0; i < 24; i++) // max. ~6 Sekunden warten
                {
                    Thread.Sleep(250);
                    if (IsPortOpen(6742)) return true;
                    if (_spawnedOpenRgb is { HasExited: true }) break;
                }
            }
            catch (Exception ex) { Config.Log(ex); }
            return IsPortOpen(6742);
        }
    }

    public static void StopSpawnedOpenRgb()
    {
        lock (OpenRgbStartLock)
        {
            try
            {
                if (_spawnedOpenRgb is { HasExited: false })
                {
                    _spawnedOpenRgb.Kill(entireProcessTree: true);
                    _spawnedOpenRgb.WaitForExit(1500);
                }
            }
            catch { }
            finally
            {
                try { _spawnedOpenRgb?.Dispose(); } catch { }
                _spawnedOpenRgb = null;
            }
        }
    }

    static bool IsPortOpen(int port)
    {
        try
        {
            using var tcp = new TcpClient();
            var ar = tcp.BeginConnect("127.0.0.1", port, null, null);
            using (ar.AsyncWaitHandle)
            {
                bool ok = ar.AsyncWaitHandle.WaitOne(180);
                if (ok) tcp.EndConnect(ar);
                return ok && tcp.Connected;
            }
        }
        catch { return false; }
    }
}

// =========================================================================
//  4. HID-Tastatur-Scanner & Hersteller-Erkennung (Kompatibilitäts-Anzeige)
// =========================================================================
internal static class HidKeyboardScanner
{
    public sealed record RawHidKeyboard(ushort VendorId, ushort ProductId, string ProductName, string Manufacturer, string BrandHint, string ConnectionHint);

    // MonsGeek / Akko / RongYuan VIDs (direkt nativ unterstützt!)
    static readonly HashSet<ushort> MonsGeekVids = [0x3151, 0x38EE, 0x379A, 0x374A, 0x38A9, 0x391D];

    // Große RGB-Tastatur-Hersteller, die über das OpenRGB-Ressourcenpaket unterstützt werden
    static readonly Dictionary<ushort, string> OpenRgbBrandVids = new()
    {
        [0x1532] = "Razer",
        [0x046D] = "Logitech G",
        [0x1B1C] = "Corsair",
        [0x1038] = "SteelSeries",
        [0x0B05] = "ASUS ROG",
        [0x0951] = "HyperX",
        [0x03F0] = "HyperX / HP",
        [0x31E3] = "Wooting",
        [0x03EB] = "Wooting / QMK",
        [0x3434] = "Keychron",
        [0x1E7D] = "Roccat / Turtle Beach",
        [0x2516] = "Cooler Master",
        [0x258A] = "Glorious / SinoWealth",
        [0x320F] = "Glorious / Sonix",
        [0x04D9] = "Ducky / Holtek",
        [0x3233] = "Ducky",
        [0x0DB0] = "MSI",
        [0x0C45] = "Redragon / Sonix",
        [0x0414] = "Gigabyte / AORUS",
        [0x1044] = "Gigabyte",
        [0x3842] = "EVGA",
        [0x3282] = "Mountain",
        [0x24F0] = "Das Keyboard",
        [0x187C] = "Alienware",
        [0x264A] = "Thermaltake",
        [0x1050] = "Yubico",
        [0x2EA8] = "NuPhy / Epomaker",
        [0x373B] = "Madlions / HE",
    };

    public static bool IsMonsGeekOrRoyuanVid(ushort vid) => MonsGeekVids.Contains(vid);

    public static bool IsKnownOpenRgbBrand(ushort vid, out string brand)
    {
        if (OpenRgbBrandVids.TryGetValue(vid, out var b)) { brand = b; return true; }
        brand = "";
        return false;
    }

    public static List<RawHidKeyboard> ScanConnectedKeyboards()
    {
        var seen = new Dictionary<(ushort Vid, ushort Pid), RawHidKeyboard>();
        HidNative.HidD_GetHidGuid(out var guid);
        IntPtr info = HidNative.SetupDiGetClassDevs(ref guid, IntPtr.Zero, IntPtr.Zero, 0x12);
        if (info == IntPtr.Zero || info == new IntPtr(-1)) return new();

        try
        {
            var ifData = new HidNative.SP_DEVICE_INTERFACE_DATA { cbSize = (uint)Marshal.SizeOf<HidNative.SP_DEVICE_INTERFACE_DATA>() };
            uint minReq = (uint)(IntPtr.Size == 8 ? 8 : 6);
            for (uint i = 0; HidNative.SetupDiEnumDeviceInterfaces(info, IntPtr.Zero, ref guid, i, ref ifData); i++)
            {
                HidNative.SetupDiGetDeviceInterfaceDetail(info, ref ifData, IntPtr.Zero, 0, out uint req, IntPtr.Zero);
                if (req < minReq || req > 65536) continue;
                IntPtr mem = Marshal.AllocHGlobal((int)req);
                try
                {
                    Marshal.WriteInt32(mem, (int)minReq);
                    if (!HidNative.SetupDiGetDeviceInterfaceDetail(info, ref ifData, mem, req, out _, IntPtr.Zero)) continue;
                    string? path = Marshal.PtrToStringAuto(IntPtr.Add(mem, 4));
                    if (string.IsNullOrEmpty(path)) continue;

                    // Erst mit 0-Access öffnen (klappt für alle System-Tastaturen, selbst wenn Windows exklusiv liest!)
                    IntPtr h = HidNative.CreateFile(path, 0u, 3u, IntPtr.Zero, 3u, 0u, IntPtr.Zero);
                    if (h == IntPtr.Zero || h == new IntPtr(-1)) continue;

                    try
                    {
                        var attr = new HidNative.HIDD_ATTRIBUTES { Size = (uint)Marshal.SizeOf<HidNative.HIDD_ATTRIBUTES>() };
                        if (!HidNative.HidD_GetAttributes(h, ref attr) || attr.VendorID == 0) continue;

                        if (!HidNative.HidD_GetPreparsedData(h, out var ppd)) continue;
                        int capStatus = HidNative.HidP_GetCaps(ppd, out var caps);
                        HidNative.HidD_FreePreparsedData(ppd);
                        if (capStatus != 0x00110000 /* HIDP_STATUS_SUCCESS */) continue;

                        // Standard-HID-Tastatur: Generic Desktop (0x01), Usage Keyboard (0x06)
                        if (caps.UsagePage != 0x01 || caps.Usage != 0x06) continue;

                        // Virtuelle/Interne Microsoft-Filter oder Mäuse mit Keyboard-Makros ignorieren, sofern offensichtlich keine Tastatur
                        string prod = HidNative.GetProductString(h);
                        string mfg = HidNative.GetManufacturerString(h);
                        if (prod.Contains("Mouse", StringComparison.OrdinalIgnoreCase) && !prod.Contains("Keyboard", StringComparison.OrdinalIgnoreCase))
                            continue;

                        string display = !string.IsNullOrWhiteSpace(prod)
                            ? prod
                            : (!string.IsNullOrWhiteSpace(mfg) ? $"{mfg} Keyboard" : $"USB-Tastatur (0x{attr.VendorID:X4}:0x{attr.ProductID:X4})");
                        string conn = path.Contains("bthenum", StringComparison.OrdinalIgnoreCase) || path.Contains("bthle", StringComparison.OrdinalIgnoreCase)
                            ? "Bluetooth"
                            : (prod.Contains("2.4", StringComparison.OrdinalIgnoreCase) || prod.Contains("Wireless", StringComparison.OrdinalIgnoreCase) ? "Wireless" : "USB");
                        string brandHint = OpenRgbBrandVids.TryGetValue(attr.VendorID, out var bh) ? bh : mfg;

                        var key = (attr.VendorID, attr.ProductID);
                        if (!seen.ContainsKey(key))
                            seen[key] = new RawHidKeyboard(attr.VendorID, attr.ProductID, display, mfg, brandHint, conn);
                    }
                    finally { HidNative.CloseHandle(h); }
                }
                finally { Marshal.FreeHGlobal(mem); }
            }
        }
        catch (Exception ex) { Config.Log(ex); }
        finally { HidNative.SetupDiDestroyDeviceInfoList(info); }

        return seen.Values.ToList();
    }
}

// =========================================================================
//  5. Gemeinsame Win32 HID / SetupAPI P/Invoke-Deklarationen
// =========================================================================
internal static class HidNative
{
    public static string GetProductString(IntPtr h)
    {
        var sb = new StringBuilder(128);
        return HidD_GetProductString(h, sb, 256) && sb.Length > 0 ? sb.ToString().Trim() : "";
    }

    public static string GetManufacturerString(IntPtr h)
    {
        var sb = new StringBuilder(128);
        return HidD_GetManufacturerString(h, sb, 256) && sb.Length > 0 ? sb.ToString().Trim() : "";
    }

    [StructLayout(LayoutKind.Sequential)] public struct SP_DEVICE_INTERFACE_DATA { public uint cbSize; public Guid InterfaceClassGuid; public uint Flags; public IntPtr Reserved; }
    [StructLayout(LayoutKind.Sequential)] public struct HIDD_ATTRIBUTES { public uint Size; public ushort VendorID, ProductID, VersionNumber; }
    [StructLayout(LayoutKind.Sequential)] public struct HIDP_CAPS
    {
        public ushort Usage, UsagePage, InputReportByteLength, OutputReportByteLength, FeatureReportByteLength;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 17)] public ushort[] Reserved;
        public ushort NumberLinkCollectionNodes, NumberInputButtonCaps, NumberInputValueCaps, NumberInputDataIndices;
        public ushort NumberOutputButtonCaps, NumberOutputValueCaps, NumberOutputDataIndices;
        public ushort NumberFeatureButtonCaps, NumberFeatureValueCaps, NumberFeatureDataIndices;
    }

    [DllImport("hid.dll")] public static extern void HidD_GetHidGuid(out Guid g);
    [DllImport("hid.dll")] public static extern bool HidD_GetAttributes(IntPtr h, ref HIDD_ATTRIBUTES a);
    [DllImport("hid.dll")] public static extern bool HidD_GetPreparsedData(IntPtr h, out IntPtr ppd);
    [DllImport("hid.dll")] public static extern bool HidD_FreePreparsedData(IntPtr ppd);
    [DllImport("hid.dll")] public static extern int HidP_GetCaps(IntPtr ppd, out HIDP_CAPS caps);
    [DllImport("hid.dll", CharSet = CharSet.Unicode)] public static extern bool HidD_GetProductString(IntPtr h, StringBuilder buf, int len);
    [DllImport("hid.dll", CharSet = CharSet.Unicode)] public static extern bool HidD_GetManufacturerString(IntPtr h, StringBuilder buf, int len);
    [DllImport("hid.dll")] public static extern bool HidD_GetFeature(IntPtr h, byte[] buf, int len);
    [DllImport("hid.dll")] public static extern bool HidD_SetFeature(IntPtr h, byte[] buf, int len);
    [DllImport("setupapi.dll", CharSet = CharSet.Auto)] public static extern IntPtr SetupDiGetClassDevs(ref Guid g, IntPtr e, IntPtr hw, uint flags);
    [DllImport("setupapi.dll", CharSet = CharSet.Auto)] public static extern bool SetupDiEnumDeviceInterfaces(IntPtr info, IntPtr data, ref Guid g, uint idx, ref SP_DEVICE_INTERFACE_DATA ifData);
    [DllImport("setupapi.dll", CharSet = CharSet.Auto)] public static extern bool SetupDiGetDeviceInterfaceDetail(IntPtr info, ref SP_DEVICE_INTERFACE_DATA ifData, IntPtr detail, uint size, out uint req, IntPtr devInfo);
    [DllImport("setupapi.dll", CharSet = CharSet.Auto)] public static extern bool SetupDiDestroyDeviceInfoList(IntPtr info);
    [DllImport("kernel32.dll", CharSet = CharSet.Auto)] public static extern IntPtr CreateFile(string name, uint access, uint share, IntPtr sec, uint disp, uint flags, IntPtr tmpl);
    [DllImport("kernel32.dll", SetLastError = true)] public static extern bool WriteFile(IntPtr h, byte[] buf, uint len, out uint written, IntPtr overlapped);
    [DllImport("kernel32.dll")] public static extern bool CloseHandle(IntPtr h);
}
