using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Win32;

namespace FancyEngine;

public sealed class DockItem
{
    public string Name { get; set; } = "";
    /// <summary>Dateipfad (Umgebungsvariablen erlaubt) oder "shell:AppsFolder\..."</summary>
    public string Path { get; set; } = "";
    public string? Args { get; set; }
}

/// <summary>Eine App, die als eigenes Symbol-Widget auf dem Desktop liegt.</summary>
public sealed class DesktopApp
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..10];
    public string Name { get; set; } = "";
    public string Path { get; set; } = "";
    /// <summary>Ziel-Monitor (DeviceName wie "\\.\DISPLAY1"; null/leer = Hauptmonitor).</summary>
    public string? MonitorId { get; set; }
}

/// <summary>Individuelle Konfiguration für einen einzelnen Monitor.</summary>
public sealed class MonitorProfile
{
    /// <summary>Windows DeviceName, z. B. "\\.\DISPLAY1".</summary>
    public string DeviceName { get; set; } = "";
    /// <summary>
    /// full = Vollständig (Hintergrund + Widgets/Apps je nach Schaltern)
    /// wallpaper = Nur animierter Hintergrund (keine Widgets/Apps)
    /// off = Aus (Windows-Standard, FancyEngine komplett deaktiviert auf diesem Monitor)
    /// </summary>
    public string Mode { get; set; } = "full";
    public bool ShowWidgets { get; set; } = true;
    public bool ShowDesktopApps { get; set; } = true;
    /// <summary>
    /// Quelle für den Hintergrund auf diesem Monitor:
    /// "custom" = eigener Hintergrund (Datei / Zufall / Zeitplan)
    /// "clone" = klont den Hintergrund des Hauptmonitors
    /// "none" = kein Custom-Hintergrund (Windows-Standard)
    /// </summary>
    public string WallpaperSource { get; set; } = "custom";
    public string? WallpaperFile { get; set; }
    public bool? WallpaperMuted { get; set; }
    public double? WallpaperVolume { get; set; }
    public bool WallpaperRandomEnabled { get; set; }
    public string? WallpaperRandomFolder { get; set; }
    public int WallpaperRandomIntervalMinutes { get; set; }

    public bool IsOff => string.Equals(Mode, "off", StringComparison.OrdinalIgnoreCase);
    public bool IsFull => string.Equals(Mode, "full", StringComparison.OrdinalIgnoreCase);
    public bool AllowsWidgets => IsFull && ShowWidgets;
    public bool AllowsDesktopApps => IsFull && ShowDesktopApps;
}

/// <summary>Aussehen der Taskleiste in einem Zustand (Desktop, Fenster maximiert, Start offen …).</summary>
public sealed class TaskbarAppearance
{
    public bool Enabled { get; set; } = true;
    /// <summary>normal, opaque, clear, blur, acrylic</summary>
    public string Accent { get; set; } = "clear";
    /// <summary>#AARRGGBB</summary>
    public string Color { get; set; } = "#00000000";

    public static readonly (string Key, string Name, string Desc)[] States =
    [
        ("desktop", "Desktop", "Standard, wenn kein Fenster offen ist"),
        ("visible", "Fenster sichtbar", "Mindestens ein Fenster ist offen"),
        ("maximized", "Fenster maximiert", "Ein Fenster füllt den Bildschirm"),
        ("start", "Startmenü offen", ""),
        ("search", "Suche offen", ""),
        ("taskview", "Aufgabenansicht offen", "Win+Tab"),
        ("battery", "Energiesparmodus", "Wenn der Energiesparmodus aktiv ist"),
    ];

    /// <summary>Entspricht deiner bisherigen TranslucentTB-Einstellung.</summary>
    public static Dictionary<string, TaskbarAppearance> Defaults() => new()
    {
        ["desktop"] = new() { Enabled = true, Accent = "clear" },
        ["visible"] = new() { Enabled = false, Accent = "clear" },
        ["maximized"] = new() { Enabled = false, Accent = "acrylic" },
        ["start"] = new() { Enabled = false, Accent = "normal" },
        ["search"] = new() { Enabled = false, Accent = "normal" },
        ["taskview"] = new() { Enabled = true, Accent = "normal" },
        ["battery"] = new() { Enabled = false, Accent = "opaque" },
    };
}

/// <summary>Zeitplan-Eintrag für ein Hintergrundbild/Video in einem Datumszeitraum.</summary>
public sealed class WallpaperScheduleEntry
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..10];
    public string Name { get; set; } = "";
    public DateTime StartDate { get; set; } = DateTime.Today;
    public DateTime EndDate { get; set; } = DateTime.Today;
    /// <summary>Jedes Jahr am gleichen Datum wiederholen (z. B. 1.–3. Dezember).</summary>
    public bool RepeatYearly { get; set; } = true;
    public string File { get; set; } = "";
    public bool Enabled { get; set; } = true;

    public bool Matches(DateTime date)
    {
        if (!Enabled || string.IsNullOrWhiteSpace(File)) return false;
        var d = date.Date;
        if (!RepeatYearly)
        {
            var s = StartDate.Date;
            var e = EndDate.Date;
            if (e < s) (s, e) = (e, s);
            return d >= s && d <= e;
        }

        int cur = d.Month * 100 + d.Day;
        int start = StartDate.Month * 100 + StartDate.Day;
        int end = EndDate.Month * 100 + EndDate.Day;
        return start <= end ? (cur >= start && cur <= end) : (cur >= start || cur <= end);
    }

    public string DateRangeLabel()
    {
        var ci = System.Globalization.CultureInfo.GetCultureInfo("de-DE");
        if (RepeatYearly)
            return $"{StartDate.ToString("dd.MM.", ci)} – {EndDate.ToString("dd.MM.", ci)} (jährlich)";
        return $"{StartDate.ToString("dd.MM.yyyy", ci)} – {EndDate.ToString("dd.MM.yyyy", ci)}";
    }
}

/// <summary>Ein angehefteter Schnell-Call oder Kanal im Discord-Desktop-Widget.</summary>
public sealed class DiscordQuickLink
{
    public string Name { get; set; } = "";
    public string Url { get; set; } = "";
    public bool IsVoice { get; set; }
}

/// <summary>100 % konfigurierbares Custom-Startmenü (Windows-Taste &amp; Extra-Menü-Taste).</summary>
public sealed class LauncherSettings
{
    /// <summary>off, both, left, right</summary>
    public string WinKeyMode { get; set; } = "off";
    /// <summary>Öffnet beim Klick auf das Windows-Start-Symbol in der Taskleiste das Custom-Startmenü.</summary>
    public bool InterceptStartButton { get; set; } = true;

    // Extra Menü-Taste (z. B. Windows-Kontextmenü-Taste VK_APPS 0x5D oder eigene Taste/Kombi)
    public bool ExtraMenuKeyEnabled { get; set; }
    public uint ExtraMenuKeyVk { get; set; } = 0x5D; // VK_APPS (Menü-Taste)
    public bool ExtraMenuKeyCtrl { get; set; }
    public bool ExtraMenuKeyAlt { get; set; }
    public bool ExtraMenuKeyShift { get; set; }
    public string ExtraMenuKeyLabel { get; set; } = "Menü-Taste (Apps)";

