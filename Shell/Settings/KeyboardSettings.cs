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
    //  Tastatur-RGB (FUN68 ISO HE Nativ + Per-Key + Live Gaming + OpenRGB)
    // =====================================================================
    FrameworkElement KeyboardRgbPage()
    {
        var p = Page("Tastatur-RGB", "Komplett individuelle RGB-Steuerung für das MonsGeek FUN68 ISO HE Magnetic Keyboard (direkt nativ) sowie hunderte weitere Tastaturen – inkl. Per-Key-Editor, Hardware-Effekten und Live-Gaming-Mode.");
        var s = Config.Current;

        // ---- Live-Vorschauleiste ----
        var initCols = KeyboardRgbEngine.LivePreviewColors;
        var stop0 = new GradientStop(initCols.Length > 0 ? initCols[0] : Color.FromRgb(0xBF, 0x5A, 0xF2), 0);
        var stop1 = new GradientStop(initCols.Length > 1 ? initCols[1] : Color.FromRgb(0x7C, 0x5C, 0xFF), 0.5);
        var stop2 = new GradientStop(initCols.Length > 2 ? initCols[2] : Color.FromRgb(0x38, 0xC6, 0xF4), 1);
        var liveBar = new Border
        {
            Height = 14, CornerRadius = new CornerRadius(7), Margin = new Thickness(0, 10, 0, 2),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x38, 255, 255, 255)), BorderThickness = new Thickness(1),
            Background = new LinearGradientBrush(new GradientStopCollection { stop0, stop1, stop2 }, new Point(0, 0), new Point(1, 0))
        };

        var primaryStatus = new TextBlock { FontSize = 12.5, Foreground = Subtle, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 3, 0, 0) };
        var perKeyStatusText = new TextBlock { FontSize = 11.5, Foreground = new SolidColorBrush(Color.FromRgb(0x8E, 0xF0, 0xAA)), Margin = new Thickness(0, 4, 0, 0), Visibility = Visibility.Collapsed };
        var gamingBadge = new Border
        {
            CornerRadius = new CornerRadius(7), Padding = new Thickness(9, 3, 9, 3), Margin = new Thickness(0, 6, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Left,
            Background = new SolidColorBrush(Color.FromArgb(0x38, 0x30, 0xD1, 0x58)),
            Visibility = Visibility.Collapsed,
            Child = new TextBlock { FontSize = 11, FontWeight = FontWeights.Bold, Foreground = new SolidColorBrush(Color.FromRgb(0x63, 0xE6, 0x8C)) }
        };

        // ---- Liste aller erkannten Tastaturen mit Unterstützungs-Status ----
        var detectedListPanel = new StackPanel { Margin = new Thickness(0, 8, 0, 2) };

        void RebuildDetectedList()
        {
            detectedListPanel.Children.Clear();
            var list = KeyboardRgbEngine.DetectedKeyboards;
            if (list.Count == 0)
            {
                detectedListPanel.Children.Add(new Border
                {
                    CornerRadius = new CornerRadius(9), Padding = new Thickness(11, 8, 11, 8),
                    Background = new SolidColorBrush(Color.FromArgb(0x1E, 0xFF, 0xB8, 0x4D)),
                    BorderBrush = new SolidColorBrush(Color.FromArgb(0x55, 0xFF, 0xB8, 0x4D)),
                    BorderThickness = new Thickness(1),
                    Child = new TextBlock
                    {
                        Text = "⚠ Keine Tastatur über USB/Bluetooth erkannt. Schließe deine Tastatur an und klicke auf „Neu suchen“.",
                        FontSize = 12, Foreground = new SolidColorBrush(Color.FromRgb(0xFF, 0xD4, 0x8A)), TextWrapping = TextWrapping.Wrap
                    }
                });
                return;
            }

            foreach (var kb in list)
            {
                var (badgeText, badgeBg, badgeFg, borderCol) = kb.Status switch
                {
                    KeyboardSupportStatus.SupportedNative => (
                        "✓ UNTERSTÜTZT (NATIV)",
                        Color.FromArgb(0x38, 0x30, 0xD1, 0x58),
                        Color.FromRgb(0x8E, 0xF7, 0xAD),
                        Color.FromArgb(0x55, 0x30, 0xD1, 0x58)),
                    KeyboardSupportStatus.SupportedViaResourcesReady => (
                        "✓ UNTERSTÜTZT (OPENRGB)",
                        Color.FromArgb(0x38, 0x38, 0xC6, 0xF4),
                        Color.FromRgb(0x9E, 0xEA, 0xFF),
                        Color.FromArgb(0x55, 0x38, 0xC6, 0xF4)),
                    KeyboardSupportStatus.NeedsResourcesDownload => (
                        "⬇ UNTERSTÜTZT · RESSOURCEN NÖTIG",
                        Color.FromArgb(0x38, 0xFF, 0xB0, 0x20),
                        Color.FromRgb(0xFF, 0xDB, 0x8A),
                        Color.FromArgb(0x66, 0xFF, 0xB0, 0x20)),
                    _ => (
                        "✕ NICHT UNTERSTÜTZT",
                        Color.FromArgb(0x38, 0xFF, 0x45, 0x3A),
                        Color.FromRgb(0xFF, 0xA4, 0xA0),
                        Color.FromArgb(0x55, 0xFF, 0x45, 0x3A)),
                };

                var badge = new Border
                {
                    CornerRadius = new CornerRadius(6), Padding = new Thickness(8, 3, 8, 3),
                    VerticalAlignment = VerticalAlignment.Center,
                    Background = new SolidColorBrush(badgeBg),
                    Child = new TextBlock { Text = badgeText, FontSize = 10, FontWeight = FontWeights.Bold, Foreground = new SolidColorBrush(badgeFg) }
                };
                DockPanel.SetDock(badge, Dock.Right);

                string idMeta = kb.VendorId > 0 ? $" · VID 0x{kb.VendorId:X4} · PID 0x{kb.ProductId:X4}" : "";
                var info = new StackPanel
                {
                    Margin = new Thickness(0, 0, 10, 0),
                    Children =
                    {
                        new TextBlock { Text = $"{kb.ProductName} ({kb.ConnectionType}{idMeta})", FontSize = 12.5, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White, TextWrapping = TextWrapping.Wrap },
                        new TextBlock { Text = kb.StatusNote, FontSize = 11.5, Foreground = Subtle, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) }
                    }
                };

                var rowDock = new DockPanel { LastChildFill = true };
                rowDock.Children.Add(badge);
                rowDock.Children.Add(info);

                detectedListPanel.Children.Add(new Border
                {
                    CornerRadius = new CornerRadius(10), Padding = new Thickness(12, 8, 12, 8), Margin = new Thickness(0, 0, 0, 6),
                    Background = new SolidColorBrush(Color.FromArgb(0x16, 255, 255, 255)),
                    BorderBrush = new SolidColorBrush(borderCol), BorderThickness = new Thickness(1),
                    Child = rowDock
                });
            }
        }

        void SyncKbUi()
        {
            var cols = KeyboardRgbEngine.LivePreviewColors;
            if (s.KeyboardRgbEnabled && s.KeyboardRgbMode != "off" && cols.Length >= 3)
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

            if (KeyboardRgbEngine.ActiveControllerReady)
            {
                primaryStatus.Text = $"✓ Aktiv verbunden ({KeyboardRgbEngine.ActiveBackendLabel}): {KeyboardRgbEngine.PrimaryDeviceLabel}";
                primaryStatus.Foreground = new SolidColorBrush(Color.FromRgb(0x8E, 0xF0, 0xAA));
            }
            else if (KeyboardRgbEngine.NeedsResourcesToControl)
            {
                primaryStatus.Text = $"⬇ {KeyboardRgbEngine.PrimaryDeviceLabel} – lade zuerst das Ressourcenpaket unten herunter.";
                primaryStatus.Foreground = new SolidColorBrush(Color.FromRgb(0xFF, 0xD4, 0x8A));
            }
            else
            {
                primaryStatus.Text = $"⚠ {KeyboardRgbEngine.PrimaryDeviceLabel}";
                primaryStatus.Foreground = new SolidColorBrush(Color.FromRgb(0xFF, 0xB8, 0x4D));
            }

            if (!string.IsNullOrWhiteSpace(KeyboardRgbEngine.LastStatusMessage))
            {
                perKeyStatusText.Text = KeyboardRgbEngine.LastStatusMessage;
                perKeyStatusText.Visibility = Visibility.Visible;
            }
            else
            {
                perKeyStatusText.Visibility = Visibility.Collapsed;
            }

            if (s.KeyboardRgbEnabled && KeyboardRgbEngine.GamingActiveNow)
            {
                gamingBadge.Visibility = Visibility.Visible;
                ((TextBlock)gamingBadge.Child).Text = string.IsNullOrWhiteSpace(KeyboardRgbEngine.ActiveGameProcess)
                    ? "● LIVE GAMING MODE AKTIV · Echtzeit-Spielfarben"
                    : $"● LIVE GAMING MODE AKTIV · {KeyboardRgbEngine.ActiveGameProcess}";
            }
            else gamingBadge.Visibility = Visibility.Collapsed;

            RebuildDetectedList();
        }

        SyncKbUi();
        KeyboardRgbEngine.StateChanged += SyncKbUi;
        p.Unloaded += (_, _) => KeyboardRgbEngine.StateChanged -= SyncKbUi;

        var statusStack = new StackPanel { Children = { primaryStatus, gamingBadge, perKeyStatusText, detectedListPanel, liveBar } };
        var masterToggle = Toggle(s.KeyboardRgbEnabled, v =>
        {
            s.KeyboardRgbEnabled = v;
            if (v && s.KeyboardRgbMode == "off") s.KeyboardRgbMode = "gaming";
            KeyboardRgbEngine.Apply();
            RefreshPage("keyboard");
        });
        Button? reprobeBtn = null;
        reprobeBtn = Btn("Neu suchen", async () =>
        {
            if (reprobeBtn != null) { reprobeBtn.IsEnabled = false; reprobeBtn.Content = "Suche …"; }
            try
            {
                await System.Threading.Tasks.Task.Run(() => KeyboardRgbEngine.Reprobe(tryStartOpenRgb: true));
            }
            catch (Exception ex)
            {
                Config.Log(ex);
            }
            if (!IsLoaded) return;
            if (reprobeBtn != null) { reprobeBtn.IsEnabled = true; reprobeBtn.Content = "Neu suchen"; }
            RefreshPage("keyboard");
        });

        p.Children.Add(Card(
            Row("Tastatur-Beleuchtung über FancyEngine steuern",
                "Erkennt deine Tastaturen automatisch und zeigt dir direkt an, welche unterstützt werden (FUN68 ISO HE, MonsGeek/Akko nativ + 500+ weitere Marken)",
                Buttons(reprobeBtn, masterToggle), "\uE765", statusStack)));

        // ---- Extra-Ressourcen Download-Bereich (OpenRGB Engine + Erweiterte Geräte-DB) ----
        bool resReady = KeyboardResourceManager.AllResourcesInstalled;
        bool openRgbReady = KeyboardResourceManager.IsOpenRgbInstalled;
        bool needsResGate = KeyboardRgbEngine.NeedsResourcesToControl;

        p.Children.Add(Section(needsResGate ? "Zusatz-Ressourcen erforderlich" : "Tastatur-Ressourcen & Erweiterte Geräte-Unterstützung"));

        var dlProgressText = new TextBlock
        {
            FontSize = 12,
            Foreground = resReady ? new SolidColorBrush(Color.FromRgb(0x8E, 0xF0, 0xAA)) : Subtle,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 6, 0, 0),
            Text = resReady
                ? "✓ Alle Tastatur-Ressourcen installiert (OpenRGB Engine + 1.100+ MonsGeek/Akko-Modelle)."
                : (KeyboardRgbEngine.ActiveIsNativeMonsGeek
                    ? "✓ Dein MonsGeek FUN68 ISO HE läuft bereits komplett nativ ohne Download! Optional kannst du das Zusatzpaket für 500+ weitere Tastatur-Marken & erweiterte Modell-Datenbanken herunterladen."
                    : (needsResGate
                        ? "Deine Tastatur wird unterstützt, benötigt aber zuerst das OpenRGB Tastatur-Ressourcenpaket (~20 MB). Klicke auf „Ressourcen herunterladen“, um alles automatisch einzurichten."
                        : "Lade die OpenRGB Tastatur-Engine (~20 MB) + erweiterte Modell-Datenbank herunter, um 500+ Tastaturen (Razer, Logitech, Corsair, SteelSeries, Wooting, Keychron, ASUS ROG, HyperX, Ducky, Glorious, MSI …) zu unterstützen."))
        };

        var dlBarFill = new Border { Height = 7, CornerRadius = new CornerRadius(3.5), HorizontalAlignment = HorizontalAlignment.Left, Width = 0, Background = (Brush)Application.Current.Resources["AccentBarBrush"] };
        var dlBarTrack = new Grid
        {
            Height = 7, Margin = new Thickness(0, 8, 0, 2), Visibility = Visibility.Collapsed,
            Children = { new Border { Height = 7, CornerRadius = new CornerRadius(3.5), Background = new SolidColorBrush(Color.FromArgb(0x28, 255, 255, 255)) }, dlBarFill }
        };

        Button? dlBtn = null;
        Button? dlCancelBtn = null;

        async void StartResourceDownload()
        {
            if (KeyboardResourceManager.IsDownloading) return;
            try { _kbResCts?.Cancel(); } catch { }
            _kbResCts?.Dispose();
            _kbResCts = new System.Threading.CancellationTokenSource();
            var ct = _kbResCts.Token;

            if (dlBtn != null) { dlBtn.IsEnabled = false; dlBtn.Content = "Wird geladen …"; }
            if (dlCancelBtn != null) dlCancelBtn.Visibility = Visibility.Visible;
            dlBarTrack.Visibility = Visibility.Visible;
            dlBarFill.Width = 18;

            bool ok = false;
            string msg = "";
            try
            {
                (ok, msg) = await KeyboardResourceManager.DownloadAllResourcesAsync((frac, status) =>
                {
                    Dispatcher.BeginInvoke(() =>
                    {
                        if (!IsLoaded) return;
                        dlProgressText.Text = status;
                        dlProgressText.Foreground = new SolidColorBrush(Color.FromRgb(0xA8, 0xEA, 0xFF));
                        double maxW = dlBarTrack.ActualWidth > 40 ? dlBarTrack.ActualWidth : 440;
                        dlBarFill.Width = Math.Max(8, maxW * Math.Clamp(frac, 0, 1));
                    });
                }, ct);
            }
            catch (OperationCanceledException)
            {
                ok = false;
                msg = "Download abgebrochen.";
            }
            catch (Exception ex)
            {
                Config.Log(ex);
                ok = false;
                msg = "Fehler beim Download: " + ex.Message;
            }
            finally
            {
                _kbResCts?.Dispose();
                _kbResCts = null;
            }

            if (!IsLoaded) return;
            if (dlCancelBtn != null) dlCancelBtn.Visibility = Visibility.Collapsed;
            if (dlBtn != null)
            {
                dlBtn.IsEnabled = true;
                dlBtn.Content = KeyboardResourceManager.AllResourcesInstalled ? "Ressourcen erneut prüfen" : "Ressourcen herunterladen";
            }
            dlProgressText.Text = msg;
            dlProgressText.Foreground = ok
                ? new SolidColorBrush(Color.FromRgb(0x8E, 0xF0, 0xAA))
                : new SolidColorBrush(Color.FromRgb(0xFF, 0x8A, 0x80));
            if (ok) RefreshPage("keyboard");
        }

        dlBtn = Btn(resReady ? "Ressourcen aktualisieren" : "Ressourcen herunterladen", StartResourceDownload, accent: !resReady);
        dlCancelBtn = Btn("Abbrechen", () => { try { _kbResCts?.Cancel(); } catch { } });
        dlCancelBtn.Visibility = Visibility.Collapsed;

        var resContent = new StackPanel { Children = { dlProgressText, dlBarTrack } };
        var resRows = new List<UIElement>
        {
            Row(openRgbReady ? "Tastatur-Zusatzpaket installiert" : "Tastatur-Zusatzpaket herunterladen (OpenRGB + Modell-DB)",
                "Speichert alles lokal in %APPDATA%\\FancyEngine\\KeyboardResources – keine separate Installation nötig",
                Buttons(dlCancelBtn, dlBtn), "\uE896", resContent)
        };
        if (openRgbReady)
        {
            resRows.Add(Row("OpenRGB-Engine automatisch starten",
                "Startet die heruntergeladene OpenRGB-Engine unsichtbar im Hintergrund, sobald Tastatur-RGB aktiv ist",
                Toggle(s.KeyboardRgbOpenRgbAutoStart, v => { s.KeyboardRgbOpenRgbAutoStart = v; if (v) KeyboardRgbEngine.Reprobe(true); }), "\uE7E8"));
        }
        p.Children.Add(Card(resRows.ToArray()));

        // Wenn die erkannte Tastatur zwingend Ressourcen benötigt und noch nicht geladen hat, Hinweis zeigen
        if (needsResGate)
        {
            p.Children.Add(new Border
            {
                CornerRadius = new CornerRadius(12), Padding = new Thickness(14, 11, 14, 11), Margin = new Thickness(0, 6, 0, 10),
                Background = new SolidColorBrush(Color.FromArgb(0x28, 0xFF, 0xB0, 0x20)),
                BorderBrush = new SolidColorBrush(Color.FromArgb(0x66, 0xFF, 0xB0, 0x20)), BorderThickness = new Thickness(1),
                Child = new TextBlock
                {
                    Text = "ℹ Klicke oben auf „Ressourcen herunterladen“, um deine erkannte Tastatur direkt aus FancyEngine anzusteuern. Du kannst deine Farben und den Per-Key-Editor aber schon jetzt vorbereiten.",
                    FontSize = 12, Foreground = new SolidColorBrush(Color.FromRgb(0xFF, 0xDB, 0x8A)), TextWrapping = TextWrapping.Wrap
                }
            });
        }

        // ---- Modus-Auswahl ----
        p.Children.Add(Section("Tastatur-Beleuchtungsmodus"));
        var modeWrap = new WrapPanel { Margin = new Thickness(0, 8, 0, 10) };
        (string Key, string Glyph, string Title, string Sub)[] kbModes =
        [
            ("perkey",    "\uE765", "Individuell",   "Jede Taste einzeln"),
            ("gaming",    "\uE7FC", "Gaming Mode",   "Live Spiel-Farben"),
            ("static",    "\uE790", "Statisch",      "Eine feste Farbe"),
            ("gradient",  "\uE2B1", "Verlauf",       "Weiche Farbverläufe"),
            ("hw_effect", "\uE734", "Effekte (HW)",  "20 FUN68-Effekte"),
            ("breathing", "\uE754", "Atmen",         "Sanftes Pulsieren"),
            ("rainbow",   "\uE706", "Regenbogen",    "Volles Spektrum"),
            ("audio",     "\uE8D6", "Audio-Reaktiv", "Reagiert auf Sound"),
            ("accent",    "\uE771", "Akzent-Sync",   "Wie FancyEngine"),
            ("sync_pc",   "\uE7F4", "PC-RGB Sync",   "Wie PC-Gehäuse"),
            ("off",       "\uE7E8", "Aus",           "Tastatur-LEDs aus"),
        ];

        foreach (var (mKey, mGlyph, mTitle, mSub) in kbModes)
        {
            bool sel = string.Equals(s.KeyboardRgbMode, mKey, StringComparison.OrdinalIgnoreCase);
            var tile = new Border
            {
                Width = 132, Padding = new Thickness(11, 9, 11, 9), Margin = new Thickness(0, 0, 9, 9),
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
                        new TextBlock { Text = mGlyph, FontFamily = (FontFamily)FindResource("IconFont"), FontSize = 17, Foreground = Brushes.White },
                        new TextBlock { Text = mTitle, FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White, Margin = new Thickness(0, 5, 0, 1) },
                        new TextBlock { Text = mSub, FontSize = 10.5, Foreground = Subtle }
                    }
                }
            };
            tile.MouseLeftButtonUp += (_, _) =>
            {
                s.KeyboardRgbEnabled = true;
                s.KeyboardRgbMode = mKey;
                Changed();
                KeyboardRgbEngine.Apply();
                RefreshPage("keyboard");
            };
            modeWrap.Children.Add(tile);
        }
        p.Children.Add(Card(modeWrap));

        // ---- INTERAKTIVER PER-KEY-EDITOR (FUN68 ISO HE / UK / ANSI) ----
        if (string.Equals(s.KeyboardRgbMode, "perkey", StringComparison.OrdinalIgnoreCase))
        {
            p.Children.Add(Section("Individueller Tasten-Editor (FUN68 ISO HE · 69 Tasten)"));
            p.Children.Add(BuildPerKeyEditorCard(s));
        }

        // ---- ONBOARD HARDWARE-EFFEKTE (MonsGeek / FUN68) ----
        if (string.Equals(s.KeyboardRgbMode, "hw_effect", StringComparison.OrdinalIgnoreCase))
        {
            p.Children.Add(Section("Hardware-Effekte (direkt auf der Tastatur)"));
            var fxWrap = new WrapPanel { Margin = new Thickness(0, 8, 0, 6) };
            foreach (var (fxId, fxName, fxDesc) in KeyboardRgbEngine.HardwareEffects)
            {
                bool sel = s.KeyboardRgbHwEffect == fxId;
                var fxCard = new Border
                {
                    Width = 158, Padding = new Thickness(10, 8, 10, 8), Margin = new Thickness(0, 0, 8, 8),
                    CornerRadius = new CornerRadius(10), Cursor = Cursors.Hand,
                    Background = sel ? (Brush)Application.Current.Resources["AccentSoftBrush"] : new SolidColorBrush(Color.FromArgb(0x12, 255, 255, 255)),
                    BorderThickness = new Thickness(sel ? 1.5 : 1),
                    BorderBrush = sel ? (Brush)Application.Current.Resources["AccentBrush"] : new SolidColorBrush(Color.FromArgb(0x1E, 255, 255, 255)),
                    Child = new StackPanel
                    {
                        Children =
                        {
                            new TextBlock { Text = fxName, FontSize = 12.5, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White },
                            new TextBlock { Text = fxDesc, FontSize = 10.5, Foreground = Subtle, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 2, 0, 0) }
                        }
                    }
                };
                fxCard.MouseLeftButtonUp += (_, _) =>
                {
                    s.KeyboardRgbEnabled = true;
                    s.KeyboardRgbHwEffect = fxId;
                    Changed();
                    KeyboardRgbEngine.Apply();
                    RefreshPage("keyboard");
                };
                fxWrap.Children.Add(fxCard);
            }
            p.Children.Add(Card(
                fxWrap,
                Row("Regenbogen-Farbzyklus (Dazzle)", "An = buntes Spektrum · Aus = nutzt deine eigene Hauptfarbe unten",
                    Toggle(s.KeyboardRgbHwDazzle, v => { s.KeyboardRgbHwDazzle = v; KeyboardRgbEngine.Apply(); RefreshPage("keyboard"); }), "\uE790")));
        }

        // ---- Verlauf-Vorlagen (für Verlauf & Audio-Reaktiv) ----
        if (s.KeyboardRgbMode is "gradient" or "audio")
        {
            p.Children.Add(Section("Verlauf-Vorlagen"));
            var gradWrap = new WrapPanel { Margin = new Thickness(0, 8, 0, 10) };
            foreach (var (gKey, gName, gStops) in RgbEngine.GradientPresets)
            {
                bool sel = string.Equals(s.KeyboardRgbGradientPreset, gKey, StringComparison.OrdinalIgnoreCase);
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
                    Theme.TryParse(s.KeyboardRgbColor1, out var c1);
                    Theme.TryParse(s.KeyboardRgbColor2, out var c2);
                    swatchBrush = Theme.Frozen(new LinearGradientBrush(c1, c2, new Point(0, 0), new Point(1, 0)));
                }

                var gCard = new Border
                {
                    Width = 158, Padding = new Thickness(10, 9, 10, 9), Margin = new Thickness(0, 0, 10, 10),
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
                    s.KeyboardRgbEnabled = true;
                    s.KeyboardRgbGradientPreset = gKey;
                    Changed();
                    KeyboardRgbEngine.Apply();
                    RefreshPage("keyboard");
                };
                gradWrap.Children.Add(gCard);
            }
            p.Children.Add(Card(gradWrap));
        }

        // ---- Farbauswahl ----
        bool showColor1 = s.KeyboardRgbMode is "static" or "breathing"
                          || (s.KeyboardRgbMode is "gradient" or "audio" && s.KeyboardRgbGradientPreset == "custom")
                          || (s.KeyboardRgbMode == "hw_effect" && !s.KeyboardRgbHwDazzle);
        bool showColor2 = s.KeyboardRgbMode == "breathing"
                          || (s.KeyboardRgbMode is "gradient" or "audio" && s.KeyboardRgbGradientPreset == "custom");
        if (showColor1)
        {
            p.Children.Add(Section("Farben"));
            var colorRows = new List<UIElement>
            {
                Row(showColor2 ? "Farbe 1" : "Hauptfarbe", "Schnellfarbe wählen oder beliebigen Hex-Code eingeben",
                    RgbColorPicker(s.KeyboardRgbColor1, hex => { s.KeyboardRgbColor1 = hex; s.KeyboardRgbEnabled = true; Changed(); KeyboardRgbEngine.Apply(); RefreshPage("keyboard"); }))
            };
            if (showColor2)
            {
                colorRows.Add(Row("Farbe 2", "Zweite Farbe für Verlauf / Atem-Wechsel",
                    RgbColorPicker(s.KeyboardRgbColor2, hex => { s.KeyboardRgbColor2 = hex; s.KeyboardRgbEnabled = true; Changed(); KeyboardRgbEngine.Apply(); RefreshPage("keyboard"); })));
            }
            p.Children.Add(Card(colorRows.ToArray()));
        }

        // ---- Helligkeit & Tempo ----
        p.Children.Add(Section("Helligkeit & Geschwindigkeit"));
        p.Children.Add(Card(
            Row("Helligkeit", "Gesamthelligkeit der Tastatur-LEDs",
                SliderBox(0.05, 1.0, s.KeyboardRgbBrightness, v => $"{v * 100:0} %", v => { s.KeyboardRgbBrightness = v; KeyboardRgbEngine.Apply(); }), "\uE706"),
            Row("Effekt-Geschwindigkeit", "Wie schnell Effekte, Verläufe und Atmen laufen",
                SliderBox(0.2, 3.0, s.KeyboardRgbSpeed, v => $"{v:0.0}×", v => { s.KeyboardRgbSpeed = v; KeyboardRgbEngine.Apply(); }), "\uEC4A")));

        // ---- Live Gaming Mode ----
        p.Children.Add(Section("Live-Gaming-Mode (Passend zum Spiel in Echtzeit)"));
        p.Children.Add(Card(
            Row("Automatisch beim Zocken aktivieren",
                "Erkennt Vollbild-Spiele automatisch und passt deine Tastatur live im RAM (ohne Flash-Verschleiß) an die Spiel-Farben an",
                Toggle(s.KeyboardRgbGamingAutoSwitch, v => { s.KeyboardRgbGamingAutoSwitch = v; KeyboardRgbEngine.Apply(); }), "\uE7FC"),
            Row("Farb-Intensität (Sättigung)", "Verstärkt Explosionen, Fähigkeiten, Neon und Himmelsfarben auf den Tasten",
                SliderBox(0.8, 2.2, s.KeyboardRgbGamingSaturation, v => $"{v:0.0}×", v => { s.KeyboardRgbGamingSaturation = v; KeyboardRgbEngine.Apply(); }), "\uE790"),
            Row("Übergangs-Weichheit", "Niedrig = blitzschnelle Reaktion · Hoch = besonders sanfte Farbübergänge",
                SliderBox(0.1, 0.8, s.KeyboardRgbGamingSmoothness, v => $"{v * 100:0} %", v => { s.KeyboardRgbGamingSmoothness = v; KeyboardRgbEngine.Apply(); }), "\uE945")));

        return p;
    }

    /// <summary>Interaktiver visueller 68-Tasten-Per-Key-Editor für das MonsGeek FUN68 ISO HE (mit Drag-Malen &amp; Schnellvorlagen).</summary>
    Border BuildPerKeyEditorCard(ShellSettings s)
    {
        s.KeyboardRgbPerKeyColors ??= new Dictionary<string, string>();
        var keys = KeyboardRgbEngine.KeysForLayout(s.KeyboardRgbLayout).ToArray();
        const double unit = 41.0;
        const double gap = 3.0;
        var keyBorders = new Dictionary<string, Border>();
        bool isPainting = false;
        bool isErasing = false;

        var canvas = new Canvas
        {
            Width = 16.0 * unit,
            Height = 5.0 * unit,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 8, 0, 8)
        };

        void UpdateKeyVisual(string keyId, Border border)
        {
            Color col = Color.FromRgb(0x1C, 0x1E, 0x2A);
            bool lit = s.KeyboardRgbPerKeyColors.TryGetValue(keyId, out var hex)
                       && Theme.TryParse(hex, out var parsed)
                       && (parsed.R > 6 || parsed.G > 6 || parsed.B > 6);
            if (lit)
            {
                Theme.TryParse(s.KeyboardRgbPerKeyColors[keyId], out col);
                border.Background = new SolidColorBrush(Color.FromArgb(0xCC, col.R, col.G, col.B));
                border.BorderBrush = new SolidColorBrush(Color.FromRgb(
                    (byte)Math.Min(255, col.R + 55),
                    (byte)Math.Min(255, col.G + 55),
                    (byte)Math.Min(255, col.B + 55)));
                if (border.Child is TextBlock tb)
                {
                    double lum = 0.299 * col.R + 0.587 * col.G + 0.114 * col.B;
                    tb.Foreground = lum > 165 ? Brushes.Black : Brushes.White;
                }
            }
            else
            {
                border.Background = new SolidColorBrush(Color.FromRgb(0x18, 0x1A, 0x24));
                border.BorderBrush = new SolidColorBrush(Color.FromArgb(0x38, 255, 255, 255));
                if (border.Child is TextBlock tb) tb.Foreground = new SolidColorBrush(Color.FromArgb(0xAA, 255, 255, 255));
            }
        }

        void PaintKey(string keyId, bool erase)
        {
            string targetHex = erase ? "#000000" : (Theme.TryParse(s.KeyboardRgbBrushColor, out _) ? s.KeyboardRgbBrushColor : "#00E5FF");
            s.KeyboardRgbPerKeyColors[keyId] = targetHex;
            if (keyBorders.TryGetValue(keyId, out var b)) UpdateKeyVisual(keyId, b);
            Changed();
        }

        canvas.MouseLeave += (_, _) => { isPainting = false; isErasing = false; };
        canvas.PreviewMouseUp += (_, _) => { isPainting = false; isErasing = false; };

        foreach (var k in keys)
        {
            double x = k.X * unit;
            double y = k.Row * unit;
            double w = k.Width * unit - gap;
            double h = k.Height * unit - gap;

            var lbl = new TextBlock
            {
                Text = k.LabelFor(s.KeyboardRgbLayout),
                FontSize = k.LabelFor(s.KeyboardRgbLayout).Length > 3 ? 9.5 : 11,
                FontWeight = FontWeights.SemiBold,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                IsHitTestVisible = false
            };

            var cap = new Border
            {
                Width = Math.Max(22, w),
                Height = Math.Max(22, h),
                CornerRadius = new CornerRadius(6),
                BorderThickness = new Thickness(1.2),
                Cursor = Cursors.Hand,
                ToolTip = $"{k.LabelFor(s.KeyboardRgbLayout)} (Links-Klick/Ziehen = Färben · Rechts-Klick = Aus)",
                Child = lbl
            };

            UpdateKeyVisual(k.Id, cap);
            cap.MouseLeftButtonDown += (_, e) => { isPainting = true; isErasing = false; PaintKey(k.Id, false); e.Handled = true; };
            cap.MouseRightButtonDown += (_, e) => { isPainting = true; isErasing = true; PaintKey(k.Id, true); e.Handled = true; };
            cap.MouseEnter += (_, _) => { if (isPainting) PaintKey(k.Id, isErasing); };

            Canvas.SetLeft(cap, x);
            Canvas.SetTop(cap, y);
            canvas.Children.Add(cap);
            keyBorders[k.Id] = cap;
        }

        var boardFrame = new Border
        {
            CornerRadius = new CornerRadius(14),
            Padding = new Thickness(12, 10, 12, 10),
            Margin = new Thickness(0, 6, 0, 8),
            Background = new SolidColorBrush(Color.FromArgb(0xB8, 0x0B, 0x0D, 0x14)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x32, 255, 255, 255)),
            BorderThickness = new Thickness(1),
            Child = new Viewbox { Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly, Child = canvas }
        };

        void RefreshAllCaps()
        {
            foreach (var (id, b) in keyBorders) UpdateKeyVisual(id, b);
            Changed();
        }

        // Schnell-Vorlagen für Per-Key
        var presetBar = new WrapPanel { Margin = new Thickness(0, 4, 0, 2) };
        void AddPresetBtn(string text, Action act, bool accent = false)
        {
            var b = Btn(text, act, accent: accent);
            b.Padding = new Thickness(11, 6, 11, 6);
            b.Margin = new Thickness(0, 0, 6, 6);
            presetBar.Children.Add(b);
        }

        AddPresetBtn("Auf Tastatur übertragen", () =>
        {
            s.KeyboardRgbEnabled = true;
            s.KeyboardRgbMode = "perkey";
            SaveNow();
            KeyboardRgbEngine.UploadPerKeyNow();
        }, accent: true);

        AddPresetBtn("Gaming-Zonen", () =>
        {
            foreach (var k in keys)
            {
                s.KeyboardRgbPerKeyColors[k.Id] = k.Id switch
                {
                    "w" or "a" or "s" or "d" => "#00E5FF",
                    "esc" => "#FF1744",
                    "up" or "down" or "left" or "right" => "#FF4081",
                    "1" or "2" or "3" or "4" or "5" or "6" or "7" or "8" or "9" or "0" => "#7C5CFF",
                    "space" or "lshift_iso" or "lshift_ansi" or "lctrl" or "lalt" or "tab" => "#BF5AF2",
                    _ => "#1C2455"
                };
            }
            RefreshAllCaps();
            KeyboardRgbEngine.UploadPerKeyNow();
        });

        AddPresetBtn("WASD + Pfeile", () =>
        {
            foreach (var k in keys)
            {
                s.KeyboardRgbPerKeyColors[k.Id] = k.Id is "w" or "a" or "s" or "d" or "up" or "down" or "left" or "right" or "esc"
                    ? s.KeyboardRgbBrushColor
                    : "#101222";
            }
            RefreshAllCaps();
            KeyboardRgbEngine.UploadPerKeyNow();
        });

        AddPresetBtn("Verlauf auf Tasten", () =>
        {
            var stops = RgbEngine.GradientPresets.FirstOrDefault(p =>
                string.Equals(p.Key, s.KeyboardRgbGradientPreset, StringComparison.OrdinalIgnoreCase)).Stops;
            if (stops == null || stops.Length < 2)
                stops = [RgbEngine.ParseOrDefault(s.KeyboardRgbColor1, Color.FromRgb(0xBF, 0x5A, 0xF2)), RgbEngine.ParseOrDefault(s.KeyboardRgbColor2, Color.FromRgb(0x38, 0xC6, 0xF4))];

            foreach (var k in keys)
            {
                double t = Math.Clamp((k.X + k.Width * 0.5) / 16.0, 0, 0.99);
                var c = RgbEngine.SampleGradient(stops, t * 0.85);
                s.KeyboardRgbPerKeyColors[k.Id] = $"#{c.R:X2}{c.G:X2}{c.B:X2}";
            }
            RefreshAllCaps();
            KeyboardRgbEngine.UploadPerKeyNow();
        });

        AddPresetBtn("Alle mit Pinselfarbe", () =>
        {
            string targetHex = Theme.TryParse(s.KeyboardRgbBrushColor, out _) ? s.KeyboardRgbBrushColor : "#00E5FF";
            foreach (var k in keys) s.KeyboardRgbPerKeyColors[k.Id] = targetHex;
            RefreshAllCaps();
        });

        AddPresetBtn("Alle aus", () =>
        {
            foreach (var k in keys) s.KeyboardRgbPerKeyColors[k.Id] = "#000000";
            RefreshAllCaps();
        });

        return Card(
            Row("Layout-Ansicht", "Wähle dein physisches Layout (FUN68 ISO DE = QWERTZ mit <>| & großer Enter-Taste)",
                Segmented([("iso_de", "ISO-DE (FUN68)"), ("iso_uk", "ISO-UK"), ("ansi", "ANSI")], (s.KeyboardRgbLayout ?? "iso_de").ToLowerInvariant(), v => s.KeyboardRgbLayout = v, "keyboard")),
            Row("Pinselfarbe", "Links-Klick oder Ziehen färbt Tasten · Rechts-Klick schaltet einzelne Tasten aus",
                RgbColorPicker(s.KeyboardRgbBrushColor, hex => { s.KeyboardRgbBrushColor = hex; Changed(); RefreshPage("keyboard"); })),
            boardFrame,
            presetBar);
    }
}
