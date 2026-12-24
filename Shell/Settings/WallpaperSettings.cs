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
    string? _newScheduleFile;
    System.Threading.CancellationTokenSource? _ytCts;
    string _ytLastUrl = "";
    string? _selectedMonitorId;

    FrameworkElement WallpaperPage()
    {
        var p = Page("Hintergrund", "Bild oder Video anklicken – fertig. Alles Weitere findest du in den Bereichen darunter.");
        var s = Config.Current;

        var monitors = MonitorHelper.GetMonitors();
        var selectedMon = monitors.FirstOrDefault(m => string.Equals(m.DeviceName, _selectedMonitorId, StringComparison.OrdinalIgnoreCase))
                          ?? monitors.FirstOrDefault(m => m.IsPrimary)
                          ?? monitors[0];
        _selectedMonitorId = selectedMon.DeviceName;
        bool isPrimary = selectedMon.IsPrimary;
        var prof = s.Monitor(selectedMon.DeviceName, isPrimary);
        string layoutMode = (s.MonitorLayoutMode ?? "per-monitor").ToLowerInvariant();
        bool editPrimaryWallpaper = isPrimary || layoutMode is "span" or "clone";

        void ApplyAll()
        {
            SaveNow();
            App.Current.ApplySettings();
            RefreshPage("wallpaper");
        }

        void Use(string? file)
        {
            if (editPrimaryWallpaper)
            {
                s.WallpaperFile = file;
                s.WallpaperRandomEnabled = false;
                var prim = MonitorHelper.PrimaryMonitor();
                var primProf = s.Monitor(prim.DeviceName, isPrimary: true);
                if (!string.IsNullOrWhiteSpace(file))
                {
                    s.WallpaperEnabled = true;
                    if (primProf.IsOff) primProf.Mode = "wallpaper";
                    primProf.WallpaperSource = "custom";
                }
                primProf.WallpaperFile = file;
            }
            else
            {
                prof.WallpaperFile = file;
                prof.WallpaperRandomEnabled = false;
                if (!string.IsNullOrWhiteSpace(file))
                {
                    if (prof.IsOff) prof.Mode = "wallpaper";
                    prof.WallpaperSource = "custom";
                }
                else
                {
                    prof.WallpaperSource = "none";
                }
            }
            ApplyAll();
        }

        // Bildschirm-Einstellungen werden hier gebaut, stehen aber erst am Ende der Seite: zuerst kommt das Bild.
        var screens = new StackPanel();
        FrameworkElement Finish()
        {
            foreach (var part in screens.Children.Cast<UIElement>().ToArray())
            {
                screens.Children.Remove(part);
                p.Children.Add(part);
            }
            return p;
        }

        if (monitors.Length > 1 && layoutMode == "per-monitor")
        {
            var pick = new WrapPanel { Margin = new Thickness(0, 0, 0, 12) };
            foreach (var m in monitors)
            {
                var b = Btn(m.ShortName, () => { _selectedMonitorId = m.DeviceName; RefreshPage("wallpaper"); }, accent: m.DeviceName == selectedMon.DeviceName);
                b.Margin = new Thickness(0, 0, 8, 4);
                pick.Children.Add(b);
            }
            p.Children.Add(pick);
        }

        // ---- 1. Multi-Monitor-Übersicht ----
        string screenSuffix = monitors.Length > 1 ? $" ({selectedMon.ShortName})" : "";
        screens.Children.Add(Section("Bildschirme"));
        var monitorRows = new List<UIElement>
        {
            Row("Angeschlossene Bildschirme",
                monitors.Length > 1
                    ? $"{monitors.Length} Bildschirme erkannt · Klicke auf einen Bildschirm, um Hintergrund, Widgets und Apps genau für ihn einzustellen."
                    : $"1 Bildschirm erkannt ({selectedMon.ResolutionLabel}) · Schließe weitere Monitore an, um jeden einzeln zu steuern.",
                Buttons(
                    Btn("Identifizieren", MonitorHelper.ShowIdentifyOverlays),
                    Btn("Neu erkennen", () => RefreshPage("wallpaper"))),
                "\uE7F4"),
            BuildMonitorLayoutStage(monitors, selectedMon),
            Row("Multi-Monitor-Modus",
                layoutMode switch
                {
                    "clone" => "Alle aktiven Bildschirme zeigen denselben Hintergrund wie der Hauptmonitor.",
                    "span" => "Ein einziger Hintergrund erstreckt sich nahtlos über alle angeschlossenen Bildschirme.",
                    _ => "Jeder Bildschirm hat eigene Einstellungen für Hintergrund, Widgets und Desktop-Apps."
                },
                Segmented(
                    [("per-monitor", "Pro Bildschirm"), ("clone", "Alle gleich (Klonen)"), ("span", "Über alle spannen")],
                    layoutMode,
                    v =>
                    {
                        s.MonitorLayoutMode = v;
                        if (v is "clone" or "span")
                        {
                            foreach (var m in monitors)
                            {
                                var mp = s.Monitor(m.DeviceName, m.IsPrimary);
                                if (mp.IsOff && (v == "clone" || m.IsPrimary))
                                {
                                    mp.Mode = "wallpaper";
                                    if (m.IsPrimary) { s.WallpaperEnabled = true; mp.WallpaperSource = "custom"; }
                                }
                            }
                        }
                        SaveNow();
                        App.Current.ApplySettings();
                    },
                    "wallpaper"),
                "\uE7F8")
        };

        if (monitors.Length > 1)
        {
            var presetMainOnly = Btn("Nur Hauptmonitor", () =>
            {
                s.MonitorLayoutMode = "per-monitor";
                foreach (var m in monitors)
                {
                    var mp = s.Monitor(m.DeviceName, m.IsPrimary);
                    if (m.IsPrimary)
                    {
                        mp.Mode = "full"; mp.ShowWidgets = true; mp.ShowDesktopApps = true;
                        mp.WallpaperSource = "custom"; s.WallpaperEnabled = true;
                    }
                    else
                    {
                        mp.Mode = "off"; mp.ShowWidgets = false; mp.ShowDesktopApps = false;
                    }
                }
                ApplyAll();
            });
            var presetMainFullSubWall = Btn("Haupt = Voll · Neben = Nur Hintergrund", () =>
            {
                s.MonitorLayoutMode = "per-monitor";
                foreach (var m in monitors)
                {
                    var mp = s.Monitor(m.DeviceName, m.IsPrimary);
                    if (m.IsPrimary)
                    {
                        mp.Mode = "full"; mp.ShowWidgets = true; mp.ShowDesktopApps = true;
                        mp.WallpaperSource = "custom"; s.WallpaperEnabled = true;
                    }
                    else
                    {
                        mp.Mode = "wallpaper"; mp.ShowWidgets = false; mp.ShowDesktopApps = false;
                        if (string.Equals(mp.WallpaperSource, "none", StringComparison.OrdinalIgnoreCase))
                            mp.WallpaperSource = string.IsNullOrWhiteSpace(mp.WallpaperFile) ? "clone" : "custom";
                    }
                }
                ApplyAll();
            }, accent: true);
            var presetAllFull = Btn("Alle vollständig", () =>
            {
                s.MonitorLayoutMode = "per-monitor";
                foreach (var m in monitors)
                {
                    var mp = s.Monitor(m.DeviceName, m.IsPrimary);
                    mp.Mode = "full"; mp.ShowWidgets = true; mp.ShowDesktopApps = true;
                    if (m.IsPrimary) { mp.WallpaperSource = "custom"; s.WallpaperEnabled = true; }
                    else if (string.Equals(mp.WallpaperSource, "none", StringComparison.OrdinalIgnoreCase))
                        mp.WallpaperSource = string.IsNullOrWhiteSpace(mp.WallpaperFile) ? "clone" : "custom";
                }
                ApplyAll();
            });
            var presetWrap = new WrapPanel { Margin = new Thickness(0, 8, 0, 2) };
            presetMainFullSubWall.Margin = new Thickness(0, 2, 8, 4);
            presetMainOnly.Margin = new Thickness(0, 2, 8, 4);
            presetAllFull.Margin = new Thickness(0, 2, 0, 4);
            presetWrap.Children.Add(presetMainFullSubWall);
            presetWrap.Children.Add(presetMainOnly);
            presetWrap.Children.Add(presetAllFull);
            monitorRows.Add(Row("Schnell-Vorlagen", "Ein Klick für typische Multi-Monitor-Setups", null, "\uE945", content: presetWrap));
        }

        screens.Children.Add(Card(monitorRows.ToArray()));

        // ---- 2. Konfiguration für den ausgewählten Bildschirm ----
        screens.Children.Add(Section("Widgets & Apps auf dem Bildschirm" + screenSuffix));

        var monModeRows = new List<UIElement>
        {
            Row($"Modus für {selectedMon.ShortName}",
                prof.Mode.ToLowerInvariant() switch
                {
                    "off" => "FancyEngine ist auf diesem Bildschirm aus (Windows-Standard, keine Widgets/Apps).",
                    "wallpaper" => "Nur animierter Hintergrund auf diesem Bildschirm – keine Widgets und keine Desktop-Apps.",
                    _ => "Vollständiger FancyEngine-Desktop: Hintergrund, Widgets und Desktop-Apps frei konfigurierbar."
                },
                Segmented(
                    [("full", "Vollständig"), ("wallpaper", "Nur Hintergrund"), ("off", "Aus")],
                    prof.Mode.ToLowerInvariant(),
                    v =>
                    {
                        prof.Mode = v;
                        if (v == "full")
                        {
                            prof.ShowWidgets = true;
                            prof.ShowDesktopApps = true;
                            if (isPrimary) { s.WallpaperEnabled = true; prof.WallpaperSource = "custom"; }
                            else if (string.Equals(prof.WallpaperSource, "none", StringComparison.OrdinalIgnoreCase))
                                prof.WallpaperSource = "custom";
                        }
                        else if (v == "wallpaper")
                        {
                            prof.ShowWidgets = false;
                            prof.ShowDesktopApps = false;
                            if (isPrimary) { s.WallpaperEnabled = true; prof.WallpaperSource = "custom"; }
                            else if (string.Equals(prof.WallpaperSource, "none", StringComparison.OrdinalIgnoreCase))
                                prof.WallpaperSource = "custom";
                        }
                        else
                        {
                            prof.ShowWidgets = false;
                            prof.ShowDesktopApps = false;
                            if (isPrimary) s.WallpaperEnabled = false;
                        }
                        SaveNow();
                        App.Current.ApplySettings();
                    },
                    "wallpaper"),
                "\uE7F4")
        };

        if (!prof.IsOff)
        {
            if (isPrimary)
            {
                monModeRows.Add(Row("Custom Hintergrund aktiv",
                    s.WallpaperEnabled
                        ? "FancyEngine-Hintergrund ist auf diesem Bildschirm eingeschaltet (Video, Szene, Web, YouTube oder Bild)."
                        : "Pausiert – aktuell läuft der Windows-Standard-Hintergrund.",
                    Toggle(s.WallpaperEnabled, v =>
                    {
                        s.WallpaperEnabled = v;
                        prof.WallpaperSource = v ? "custom" : "none";
                        ApplyAll();
                    }), ""));
            }
            else if (layoutMode == "per-monitor")
            {
                monModeRows.Add(Row("Hintergrund-Quelle",
                    prof.WallpaperSource.ToLowerInvariant() switch
                    {
                        "clone" => "Zeigt automatisch denselben Hintergrund wie der Hauptmonitor.",
                        "none" => "Kein FancyEngine-Hintergrund (Windows-Standard bleibt sichtbar).",
                        _ => "Eigener unabhängiger Hintergrund nur für diesen Bildschirm (unten wählen)."
                    },
                    Segmented(
                        [("custom", "Eigener Hintergrund"), ("clone", "Wie Hauptmonitor"), ("none", "Windows-Standard")],
                        prof.WallpaperSource.ToLowerInvariant(),
                        v =>
                        {
                            prof.WallpaperSource = v;
                            SaveNow();
                            WallpaperEngine.Apply();
                        },
                        "wallpaper"),
                    ""));
            }

            monModeRows.Add(Row("Widgets auf diesem Bildschirm",
                prof.AllowsWidgets
                    ? "Widgets können auf diesem Bildschirm angezeigt und platziert werden."
                    : "Aus – auf diesem Bildschirm werden keine Widgets angezeigt.",
                Toggle(prof.AllowsWidgets, v =>
                {
                    if (v) { prof.Mode = "full"; prof.ShowWidgets = true; }
                    else { prof.ShowWidgets = false; if (!prof.ShowDesktopApps) prof.Mode = "wallpaper"; }
                    ApplyAll();
                }), ""));

            monModeRows.Add(Row("Desktop-Apps auf diesem Bildschirm",
                prof.AllowsDesktopApps
                    ? "Desktop-App-Symbole können auf diesem Bildschirm liegen."
                    : "Aus – auf diesem Bildschirm werden keine Desktop-Apps angezeigt.",
                Toggle(prof.AllowsDesktopApps, v =>
                {
                    if (v) { prof.Mode = "full"; prof.ShowDesktopApps = true; }
                    else { prof.ShowDesktopApps = false; if (!prof.ShowWidgets) prof.Mode = "wallpaper"; }
                    ApplyAll();
                }), ""));
        }

        screens.Children.Add(Card(monModeRows.ToArray()));

        // ---- 2b. Widgets pro Bildschirm ----
        if (prof.AllowsWidgets)
        {
            var moveAllWidgets = Btn("Alle aktiven hierher", () =>
            {
                foreach (var (wKey, _, _) in App.WidgetTypes)
                {
                    var wc = s.Widget(wKey);
                    if (!wc.Enabled) continue;
                    wc.MonitorId = selectedMon.DeviceName;
                    wc.X = wc.Y = null;
                }
                ApplyAll();
            });
            var resetMonWidgets = Btn("Positionen zurücksetzen", () =>
            {
                App.Current.ResetWidgetPositions(selectedMon.DeviceName);
                RefreshPage("wallpaper");
            });

            var widgetChips = new WrapPanel { Margin = new Thickness(0, 6, 0, 10) };
            foreach (var (wKey, wName, _) in App.WidgetTypes)
            {
                var wc = s.Widget(wKey);
                var wMon = MonitorHelper.ResolveMonitor(wc.MonitorId);
                bool onThisMon = wc.Enabled && MonitorHelper.SameMonitor(wc.MonitorId, selectedMon.DeviceName);
                string chipText = onThisMon
                    ? $"✓ {wName}"
                    : (wc.Enabled ? $"{wName} (B{wMon.Index})" : wName);
                var chip = Btn(chipText, () =>
                {
                    if (onThisMon)
                    {
                        wc.Enabled = false;
                    }
                    else
                    {
                        wc.Enabled = true;
                        wc.MonitorId = selectedMon.DeviceName;
                        wc.X = wc.Y = null;
                    }
                    ApplyAll();
                }, accent: onThisMon);
                chip.Padding = new Thickness(12, 6, 12, 6);
                chip.Margin = new Thickness(0, 3, 6, 3);
                chip.ToolTip = onThisMon
                    ? $"Aktiv auf {selectedMon.ShortName} · Klicken zum Ausschalten"
                    : (wc.Enabled
                        ? $"Aktuell auf {wMon.ShortName} · Klicken zum Verschieben auf {selectedMon.ShortName}"
                        : $"Aus · Klicken zum Einschalten auf {selectedMon.ShortName}");
                widgetChips.Children.Add(chip);
            }

            var widgetHeaderActions = new WrapPanel { Margin = new Thickness(0, 8, 0, 2) };
            moveAllWidgets.Margin = new Thickness(0, 0, 8, 4);
            resetMonWidgets.Margin = new Thickness(0, 0, 0, 4);
            widgetHeaderActions.Children.Add(moveAllWidgets);
            widgetHeaderActions.Children.Add(resetMonWidgets);

            screens.Children.Add(Card(
                Row($"Widgets auf {selectedMon.ShortName}",
                    "Klicke ein Widget an, um es auf diesem Bildschirm einzuschalten, hierher zu holen oder auszuschalten.",
                    null, "", content: widgetHeaderActions),
                widgetChips));
        }

        // ---- 2c. Desktop-Apps pro Bildschirm ----
        if (prof.AllowsDesktopApps)
        {
            var addAppOnMon = Btn("App hier hinzufügen …", () =>
            {
                var d = new OpenFileDialog
                {
                    Title = $"Desktop-App für {selectedMon.ShortName} wählen",
                    Filter = "Programme & Verknüpfungen|*.exe;*.lnk;*.url;*.bat;*.cmd|Alle Dateien|*.*"
                };
                if (d.ShowDialog(this) != true) return;
                var name = System.IO.Path.GetFileNameWithoutExtension(d.FileName);
                App.Current.AddDesktopApp(name, d.FileName, selectedMon.DeviceName);
                RefreshPage("wallpaper");
            }, accent: true);
            var moveAllApps = Btn("Alle Apps hierher", () =>
            {
                foreach (var a in s.DesktopApps)
                {
                    a.MonitorId = selectedMon.DeviceName;
                    var wc = s.Widget("icon:" + a.Id);
                    wc.MonitorId = selectedMon.DeviceName;
                    wc.X = wc.Y = null;
                }
                ApplyAll();
            });
            var manageApps = Btn("Alle Apps →", () => ShowPage("apps"));

            var appChips = new WrapPanel { Margin = new Thickness(0, 6, 0, 10) };
            if (s.DesktopApps.Count == 0)
            {
                appChips.Children.Add(new TextBlock
                {
                    Text = "Noch keine Desktop-Apps angelegt. Klicke auf „App hier hinzufügen …“ oder importiere sie im Tab „Desktop-Apps“.",
                    FontSize = 12.5, Foreground = Subtle, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(2, 2, 2, 4)
                });
            }
            else
            {
                foreach (var app in s.DesktopApps.ToList())
                {
                    var aMon = MonitorHelper.ResolveMonitor(app.MonitorId);
                    bool onThisMon = MonitorHelper.SameMonitor(app.MonitorId, selectedMon.DeviceName);
                    string chipText = onThisMon ? $"✓ {app.Name}" : $"{app.Name} (B{aMon.Index})";
                    var chip = Btn(chipText, () =>
                    {
                        if (!onThisMon)
                        {
                            app.MonitorId = selectedMon.DeviceName;
                            var wc = s.Widget("icon:" + app.Id);
                            wc.MonitorId = selectedMon.DeviceName;
                            wc.X = wc.Y = null;
                            ApplyAll();
                        }
                        else if (monitors.Length > 1)
                        {
                            var other = monitors.FirstOrDefault(m => !MonitorHelper.SameMonitor(m.DeviceName, selectedMon.DeviceName)
                                                                     && s.Monitor(m.DeviceName, m.IsPrimary).AllowsDesktopApps);
                            if (other != null)
                            {
                                app.MonitorId = other.DeviceName;
                                var wc = s.Widget("icon:" + app.Id);
                                wc.MonitorId = other.DeviceName;
                                wc.X = wc.Y = null;
                                ApplyAll();
                            }
                        }
                    }, accent: onThisMon);
                    chip.Padding = new Thickness(12, 6, 12, 6);
                    chip.Margin = new Thickness(0, 3, 6, 3);
                    chip.ToolTip = onThisMon
                        ? $"Liegt auf {selectedMon.ShortName} · Klicken zum Wechseln auf einen anderen aktiven Monitor"
                        : $"Aktuell auf {aMon.ShortName} · Klicken zum Verschieben auf {selectedMon.ShortName}";
                    appChips.Children.Add(chip);
                }
            }

            var appHeaderActions = new WrapPanel { Margin = new Thickness(0, 8, 0, 2) };
            addAppOnMon.Margin = new Thickness(0, 0, 8, 4);
            moveAllApps.Margin = new Thickness(0, 0, 8, 4);
            manageApps.Margin = new Thickness(0, 0, 0, 4);
            appHeaderActions.Children.Add(addAppOnMon);
            appHeaderActions.Children.Add(moveAllApps);
            appHeaderActions.Children.Add(manageApps);

            screens.Children.Add(Card(
                Row($"Desktop-Apps auf {selectedMon.ShortName}",
                    "Klicke eine App an, um sie diesem Bildschirm zuzuweisen, oder füge eine neue App direkt hier hinzu.",
                    null, "", content: appHeaderActions),
                appChips));
        }

        // ---- 3. Hintergrund-Steuerung für den gewählten Bildschirm ----
        if (prof.IsOff)
        {
            p.Children.Add(Card(Row("Bildschirm ist ausgeschaltet",
                $"FancyEngine verwaltet {selectedMon.ShortName} aktuell nicht. Wähle unter „Widgets & Apps auf dem Bildschirm“ „Nur Hintergrund“ für ein reines animiertes Wallpaper oder „Vollständig“ für Wallpaper + Widgets & Apps.",
                Btn("Nur Hintergrund aktivieren", () =>
                {
                    prof.Mode = "wallpaper";
                    prof.ShowWidgets = false;
                    prof.ShowDesktopApps = false;
                    if (isPrimary) s.WallpaperEnabled = true;
                    prof.WallpaperSource = "custom";
                    ApplyAll();
                }, accent: true), "\uE7F4")));
            return Finish();
        }

        if (!isPrimary && layoutMode == "clone")
        {
            var prim = MonitorHelper.PrimaryMonitor();
            p.Children.Add(Card(Row("Klon-Modus aktiv",
                $"{selectedMon.ShortName} übernimmt automatisch den Hintergrund von {prim.ShortName}. Schalte unter „Bildschirme“ auf „Pro Bildschirm“, um hier ein eigenes Wallpaper zu wählen.",
                Btn($"Zu {prim.ShortName}", () => { _selectedMonitorId = prim.DeviceName; RefreshPage("wallpaper"); }, accent: true), "\uE7F8")));
            return Finish();
        }

        if (!isPrimary && layoutMode == "per-monitor" && string.Equals(prof.WallpaperSource, "clone", StringComparison.OrdinalIgnoreCase))
        {
            p.Children.Add(Card(Row("Klont Hauptmonitor",
                $"{selectedMon.ShortName} zeigt aktuell dasselbe Wallpaper wie Bildschirm 1.",
                Btn("Eigenen Hintergrund wählen", () =>
                {
                    prof.WallpaperSource = "custom";
                    ApplyAll();
                }, accent: true), "")));
            return Finish();
        }

        if (!isPrimary && layoutMode == "per-monitor" && string.Equals(prof.WallpaperSource, "none", StringComparison.OrdinalIgnoreCase))
        {
            p.Children.Add(Card(Row("Windows-Standard auf diesem Bildschirm",
                $"Auf {selectedMon.ShortName} ist kein Custom-Hintergrund aktiv.",
                Btn("Eigenen Hintergrund aktivieren", () =>
                {
                    prof.WallpaperSource = "custom";
                    ApplyAll();
                }, accent: true), "")));
            return Finish();
        }

        if (layoutMode == "span" && monitors.Length > 1)
        {
            p.Children.Add(Card(Row("Span-Modus aktiv",
                $"Der gewählte Hintergrund erstreckt sich nahtlos über alle {monitors.Length} Bildschirme.",
                null, "\uE7F8")));
        }

        string? curSelectedFile = editPrimaryWallpaper ? s.WallpaperFile : prof.WallpaperFile;
        bool curRandomEnabled = editPrimaryWallpaper ? s.WallpaperRandomEnabled : prof.WallpaperRandomEnabled;
        string? curRandomFolder = editPrimaryWallpaper ? s.WallpaperRandomFolder : prof.WallpaperRandomFolder;
        int curRandomMins = editPrimaryWallpaper ? s.WallpaperRandomIntervalMinutes : prof.WallpaperRandomIntervalMinutes;
        string? curActiveFile = WallpaperEngine.GetActiveFile(selectedMon.DeviceName);
        string curActiveSource = WallpaperEngine.GetActiveSourceLabel(selectedMon.DeviceName);

        // ---- YouTube-Link direkt als Hintergrund (sauberes, vollbreites Layout) ----
        var ytUrl = new TextBox { Text = _ytLastUrl, VerticalAlignment = VerticalAlignment.Center };
        var ytHint = new TextBlock
        {
            Text = "YouTube-Link einfügen (z. B. https://www.youtube.com/watch?v=...)",
            Foreground = Subtle, FontSize = 13.5, IsHitTestVisible = false,
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 12, 0),
            Visibility = string.IsNullOrEmpty(_ytLastUrl) ? Visibility.Visible : Visibility.Collapsed
        };
        ytUrl.TextChanged += (_, _) =>
        {
            _ytLastUrl = ytUrl.Text;
            ytHint.Visibility = string.IsNullOrEmpty(ytUrl.Text) ? Visibility.Visible : Visibility.Collapsed;
        };
        var ytInputBox = new Grid { Children = { ytUrl, ytHint } };

        var ytStatus = new TextBlock { FontSize = 12, Foreground = Subtle, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(2, 6, 0, 0), Visibility = Visibility.Collapsed };
        var ytBarFill = new Border { Height = 5, CornerRadius = new CornerRadius(2.5), HorizontalAlignment = HorizontalAlignment.Left, Width = 0 };
        ytBarFill.SetResourceReference(Border.BackgroundProperty, "AccentBarBrush");
        var ytBarWrap = new Grid
        {
            Height = 5, Margin = new Thickness(0, 10, 0, 2), Visibility = Visibility.Collapsed,
            Children = { new Border { Height = 5, CornerRadius = new CornerRadius(2.5), Background = new SolidColorBrush(Color.FromArgb(0x28, 255, 255, 255)) }, ytBarFill }
        };

        Button? ytGo = null;
        Button? ytCancel = null;

        async void StartYtDownload()
        {
            if (_ytCts != null) return;
            var url = ytUrl.Text.Trim();
            if (string.IsNullOrWhiteSpace(url))
            {
                try
                {
                    var clip = Clipboard.GetText()?.Trim();
                    if (YouTubeWallpaper.IsValidUrl(clip)) { ytUrl.Text = url = clip!; }
                }
                catch { }
            }
            if (!YouTubeWallpaper.IsValidUrl(url))
            {
                ytStatus.Visibility = Visibility.Visible;
                ytStatus.Foreground = new SolidColorBrush(Color.FromRgb(0xFF, 0x6B, 0x6B));
                ytStatus.Text = "Bitte einen gültigen YouTube-Link einfügen (youtube.com oder youtu.be).";
                return;
            }

            _ytCts = new System.Threading.CancellationTokenSource();
            ytGo!.IsEnabled = false;
            ytGo.Content = "Lädt …";
            ytCancel!.Visibility = Visibility.Visible;
            ytBarWrap.Visibility = Visibility.Visible;
            ytBarFill.Width = 0;
            ytStatus.Visibility = Visibility.Visible;
            ytStatus.Foreground = Subtle;
            ytStatus.Text = "Starte Download …";

            var prog = new Progress<(double Percent, string Status)>(u =>
            {
                ytStatus.Text = u.Status;
                double maxW = ytBarWrap.ActualWidth > 20 ? ytBarWrap.ActualWidth : 640;
                ytBarFill.Width = Math.Clamp(u.Percent / 100.0, 0, 1) * maxW;
            });

            (bool Ok, string? FilePath, string Message) res;
            try
            {
                res = await YouTubeWallpaper.DownloadAsync(url, s.WallpaperYoutubeQuality, prog, _ytCts.Token);
            }
            catch (Exception ex)
            {
                Config.Log(ex);
                res = (false, null, "Fehler beim Download: " + ex.Message);
            }
            finally
            {
                _ytCts?.Dispose();
                _ytCts = null;
            }
            if (!IsLoaded) return;
            ytGo.IsEnabled = true;
            ytGo.Content = "Als Hintergrund setzen";
            ytCancel.Visibility = Visibility.Collapsed;

            if (res.Ok && res.FilePath != null)
            {
                ytStatus.Foreground = new SolidColorBrush(Color.FromRgb(0x63, 0xE6, 0x8C));
                ytStatus.Text = "✓ " + res.Message;
                _ytLastUrl = "";
                if (editPrimaryWallpaper)
                {
                    s.WallpaperMuted = false;
                    if (s.WallpaperVolume < 0.1) s.WallpaperVolume = 0.65;
                }
                else
                {
                    prof.WallpaperMuted = false;
                    if ((prof.WallpaperVolume ?? s.WallpaperVolume) < 0.1) prof.WallpaperVolume = 0.65;
                }
                Use(res.FilePath);
            }
            else
            {
                ytBarWrap.Visibility = Visibility.Collapsed;
                ytStatus.Foreground = new SolidColorBrush(Color.FromRgb(0xFF, 0x6B, 0x6B));
                ytStatus.Text = res.Message;
            }
        }

        var ytPaste = Btn("Einfügen", () =>
        {
            try
            {
                var clip = Clipboard.GetText()?.Trim();
                if (!string.IsNullOrWhiteSpace(clip)) ytUrl.Text = clip;
            }
            catch { }
        });
        ytPaste.Padding = new Thickness(12, 8, 12, 8);
        ytGo = Btn("Als Hintergrund setzen", StartYtDownload, accent: true);
        ytCancel = Btn("Abbrechen", () => _ytCts?.Cancel());
        ytCancel.Visibility = Visibility.Collapsed;
        ytUrl.KeyDown += (_, e) => { if (e.Key == Key.Enter) StartYtDownload(); };

        var ytInputRow = new Grid { Margin = new Thickness(0, 6, 0, 12) };
        ytInputRow.ColumnDefinitions.Add(new ColumnDefinition());
        ytInputRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        ytInputRow.Children.Add(ytInputBox);
        var ytActions = Buttons(ytPaste, ytGo, ytCancel);
        ytActions.Margin = new Thickness(10, 0, 0, 0);
        Grid.SetColumn(ytActions, 1);
        ytInputRow.Children.Add(ytActions);

        var ytQuality = Segmented([("1080", "1080p"), ("1440", "1440p"), ("2160", "4K")],
            s.WallpaperYoutubeQuality, v => s.WallpaperYoutubeQuality = v, "wallpaper");

        var ytBlock = new StackPanel
        {
            Margin = new Thickness(0, 4, 0, 6),
            Children =
            {
                Row("YouTube-Video als Hintergrund",
                    "Wird lokal mit Tonspur in deine Bibliothek geladen – flüssig, offline & pausiert automatisch bei Spielen",
                    ytQuality, "\uE714"),
                ytInputRow,
                ytBarWrap,
                ytStatus
            }
        };

        int galleryAt = p.Children.Count; // Auswahl und Galerie kommen vor YouTube & Co.
        p.Children.Add(Section("YouTube oder Webseite als Hintergrund"));
        p.Children.Add(Card(ytBlock));

        // ---- Web- & Szenen-Hintergrund (HTML5 / WebGL / Wallpaper-Engine-Szene .pkg) ----
        var webWallUrl = new TextBox { VerticalAlignment = VerticalAlignment.Center };
        var webWallHint = new TextBlock
        {
            Text = "Web-Wallpaper-URL einfügen (z. B. https://... für interaktive HTML5/WebGL-Hintergründe)",
            Foreground = Subtle, FontSize = 13, IsHitTestVisible = false,
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 12, 0)
        };
        webWallUrl.TextChanged += (_, _) => webWallHint.Visibility = string.IsNullOrEmpty(webWallUrl.Text) ? Visibility.Visible : Visibility.Collapsed;
        var webWallBox = new Grid { Children = { webWallUrl, webWallHint } };
        var webWallMsg = new TextBlock { FontSize = 12, Foreground = new SolidColorBrush(Color.FromRgb(0xFF, 0x6B, 0x6B)), Margin = new Thickness(2, 6, 0, 0), Visibility = Visibility.Collapsed };

        void AddWebUrlWallpaper()
        {
            var raw = webWallUrl.Text.Trim();
            if (string.IsNullOrWhiteSpace(raw))
            {
                webWallMsg.Text = "Bitte zuerst eine Web-Wallpaper-URL einfügen.";
                webWallMsg.Visibility = Visibility.Visible;
                return;
            }
            if (!raw.StartsWith("http://", StringComparison.OrdinalIgnoreCase) && !raw.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                raw = "https://" + raw;
            if (!Uri.TryCreate(raw, UriKind.Absolute, out var webUri) || string.IsNullOrWhiteSpace(webUri.Host))
            {
                webWallMsg.Text = "Ungültige URL.";
                webWallMsg.Visibility = Visibility.Visible;
                return;
            }
            var manifest = SceneWallpaper.CreateWebUrlEntry(webUri.ToString());
            webWallUrl.Text = "";
            webWallMsg.Visibility = Visibility.Collapsed;
            if (editPrimaryWallpaper)
            {
                s.WallpaperMuted = false;
                if (s.WallpaperVolume < 0.1) s.WallpaperVolume = 0.65;
            }
            else
            {
                prof.WallpaperMuted = false;
                if ((prof.WallpaperVolume ?? s.WallpaperVolume) < 0.1) prof.WallpaperVolume = 0.65;
            }
            Use(manifest);
        }

        var addWebUrlBtn = Btn("Als Web-Hintergrund setzen", AddWebUrlWallpaper, accent: true);
        webWallUrl.KeyDown += (_, e) => { if (e.Key == Key.Enter) AddWebUrlWallpaper(); };

        var pickSceneOrHtmlBtn = Btn("HTML- / Szenen-Ordner wählen …", async () =>
        {
            var d = new OpenFolderDialog { Title = "Ordner mit index.html (Web) oder scene.pkg (Szene) wählen" };
            if (d.ShowDialog(this) != true) return;
            var dir = d.FolderName;
            var title = System.IO.Path.GetFileName(dir);
            try
            {
                string manifest;
                if (System.IO.File.Exists(System.IO.Path.Combine(dir, "scene.json")) ||
                    System.IO.Directory.EnumerateFiles(dir, "*.pkg").Any() ||
                    System.IO.Directory.EnumerateFiles(dir, "*.mpkg").Any())
                    manifest = await SceneWallpaper.ImportSceneAsync(dir, title, null, null, System.Threading.CancellationToken.None);
                else
                    manifest = await SceneWallpaper.ImportWebAsync(dir, title, null, null, System.Threading.CancellationToken.None);
                Use(manifest);
            }
            catch (Exception ex)
            {
                Config.Log(ex);
                webWallMsg.Text = "Konnte Ordner nicht importieren: " + ex.Message;
                webWallMsg.Visibility = Visibility.Visible;
            }
        });

        var webWallInputRow = new Grid { Margin = new Thickness(0, 6, 0, 8) };
        webWallInputRow.ColumnDefinitions.Add(new ColumnDefinition());
        webWallInputRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        webWallInputRow.Children.Add(webWallBox);
        var webWallBtns = Buttons(addWebUrlBtn, pickSceneOrHtmlBtn);
        webWallBtns.Margin = new Thickness(10, 0, 0, 0);
        Grid.SetColumn(webWallBtns, 1);
        webWallInputRow.Children.Add(webWallBtns);

        p.Children.Add(Card(new StackPanel
        {
            Margin = new Thickness(0, 4, 0, 6),
            Children =
            {
                Row("Web- & Szenen-Hintergrund (HTML5 / WebGL / .pkg)",
                    "GPU-beschleunigt über Edge WebView2 – unterstützt Web-URLs, lokale HTML-Wallpaper & Wallpaper-Engine-Szenen (pausiert automatisch bei Spielen)",
                    null, "\uE774"),
                webWallInputRow,
                webWallMsg
            }
        }));

        var add = Btn("Bild oder Video wählen …", async () =>
        {
            var d = new OpenFileDialog
            {
                Filter = "Alle Wallpaper-Formate|*.mp4;*.m4v;*.wmv;*.mov;*.avi;*.mkv;*.webm;*.ogv;*.gif;*.jpg;*.jpeg;*.png;*.bmp;*.webp;*.jfif;*.html;*.htm;*.pkg;*.mpkg;*.zip|Alle Dateien|*.*",
                Multiselect = true
            };
            if (d.ShowDialog(this) != true) return;
            string? last = null;
            foreach (var f in d.FileNames)
            {
                try
                {
                    var ext = System.IO.Path.GetExtension(f).ToLowerInvariant();
                    var title = System.IO.Path.GetFileNameWithoutExtension(f);
                    if (ext is ".pkg" or ".mpkg")
                        last = await SceneWallpaper.ImportSceneAsync(System.IO.Path.GetDirectoryName(f)!, title, System.IO.Path.GetFileName(f), null, System.Threading.CancellationToken.None);
                    else if (ext is ".html" or ".htm")
                        last = await SceneWallpaper.ImportWebAsync(f, title, System.IO.Path.GetFileName(f), null, System.Threading.CancellationToken.None);
                    else if (ext is ".webm" or ".ogv")
                        last = await SceneWallpaper.ImportWebVideoAsync(f, title, null, false, System.Threading.CancellationToken.None);
                    else if (ext == ".zip")
                    {
                        var r = await WallpaperEngineImporter.ImportLinksAsync(f, null, null, System.Threading.CancellationToken.None);
                        if (r.ImportedCount > 0) last = WallpaperEngine.Library().FirstOrDefault();
                    }
                    else
                        last = WallpaperEngine.Import(f);
                }
                catch (Exception ex) { Config.Log(ex); }
            }
            if (!IsLoaded) return;
            if (last != null)
            {
                if (curRandomEnabled)
                {
                    WallpaperEngine.Apply();
                    RefreshPage("wallpaper");
                }
                else Use(last);
            }
        }, accent: true);
        var folder = Btn("Ordner öffnen", () =>
        {
            System.IO.Directory.CreateDirectory(Config.WallpaperDir);
            Process.Start(new ProcessStartInfo(Config.WallpaperDir) { UseShellExecute = true })?.Dispose();
        });

        var restoreExamples = Btn("Beispiele laden", () =>
        {
            ExampleWallpapers.EnsureSeeded(force: true);
            RefreshPage("wallpaper");
        });

        // ---- Aktiver Status ----
        var activeDesc = curActiveFile != null
            ? $"Aktiv auf {selectedMon.ShortName} ({curActiveSource}): {WallpaperEngine.GetDisplayName(curActiveFile)}"
            : "Nur verfügbar, wenn ein eigener Hintergrund läuft";

        var exportActiveLog = Btn("Log (log.txt)", () =>
        {
            if (curActiveFile != null)
                ExportWallpaperParityLog(curActiveFile);
        });
        exportActiveLog.IsEnabled = curActiveFile != null;
        exportActiveLog.ToolTip = "Speichert das genaue 1:1 Wallpaper-Engine-Diagnose-Log (log.txt) für das aktive Wallpaper.";

        // ---- Galerie ----
        var gallery = new WrapPanel { Margin = new Thickness(0, 6, 0, 10) };
        gallery.Children.Add(MediaTile(null, "Windows-Standard", !curRandomEnabled && curSelectedFile == null, Use, allowDelete: false));
        foreach (var f in WallpaperEngine.Library())
        {
            bool sel = !curRandomEnabled && string.Equals(f, curSelectedFile, StringComparison.OrdinalIgnoreCase);
            gallery.Children.Add(MediaTile(f, WallpaperEngine.GetDisplayName(f), sel, Use, allowDelete: true));
        }

        var currentImage = curActiveFile == null ? null : IconLoader.Thumbnail(WallpaperEngine.GetPreviewPath(curActiveFile) ?? curActiveFile, 640);
        var current = new Grid { Margin = new Thickness(0, 16, 0, 16) };
        current.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        current.ColumnDefinitions.Add(new ColumnDefinition());
        current.Children.Add(new Border
        {
            Width = 256, Height = 144, CornerRadius = new CornerRadius(12), Margin = new Thickness(0, 0, 22, 0),
            Background = currentImage != null ? new ImageBrush(currentImage) { Stretch = Stretch.UniformToFill } : new SolidColorBrush(Color.FromArgb(0x18, 255, 255, 255)),
            Child = currentImage != null ? null : new TextBlock { Text = curActiveFile == null ? "\uE7F4" : "\uE714", FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 34, Foreground = Subtle, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }
        });
        add.HorizontalAlignment = HorizontalAlignment.Left;
        add.FontSize = 15;
        add.Padding = new Thickness(22, 11, 22, 11);
        var about = new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                new TextBlock { Text = monitors.Length > 1 ? $"Aktuell auf {selectedMon.ShortName}" : "Aktuell", FontSize = 12.5, Foreground = Subtle },
                new TextBlock
                {
                    Text = curActiveFile != null ? WallpaperEngine.GetDisplayName(curActiveFile) : "Windows-Standard", FontSize = 20, FontWeight = FontWeights.SemiBold,
                    Foreground = Brushes.White, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 2, 0, 14)
                },
                add
            }
        };
        Grid.SetColumn(about, 1);
        current.Children.Add(about);
        gallery.Margin = new Thickness(0, 14, 0, 4);
        p.Children.Insert(galleryAt, Card(current, gallery));

        p.Children.Add(Section("Bibliothek verwalten"));
        p.Children.Add(Card(
            Row("Eigene Dateien", "Alle Hintergründe liegen in diesem Ordner. Rechtsklick auf eine Kachel entfernt sie oder speichert ihr Log.", folder, "\uE8B7"),
            Row("Beispiele laden", "Holt die mitgelieferten Hintergründe zurück", restoreExamples, "\uE896"),
            Row("Diagnose-Log", activeDesc, exportActiveLog, "\uE9D9")));

        // ---- Live Wallpaper-Engine-Eigenschaften (Slider, Farben, Optionen, Toggles) ----
        var propsCard = BuildWallpaperPropertiesCard(curActiveFile);
        if (propsCard != null)
        {
            p.Children.Add(Section("Diesen Hintergrund anpassen"));
            p.Children.Add(propsCard);
        }

        // ---- Zufälliger Hintergrund ----
        p.Children.Add(Section("Automatisch wechseln" + screenSuffix));
        var pool = WallpaperEngine.RandomPool(curRandomFolder);
        bool customFolder = !string.IsNullOrWhiteSpace(curRandomFolder);
        string folderDesc = customFolder
            ? $"{curRandomFolder} ({pool.Length} Dateien)"
            : $"FancyEngine-Bibliothek ({pool.Length} Dateien)";

        var pickFolder = Btn("Ordner wählen …", () =>
        {
            var initDir = WallpaperEngine.RandomFolderPath(curRandomFolder);
            var d = new OpenFolderDialog
            {
                Title = "Ordner für zufällige Hintergründe wählen",
                InitialDirectory = System.IO.Directory.Exists(initDir) ? initDir : Environment.GetFolderPath(Environment.SpecialFolder.MyPictures)
            };
            if (d.ShowDialog(this) != true) return;
            if (editPrimaryWallpaper) s.WallpaperRandomFolder = d.FolderName;
            else prof.WallpaperRandomFolder = d.FolderName;
            SaveNow();
            WallpaperEngine.Apply();
            RefreshPage("wallpaper");
        });
        var resetFolder = Btn("Bibliothek", () =>
        {
            if (editPrimaryWallpaper) s.WallpaperRandomFolder = null;
            else prof.WallpaperRandomFolder = null;
            SaveNow();
            WallpaperEngine.Apply();
            RefreshPage("wallpaper");
        });
        resetFolder.IsEnabled = customFolder;

        var nextRandom = Btn("Jetzt wechseln", () =>
        {
            if (!curRandomEnabled)
            {
                if (editPrimaryWallpaper)
                {
                    s.WallpaperRandomEnabled = true;
                    s.WallpaperEnabled = true;
                }
                else
                {
                    prof.WallpaperRandomEnabled = true;
                    if (prof.IsOff) prof.Mode = "wallpaper";
                    prof.WallpaperSource = "custom";
                }
                SaveNow();
            }
            WallpaperEngine.NextRandom(editPrimaryWallpaper ? null : selectedMon.DeviceName);
            RefreshPage("wallpaper");
        }, accent: true);
        nextRandom.IsEnabled = pool.Length > 0;

        p.Children.Add(Card(
            Row("Zufälliges Hintergrundbild", $"Wählt automatisch ein zufälliges Bild oder Video für {selectedMon.ShortName}",
                Toggle(curRandomEnabled, v =>
                {
                    if (editPrimaryWallpaper)
                    {
                        s.WallpaperRandomEnabled = v;
                        if (v) s.WallpaperEnabled = true;
                    }
                    else
                    {
                        prof.WallpaperRandomEnabled = v;
                        if (v)
                        {
                            if (prof.IsOff) prof.Mode = "wallpaper";
                            prof.WallpaperSource = "custom";
                        }
                    }
                    SaveNow();
                    WallpaperEngine.Apply();
                    RefreshPage("wallpaper");
                }), ""),
            Row("Ordner", folderDesc, Buttons(pickFolder, resetFolder, nextRandom), ""),
            Row("Automatisch wechseln", "Wie oft automatisch ein neues zufälliges Bild gewählt wird",
                Segmented(
                    [("0", "Beim Start"), ("15", "15 min"), ("30", "30 min"), ("60", "1 Std."), ("180", "3 Std."), ("1440", "Täglich")],
                    curRandomMins.ToString(),
                    v =>
                    {
                        if (int.TryParse(v, out int m))
                        {
                            if (editPrimaryWallpaper) s.WallpaperRandomIntervalMinutes = m;
                            else prof.WallpaperRandomIntervalMinutes = m;
                        }
                    },
                    "wallpaper"), "")));

        // ---- Zeitplan (gilt für Hauptmonitor / Span / Klon) ----
        if (editPrimaryWallpaper)
        {
            p.Children.Add(Section("Zeitplan"));
            var schedRows = new List<UIElement>
            {
                Row("Zeitplan aktivieren", "Zeigt in festgelegten Zeiträumen ein bestimmtes Hintergrundbild oder Video (z. B. 01.12. – 03.12.). Hat Vorrang vor Zufall und Standard.",
                    Toggle(s.WallpaperScheduleEnabled, v => { s.WallpaperScheduleEnabled = v; if (v) s.WallpaperEnabled = true; SaveNow(); WallpaperEngine.Apply(); RefreshPage("wallpaper"); }), "")
            };

            s.WallpaperSchedules ??= new List<WallpaperScheduleEntry>();
            if (s.WallpaperSchedules.Count == 0)
            {
                schedRows.Add(Row("Noch keine Zeiträume", "Füge unten einen Zeitraum hinzu – z. B. vom 01.12. bis 03.12. ein Winter-Wallpaper.", null));
            }
            else
            {
                foreach (var entry in s.WallpaperSchedules.ToList())
                {
                    bool activeNow = s.WallpaperEnabled && s.WallpaperScheduleEnabled && entry.Matches(DateTime.Today) && WallpaperEngine.EntryExists(entry.File);
                    var prevPath = string.IsNullOrWhiteSpace(entry.File) ? null : WallpaperEngine.GetPreviewPath(entry.File);
                    var thumb = !string.IsNullOrEmpty(prevPath) && System.IO.File.Exists(prevPath) ? IconLoader.Thumbnail(prevPath, 128) : null;
                    var preview = new Border
                    {
                        Width = 56, Height = 36, CornerRadius = new CornerRadius(6), Margin = new Thickness(0, 0, 12, 0),
                        Background = thumb != null
                            ? new ImageBrush(thumb) { Stretch = Stretch.UniformToFill }
                            : new SolidColorBrush(Color.FromArgb(0x18, 255, 255, 255))
                    };

                    var titleLine = new StackPanel { Orientation = Orientation.Horizontal };
                    string label = string.IsNullOrWhiteSpace(entry.Name)
                        ? (string.IsNullOrWhiteSpace(entry.File) ? "Unbenannter Zeitraum" : WallpaperEngine.GetDisplayName(entry.File))
                        : entry.Name.Trim();
                    titleLine.Children.Add(new TextBlock { Text = label, FontSize = 14, Foreground = Brushes.White, FontWeight = FontWeights.Medium, VerticalAlignment = VerticalAlignment.Center });
                    if (activeNow)
                    {
                        titleLine.Children.Add(new Border
                        {
                            CornerRadius = new CornerRadius(6), Padding = new Thickness(7, 2, 7, 2), Margin = new Thickness(8, 0, 0, 0),
                            Background = new SolidColorBrush(Color.FromArgb(0x38, 0x30, 0xD1, 0x58)),
                            Child = new TextBlock { Text = "AKTIV", FontSize = 10, FontWeight = FontWeights.Bold, Foreground = new SolidColorBrush(Color.FromRgb(0x63, 0xE6, 0x8C)) }
                        });
                    }

                    string fileLabel = string.IsNullOrWhiteSpace(entry.File) ? "Keine Datei" : System.IO.Path.GetFileName(entry.File);
                    var sub = new TextBlock
                    {
                        Text = $"{entry.DateRangeLabel()}  ·  {fileLabel}",
                        FontSize = 12, Foreground = Subtle, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 2, 0, 0)
                    };

                    var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { titleLine, sub } };
                    var toggle = Toggle(entry.Enabled, v => { entry.Enabled = v; SaveNow(); WallpaperEngine.Apply(); RefreshPage("wallpaper"); });
                    var del = IconBtn("", "Zeitraum entfernen", () =>
                    {
                        s.WallpaperSchedules.Remove(entry);
                        SaveNow();
                        WallpaperEngine.Apply();
                        RefreshPage("wallpaper");
                    });
                    del.Margin = new Thickness(10, 0, 0, 0);

                    var rowGrid = new Grid { Margin = new Thickness(0, 8, 0, 8) };
                    rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    rowGrid.ColumnDefinitions.Add(new ColumnDefinition());
                    rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    rowGrid.Children.Add(preview);
                    Grid.SetColumn(info, 1);
                    rowGrid.Children.Add(info);
                    var right = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0), Children = { toggle, del } };
                    Grid.SetColumn(right, 2);
                    rowGrid.Children.Add(right);
                    schedRows.Add(rowGrid);
                }
            }
            p.Children.Add(Card(schedRows.ToArray()));

            // ---- Neuen Zeitraum hinzufügen ----
            var startBox = new TextBox { Text = "01.12.", Width = 105, ToolTip = "z. B. 01.12. oder 01.12.2026" };
            var endBox = new TextBox { Text = "03.12.", Width = 105, ToolTip = "z. B. 03.12. oder 03.12.2026" };
            var nameBox = new TextBox { Width = 180, ToolTip = "Optionaler Name, z. B. Weihnachten" };
            var yearlyBox = new CheckBox { IsChecked = true, Content = "Jedes Jahr wiederholen", Foreground = Brushes.White, VerticalAlignment = VerticalAlignment.Center };
            var chosenFileLabel = new TextBlock
            {
                Text = string.IsNullOrWhiteSpace(_newScheduleFile) ? "Noch kein Bild/Video gewählt" : System.IO.Path.GetFileName(_newScheduleFile),
                Foreground = Subtle, FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0)
            };
            var schedMsg = new TextBlock { FontSize = 12, Foreground = new SolidColorBrush(Color.FromRgb(0xFF, 0x6B, 0x6B)), Margin = new Thickness(0, 4, 0, 0) };

            var pickSchedFile = Btn("Bild / Video wählen …", () =>
            {
                var d = new OpenFileDialog
                {
                    Filter = "Videos & Bilder|*.mp4;*.m4v;*.wmv;*.mov;*.avi;*.mkv;*.gif;*.jpg;*.jpeg;*.png;*.bmp;*.webp;*.jfif|Alle Dateien|*.*"
                };
                if (d.ShowDialog(this) != true) return;
                try { _newScheduleFile = WallpaperEngine.Import(d.FileName); }
                catch { _newScheduleFile = d.FileName; }
                chosenFileLabel.Text = System.IO.Path.GetFileName(_newScheduleFile);
                schedMsg.Text = "";
            });

            var addSched = Btn("Hinzufügen", () =>
            {
                if (!TryParseScheduleDate(startBox.Text, out var startDate))
                {
                    schedMsg.Text = "Bitte gültiges Startdatum eingeben (z. B. 01.12. oder 01.12.2026).";
                    return;
                }
                if (!TryParseScheduleDate(endBox.Text, out var endDate))
                {
                    schedMsg.Text = "Bitte gültiges Enddatum eingeben (z. B. 03.12. oder 03.12.2026).";
                    return;
                }
                if (string.IsNullOrWhiteSpace(_newScheduleFile) || !System.IO.File.Exists(_newScheduleFile))
                {
                    schedMsg.Text = "Bitte zuerst ein Bild oder Video für diesen Zeitraum wählen.";
                    return;
                }
                bool repeatYearly = yearlyBox.IsChecked == true;
                if (!repeatYearly && endDate < startDate)
                    (startDate, endDate) = (endDate, startDate);

                s.WallpaperSchedules ??= new List<WallpaperScheduleEntry>();
                s.WallpaperSchedules.Add(new WallpaperScheduleEntry
                {
                    Name = (nameBox.Text ?? "").Trim(),
                    StartDate = startDate,
                    EndDate = endDate,
                    RepeatYearly = repeatYearly,
                    File = _newScheduleFile,
                    Enabled = true
                });
                s.WallpaperScheduleEnabled = true;
                s.WallpaperEnabled = true;
                _newScheduleFile = null;
                SaveNow();
                WallpaperEngine.Apply();
                RefreshPage("wallpaper");
            }, accent: true);

            var dateInputs = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            dateInputs.Children.Add(new TextBlock { Text = "Von", Foreground = Subtle, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) });
            dateInputs.Children.Add(startBox);
            dateInputs.Children.Add(new TextBlock { Text = "Bis", Foreground = Subtle, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(14, 0, 8, 0) });
            dateInputs.Children.Add(endBox);

            var schedFileWrap = new WrapPanel { Margin = new Thickness(0, 8, 0, 2) };
            chosenFileLabel.MaxWidth = 340;
            chosenFileLabel.TextTrimming = TextTrimming.CharacterEllipsis;
            pickSchedFile.Margin = new Thickness(0, 0, 8, 4);
            addSched.Margin = new Thickness(0, 0, 0, 4);
            schedFileWrap.Children.Add(pickSchedFile);
            schedFileWrap.Children.Add(addSched);
            schedFileWrap.Children.Add(chosenFileLabel);
            var schedFileContent = new StackPanel { Children = { schedFileWrap, schedMsg } };

            p.Children.Add(Card(
                Row("Neuen Zeitraum anlegen", "Datumsformat: TT.MM. (z. B. 01.12.) oder TT.MM.JJJJ", dateInputs, ""),
                Row("Bezeichnung (optional)", "z. B. Winter, Geburtstag, Weihnachten", Buttons(nameBox, yearlyBox)),
                Row("Bild oder Video", null, null, content: schedFileContent)));
        }

        // ---- Wiedergabe ----
        bool curMuted = editPrimaryWallpaper ? s.WallpaperMuted : (prof.WallpaperMuted ?? true);
        double curVol = editPrimaryWallpaper ? s.WallpaperVolume : (prof.WallpaperVolume ?? s.WallpaperVolume);

        p.Children.Add(Section("Ton & Wiedergabe" + screenSuffix));
        p.Children.Add(Card(
            Row("Ton aus", $"Videos, Web- & Szenen-Hintergründe auf {selectedMon.ShortName} komplett stumm schalten",
                Toggle(curMuted, v =>
                {
                    if (editPrimaryWallpaper) s.WallpaperMuted = v;
                    else prof.WallpaperMuted = v;
                    WallpaperEngine.UpdateAudio();
                }), ""),
            Row("Video-Lautstärke", $"Lautstärke für Videos & YouTube-Hintergründe auf {selectedMon.ShortName}",
                SliderBox(0, 1, curVol, v => $"{v * 100:0} %", v =>
                {
                    if (editPrimaryWallpaper) s.WallpaperVolume = v;
                    else prof.WallpaperVolume = v;
                    WallpaperEngine.UpdateAudio();
                }), ""),
            Row("Automatisch stumm bei Musik / Spielen",
                "Schaltet den Video-Ton automatisch aus, sobald Spotify, ein Spiel oder Browser Ton abspielt – und danach wieder an",
                Toggle(s.WallpaperAutoMuteOnAudio, v => { s.WallpaperAutoMuteOnAudio = v; WallpaperEngine.UpdateAudio(); }), "\uE8D6"),
            Row("Pausieren, wenn verdeckt", "Spart Leistung: Hintergrund pausiert pro Bildschirm, sobald dort ein maximiertes Fenster oder Spiel liegt",
                Toggle(s.WallpaperPauseWhenCovered, v => s.WallpaperPauseWhenCovered = v), "")));

        p.Children.Add(Section("Musik zum Hintergrund"));
        p.Children.Add(MusicCard(s.Music.Desktop, "Läuft auf dem Desktop, egal ob Bild oder Video. Der Ton des Hintergrundvideos ist dann aus.", OtherAudioRow()));
        return Finish();
    }

    /// <summary>Visuelle, interaktive Multi-Monitor-Karte im echten Bildschirm-Layout (klickbar zum Auswählen).</summary>
    FrameworkElement BuildMonitorLayoutStage(MonitorInfo[] monitors, MonitorInfo selectedMon)
    {
        var s = Config.Current;
        const double stageW = 660;
        const double stageH = 152;
        const double pad = 14;

        int minX = monitors.Min(m => m.Bounds.Left);
        int minY = monitors.Min(m => m.Bounds.Top);
        int maxX = monitors.Max(m => m.Bounds.Right);
        int maxY = monitors.Max(m => m.Bounds.Bottom);
        double totalW = Math.Max(1, maxX - minX);
        double totalH = Math.Max(1, maxY - minY);

        double scale = Math.Min((stageW - pad * 2) / totalW, (stageH - pad * 2) / totalH);
        double drawW = totalW * scale;
        double drawH = totalH * scale;
        double offsetX = (stageW - drawW) / 2.0;
        double offsetY = (stageH - drawH) / 2.0;

        var canvas = new Canvas { Width = stageW, Height = stageH };

        foreach (var mon in monitors)
        {
            bool isSel = string.Equals(mon.DeviceName, selectedMon.DeviceName, StringComparison.OrdinalIgnoreCase);
            var mp = s.Monitor(mon.DeviceName, mon.IsPrimary);

            double x = offsetX + (mon.Bounds.Left - minX) * scale;
            double y = offsetY + (mon.Bounds.Top - minY) * scale;
            double w = Math.Max(68, mon.Bounds.Width * scale - 6);
            double h = Math.Max(54, mon.Bounds.Height * scale - 6);

            // Vorschau-Thumbnail des aktiven Wallpapers auf diesem Monitor
            Brush tileBg = new SolidColorBrush(Color.FromArgb(0xCC, 0x16, 0x18, 0x22));
            var activePath = WallpaperEngine.GetActiveFile(mon.DeviceName)
                             ?? (mon.IsPrimary ? s.WallpaperFile : mp.WallpaperFile);
            if (!mp.IsOff && !string.IsNullOrWhiteSpace(activePath))
            {
                var prev = WallpaperEngine.GetPreviewPath(activePath);
                if (!string.IsNullOrEmpty(prev) && System.IO.File.Exists(prev))
                {
                    var bmp = IconLoader.Thumbnail(prev, 240);
                    if (bmp != null)
                        tileBg = new ImageBrush(bmp) { Stretch = Stretch.UniformToFill, Opacity = 0.42 };
                }
            }

            string modeLabel = mp.Mode.ToLowerInvariant() switch
            {
                "off" => "Aus",
                "wallpaper" => "Nur Hintergrund",
                _ => (mp.AllowsWidgets && mp.AllowsDesktopApps ? "Voll"
                     : mp.AllowsWidgets ? "BG + Widgets"
                     : mp.AllowsDesktopApps ? "BG + Apps" : "Nur Hintergrund")
            };
            Color pillBg = mp.IsOff
                ? Color.FromArgb(0x55, 0x7A, 0x7E, 0x8E)
                : (mp.IsFull ? Color.FromArgb(0x55, 0x30, 0xD1, 0x58) : Color.FromArgb(0x55, 0x38, 0xC6, 0xF4));
            Color pillFg = mp.IsOff
                ? Color.FromRgb(0xC8, 0xCC, 0xD8)
                : (mp.IsFull ? Color.FromRgb(0x7C, 0xF2, 0x9B) : Color.FromRgb(0x88, 0xE2, 0xFF));

            var modeBadge = new Border
            {
                CornerRadius = new CornerRadius(5),
                Padding = new Thickness(6, 1.5, 6, 1.5),
                Margin = new Thickness(0, 4, 0, 0),
                HorizontalAlignment = HorizontalAlignment.Center,
                Background = new SolidColorBrush(pillBg),
                Child = new TextBlock { Text = modeLabel, FontSize = 10, FontWeight = FontWeights.SemiBold, Foreground = new SolidColorBrush(pillFg) }
            };

            var info = new StackPanel
            {
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center,
                Children =
                {
                    new TextBlock
                    {
                        Text = mon.IsPrimary ? $"{mon.Index} · Haupt" : mon.Index.ToString(),
                        FontSize = 16, FontWeight = FontWeights.Bold, Foreground = Brushes.White,
                        HorizontalAlignment = HorizontalAlignment.Center
                    },
                    new TextBlock
                    {
                        Text = mon.ResolutionLabel,
                        FontSize = 10.5, Foreground = new SolidColorBrush(Color.FromRgb(0xD4, 0xD8, 0xE6)),
                        HorizontalAlignment = HorizontalAlignment.Center
                    },
                    modeBadge
                }
            };

            var contentGrid = new Grid
            {
                Background = new SolidColorBrush(Color.FromArgb(0x88, 0x0E, 0x10, 0x18)),
                Children = { info }
            };

            var card = new Border
            {
                Width = w,
                Height = h,
                CornerRadius = new CornerRadius(10),
                Background = tileBg,
                BorderThickness = new Thickness(isSel ? 2.2 : 1),
                ClipToBounds = true,
                Cursor = Cursors.Hand,
                ToolTip = $"{mon.ShortName} ({mon.ResolutionLabel}) · Modus: {modeLabel} · Klicken zum Konfigurieren",
                Child = contentGrid
            };
            if (isSel)
                card.SetResourceReference(Border.BorderBrushProperty, "AccentBrush");
            else
                card.BorderBrush = new SolidColorBrush(Color.FromArgb(0x3A, 255, 255, 255));

            var capturedDevice = mon.DeviceName;
            card.MouseLeftButtonUp += (_, _) =>
            {
                _selectedMonitorId = capturedDevice;
                RefreshPage("wallpaper");
            };

            Canvas.SetLeft(card, x + 3);
            Canvas.SetTop(card, y + 3);
            canvas.Children.Add(card);
        }

        return new Border
        {
            CornerRadius = new CornerRadius(12),
            Background = new SolidColorBrush(Color.FromArgb(0x55, 0x0A, 0x0B, 0x12)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x1E, 255, 255, 255)),
            BorderThickness = new Thickness(1),
            Margin = new Thickness(0, 6, 0, 10),
            Padding = new Thickness(6),
            Child = new Viewbox
            {
                Stretch = Stretch.Uniform,
                StretchDirection = StretchDirection.DownOnly,
                Child = canvas
            }
        };
    }

    static bool TryParseScheduleDate(string raw, out DateTime date)
    {
        date = default;
        var v = (raw ?? "").Trim();
        if (v.Length == 0) return false;
        var ci = System.Globalization.CultureInfo.GetCultureInfo("de-DE");
        string[] fullFormats = ["d.M.yyyy", "dd.MM.yyyy", "d.M.yy", "dd.MM.yy", "yyyy-MM-dd"];
        if (DateTime.TryParseExact(v, fullFormats, ci, System.Globalization.DateTimeStyles.AllowWhiteSpaces, out date))
            return true;

        var trimmed = v.TrimEnd('.');
        string[] shortFormats = ["d.M", "dd.MM", "MM-dd"];
        if (DateTime.TryParseExact(trimmed, shortFormats, ci, System.Globalization.DateTimeStyles.AllowWhiteSpaces, out var md))
        {
            date = new DateTime(DateTime.Today.Year, md.Month, md.Day);
            return true;
        }
        return false;
    }

    void ExportWallpaperParityLog(string wallpaperFile)
    {
        try
        {
            var dlg = new SaveFileDialog
            {
                Title = "1:1 Wallpaper-Engine-Diagnose-Log speichern",
                Filter = "Log-Datei (*.txt)|*.txt|Alle Dateien (*.*)|*.*",
                FileName = ParityLog.SuggestedFileName(wallpaperFile),
                DefaultExt = ".txt"
            };
            if (dlg.ShowDialog(this) != true) return;
            var content = ParityLog.ExportLogText(wallpaperFile);
            File.WriteAllText(dlg.FileName, content, System.Text.Encoding.UTF8);
            var open = MessageBox.Show(
                this,
                $"Diagnose-Log gespeichert:\n{dlg.FileName}\n\nJetzt im Editor öffnen?",
                "FancyEngine – 1:1 Diagnose-Log",
                MessageBoxButton.YesNo,
                MessageBoxImage.Information);
            if (open == MessageBoxResult.Yes)
            {
                Process.Start(new ProcessStartInfo(dlg.FileName) { UseShellExecute = true })?.Dispose();
            }
        }
        catch (Exception ex)
        {
            Config.Log(ex);
            MessageBox.Show(this, $"Log konnte nicht gespeichert werden:\n{ex.Message}", "FancyEngine", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    FrameworkElement MediaTile(string? file, string name, bool selected, Action<string?> onSelect, bool allowDelete)
    {
        var s = Config.Current;
        var previewPath = file == null ? null : WallpaperEngine.GetPreviewPath(file);
        var thumb = previewPath == null ? null : IconLoader.Thumbnail(previewPath, 256);
        var kindBadge = WallpaperEngine.GetKindBadge(file);
        var fallbackGlyph = file == null ? "" : (kindBadge == "WEB" ? "\uE774" : (kindBadge == "SZENE" ? "\uE790" : ""));
        var img = new Border
        {
            Height = 96, CornerRadius = new CornerRadius(8),
            Background = thumb != null ? new ImageBrush(thumb) { Stretch = Stretch.UniformToFill } : new SolidColorBrush(Color.FromArgb(0x18, 255, 255, 255)),
            Child = thumb == null
                ? new TextBlock { Text = fallbackGlyph, FontFamily = (FontFamily)FindResource("IconFont"), FontSize = 24, Foreground = Subtle, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }
                : null
        };
        var badgeBg = kindBadge switch
        {
            "WEB" => Color.FromArgb(0xCC, 0x00, 0x9E, 0xC4),
            "SZENE" => Color.FromArgb(0xCC, 0x8E, 0x44, 0xEC),
            _ => Color.FromArgb(0xB0, 0, 0, 0)
        };
        var badge = kindBadge != null
            ? new Border { CornerRadius = new CornerRadius(4), Padding = new Thickness(6, 2, 6, 2), Margin = new Thickness(6), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Background = new SolidColorBrush(badgeBg), Child = new TextBlock { Text = kindBadge, FontSize = 9.5, FontWeight = FontWeights.Bold, Foreground = Brushes.White } }
            : null;
        var (errCnt, warnCnt) = file == null ? (0, 0) : ParityLog.GetIssueCounts(file);
        var top = new Grid { Children = { img } };
        if (badge != null) top.Children.Add(badge);
        if (errCnt > 0 || warnCnt > 0)
        {
            var diagBg = errCnt > 0 ? Color.FromArgb(0xDD, 0xD9, 0x38, 0x38) : Color.FromArgb(0xCC, 0xD9, 0x8A, 0x16);
            var diagTxt = errCnt > 0 ? $"! {errCnt}" : $"⚠ {warnCnt}";
            var diagBadge = new Border
            {
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(5, 2, 5, 2),
                Margin = new Thickness(6),
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Top,
                Background = new SolidColorBrush(diagBg),
                ToolTip = $"1:1 Abweichungen erkannt: {errCnt} Fehler, {warnCnt} Warnungen (Rechtsklick → log.txt speichern)",
                Child = new TextBlock { Text = diagTxt, FontSize = 9.5, FontWeight = FontWeights.Bold, Foreground = Brushes.White }
            };
            top.Children.Add(diagBadge);
        }
        var tile = new Border
        {
            Width = 172, Margin = new Thickness(0, 0, 12, 12), Padding = new Thickness(4), CornerRadius = new CornerRadius(11), Cursor = Cursors.Hand,
            BorderThickness = new Thickness(2), BorderBrush = Brushes.Transparent,
            Child = new StackPanel { Children = { top, new TextBlock { Text = name, Foreground = Brushes.White, FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(2, 6, 2, 2) } } }
        };
        if (selected) tile.SetResourceReference(Border.BorderBrushProperty, "AccentBrush");
        tile.MouseLeftButtonUp += (_, _) => onSelect(file);
        if (file != null)
        {
            var cm = new ContextMenu();
            var diagSuffix = (errCnt > 0 || warnCnt > 0) ? $" ({errCnt}F/{warnCnt}W)" : "";
            var exportLog = new MenuItem { Header = $"1:1 Diagnose-Log speichern (log.txt){diagSuffix} …" };
            exportLog.Click += (_, _) => ExportWallpaperParityLog(file);
            cm.Items.Add(exportLog);

            if (allowDelete)
            {
                cm.Items.Add(new Separator());
                var del = new MenuItem { Header = "Aus der Bibliothek entfernen" };
                del.Click += (_, _) =>
                {
                    if (string.Equals(s.WallpaperFile, file, StringComparison.OrdinalIgnoreCase)) { s.WallpaperFile = null; WallpaperEngine.Apply(); }
                    if (string.Equals(s.WallpaperPath, file, StringComparison.OrdinalIgnoreCase)) s.WallpaperPath = null;
                    WallpaperEngine.DeleteFromLibrary(file);
                    SaveNow();
                    RefreshPage(_page);
                };
                cm.Items.Add(del);
            }
            tile.ContextMenu = cm;
        }
        return tile;
    }
}
