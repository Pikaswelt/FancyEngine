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
    FrameworkElement DesktopPage()
    {
        var p = Page("Desktop & Widgets", "Verwalte deine Desktop-Widgets auf einen Blick. Aktive Widgets kannst du unten direkt konfigurieren oder im Anordnen-Modus frei platzieren.");
        var s = Config.Current;

        p.Children.Add(Card(
            Row("Widgets frei anordnen", "Ziehen = verschieben · Ecke ziehen oder Mausrad = Größe ändern",
                Buttons(Btn(App.Current.EditMode ? "Fertig" : "Anordnen", () => { App.Current.SetEditMode(!App.Current.EditMode); ShowPage("desktop"); }, accent: true),
                        Btn("Positionen zurücksetzen", App.Current.ResetWidgetPositions)), ""),
            Row("Desktop-Vorlagen (Presets)", "Komplette Designs aus Widgets, Farbe, Schrift & Layout mit einem Klick wechseln",
                Btn("Vorlagen öffnen", () => ShowPage("presets")), ""),
            Row("Mehr Widgets & Layouts im Store", "Lade weitere Widgets (z. B. Spotify, Countdown, Discord, Community-Widgets) und fertige Layouts herunter",
                Btn("Store öffnen", () => ShowPage("store"), accent: true), "\uE719"),
            Row("Im Windows-Desktop verankern",
                $"Verankert Wallpaper & Widgets direkt auf der Windows-Desktop-Ebene. Status: {DesktopLayer.EmbedStatusText}",
                Toggle(s.EmbedInDesktop, v => { s.EmbedInDesktop = v; RefreshPage("desktop"); }), ""),
            Row("Taskleiste & Ausblenden", "Transparenz, Acryl und automatisches Ausblenden findest du gebündelt unter „Taskleiste“",
                Btn("Zur Taskleiste →", () => ShowPage("taskbar")), "")));

        // ---- Globale Widget-Farben (Standard für alle Widgets, pro Widget überschreibbar) ----
        p.Children.Add(Section("Widget-Farben (Standard für alle Widgets)"));
        p.Children.Add(Card(
            WidgetColorRow(
                "Schriftfarbe (Alle Widgets)",
                string.IsNullOrWhiteSpace(s.WidgetTextColor)
                    ? "Standard (Weiß) – kann unten pro Widget einzeln überschrieben werden"
                    : $"Aktiv für alle Widgets: {s.WidgetTextColor} (einzeln pro Widget überschreibbar)",
                s.WidgetTextColor,
                isBackground: false,
                v => { s.WidgetTextColor = v; Changed(); RefreshPage("desktop"); },
                glyph: "\uE8D2"),
            WidgetColorRow(
                "Hintergrundfarbe (Alle Widgets)",
                string.IsNullOrWhiteSpace(s.WidgetBackgroundColor)
                    ? "Standard-Glas – kann unten pro Widget einzeln überschrieben werden"
                    : $"Aktiv für alle Widgets: {s.WidgetBackgroundColor} (einzeln pro Widget überschreibbar)",
                s.WidgetBackgroundColor,
                isBackground: true,
                v => { s.WidgetBackgroundColor = v; Changed(); RefreshPage("desktop"); },
                glyph: "\uE790"),
            Row("Hintergrund-Deckkraft",
                "Transparenz für eigene Widget-Hintergrundfarben (0 % = transparent · 85 % = Glas · 100 % = voll deckend)",
                SliderBox(0.0, 1.0, s.WidgetBackgroundOpacity, v => v <= 0.005 ? "Aus (0 %)" : $"{v * 100:0} %", v => s.WidgetBackgroundOpacity = Math.Round(v, 2), snap: 0.05))));

        // ---- Kompakte Schnell-Übersicht aller verfügbaren Widgets (7 Standard + aus dem Store installierte) ----
        var availableWidgets = App.WidgetTypes;
        p.Children.Add(Section($"Widgets ein- & ausschalten ({availableWidgets.Length})"));
        var quickGrid = new System.Windows.Controls.Primitives.UniformGrid { Columns = 2, Margin = new Thickness(0, 6, 0, 8) };
        foreach (var (key, name, _) in availableWidgets)
        {
            var c = s.Widget(key);
            var glyph = WidgetGlyph(key);
            var pill = new Border
            {
                Margin = new Thickness(0, 0, 8, 8),
                Padding = new Thickness(12, 9, 12, 9),
                CornerRadius = new CornerRadius(11),
                Background = new SolidColorBrush(Color.FromArgb(c.Enabled ? (byte)0x20 : (byte)0x0E, 255, 255, 255)),
                BorderBrush = c.Enabled ? (Brush)Application.Current.Resources["AccentSoftBrush"] : new SolidColorBrush(Color.FromArgb(0x18, 255, 255, 255)),
                BorderThickness = new Thickness(1)
            };
            var row = new DockPanel();
            var toggle = Toggle(c.Enabled, v => { c.Enabled = v; RefreshPage("desktop"); });
            DockPanel.SetDock(toggle, Dock.Right);
            row.Children.Add(toggle);
            var ic = new TextBlock
            {
                Text = glyph, FontFamily = (FontFamily)FindResource("IconFont"), FontSize = 15,
                Foreground = c.Enabled ? (Brush)Application.Current.Resources["AccentBrush"] : Subtle,
                VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0)
            };
            DockPanel.SetDock(ic, Dock.Left);
            row.Children.Add(ic);
            row.Children.Add(new TextBlock
            {
                Text = name, FontSize = 13.5, FontWeight = c.Enabled ? FontWeights.SemiBold : FontWeights.Normal,
                Foreground = c.Enabled ? Brushes.White : Subtle, VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            pill.Child = row;
            quickGrid.Children.Add(pill);
        }
        p.Children.Add(Card(quickGrid));

        // ---- Detail-Einstellungen: Aktive Widgets direkt sichtbar, inaktive optional aufklappbar ----
        var activeWidgets = availableWidgets.Where(w => s.Widget(w.Key).Enabled).ToList();
        var inactiveWidgets = availableWidgets.Where(w => !s.Widget(w.Key).Enabled).ToList();

        if (activeWidgets.Count > 0)
        {
            p.Children.Add(Section($"Aktive Widgets konfigurieren ({activeWidgets.Count})"));
            foreach (var (key, name, _) in activeWidgets)
                p.Children.Add(BuildWidgetDetailCard(key, name));
        }

        if (inactiveWidgets.Count > 0)
        {
            p.Children.Add(Card(Row(
                $"Deaktivierte Widgets ({inactiveWidgets.Count})",
                _showInactiveWidgets ? "Alle deaktivierten Widgets werden unten angezeigt" : "Aufklappen, um deaktivierte Widgets vorzukonfigurieren",
                Btn(_showInactiveWidgets ? "Ausblenden" : "Anzeigen", () => { _showInactiveWidgets = !_showInactiveWidgets; RefreshPage("desktop"); }))));
            if (_showInactiveWidgets)
            {
                foreach (var (key, name, _) in inactiveWidgets)
                    p.Children.Add(BuildWidgetDetailCard(key, name));
            }
        }
        return p;
    }

    static string WidgetGlyph(string key) => key switch
    {
        "label" => "",
        "clock" => "",
        "calendar" => "",
        "visualizer" => "",
        "media" => "",
        "weather" => "\uE753",
        "system" => "\uE7F4",
        "countdown" => "\uE916",
        "discord" => "\uE8F2",
        "dock" => "",
        _ => StoreManager.GetInstalledWidget(key)?.Glyph ?? "\uE74C",
    };

    Border BuildWidgetDetailCard(string key, string name)
    {
        var s = Config.Current;
        var c = s.Widget(key);
        var glyph = WidgetGlyph(key);
        var storeInst = StoreCatalogRules.IsDefaultWidget(key) ? null : StoreManager.GetInstalledWidget(key);
        var desc = key switch
        {
            "label" => "Eigener Textzug auf dem Desktop",
            "clock" => "Wochentag, Uhrzeit und Datum",
            "calendar" => "Monatsübersicht mit dem heutigen Tag",
            "visualizer" => "Reagiert live auf den Sound deines PCs",
            "media" => "Song, Cover, Künstler und Steuerung",
            "weather" => "Aktuelles Wetter und Vorhersage",
            "system" => "CPU, Arbeitsspeicher und Akku",
            "countdown" => "Countdown bis zu einem Release-Datum",
            "discord" => "Direkter Zugriff auf Discord-Calls, DMs & Kanäle",
            "dock" => "Deine wichtigsten Apps als Dock",
            _ => storeInst?.Description ?? "Installiertes Store-Widget",
        };

        var rows = new List<UIElement>
        {
            Row(name, desc, Toggle(c.Enabled, v => { c.Enabled = v; RefreshPage("desktop"); }), glyph),
            Row("Größe", null, SliderBox(0.5, 2.5, c.Scale, v => $"{v * 100:0} %", v => c.Scale = v)),
            Row("Deckkraft", null, SliderBox(0.2, 1, c.Opacity, v => $"{v * 100:0} %", v => c.Opacity = v)),
            WidgetColorRow(
                key == "visualizer" ? "Wellenfarbe" : "Schriftfarbe",
                string.IsNullOrWhiteSpace(c.TextColor)
                    ? (string.IsNullOrWhiteSpace(s.WidgetTextColor)
                        ? (key == "visualizer" ? "Standard (Akzentfarbe)" : "Standard (Weiß)")
                        : $"Standard (übernimmt global: {s.WidgetTextColor})")
                    : $"Eigene Farbe: {c.TextColor}",
                c.TextColor,
                isBackground: false,
                v => { c.TextColor = v; Changed(); RefreshPage("desktop"); }),
            WidgetColorRow(
                "Hintergrundfarbe",
                string.IsNullOrWhiteSpace(c.BackgroundColor)
                    ? (string.IsNullOrWhiteSpace(s.WidgetBackgroundColor)
                        ? (key is "clock" or "visualizer" ? "Standard (ohne Hintergrund)" : "Standard-Glas")
                        : $"Standard (übernimmt global: {s.WidgetBackgroundColor})")
                    : $"Eigener Hintergrund: {c.BackgroundColor}",
                c.BackgroundColor,
                isBackground: true,
                v => { c.BackgroundColor = v; Changed(); RefreshPage("desktop"); }),
        };
        switch (key)
        {
            case "label":
                rows.Add(Row("Text", null, Input(s.LabelText, v => s.LabelText = v)));
                break;
            case "clock":
                rows.Add(Row("24-Stunden-Format", null, Toggle(s.Clock24h, v => s.Clock24h = v)));
                rows.Add(Row("Sekunden anzeigen", null, Toggle(s.ClockShowSeconds, v => s.ClockShowSeconds = v)));
                break;
            case "visualizer":
                rows.Add(Row("Bewegung im Leerlauf", "Sanfte Welle statt Stillstand, wenn keine Musik läuft", Toggle(s.VisualizerIdleMotion, v => s.VisualizerIdleMotion = v)));
                rows.Add(Row("Empfindlichkeit", "Leise Musik wird automatisch verstärkt – hier zusätzlich anpassen", SliderBox(0.3, 3, s.VisualizerSensitivity, v => $"{v:0.0}×", v => s.VisualizerSensitivity = v)));
                rows.Add(Row("Breite", null, SliderBox(150, 900, s.VisualizerWidth, v => $"{v:0} px", v => s.VisualizerWidth = v, snap: 10)));
                rows.Add(Row("Stil", "Fließend = weiche Wellen · Balken/Zacken = klassischer Spektrum-Stil", Segmented(
                    [("flow", "Fließend"), ("zigzag", "Zacken")], s.VisualizerStyle, v => s.VisualizerStyle = v, "desktop")));
                if (s.VisualizerStyle == "zigzag")
                    rows.Add(Row("Detailgrad", "Anzahl der Segmente", SliderBox(30, 240, s.VisualizerPoints, v => $"{v:0}", v => s.VisualizerPoints = (int)v, snap: 2)));
                break;
            case "media":
                rows.Add(Row("Nur Spotify", "Aus = auch andere Player (Browser, YouTube, …)", Toggle(s.MediaSpotifyOnly, v => s.MediaSpotifyOnly = v)));
                rows.Add(Row("In Song-Leiste spulen", "Per Klicken oder Ziehen auf der Fortschrittsleiste direkt im Song spulen", Toggle(s.MediaAllowSeek, v => s.MediaAllowSeek = v)));
                rows.Add(Row("Lautstärke-Regler im Widget", "Zeigt eine direkte Lautstärke-Leiste (inkl. Stumm & Mausrad) im Musik-Widget", Toggle(s.MediaShowVolumeBar, v => s.MediaShowVolumeBar = v)));
                rows.Add(Row("Ausblenden, wenn nichts läuft", null, Toggle(s.MediaHideWhenIdle, v => s.MediaHideWhenIdle = v)));
                break;
            case "countdown":
                rows.Add(Row("Titel", null, Input(s.CountdownTitle, v => s.CountdownTitle = v)));
                rows.Add(Row("Zieldatum", "Datum und Uhrzeit, z. B. 05.03.2027 18:00 (Uhrzeit optional)", CountdownDateInput()));
                rows.Add(Row("Hintergrundbild", string.IsNullOrEmpty(s.CountdownImage) ? "Kein Bild – nutzt deine Akzentfarbe" : System.IO.Path.GetFileName(s.CountdownImage),
                    Buttons(Btn("Bild wählen …", PickCountdownImage, accent: true),
                            Btn("Entfernen", () => { s.CountdownImage = null; Changed(); RefreshPage("desktop"); }))));
                break;
            case "weather":
                rows.Add(Row("Ort", s.WeatherPlace.Length > 0 ? $"Gefunden: {s.WeatherPlace}" : "Stadt eingeben und suchen (Open-Meteo)", WeatherSearch()));
                break;
            case "discord":
                rows.Add(Row("Breite", null, SliderBox(320, 960, s.DiscordWidth, v => $"{v:0} px", v => s.DiscordWidth = v, snap: 10)));
                rows.Add(Row("Höhe", null, SliderBox(340, 960, s.DiscordHeight, v => $"{v:0} px", v => s.DiscordHeight = v, snap: 10)));
                rows.Add(Row("Kompakt-Modus", "Fokus auf Nachrichten & Calls – blendet Seitenleisten aus", Toggle(s.DiscordCompactMode, v => s.DiscordCompactMode = v)));
                rows.Add(Row("Immer im Vordergrund", "Hält Discord über anderen Fenstern (praktisch bei Calls)", Toggle(s.DiscordAlwaysOnTop, v => s.DiscordAlwaysOnTop = v)));
                rows.Add(Row("Start-Kanal / URL", "Standard: https://discord.com/channels/@me (DMs)", Input(s.DiscordStartUrl, v => s.DiscordStartUrl = v.Trim(), 300)));
                rows.Add(DiscordQuickLinksEditor());
                break;
            case "dock":
            {
                rows.Add(Row("Start-Knopf anzeigen", "Öffnet das FancyEngine-Startmenü", Toggle(s.DockShowStart, v => s.DockShowStart = v)));
                rows.Add(Row("Systemwerkzeuge", "Suche, Fenster, Nutzungszeit und Kontrollzentrum", Toggle(s.DockShowTools, v => s.DockShowTools = v)));
            }
                rows.Add(Row("Apps im Dock", $"{s.DockItems.Count} Apps", Btn("Bearbeiten", () => ShowPage("dock"))));
                break;
        }
        if (storeInst != null)
        {
            rows.Add(Row("Store-Paket", $"Installiert aus dem FancyEngine Store (v{storeInst.Version} · {storeInst.Author})",
                Btn("Deinstallieren", () => { StoreManager.UninstallWidget(storeInst.Id); RefreshPage("desktop"); })));
        }
        return Card(rows.ToArray());
    }

    FrameworkElement PresetsPage()
    {
        var p = Page("Vorlagen & Presets", "Wechsle komplette Desktop-Designs (Widgets, Positionen, Akzentfarbe, Schrift & Taskleiste) mit einem Klick. Deine Apps, Wallpaper und PIN bleiben erhalten.");
        var s = Config.Current;

        var restoreBtn = Btn("Vorherigen Stand wiederherstellen", () =>
        {
            if (HomescreenPresets.RestoreSnapshot()) RefreshPage("presets");
        });
        restoreBtn.IsEnabled = HomescreenPresets.HasSnapshot;

        p.Children.Add(Card(
            Row("Eigenes Layout sichern",
                HomescreenPresets.HasSnapshot
                    ? "Dein vorheriges Layout ist gesichert – du kannst jederzeit alle Presets ausprobieren und zurückkehren."
                    : "Sichere dein aktuelles Layout, bevor du verschiedene Homescreens ausprobierst (passiert beim ersten Wechsel auch automatisch).",
                Buttons(
                    Btn("Jetzt sichern", () => { HomescreenPresets.SaveSnapshot(); RefreshPage("presets"); }),
                    restoreBtn), "")));

        var grid = new WrapPanel { Margin = new Thickness(0, 6, 0, 12) };
        foreach (var preset in HomescreenPresets.All)
            grid.Children.Add(PresetCard(preset, string.Equals(s.ActivePreset, preset.Id, StringComparison.OrdinalIgnoreCase)));

        p.Children.Add(grid);
        return p;
    }

    FrameworkElement PresetCard(HomescreenPreset preset, bool active)
    {
        Theme.TryParse(preset.Accent, out var accent);
        var accentBrush = Theme.Frozen(new SolidColorBrush(accent));
        var accentSoft = Theme.Frozen(new SolidColorBrush(Color.FromArgb(0x45, accent.R, accent.G, accent.B)));
        var accentGlow = Theme.Frozen(new LinearGradientBrush(
            Color.FromArgb(0x50, accent.R, accent.G, accent.B),
            Color.FromRgb(0x10, 0x10, 0x18), 45));

        // Mini-Desktop-Vorschau
        var preview = new Grid
        {
            Height = 132,
            ClipToBounds = true,
            Background = accentGlow
        };
        bool alpine = preset.Id == HomescreenPresets.Alpine;
        if (alpine && AppBackdrops.LoadBitmap(AppBackdrops.DefaultFileName, 540) is { } photo)
            preview.Background = new ImageBrush(photo) { Stretch = Stretch.UniformToFill };
        var widgets = new HashSet<string>(preset.EnabledWidgets);

        Border MiniBox(double w, double h, HorizontalAlignment ha, VerticalAlignment va, Thickness m, Brush? fill = null, double radius = 4) =>
            new()
            {
                Width = w, Height = h, HorizontalAlignment = ha, VerticalAlignment = va, Margin = m,
                CornerRadius = new CornerRadius(radius),
                Background = fill ?? new SolidColorBrush(Color.FromArgb(0x55, 0x12, 0x12, 0x1A)),
                BorderBrush = new SolidColorBrush(Color.FromArgb(0x35, 255, 255, 255)),
                BorderThickness = new Thickness(1)
            };

        if (widgets.Contains("label"))
            preview.Children.Add(new TextBlock
            {
                Text = preset.LabelText, FontSize = 7.5, FontWeight = FontWeights.SemiBold, Foreground = new SolidColorBrush(Color.FromArgb(0xCC, 255, 255, 255)),
                HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(10, 8, 0, 0)
            });
        if (widgets.Contains("clock"))
            preview.Children.Add(new TextBlock
            {
                Text = preset.ClockShowSeconds ? "22:30:15" : "22:30", FontSize = 20, FontWeight = FontWeights.Light, Foreground = Brushes.White,
                HorizontalAlignment = alpine ? HorizontalAlignment.Left : HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(12, 6, 12, 0)
            });
        if (widgets.Contains("calendar"))
            preview.Children.Add(MiniBox(54, 42, HorizontalAlignment.Left, VerticalAlignment.Top, new Thickness(10, 24, 0, 0)));
        if (widgets.Contains("system"))
            preview.Children.Add(MiniBox(54, 24, HorizontalAlignment.Left, VerticalAlignment.Bottom, new Thickness(10, 0, 0, 22)));
        if (widgets.Contains("media"))
            preview.Children.Add(MiniBox(68, 28, HorizontalAlignment.Right, VerticalAlignment.Center, new Thickness(0, 8, 10, 0), accentSoft));
        if (widgets.Contains("countdown"))
            preview.Children.Add(MiniBox(64, 26, HorizontalAlignment.Right, VerticalAlignment.Bottom, new Thickness(0, 0, 10, 22)));
        if (widgets.Contains("visualizer"))
            preview.Children.Add(new Border
            {
                Width = 96, Height = 3, CornerRadius = new CornerRadius(1.5), Background = accentBrush,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(0, 0, 0, widgets.Contains("dock") ? 28 : 16)
            });
        if (widgets.Contains("dock"))
            preview.Children.Add(MiniBox(92, 14, HorizontalAlignment.Center, VerticalAlignment.Bottom, new Thickness(0, 0, 0, preset.TaskbarHideOnDesktop ? 8 : 14), radius: 6));
        if (!preset.TaskbarHideOnDesktop)
            preview.Children.Add(new Border
            {
                Height = 8, VerticalAlignment = VerticalAlignment.Bottom,
                Background = new SolidColorBrush(Color.FromArgb(0xB0, 0x10, 0x10, 0x16))
            });

        var previewFrame = new Border
        {
            CornerRadius = new CornerRadius(10),
            ClipToBounds = true,
            BorderThickness = new Thickness(1),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x28, 255, 255, 255)),
            Child = preview
        };

        var titleRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 12, 0, 4) };
        titleRow.Children.Add(new Ellipse { Width = 10, Height = 10, Fill = accentBrush, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) });
        titleRow.Children.Add(new TextBlock { Text = preset.Name, FontSize = 15, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White, VerticalAlignment = VerticalAlignment.Center });
        if (active)
        {
            titleRow.Children.Add(new Border
            {
                CornerRadius = new CornerRadius(6), Padding = new Thickness(7, 2, 7, 2), Margin = new Thickness(8, 0, 0, 0),
                Background = new SolidColorBrush(Color.FromArgb(0x38, 0x30, 0xD1, 0x58)),
                Child = new TextBlock { Text = "AKTIV", FontSize = 10, FontWeight = FontWeights.Bold, Foreground = new SolidColorBrush(Color.FromRgb(0x63, 0xE6, 0x8C)) }
            });
        }

        var meta = new TextBlock
        {
            Text = $"{preset.Font}  ·  {(preset.TaskbarHideOnDesktop ? "Taskleiste ausblenden" : "Taskleiste sichtbar")}",
            FontSize = 11.5, Foreground = Subtle, Margin = new Thickness(0, 0, 0, 6)
        };
        var desc = new TextBlock
        {
            Text = preset.Description, FontSize = 12.5, Foreground = Subtle, TextWrapping = TextWrapping.Wrap,
            MinHeight = 46, Margin = new Thickness(0, 0, 0, 12)
        };

        var applyBtn = Btn(active ? "Erneut anwenden" : "Anwenden", () =>
        {
            HomescreenPresets.Apply(preset);
            RefreshPage("presets");
        }, accent: !active);
        applyBtn.HorizontalAlignment = HorizontalAlignment.Right;

        var card = new Border
        {
            Width = 340,
            Margin = new Thickness(0, 0, 14, 14),
            Padding = new Thickness(14),
            CornerRadius = new CornerRadius(15),
            Background = CardFill,
            BorderThickness = new Thickness(active ? 1.5 : 1),
            BorderBrush = active ? accentBrush : CardEdge,
            Child = new StackPanel { Children = { previewFrame, titleRow, meta, desc, applyBtn } }
        };
        return card;
    }

    FrameworkElement DockPage()
    {
        var p = Page("Dock", "Welche Apps im Dock erscheinen und in welcher Reihenfolge. Rechtsklick auf ein Dock-Symbol löst es ebenfalls.");
        var items = Config.Current.DockItems;

        var rows = new List<UIElement>();
        if (items.Count == 0)
            rows.Add(Row("Noch keine Apps", "Füge unten Apps hinzu.", null));
        for (int i = 0; i < items.Count; i++)
        {
            var item = items[i];
            int index = i;
            var name = new TextBox { Text = item.Name, Width = 240, HorizontalAlignment = HorizontalAlignment.Left };
            name.TextChanged += (_, _) => { item.Name = name.Text; Changed(); };
            var up = IconBtn("", "Nach links", () => Move(index, -1));
            var down = IconBtn("", "Nach rechts", () => Move(index, +1));
            var del = IconBtn("", "Entfernen", () => { items.Remove(item); Changed(); ShowPage("dock"); });
            up.IsEnabled = i > 0;
            down.IsEnabled = i < items.Count - 1;

            var g = new Grid { Margin = new Thickness(0, 8, 0, 8) };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.ColumnDefinitions.Add(new ColumnDefinition());
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var icon = DockWidget.DockIcon(item, 30);
            icon.Margin = new Thickness(0, 0, 14, 0);
            g.Children.Add(icon);
            var mid = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            mid.Children.Add(name);
            mid.Children.Add(new TextBlock { Text = item.Path, FontSize = 11, Foreground = Subtle, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(2, 4, 0, 0) });
            Grid.SetColumn(mid, 1);
            g.Children.Add(mid);
            var btns = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0), Children = { up, down, del } };
            Grid.SetColumn(btns, 2);
            g.Children.Add(btns);
            rows.Add(g);
        }
        p.Children.Add(Card(rows.ToArray()));

        p.Children.Add(Section("App hinzufügen"));
        p.Children.Add(AppPicker("Klicke auf eine App, um sie ans Dock zu heften.", App.Current.PinToDock));
        return p;

        void Move(int i, int dir)
        {
            int j = i + dir;
            if (j < 0 || j >= items.Count) return;
            (items[i], items[j]) = (items[j], items[i]);
            Changed();
            RefreshPage("dock");
        }
    }

    FrameworkElement DiscordQuickLinksEditor()
    {
        var s = Config.Current;
        var sp = new StackPanel { Margin = new Thickness(0, 6, 0, 8) };
        sp.Children.Add(new TextBlock
        {
            Text = "Schnell-Call & Kanal-Favoriten (auch direkt im Widget über „+ Pin“ anheftbar)",
            FontSize = 12, Foreground = Subtle, Margin = new Thickness(0, 0, 0, 6)
        });

        foreach (var q in s.DiscordQuickLinks.ToList())
        {
            var row = new DockPanel { Margin = new Thickness(0, 3, 0, 3) };
            var del = IconBtn("", "Entfernen", () =>
            {
                s.DiscordQuickLinks.Remove(q);
                Changed();
                RefreshPage("desktop");
            });
            DockPanel.SetDock(del, Dock.Right);
            row.Children.Add(del);
            row.Children.Add(new TextBlock
            {
                Text = $"{(q.IsVoice ? "🎙️ " : "💬 ")}{q.Name}  ·  {q.Url}",
                Foreground = Brushes.White, FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center
            });
            sp.Children.Add(row);
        }

        var nameBox = new TextBox { Width = 140, ToolTip = "Name (z. B. Gaming Talk)" };
        var urlBox = new TextBox { Width = 240, Margin = new Thickness(6, 0, 6, 0), ToolTip = "https://discord.com/channels/SERVER_ID/KANAL_ID" };
        var voiceCb = new CheckBox { Content = "Call", Margin = new Thickness(4, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
        var addBtn = Btn("+ Hinzufügen", () =>
        {
            var u = urlBox.Text.Trim();
            if (!u.StartsWith("https://discord.com/", StringComparison.OrdinalIgnoreCase)) return;
            var n = string.IsNullOrWhiteSpace(nameBox.Text) ? "Discord Kanal" : nameBox.Text.Trim();
            s.DiscordQuickLinks.Add(new DiscordQuickLink { Name = n, Url = u, IsVoice = voiceCb.IsChecked == true });
            Changed();
            RefreshPage("desktop");
        });
        addBtn.Padding = new Thickness(12, 6, 12, 6);
        var addRow = new WrapPanel { Margin = new Thickness(0, 6, 0, 0), Children = { nameBox, urlBox, voiceCb, addBtn } };
        sp.Children.Add(addRow);
        return sp;
    }

    FrameworkElement WidgetColorRow(string title, string desc, string? currentHex, bool isBackground, Action<string?> onPick, string? glyph = null)
    {
        string[] palette = isBackground
            ? ["transparent", "#141220", "#000000", "#0D1B2A", "#221238", "#0E241C", "#2B1018", "#2B2E3B", "#ECEFF4", "#FFFFFF"]
            : ["#FFFFFF", "#E2F4FF", "#38C6F4", "#FFD60A", "#FF9F0A", "#FF453A", "#FF6FAE", "#BF5AF2", "#30D158", "#181822"];

        bool hasCustom = !string.IsNullOrWhiteSpace(currentHex);
        bool isTransparent = isBackground && string.Equals(currentHex?.Trim(), "transparent", StringComparison.OrdinalIgnoreCase);

        // Rechte Aktionsleiste: Vorschau + nativer Farbwähler + Standard-Reset
        var preview = new Border
        {
            Width = 22, Height = 22, CornerRadius = new CornerRadius(11),
            Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center,
            BorderThickness = new Thickness(1),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x55, 255, 255, 255)),
            ToolTip = hasCustom ? currentHex : "Standard"
        };
        if (isTransparent)
        {
            preview.Background = new SolidColorBrush(Color.FromArgb(0x20, 255, 255, 255));
            preview.Child = new Line { X1 = 3, Y1 = 17, X2 = 17, Y2 = 3, Stroke = new SolidColorBrush(Color.FromRgb(0xFF, 0x5A, 0x5F)), StrokeThickness = 2 };
        }
        else if (hasCustom && Theme.TryParse(currentHex!, out var parsedCol))
        {
            preview.Background = Theme.Frozen(new SolidColorBrush(parsedCol));
        }
        else
        {
            preview.Background = new SolidColorBrush(Color.FromArgb(0x18, 255, 255, 255));
            preview.Child = new TextBlock { Text = "–", FontSize = 11, Foreground = Subtle, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        }

        var pickBtn = Btn("Farbwähler …", () =>
        {
            using var dlg = new System.Windows.Forms.ColorDialog { FullOpen = true };
            if (hasCustom && !isTransparent && Theme.TryParse(currentHex!, out var cur))
                dlg.Color = System.Drawing.Color.FromArgb(cur.R, cur.G, cur.B);
            if (dlg.ShowDialog() == System.Windows.Forms.DialogResult.OK)
                onPick($"#{dlg.Color.R:X2}{dlg.Color.G:X2}{dlg.Color.B:X2}");
        });
        pickBtn.Padding = new Thickness(10, 5, 10, 5);
        pickBtn.FontSize = 12;

        var resetBtn = Btn("Standard", () => onPick(null));
        resetBtn.Padding = new Thickness(10, 5, 10, 5);
        resetBtn.FontSize = 12;
        resetBtn.Margin = new Thickness(6, 0, 0, 0);
        resetBtn.IsEnabled = hasCustom;
        resetBtn.Opacity = hasCustom ? 1.0 : 0.45;

        var rightBar = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { preview, pickBtn, resetBtn }
        };

        // Schnell-Swatches + Hex-Eingabe direkt darunter
        var swatches = new WrapPanel { Margin = new Thickness(0, 8, 0, 2), VerticalAlignment = VerticalAlignment.Center };
        foreach (var entry in palette)
        {
            bool entryTrans = entry == "transparent";
            bool sel = hasCustom && string.Equals(currentHex!.Trim(), entry, StringComparison.OrdinalIgnoreCase);
            Border dot;
            if (entryTrans)
            {
                dot = new Border
                {
                    Width = 22, Height = 22, CornerRadius = new CornerRadius(11), Margin = new Thickness(0, 2, 6, 2),
                    Background = new SolidColorBrush(Color.FromArgb(0x22, 255, 255, 255)),
                    Cursor = Cursors.Hand, ToolTip = "Transparent (kein Hintergrund)",
                    BorderThickness = new Thickness(sel ? 2.2 : 1),
                    BorderBrush = sel ? (Brush)Application.Current.Resources["AccentBrush"] : new SolidColorBrush(Color.FromArgb(0x55, 255, 255, 255)),
                    Child = new Line { X1 = 4, Y1 = 16, X2 = 16, Y2 = 4, Stroke = new SolidColorBrush(Color.FromRgb(0xFF, 0x5A, 0x5F)), StrokeThickness = 2 }
                };
            }
            else
            {
                Theme.TryParse(entry, out var col);
                dot = new Border
                {
                    Width = 22, Height = 22, CornerRadius = new CornerRadius(11), Margin = new Thickness(0, 2, 6, 2),
                    Background = Theme.Frozen(new SolidColorBrush(col)),
                    Cursor = Cursors.Hand, ToolTip = entry,
                    BorderThickness = new Thickness(sel ? 2.2 : 1),
                    BorderBrush = sel
                        ? (Brush)Application.Current.Resources["AccentBrush"]
                        : new SolidColorBrush(Color.FromArgb(0x55, 255, 255, 255))
                };
            }
            var captured = entry;
            dot.MouseLeftButtonUp += (_, _) => onPick(captured);
            swatches.Children.Add(dot);
        }

        var hexBox = new TextBox
        {
            Text = currentHex ?? "",
            Width = 98,
            FontSize = 12,
            Padding = new Thickness(7, 4, 7, 4),
            Margin = new Thickness(4, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            ToolTip = isBackground
                ? "Hex-Farbe (z. B. #141220, #80000000, transparent) oder leer = Standard"
                : "Hex-Farbe (z. B. #FFFFFF, #38C6F4) oder leer = Standard"
        };
        void CommitHex()
        {
            var raw = hexBox.Text.Trim();
            if (raw.Length == 0)
            {
                if (hasCustom) onPick(null);
                return;
            }
            if (isBackground && raw.Equals("transparent", StringComparison.OrdinalIgnoreCase))
            {
                if (!isTransparent) onPick("transparent");
                return;
            }
            if (Theme.TryParse(raw, out _) && !string.Equals(raw, currentHex?.Trim(), StringComparison.OrdinalIgnoreCase))
                onPick(raw);
        }
        hexBox.LostFocus += (_, _) => CommitHex();
        hexBox.KeyDown += (_, e) => { if (e.Key == Key.Enter) CommitHex(); };
        swatches.Children.Add(hexBox);

        return Row(title, desc, rightBar, glyph, swatches);
    }
}
