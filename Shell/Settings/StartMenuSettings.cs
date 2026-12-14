using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using Microsoft.Win32;

namespace FancyEngine;

public partial class SettingsWindow
{
    // =====================================================================
    //  100 % konfigurierbares Custom-Startmenü (Windows-Taste & Extra-Menü-Taste)
    // =====================================================================
    bool _recordingExtraKey;

    FrameworkElement StartMenuPage()
    {
        var s = Config.Current;
        var cfg = s.Launcher;
        var p = Page("Startmenü", "100 % anpassbares Windows-Tasten- & Extra-Menü-Tasten-Startmenü – Layout, Design, Module, angeheftete Apps, Rechner, Websuche und Energie-Buttons.");

        // ---- Aktivierung & Auslöse-Tasten ----
        var editLiveBtn = Btn("Startmenü direkt live bearbeiten", () => { SaveNow(); App.Current.OpenLauncherEditor(); }, accent: true);
        var testBtn = Btn("Normal öffnen", () => { SaveNow(); App.Current.ToggleLauncher(); });

        var recBtn = Btn(_recordingExtraKey ? "Beliebige Taste drücken … (Esc = Abbruch)" : $"Taste aufnehmen ({cfg.ExtraMenuKeyLabel})", () =>
        {
            _recordingExtraKey = !_recordingExtraKey;
            RefreshPage("startmenu");
        });

        if (_recordingExtraKey)
        {
            recBtn.Loaded += (_, _) => recBtn.Focus();
            recBtn.PreviewKeyDown += (_, e) =>
            {
                e.Handled = true;
                var key = e.Key == Key.System ? e.SystemKey : e.Key;
                if (key == Key.Escape)
                {
                    _recordingExtraKey = false;
                    RefreshPage("startmenu");
                    return;
                }
                if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin)
                    return;

                uint vk = (uint)KeyInterop.VirtualKeyFromKey(key);
                var mods = Keyboard.Modifiers;
                cfg.ExtraMenuKeyVk = vk;
                cfg.ExtraMenuKeyCtrl = (mods & ModifierKeys.Control) != 0;
                cfg.ExtraMenuKeyAlt = (mods & ModifierKeys.Alt) != 0;
                cfg.ExtraMenuKeyShift = (mods & ModifierKeys.Shift) != 0;
                cfg.ExtraMenuKeyEnabled = true;

                var parts = new List<string>();
                if (cfg.ExtraMenuKeyCtrl) parts.Add("Strg");
                if (cfg.ExtraMenuKeyAlt) parts.Add("Alt");
                if (cfg.ExtraMenuKeyShift) parts.Add("Umschalt");
                parts.Add(key == Key.Apps ? "Menü-Taste (Apps)" : key.ToString());
                cfg.ExtraMenuKeyLabel = string.Join(" + ", parts);

                _recordingExtraKey = false;
                Changed();
                RefreshPage("startmenu");
            };
        }

        var extraPresets = new WrapPanel { Margin = new Thickness(0, 6, 0, 4) };
        void AddKeyPreset(string label, uint vk, bool ctrl = false, bool alt = false, bool shift = false)
        {
            bool sel = cfg.ExtraMenuKeyEnabled && cfg.ExtraMenuKeyVk == vk && cfg.ExtraMenuKeyCtrl == ctrl && cfg.ExtraMenuKeyAlt == alt && cfg.ExtraMenuKeyShift == shift;
            var b = Btn(label, () =>
            {
                cfg.ExtraMenuKeyEnabled = true;
                cfg.ExtraMenuKeyVk = vk;
                cfg.ExtraMenuKeyCtrl = ctrl;
                cfg.ExtraMenuKeyAlt = alt;
                cfg.ExtraMenuKeyShift = shift;
                cfg.ExtraMenuKeyLabel = label;
                _recordingExtraKey = false;
                Changed();
                RefreshPage("startmenu");
            }, accent: sel);
            b.Padding = new Thickness(10, 5, 10, 5);
            b.FontSize = 12;
            b.Margin = new Thickness(0, 0, 6, 6);
            extraPresets.Children.Add(b);
        }
        AddKeyPreset("Menü-Taste (Apps)", 0x5D);
        AddKeyPreset("Alt + Leertaste", 0x20, alt: true);
        AddKeyPreset("Strg + Leertaste", 0x20, ctrl: true);
        AddKeyPreset("Rechte Strg", 0xA3);
        AddKeyPreset("Feststelltaste", 0x14);
        AddKeyPreset("F12", 0x7B);