    // Layout & Form
    /// <summary>fullscreen, windows, center, left, sidebar, spotlight</summary>
    public string LayoutMode { get; set; } = "fullscreen";
    public double Width { get; set; } = 860;
    public double Height { get; set; } = 660;
    public double CornerRadius { get; set; } = 22;
    public bool AllowDragMove { get; set; } = true;
    public double? CustomOffsetX { get; set; }
    public double? CustomOffsetY { get; set; }

    // Optik & Animation
    /// <summary>acrylic, glass, image, solid</summary>
    public string BackdropMode { get; set; } = "acrylic";
    public string BackgroundColor { get; set; } = "#140E1E";
    public double BackgroundOpacity { get; set; } = 0.80;
    /// <summary>Pfad zu einem eigenen Hintergrundbild ODER Hintergrundvideo (.mp4, .webm, .mov, .wmv, .png, .jpg …).</summary>
    public string? BackgroundImage { get; set; }
    public double BackgroundImageOpacity { get; set; } = 0.65;
    public double BackgroundScrimOpacity { get; set; } = 0.38;
    public double BackgroundMediaScale { get; set; } = 1.0;
    public double BackgroundMediaOffsetX { get; set; }
    public double BackgroundMediaOffsetY { get; set; }
    public bool BackgroundVideoMuted { get; set; } = true;
    public double CardOpacity { get; set; } = 0.09;
    public double CardBorderOpacity { get; set; } = 0.12;
    public double SearchOpacity { get; set; } = 0.14;
    public bool OuterBorderVisible { get; set; } = true;
    public bool TextShadowEnabled { get; set; }
    public bool ShowAccentGlow { get; set; } = true;
    public bool AccentBorder { get; set; }
    /// <summary>zoom, slide-up, slide-left, fade, none</summary>
    public string AnimationStyle { get; set; } = "zoom";
    /// <summary>small, medium, large</summary>
    public string TileSize { get; set; } = "medium";
    /// <summary>tiles, list</summary>
    public string AppsViewMode { get; set; } = "tiles";

    // Module & Inhalte (jedes einzeln ein-/ausschaltbar)
    public bool ShowHeader { get; set; } = true;
    public string GreetingFormat { get; set; } = "{greeting}, {user}";
    public bool ShowClock { get; set; } = true;
    public bool ShowSearch { get; set; } = true;
    public bool EnableWebSearch { get; set; } = true;
    public bool EnableCalculator { get; set; } = true;
    public bool ShowPinned { get; set; } = true;
    public bool ShowAllApps { get; set; } = true;
    public bool ShowQuickPlaces { get; set; } = true;
    public bool ShowRightPanel { get; set; } = true;
    public bool ShowQuickActions { get; set; } = true;
    public bool ShowSystemStats { get; set; } = true;
    public bool ShowNotifications { get; set; } = true;
    public bool ShowFooter { get; set; } = true;
    public bool ShowUserProfile { get; set; } = true;
    public bool ShowPowerLock { get; set; } = true;
    public bool ShowPowerSignOut { get; set; } = true;
    public bool ShowPowerSleep { get; set; } = true;
    public bool ShowPowerRestart { get; set; } = true;
    public bool ShowPowerShutdown { get; set; } = true;
    public bool ConfirmPowerActions { get; set; } = true;
    public bool CloseOnOutsideClick { get; set; } = true;
    /// <summary>Vertauscht linke (Apps) und rechte Spalte (Widgets) im Startmenü.</summary>
    public bool SwapColumns { get; set; }
    /// <summary>Reihenfolge der rechten Startmenü-Widgets (z. B. ["quick","stats","notes"]).</summary>
    public List<string>? RightPanelOrder { get; set; }

    public List<DockItem>? PinnedApps { get; set; }
    public List<DockItem>? QuickPlaces { get; set; }

    public static List<DockItem> DefaultQuickPlaces()
    {
        var list = new List<DockItem>();
        void AddDir(string name, string? path)
        {
            if (!string.IsNullOrWhiteSpace(path) && Directory.Exists(path))
                list.Add(new DockItem { Name = name, Path = path });
        }
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        AddDir("Desktop", Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory));
        AddDir("Downloads", Path.Combine(profile, "Downloads"));
        AddDir("Dokumente", Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments));
        AddDir("Bilder", Environment.GetFolderPath(Environment.SpecialFolder.MyPictures));
        AddDir("Musik", Environment.GetFolderPath(Environment.SpecialFolder.MyMusic));
        list.Add(new DockItem { Name = "Einstellungen", Path = "ms-settings:" });
        list.Add(new DockItem { Name = "Task-Manager", Path = "taskmgr.exe" });
        return list;
    }
}

/// <summary>Ein Eintrag in den „Aktuellen Suchen“ der Custom Windows-Suche.</summary>
public sealed class SearchRecentItem
{
    public string Title { get; set; } = "";
    public string Subtitle { get; set; } = "App";
    public string Target { get; set; } = "";
    /// <summary>app, web, setting, folder</summary>
    public string Kind { get; set; } = "app";
    public DateTime LastUsedUtc { get; set; } = DateTime.UtcNow;
    public bool Pinned { get; set; }
}

/// <summary>Anpassbare Windows-Suche (1:1 Windows-11-Such-Overlay mit eigenem Hintergrundbild, Größe &amp; Optik).</summary>
public sealed class SearchSettings
{
    public bool Enabled { get; set; } = true;
    /// <summary>Öffnet die Custom Windows-Suche auch über Win+S.</summary>
    public bool InterceptWinS { get; set; } = true;

    // Größe & Position
    public double Width { get; set; } = 780;
    public double Height { get; set; } = 680;
    public double CornerRadius { get; set; } = 12;
    /// <summary>auto (über dem Suchfeld), center (mittig über Taskleiste), left (unten links)</summary>
    public string AlignMode { get; set; } = "auto";
    public bool AllowDragMove { get; set; } = true;
    public double? CustomOffsetX { get; set; }
    public double? CustomOffsetY { get; set; }

    // Optik & Hintergrund (1:1 Windows-11-Look als Standard + Bild/Video & Transparenz anpassbar)
    /// <summary>acrylic, glass, image, solid</summary>
    public string BackdropMode { get; set; } = "acrylic";
    public string BackgroundColor { get; set; } = "#202024";
    public double BackgroundOpacity { get; set; } = 0.92;
    public string? BackgroundImage { get; set; }
    public double BackgroundImageOpacity { get; set; } = 0.72;
    public double BackgroundScrimOpacity { get; set; } = 0.42;
    public double BackgroundMediaScale { get; set; } = 1.0;
    public double BackgroundMediaOffsetX { get; set; }
    public double BackgroundMediaOffsetY { get; set; }
    public bool BackgroundVideoMuted { get; set; } = true;
    public bool OuterBorderVisible { get; set; } = true;
    public bool AccentBorder { get; set; }
    public bool TextShadowEnabled { get; set; }

    // Inhalt & Verhalten
    /// <summary>bing, google, duckduckgo</summary>
    public string SearchEngine { get; set; } = "bing";
    public bool ShowRecentTimestamps { get; set; } = true;
    public bool ShowWebSuggestions { get; set; } = true;
    public bool EnableCalculator { get; set; } = true;
    public bool CloseOnOutsideClick { get; set; } = true;
    public int MaxRecentItems { get; set; } = 14;
    public List<SearchRecentItem> RecentItems { get; set; } = new();
}

