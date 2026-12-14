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
    //  Anpassbare Windows-Suche (1:1 Windows-11-Such-Overlay mit eigenem Bild & Größe)
    // =====================================================================
    FrameworkElement SearchPage()
    {
        var s = Config.Current;
        var cfg = s.Search;
        var p = Page("Windows-Suche", "Ersetzt das Such-Overlay beim Klick ins Windows-Suchfeld der Taskleiste (und optional Win+S) – im vertrauten Windows-11-Aufbau mit eigenem Hintergrundbild, freier Größe und anpassbaren Details.");

        // ---- Aktivierung & Schnellstart ----
        p.Children.Add(Card(
            Row("Custom Windows-Suche aktivieren",
                "Öffnet beim Klick in das Windows-Suchfeld der Taskleiste diese anpassbare Such-Oberfläche statt der Standard-Suche",
                Toggle(cfg.Enabled, v => { cfg.Enabled = v; RefreshPage("search"); }), "\uE721"),
            Row("Auch über Win + S öffnen",
                "Fängt zusätzlich die Tastenkombination Win+S für deine Custom-Suche ab",
                Toggle(cfg.InterceptWinS, v => cfg.InterceptWinS = v), "\uE765"),
            Row("Direkt live testen & anpassen",
                "Öffnet das Such-Overlay direkt über der Taskleiste – Größe lässt sich auch an der oberen rechten Ecke ziehen",
                Buttons(
                    Btn("Live anpassen", () => { SaveNow(); App.Current.OpenSearchCustomizer(); }, accent: true),
                    Btn("Normal öffnen", () => { SaveNow(); App.Current.ToggleSearch(); })), "\uE790")));

        // ---- Größe & Position ----
        p.Children.Add(Section("Größe & Position"));
        bool hasCustomPos = (cfg.CustomOffsetX ?? 0) != 0 || (cfg.CustomOffsetY ?? 0) != 0;
        var resetPosBtn = Btn("Position zurücksetzen", () =>
        {
            cfg.CustomOffsetX = null;
            cfg.CustomOffsetY = null;
            Changed();
            RefreshPage("search");
        });
        resetPosBtn.IsEnabled = hasCustomPos;

        p.Children.Add(Card(
            Row("Ausrichtung", "Automatisch über dem Taskleisten-Suchfeld, mittig oder links über der Taskleiste",
                Segmented([("auto", "Über Suchfeld"), ("center", "Mitte"), ("left", "Links")],
                    (cfg.AlignMode ?? "auto").ToLowerInvariant(), v => cfg.AlignMode = v, "search"), "\uE8A9"),
            Row("Breite", "Standard: 780 px (wie Windows 11)",
                SliderBox(440, 1200, cfg.Width, v => $"{v:0} px", v => cfg.Width = Math.Round(v), snap: 10), "\uE740"),
            Row("Höhe", "Standard: 680 px",
                SliderBox(360, 920, cfg.Height, v => $"{v:0} px", v => cfg.Height = Math.Round(v), snap: 10)),
            Row("Eckenradius", "Abrundung der Ecken (Standard: 12 px)",
                SliderBox(0, 32, cfg.CornerRadius, v => $"{v:0} px", v => cfg.CornerRadius = Math.Round(v), snap: 2)),
            Row("Frei verschiebbar", "Suchfenster an freien Stellen ziehen (Doppelklick setzt Position zurück)",
                Toggle(cfg.AllowDragMove, v => cfg.AllowDragMove = v), "\uE7C2"),
            Row("Eigene Position",
                hasCustomPos ? $"Verschoben um X: {cfg.CustomOffsetX ?? 0:+0;-0;0} px · Y: {cfg.CustomOffsetY ?? 0:+0;-0;0} px" : "Standard-Position aktiv",
                resetPosBtn)));

        // ---- Hintergrundbild, Video & Optik ----
        p.Children.Add(Section("Hintergrundbild & Optik"));
        var bgColorInput = Input(cfg.BackgroundColor, v => { if (Theme.TryParse(v, out _)) cfg.BackgroundColor = v.Trim(); }, 130);
        var currentMode = string.Equals(cfg.BackdropMode, "video", StringComparison.OrdinalIgnoreCase) ||
                          string.Equals(cfg.BackdropMode, "media", StringComparison.OrdinalIgnoreCase)
            ? "image"
            : cfg.BackdropMode;
        bool hasMedia = !string.IsNullOrWhiteSpace(cfg.BackgroundImage) && System.IO.File.Exists(cfg.BackgroundImage);
        bool isVideo = hasMedia && WallpaperEngine.IsVideo(cfg.BackgroundImage!);

        void UseSearchMedia(string? file)
        {
            cfg.BackgroundImage = file;
            if (!string.IsNullOrWhiteSpace(file)) cfg.BackdropMode = "image";
            Changed();
            RefreshPage("search");
        }

        var lookRows = new List<UIElement>
        {
            Row("Hintergrund-Modus", "Standard-Dunkelglas (wie Windows 11), eigenes Bild/Video oder deckende Farbe",
                Segmented([("acrylic", "Acryl"), ("glass", "Glas"), ("image", "Bild / Video"), ("solid", "Deckend")],
                    currentMode, v => cfg.BackdropMode = v, "search"), "\uE790"),
            Row("Hintergrundfarbe", "Hex-Farbe (Standard: #202024 wie Windows 11)", bgColorInput),
            Row("Hintergrund-Deckkraft", "Wie stark die Hintergrundfarbe deckt",
                SliderBox(0.10, 1.0, cfg.BackgroundOpacity, v => $"{v * 100:0} %", v => cfg.BackgroundOpacity = Math.Round(v, 2), snap: 0.02)),
            Row("Äußerer Rahmen", "Feiner Rahmen um das Suchfenster", Toggle(cfg.OuterBorderVisible, v => cfg.OuterBorderVisible = v)),
            Row("Akzent-Rahmen", "Rahmen in deiner FancyEngine-Akzentfarbe", Toggle(cfg.AccentBorder, v => cfg.AccentBorder = v)),
            Row("Text-Schatten", "Verbessert die Lesbarkeit über hellen Hintergrundbildern", Toggle(cfg.TextShadowEnabled, v => cfg.TextShadowEnabled = v)),
            Row("Hintergrundbild oder Video",
                hasMedia ? $"Aktiv ({(isVideo ? "Video" : "Bild")}): {System.IO.Path.GetFileName(cfg.BackgroundImage)}" : "Füge ein eigenes Bild oder Video als Hintergrund ein",
                Buttons(
                    Btn("Bild / Video wählen …", () =>
                    {
                        var d = new OpenFileDialog
                        {
                            Filter = "Bilder & Videos|*.png;*.jpg;*.jpeg;*.webp;*.bmp;*.mp4;*.m4v;*.wmv;*.mov;*.webm|Bilder|*.png;*.jpg;*.jpeg;*.webp;*.bmp|Videos|*.mp4;*.m4v;*.wmv;*.mov;*.webm|Alle Dateien|*.*"
                        };
                        if (d.ShowDialog(this) != true) return;
                        try { UseSearchMedia(WallpaperEngine.Import(d.FileName)); }
                        catch { UseSearchMedia(d.FileName); }
                    }, accent: true),
                    Btn("Entfernen", () =>
                    {
                        cfg.BackgroundImage = null;
                        if (currentMode == "image") cfg.BackdropMode = "acrylic";
                        Changed();
                        RefreshPage("search");
                    })), "\uEB9F")
        };

        if (currentMode == "image" || hasMedia)
        {
            var mediaLib = WallpaperEngine.Library()
                .Where(f => WallpaperEngine.IsImage(f) || WallpaperEngine.IsVideo(f))
                .ToArray();
            if (mediaLib.Length > 0 || hasMedia)
            {
                var gallery = new WrapPanel { Margin = new Thickness(0, 6, 0, 8) };
                if (hasMedia && !mediaLib.Any(f => string.Equals(f, cfg.BackgroundImage, StringComparison.OrdinalIgnoreCase)))
                    gallery.Children.Add(MediaTile(cfg.BackgroundImage, System.IO.Path.GetFileNameWithoutExtension(cfg.BackgroundImage!), true, UseSearchMedia, allowDelete: false));
                foreach (var f in mediaLib.Take(16))
                    gallery.Children.Add(MediaTile(f, WallpaperEngine.GetDisplayName(f), string.Equals(f, cfg.BackgroundImage, StringComparison.OrdinalIgnoreCase), UseSearchMedia, allowDelete: false));
                lookRows.Add(gallery);
            }

            lookRows.Add(Row("Bild-Sichtbarkeit", "Wie stark das Hintergrundbild sichtbar ist",
                SliderBox(0.10, 1.0, cfg.BackgroundImageOpacity, v => $"{v * 100:0} %", v => cfg.BackgroundImageOpacity = Math.Round(v, 2), snap: 0.02)));
            lookRows.Add(Row("Abdunklung (Lesbarkeit)", "Dunkler Schleier über dem Bild, damit Einträge immer gut lesbar bleiben",
                SliderBox(0.0, 0.85, cfg.BackgroundScrimOpacity, v => $"{v * 100:0} %", v => cfg.BackgroundScrimOpacity = Math.Round(v, 2), snap: 0.02)));
            lookRows.Add(Row("Ausschnitt-Zoom", "Bild vergrößern, um den passenden Ausschnitt zu wählen",
                SliderBox(1.0, 2.5, cfg.BackgroundMediaScale <= 0 ? 1.0 : cfg.BackgroundMediaScale, v => $"{v * 100:0} %", v => cfg.BackgroundMediaScale = Math.Round(v, 2), snap: 0.05)));
            lookRows.Add(Row("Horizontal verschieben (X)", null,
                SliderBox(-1.0, 1.0, cfg.BackgroundMediaOffsetX, v => $"{v * 100:+0;-0;0} %", v => cfg.BackgroundMediaOffsetX = Math.Round(v, 2), snap: 0.05)));
            lookRows.Add(Row("Vertikal verschieben (Y)", null,
                SliderBox(-1.0, 1.0, cfg.BackgroundMediaOffsetY, v => $"{v * 100:+0;-0;0} %", v => cfg.BackgroundMediaOffsetY = Math.Round(v, 2), snap: 0.05)));
        }
        p.Children.Add(Card(lookRows.ToArray()));

        // ---- Verhalten & Inhalte ----
        p.Children.Add(Section("Inhalt & Verhalten"));
        p.Children.Add(Card(
            Row("Websuchmaschine", "Wird für Websuchen aus dem Suchfeld verwendet",
                Segmented([("bing", "Bing"), ("google", "Google"), ("duckduckgo", "DuckDuckGo")],
                    (cfg.SearchEngine ?? "bing").ToLowerInvariant(), v => cfg.SearchEngine = v, "search"), "\uE774"),
            Row("Zeitangaben anzeigen", "Zeigt rechts „Heute“, „1 Tag zuvor“ usw. bei aktuellen Suchen",
                Toggle(cfg.ShowRecentTimestamps, v => cfg.ShowRecentTimestamps = v)),
            Row("Websuche-Vorschlag anzeigen", "Bietet beim Tippen direkt eine Websuche an",
                Toggle(cfg.ShowWebSuggestions, v => cfg.ShowWebSuggestions = v)),
            Row("Live-Rechner", "Berechnet Rechenaufgaben (z. B. 128*4) direkt in der Suche",
                Toggle(cfg.EnableCalculator, v => cfg.EnableCalculator = v)),
            Row("Maximale Einträge in „Aktuelle Suchen“", null,
                SliderBox(6, 24, cfg.MaxRecentItems, v => $"{v:0}", v => cfg.MaxRecentItems = (int)Math.Round(v), snap: 1)),
            Row("Bei Klick außerhalb schließen", null,
                Toggle(cfg.CloseOnOutsideClick, v => cfg.CloseOnOutsideClick = v))));

        // ---- Wartung ----
        p.Children.Add(Section("Wartung"));
        p.Children.Add(Card(
            Row("Aktuelle Suchen leeren", $"Aktuell {cfg.RecentItems.Count} Einträge gespeichert",
                Btn("Verlauf leeren", () => { cfg.RecentItems.Clear(); Changed(); RefreshPage("search"); })),
            Row("Such-Einstellungen zurücksetzen", "Stellt Standardgröße, -optik und -verhalten wieder her",
                Btn("Zurücksetzen", () => { s.Search = new SearchSettings(); Changed(); RefreshPage("search"); }), "")));

        return p;
    }
}