        p.Children.Add(Card(
            Row("Direkt im Startmenü bearbeiten", "Öffnet dein Custom-Startmenü im Live-Editor: Widgets mit 1 Klick hinzufügen/entfernen, Spalten tauschen, Reihenfolge verschieben, Design & Bild/Video direkt live einstellen",
                Buttons(editLiveBtn, testBtn), "\uE70F"),
            Row("Windows-Taste abfangen", "Kombinationen wie Win+E, Win+D, Win+R oder Win+Shift+S bleiben immer erhalten",
                Segmented([("off", "Aus"), ("both", "Beide"), ("left", "Links"), ("right", "Rechts")],
                    cfg.WinKeyMode, v => { cfg.WinKeyMode = v; s.WinKeyOpensLauncher = v != "off"; }, "startmenu"), ""),
            Row("Windows-Symbol in der Taskleiste abfangen",
                "Linksklick auf das Windows-Logo in der Taskleiste öffnet ebenfalls dein Custom-Startmenü (Rechtsklick für Win+X bleibt erhalten)",
                Toggle(cfg.InterceptStartButton, v => cfg.InterceptStartButton = v), "\uE71D"),
            Row("Extra Menü-Taste aktivieren", "Öffnet das Custom-Startmenü zusätzlich per Menü-Taste (Apps) oder eigener Taste/Kombi",
                Toggle(cfg.ExtraMenuKeyEnabled, v => { cfg.ExtraMenuKeyEnabled = v; RefreshPage("startmenu"); }), "\uE765"),
            Row("Schnellwahl Extra-Taste", $"Aktuell: {(cfg.ExtraMenuKeyEnabled ? cfg.ExtraMenuKeyLabel : "Aus")}", recBtn, null, extraPresets)));

        // ---- Layout & Form ----
        p.Children.Add(Section("Layout & Position"));
        var layoutRows = new List<UIElement>
        {
            Row("Menü-Stil", "Vollbild, echte Windows-Startmenü-Größe (im Custom-Style), schwebendes Panel, Links, Sidebar oder Spotlight",
                Segmented([("fullscreen", "Vollbild"), ("windows", "Win-Größe"), ("center", "Mitte"), ("left", "Links"), ("sidebar", "Sidebar"), ("spotlight", "Spotlight")],
                    cfg.LayoutMode, v => cfg.LayoutMode = v, "startmenu"), "\uE8A9"),
            Row("Animation", "Öffnungs-Animation beim Drücken der Windows-/Menü-Taste",
                Segmented([("zoom", "Zoom"), ("slide-up", "Hoch"), ("slide-left", "Links"), ("fade", "Sanft"), ("none", "Aus")],
                    cfg.AnimationStyle, v => cfg.AnimationStyle = v, "startmenu"), "\uEC4A"),
            Row("App-Ansicht", "Kacheln im Raster oder kompakte Liste",
                Segmented([("tiles", "Kacheln"), ("list", "Liste")],
                    cfg.AppsViewMode, v => cfg.AppsViewMode = v, "startmenu"), "\uE8FD"),
            Row("Kachelgröße", "Größe der App-Kacheln",
                Segmented([("small", "Klein"), ("medium", "Mittel"), ("large", "Groß")],
                    cfg.TileSize, v => cfg.TileSize = v, "startmenu"), "\uE740")
        };
        if (cfg.LayoutMode == "windows")
        {
            var (winW, winH, alignLeft, isWin11) = LauncherWindow.GetWindowsStartMenuMetrics();
            layoutRows.Add(Row("Windows-Menü-Größe",
                $"Übernimmt automatisch Größe & Position des {(isWin11 ? "Windows 11" : "Windows 10")}-Startmenüs ({winW:0} × {winH:0} px, {(alignLeft ? "unten links" : "unten mittig")}) – Custom-Style bleibt aktiv",
                null, "\uE740"));
            layoutRows.Add(Row("Eckenradius", null, SliderBox(0, 36, cfg.CornerRadius, v => $"{v:0} px", v => cfg.CornerRadius = v, snap: 2)));
        }
        else if (cfg.LayoutMode != "fullscreen")
        {
            layoutRows.Add(Row("Breite", null, SliderBox(360, 1360, cfg.Width, v => $"{v:0} px", v => cfg.Width = v, snap: 10)));
            if (cfg.LayoutMode != "sidebar")
                layoutRows.Add(Row("Höhe", null, SliderBox(380, 900, cfg.Height, v => $"{v:0} px", v => cfg.Height = v, snap: 10)));
            layoutRows.Add(Row("Eckenradius", null, SliderBox(0, 36, cfg.CornerRadius, v => $"{v:0} px", v => cfg.CornerRadius = v, snap: 2)));
        }
        if (cfg.LayoutMode != "fullscreen")
        {
            bool hasCustomPos = (cfg.CustomOffsetX ?? 0) != 0 || (cfg.CustomOffsetY ?? 0) != 0;
            var resetPosBtn = Btn("Position zurücksetzen", () =>
            {
                cfg.CustomOffsetX = null;
                cfg.CustomOffsetY = null;
                Changed();
                RefreshPage("startmenu");
            });
            resetPosBtn.IsEnabled = hasCustomPos;
            layoutRows.Add(Row("Startmenü frei verschieben",
                "Ziehe das Startmenü einfach an der Kopfzeile oder einer freien Fläche an jede beliebige Stelle (Doppelklick auf Kopfzeile setzt zurück)",
                Toggle(cfg.AllowDragMove, v => cfg.AllowDragMove = v), "\uE7C2"));
            layoutRows.Add(Row("Eigene Position",
                hasCustomPos ? $"Verschoben um X: {cfg.CustomOffsetX ?? 0:+0;-0;0} px · Y: {cfg.CustomOffsetY ?? 0:+0;-0;0} px" : "Standard-Position aktiv",
                resetPosBtn));
        }
        p.Children.Add(Card(layoutRows.ToArray()));