/// <summary>Gemeinsame Einstellungen jedes Desktop-Widgets.</summary>
public sealed class WidgetConfig
{
    public bool Enabled { get; set; } = true;
    public double? X { get; set; }
    public double? Y { get; set; }
    public double Scale { get; set; } = 1.0;
    public double Opacity { get; set; } = 1.0;
    /// <summary>Ziel-Monitor (DeviceName wie "\\.\DISPLAY1"; null/leer = Hauptmonitor).</summary>
    public string? MonitorId { get; set; }
    /// <summary>Optionale eigene Schriftfarbe (Hex #RRGGBB oder #AARRGGBB; null/leer = Standard).</summary>
    public string? TextColor { get; set; }
    /// <summary>Optionale eigene Hintergrundfarbe (Hex #RRGGBB, #AARRGGBB oder "transparent"; null/leer = Standard).</summary>
    public string? BackgroundColor { get; set; }
}

public sealed class ShellSettings
{
    public bool TrackUsage { get; set; } = true;
    public bool DockShowTools { get; set; }
    public StartModeOptions StartModes { get; set; } = new();
    public ProfileOptions Profiles { get; set; } = new();
    public int Version { get; set; }

    // Aussehen
    public string Title { get; set; } = "FancyEngine";
    public string Accent { get; set; } = "#38C6F4";
    public string Font { get; set; } = "Segoe UI";
    public string? ActivePreset { get; set; }
    /// <summary>Hintergrundbild der FancyEngine-App selbst (Standard: Cosmic Obsidian Eclipse; leer "" = schlichtes Dunkel).</summary>
    public string? AppBackdrop { get; set; } = AppBackdrops.DefaultFileName;
    public double AppBackdropOpacity { get; set; } = 0.34;

    // Desktop-Widgets
    public Dictionary<string, WidgetConfig> Widgets { get; set; } = new();
    /// <summary>Aus dem FancyEngine Store installierte Zusatz-Widgets (nativ oder Web-Widget).</summary>
    public List<InstalledStoreWidget> InstalledStoreWidgets { get; set; } = new();
    /// <summary>Aus dem FancyEngine Store installierte Community-Layouts.</summary>
    public List<InstalledStoreLayout> InstalledStoreLayouts { get; set; } = new();
    /// <summary>Optionale Standard-Schriftfarbe für alle Desktop-Widgets (Hex #RRGGBB; leer = Standard Weiß).</summary>
    public string? WidgetTextColor { get; set; }
    /// <summary>Optionale Standard-Hintergrundfarbe für alle Desktop-Widgets (Hex #RRGGBB, #AARRGGBB oder "transparent"; leer = Standard-Glas).</summary>
    public string? WidgetBackgroundColor { get; set; }
    /// <summary>Deckkraft für eigene Widget-Hintergrundfarben (0.0 = transparent bis 1.0 = voll deckend, Standard 0.85).</summary>
    public double WidgetBackgroundOpacity { get; set; } = 0.85;
    public string LabelText { get; set; } = "KANSO / SAKURA NIGHT";
    public bool Clock24h { get; set; } = true;
    public bool ClockShowSeconds { get; set; }
    public double VisualizerSensitivity { get; set; } = 1.0;
    public int VisualizerPoints { get; set; } = 110;
    public double VisualizerWidth { get; set; } = 300;
    public bool VisualizerIdleMotion { get; set; } = true;
    /// <summary>"flow" = ruhige, weiche Wellen (nach Frequenzen) · "zigzag" = Zacken wie früher</summary>
    public string VisualizerStyle { get; set; } = "flow";
    public string WeatherCity { get; set; } = "";
    public double? WeatherLat { get; set; }
    public double? WeatherLon { get; set; }
    public string WeatherPlace { get; set; } = "";
    public bool DockShowStart { get; set; }

    // Desktop-Symbole
    public bool HideDesktopIcons { get; set; } = true;
    public double DesktopIconSize { get; set; } = 46;
    public List<DesktopApp> DesktopApps { get; set; } = new();
    /// <summary>Raster der Desktop-Apps: left oder right (bei Neuinstallationen rechts, links steht dort die Uhr).</summary>
    public string DesktopAppsSide { get; set; } = "left";

    // Animierter Hintergrund
    public bool WallpaperEnabled { get; set; } = true;
    public string? WallpaperFile { get; set; }
    public bool WallpaperMuted { get; set; } = true;
    public double WallpaperVolume { get; set; } = 0.65;
    public bool WallpaperAutoMuteOnAudio { get; set; } = true;
    public string WallpaperYoutubeQuality { get; set; } = "1080";
    public bool WallpaperPauseWhenCovered { get; set; } = true;
    public bool WallpaperPauseOnBatterySaver { get; set; } = true;
    public bool WallpaperRandomEnabled { get; set; }
    /// <summary>Optionaler Ordner für zufällige Hintergründe (leer = FancyEngine-Bibliothek).</summary>
    public string? WallpaperRandomFolder { get; set; }
    /// <summary>Wechsel-Intervall in Minuten (0 = nur beim Start / manuell).</summary>
    public int WallpaperRandomIntervalMinutes { get; set; }
    public bool WallpaperScheduleEnabled { get; set; } = true;
    public List<WallpaperScheduleEntry> WallpaperSchedules { get; set; } = new();

