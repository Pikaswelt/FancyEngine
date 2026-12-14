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
    //  PC-Beleuchtung (MSI Mystic Light HID + Verläufe + Live-Gaming-Mode)
    // =====================================================================
    FrameworkElement RgbPage()
    {
        var p = Page("PC-Beleuchtung", "Steuere die RGB-LEDs deines PCs direkt aus FancyEngine – ganz ohne MSI Center. Mit festen Farben, weichen Verläufen und Live-Gaming-Mode.");
        var s = Config.Current;

        // ---- Live-Status & leuchtende Vorschauleiste ----
        var stop0 = new GradientStop(RgbEngine.LivePreviewColors[0], 0);
        var stop1 = new GradientStop(RgbEngine.LivePreviewColors[1], 0.5);
        var stop2 = new GradientStop(RgbEngine.LivePreviewColors[2], 1);
        var liveBar = new Border
        {
            Height = 14, CornerRadius = new CornerRadius(7), Margin = new Thickness(0, 10, 0, 2),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x38, 255, 255, 255)), BorderThickness = new Thickness(1),
            Background = new LinearGradientBrush(new GradientStopCollection { stop0, stop1, stop2 }, new Point(0, 0), new Point(1, 0))
        };

        var hwStatus = new TextBlock { FontSize = 12.5, Foreground = Subtle, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 3, 0, 0) };
        var gamingBadge = new Border
        {
            CornerRadius = new CornerRadius(7), Padding = new Thickness(9, 3, 9, 3), Margin = new Thickness(0, 6, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Left,
            Background = new SolidColorBrush(Color.FromArgb(0x38, 0x30, 0xD1, 0x58)),
            Visibility = Visibility.Collapsed,
            Child = new TextBlock { FontSize = 11, FontWeight = FontWeights.Bold, Foreground = new SolidColorBrush(Color.FromRgb(0x63, 0xE6, 0x8C)) }
        };

        Border? msiConflictBox = null;
        var msiStopBtn = Btn("MSI Mystic Light stoppen", () =>
        {
            RgbEngine.TryStopMsiConflict(allowElevation: true);
            SyncRgbUi();
        });
        msiConflictBox = new Border
        {
            CornerRadius = new CornerRadius(10), Padding = new Thickness(12, 9, 12, 9), Margin = new Thickness(0, 8, 0, 2),
            Background = new SolidColorBrush(Color.FromArgb(0x28, 0xFF, 0xB8, 0x4D)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x66, 0xFF, 0xB8, 0x4D)),
            BorderThickness = new Thickness(1),
            Visibility = Visibility.Collapsed,
            Child = new DockPanel
            {
                LastChildFill = true,
                Children =
                {
                    SetDockRight(msiStopBtn),
                    new TextBlock
                    {
                        Text = "⚠ MSI Mystic Light (LEDKeeper2) läuft im Hintergrund und kann Farben überschreiben.",
                        FontSize = 12, Foreground = new SolidColorBrush(Color.FromRgb(0xFF, 0xD4, 0x8A)),
                        TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0)
                    }
                }
            }
        };
        static UIElement SetDockRight(UIElement el) { DockPanel.SetDock(el, Dock.Right); return el; }

        void SyncRgbUi()
        {
            var cols = RgbEngine.LivePreviewColors;
            if (s.RgbEnabled && s.RgbMode != "off" && cols.Length >= 3)
            {
                stop0.Color = cols[0];
                stop1.Color = cols[1];
                stop2.Color = cols[2];
                liveBar.Opacity = 1;
            }
            else
            {
                stop0.Color = stop1.Color = stop2.Color = Color.FromRgb(0x22, 0x22, 0x2C);
                liveBar.Opacity = 0.55;
            }

            hwStatus.Text = RgbEngine.HardwareFound
                ? $"✓ Verbunden: {RgbEngine.DeviceLabel}"
                : $"⚠ {RgbEngine.DeviceLabel} (Klicke auf „Neu suchen“)";
            hwStatus.Foreground = RgbEngine.HardwareFound
                ? new SolidColorBrush(Color.FromRgb(0x8E, 0xF0, 0xAA))
                : new SolidColorBrush(Color.FromRgb(0xFF, 0xB8, 0x4D));

            if (msiConflictBox != null)
                msiConflictBox.Visibility = RgbEngine.MsiConflictActive ? Visibility.Visible : Visibility.Collapsed;

            if (s.RgbEnabled && RgbEngine.GamingActiveNow)
            {
                gamingBadge.Visibility = Visibility.Visible;
                ((TextBlock)gamingBadge.Child).Text = string.IsNullOrWhiteSpace(RgbEngine.ActiveGameProcess)
                    ? "● GAMING MODE AKTIV · Live-Bildschirmfarben"
                    : $"● GAMING MODE AKTIV · {RgbEngine.ActiveGameProcess}";
            }
            else gamingBadge.Visibility = Visibility.Collapsed;
        }

        SyncRgbUi();
        RgbEngine.StateChanged += SyncRgbUi;
        p.Unloaded += (_, _) => RgbEngine.StateChanged -= SyncRgbUi;

        var statusStack = new StackPanel { Children = { hwStatus, gamingBadge, msiConflictBox, liveBar } };
        var masterToggle = Toggle(s.RgbEnabled, v => { s.RgbEnabled = v; if (v && s.RgbMode == "off") s.RgbMode = "gradient"; RgbEngine.Apply(); RefreshPage("rgb"); });
        var reprobe = Btn("Neu suchen", () => { RgbEngine.Reprobe(); SyncRgbUi(); });

        p.Children.Add(Card(
            Row("PC-Beleuchtung über FancyEngine steuern",
                "Übergibt die LED-Steuerung direkt an FancyEngine (MSI PRO B850-S / Mystic Light HID · Gehäuse-Hub auf Mainboard-Sync)",
                Buttons(reprobe, masterToggle), "\uE790", statusStack)));

        // ---- Modus-Auswahl ----
        p.Children.Add(Section("Beleuchtungs-Modus"));
        var modeWrap = new WrapPanel { Margin = new Thickness(0, 8, 0, 10) };
        (string Key, string Glyph, string Title, string Sub)[] modes =
        [
            ("static",    "\uE790", "Statisch",    "Eine feste Farbe"),
            ("gradient",  "\uE2B1", "Verlauf",     "Weiche Farbverläufe"),
            ("gaming",    "\uE7FC", "Gaming Mode", "Live Spiel-Farben"),
            ("breathing", "\uE754", "Atmen",       "Sanftes Pulsieren"),
            ("rainbow",   "\uE706", "Regenbogen",  "Volles Spektrum"),
            ("accent",    "\uE771", "Akzent-Sync", "Wie FancyEngine"),
            ("off",       "\uE7E8", "Aus",         "LEDs abschalten"),
        ];

        foreach (var (mKey, mGlyph, mTitle, mSub) in modes)
        {
            bool sel = string.Equals(s.RgbMode, mKey, StringComparison.OrdinalIgnoreCase);
            var tile = new Border
            {
                Width = 136, Padding = new Thickness(12, 10, 12, 10), Margin = new Thickness(0, 0, 10, 10),
                CornerRadius = new CornerRadius(12), Cursor = Cursors.Hand,
                Background = sel
                    ? (Brush)Application.Current.Resources["AccentSoftBrush"]
                    : new SolidColorBrush(Color.FromArgb(0x14, 255, 255, 255)),
                BorderThickness = new Thickness(sel ? 1.5 : 1),
                BorderBrush = sel
                    ? (Brush)Application.Current.Resources["AccentBrush"]
                    : new SolidColorBrush(Color.FromArgb(0x20, 255, 255, 255)),
                Child = new StackPanel
                {
                    Children =
                    {
                        new TextBlock { Text = mGlyph, FontFamily = (FontFamily)FindResource("IconFont"), FontSize = 18, Foreground = Brushes.White },
                        new TextBlock { Text = mTitle, FontSize = 13.5, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White, Margin = new Thickness(0, 6, 0, 1) },
                        new TextBlock { Text = mSub, FontSize = 11, Foreground = Subtle }
                    }
                }
            };
            tile.MouseLeftButtonUp += (_, _) =>
            {
                s.RgbEnabled = true;
                s.RgbMode = mKey;
                Changed();
                RgbEngine.Apply();
                RefreshPage("rgb");
            };
            modeWrap.Children.Add(tile);
        }
        p.Children.Add(Card(modeWrap));

        // ---- Verlauf-Presets (bei Modus "gradient") ----
        if (s.RgbMode == "gradient")
        {
            p.Children.Add(Section("Verlauf-Vorlagen"));
            var gradWrap = new WrapPanel { Margin = new Thickness(0, 8, 0, 10) };
            foreach (var (gKey, gName, gStops) in RgbEngine.GradientPresets)
            {
                bool sel = string.Equals(s.RgbGradientPreset, gKey, StringComparison.OrdinalIgnoreCase);
                Brush swatchBrush;
                if (gStops.Length >= 2)
                {
                    var lg = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 0) };
                    for (int i = 0; i < gStops.Length; i++)
                        lg.GradientStops.Add(new GradientStop(gStops[i], (double)i / (gStops.Length - 1)));
                    swatchBrush = Theme.Frozen(lg);
                }
                else
                {
                    Theme.TryParse(s.RgbColor1, out var c1);
                    Theme.TryParse(s.RgbColor2, out var c2);
                    swatchBrush = Theme.Frozen(new LinearGradientBrush(c1, c2, new Point(0, 0), new Point(1, 0)));
                }

                var gCard = new Border
                {
                    Width = 160, Padding = new Thickness(10, 9, 10, 9), Margin = new Thickness(0, 0, 10, 10),
                    CornerRadius = new CornerRadius(11), Cursor = Cursors.Hand,
                    Background = sel ? new SolidColorBrush(Color.FromArgb(0x28, 255, 255, 255)) : new SolidColorBrush(Color.FromArgb(0x12, 255, 255, 255)),
                    BorderThickness = new Thickness(sel ? 1.5 : 1),
                    BorderBrush = sel ? (Brush)Application.Current.Resources["AccentBrush"] : new SolidColorBrush(Color.FromArgb(0x1E, 255, 255, 255)),
                    Child = new StackPanel
                    {
                        Children =
                        {
                            new Border { Height = 10, CornerRadius = new CornerRadius(5), Background = swatchBrush, Margin = new Thickness(0, 0, 0, 7) },
                            new TextBlock { Text = gName, FontSize = 12.5, FontWeight = FontWeights.Medium, Foreground = Brushes.White }
                        }
                    }
                };
                gCard.MouseLeftButtonUp += (_, _) =>
                {
                    s.RgbEnabled = true;
                    s.RgbGradientPreset = gKey;
                    Changed();
                    RgbEngine.Apply();
                    RefreshPage("rgb");
                };
                gradWrap.Children.Add(gCard);
            }
            p.Children.Add(Card(gradWrap));
        }

        // ---- Farbauswahl (für Statisch, Atmen, Eigener Verlauf) ----
        bool showColor1 = s.RgbMode is "static" or "breathing" || (s.RgbMode == "gradient" && s.RgbGradientPreset == "custom");
        bool showColor2 = s.RgbMode == "breathing" || (s.RgbMode == "gradient" && s.RgbGradientPreset == "custom");
        if (showColor1)
        {
            p.Children.Add(Section("Farben"));
            var colorRows = new List<UIElement>
            {
                Row(showColor2 ? "Farbe 1" : "Hauptfarbe", "Wähle eine Schnellfarbe oder gib einen Hex-Code ein",
                    RgbColorPicker(s.RgbColor1, hex => { s.RgbColor1 = hex; s.RgbEnabled = true; Changed(); RgbEngine.Apply(); RefreshPage("rgb"); }))
            };
            if (showColor2)
            {
                colorRows.Add(Row("Farbe 2", "Zweite Farbe für deinen Verlauf / Atem-Wechsel",
                    RgbColorPicker(s.RgbColor2, hex => { s.RgbColor2 = hex; s.RgbEnabled = true; Changed(); RgbEngine.Apply(); RefreshPage("rgb"); })));
            }
            p.Children.Add(Card(colorRows.ToArray()));
        }

        // ---- Helligkeit & Tempo ----
        p.Children.Add(Section("Helligkeit & Geschwindigkeit"));
        p.Children.Add(Card(
            Row("Helligkeit", "Gesamthelligkeit aller PC-LEDs",
                SliderBox(0.05, 1.0, s.RgbBrightness, v => $"{v * 100:0} %", v => { s.RgbBrightness = v; RgbEngine.Apply(); }), "\uE706"),
            Row("Effekt-Geschwindigkeit", "Wie schnell Verläufe, Atmen und Regenbogen fließen",
                SliderBox(0.2, 3.0, s.RgbSpeed, v => $"{v:0.0}×", v => { s.RgbSpeed = v; RgbEngine.Apply(); }), "\uEC4A")));

        // ---- Gaming Mode Einstellungen ----
        p.Children.Add(Section("Gaming Mode (Live-Farbanpassung)"));
        p.Children.Add(Card(
            Row("Automatisch beim Zocken aktivieren",
                "Erkennt Vollbild-Spiele automatisch und passt deine PC-LEDs live in Echtzeit an das Spielgeschehen an – nach dem Zocken kehrt dein normaler Effekt zurück",
                Toggle(s.RgbGamingAutoSwitch, v => { s.RgbGamingAutoSwitch = v; RgbEngine.Apply(); }), "\uE7FC"),
            Row("Farb-Intensität (Sättigung)", "Verstärkt kräftige Spiel-Farben (Explosionen, Neon, Himmel, Effekte) auf den LEDs",
                SliderBox(0.8, 2.2, s.RgbGamingSaturation, v => $"{v:0.0}×", v => { s.RgbGamingSaturation = v; RgbEngine.Apply(); }), "\uE790"),
            Row("Übergangs-Weichheit", "Niedrig = blitzschnelle Reaktion · Hoch = besonders sanfte Kino-Übergänge",
                SliderBox(0.1, 0.8, s.RgbGamingSmoothness, v => $"{v * 100:0} %", v => { s.RgbGamingSmoothness = v; RgbEngine.Apply(); }), "\uE945")));

        return p;
    }

    FrameworkElement RgbColorPicker(string currentHex, Action<string> onPick)
    {
        string[] palette =
            ["#FF1744", "#FF6D00", "#FFD600", "#00E676", "#00E5FF", "#2979FF", "#7C5CFF", "#BF5AF2", "#FF4081", "#FFFFFF"];

        var wrap = new WrapPanel { MaxWidth = 310, VerticalAlignment = VerticalAlignment.Center };
        foreach (var hex in palette)
        {
            Theme.TryParse(hex, out var col);
            bool sel = string.Equals(currentHex, hex, StringComparison.OrdinalIgnoreCase);
            var dot = new Border
            {
                Width = 26, Height = 26, CornerRadius = new CornerRadius(13), Margin = new Thickness(0, 3, 6, 3),
                Background = Theme.Frozen(new SolidColorBrush(col)), Cursor = Cursors.Hand, ToolTip = hex,
                BorderThickness = new Thickness(sel ? 2.5 : 1),
                BorderBrush = sel ? Brushes.White : new SolidColorBrush(Color.FromArgb(0x45, 255, 255, 255))
            };
            dot.MouseLeftButtonUp += (_, _) => onPick(hex);
            wrap.Children.Add(dot);
        }

        var box = new TextBox { Text = currentHex, Width = 88, Margin = new Thickness(6, 0, 0, 0), ToolTip = "Hex-Farbe (z. B. #BF5AF2)" };
        box.LostFocus += (_, _) => { if (Theme.TryParse(box.Text, out Color _)) onPick(box.Text.Trim()); };
        box.KeyDown += (_, e) => { if (e.Key == Key.Enter && Theme.TryParse(box.Text, out Color _)) onPick(box.Text.Trim()); };
        return new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Children = { wrap, box } };
    }
}