        // ---- Optik & Hintergrund ----
        p.Children.Add(Section("Design & Hintergrund"));
        var bgColorInput = Input(cfg.BackgroundColor, v => { if (Theme.TryParse(v, out _)) cfg.BackgroundColor = v.Trim(); }, 130);
        var currentBackdrop = string.Equals(cfg.BackdropMode, "video", StringComparison.OrdinalIgnoreCase) ||
                              string.Equals(cfg.BackdropMode, "media", StringComparison.OrdinalIgnoreCase)
            ? "image"
            : cfg.BackdropMode;
        var designPresets = new WrapPanel { Margin = new Thickness(0, 6, 0, 4) };
        void AddDesignPreset(string label, Action apply, bool accent = false)
        {
            var b = Btn(label, () => { apply(); Changed(); RefreshPage("startmenu"); }, accent: accent);
            b.Padding = new Thickness(11, 6, 11, 6);
            b.FontSize = 12;
            b.Margin = new Thickness(0, 0, 8, 6);
            designPresets.Children.Add(b);
        }
        AddDesignPreset("Voller Fokus (Video / Bild)", () =>
        {
            cfg.BackdropMode = "image";
            cfg.BackgroundOpacity = 0.0;
            cfg.BackgroundImageOpacity = 1.0;
            cfg.BackgroundScrimOpacity = 0.0;
            cfg.CardOpacity = 0.0;
            cfg.CardBorderOpacity = 0.0;
            cfg.SearchOpacity = 0.08;
            cfg.ShowAccentGlow = false;
            cfg.OuterBorderVisible = false;
            cfg.AccentBorder = false;
            cfg.TextShadowEnabled = true;
        }, accent: cfg.BackgroundOpacity <= 0.01 && cfg.CardOpacity <= 0.01);
        AddDesignPreset("Klares Glas über Video / Bild", () =>
        {
            cfg.BackdropMode = "image";
            cfg.BackgroundOpacity = 0.08;
            cfg.BackgroundImageOpacity = 1.0;
            cfg.BackgroundScrimOpacity = 0.18;
            cfg.CardOpacity = 0.08;
            cfg.CardBorderOpacity = 0.14;
            cfg.SearchOpacity = 0.14;
            cfg.ShowAccentGlow = false;
            cfg.OuterBorderVisible = true;
            cfg.TextShadowEnabled = true;
        });
        AddDesignPreset("Dunkles Acryl (Standard)", () =>
        {
            cfg.BackdropMode = "acrylic";
            cfg.BackgroundOpacity = 0.80;
            cfg.BackgroundScrimOpacity = 0.38;
            cfg.CardOpacity = 0.09;
            cfg.CardBorderOpacity = 0.12;
            cfg.SearchOpacity = 0.14;
            cfg.ShowAccentGlow = true;
            cfg.OuterBorderVisible = true;
            cfg.TextShadowEnabled = false;
        });