    // Multi-Monitor-Verwaltung
    /// <summary>"per-monitor" (pro Bildschirm konfigurierbar), "clone" (alle zeigen Hauptmonitor), "span" (ein Hintergrund über alle Bildschirme)</summary>
    public string MonitorLayoutMode { get; set; } = "per-monitor";
    /// <summary>Konfiguration pro Bildschirm (Schlüssel = Windows DeviceName, z. B. "\\.\DISPLAY1").</summary>
    public Dictionary<string, MonitorProfile> Monitors { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    // PC-Beleuchtung (MSI Mystic Light HID)
    public bool RgbEnabled { get; set; }
    /// <summary>static, accent, gradient, breathing, rainbow, gaming, off</summary>
    public string RgbMode { get; set; } = "gradient";
    public string RgbColor1 { get; set; } = "#BF5AF2";
    public string RgbColor2 { get; set; } = "#38C6F4";
    /// <summary>custom, cyberpunk, sakura, ocean, sunset, aurora, fire, rainbow</summary>
    public string RgbGradientPreset { get; set; } = "cyberpunk";
    public double RgbBrightness { get; set; } = 0.85;
    public double RgbSpeed { get; set; } = 1.0;
    /// <summary>Schaltet beim Starten eines Vollbild-Spiels automatisch auf Live-Gaming-RGB um.</summary>
    public bool RgbGamingAutoSwitch { get; set; } = true;
    public double RgbGamingSmoothness { get; set; } = 0.25;
    public double RgbGamingSaturation { get; set; } = 1.45;

    // Tastatur-RGB (MonsGeek FUN68 ISO HE + Akko/Royuan Nativ + OpenRGB Zusatz-Ressourcen)
    public bool KeyboardRgbEnabled { get; set; }
    /// <summary>perkey, gaming, static, gradient, hw_effect, breathing, rainbow, audio, accent, sync_pc, off</summary>
    public string KeyboardRgbMode { get; set; } = "gaming";
    /// <summary>Onboard-Hardware-Effekt-ID für MonsGeek/Akko (1=Constant, 2=Breathing, 3=Neon, 4=Wave, 5=Ripple, ...).</summary>
    public int KeyboardRgbHwEffect { get; set; } = 4;
    /// <summary>Regenbogen-/Dazzle-Farbzyklus für Hardware-Effekte (true=Dazzle, false=Eigene Farbe).</summary>
    public bool KeyboardRgbHwDazzle { get; set; } = true;
    public string KeyboardRgbColor1 { get; set; } = "#BF5AF2";
    public string KeyboardRgbColor2 { get; set; } = "#38C6F4";
    /// <summary>custom, cyberpunk, sakura, ocean, sunset, aurora, fire, rainbow</summary>
    public string KeyboardRgbGradientPreset { get; set; } = "cyberpunk";
    public double KeyboardRgbBrightness { get; set; } = 1.0;
    public double KeyboardRgbSpeed { get; set; } = 1.0;
    /// <summary>Schaltet beim Starten eines Vollbild-Spiels automatisch auf Live-Gaming-Mode um.</summary>
    public bool KeyboardRgbGamingAutoSwitch { get; set; } = true;
    public double KeyboardRgbGamingSmoothness { get; set; } = 0.22;
    public double KeyboardRgbGamingSaturation { get; set; } = 1.55;
    /// <summary>Visuelles Tastatur-Layout im Per-Key-Editor: iso_de, iso_uk, ansi</summary>
    public string KeyboardRgbLayout { get; set; } = "iso_de";
    /// <summary>Individuelle Tastenfarben im Per-Key-Editor (KeyId → #RRGGBB).</summary>
    public Dictionary<string, string> KeyboardRgbPerKeyColors { get; set; } = new();
    /// <summary>Aktive Pinselfarbe im Per-Key-Editor.</summary>
    public string KeyboardRgbBrushColor { get; set; } = "#00E5FF";
    /// <summary>Startet die heruntergeladene OpenRGB-Engine bei Bedarf automatisch im Hintergrund.</summary>
    public bool KeyboardRgbOpenRgbAutoStart { get; set; } = true;

    /// <summary>Musik für Desktop, Ladebildschirm, Sperrbildschirm und Startmodus-Auswahl (alles aus, bis es jemand einschaltet).</summary>
    public MusicOptions Music { get; set; } = new();

    // Musik-Widget
    public bool MediaSpotifyOnly { get; set; } = true;
    public bool MediaHideWhenIdle { get; set; }
    /// <summary>Erlaubt Klicken &amp; Ziehen auf der Song-Fortschrittsleiste zum Spulen.</summary>
    public bool MediaAllowSeek { get; set; } = true;
    /// <summary>Zeigt eine eigene Lautstärke-Leiste direkt im Musik-/Spotify-Widget.</summary>
    public bool MediaShowVolumeBar { get; set; }

    // Taskleiste (wie TranslucentTB)
    public bool TaskbarEnabled { get; set; } = true;
    /// <summary>Auf dem leeren Desktop ausblenden, am unteren Rand wieder ausklappen.</summary>
    public bool TaskbarHideOnDesktop { get; set; } = true;
    /// <summary>Taskleiste dauerhaft komplett ausblenden (fährt auch am unteren Rand nicht wieder ein).</summary>
    public bool TaskbarCompletelyHidden { get; set; }

    // Custom Task-Manager (minimalistisches Homescreen-Design, muss erst aktiviert werden)
    public bool TaskManagerEnabled { get; set; }
    /// <summary>Fängt Strg+Shift+Esc global ab und öffnet den FancyEngine Task-Manager.</summary>
    public bool TaskManagerInterceptShortcut { get; set; } = true;
    /// <summary>Fenster des FancyEngine Task-Managers immer im Vordergrund halten.</summary>
    public bool TaskManagerAlwaysOnTop { get; set; }
    /// <summary>Aktualisierungsrate in Millisekunden (500 = Hoch, 1000 = Normal, 2000 = Niedrig).</summary>
    public int TaskManagerUpdateMs { get; set; } = 1000;

    // KI & MCP-Server (muss erst aktiviert werden; lokal auf 127.0.0.1)
    public bool McpEnabled { get; set; }
    /// <summary>Lokaler Loopback-Port für den internen FancyEngine-MCP-Endpunkt.</summary>
    public int McpPort { get; set; } = 47391;
    /// <summary>Erlaubt KI-Agenten Desktop-/Fenster-Screenshots zum visuellen Prüfen.</summary>
    public bool McpAllowScreenshots { get; set; } = true;
    /// <summary>Erlaubt KI-Agenten Apps zu starten und Fenster auf Monitoren zu verteilen.</summary>
    public bool McpAllowWindowControl { get; set; } = true;
    /// <summary>Erlaubt KI-Agenten Glas-Popups, Rückfragen mit Buttons und Formulare anzuzeigen.</summary>
    public bool McpAllowPopups { get; set; } = true;
    /// <summary>Erlaubt KI-Agenten Hardware/System (RGB, Tastatur-RGB, Audio, Task-Manager, Presets) zu steuern.</summary>
    public bool McpAllowSystemActions { get; set; } = true;

    // Titelleisten aller Programme
    public bool TitlebarEnabled { get; set; } = true;
    public string TitlebarColor { get; set; } = "#17171D";
    public bool TitlebarAccentBorder { get; set; } = true;
    /// <summary>Synchronisiert die gewählte Titelleistenfarbe auch mit dem Windows-DWM-Akzent, damit Browser- &amp; Explorer-Tab-Leisten die Farbe übernehmen.</summary>
    public bool TitlebarSyncWindowsAccent { get; set; } = true;
    public Dictionary<string, TaskbarAppearance> TaskbarStates { get; set; } = TaskbarAppearance.Defaults();

    // Fenster-Intro-Swipe (Einblend-Animation beim Öffnen & Wiederherstellen)
    public bool WindowSwipeOwnEnabled { get; set; } = true;
    /// <summary>Intro-Swipe auch für alle anderen Windows-Fenster aktivieren.</summary>
    public bool WindowSwipeExternalEnabled { get; set; }
    /// <summary>Auch Vollbild- und maximierte Fenster per Swipe einblenden.</summary>
    public bool WindowSwipeIncludeFullscreen { get; set; } = true;
    /// <summary>Auch schwebende Bild-in-Bild-Fenster (PiP) per Swipe einblenden.</summary>
    public bool WindowSwipeIncludePip { get; set; } = true;
    /// <summary>Geschwindigkeit / Dauer in Millisekunden (120 bis 1500 ms).</summary>
    public double WindowSwipeDurationMs { get; set; } = 620;
    /// <summary>Richtung: left, right, top, bottom, random</summary>
    public string WindowSwipeDirection { get; set; } = "left";
    /// <summary>Swipe-Weite in Prozent der Bildschirmgröße (10 bis 100 %).</summary>
    public double WindowSwipeDistancePercent { get; set; } = 40;
    /// <summary>Animationskurve: smooth, snappy, bounce, linear</summary>
    public string WindowSwipeEasing { get; set; } = "smooth";
    /// <summary>Sanft einblenden (Opacity 0 → 1) bei FancyEngine-Fenstern.</summary>
    public bool WindowSwipeFade { get; set; } = true;

    // Linux-Fensterziehen (wie KDE Plasma / GNOME / Hyprland: Alt+Linksklick = Verschieben, Alt+Rechtsklick = Skalieren)
    public bool LinuxDragEnabled { get; set; }
    /// <summary>alt, ctrl-alt, win</summary>
    public string LinuxDragModifier { get; set; } = "alt";
    public bool LinuxDragRightResize { get; set; } = true;
    /// <summary>Deckkraft beim Verschieben (1.0 = keine Transparenz, z. B. 0.84 = sanfte KDE-Transparenz).</summary>
    public double LinuxDragOpacity { get; set; } = 0.85;
    public bool LinuxDragIgnoreFullscreen { get; set; } = true;

    // Linux Wobbly / Smooth Jelly Windows (Compiz / KDE Plasma / Hyprland Fenster-Physik beim Bewegen)
    public bool WobblyWindowsEnabled { get; set; } = true;
    /// <summary>wobbly (KDE/Compiz), smooth (Hyprland Trägheit), jelly (Extra-Weich)</summary>
    public string WobblyStyle { get; set; } = "wobbly";
    /// <summary>0.3 .. 2.0 (Standard 1.0)</summary>
    public double WobblyStrength { get; set; } = 1.0;

    // Modus: "standard" (alles) oder "performance" (natives FancyEngine 2, nur der Desktop)
    public string EngineMode { get; set; } = "standard";
    /// <summary>Die Auswahl nach dem Update wurde schon gezeigt.</summary>
    public bool EngineModeOffered { get; set; }
    /// <summary>Zuletzt gemessener Speicher je Modus in MB, für den Vergleich.</summary>
    public Dictionary<string, int> EngineMemory { get; set; } = new();

    // Start-Animation
    public bool BootAnimation { get; set; } = true;
    /// <summary>"classic" = 1:1 Intro (Video oder Welle) mit Balken-Wipe rein &amp; raus · "stripe" = Streifen-Logo</summary>
    public string BootStyle { get; set; } = "classic";
    /// <summary>Balken-Wipe beim Standard-Intro ein-/ausschalten.</summary>
    public bool BootWipeEnabled { get; set; } = true;
    /// <summary>Richtung des Intro-Wipes: left, right, top, bottom</summary>
    public string BootWipeDirection { get; set; } = "left";
    /// <summary>Dauer des Balken-Übergangs (Links->Rechts / Rechts->Links) in Sekunden (0,2 bis 2,0 s).</summary>
    public double BootWipeSeconds { get; set; } = 0.72;
    /// <summary>Maximale Gesamtdauer des Intros in Sekunden (gilt auch für eigene Videos).</summary>
    public double BootMaxSeconds { get; set; } = 5;
    public string? BootVideoPath { get; set; }
    /// <summary>Bild hinter dem Wellen-Intro (Pfad oder mitgelieferte Datei). Leer = schwarz.</summary>
    public string? BootImagePath { get; set; }
    public const string DefaultBootSubtitle = "Willkommen zurück, {user}";
    public string BootSubtitle { get; set; } = DefaultBootSubtitle;
    public bool BootOverlayEnabled { get; set; } = true;
    public string BootOverlayText { get; set; } = "{title}\n{greeting}, {user}\n{os} · {day}, {time}";
    /// <summary>top, center, bottom</summary>
    public string BootOverlayPosition { get; set; } = "center";
    public double BootOverlaySize { get; set; } = 48;

    // Lautstärke & System-Sound-Booster (wie Sound Ultimate, für den ganzen PC)
    public bool VolumeKeepMax { get; set; }
    public bool VolumeKeepMicMax { get; set; }
    public bool VolumeKeepMicBoost { get; set; }
    public bool SoundBoostEnabled { get; set; }
    /// <summary>0 % (stumm) bis 600 % (+15,6 dB) zusätzlich zur Windows-Lautstärke.</summary>
    public double SoundBoostPercent { get; set; } = 100;
    /// <summary>Bass-Boost in dB (0 bis +12 dB bei 90 Hz).</summary>
    public double SoundBassBoostDb { get; set; }
    public float BoostOutputDb { get; set; }
    public float BoostMicDb { get; set; }
    public bool BoostLoudness { get; set; }

    // Sperrbildschirm
    public bool LockOnStart { get; set; } = true;
    public bool LockOnResume { get; set; } = true;
    public int AutoLockMinutes { get; set; } = 10;
    public string? WallpaperPath { get; set; }
    /// <summary>Beim Start läuft der Hintergrund noch nicht: dann das eingestellte Bild zeigen statt des alten Windows-Hintergrunds.</summary>
    public bool LockUsesSavedWallpaper { get; set; }
    public bool LockVideoMuted { get; set; } = true;
    /// <summary>Ersetzt die Windows-Sperre (Win+L) durch den animierten FancyEngine-Video-Sperrbildschirm.</summary>
    public bool ReplaceWinLock { get; set; } = true;
    public bool SyncWindowsLockScreen { get; set; } = true;
    public string? PinHash { get; set; }
    public string? PinSalt { get; set; }
    public int PinLength { get; set; }

    // Fest im Desktop verankern (Standard: An – ersetzt den normalen Windows-Homescreen)
    public bool EmbedInDesktop { get; set; } = true;

    // Eigene Benachrichtigungen statt der Windows-Banner
    public bool NotificationsEnabled { get; set; } = true;
    public bool NotificationsDoNotDisturb { get; set; }
    public bool NotificationsQuietInFullscreen { get; set; } = true;
    public double NotificationSeconds { get; set; } = 6;

    // Release-Countdown (z. B. Silver Palace)
    public string CountdownTitle { get; set; } = "Silver Palace";
    public DateTime? CountdownDate { get; set; }
    public string? CountdownImage { get; set; }

    // Discord-Desktop-Widget (Schnellzugriff auf Calls & Nachrichten)
    public double DiscordWidth { get; set; } = 440;
    public double DiscordHeight { get; set; } = 600;
    public bool DiscordCompactMode { get; set; } = true;
    public bool DiscordAlwaysOnTop { get; set; }
    public string DiscordStartUrl { get; set; } = "https://discord.com/channels/@me";
    public List<DiscordQuickLink> DiscordQuickLinks { get; set; } = new();

    // 100 % konfigurierbares Custom-Startmenü (Windows-Taste & Extra-Menü-Taste)
    public LauncherSettings Launcher { get; set; } = new();

    // Anpassbare Windows-Suche (Klick ins Taskleisten-Suchfeld & Win+S)
    public SearchSettings Search { get; set; } = new();

    // Custom Mauszeiger (systemweit per Win32, beim Deaktivieren/Beenden wieder Windows-Standard)
    public bool CustomCursorEnabled { get; set; }
    /// <summary>neon-arrow, cyber-blade, minimal-dot, precision-cross, sakura, custom</summary>
    public string CustomCursorStyle { get; set; } = "neon-arrow";
    public string? CustomCursorPath { get; set; }
    public string? CustomCursorHandPath { get; set; }
    public bool CustomCursorApplyToHand { get; set; } = true;
    public bool CustomCursorApplyToText { get; set; }
    public int CustomCursorSize { get; set; } = 36;
    /// <summary>Optionale Hex-Farbe für eingebaute Cursor-Stile (leer = FancyEngine-Akzentfarbe).</summary>
    public string CustomCursorColor { get; set; } = "";
    /// <summary>Klickpunkt für eigene Bild-Dateien: topleft, topcenter, center</summary>
    public string CustomCursorHotspot { get; set; } = "topleft";

    // System
    public bool WinKeyOpensLauncher { get; set; }
    /// <summary>Prüft nach dem Start und alle 2 Minuten automatisch auf neue GitHub-Releases und fragt per Popup nach.</summary>
    public bool AutoUpdateEnabled { get; set; } = true;
    /// <summary>Zuletzt angezeigter Update-Willkommensbildschirm (Wallpaper-Auswahl beim 1. Start nach Update).</summary>
    public string? LastUpdateWelcomeVersion { get; set; }

    public List<DockItem> DockItems { get; set; } = DefaultDockItems();

    /// <summary>Alles, was im Windows-Desktopordner liegt (eigener + öffentlicher Desktop).</summary>
    public static List<DesktopApp> DesktopFolderItems()
    {
        var list = new List<DesktopApp>();
        foreach (var dir in new[]
                 {
                     Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
                     Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory)
                 })
        {
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) continue;
            try
            {
                foreach (var e in Directory.EnumerateFileSystemEntries(dir))
                {
                    var name = System.IO.Path.GetFileName(e);
                    if (name.StartsWith('.') || name.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)) continue;
                    if ((File.GetAttributes(e) & FileAttributes.Hidden) != 0) continue;
                    bool isDir = Directory.Exists(e);
                    list.Add(new DesktopApp { Name = isDir ? name : System.IO.Path.GetFileNameWithoutExtension(e), Path = e });
                }
            }
            catch { }
        }
        return list.OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    public WidgetConfig Widget(string key)
    {
        if (!Widgets.TryGetValue(key, out var w)) Widgets[key] = w = new WidgetConfig { Enabled = key is "clock" or "dock" || key.StartsWith("icon:", StringComparison.Ordinal) }; // Wetter erst mit Ort
        return w;
    }

    /// <summary>Liefert das gespeicherte Profil eines Bildschirms oder legt ein sinnvolles Standardprofil an.</summary>
    public MonitorProfile Monitor(string deviceName, bool isPrimary = false)
    {
        Monitors ??= new(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(deviceName))
            deviceName = MonitorHelper.PrimaryMonitor().DeviceName;

        if (Monitors.TryGetValue(deviceName, out var existing))
        {
            existing.DeviceName = deviceName;
            return existing;
        }

        // Case-insensitive Fallback, falls JSON-Deserialisierung einen Case-Sensitive-Comparer angelegt hat
        foreach (var kv in Monitors)
        {
            if (string.Equals(kv.Key, deviceName, StringComparison.OrdinalIgnoreCase))
            {
                kv.Value.DeviceName = deviceName;
                return kv.Value;
            }
        }

        var created = isPrimary
            ? new MonitorProfile
            {
                DeviceName = deviceName,
                Mode = "full",
                ShowWidgets = true,
                ShowDesktopApps = true,
                WallpaperSource = WallpaperEnabled ? "custom" : "none",
                WallpaperFile = WallpaperFile,
                WallpaperRandomEnabled = WallpaperRandomEnabled,
                WallpaperRandomFolder = WallpaperRandomFolder,
                WallpaperRandomIntervalMinutes = WallpaperRandomIntervalMinutes,
            }
            : new MonitorProfile
            {
                DeviceName = deviceName,
                Mode = "off",
                ShowWidgets = false,
                ShowDesktopApps = false,
                WallpaperSource = "custom",
                WallpaperMuted = true,
            };

        Monitors[deviceName] = created;
        return created;
    }

    /// <summary>Hält Hauptmonitor-Profil und klassische Wallpaper-Felder (für MCP/Presets/Alt-Configs) synchron.</summary>
    public void SyncPrimaryMonitorFromLegacy()
    {
        var primary = MonitorHelper.PrimaryMonitor();
        var prof = Monitor(primary.DeviceName, isPrimary: true);
        prof.WallpaperFile = WallpaperFile;
        prof.WallpaperRandomEnabled = WallpaperRandomEnabled;
        prof.WallpaperRandomFolder = WallpaperRandomFolder;
        prof.WallpaperRandomIntervalMinutes = WallpaperRandomIntervalMinutes;
        if (!WallpaperEnabled)
            prof.WallpaperSource = "none";
        else if (string.Equals(prof.WallpaperSource, "none", StringComparison.OrdinalIgnoreCase))
            prof.WallpaperSource = "custom";
    }

    public void SyncLegacyFromPrimaryMonitor(MonitorProfile primaryProfile)
    {
        WallpaperFile = primaryProfile.WallpaperFile;
        WallpaperRandomEnabled = primaryProfile.WallpaperRandomEnabled;
        WallpaperRandomFolder = primaryProfile.WallpaperRandomFolder;
        WallpaperRandomIntervalMinutes = primaryProfile.WallpaperRandomIntervalMinutes;
        WallpaperEnabled = !primaryProfile.IsOff && !string.Equals(primaryProfile.WallpaperSource, "none", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Beim ersten Start: die an die Taskleiste angehefteten Apps übernehmen.</summary>
    public static List<DockItem> DefaultDockItems()
    {
        var list = new List<DockItem>();
        try
        {
            var pins = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                @"Microsoft\Internet Explorer\Quick Launch\User Pinned\TaskBar");
            if (Directory.Exists(pins))
                list.AddRange(Directory.EnumerateFiles(pins, "*.lnk").Select(f => new DockItem
                {
                    Name = System.IO.Path.GetFileNameWithoutExtension(f),
                    Path = f
                }));
        }
        catch { }
        if (list.Count == 0)
            list.Add(new DockItem { Name = "Explorer", Path = @"%WINDIR%\explorer.exe" });
        list.Add(new DockItem { Name = "Einstellungen", Path = @"shell:AppsFolder\windows.immersivecontrolpanel_cw5n1h2txyewy!microsoft.windows.immersivecontrolpanel" });
        return list;
    }
}

