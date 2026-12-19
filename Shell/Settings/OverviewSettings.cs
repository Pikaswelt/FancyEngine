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
    //  Seiten
    // =====================================================================
    FrameworkElement HomePage()
    {
        var s = Config.Current;
        var p = Page($"Willkommen zurück, {Environment.UserName}",
            $"FancyEngine v{AppBackdrops.CurrentUpdateTag} · Alles Wichtige auf einen Blick – klicke auf eine Karte, um direkt dorthin zu springen.");

        int activeWidgets = App.WidgetTypes.Count(w => s.Widget(w.Key).Enabled);
        var wallLib = WallpaperEngine.Library();
        string activeWallName = WallpaperEngine.ActiveFile != null
            ? WallpaperEngine.GetDisplayName(WallpaperEngine.ActiveFile)
            : "Windows-Standard";
        string taskbarMode = s.TaskbarCompletelyHidden
            ? "Komplett ausgeblendet"
            : (s.TaskbarHideOnDesktop ? "Auto-Ausblenden auf Desktop" : "Immer sichtbar");
        string backdropLabel = string.IsNullOrWhiteSpace(s.AppBackdrop)
            ? "Schlichtes Dunkel"
            : (AppBackdrops.All.FirstOrDefault(b => string.Equals(b.FileName, s.AppBackdrop, StringComparison.OrdinalIgnoreCase))?.Title
               ?? System.IO.Path.GetFileNameWithoutExtension(s.AppBackdrop));
        string rgbStatus = s.RgbEnabled
            ? (RgbEngine.HardwareFound ? $"Aktiv ({s.RgbMode})" : "An (kein Gerät erkannt)")
            : "Aus";
        string boostStatus = s.SoundBoostEnabled
            ? $"Sound-Booster: {s.SoundBoostPercent:0} %"
            : $"Ausgabe: {Math.Round(VolumeEngine.GetOutput() * 100):0} %";

        // ---- Hero-Schnellstart ----
        var heroBtns = new WrapPanel { Margin = new Thickness(0, 6, 0, 2) };
        void AddQuickBtn(string text, Action act, bool accent = false)
        {
            var b = Btn(text, act, accent: accent);
            b.Margin = new Thickness(0, 0, 8, 8);
            heroBtns.Children.Add(b);
        }
        AddQuickBtn("OS-Zentrale", () => ShowPage("os"), accent: true);
        AddQuickBtn("Offene Fenster", () => ShowPage("windows-live"));
        AddQuickBtn("Nutzungszeit", () => ShowPage("usage"));
        AddQuickBtn("Kontrollzentrum", App.Current.ToggleControlCenter);
        AddQuickBtn("Startmenü", () => ShowPage("startmenu"));
        AddQuickBtn("Windows-Suche", () => ShowPage("search"));
        AddQuickBtn("Fenster & Effekte", () => ShowPage("windows"));
        AddQuickBtn("Tastatur-RGB", () => ShowPage("keyboard"));
        AddQuickBtn("Task-Manager", () => ShowPage("taskmgr"));
        AddQuickBtn("KI & MCP", () => ShowPage("mcp"));
        AddQuickBtn("Mauszeiger", () => ShowPage("cursor"));
        AddQuickBtn(App.Current.EditMode ? "Anordnen beenden" : "Widgets anordnen", () => { App.Current.SetEditMode(!App.Current.EditMode); RefreshPage("home"); });
        AddQuickBtn("Vorlagen", () => ShowPage("presets"));
        AddQuickBtn("Startmodi", () => ShowPage("startmodes"));
        AddQuickBtn("Start-Intro testen", () => { SaveNow(); App.Current.PlayBoot(null); });

        p.Children.Add(Card(
            Row("Schnellstart", "Die wichtigsten Aktionen direkt mit einem Klick", null, "\uE945", heroBtns)));

        if (AutoUpdater.UpdateAvailable)
        {
            p.Children.Add(Card(
                Row($"Update verfügbar: v{AutoUpdater.LatestFoundTag?.TrimStart('v', 'V')}",
                    $"Installiert: v{AutoUpdater.CurrentVersionText} · Neues Release auf GitHub gefunden",
                    Btn("Jetzt aktualisieren", () => _ = AutoUpdater.CheckAndUpdateAsync(autoInstall: true), accent: true), "\uE896")));
        }

        // ---- 2x2 Status-Karten ----
        p.Children.Add(Section("Übersicht"));
        var grid = new System.Windows.Controls.Primitives.UniformGrid { Columns = 2, Margin = new Thickness(-6, 0, -6, 8) };

        Border OverviewTile(string glyph, string title, string primary, string secondary, string actionText, Action onClick, UIElement? extraVisual = null)
        {
            var stack = new StackPanel();
            var topRow = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
            var iconBadge = new Border
            {
                Width = 36, Height = 36, CornerRadius = new CornerRadius(10), Margin = new Thickness(0, 0, 12, 0),
                Background = (Brush)Application.Current.Resources["AccentSoftBrush"],
                Child = new TextBlock { Text = glyph, FontFamily = (FontFamily)FindResource("IconFont"), FontSize = 16, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }
            };
            DockPanel.SetDock(iconBadge, Dock.Left);
            topRow.Children.Add(iconBadge);
            topRow.Children.Add(new StackPanel
            {
                VerticalAlignment = VerticalAlignment.Center,
                Children =
                {
                    new TextBlock { Text = title, FontSize = 12, Foreground = Subtle },
                    new TextBlock { Text = primary, FontSize = 15, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White, TextTrimming = TextTrimming.CharacterEllipsis }
                }
            });
            stack.Children.Add(topRow);

            if (extraVisual != null) stack.Children.Add(extraVisual);

            stack.Children.Add(new TextBlock
            {
                Text = secondary, FontSize = 12, Foreground = Subtle, TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 12)
            });

            var openLink = new TextBlock
            {
                Text = actionText + " →", FontSize = 12.5, FontWeight = FontWeights.SemiBold,
                Foreground = (Brush)Application.Current.Resources["AccentBrush"]
            };
            stack.Children.Add(openLink);

            var card = new Border
            {
                Margin = new Thickness(6), Padding = new Thickness(18, 16, 18, 16), CornerRadius = new CornerRadius(14),
                Cursor = Cursors.Hand,
                Background = (Brush)FindResource("CardGlassBrush"),
                BorderBrush = (Brush)FindResource("CardEdgeBrush"),
                BorderThickness = new Thickness(1),
                Child = stack
            };
            card.MouseLeftButtonUp += (_, _) => onClick();
            return card;
        }

        // 1) Hintergrund-Vorschau
        UIElement? wallThumbEl = null;
        var activePreview = WallpaperEngine.GetPreviewPath(WallpaperEngine.ActiveFile);
        if (!string.IsNullOrEmpty(activePreview) && System.IO.File.Exists(activePreview))
        {
            var thumb = IconLoader.Thumbnail(activePreview, 360);
            if (thumb != null)
            {
                wallThumbEl = new Border
                {
                    Height = 64, CornerRadius = new CornerRadius(8), Margin = new Thickness(0, 0, 0, 10),
                    Background = new ImageBrush(thumb) { Stretch = Stretch.UniformToFill }
                };
            }
        }
        grid.Children.Add(OverviewTile(
            "", "Hintergrund", activeWallName,
            $"{wallLib.Length} Hintergründe in deiner Bibliothek · {(s.WallpaperRandomEnabled ? "Zufallswechsel aktiv" : "Manuell gewählt")}",
            "Hintergründe verwalten", () => ShowPage("wallpaper"), wallThumbEl));

        // 2) Desktop & Widgets
        grid.Children.Add(OverviewTile(
            "", "Desktop & Widgets", $"{activeWidgets} von {App.WidgetTypes.Length} Widgets aktiv",
            $"{s.DockItems.Count} Apps im Dock · {s.DesktopApps.Count} Desktop-Apps · Spotify-Spulen {(s.MediaAllowSeek ? "an" : "aus")}",
            "Widgets anpassen", () => ShowPage("desktop")));

        // 3) Startmenü & Windows-Suche
        string startMode = s.Launcher.WinKeyMode == "off" ? "Windows-Standard" : $"Aktiv ({s.Launcher.LayoutMode})";
        string searchMode = s.Search.Enabled ? "Custom-Suche aktiv" : "Windows-Standard";
        grid.Children.Add(OverviewTile(
            "\uE71D", "Startmenü & Suche", $"{startMode} · {searchMode}",
            $"Start-Symbol abfangen {(s.Launcher.InterceptStartButton ? "an" : "aus")} · Suchfeld-Overlay {(s.Search.Enabled ? "an" : "aus")}",
            "Startmenü & Suche öffnen", () => ShowPage("search")));

        // 4) Fenster & Effekte
        string wobblyStatus = s.WobblyWindowsEnabled ? $"Wobbly ({s.WobblyStyle})" : "Wobbly aus";
        string dragStatus = s.LinuxDragEnabled ? "Alt+Ziehen an" : "Alt+Ziehen aus";
        grid.Children.Add(OverviewTile(
            "\uE737", "Fenster & Effekte", wobblyStatus,
            $"{dragStatus} · Titelleisten {(s.TitlebarEnabled ? "gefärbt" : "Standard")} · Animationen {(s.WindowSwipeExternalEnabled ? "alle Fenster" : (s.WindowSwipeOwnEnabled ? "FancyEngine" : "aus"))}",
            "Fenster-Effekte anpassen", () => ShowPage("windows")));

        // 5) Taskleiste & Design
        Theme.TryParse(s.Accent, out var accCol);
        var accentRow = new StackPanel
        {
            Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 10),
            Children =
            {
                new Border { Width = 14, Height = 14, CornerRadius = new CornerRadius(7), Background = new SolidColorBrush(accCol), Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center },
                new TextBlock { Text = $"App-Hintergrund: {backdropLabel}", FontSize = 12, Foreground = Brushes.White, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center }
            }
        };
        grid.Children.Add(OverviewTile(
            "", "Taskleiste & Design", taskbarMode,
            $"Schrift: {s.Font} · Akzent: {s.Accent}",
            "Design & Farben", () => ShowPage("look"), accentRow));

        // 6) Lautstärke & PC-Beleuchtung
        grid.Children.Add(OverviewTile(
            "", "Audio & PC-Beleuchtung", boostStatus,
            $"PC-RGB: {rgbStatus} · Ausgabe: {VolumeEngine.OutputName()}",
            "Lautstärke & Booster", () => ShowPage("volume")));

        p.Children.Add(grid);

        // ---- System-Status ----
        p.Children.Add(Section("System-Status"));
        p.Children.Add(Card(
            Row("Mit Windows starten", "Startet FancyEngine automatisch direkt nach der Anmeldung",
                LiveToggle(Autostart.IsEnabled, v => { Autostart.Set(v); RefreshPage("home"); }), ""),
            Row("Sperrbildschirm", Config.HasPin ? "PIN eingerichtet" : "Keine PIN eingerichtet",
                Btn(Config.HasPin ? "Jetzt sperren" : "PIN einrichten", () => { if (Config.HasPin) { SaveNow(); App.Current.Lock(); } else ShowPage("lock"); }), "")));

        return p;
    }

    static readonly string[] DefaultDesktopWidgets = ["clock"];
    static List<string>? _savedDesktopWidgets;
    static string _savedWinKeyMode = "both";
    static string? _savedAppBackdrop;

    static bool IsFromInteractiveControl(DependencyObject? src)
    {
        while (src != null)
        {
            if (src is System.Windows.Controls.Primitives.ButtonBase) return true;
            src = src is Visual or System.Windows.Media.Media3D.Visual3D
                ? VisualTreeHelper.GetParent(src)
                : LogicalTreeHelper.GetParent(src);
        }
        return false;
    }

    FrameworkElement OsPage()
    {
        var s = Config.Current;
        var p = Page("OS",
            "Alle Windows-11-Design- & System-Module von FancyEngine an einem Ort – Schalter zum Ein-/Ausschalten, Doppelklick auf eine Kachel öffnet direkt die zugehörigen Einstellungen.");

        p.Children.Add(Card(Row("Sitzung", "Fenster anordnen, Nutzungszeit prüfen und das aktive Profil wechseln.",
            Buttons(Btn("Fenster", () => ShowPage("windows-live")), Btn("Statistik", () => ShowPage("usage")),
                Btn("Profile", () => ShowPage("profiles"))))));

        bool HasCustomWallpaper() =>
            !string.IsNullOrWhiteSpace(s.WallpaperFile) ||
            s.WallpaperRandomEnabled ||
            WallpaperEngine.ActiveScheduleEntry() != null;

        bool AnyDesktopWidgetOn() =>
            App.WidgetTypes.Any(w => w.Key != "dock" && s.Widget(w.Key).Enabled);

        void SetDesktopWidgets(bool on)
        {
            if (on)
            {
                var restore = (_savedDesktopWidgets != null && _savedDesktopWidgets.Count > 0)
                    ? _savedDesktopWidgets
                    : DefaultDesktopWidgets.ToList();
                foreach (var key in restore) s.Widget(key).Enabled = true;
            }
            else
            {
                _savedDesktopWidgets = App.WidgetTypes
                    .Where(w => w.Key != "dock" && s.Widget(w.Key).Enabled)
                    .Select(w => w.Key)
                    .ToList();
                foreach (var w in App.WidgetTypes)
                    if (w.Key != "dock") s.Widget(w.Key).Enabled = false;
            }
        }

        void SetCustomWallpaper(bool on)
        {
            if (on)
            {
                s.WallpaperEnabled = true;
                if (!HasCustomWallpaper())
                {
                    var lib = WallpaperEngine.Library();
                    if (lib.Length > 0) s.WallpaperFile = lib[0];
                }
            }
            else
            {
                s.WallpaperEnabled = false;
            }
        }

        void SetStartMenu(bool on)
        {
            if (on)
            {
                s.Launcher.WinKeyMode = string.IsNullOrWhiteSpace(_savedWinKeyMode) || _savedWinKeyMode == "off"
                    ? "both"
                    : _savedWinKeyMode;
                s.WinKeyOpensLauncher = true;
            }
            else
            {
                if (s.Launcher.WinKeyMode != "off") _savedWinKeyMode = s.Launcher.WinKeyMode;
                s.Launcher.WinKeyMode = "off";
                s.WinKeyOpensLauncher = false;
                s.Launcher.ExtraMenuKeyEnabled = false;
            }
        }

        void SetAppBackdrop(bool on)
        {
            if (on)
            {
                s.AppBackdrop = !string.IsNullOrWhiteSpace(_savedAppBackdrop)
                    ? _savedAppBackdrop
                    : AppBackdrops.DefaultFileName;
            }
            else
            {
                if (!string.IsNullOrWhiteSpace(s.AppBackdrop)) _savedAppBackdrop = s.AppBackdrop;
                s.AppBackdrop = "";
            }
            ApplyAppBackdrop();
        }

        var moduleSyncs = new List<Action>();
        var moduleGetters = new List<Func<bool>>();
        var summaryText = new TextBlock
        {
            FontSize = 13,
            Foreground = Subtle,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 4, 0, 0)
        };

        void SyncSummaryAndCards()
        {
            foreach (var sync in moduleSyncs) sync();
            int active = moduleGetters.Count(g => g());
            summaryText.Text = $"{active} von {moduleGetters.Count} OS-Modulen aktiv · Doppelklick auf eine Kachel springt direkt zu den Detail-Einstellungen.";
        }

        Border OsToggleCard(
            string glyph,
            string title,
            Func<string> statusProvider,
            string targetPage,
            string targetLabel,
            Func<bool> getValue,
            Action<bool> setValue,
            bool callChanged = true)
        {
            moduleGetters.Add(getValue);

            var iconText = new TextBlock
            {
                Text = glyph,
                FontFamily = (FontFamily)FindResource("IconFont"),
                FontSize = 16,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            var iconBadge = new Border
            {
                Width = 36,
                Height = 36,
                CornerRadius = new CornerRadius(10),
                Margin = new Thickness(0, 0, 12, 0),
                VerticalAlignment = VerticalAlignment.Center,
                BorderBrush = Theme.Frozen(new SolidColorBrush(Color.FromArgb(0x20, 255, 255, 255))),
                BorderThickness = new Thickness(1),
                Child = iconText
            };

            var titleTb = new TextBlock
            {
                Text = title,
                FontSize = 14,
                FontWeight = FontWeights.SemiBold,
                Foreground = Brushes.White,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            var statusTb = new TextBlock
            {
                FontSize = 11.5,
                Foreground = Subtle,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(0, 2, 0, 0)
            };

            var cb = new CheckBox
            {
                IsChecked = getValue(),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(10, 0, 0, 0)
            };

            var topRow = new DockPanel();
            DockPanel.SetDock(iconBadge, Dock.Left);
            DockPanel.SetDock(cb, Dock.Right);
            topRow.Children.Add(iconBadge);
            topRow.Children.Add(cb);
            topRow.Children.Add(new StackPanel
            {
                VerticalAlignment = VerticalAlignment.Center,
                Children = { titleTb, statusTb }
            });

            var stateDot = new Ellipse
            {
                Width = 6,
                Height = 6,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 6, 0)
            };
            var stateLabel = new TextBlock
            {
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center
            };
            var stateWrap = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center,
                Children = { stateDot, stateLabel }
            };
            var jumpHint = new TextBlock
            {
                Text = $"Doppelklick → {targetLabel}",
                FontSize = 11,
                Foreground = new SolidColorBrush(Color.FromArgb(0x78, 255, 255, 255)),
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center
            };

            var bottomRow = new DockPanel { LastChildFill = false, Margin = new Thickness(0, 11, 0, 0) };
            DockPanel.SetDock(stateWrap, Dock.Left);
            DockPanel.SetDock(jumpHint, Dock.Right);
            bottomRow.Children.Add(stateWrap);
            bottomRow.Children.Add(jumpHint);

            var card = new Border
            {
                Margin = new Thickness(6),
                Padding = new Thickness(16, 14, 16, 12),
                CornerRadius = new CornerRadius(14),
                Cursor = Cursors.Hand,
                Background = (Brush)FindResource("CardGlassBrush"),
                BorderThickness = new Thickness(1),
                ToolTip = $"Schalter: Ein/Aus · Doppelklick: {targetLabel}-Einstellungen öffnen",
                Child = new StackPanel { Children = { topRow, bottomRow } }
            };

            bool hovering = false;
            bool syncing = false;

            void SyncVisual()
            {
                bool on = getValue();
                syncing = true;
                if (cb.IsChecked != on) cb.IsChecked = on;
                syncing = false;

                statusTb.Text = statusProvider();
                stateLabel.Text = on ? "Aktiv" : "Aus";
                stateLabel.Foreground = on
                    ? new SolidColorBrush(Color.FromRgb(0x63, 0xE6, 0x8C))
                    : new SolidColorBrush(Color.FromArgb(0x88, 255, 255, 255));
                stateDot.Fill = on
                    ? new SolidColorBrush(Color.FromRgb(0x30, 0xD1, 0x58))
                    : new SolidColorBrush(Color.FromArgb(0x44, 255, 255, 255));

                if (on)
                {
                    iconBadge.SetResourceReference(Border.BackgroundProperty, "AccentSoftBrush");
                    iconText.Foreground = Brushes.White;
                }
                else
                {
                    iconBadge.Background = new SolidColorBrush(Color.FromArgb(0x14, 255, 255, 255));
                    iconText.Foreground = Subtle;
                }

                if (hovering)
                {
                    card.SetResourceReference(Border.BorderBrushProperty, "AccentBrush");
                    jumpHint.SetResourceReference(TextBlock.ForegroundProperty, "AccentBrush");
                }
                else if (on)
                {
                    card.BorderBrush = new SolidColorBrush(Color.FromArgb(0x48, 255, 255, 255));
                    jumpHint.Foreground = new SolidColorBrush(Color.FromArgb(0x88, 255, 255, 255));
                }
                else
                {
                    card.BorderBrush = (Brush)FindResource("CardEdgeBrush");
                    jumpHint.Foreground = new SolidColorBrush(Color.FromArgb(0x66, 255, 255, 255));
                }
            }

            void OnToggle(bool v)
            {
                if (syncing) return;
                setValue(v);
                if (callChanged) Changed();
                SyncSummaryAndCards();
            }

            cb.Checked += (_, _) => OnToggle(true);
            cb.Unchecked += (_, _) => OnToggle(false);

            card.MouseEnter += (_, _) => { hovering = true; SyncVisual(); };
            card.MouseLeave += (_, _) => { hovering = false; SyncVisual(); };
            card.MouseLeftButtonDown += (_, e) =>
            {
                if (e.ClickCount == 2 && !IsFromInteractiveControl(e.OriginalSource as DependencyObject))
                {
                    e.Handled = true;
                    ShowPage(targetPage);
                }
            };

            moduleSyncs.Add(SyncVisual);
            return card;
        }

        // ---- Hero-Steuerleiste ----
        var allOnBtn = Btn("OS-Modus aktivieren", () =>
        {
            s.TaskbarEnabled = true;
            SetStartMenu(true);
            SetCustomWallpaper(true);
            s.Widget("dock").Enabled = true;
            if (!AnyDesktopWidgetOn()) SetDesktopWidgets(true);
            s.TitlebarEnabled = true;
            s.CustomCursorEnabled = true;
            s.WindowSwipeOwnEnabled = true;
            s.WindowSwipeExternalEnabled = true;
            s.HideDesktopIcons = true;
            s.NotificationsEnabled = true;
            s.BootAnimation = true;
            if (string.IsNullOrWhiteSpace(s.AppBackdrop)) SetAppBackdrop(true);
            Changed();
            SyncSummaryAndCards();
        }, accent: true);

        var allOffBtn = Btn("Windows-Standard (Alles aus)", () =>
        {
            s.TaskbarEnabled = false;
            s.TaskbarCompletelyHidden = false;
            s.TaskbarHideOnDesktop = false;
            SetStartMenu(false);
            SetCustomWallpaper(false);
            s.Widget("dock").Enabled = false;
            if (AnyDesktopWidgetOn()) SetDesktopWidgets(false);
            s.TitlebarEnabled = false;
            s.CustomCursorEnabled = false;
            s.WindowSwipeOwnEnabled = false;
            s.WindowSwipeExternalEnabled = false;
            s.HideDesktopIcons = false;
            s.NotificationsEnabled = false;
            s.LockOnStart = false;
            s.LockOnResume = false;
            s.BootAnimation = false;
            s.SoundBoostEnabled = false;
            s.VolumeKeepMax = false;
            s.VolumeKeepMicMax = false;
            s.VolumeKeepMicBoost = false;
            s.RgbEnabled = false;
            s.KeyboardRgbEnabled = false;
            s.TaskManagerEnabled = false;
            s.McpEnabled = false;
            SetAppBackdrop(false);
            Changed();
            SyncSummaryAndCards();
        });

        p.Children.Add(Card(
            Row("FancyEngine OS-Zentrale", null, Buttons(allOnBtn, allOffBtn), "\uE770", summaryText)));

        System.Windows.Controls.Primitives.UniformGrid MakeGrid() =>
            new() { Columns = 2, Margin = new Thickness(-6, 0, -6, 6) };

        // ---- Sektion 1: Shell & Oberfläche ----
        p.Children.Add(Section("Shell & Oberfläche"));
        var gShell = MakeGrid();

        gShell.Children.Add(OsToggleCard(
            "", "Taskleiste (Design)",
            () => s.TaskbarCompletelyHidden
                ? "Ausgeblendet · Design bereit"
                : (s.TaskbarEnabled
                    ? $"Aktiv · {(s.TaskbarHideOnDesktop ? "Auto-Ausblenden auf Desktop" : "Transparent / Acryl")}"
                    : "Normales Windows-Aussehen"),
            "taskbar", "Taskleiste",
            () => s.TaskbarEnabled,
            v => s.TaskbarEnabled = v));

        gShell.Children.Add(OsToggleCard(
            "\uE711", "Taskleiste komplett ausblenden",
            () => s.TaskbarCompletelyHidden
                ? "Windows-Taskleiste dauerhaft versteckt"
                : (s.TaskbarHideOnDesktop ? "Nur auf Desktop ausgeblendet" : "Windows-Taskleiste sichtbar"),
            "taskbar", "Taskleiste",
            () => s.TaskbarCompletelyHidden,
            v => s.TaskbarCompletelyHidden = v));

        gShell.Children.Add(OsToggleCard(
            "\uE71D", "Windows-Menü (Startmenü)",
            () => (s.Launcher.WinKeyMode != "off" || s.Launcher.ExtraMenuKeyEnabled)
                ? $"Layout: {s.Launcher.LayoutMode} · Win-Taste: {s.Launcher.WinKeyMode}"
                : "Standard Windows-11-Startmenü",
            "startmenu", "Startmenü",
            () => s.Launcher.WinKeyMode != "off" || s.Launcher.ExtraMenuKeyEnabled,
            SetStartMenu));

        gShell.Children.Add(OsToggleCard(
            "", "Custom Hintergrund",
            () =>
            {
                if (!s.WallpaperEnabled) return "Aus (Windows-Hintergrund)";
                var active = WallpaperEngine.ActiveFile ?? s.WallpaperFile;
                if (!string.IsNullOrWhiteSpace(active))
                {
                    var src = WallpaperEngine.ActiveSourceLabel;
                    if (string.IsNullOrEmpty(src) || src == "Aus")
                        src = WallpaperEngine.ActiveScheduleEntry() != null ? "Zeitplan" : (s.WallpaperRandomEnabled ? "Zufall" : "Aktiv");
                    return $"{WallpaperEngine.GetDisplayName(active)} · {src}";
                }
                return s.WallpaperRandomEnabled ? "Zufälliger Hintergrund aktiv" : "Kein Hintergrund gewählt";
            },
            "wallpaper", "Hintergrund",
            () => s.WallpaperEnabled && HasCustomWallpaper(),
            SetCustomWallpaper));

        gShell.Children.Add(OsToggleCard(
            "", "Dock (App-Leiste)",
            () => s.Widget("dock").Enabled
                ? $"{s.DockItems.Count} angeheftete Apps im Dock"
                : "Dock ausgeblendet",
            "dock", "Dock",
            () => s.Widget("dock").Enabled,
            v => s.Widget("dock").Enabled = v));

        gShell.Children.Add(OsToggleCard(
            "", "Desktop-Widgets",
            () =>
            {
                int cnt = App.WidgetTypes.Count(w => w.Key != "dock" && s.Widget(w.Key).Enabled);
                int max = App.WidgetTypes.Length - 1;
                return cnt > 0 ? $"{cnt} von {max} Widgets aktiv" : "Alle Desktop-Widgets aus";
            },
            "desktop", "Desktop",
            AnyDesktopWidgetOn,
            SetDesktopWidgets));

        p.Children.Add(gShell);

        // ---- Sektion 2: Fenster, Optik & Eingabe ----
        p.Children.Add(Section("Fenster, Optik & Eingabe"));
        var gVisual = MakeGrid();

        gVisual.Children.Add(OsToggleCard(
            "", "Titelleisten einfärben",
            () => s.TitlebarEnabled
                ? $"Farbe {s.TitlebarColor} · Akzent-Rand {(s.TitlebarAccentBorder ? "an" : "aus")}"
                : "Standard Windows-Titelleisten",
            "look", "Aussehen",
            () => s.TitlebarEnabled,
            v => s.TitlebarEnabled = v));

        gVisual.Children.Add(OsToggleCard(
            "\uE962", "Custom Mauszeiger",
            () => s.CustomCursorEnabled
                ? $"Stil: {s.CustomCursorStyle} · {s.CustomCursorSize} px"
                : "Standard Windows-Mauszeiger",
            "cursor", "Mauszeiger",
            () => s.CustomCursorEnabled,
            v => s.CustomCursorEnabled = v));

        gVisual.Children.Add(OsToggleCard(
            "\uE73E", "Fenster-Animationen (Swipe)",
            () => (s.WindowSwipeOwnEnabled || s.WindowSwipeExternalEnabled)
                ? $"{(s.WindowSwipeExternalEnabled ? "Alle Fenster" : "Nur FancyEngine")} · {s.WindowSwipeDirection} ({s.WindowSwipeDurationMs:0} ms)"
                : "Keine Swipe-Einblendung",
            "look", "Aussehen",
            () => s.WindowSwipeOwnEnabled || s.WindowSwipeExternalEnabled,
            v => { s.WindowSwipeOwnEnabled = v; s.WindowSwipeExternalEnabled = v; }));

        gVisual.Children.Add(OsToggleCard(
            "", "Desktop-Symbole ersetzen",
            () => s.HideDesktopIcons
                ? $"Windows-Symbole aus · {s.DesktopApps.Count} FancyEngine-Apps"
                : "Normale Windows-Desktopsymbole",
            "apps", "Desktop-Apps",
            () => s.HideDesktopIcons,
            v => s.HideDesktopIcons = v));

        gVisual.Children.Add(OsToggleCard(
            "", "Fest im Desktop verankern",
            () => s.EmbedInDesktop ? DesktopLayer.EmbedStatusText : "Standard-Fenstermodus",
            "desktop", "Desktop",
            () => s.EmbedInDesktop,
            v => s.EmbedInDesktop = v));

        gVisual.Children.Add(OsToggleCard(
            "\uEB9F", "App-Hintergrundbild",
            () =>
            {
                if (string.IsNullOrWhiteSpace(s.AppBackdrop)) return "Schlichtes Dunkel";
                var name = AppBackdrops.All.FirstOrDefault(b => string.Equals(b.FileName, s.AppBackdrop, StringComparison.OrdinalIgnoreCase))?.Title
                    ?? System.IO.Path.GetFileNameWithoutExtension(s.AppBackdrop);
                return $"{name} ({s.AppBackdropOpacity * 100:0} %)";
            },
            "look", "Aussehen",
            () => !string.IsNullOrWhiteSpace(s.AppBackdrop),
            SetAppBackdrop));

        p.Children.Add(gVisual);

        // ---- Sektion 3: System, Boot & Hardware ----
        p.Children.Add(Section("System, Boot & Hardware"));
        var gSystem = MakeGrid();

        gSystem.Children.Add(OsToggleCard(
            "", "Eigene Benachrichtigungen",
            () => s.NotificationsEnabled
                ? (s.NotificationsDoNotDisturb ? "Aktiv · Nicht stören" : NotificationCenter.Status)
                : "Standard Windows-Banner",
            "notify", "Benachrichtigungen",
            () => s.NotificationsEnabled,
            v => s.NotificationsEnabled = v));

        gSystem.Children.Add(OsToggleCard(
            "", "Sperrbildschirm (PIN)",
            () => (s.LockOnStart || s.LockOnResume)
                ? (Config.HasPin ? $"Aktiv · PIN ({s.PinLength} Ziffern)" : "Aktiv · Keine PIN gesetzt!")
                : "Aus",
            "lock", "Sperrbildschirm",
            () => s.LockOnStart || s.LockOnResume,
            v => { s.LockOnStart = v; s.LockOnResume = v; }));

        gSystem.Children.Add(OsToggleCard(
            "", "Start-Animation (Boot-Intro)",
            () => s.BootAnimation
                ? $"Stil: {(s.BootStyle == "stripe" ? "Streifen-Logo" : "Standard")} · max. {s.BootMaxSeconds:0} s"
                : "Kein Intro beim Start",
            "boot", "Start-Animation",
            () => s.BootAnimation,
            v => s.BootAnimation = v));

        gSystem.Children.Add(OsToggleCard(
            "", "Sound-Booster & Lautstärke",
            () => s.SoundBoostEnabled
                ? $"Booster: {s.SoundBoostPercent:0} % · Bass +{s.SoundBassBoostDb:0} dB"
                : (s.VolumeKeepMax || s.VolumeKeepMicMax
                    ? "Auto-Maximum aktiv"
                    : $"Ausgabe: {Math.Round(VolumeEngine.GetOutput() * 100):0} %"),
            "volume", "Lautstärke",
            () => s.SoundBoostEnabled || s.VolumeKeepMax || s.VolumeKeepMicMax,
            v =>
            {
                if (v) s.SoundBoostEnabled = true;
                else { s.SoundBoostEnabled = false; s.VolumeKeepMax = false; s.VolumeKeepMicMax = false; s.VolumeKeepMicBoost = false; }
            }));

        gSystem.Children.Add(OsToggleCard(
            "\uE790", "PC-Beleuchtung (RGB)",
            () => s.RgbEnabled
                ? (RgbEngine.HardwareFound ? $"Aktiv · Modus: {s.RgbMode}" : "An (kein RGB-Gerät erkannt)")
                : "RGB-Steuerung aus",
            "rgb", "PC-Beleuchtung",
            () => s.RgbEnabled,
            v => s.RgbEnabled = v));

        gSystem.Children.Add(OsToggleCard(
            "\uE765", "Tastatur-RGB (FUN68 & mehr)",
            () => s.KeyboardRgbEnabled
                ? (KeyboardRgbEngine.ActiveControllerReady ? $"Aktiv · {KeyboardRgbEngine.PrimaryDeviceLabel}" : KeyboardRgbEngine.PrimaryDeviceLabel)
                : (KeyboardRgbEngine.HasSupportedKeyboard ? "Unterstützte Tastatur erkannt · Aus" : "Tastatur-RGB aus"),
            "keyboard", "Tastatur-RGB",
            () => s.KeyboardRgbEnabled,
            v => { s.KeyboardRgbEnabled = v; KeyboardRgbEngine.Apply(); }));

        gSystem.Children.Add(OsToggleCard(
            "\uE9D9", "Custom Task-Manager",
            () => s.TaskManagerEnabled
                ? (TaskManagerSystemHook.IsSystemReplaced()
                    ? "Aktiv · Ersetzt Windows Task-Manager systemweit"
                    : (s.TaskManagerInterceptShortcut ? "Aktiv · Strg+Shift+Esc öffnet FancyEngine" : "Aktiv (über Tray / Einstellungen)"))
                : "Aus (Standard Windows Task-Manager)",
            "taskmgr", "Task-Manager",
            () => s.TaskManagerEnabled,
            v => s.TaskManagerEnabled = v));

        gSystem.Children.Add(OsToggleCard(
            "\uE99A", "KI & MCP-Server (/fancyengine)",
            () => s.McpEnabled
                ? (FancyMcpServer.IsRunning ? $"Aktiv · Port {FancyMcpServer.ActivePort} · {FancyMcpServer.ToolCount} Tools" : "Aktiv (startet …)")
                : "Aus (muss erst aktiviert werden)",
            "mcp", "KI & MCP",
            () => s.McpEnabled,
            v => { s.McpEnabled = v; FancyMcpServer.Apply(); }));

        gSystem.Children.Add(OsToggleCard(
            "", "Mit Windows starten",
            () => Autostart.IsEnabled ? "Startet automatisch nach Anmeldung" : "Nur manueller Start",
            "system", "System",
            () => Autostart.IsEnabled,
            v => { try { Autostart.Set(v); } catch (Exception ex) { Config.Log(ex); } },
            callChanged: false));

        p.Children.Add(gSystem);

        SyncSummaryAndCards();
        return p;
    }
}