        var designRows = new List<UIElement>
        {
            Row("Schnell-Presets (Look)", "Mit 1 Klick Farben/Karten komplett ausblenden für 100 % Fokus auf dein Video oder Bild", null, "\uE790", designPresets),
            Row("Hintergrund-Modus", "Acryl-Unschärfe, dunkles Glas, eigenes Bild oder Video oder deckende Farbe",
                Segmented([("acrylic", "Acryl"), ("glass", "Glas"), ("image", "Bild / Video"), ("solid", "Solid")],
                    currentBackdrop, v => cfg.BackdropMode = v, "startmenu"), "\uE790"),
            Row("Hintergrundfarbe", "Hex-Farbe (z. B. #140E1E, #0C0E14, #101824) – bei 0 % Deckkraft komplett aus", bgColorInput),
            Row("Farb-Deckkraft", "0 % = Farbe komplett aus (voller Fokus auf Bild/Video) · 100 % = vollständig deckend",
                SliderBox(0.0, 1.0, cfg.BackgroundOpacity, v => v <= 0.005 ? "Aus (0 %)" : $"{v * 100:0} %", v => cfg.BackgroundOpacity = Math.Round(v, 2), snap: 0.02)),
            Row("Karten-Hintergrund", "Deckkraft der App-, Schnellzugriff- & Mitteilungs-Karten (0 % = komplett durchsichtig)",
                SliderBox(0.0, 0.85, cfg.CardOpacity, v => v <= 0.005 ? "Aus (0 %)" : $"{v * 100:0} %", v => cfg.CardOpacity = Math.Round(v, 2), snap: 0.02)),
            Row("Karten-Rahmen", "Sichtbarkeit der dünnen Rahmen um die Karten (0 % = keine Rahmen)",
                SliderBox(0.0, 0.60, cfg.CardBorderOpacity, v => v <= 0.005 ? "Aus (0 %)" : $"{v * 100:0} %", v => cfg.CardBorderOpacity = Math.Round(v, 2), snap: 0.02)),
            Row("Suchfeld-Deckkraft", "Hintergrund des Suchfelds (0 % = komplett transparent)",
                SliderBox(0.0, 0.85, cfg.SearchOpacity, v => v <= 0.005 ? "Aus (0 %)" : $"{v * 100:0} %", v => cfg.SearchOpacity = Math.Round(v, 2), snap: 0.02)),
            Row("Text-Schatten", "Feiner Schatten unter Uhr & Überschriften – perfekt lesbar über hellen Videos/Bildern ohne Abdunklung",
                Toggle(cfg.TextShadowEnabled, v => cfg.TextShadowEnabled = v)),
            Row("Äußerer Menü-Rahmen", "Blendet den äußeren Rahmen um das gesamte Startmenü ein oder komplett aus",
                Toggle(cfg.OuterBorderVisible, v => cfg.OuterBorderVisible = v)),
            Row("Akzent-Leuchten", "Weiche Farb-Glows im Hintergrund des Startmenüs", Toggle(cfg.ShowAccentGlow, v => cfg.ShowAccentGlow = v)),
            Row("Akzent-Rahmen", "Leuchtender Rahmen in deiner Akzentfarbe um das Startmenü", Toggle(cfg.AccentBorder, v => cfg.AccentBorder = v)),
        };

        void UseLauncherMedia(string? file)
        {
            cfg.BackgroundImage = file;
            if (!string.IsNullOrWhiteSpace(file))
                cfg.BackdropMode = "image";
            Changed();
            RefreshPage("startmenu");
        }

        bool isMediaMode = currentBackdrop == "image";
        bool hasMediaFile = !string.IsNullOrWhiteSpace(cfg.BackgroundImage) && System.IO.File.Exists(cfg.BackgroundImage);
        bool mediaIsVideo = hasMediaFile && (WallpaperEngine.IsVideo(cfg.BackgroundImage!) ||
            System.IO.Path.GetExtension(cfg.BackgroundImage!).Equals(".webm", StringComparison.OrdinalIgnoreCase));

