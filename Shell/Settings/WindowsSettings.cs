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
    //  Fenster & Effekte (Titelleisten, Wobbly Windows, Alt+Ziehen, Einblendanimation)
    // =====================================================================
    FrameworkElement WindowsPage()
    {
        var p = Page("Fenster & Effekte", "Steuere das Aussehen, die Physik und das Verhalten aller Windows-Fenster übersichtlich an einem Ort.");
        var s = Config.Current;

        // ---- 1) Wobbly Windows (Fenster-Physik) ----
        p.Children.Add(Section("Wobbly Windows (Fenster-Physik)"));
        p.Children.Add(Card(
            Row("Wobbly Windows aktivieren",
                "Verleiht Fenstern beim Verschieben elastische Feder-Physik (Größenänderung an Rändern bleibt jederzeit unangetastet)",
                Toggle(s.WobblyWindowsEnabled, v => s.WobblyWindowsEnabled = v), "\uE790"),
            Row("Physik-Stil",
                "Wobbly = klassischer elastischer Effekt · Sanft = geschmeidiges Nachgleiten · Extra-Weich = starkes Jelly-Federn",
                Segmented([("wobbly", "Wobbly"), ("smooth", "Sanft (Smooth)"), ("jelly", "Extra-Weich (Jelly)")],
                    (s.WobblyStyle ?? "wobbly").ToLowerInvariant(), v => s.WobblyStyle = v, "windows"), "\uEC4A"),
            Row("Effekt-Stärke", "Wie stark Fenster beim Verschieben nachfedern",
                SliderBox(0.3, 2.0, s.WobblyStrength <= 0 ? 1.0 : s.WobblyStrength, v => $"{v * 100:0} %", v => s.WobblyStrength = Math.Round(v, 2), snap: 0.1), "\uE945")));

        // ---- 2) Fenster überall greifen (Alt + Ziehen) ----
        p.Children.Add(Section("Fenster überall greifen (Alt + Ziehen)"));
        p.Children.Add(Card(
            Row("Fenster überall greifen aktivieren",
                "Halte-Taste + Linksklick überall im Fenster = verschieben (inkl. automatischem Ent-Maximieren)",
                Toggle(s.LinuxDragEnabled, v => s.LinuxDragEnabled = v), "\uE7C2"),
            Row("Halte-Taste", "Welche Taste beim Ziehen gedrückt gehalten wird (Strg+Alt kollidiert nicht mit Spielen/Blender)",
                Segmented([("alt", "Alt"), ("ctrl-alt", "Strg + Alt"), ("win", "Win")],
                    (s.LinuxDragModifier ?? "alt").ToLowerInvariant(), v => s.LinuxDragModifier = v, "windows"), "\uE765"),
            Row("Größe ändern per Rechtsklick",
                "Halte-Taste + Rechtsklick ziehen ändert sofort die Fenstergröße an der nächsten Kante oder Ecke",
                Toggle(s.LinuxDragRightResize, v => s.LinuxDragRightResize = v), "\uE740"),
            Row("Transparenz beim Ziehen",
                "Macht Fenster während des Ziehens leicht durchsichtig (100 % = aus)",
                SliderBox(0.55, 1.0, s.LinuxDragOpacity <= 0 ? 0.85 : s.LinuxDragOpacity, v => v >= 0.99 ? "Aus" : $"{v * 100:0} %", v => s.LinuxDragOpacity = Math.Round(v, 2), snap: 0.05), "\uE706"),
            Row("Vollbild-Spiele schützen",
                "Ignoriert rahmenlose Vollbild-Spiele und Vollbild-Videos",
                Toggle(s.LinuxDragIgnoreFullscreen, v => s.LinuxDragIgnoreFullscreen = v), "\uE7FC")));

        // ---- 3) Titelleisten & Tab-Leisten ----
        p.Children.Add(Section("Titelleisten & Tab-Leisten"));
        var barColor = Input(s.TitlebarColor, v => { if (Theme.TryParse(v, out _)) s.TitlebarColor = v.Trim(); }, 140);
        string[] barSwatches = ["#17171D", "#000000", "#1E1633", "#111C24", "#38C6F4", "#0A84FF", "#7C5CFF", "#BF5AF2", "#FF375F", "#FF7A45", "#30D158"];
        var barSwatchPanel = new WrapPanel { Margin = new Thickness(0, 4, 0, 10) };
        foreach (var bc in barSwatches)
        {
            Theme.TryParse(bc, out var bcol);
            bool bsel = string.Equals(bc, s.TitlebarColor, StringComparison.OrdinalIgnoreCase);
            var dot = new Grid { Width = 34, Height = 34, Margin = new Thickness(0, 0, 8, 8), Cursor = Cursors.Hand, ToolTip = bc };
            dot.Children.Add(new Ellipse { Stroke = bsel ? Brushes.White : new SolidColorBrush(Color.FromArgb(0x33, 255, 255, 255)), StrokeThickness = bsel ? 2 : 1 });
            dot.Children.Add(new Ellipse { Margin = new Thickness(4), Fill = new SolidColorBrush(bcol) });
            var capturedBc = bc;
            dot.MouseLeftButtonUp += (_, _) => { s.TitlebarColor = capturedBc; Changed(); RefreshPage("windows"); };
            barSwatchPanel.Children.Add(dot);
        }
        p.Children.Add(Card(
            Row("Titelleisten einfärben",
                "Färbt die obere Leiste aller Programmfenster sowie Browser- und Explorer-Tab-Leisten ein",
                Toggle(s.TitlebarEnabled, v => s.TitlebarEnabled = v), ""),
            barSwatchPanel,
            Row("Titelleisten-Farbe", "Hex-Wert, z. B. #7C5CFF, #38C6F4 oder #17171D",
                Buttons(barColor, Btn("Akzentfarbe", () => { s.TitlebarColor = s.Accent; Changed(); RefreshPage("windows"); }))),
            Row("Auch Browser- & Explorer-Tab-Leisten färben",
                "Synchronisiert die Farbe mit dem Windows-Titelleisten-Akzent (wird beim Beenden zurückgesetzt)",
                Toggle(s.TitlebarSyncWindowsAccent, v => s.TitlebarSyncWindowsAccent = v)),
            Row("Akzent-Rahmen am aktiven Fenster", "Feiner Rahmen in deiner Akzentfarbe um das gerade aktive Fenster", Toggle(s.TitlebarAccentBorder, v => s.TitlebarAccentBorder = v))));

        // ---- 4) Fenster-Einblendanimation ----
        p.Children.Add(Section("Fenster-Einblendanimation"));
        p.Children.Add(Card(
            Row("Für FancyEngine-Fenster",
                "Animiert FancyEngine-Fenster (Einstellungen, Hinweise) beim Öffnen und Wiederherstellen",
                Toggle(s.WindowSwipeOwnEnabled, v => s.WindowSwipeOwnEnabled = v), "\uE73E"),
            Row("Für alle Windows-Programme",
                "Animiert zusätzlich externe Fenster (Explorer, Browser, Discord usw.) beim Öffnen und Wiederherstellen",
                Toggle(s.WindowSwipeExternalEnabled, v => s.WindowSwipeExternalEnabled = v), "\uE737"),
            Row("Maximierte & Vollbild-Fenster einbeziehen", null,
                Toggle(s.WindowSwipeIncludeFullscreen, v => s.WindowSwipeIncludeFullscreen = v), "\uE740"),
            Row("Bild-in-Bild-Fenster (PiP) einbeziehen", null,
                Toggle(s.WindowSwipeIncludePip, v => s.WindowSwipeIncludePip = v), "\uE8A7"),
            Row("Einblend-Richtung", "Aus welcher Seite Fenster hereingleiten",
                Segmented([("left", "Links"), ("right", "Rechts"), ("top", "Oben"), ("bottom", "Unten"), ("random", "Zufall")],
                    (s.WindowSwipeDirection ?? "left").ToLowerInvariant(), v => s.WindowSwipeDirection = v, "windows"), "\uE72A"),
            Row("Animationsdauer", "120 ms = sehr schnell · 1500 ms = langsam",
                SliderBox(120, 1500, s.WindowSwipeDurationMs, v => $"{v:0} ms", v => s.WindowSwipeDurationMs = Math.Round(v), snap: 20), "\uEC4A"),
            Row("Bewegungsweite", "Startversatz in Prozent der Bildschirmgröße",
                SliderBox(10, 100, s.WindowSwipeDistancePercent, v => $"{v:0} %", v => s.WindowSwipeDistancePercent = Math.Round(v), snap: 5), "\uE76F"),
            Row("Bewegungskurve", "Verlauf der Animation",
                Segmented([("smooth", "Sanft"), ("snappy", "Knackig"), ("bounce", "Federnd"), ("linear", "Linear")],
                    (s.WindowSwipeEasing ?? "smooth").ToLowerInvariant(), v => s.WindowSwipeEasing = v, "windows"), "\uE945"),
            Row("Sanft einblenden (Fade)", "Zusätzliches Einblenden der Deckkraft bei FancyEngine-Fenstern",
                Toggle(s.WindowSwipeFade, v => s.WindowSwipeFade = v), "\uE706"),
            Row("Vorschau", "Testet die aktuellen Animations-Einstellungen sofort an diesem Fenster",
                Btn("Jetzt testen", () => { SaveNow(); PlaySlideIn(centerOnWorkArea: false); }, accent: true), "\uE768")));

        return p;
    }

    FrameworkElement CursorPage()
    {
        var p = Page("Mauszeiger",
            "Systemweiter Custom-Mauszeiger – wähle einen der eingebauten Stile oder lade eigene .cur-, .ani-, .png- oder .ico-Dateien. Beim Deaktivieren oder Beenden stellt FancyEngine den Windows-Standard wieder her.");
        var s = Config.Current;
        string style = (s.CustomCursorStyle ?? "neon-arrow").ToLowerInvariant();

        // ---- Live-Vorschau (Dunkel + Hell + optional Hand-Cursor) ----
        var prevDarkImg = new Image { Width = 44, Height = 44, Stretch = Stretch.Uniform };
        var prevLightImg = new Image { Width = 44, Height = 44, Stretch = Stretch.Uniform };
        var prevHandImg = new Image { Width = 44, Height = 44, Stretch = Stretch.Uniform };
        RenderOptions.SetBitmapScalingMode(prevDarkImg, BitmapScalingMode.HighQuality);
        RenderOptions.SetBitmapScalingMode(prevLightImg, BitmapScalingMode.HighQuality);
        RenderOptions.SetBitmapScalingMode(prevHandImg, BitmapScalingMode.HighQuality);

        void UpdatePreview()
        {
            int pvSize = Math.Clamp(s.CustomCursorSize, 24, 64);
            var normalSrc = CursorEngine.RenderPreview(s, hand: false, previewSize: pvSize);
            prevDarkImg.Source = normalSrc;
            prevLightImg.Source = normalSrc;
            prevHandImg.Source = CursorEngine.RenderPreview(s, hand: true, previewSize: pvSize) ?? normalSrc;
            prevDarkImg.Width = prevDarkImg.Height = pvSize;
            prevLightImg.Width = prevLightImg.Height = pvSize;
            prevHandImg.Width = prevHandImg.Height = pvSize;
        }
        UpdatePreview();

        Border PreviewBox(string label, Brush bg, Brush fg, Image img)
        {
            var g = new Grid();
            g.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            img.HorizontalAlignment = HorizontalAlignment.Center;
            img.VerticalAlignment = VerticalAlignment.Center;
            g.Children.Add(img);
            var lbl = new TextBlock
            {
                Text = label, FontSize = 10, Foreground = fg,
                HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, 5)
            };
            Grid.SetRow(lbl, 1);
            g.Children.Add(lbl);
            return new Border
            {
                Width = 108, Height = 88, CornerRadius = new CornerRadius(11), Margin = new Thickness(0, 0, 10, 0),
                Background = bg, BorderBrush = new SolidColorBrush(Color.FromArgb(0x28, 255, 255, 255)), BorderThickness = new Thickness(1),
                Child = g
            };
        }

        var previewStrip = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Margin = new Thickness(0, 8, 0, 4),
            Children =
            {
                PreviewBox("Dunkel", new SolidColorBrush(Color.FromRgb(0x10, 0x10, 0x18)), Subtle, prevDarkImg),
                PreviewBox("Hell", new SolidColorBrush(Color.FromRgb(0xEC, 0xEE, 0xF4)), new SolidColorBrush(Color.FromRgb(0x38, 0x3D, 0x4A)), prevLightImg),
                PreviewBox("Link / Hand", new SolidColorBrush(Color.FromRgb(0x16, 0x14, 0x24)), Subtle, prevHandImg),
            }
        };

        p.Children.Add(Card(
            Row("Custom-Mauszeiger aktivieren",
                "Ersetzt den Windows-Mauszeiger systemweit (Desktop, Apps & FancyEngine)",
                Toggle(s.CustomCursorEnabled, v => { s.CustomCursorEnabled = v; RefreshPage("cursor"); }), "\uE962", previewStrip),
            Row("Auch für Link-/Hand-Cursor verwenden",
                "Ersetzt zusätzlich den Zeigefinger über Buttons und Links",
                Toggle(s.CustomCursorApplyToHand, v => { s.CustomCursorApplyToHand = v; UpdatePreview(); })),
            Row("Auch Text-Cursor (I-Beam) anpassen",
                "Färbt den Texteingabe-Cursor in deiner Cursor-Farbe ein",
                Toggle(s.CustomCursorApplyToText, v => s.CustomCursorApplyToText = v))));

        // ---- Stil-Auswahl ----
        p.Children.Add(Section("Cursor-Stil"));
        var presetWrap = new WrapPanel { Margin = new Thickness(0, 6, 0, 6) };
        foreach (var (key, name, desc) in CursorEngine.Presets)
        {
            bool sel = string.Equals(style, key, StringComparison.OrdinalIgnoreCase);
            var previewSnapshot = new ShellSettings
            {
                CustomCursorStyle = key,
                CustomCursorPath = s.CustomCursorPath,
                CustomCursorHandPath = s.CustomCursorHandPath,
                CustomCursorColor = s.CustomCursorColor,
                Accent = s.Accent,
                CustomCursorSize = 44
            };
            var iconSrc = CursorEngine.RenderPreview(previewSnapshot, hand: false, previewSize: 44);
            FrameworkElement iconVisual = iconSrc != null
                ? new Image { Source = iconSrc, Width = 36, Height = 36, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }
                : new TextBlock { Text = "\uE8E5", FontFamily = (FontFamily)FindResource("IconFont"), FontSize = 20, Foreground = Subtle, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };

            var tile = new Border
            {
                Width = 196, Margin = new Thickness(0, 0, 10, 10), Padding = new Thickness(12, 10, 12, 10),
                CornerRadius = new CornerRadius(12), Cursor = Cursors.Hand, BorderThickness = new Thickness(sel ? 2 : 1),
                Background = new SolidColorBrush(Color.FromArgb(sel ? (byte)0x26 : (byte)0x14, 255, 255, 255)),
                Child = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Children =
                    {
                        new Border
                        {
                            Width = 44, Height = 44, CornerRadius = new CornerRadius(10), Margin = new Thickness(0, 0, 10, 0),
                            Background = new SolidColorBrush(Color.FromRgb(0x10, 0x10, 0x18)),
                            Child = iconVisual
                        },
                        new StackPanel
                        {
                            Width = 114, VerticalAlignment = VerticalAlignment.Center,
                            Children =
                            {
                                new TextBlock { Text = name, FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White, TextTrimming = TextTrimming.CharacterEllipsis },
                                new TextBlock { Text = desc, FontSize = 10.5, Foreground = Subtle, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) }
                            }
                        }
                    }
                }
            };
            if (sel) tile.SetResourceReference(Border.BorderBrushProperty, "AccentBrush");
            else tile.BorderBrush = new SolidColorBrush(Color.FromArgb(0x22, 255, 255, 255));
            string capturedKey = key;
            tile.MouseLeftButtonUp += (_, _) =>
            {
                s.CustomCursorStyle = capturedKey;
                Changed();
                RefreshPage("cursor");
            };
            presetWrap.Children.Add(tile);
        }
        p.Children.Add(Card(presetWrap));

        // ---- Größe, Farbe & Eigene Dateien ----
        p.Children.Add(Section("Anpassung & Dateien"));
        var sizeSlider = new Slider { Minimum = 24, Maximum = 96, Value = Math.Clamp(s.CustomCursorSize, 24, 96), Width = 220, TickFrequency = 2, IsSnapToTickEnabled = true };
        var sizeLbl = new TextBlock { Text = $"{sizeSlider.Value:0} px", Width = 58, TextAlignment = TextAlignment.Right, Foreground = Subtle, FontSize = 13, VerticalAlignment = VerticalAlignment.Center };
        sizeSlider.ValueChanged += (_, e) =>
        {
            int val = (int)Math.Round(e.NewValue);
            sizeLbl.Text = $"{val} px";
            s.CustomCursorSize = val;
            UpdatePreview();
            Changed();
        };
        var cfgRows = new List<UIElement>
        {
            Row("Cursor-Größe", "Größe in Pixeln (für eingebaute Stile, .cur und Bild-Dateien)",
                new StackPanel { Orientation = Orientation.Horizontal, Children = { sizeSlider, sizeLbl } }, "\uE740")
        };

        if (style != "custom")
        {
            var colInput = Input(s.CustomCursorColor, v =>
            {
                var trimmed = v.Trim();
                if (trimmed.Length == 0 || Theme.TryParse(trimmed, out _))
                {
                    s.CustomCursorColor = trimmed;
                    UpdatePreview();
                }
            }, 130);
            var colSwatches = new WrapPanel { Margin = new Thickness(0, 4, 0, 6) };
            var resetAccBtn = Btn("Akzentfarbe", () => { s.CustomCursorColor = ""; Changed(); RefreshPage("cursor"); },
                accent: string.IsNullOrWhiteSpace(s.CustomCursorColor));
            resetAccBtn.Padding = new Thickness(10, 4, 10, 4);
            resetAccBtn.FontSize = 11.5;
            resetAccBtn.Margin = new Thickness(0, 0, 8, 6);
            colSwatches.Children.Add(resetAccBtn);
            foreach (var c in Swatches)
            {
                Theme.TryParse(c, out var col);
                bool cSel = string.Equals(c, s.CustomCursorColor, StringComparison.OrdinalIgnoreCase);
                var dot = new Grid { Width = 28, Height = 28, Margin = new Thickness(0, 0, 7, 6), Cursor = Cursors.Hand, ToolTip = c };
                dot.Children.Add(new Ellipse { Stroke = cSel ? Brushes.White : Brushes.Transparent, StrokeThickness = 2 });
                dot.Children.Add(new Ellipse { Margin = new Thickness(4), Fill = new SolidColorBrush(col) });
                dot.MouseLeftButtonUp += (_, _) => { s.CustomCursorColor = c; Changed(); RefreshPage("cursor"); };
                colSwatches.Children.Add(dot);
            }
            cfgRows.Add(Row("Cursor-Farbe", "Leer = übernimmt automatisch deine FancyEngine-Akzentfarbe", colInput, "\uE790", colSwatches));
        }
        else
        {
            const string filter = "Cursor & Bilder|*.cur;*.ani;*.png;*.ico;*.bmp;*.jpg;*.jpeg;*.webp|Alle Dateien|*.*";
            cfgRows.Add(Row("Standard-Cursor",
                string.IsNullOrWhiteSpace(s.CustomCursorPath) ? "Noch keine Datei gewählt (Fallback: Neon-Pfeil)" : System.IO.Path.GetFileName(s.CustomCursorPath),
                Buttons(
                    Btn("Datei wählen …", () =>
                    {
                        var d = new OpenFileDialog { Filter = filter };
                        if (d.ShowDialog(this) == true) { s.CustomCursorPath = d.FileName; Changed(); RefreshPage("cursor"); }
                    }, accent: true),
                    Btn("Entfernen", () => { s.CustomCursorPath = null; Changed(); RefreshPage("cursor"); })), "\uE8E5"));
            cfgRows.Add(Row("Hand-/Link-Cursor (optional)",
                string.IsNullOrWhiteSpace(s.CustomCursorHandPath) ? "Nutzt Standard-Cursor-Datei" : System.IO.Path.GetFileName(s.CustomCursorHandPath),
                Buttons(
                    Btn("Datei wählen …", () =>
                    {
                        var d = new OpenFileDialog { Filter = filter };
                        if (d.ShowDialog(this) == true) { s.CustomCursorHandPath = d.FileName; Changed(); RefreshPage("cursor"); }
                    }),
                    Btn("Zurücksetzen", () => { s.CustomCursorHandPath = null; Changed(); RefreshPage("cursor"); }))));
            cfgRows.Add(Row("Klickpunkt (Hotspot für Bilder)",
                "Wo bei .png/.ico-Bildern geklickt wird (.cur/.ani bringen ihren eigenen Klickpunkt mit)",
                Segmented([("topleft", "Oben links"), ("topcenter", "Oben mittig"), ("center", "Mitte")],
                    (s.CustomCursorHotspot ?? "topleft").ToLowerInvariant(), v => s.CustomCursorHotspot = v, "cursor")));
        }

        p.Children.Add(Card(cfgRows.ToArray()));

        p.Children.Add(Section("Wartung"));
        p.Children.Add(Card(
            Row("Windows-Standard wiederherstellen", "Schaltet den Custom-Mauszeiger aus und lädt sofort die Windows-Cursor neu",
                Btn("Standard wiederherstellen", () =>
                {
                    s.CustomCursorEnabled = false;
                    CursorEngine.Restore();
                    Changed();
                    RefreshPage("cursor");
                }), "\uE777")));

        return p;
    }

    FrameworkElement LockPage()
    {
        var p = Page("Sperrbildschirm", "Eigener Sperrbildschirm mit PIN. Er ist ein Komfort-Schutz und ersetzt nicht die Windows-Anmeldung.");
        var s = Config.Current;

        var current = new PasswordBox { Width = 200, MaxLength = 12 };
        var pin1 = new PasswordBox { Width = 200, MaxLength = 12 };
        var pin2 = new PasswordBox { Width = 200, MaxLength = 12 };
        var msg = new TextBlock { FontSize = 12.5, Foreground = new SolidColorBrush(Color.FromRgb(0xFF, 0x6B, 0x6B)), TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };

        var save = Btn("PIN speichern", () =>
        {
            if (Config.HasPin && !Config.VerifyPin(current.Password)) { msg.Text = "Die aktuelle PIN ist falsch."; return; }
            if (!Config.IsValidPin(pin1.Password)) { msg.Text = "Die PIN muss aus 4–12 Ziffern bestehen."; return; }
            if (pin1.Password != pin2.Password) { msg.Text = "Die PINs stimmen nicht überein."; return; }
            Config.SetPin(pin1.Password);
            SaveNow();
            App.Current.ApplySettings();
            ShowPage("lock");
        }, accent: true);
        var remove = Btn("PIN entfernen", () =>
        {
            if (!Config.VerifyPin(current.Password)) { msg.Text = "Zum Entfernen bitte die aktuelle PIN eingeben."; return; }
            Config.RemovePin();
            SaveNow();
            App.Current.ApplySettings();
            ShowPage("lock");
        });

        var status = new Border
        {
            CornerRadius = new CornerRadius(10), Padding = new Thickness(10, 4, 10, 4),
            Background = new SolidColorBrush(Config.HasPin ? Color.FromArgb(0x30, 0x30, 0xD1, 0x58) : Color.FromArgb(0x30, 0xFF, 0xB0, 0x20)),
            Child = new TextBlock { Text = Config.HasPin ? "Aktiv" : "Keine PIN", Foreground = Brushes.White, FontSize = 12, FontWeight = FontWeights.SemiBold }
        };
        var pinRows = new List<UIElement>
        {
            Row("PIN", Config.HasPin ? $"Eingerichtet ({s.PinLength} Ziffern)" : "Optional – ohne PIN entsperrst du einfach per Klick oder Taste.", status, "")
        };
        if (Config.HasPin) pinRows.Add(Row("Aktuelle PIN", null, current));
        pinRows.Add(Row(Config.HasPin ? "Neue PIN" : "PIN", "4–12 Ziffern", pin1));
        pinRows.Add(Row("PIN bestätigen", null, pin2));
        pinRows.Add(Row("", null, Buttons(Config.HasPin ? new FrameworkElement[] { remove, save } : new FrameworkElement[] { save }), content: msg));
        p.Children.Add(Card(pinRows.ToArray()));

        void UseLockMedia(string? file)
        {
            s.WallpaperPath = string.IsNullOrWhiteSpace(file) ? null : file;
            SaveNow();
            if (s.SyncWindowsLockScreen) _ = WindowsLockScreen.ApplyAsync(s.WallpaperPath, force: true);
            RefreshPage("lock");
        }

        // ---- Sperrbildschirm-Hintergrund (Windows-Sperrbildschirm + FancyEngine) ----
        p.Children.Add(Section("Sperrbildschirm-Hintergrund"));
        var winLockStatus = new TextBlock
        {
            Text = WindowsLockScreen.LastStatus,
            FontSize = 12,
            Foreground = Subtle,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 3, 0, 0)
        };
        void UpdateWinLockStatus() => winLockStatus.Text = WindowsLockScreen.LastStatus;
        WindowsLockScreen.StatusChanged += UpdateWinLockStatus;
        p.Unloaded += (_, _) => WindowsLockScreen.StatusChanged -= UpdateWinLockStatus;

        var pickLockMedia = Btn("Bild oder Video wählen …", () =>
        {
            var d = new OpenFileDialog
            {
                Filter = "Videos & Bilder|*.mp4;*.m4v;*.wmv;*.mov;*.avi;*.mkv;*.webm;*.jpg;*.jpeg;*.png;*.bmp;*.webp;*.jfif|Videos|*.mp4;*.m4v;*.wmv;*.mov;*.avi;*.mkv;*.webm|Bilder|*.jpg;*.jpeg;*.png;*.bmp;*.webp;*.jfif|Alle Dateien|*.*"
            };
            if (d.ShowDialog(this) != true) return;
            try { UseLockMedia(WallpaperEngine.Import(d.FileName)); }
            catch { UseLockMedia(d.FileName); }
        }, accent: true);
        var useDesktopWall = Btn("Desktop übernehmen", () => UseLockMedia(null));
        useDesktopWall.IsEnabled = !string.IsNullOrWhiteSpace(s.WallpaperPath);

        string lockMediaDesc = string.IsNullOrWhiteSpace(s.WallpaperPath)
            ? "Standard: zeigt deinen aktuellen Desktop- oder Windows-Hintergrund (auch Videos)"
            : $"Ausgewählt ({(WallpaperEngine.IsVideo(s.WallpaperPath) ? "Video" : "Bild")}): {System.IO.Path.GetFileName(s.WallpaperPath)}";

        var lockGallery = new WrapPanel { Margin = new Thickness(0, 6, 0, 10) };
        lockGallery.Children.Add(MediaTile(null, "Desktop-Standard", string.IsNullOrWhiteSpace(s.WallpaperPath), UseLockMedia, allowDelete: false));
        var lib = WallpaperEngine.Library();
        if (!string.IsNullOrWhiteSpace(s.WallpaperPath) && System.IO.File.Exists(s.WallpaperPath) &&
            !lib.Any(f => string.Equals(f, s.WallpaperPath, StringComparison.OrdinalIgnoreCase)))
        {
            lockGallery.Children.Add(MediaTile(s.WallpaperPath, System.IO.Path.GetFileNameWithoutExtension(s.WallpaperPath), true, UseLockMedia, allowDelete: false));
        }
        foreach (var f in lib)
            lockGallery.Children.Add(MediaTile(f, WallpaperEngine.GetDisplayName(f), string.Equals(f, s.WallpaperPath, StringComparison.OrdinalIgnoreCase), UseLockMedia, allowDelete: false));

        p.Children.Add(Card(
            Row("Hintergrund (Bild oder Video)", lockMediaDesc, Buttons(useDesktopWall, pickLockMedia), ""),
            lockGallery,
            Row("Windows-Sperre (Win+L) durch animiertes Live-Video ersetzen",
                WinLockPolicy.IsEnabled
                    ? "✓ Aktiv: Drücken von Win+L startet jetzt direkt den animierten FancyEngine-Video-Sperrbildschirm (beim Beenden wird normales Win+L automatisch wiederhergestellt)."
                    : "Übernimmt Win+L für FancyEngine, damit auch beim normalen Sperren dein animiertes Video läuft statt dem statischen Windows-Bild (fragt bei Bedarf einmalig nach Admin-Rechten).",
                Toggle(s.ReplaceWinLock, v =>
                {
                    s.ReplaceWinLock = v;
                    WinLockPolicy.SetEnabled(v, allowElevate: true);
                    SaveNow();
                    RefreshPage("lock");
                }), "\uE72E"),
            Row("Standbild zusätzlich auf Windows-Sperrbildschirm setzen",
                "Setzt für den Windows-Anmeldebildschirm (nach Kaltstart) automatisch ein HD-Standbild aus deinem Video.",
                Toggle(s.SyncWindowsLockScreen, v => { s.SyncWindowsLockScreen = v; SaveNow(); if (v) _ = WindowsLockScreen.ApplyAsync(s.WallpaperPath, force: true); }),
                "", winLockStatus),
            Row("Video-Ton aus", "Animierte Sperrbildschirm-Videos stumm abspielen", Toggle(s.LockVideoMuted, v => s.LockVideoMuted = v), "")));

        p.Children.Add(Section("Musik"));
        p.Children.Add(MusicCard(s.Music.Lock, "Läuft, solange der FancyEngine-Sperrbildschirm zu sehen ist. Der Ton des Sperrbildschirm-Videos ist dann aus."));

        // ---- Verhalten & Vorschau ----
        p.Children.Add(Section("Verhalten"));
        var lockNowBtn = Btn("Jetzt sperren (Live-Video)", () => { SaveNow(); App.Current.Lock(); }, accent: true);
        p.Children.Add(Card(
            Row("Beim Start sperren", "Startet beim PC-Start den animierten FancyEngine-Sperrbildschirm (auch ohne PIN)", Toggle(s.LockOnStart, v => s.LockOnStart = v), ""),
            Row("Nach dem Standby sperren", null, Toggle(s.LockOnResume, v => s.LockOnResume = v), ""),
            Row("Automatisch sperren", "Nach Inaktivität – nicht, während ein Spiel oder Video im Vollbild läuft",
                SliderBox(0, 60, s.AutoLockMinutes, v => v < 1 ? "aus" : $"{v:0} min", v => s.AutoLockMinutes = (int)v, snap: 1), ""),
            Row("Animierten Video-Sperrbildschirm testen",
                "Funktioniert ab sofort auch ohne PIN (Strg+Alt+L oder Startmenü → Sperren). Hinweis: Auf dem nativen Windows-Sperrbildschirm (Win+L) erlaubt Windows technisch nur Standbilder.",
                Buttons(lockNowBtn, Btn("Vorschau", () => { SaveNow(); App.Current.PreviewLockScreen(); })), "")));
        return p;
    }

    FrameworkElement BootPage()
    {
        var p = Page("Start-Intro", "Wird beim Start von FancyEngine angezeigt. Ein Klick oder Tastendruck überspringt das Intro sofort.");
        var s = Config.Current;
        var video = Input(s.BootVideoPath ?? "", v => s.BootVideoPath = string.IsNullOrWhiteSpace(v) ? null : v.Trim(), 220);
        var image = Input(s.BootImagePath ?? "", v => s.BootImagePath = string.IsNullOrWhiteSpace(v) ? null : v.Trim(), 220);
        p.Children.Add(Card(
            Row("Start-Intro abspielen", null, Toggle(s.BootAnimation, v => s.BootAnimation = v), ""),
            Row("Stil", "Standard = Video oder Welle mit Übergangs-Balken · Logo-Banner = kompaktes Streifen-Intro",
                Segmented([("classic", "Standard + Übergang"), ("stripe", "Logo-Banner")],
                    s.BootStyle == "stripe" ? "stripe" : "classic", v => s.BootStyle = v, "boot"), "\uE790"),
            Row("Übergangs-Balken (Wipe)", "Blendet das Intro beim Start und Ende mit einem Akzent-Übergang ein und aus",
                Toggle(s.BootWipeEnabled, v => s.BootWipeEnabled = v), "\uE73E"),
            Row("Übergangs-Richtung", "Aus welcher Richtung der Übergang läuft",
                Segmented([("left", "Links"), ("right", "Rechts"), ("top", "Oben"), ("bottom", "Unten")],
                    (s.BootWipeDirection ?? "left").ToLowerInvariant(), v => s.BootWipeDirection = v, "boot"), "\uE72A"),
            Row("Übergangs-Dauer", "Wie schnell der Übergang läuft (0,2 s = sehr schnell · 2,0 s = langsam)",
                Buttons(
                    SliderBox(0.2, 2.0, s.BootWipeSeconds, v => $"{v:0.00} s", v => s.BootWipeSeconds = Math.Round(v, 2), snap: 0.05),
                    Btn("Testen", () => { SaveNow(); App.Current.PlayBoot(null); }, accent: true)), "\uEC4A"),
            Row("Fenster-Einblendanimation", "Einblend-Animationen für alle Windows-Fenster findest du unter „Fenster & Effekte“",
                Btn("Zu Fenster & Effekte →", () => ShowPage("windows")), "\uE737"),
            Row("Maximale Dauer", "Danach wird das Intro ausgeblendet (für Wellen-Intro & eigene Videos)",
                SliderBox(1, 30, s.BootMaxSeconds, v => $"{v:0} s", v => s.BootMaxSeconds = v, snap: 1), ""),
            Row("Name", "Großer Schriftzug in der Animation", Input(s.Title, v => s.Title = v.Trim().Length > 0 ? v.Trim() : "FancyEngine"), ""),
            Row("Untertitel", "Platzhalter wie {user} oder {os} erlaubt (siehe unten)", Input(s.BootSubtitle, v => s.BootSubtitle = v), ""),
            Row("Hintergrundbild", "Optional: Bild hinter dem Schriftzug (leer = schwarz, ein eigenes Video hat Vorrang)", Buttons(image, Btn("…", () =>
            {
                var d = new OpenFileDialog { Filter = "Bilder|*.jpg;*.jpeg;*.png;*.bmp|Alle Dateien|*.*" };
                if (d.ShowDialog(this) == true) image.Text = d.FileName;
            })), "\uE8B9"),
            Row("Eigenes Video", "Optional: .mp4 / .wmv (aktiv bei Stil „Eigenes Video“)", Buttons(video, Btn("…", () =>
            {
                var d = new OpenFileDialog { Filter = "Videos|*.mp4;*.wmv;*.avi;*.mov|Alle Dateien|*.*" };
                if (d.ShowDialog(this) == true) { video.Text = d.FileName; s.BootStyle = "video"; RefreshPage("boot"); }
            })), ""),
            Row("Vorschau", null, Btn("Abspielen", () => { SaveNow(); App.Current.PlayBoot(null); }, accent: true), "")));

        p.Children.Add(Section("Musik"));
        p.Children.Add(MusicCard(s.Music.Boot, "Läuft beim Laden, solange das Intro zu sehen ist. Eine Datei startet sofort, Spotify ist für das kurze Intro oft zu langsam."));

        // ---- Text über dem Video ----
        p.Children.Add(Section("Text über dem Video"));
        var text = new TextBox
        {
            Text = s.BootOverlayText, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 96,
            VerticalContentAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 4, 0, 10)
        };
        var preview = new TextBlock { Foreground = Subtle, FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(2, 0, 0, 12) };
        void UpdatePreview() => preview.Text = "Vorschau: " + Txt.Expand(text.Text).Replace("\r", "").Replace("\n", "  ·  ");
        text.TextChanged += (_, _) => { s.BootOverlayText = text.Text; UpdatePreview(); Changed(); };
        UpdatePreview();

        var chips = new WrapPanel { Margin = new Thickness(0, 0, 0, 10) };
        foreach (var (key, desc) in Txt.Placeholders)
        {
            var chip = new Border
            {
                CornerRadius = new CornerRadius(8), Padding = new Thickness(10, 5, 10, 5), Margin = new Thickness(0, 0, 8, 8), Cursor = Cursors.Hand,
                Background = new SolidColorBrush(Color.FromArgb(0x14, 255, 255, 255)), ToolTip = desc + " – klicken zum Einfügen",
                Child = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Children =
                    {
                        new TextBlock { Text = key, Foreground = Brushes.White, FontSize = 12.5, FontFamily = new FontFamily("Cascadia Mono, Consolas") },
                        new TextBlock { Text = desc, Foreground = Subtle, FontSize = 11.5, Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center }
                    }
                }
            };
            chip.MouseLeftButtonUp += (_, _) =>
            {
                int at = text.CaretIndex;
                text.Text = text.Text.Insert(at, key);
                text.CaretIndex = at + key.Length;
                text.Focus();
            };
            chips.Children.Add(chip);
        }

        string[] posKeys = ["top", "center", "bottom"];
        string[] posNames = ["Oben", "Mitte", "Unten"];
        var pos = new StackPanel { Orientation = Orientation.Horizontal };
        for (int i = 0; i < posKeys.Length; i++)
        {
            var k = posKeys[i];
            var b = new Button { Content = posNames[i], Padding = new Thickness(14, 6, 14, 6), Margin = new Thickness(i == 0 ? 0 : 4, 0, 0, 0) };
            b.Style = (Style)FindResource(s.BootOverlayPosition == k ? "AccentButton" : "FlatButton");
            b.Click += (_, _) => { s.BootOverlayPosition = k; Changed(); RefreshPage("boot"); };
            pos.Children.Add(b);
        }

        p.Children.Add(Card(
            Row("Text anzeigen", "Wird über deinem eigenen Start-Video eingeblendet. Erste Zeile = groß, weitere Zeilen = klein.",
                Toggle(s.BootOverlayEnabled, v => s.BootOverlayEnabled = v), ""),
            new StackPanel
            {
                Margin = new Thickness(0, 8, 0, 4),
                Children =
                {
                    text, preview,
                    new TextBlock { Text = "Platzhalter (klicken zum Einfügen):", Foreground = Subtle, FontSize = 12, Margin = new Thickness(2, 0, 0, 8) },
                    chips
                }
            },
            Row("Position", null, pos, ""),
            Row("Schriftgröße", "Größe der ersten Zeile", SliderBox(20, 120, s.BootOverlaySize, v => $"{v:0} px", v => s.BootOverlaySize = v, snap: 2), "")));
        return p;
    }
}