public static class Config
{
    public const int CurrentVersion = 5;

    public static string Dir { get; } = DetermineConfigDir();

    static string DetermineConfigDir()
    {
        var custom = Environment.GetEnvironmentVariable("FANCYENGINE_CONFIG_DIR");
        if (!string.IsNullOrEmpty(custom)) return custom;
        custom = Environment.GetEnvironmentVariable("NOVASHELL_CONFIG_DIR");
        if (!string.IsNullOrEmpty(custom)) return custom;

        var newDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "FancyEngine");
        var oldDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "NovaShell");

        if (!Directory.Exists(newDir) && Directory.Exists(oldDir))
        {
            try
            {
                Directory.CreateDirectory(newDir);
                foreach (var f in Directory.EnumerateFiles(oldDir, "*", SearchOption.AllDirectories))
                {
                    var rel = Path.GetRelativePath(oldDir, f);
                    var dest = Path.Combine(newDir, rel);
                    Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                    File.Copy(f, dest, true);
                }
            }
            catch { }
        }
        return newDir;
    }

    static string FilePath => Path.Combine(Dir, "settings.json");
    static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    static readonly object SaveLock = new();
    static readonly object LogLock = new();

    public static ShellSettings Current { get; private set; } = new();

    public static void Load()
    {
        lock (SaveLock)
        {
            try
            {
                if (File.Exists(FilePath))
                    Current = JsonSerializer.Deserialize<ShellSettings>(ReadPatiently(FilePath), Json) ?? new();
                else Current = FirstRunDesktop();
                Current.EngineMemory ??= new();
                _unreadable = false;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Datei ist da, aber gesperrt: mit Standardwerten laufen, die echten Einstellungen aber nie überschreiben
                _unreadable = true;
                Log(ex);
                Current = new();
            }
            catch
            {
                _unreadable = false;
                // Kaputte Datei sichern statt still zu überschreiben
                try { File.Copy(FilePath, FilePath + ".broken", true); } catch { }
                Current = new();
            }
            if (Current.Title == "NovaShell") Current.Title = "FancyEngine";
            // Wenn noch kein App-Hintergrund gesetzt ist (oder auf eine entfernte Datei zeigt), automatisch Standard-Bild 2 nutzen
            if (Current.AppBackdrop == null || (Current.AppBackdrop.Length > 0 && AppBackdrops.ResolvePath(Current.AppBackdrop) == null))
                Current.AppBackdrop = AppBackdrops.DefaultFileName;
            Current.StartModes ??= new();
            Current.StartModes.Normalize();
            Current.Profiles ??= new();
            Current.Profiles.Normalize();
            Current.Music ??= new();
            Current.Music.Normalize();
            Current.DockItems ??= ShellSettings.DefaultDockItems();
            Current.Widgets ??= new();
            Current.InstalledStoreWidgets ??= new();
            Current.InstalledStoreLayouts ??= new();
            Current.DesktopApps ??= new();
            Current.WallpaperSchedules ??= new();
            Current.Monitors = Current.Monitors == null
                ? new Dictionary<string, MonitorProfile>(StringComparer.OrdinalIgnoreCase)
                : new Dictionary<string, MonitorProfile>(Current.Monitors, StringComparer.OrdinalIgnoreCase);
            if (string.IsNullOrWhiteSpace(Current.MonitorLayoutMode))
                Current.MonitorLayoutMode = "per-monitor";
            Current.DiscordQuickLinks ??= new();
            Current.KeyboardRgbPerKeyColors ??= new();
            Current.Launcher ??= new();
            Current.Launcher.QuickPlaces ??= LauncherSettings.DefaultQuickPlaces();
            Current.Search ??= new();
            Current.Search.RecentItems ??= new();
            // Abwärtskompatibilität: altes WinKeyOpensLauncher mit Launcher.WinKeyMode synchron halten
            if (Current.WinKeyOpensLauncher && string.Equals(Current.Launcher.WinKeyMode, "off", StringComparison.OrdinalIgnoreCase))
                Current.Launcher.WinKeyMode = "both";
            else if (!string.Equals(Current.Launcher.WinKeyMode, "off", StringComparison.OrdinalIgnoreCase))
                Current.WinKeyOpensLauncher = true;
            Current.TaskbarStates ??= TaskbarAppearance.Defaults();
            foreach (var (k, v) in TaskbarAppearance.Defaults())
                Current.TaskbarStates.TryAdd(k, v);

            if (Current.Version < CurrentVersion)
            {
                // Alte Standard-Dock-Apps durch die echten Taskleisten-Apps ersetzen
                if (Current.DockItems.Count == 5 && Current.DockItems[1].Path == @"shell:AppsFolder\MSEdge")
                    Current.DockItems = ShellSettings.DefaultDockItems();
                if (Current.Accent == "#7C5CFF") Current.Accent = "#38C6F4";
                // 0.3: Einbetten in Explorer bremst den ganzen Desktop aus -> standardmäßig aus
                if (Current.Version < 3) Current.EmbedInDesktop = false;
                // 0.6.16: Fest im Windows-Desktop verankern ist ab jetzt Standard für alle (ersetzt den Standard-Homescreen)
                if (Current.Version < 4) Current.EmbedInDesktop = true;
                // 0.6.27: Optionale Widgets (Spotify/Musik, Countdown, Discord) wandern in den Store –
                // bei bestehenden Nutzern, die sie bereits aktiviert hatten, automatisch als installiert übernehmen.
                if (Current.Version < 5)
                {
                    var fallback = StoreCatalogRules.BuiltinFallbackCatalog();
                    foreach (var key in StoreCatalogRules.StoreNativeWidgetKeys)
                    {
                        if (Current.Widgets.TryGetValue(key, out var wc) && wc.Enabled &&
                            !Current.InstalledStoreWidgets.Any(w => string.Equals(w.Id, key, StringComparison.OrdinalIgnoreCase)))
                        {
                            var meta = fallback.Widgets.FirstOrDefault(w => string.Equals(w.Id, key, StringComparison.OrdinalIgnoreCase));
                            if (meta != null)
                            {
                                Current.InstalledStoreWidgets.Add(new InstalledStoreWidget
                                {
                                    Id = meta.Id, Name = meta.Name, Version = meta.Version, Kind = meta.Kind,
                                    NativeKey = meta.NativeKey, Author = meta.Author, Description = meta.Description, Glyph = meta.Glyph
                                });
                            }
                        }
                    }
                }
                Current.Version = CurrentVersion;
                try { Save(); } catch { }
            }
        }
    }

    public static string WallpaperDir => Path.Combine(Dir, "Wallpapers");

    /// <summary>Allererster Start auf diesem PC (es gab noch keine Einstellungen).</summary>
    public static bool FirstRun { get; private set; }

    /// <summary>Jede Desktop-App ist ein eigenes Fenster – bei sehr vollen Desktops bleiben die Windows-Symbole.</summary>
    const int MaxFirstRunApps = 40;

    static ShellSettings FirstRunDesktop()
    {
        FirstRun = true;
        var settings = FreshDesktop();
        settings.BootImagePath = AppBackdrops.DefaultFileName;
        settings.LockUsesSavedWallpaper = true;
        settings.DesktopAppsSide = "right";
        var items = ShellSettings.DesktopFolderItems();
        if (items.Count <= MaxFirstRunApps) settings.DesktopApps = items;
        else settings.HideDesktopIcons = false;
        return settings;
    }

    static ShellSettings FreshDesktop()
    {
        var settings = new ShellSettings { EmbedInDesktop = true };
        HomescreenPresets.SetupAlpine(settings);
        return settings;
    }

    public static void ResetAll()
    {
        lock (SaveLock)
        {
            Current = FreshDesktop();
            Current.Version = CurrentVersion;
            Save();
        }
    }

    static bool _unreadable;

    /// <summary>Speichert gerade jemand anderes (FancyEngine 2, Virenscanner), kurz warten statt aufzugeben.</summary>
    static string ReadPatiently(string path)
    {
        for (int tries = 0; ; tries++)
        {
            try { return File.ReadAllText(path); }
            catch (Exception ex) when (tries < 40 && (ex is IOException or UnauthorizedAccessException)) { System.Threading.Thread.Sleep(25); }
        }
    }

    public static void Save()
    {
        lock (SaveLock)
        {
            if (_unreadable) return;
            Directory.CreateDirectory(Dir);
            var tmp = FilePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(Current, Json));
            File.Move(tmp, FilePath, true);
        }
    }

    // ---------- PIN (PBKDF2-Hash, die PIN selbst wird nie gespeichert) ----------
    public static bool HasPin => !string.IsNullOrEmpty(Current.PinHash) && !string.IsNullOrEmpty(Current.PinSalt);

    public static bool IsValidPin(string pin) => pin.Length is >= 4 and <= 12 && pin.All(char.IsAsciiDigit);

    public static void SetPin(string pin)
    {
        var salt = RandomNumberGenerator.GetBytes(16);
        Current.PinSalt = Convert.ToBase64String(salt);
        Current.PinHash = Convert.ToBase64String(Hash(pin, salt));
        Current.PinLength = pin.Length;
    }

    public static void RemovePin()
    {
        Current.PinHash = Current.PinSalt = null;
        Current.PinLength = 0;
    }

    public static bool VerifyPin(string pin)
    {
        if (!HasPin) return false;
        try
        {
            var salt = Convert.FromBase64String(Current.PinSalt!);
            var expected = Convert.FromBase64String(Current.PinHash!);
            return CryptographicOperations.FixedTimeEquals(Hash(pin, salt), expected);
        }
        catch { return false; }
    }

    static byte[] Hash(string pin, byte[] salt) =>
        Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(pin), salt, 120_000, HashAlgorithmName.SHA256, 32);

    public static void Log(Exception ex)
    {
        lock (LogLock)
        {
            try
            {
                Directory.CreateDirectory(Dir);
                var logPath = Path.Combine(Dir, "error.log");
                if (File.Exists(logPath) && new FileInfo(logPath).Length > 2 * 1024 * 1024)
                    File.Move(logPath, logPath + ".old", overwrite: true);
                File.AppendAllText(logPath, $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {ex}\n\n");
            }
            catch { }
        }
    }
}