        designRows.Add(Row("Eigenes Bild oder Video",
            hasMediaFile
                ? $"Aktiv ({(mediaIsVideo ? "Video" : "Bild")}): {System.IO.Path.GetFileName(cfg.BackgroundImage)}"
                : "Wähle ein Bild (.png/.jpg/.webp) oder Video (.mp4/.webm/.mov) für dein Custom-Startmenü",
            Buttons(
                Btn("Bild / Video wählen …", () =>
                {
                    var d = new OpenFileDialog
                    {
                        Filter = "Bilder & Videos|*.mp4;*.m4v;*.wmv;*.mov;*.avi;*.mkv;*.webm;*.png;*.jpg;*.jpeg;*.webp;*.bmp;*.jfif|Bilder|*.png;*.jpg;*.jpeg;*.webp;*.bmp;*.jfif|Videos|*.mp4;*.m4v;*.wmv;*.mov;*.avi;*.mkv;*.webm|Alle Dateien|*.*"
                    };
                    if (d.ShowDialog(this) != true) return;
                    try { UseLauncherMedia(WallpaperEngine.Import(d.FileName)); }
                    catch { UseLauncherMedia(d.FileName); }
                }, accent: true),
                Btn("Entfernen", () =>
                {
                    cfg.BackgroundImage = null;
                    if (isMediaMode) cfg.BackdropMode = "acrylic";
                    Changed();
                    RefreshPage("startmenu");
                })), "\uEB9F"));

        if (isMediaMode || hasMediaFile)
        {
            // Schnellwahl aus der vorhandenen Wallpaper-Bibliothek (Bilder & Videos)
            var mediaLib = WallpaperEngine.Library()
                .Where(f => WallpaperEngine.IsImage(f) || WallpaperEngine.IsVideo(f) ||
                            System.IO.Path.GetExtension(f).Equals(".webm", StringComparison.OrdinalIgnoreCase))
                .ToArray();
            if (mediaLib.Length > 0 || hasMediaFile)
            {
                var gallery = new WrapPanel { Margin = new Thickness(0, 6, 0, 8) };
                if (hasMediaFile && !mediaLib.Any(f => string.Equals(f, cfg.BackgroundImage, StringComparison.OrdinalIgnoreCase)))
                    gallery.Children.Add(MediaTile(cfg.BackgroundImage, System.IO.Path.GetFileNameWithoutExtension(cfg.BackgroundImage!), true, UseLauncherMedia, allowDelete: false));
                foreach (var f in mediaLib.Take(24))
                    gallery.Children.Add(MediaTile(f, WallpaperEngine.GetDisplayName(f), string.Equals(f, cfg.BackgroundImage, StringComparison.OrdinalIgnoreCase), UseLauncherMedia, allowDelete: false));
                designRows.Add(gallery);
            }

            designRows.Add(Row("Medien-Sichtbarkeit", "Wie stark das Bild oder Video im Startmenü sichtbar ist",
                SliderBox(0.10, 1.0, cfg.BackgroundImageOpacity, v => $"{v * 100:0} %", v => cfg.BackgroundImageOpacity = v)));
            designRows.Add(Row("Abdunklung (Lesbarkeit)", "Dunkler Schleier über dem Bild/Video, damit App-Namen gut lesbar bleiben",
                SliderBox(0.0, 0.85, cfg.BackgroundScrimOpacity, v => $"{v * 100:0} %", v => cfg.BackgroundScrimOpacity = v)));
            designRows.Add(Row("Ausschnitt-Zoom", "Bild oder Video vergrößern, um den perfekten Ausschnitt zu wählen",
                SliderBox(1.0, 2.5, cfg.BackgroundMediaScale <= 0 ? 1.0 : cfg.BackgroundMediaScale, v => $"{v * 100:0} %", v => cfg.BackgroundMediaScale = Math.Round(v, 2), snap: 0.05)));
            designRows.Add(Row("Horizontal verschieben (X)", "Verschiebt das Bild oder Video nach links/rechts",
                SliderBox(-1.0, 1.0, cfg.BackgroundMediaOffsetX, v => $"{v * 100:+0;-0;0} %", v => cfg.BackgroundMediaOffsetX = Math.Round(v, 2), snap: 0.05)));
            designRows.Add(Row("Vertikal verschieben (Y)", "Verschiebt das Bild oder Video nach oben/unten",
                SliderBox(-1.0, 1.0, cfg.BackgroundMediaOffsetY, v => $"{v * 100:+0;-0;0} %", v => cfg.BackgroundMediaOffsetY = Math.Round(v, 2), snap: 0.05)));
            designRows.Add(Row("Ausschnitt zurücksetzen", "Setzt Zoom und Bild-/Video-Verschiebung auf Standard zurück",
                Btn("Zurücksetzen", () =>
                {
                    cfg.BackgroundMediaScale = 1.0;
                    cfg.BackgroundMediaOffsetX = 0;
                    cfg.BackgroundMediaOffsetY = 0;
                    Changed();
                    RefreshPage("startmenu");
                })));
            if (mediaIsVideo)
                designRows.Add(Row("Video stummschalten", "Startmenü-Video ohne Ton abspielen", Toggle(cfg.BackgroundVideoMuted, v => cfg.BackgroundVideoMuted = v), ""));
        }
        p.Children.Add(Card(designRows.ToArray()));

        // ---- Module & Inhalte ----
        p.Children.Add(Section("Inhalte & Module (einzeln ein-/ausschaltbar)"));
        p.Children.Add(Card(
            Row("Kopfzeile anzeigen", "Begrüßung, Datum und große Uhr", Toggle(cfg.ShowHeader, v => cfg.ShowHeader = v), "\uE8BD"),
            Row("Begrüßungstext", "Platzhalter: {greeting}, {user}, {pc}, {day}, {date}, {time}, {title}", Input(cfg.GreetingFormat, v => cfg.GreetingFormat = v, 280)),
            Row("Uhr in Kopfzeile", null, Toggle(cfg.ShowClock, v => cfg.ShowClock = v)),
            Row("Suchleiste anzeigen", "Durchsucht alle Apps sofort beim Tippen", Toggle(cfg.ShowSearch, v => cfg.ShowSearch = v), "\uE721"),
            Row("Live-Rechner in der Suche", "Tippe z. B. 128*4 → Ergebnis sofort kopierbar", Toggle(cfg.EnableCalculator, v => cfg.EnableCalculator = v)),
            Row("Websuche & Befehle", "Suche per „g …“, „yt …“ oder Schnellbefehle (lock, discord, rgb, cmd …)", Toggle(cfg.EnableWebSearch, v => cfg.EnableWebSearch = v)),
            Row("Schnellzugriff-Orte", "Ordner-Leiste (Desktop, Downloads, Dokumente, Einstellungen …)", Toggle(cfg.ShowQuickPlaces, v => cfg.ShowQuickPlaces = v), "\uE8B7"),
            Row("Angeheftete Apps anzeigen", "Eigene Favoriten-Apps oben im Startmenü", Toggle(cfg.ShowPinned, v => cfg.ShowPinned = v), "\uE718"),
            Row("Alle Apps anzeigen", "Durchsuchbare Liste aller installierten Programme & Store-Apps", Toggle(cfg.ShowAllApps, v => cfg.ShowAllApps = v), "\uE71D"),
            Row("Rechte Spalte anzeigen", "Schnellzugriff, CPU/RAM-Monitor und Mitteilungen", Toggle(cfg.ShowRightPanel, v => cfg.ShowRightPanel = v)),
            Row("↳ Schnellaktionen (DND, Discord, Wallpaper …)", null, Toggle(cfg.ShowQuickActions, v => cfg.ShowQuickActions = v)),
            Row("↳ Live System-Monitor (CPU & RAM)", null, Toggle(cfg.ShowSystemStats, v => cfg.ShowSystemStats = v)),
            Row("↳ Mitteilungszentrale", null, Toggle(cfg.ShowNotifications, v => cfg.ShowNotifications = v)),
            Row("Fußzeile anzeigen", "Benutzerprofil und Energie-Buttons unten", Toggle(cfg.ShowFooter, v => cfg.ShowFooter = v)),
            Row("↳ Benutzerprofil anzeigen", null, Toggle(cfg.ShowUserProfile, v => cfg.ShowUserProfile = v)),
            Row("↳ Sperren-Button", null, Toggle(cfg.ShowPowerLock, v => cfg.ShowPowerLock = v)),
            Row("↳ Abmelden-Button", null, Toggle(cfg.ShowPowerSignOut, v => cfg.ShowPowerSignOut = v)),
            Row("↳ Standby-Button", null, Toggle(cfg.ShowPowerSleep, v => cfg.ShowPowerSleep = v)),
            Row("↳ Neu-starten-Button", null, Toggle(cfg.ShowPowerRestart, v => cfg.ShowPowerRestart = v)),
            Row("↳ Herunterfahren-Button", null, Toggle(cfg.ShowPowerShutdown, v => cfg.ShowPowerShutdown = v)),
            Row("Rückfrage vor Neustart / Herunterfahren", null, Toggle(cfg.ConfirmPowerActions, v => cfg.ConfirmPowerActions = v)),
            Row("Bei Klick außerhalb schließen", null, Toggle(cfg.CloseOnOutsideClick, v => cfg.CloseOnOutsideClick = v))));