public static class Autostart
{
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    const string Name = "FancyEngine";
    const string TaskName = "FancyEngine Autostart";
    const string OldName = "NovaShell";
    const string OldTaskName = "NovaShell Autostart";

    public static bool IsEnabled
    {
        get
        {
            using var k = Registry.CurrentUser.OpenSubKey(RunKey);
            return k?.GetValue(Name) is string || k?.GetValue(OldName) is string || TaskExists() || OldTaskExists();
        }
    }

    /// <summary>
    /// Autostart als Aufgabe "Bei Anmeldung" ohne Verzögerung. Der normale Run-Eintrag
    /// wird von Windows erst nach dem Desktop-Aufbau gestartet; die Aufgabe startet sofort bei der Anmeldung.
    /// Funktioniert ohne Adminrechte, sonst Fallback auf den Run-Eintrag.
    /// </summary>
    public static void Set(bool on)
    {
        using var k = Registry.CurrentUser.CreateSubKey(RunKey);
        k.DeleteValue(OldName, false);
        RunSchtasks($"/delete /tn \"{OldTaskName}\" /f");

        if (!on)
        {
            k.DeleteValue(Name, false);
            RunSchtasks($"/delete /tn \"{TaskName}\" /f");
            return;
        }
        var exe = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(exe)) return;
        if (CreateTask(exe)) k.DeleteValue(Name, false);
        else k.SetValue(Name, $"\"{exe}\"");
    }

    /// <summary>Bestehende Run-Einträge auf die sofort startende Aufgabe umstellen.</summary>
    public static void Upgrade()
    {
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(RunKey, writable: true);
            var cmd = k?.GetValue(Name) as string ?? k?.GetValue(OldName) as string;
            k?.DeleteValue(OldName, false);
            RunSchtasks($"/delete /tn \"{OldTaskName}\" /f");

            if (cmd != null)
            {
                var exe = cmd.Trim().Trim('"');
                if (System.IO.File.Exists(exe))
                {
                    if (CreateTask(exe)) k?.DeleteValue(Name, false);
                }
            }
            // Zurück im Standard-Modus: der Autostart gehört wieder dieser Datei
            if (TaskText().Contains(BootArgument, StringComparison.Ordinal) && Environment.ProcessPath is { } self) CreateTask(self);
        }
        catch (Exception ex) { Config.Log(ex); }
    }

    const string BootArgument = "--boot";

    /// <summary>
    /// Performance-Modus: Die Aufgabe startet FancyEngine 2 ohne Umweg über dieses Programm.
    /// Wechselt der Modus, gibt FancyEngine 2 den Start mit "--boot" selbst wieder ab.
    /// </summary>
    public static void PointTo(string performanceExe)
    {
        var task = TaskText();
        if (task.Length > 0 && !task.Contains(BootArgument, StringComparison.Ordinal)) CreateTask(performanceExe, BootArgument);
    }

    static string TaskText()
    {
        RunSchtasks($"/query /tn \"{TaskName}\" /xml", out var text);
        return text;
    }

    static bool TaskExists() => RunSchtasks($"/query /tn \"{TaskName}\"") == 0;
    static bool OldTaskExists() => RunSchtasks($"/query /tn \"{OldTaskName}\"") == 0;

    static bool CreateTask(string exe, string arguments = "")
    {
        try
        {
            var user = Environment.UserDomainName + "\\" + Environment.UserName;
            string esc(string v) => System.Security.SecurityElement.Escape(v) ?? "";
            var xml = $"""
                <?xml version="1.0" encoding="UTF-16"?>
                <Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
                  <RegistrationInfo><Description>Startet FancyEngine sofort bei der Anmeldung</Description></RegistrationInfo>
                  <Triggers><LogonTrigger><Enabled>true</Enabled><UserId>{esc(user)}</UserId></LogonTrigger></Triggers>
                  <Principals><Principal id="A"><UserId>{esc(user)}</UserId><LogonType>InteractiveToken</LogonType><RunLevel>LeastPrivilege</RunLevel></Principal></Principals>
                  <Settings>
                    <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
                    <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
                    <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
                    <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>
                    <Priority>2</Priority>
                  </Settings>
                  <Actions Context="A"><Exec><Command>{esc(exe)}</Command><Arguments>{esc(arguments)}</Arguments><WorkingDirectory>{esc(System.IO.Path.GetDirectoryName(exe) ?? "")}</WorkingDirectory></Exec></Actions>
                </Task>
                """;
            var file = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"fancyengine-task-{Environment.ProcessId}.xml");
            System.IO.File.WriteAllText(file, xml, Encoding.Unicode);
            try { return RunSchtasks($"/create /tn \"{TaskName}\" /xml \"{file}\" /f") == 0; }
            finally { try { System.IO.File.Delete(file); } catch { } }
        }
        catch (Exception ex) { Config.Log(ex); return false; }
    }

    static int RunSchtasks(string args) => RunSchtasks(args, out _);

    static int RunSchtasks(string args, out string text)
    {
        text = "";
        try
        {
            using var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("schtasks.exe", args)
            { CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true });
            if (p == null) return -1;
            text = p.StandardOutput.ReadToEnd();
            p.StandardError.ReadToEnd();
            return p.WaitForExit(10000) ? p.ExitCode : -1;
        }
        catch { return -1; }
    }
}