        // ---- Angeheftete Apps im Startmenü ----
        cfg.PinnedApps ??= s.DockItems.Select(d => new DockItem { Name = d.Name, Path = d.Path, Args = d.Args }).ToList();
        p.Children.Add(Section($"Angeheftete Startmenü-Apps ({cfg.PinnedApps.Count})"));
        var pinRows = new List<UIElement>
        {
            Row("Eigene Startmenü-Pins", "Unabhängig vom Dock – oder mit einem Klick vom Dock kopieren",
                Btn("Vom Dock übernehmen", () =>
                {
                    cfg.PinnedApps = s.DockItems.Select(d => new DockItem { Name = d.Name, Path = d.Path, Args = d.Args }).ToList();
                    Changed();
                    RefreshPage("startmenu");
                }), "\uE718")
        };
        for (int i = 0; i < cfg.PinnedApps.Count; i++)
        {
            var item = cfg.PinnedApps[i];
            int idx = i;
            var row = new DockPanel { Margin = new Thickness(0, 4, 0, 4) };
            var del = IconBtn("", "Entfernen", () => { cfg.PinnedApps.Remove(item); Changed(); RefreshPage("startmenu"); });
            var down = IconBtn("", "Nach hinten", () => { if (idx + 1 < cfg.PinnedApps.Count) { (cfg.PinnedApps[idx], cfg.PinnedApps[idx + 1]) = (cfg.PinnedApps[idx + 1], cfg.PinnedApps[idx]); Changed(); RefreshPage("startmenu"); } });
            var up = IconBtn("", "Nach vorne", () => { if (idx > 0) { (cfg.PinnedApps[idx], cfg.PinnedApps[idx - 1]) = (cfg.PinnedApps[idx - 1], cfg.PinnedApps[idx]); Changed(); RefreshPage("startmenu"); } });
            up.IsEnabled = idx > 0;
            down.IsEnabled = idx < cfg.PinnedApps.Count - 1;
            var right = new StackPanel { Orientation = Orientation.Horizontal, Children = { up, down, del } };
            DockPanel.SetDock(right, Dock.Right);
            row.Children.Add(right);
            var ic = DockWidget.DockIcon(item, 24);
            ic.Margin = new Thickness(0, 0, 10, 0);
            DockPanel.SetDock(ic, Dock.Left);
            row.Children.Add(ic);
            row.Children.Add(new TextBlock { Text = item.Name, Foreground = Brushes.White, FontSize = 13, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis });
            pinRows.Add(row);
        }
        p.Children.Add(Card(pinRows.ToArray()));
        p.Children.Add(AppPicker("Klicke auf eine App, um sie ans Custom-Startmenü anzuheften.", (name, target) =>
        {
            if (!cfg.PinnedApps.Any(x => string.Equals(x.Path, target, StringComparison.OrdinalIgnoreCase)))
            {
                cfg.PinnedApps.Add(new DockItem { Name = name, Path = target });
                Changed();
                RefreshPage("startmenu");
            }
        }));

        // ---- Schnellzugriff-Orte & Reset ----
        p.Children.Add(Section("Wartung"));
        p.Children.Add(Card(
            Row("Startmenü zurücksetzen", "Stellt alle Startmenü-Einstellungen auf die Standardwerte zurück",
                Btn("Auf Standard zurücksetzen", () =>
                {
                    s.Launcher = new LauncherSettings { QuickPlaces = LauncherSettings.DefaultQuickPlaces() };
                    s.WinKeyOpensLauncher = false;
                    Changed();
                    RefreshPage("startmenu");
                }), "")));

        return p;
    }
}
