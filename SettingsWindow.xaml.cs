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

/// <summary>Einstellungen: Seitenleiste + Karten. Jede Änderung wird sofort angewendet und gespeichert.</summary>
public partial class SettingsWindow : Window
{
    static readonly (string Key, string Glyph, string Title, string? Group, string Keywords)[] Pages =
    [
        ("home",      "\uE80F", "Home",               "ÜBERSICHT",          "übersicht dashboard start schnellstart status"),
        ("os",        "\uE770", "OS",                 null,                 "os zentrale betriebssystem shell desktop modus"),
        ("presets",   "",      "Vorlagen",           null,                 "presets homescreens layouts themes designs"),

        ("desktop",   "",      "Desktop & Widgets",  "DESKTOP & MENÜS",    "widgets uhr kalender wetter spotify musik discord countdown visualizer banner anordnen schriftfarbe hintergrundfarbe farbe textfarbe"),
        ("apps",      "",      "Desktop-Apps",       null,                 "symbole icons verknüpfungen website shortcuts"),
        ("dock",      "",      "Dock",               null,                 "leiste angeheftet programme schnellstart"),
        ("startmenu", "\uE71D", "Startmenü",          null,                 "windows taste start button symbol launcher angeheftet menü"),
        ("search",    "\uE721", "Windows-Suche",      null,                 "suchfeld suchleiste aktuelle suchen bing google hintergrundbild win+s"),
        ("taskbar",   "",      "Taskleiste",         null,                 "transparent translucenttb blur acryl klar ausblenden"),

        ("wallpaper", "",      "Hintergründe",       "HINTERGRUND & OPTIK","wallpaper video youtube web szene zufall zeitplan bibliothek monitor"),
        ("weimport",  "\uE896", "Wallpaper Engine",   null,                 "steam workshop import sync konvertieren pkg"),
        ("look",      "",      "Design & Farben",    null,                 "akzentfarbe schrift font app hintergrund name theme"),
        ("windows",   "\uE737", "Fenster & Effekte",  null,                 "wobbly wackeln jelly smooth titelleiste tab animation swipe einblenden alt ziehen verschieben skalieren linux"),
        ("cursor",    "\uE962", "Mauszeiger",         null,                 "cursor zeiger pfeil hand cur ani"),

        ("volume",    "",      "Lautstärke & Audio", "AUDIO & HARDWARE",   "sound booster equalizer apo bass mikrofon lautsprecher 600% sound ultimate"),
        ("rgb",       "\uE790", "PC-Beleuchtung",     null,                 "rgb led mystic light msi gaming mode verlauf farben"),
        ("keyboard",  "\uE765", "Tastatur-RGB",       null,                 "tastatur keyboard rgb beleuchtung farben per key"),

        ("taskmgr",   "\uE9D9", "Task-Manager",       "SYSTEM & SICHERHEIT","prozesse cpu ram leistung taskmanager"),
        ("notify",    "",      "Benachrichtigungen", null,                 "mitteilungen toast banner nicht stören dnd"),
        ("lock",      "",      "Sperrbildschirm",    null,                 "pin sperren win+l lockscreen video passwort"),
        ("boot",      "",      "Start-Intro",        null,                 "boot animation startanimation video balken wipe streifen"),
        ("mcp",       "\uE99A", "KI & MCP",           null,                 "ki ai mcp server agent claude antigravity popups"),
        ("system",    "",      "System & Updates",   null,                 "autostart github update tastenkürzel hotkeys zurücksetzen ordner beenden"),
    ];

    static readonly string[] Swatches =
        ["#38C6F4", "#0A84FF", "#7C5CFF", "#BF5AF2", "#FF6FAE", "#FF375F", "#FF7A45", "#FFB020", "#30D158", "#00C2A8", "#E5E5EA"];

    static readonly string[] FontChoices =
        ["Segoe UI", "Segoe UI Variable Display", "Bahnschrift", "Cascadia Code", "Consolas", "Georgia", "Century Gothic"];

    readonly DispatcherTimer _apply = new() { Interval = TimeSpan.FromMilliseconds(70) };
    readonly DispatcherTimer _save = new() { Interval = TimeSpan.FromMilliseconds(500) };
    readonly Dictionary<string, RadioButton> _nav = new();
    System.Threading.CancellationTokenSource? _kbResCts;
    bool _easySetupBusy;
    string _page = "home";
    bool _showInactiveWidgets;

    public SettingsWindow()
    {
        InitializeComponent();
        VersionFooterText.Text = $"v{AutoUpdater.CurrentVersionText} · Änderungen werden sofort gespeichert";
        SourceInitialized += (_, _) => { Native.UseDarkTitleBar(this); Native.RoundCorners(this); };

        _apply.Tick += (_, _) => { _apply.Stop(); App.Current.ApplySettings(); };
        _save.Tick += (_, _) => { _save.Stop(); SaveNow(); };
        Closed += (_, _) =>
        {
            try { _ytCts?.Cancel(); } catch { }
            try { _weCts?.Cancel(); } catch { }
            try { _kbResCts?.Cancel(); } catch { }
            if (_apply.IsEnabled)
            {
                _apply.Stop();
                if (!App.Exiting) App.Current.ApplySettings();
            }
            if (_save.IsEnabled) { _save.Stop(); SaveNow(); }
            AppBackdropImage.Source = null;
            PageHost.Content = null;
        };

        BuildNav("");
        ShowPage("home");
        SyncEditMode();
        ApplyAppBackdrop();
        Loaded += (_, _) => PlaySlideIn(centerOnWorkArea: true);
    }

    void BuildNav(string query)
    {
        Nav.Children.Clear();
        _nav.Clear();
        var q = (query ?? "").Trim();
        bool filtering = q.Length > 0;
        string? pendingGroup = null;
        int matchCount = 0;

        foreach (var (key, glyph, title, group, keywords) in Pages)
        {
            if (!string.IsNullOrEmpty(group)) pendingGroup = group;

            if (filtering &&
                !title.Contains(q, StringComparison.CurrentCultureIgnoreCase) &&
                !keywords.Contains(q, StringComparison.CurrentCultureIgnoreCase) &&
                !(pendingGroup?.Contains(q, StringComparison.CurrentCultureIgnoreCase) ?? false))
                continue;

            if (pendingGroup != null)
            {
                Nav.Children.Add(new TextBlock
                {
                    Text = pendingGroup,
                    FontSize = 10,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = new SolidColorBrush(Color.FromArgb(0x66, 255, 255, 255)),
                    Margin = new Thickness(12, Nav.Children.Count == 0 ? 0 : 14, 0, 5)
                });
                pendingGroup = null;
            }

            var rb = new RadioButton
            {
                Content = title,
                Tag = glyph,
                GroupName = "nav",
                Style = (Style)FindResource("NavItem"),
                IsChecked = key == _page
            };
            rb.Checked += (_, _) => { if (_page != key || PageHost.Content == null) ShowPage(key); };
            _nav[key] = rb;
            Nav.Children.Add(rb);
            matchCount++;
        }

        if (matchCount == 0)
        {
            Nav.Children.Add(new TextBlock
            {
                Text = "Keine passende Funktion gefunden.",
                FontSize = 12,
                Foreground = Subtle,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(12, 10, 12, 0)
            });
        }
    }

    void NavSearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        var q = NavSearchBox.Text ?? "";
        NavSearchPlaceholder.Visibility = string.IsNullOrEmpty(q) ? Visibility.Visible : Visibility.Collapsed;
        NavSearchClear.Visibility = string.IsNullOrEmpty(q) ? Visibility.Collapsed : Visibility.Visible;
        BuildNav(q);
    }

    void NavSearchBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            NavSearchBox.Text = "";
            e.Handled = true;
        }
        else if (e.Key == Key.Enter && _nav.Count > 0)
        {
            ShowPage(_nav.Keys.First());
            e.Handled = true;
        }
    }

    void NavSearchClear_Click(object sender, RoutedEventArgs e)
    {
        NavSearchBox.Text = "";
        NavSearchBox.Focus();
    }

    /// <summary>Slidet das Einstellungsfenster entsprechend den Intro-Swipe-Einstellungen ein.</summary>
    public void PlaySlideIn(bool centerOnWorkArea = true) =>
        WindowSwipeEngine.AnimateWpf(this, centerOnWorkArea);

    public void ApplyAppBackdrop()
    {
        var bmp = AppBackdrops.LoadBitmap(Config.Current.AppBackdrop, decodeWidth: 1600);
        AppBackdropImage.Source = bmp;
        AppBackdropImage.Opacity = Math.Clamp(Config.Current.AppBackdropOpacity, 0.08, 0.85);
        AppBackdropScrim.Visibility = bmp != null ? Visibility.Visible : Visibility.Collapsed;
    }

    // ---------- Navigation ----------
    public void ShowPage(string key)
    {
        _page = key;
        if (_nav.TryGetValue(key, out var rb) && rb.IsChecked != true) rb.IsChecked = true;
        PageHost.Content = key switch
        {
            "home" => HomePage(),
            "os" => OsPage(),
            "desktop" => DesktopPage(),
            "presets" => PresetsPage(),
            "dock" => DockPage(),
            "startmenu" => StartMenuPage(),
            "search" => SearchPage(),
            "apps" => AppsPage(),
            "wallpaper" => WallpaperPage(),
            "weimport" => WallpaperEngineImportPage(),
            "rgb" => RgbPage(),
            "keyboard" => KeyboardRgbPage(),
            "taskbar" => TaskbarPage(),
            "taskmgr" => TaskManagerPage(),
            "notify" => NotifyPage(),
            "volume" => VolumePage(),
            "look" => LookPage(),
            "windows" => WindowsPage(),
            "cursor" => CursorPage(),
            "lock" => LockPage(),
            "boot" => BootPage(),
            "mcp" => McpPage(),
            "system" => SystemPage(),
            _ => HomePage(),
        };
        Scroller.ScrollToTop();
    }

    public void RefreshDockPage() => RefreshPage("dock");

    public void RefreshPage(string key)
    {
        if (_page != key) return;
        double offset = Scroller.VerticalOffset;
        ShowPage(key);
        Scroller.UpdateLayout();
        Scroller.ScrollToVerticalOffset(offset); // Position beim Neuaufbau behalten
    }

    public void SyncEditMode() =>
        EditButtonText.Text = App.Current.EditMode ? "Fertig mit Anordnen" : "Widgets anordnen";

    void Edit_Click(object sender, RoutedEventArgs e) => App.Current.SetEditMode(!App.Current.EditMode);
    void Min_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    void Close_Click(object sender, RoutedEventArgs e) => Close();

    void WeSyncCancel_Click(object sender, RoutedEventArgs e) => _weCts?.Cancel();
    void WeSyncClose_Click(object sender, RoutedEventArgs e) => WeSyncOverlay.Visibility = Visibility.Collapsed;
    void WeSyncGallery_Click(object sender, RoutedEventArgs e)
    {
        WeSyncOverlay.Visibility = Visibility.Collapsed;
        ShowPage("wallpaper");
    }

    void ShowWeSyncProgress(string title, string subtitle)
    {
        WeSyncOverlay.Visibility = Visibility.Visible;
        WeSyncBadge.Background = new SolidColorBrush(Color.FromArgb(0x38, 0x38, 0xC6, 0xF4));
        WeSyncBadge.BorderBrush = new SolidColorBrush(Color.FromArgb(0x88, 0x38, 0xC6, 0xF4));
        WeSyncBadgeText.Foreground = new SolidColorBrush(Color.FromRgb(0xA8, 0xEA, 0xFF));
        WeSyncBadgeText.Text = "WALLPAPER ENGINE SYNC";
        WeSyncTitle.Text = title;
        WeSyncSubtitle.Text = subtitle;
        WeSyncBarWrap.Visibility = Visibility.Visible;
        WeSyncPercent.Visibility = Visibility.Visible;
        WeSyncBarFill.Width = 0;
        WeSyncPercent.Text = "0 %";
        WeSyncStats.Children.Clear();
        WeSyncStats.Visibility = Visibility.Collapsed;
        WeSyncErrorBox.Visibility = Visibility.Collapsed;
        WeSyncErrorText.Text = "";
        WeSyncCancelBtn.Visibility = Visibility.Visible;
        WeSyncGalleryBtn.Visibility = Visibility.Collapsed;
        WeSyncCloseBtn.Visibility = Visibility.Collapsed;
    }

    void UpdateWeSyncProgress(double percent, string status)
    {
        if (!IsLoaded) return;
        double p = Math.Clamp(percent, 0, 100);
        WeSyncSubtitle.Text = status;
        double maxW = WeSyncBarWrap.ActualWidth > 40 ? WeSyncBarWrap.ActualWidth : 540;
        WeSyncBarFill.Width = (p / 100.0) * maxW;
        WeSyncPercent.Text = $"{p:0} %";
    }

    void ShowWeSyncResult(WallpaperEngineImportResult res, bool nothingFound = false)
    {
        WeSyncOverlay.Visibility = Visibility.Visible;
        WeSyncBarWrap.Visibility = Visibility.Collapsed;
        WeSyncPercent.Visibility = Visibility.Collapsed;
        WeSyncCancelBtn.Visibility = Visibility.Collapsed;
        WeSyncCloseBtn.Visibility = Visibility.Visible;

        bool hasErrors = res.FailedCount > 0 || res.Errors.Count > 0 || nothingFound;
        bool hasSuccess = res.ImportedCount > 0 || res.SettingsApplied || res.SkippedExistingCount > 0;

        if (res.Cancelled)
        {
            WeSyncBadge.Background = new SolidColorBrush(Color.FromArgb(0x40, 0xFF, 0xB0, 0x20));
            WeSyncBadge.BorderBrush = new SolidColorBrush(Color.FromArgb(0x90, 0xFF, 0xB0, 0x20));
            WeSyncBadgeText.Foreground = new SolidColorBrush(Color.FromRgb(0xFF, 0xDB, 0x8A));
            WeSyncBadgeText.Text = "ABGEBROCHEN";
            WeSyncTitle.Text = "Synchronisierung abgebrochen";
        }
        else if (hasSuccess && !hasErrors)
        {
            WeSyncBadge.Background = new SolidColorBrush(Color.FromArgb(0x40, 0x30, 0xD1, 0x58));
            WeSyncBadge.BorderBrush = new SolidColorBrush(Color.FromArgb(0x90, 0x30, 0xD1, 0x58));
            WeSyncBadgeText.Foreground = new SolidColorBrush(Color.FromRgb(0x88, 0xF5, 0xA8));
            WeSyncBadgeText.Text = "ERFOLGREICH SYNCHRONISIERT";
            WeSyncTitle.Text = res.ImportedCount > 0
                ? $"{res.ImportedCount} Wallpaper erfolgreich übertragen!"
                : "Alles bereits auf dem neuesten Stand!";
        }
        else if (hasSuccess && hasErrors)
        {
            WeSyncBadge.Background = new SolidColorBrush(Color.FromArgb(0x40, 0xFF, 0xB0, 0x20));
            WeSyncBadge.BorderBrush = new SolidColorBrush(Color.FromArgb(0x90, 0xFF, 0xB0, 0x20));
            WeSyncBadgeText.Foreground = new SolidColorBrush(Color.FromRgb(0xFF, 0xDB, 0x8A));
            WeSyncBadgeText.Text = "TEILWEISE ERFOLGREICH";
            WeSyncTitle.Text = $"{res.ImportedCount} übertragen · Hinweise vorhanden";
        }
        else
        {
            WeSyncBadge.Background = new SolidColorBrush(Color.FromArgb(0x45, 0xFF, 0x45, 0x3A));
            WeSyncBadge.BorderBrush = new SolidColorBrush(Color.FromArgb(0x99, 0xFF, 0x6B, 0x6B));
            WeSyncBadgeText.Foreground = new SolidColorBrush(Color.FromRgb(0xFF, 0xA4, 0xA0));
            WeSyncBadgeText.Text = "SYNCHRONISIERUNG FEHLGESCHLAGEN";
            WeSyncTitle.Text = "Es konnte nichts übertragen werden";
        }

        WeSyncSubtitle.Text = res.Summary;
        WeSyncGalleryBtn.Visibility = (res.ImportedCount > 0 || res.SkippedExistingCount > 0) ? Visibility.Visible : Visibility.Collapsed;

        // Statistik-Pills
        WeSyncStats.Children.Clear();
        void AddStat(string text, Color bg, Color fg)
        {
            WeSyncStats.Children.Add(new Border
            {
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(12, 6, 12, 6),
                Margin = new Thickness(4),
                Background = new SolidColorBrush(bg),
                BorderBrush = new SolidColorBrush(Color.FromArgb(0x40, 255, 255, 255)),
                BorderThickness = new Thickness(1),
                Child = new TextBlock { Text = text, FontSize = 12.5, FontWeight = FontWeights.SemiBold, Foreground = new SolidColorBrush(fg) }
            });
        }

        if (res.ImportedCount > 0) AddStat($"✓ {res.ImportedCount} erfolgreich", Color.FromArgb(0x44, 0x30, 0xD1, 0x58), Color.FromRgb(0x8E, 0xF7, 0xAD));
        if (res.ConvertedWebmCount > 0) AddStat($"🎬 {res.ConvertedWebmCount} WebM→MP4", Color.FromArgb(0x44, 0x7C, 0x5C, 0xFF), Color.FromRgb(0xC9, 0xBA, 0xFF));
        if (res.SkippedExistingCount > 0) AddStat($"• {res.SkippedExistingCount} bereits vorhanden", Color.FromArgb(0x38, 0x38, 0xC6, 0xF4), Color.FromRgb(0xA6, 0xE7, 0xFF));
        if (res.SkippedUnsupportedCount > 0) AddStat($"• {res.SkippedUnsupportedCount} Szenen/Web übersprungen", Color.FromArgb(0x38, 0xFF, 0xB0, 0x20), Color.FromRgb(0xFF, 0xDB, 0x8A));
        if (res.FailedCount > 0) AddStat($"✕ {res.FailedCount} fehlgeschlagen", Color.FromArgb(0x48, 0xFF, 0x45, 0x3A), Color.FromRgb(0xFF, 0xA8, 0xA4));
        if (res.SettingsApplied) AddStat("⚙ Einstellungen übernommen", Color.FromArgb(0x38, 0x0A, 0x84, 0xFF), Color.FromRgb(0x9E, 0xCC, 0xFF));
        WeSyncStats.Visibility = WeSyncStats.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        // Fehlerdetails anzeigen, wenn etwas schief lief
        if (res.Errors.Count > 0)
        {
            WeSyncErrorHeader.Text = res.Errors.Count == 1 ? "Was nicht geklappt hat:" : $"Was nicht geklappt hat ({res.Errors.Count}):";
            WeSyncErrorText.Text = string.Join("\n", res.Errors.Take(20).Select(e => "• " + e))
                + (res.Errors.Count > 20 ? $"\n… und {res.Errors.Count - 20} weitere Einträge." : "");
            WeSyncErrorBox.Visibility = Visibility.Visible;
        }
        else
        {
            WeSyncErrorBox.Visibility = Visibility.Collapsed;
        }
    }

    void Changed()
    {
        _apply.Stop(); _apply.Start();
        _save.Stop(); _save.Start();
    }

    static void SaveNow()
    {
        try { Config.Save(); } catch (Exception ex) { Config.Log(ex); }
    }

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
        AddQuickBtn("Wallpaper Engine Sync", () => ShowPage("weimport"));
        AddQuickBtn("Startmenü", () => ShowPage("startmenu"));
        AddQuickBtn("Windows-Suche", () => ShowPage("search"));
        AddQuickBtn("Fenster & Effekte", () => ShowPage("windows"));
        AddQuickBtn("Tastatur-RGB", () => ShowPage("keyboard"));
        AddQuickBtn("Task-Manager", () => ShowPage("taskmgr"));
        AddQuickBtn("KI & MCP", () => ShowPage("mcp"));
        AddQuickBtn("Mauszeiger", () => ShowPage("cursor"));
        AddQuickBtn(App.Current.EditMode ? "Anordnen beenden" : "Widgets anordnen", () => { App.Current.SetEditMode(!App.Current.EditMode); RefreshPage("home"); });
        AddQuickBtn("Vorlagen", () => ShowPage("presets"));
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

    static readonly string[] DefaultDesktopWidgets = ["label", "clock", "calendar", "visualizer", "media"];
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

        // ---- Kompakte Schnell-Übersicht aller 10 Widgets (sofort erkennbar, was an/aus ist) ----
        p.Children.Add(Section("Widgets ein- & ausschalten"));
        var quickGrid = new System.Windows.Controls.Primitives.UniformGrid { Columns = 2, Margin = new Thickness(0, 6, 0, 8) };
        foreach (var (key, name, _) in App.WidgetTypes)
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
        var activeWidgets = App.WidgetTypes.Where(w => s.Widget(w.Key).Enabled).ToList();
        var inactiveWidgets = App.WidgetTypes.Where(w => !s.Widget(w.Key).Enabled).ToList();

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
        _ => "",
    };

    Border BuildWidgetDetailCard(string key, string name)
    {
        var s = Config.Current;
        var c = s.Widget(key);
        var glyph = WidgetGlyph(key);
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
            _ => "Deine wichtigsten Apps als Dock",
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
                rows.Add(Row("Start-Knopf anzeigen", "Öffnet das FancyEngine-Startmenü", Toggle(s.DockShowStart, v => s.DockShowStart = v)));
                rows.Add(Row("Apps im Dock", $"{s.DockItems.Count} Apps", Btn("Bearbeiten", () => ShowPage("dock"))));
                break;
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
                HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 6, 12, 0)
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

    FrameworkElement AppsPage()
    {
        var p = Page("Desktop-Apps", "Die normalen Windows-Symbole werden ausgeblendet. Lege nur die Apps auf den Desktop, die du willst – jede ist ein eigenes Widget, das du frei verschieben und vergrößern kannst.");
        var s = Config.Current;

        p.Children.Add(Card(
            Row("Windows-Desktopsymbole ausblenden", "Wie Rechtsklick → Ansicht → Desktopsymbole anzeigen. Beim Beenden von FancyEngine kommen sie zurück.",
                Toggle(s.HideDesktopIcons, v => s.HideDesktopIcons = v), ""),
            Row("Symbolgröße", "Für alle Desktop-Apps (einzelne kannst du im Anordnen-Modus an der Ecke ziehen)",
                SliderBox(28, 96, s.DesktopIconSize, v => $"{v:0} px", v => s.DesktopIconSize = v, snap: 2), ""),
            Row("Anordnen & Raster", "Apps kannst du jederzeit direkt auf dem Desktop ziehen (rastet sauber im Raster ein · Alt = frei). Oder alle sauber neu anordnen:",
                Buttons(
                    Btn(App.Current.EditMode ? "Fertig" : "Widgets anordnen", () => { App.Current.SetEditMode(!App.Current.EditMode); RefreshPage("apps"); }, accent: true),
                    Btn("Sauber im Raster anordnen", () => { App.Current.ResetDesktopAppPositions(); })), "")));

        // ---- Aktuelle Desktop-Apps ----
        var apps = s.DesktopApps;
        p.Children.Add(Section($"Auf dem Desktop ({apps.Count})"));
        var rows = new List<UIElement>();
        if (apps.Count == 0)
            rows.Add(Row("Noch keine Apps auf dem Desktop", "Übernimm deine bisherigen Symbole oder füge unten einzelne Apps hinzu.", null, ""));
        foreach (var app in apps.ToList())
        {
            var name = new TextBox { Text = app.Name, Width = 240, HorizontalAlignment = HorizontalAlignment.Left };
            name.TextChanged += (_, _) => { app.Name = name.Text; Changed(); };
            var g = new Grid { Margin = new Thickness(0, 8, 0, 8) };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.ColumnDefinitions.Add(new ColumnDefinition());
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var icon = DockWidget.DockIcon(new DockItem { Name = app.Name, Path = app.Path }, 30);
            icon.Margin = new Thickness(0, 0, 14, 0);
            g.Children.Add(icon);
            var mid = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            mid.Children.Add(name);
            mid.Children.Add(new TextBlock { Text = app.Path, FontSize = 11, Foreground = Subtle, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(2, 4, 0, 0) });
            Grid.SetColumn(mid, 1);
            g.Children.Add(mid);
            var del = IconBtn("", "Vom Desktop entfernen", () => App.Current.RemoveDesktopApp(app));
            del.Margin = new Thickness(12, 0, 0, 0);
            Grid.SetColumn(del, 2);
            g.Children.Add(del);
            rows.Add(g);
        }
        p.Children.Add(Card(rows.ToArray()));

        // ---- Website als Desktop-App hinzufügen ----
        p.Children.Add(Section("Website als App hinzufügen"));
        var webUrlBox = new TextBox { VerticalAlignment = VerticalAlignment.Center };
        var webUrlHint = new TextBlock
        {
            Text = "Website-URL eingeben (z. B. youtube.com oder https://twitch.tv)",
            Foreground = Subtle, FontSize = 13, IsHitTestVisible = false,
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 12, 0)
        };
        webUrlBox.TextChanged += (_, _) => webUrlHint.Visibility = string.IsNullOrEmpty(webUrlBox.Text) ? Visibility.Visible : Visibility.Collapsed;
        var webUrlWrap = new Grid { Children = { webUrlBox, webUrlHint } };

        var webNameBox = new TextBox { Width = 170, VerticalAlignment = VerticalAlignment.Center };
        var webNameHint = new TextBlock
        {
            Text = "Name (optional)",
            Foreground = Subtle, FontSize = 13, IsHitTestVisible = false,
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 8, 0)
        };
        webNameBox.TextChanged += (_, _) => webNameHint.Visibility = string.IsNullOrEmpty(webNameBox.Text) ? Visibility.Visible : Visibility.Collapsed;
        var webNameWrap = new Grid { Margin = new Thickness(8, 0, 8, 0), Children = { webNameBox, webNameHint } };

        var webMsg = new TextBlock { FontSize = 12, Foreground = new SolidColorBrush(Color.FromRgb(0xFF, 0x6B, 0x6B)), Margin = new Thickness(2, 6, 0, 0), Visibility = Visibility.Collapsed };

        void AddWebsiteShortcut(string rawUrl, string? customName = null)
        {
            var u = (rawUrl ?? "").Trim();
            if (string.IsNullOrWhiteSpace(u))
            {
                webMsg.Text = "Bitte zuerst eine Website-URL eingeben (z. B. youtube.com).";
                webMsg.Visibility = Visibility.Visible;
                return;
            }
            if (!u.StartsWith("http://", StringComparison.OrdinalIgnoreCase) && !u.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                u = "https://" + u;
            if (!Uri.TryCreate(u, UriKind.Absolute, out var uri) || string.IsNullOrWhiteSpace(uri.Host) || !uri.Host.Contains('.'))
            {
                webMsg.Text = "Bitte eine gültige Website-Adresse eingeben (z. B. https://youtube.com).";
                webMsg.Visibility = Visibility.Visible;
                return;
            }

            var label = (customName ?? "").Trim();
            if (string.IsNullOrEmpty(label))
            {
                var host = uri.Host.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? uri.Host[4..] : uri.Host;
                var dot = host.IndexOf('.');
                var stem = dot > 0 ? host[..dot] : host;
                label = stem.Length > 0 ? char.ToUpper(stem[0]) + stem[1..] : host;
            }

            webMsg.Visibility = Visibility.Collapsed;
            App.Current.AddDesktopApp(label, uri.ToString());
        }

        var addWebBtn = Btn("Auf Desktop legen", () => AddWebsiteShortcut(webUrlBox.Text, webNameBox.Text), accent: true);
        webUrlBox.KeyDown += (_, e) => { if (e.Key == Key.Enter) AddWebsiteShortcut(webUrlBox.Text, webNameBox.Text); };
        webNameBox.KeyDown += (_, e) => { if (e.Key == Key.Enter) AddWebsiteShortcut(webUrlBox.Text, webNameBox.Text); };

        var webInputRow = new Grid { Margin = new Thickness(0, 6, 0, 10) };
        webInputRow.ColumnDefinitions.Add(new ColumnDefinition());
        webInputRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        webInputRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        webInputRow.Children.Add(webUrlWrap);
        Grid.SetColumn(webNameWrap, 1);
        webInputRow.Children.Add(webNameWrap);
        Grid.SetColumn(addWebBtn, 2);
        webInputRow.Children.Add(addWebBtn);

        var quickSites = new WrapPanel { Margin = new Thickness(0, 2, 0, 4) };
        foreach (var (sName, sUrl) in new (string, string)[]
                 {
                     ("YouTube", "https://www.youtube.com"),
                     ("Twitch", "https://www.twitch.tv"),
                     ("ChatGPT", "https://chatgpt.com"),
                     ("GitHub", "https://github.com"),
                     ("Netflix", "https://www.netflix.com"),
                     ("Discord Web", "https://discord.com/app"),
                     ("Spotify Web", "https://open.spotify.com"),
                 })
        {
            var siteChip = new Border
            {
                CornerRadius = new CornerRadius(9), Padding = new Thickness(10, 5, 10, 5), Margin = new Thickness(0, 0, 8, 8),
                Cursor = Cursors.Hand, Background = new SolidColorBrush(Color.FromArgb(0x16, 255, 255, 255)),
                BorderBrush = new SolidColorBrush(Color.FromArgb(0x22, 255, 255, 255)), BorderThickness = new Thickness(1),
                ToolTip = $"{sUrl} auf den Desktop legen",
                Child = new TextBlock { Text = "+ " + sName, Foreground = Brushes.White, FontSize = 12 }
            };
            var capName = sName; var capUrl = sUrl;
            siteChip.MouseLeftButtonUp += (_, _) => AddWebsiteShortcut(capUrl, capName);
            quickSites.Children.Add(siteChip);
        }

        var webBlock = new StackPanel
        {
            Children =
            {
                Row("Website auf dem Homescreen ablegen", "Öffnet beim Klick direkt im Browser – das Website-Icon (Favicon) wird automatisch geladen", null, "\uE774"),
                webInputRow,
                quickSites,
                webMsg
            }
        };
        p.Children.Add(Card(webBlock));

        // ---- Von deinem bisherigen Desktop ----
        var folder = ShellSettings.DesktopFolderItems()
            .Where(f => !apps.Any(a => string.Equals(a.Path, f.Path, StringComparison.OrdinalIgnoreCase))).ToList();
        p.Children.Add(Section("Von deinem Windows-Desktop"));
        var chips = new WrapPanel { Margin = new Thickness(0, 4, 0, 8) };
        foreach (var f in folder)
        {
            var chip = new Border
            {
                CornerRadius = new CornerRadius(10), Padding = new Thickness(8, 6, 12, 6), Margin = new Thickness(0, 0, 8, 8), Cursor = Cursors.Hand,
                Background = new SolidColorBrush(Color.FromArgb(0x12, 255, 255, 255)), ToolTip = "Zum Desktop hinzufügen",
                Child = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Children =
                    {
                        DockWidget.DockIcon(new DockItem { Name = f.Name, Path = f.Path }, 22),
                        new TextBlock { Text = f.Name, Foreground = Brushes.White, FontSize = 13, Margin = new Thickness(8, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center },
                        new TextBlock { Text = "", FontFamily = (FontFamily)FindResource("IconFont"), Foreground = Subtle, FontSize = 11, VerticalAlignment = VerticalAlignment.Center }
                    }
                }
            };
            chip.MouseLeftButtonUp += (_, _) => App.Current.AddDesktopApp(f.Name, f.Path);
            chips.Children.Add(chip);
        }
        var importAll = Btn($"Alle übernehmen ({folder.Count})", () => App.Current.ImportDesktopIcons(), accent: true);
        importAll.IsEnabled = folder.Count > 0;
        p.Children.Add(Card(
            Row("Bisherige Desktopsymbole", folder.Count == 0 ? "Alles schon übernommen." : "Klicke einzelne an oder übernimm alle auf einmal.", importAll, ""),
            chips));

        p.Children.Add(Section("Andere App hinzufügen"));
        p.Children.Add(AppPicker("Klicke auf eine App, um sie auf den Desktop zu legen.", App.Current.AddDesktopApp));
        return p;
    }

    string? _newScheduleFile;
    System.Threading.CancellationTokenSource? _ytCts;
    string _ytLastUrl = "";
    string? _selectedMonitorId;

    FrameworkElement WallpaperPage()
    {
        var p = Page("Hintergrund", "Verwalte jeden Bildschirm einzeln: eigenes animiertes Wallpaper, Widgets & Desktop-Apps pro Monitor – oder nur Hintergrund auf Nebenmonitoren.");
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

        // ---- 1. Multi-Monitor-Übersicht ----
        p.Children.Add(Section("Bildschirme & Multi-Monitor"));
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
            var presetWrap = new WrapPanel { Margin = new Thickness(0, 2, 0, 2) };
            presetMainFullSubWall.Margin = new Thickness(0, 2, 8, 2);
            presetMainOnly.Margin = new Thickness(0, 2, 8, 2);
            presetAllFull.Margin = new Thickness(0, 2, 0, 2);
            presetWrap.Children.Add(presetMainFullSubWall);
            presetWrap.Children.Add(presetMainOnly);
            presetWrap.Children.Add(presetAllFull);
            monitorRows.Add(Row("Schnell-Vorlagen", "Ein Klick für typische Multi-Monitor-Setups", presetWrap, "\uE945"));
        }

        p.Children.Add(Card(monitorRows.ToArray()));

        // ---- 2. Konfiguration für den ausgewählten Bildschirm ----
        p.Children.Add(Section($"{selectedMon.ShortName} · {selectedMon.ResolutionLabel}"));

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

        p.Children.Add(Card(monModeRows.ToArray()));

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

            p.Children.Add(Card(
                Row($"Widgets auf {selectedMon.ShortName}",
                    "Klicke ein Widget an, um es auf diesem Bildschirm einzuschalten, hierher zu holen oder auszuschalten.",
                    Buttons(moveAllWidgets, resetMonWidgets), ""),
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

            p.Children.Add(Card(
                Row($"Desktop-Apps auf {selectedMon.ShortName}",
                    "Klicke eine App an, um sie diesem Bildschirm zuzuweisen, oder füge eine neue App direkt hier hinzu.",
                    Buttons(addAppOnMon, moveAllApps, manageApps), ""),
                appChips));
        }

        // ---- 3. Hintergrund-Steuerung für den gewählten Bildschirm ----
        if (prof.IsOff)
        {
            p.Children.Add(Card(Row("Bildschirm ist ausgeschaltet",
                $"FancyEngine verwaltet {selectedMon.ShortName} aktuell nicht. Wähle oben „Nur Hintergrund“ für ein reines animiertes Wallpaper oder „Vollständig“ für Wallpaper + Widgets & Apps.",
                Btn("Nur Hintergrund aktivieren", () =>
                {
                    prof.Mode = "wallpaper";
                    prof.ShowWidgets = false;
                    prof.ShowDesktopApps = false;
                    if (isPrimary) s.WallpaperEnabled = true;
                    prof.WallpaperSource = "custom";
                    ApplyAll();
                }, accent: true), "\uE7F4")));
            return p;
        }

        if (!isPrimary && layoutMode == "clone")
        {
            var prim = MonitorHelper.PrimaryMonitor();
            p.Children.Add(Card(Row("Klon-Modus aktiv",
                $"{selectedMon.ShortName} übernimmt automatisch den Hintergrund von {prim.ShortName}. Schalte oben auf „Pro Bildschirm“, um hier ein eigenes Wallpaper zu wählen.",
                Btn($"Zu {prim.ShortName}", () => { _selectedMonitorId = prim.DeviceName; RefreshPage("wallpaper"); }, accent: true), "\uE7F8")));
            return p;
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
            return p;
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
            return p;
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

        var add = Btn("Video, Bild, GIF, WebM, PKG oder HTML hinzufügen …", async () =>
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
                    else if (ext is ".webm" or ".gif" or ".ogv")
                        last = await SceneWallpaper.ImportWebVideoAsync(f, title, null, ext == ".gif", System.Threading.CancellationToken.None);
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
            ? $"Aktiv auf {selectedMon.ShortName} ({curActiveSource}): {WallpaperEngine.GetDisplayName(curActiveFile)} · Rechtsklick auf Kachel = log.txt speichern oder entfernen."
            : $"Klicke auf ein Video, Bild, Web- oder Szenen-Wallpaper für {selectedMon.ShortName}. Rechtsklick = log.txt speichern oder entfernen.";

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

        p.Children.Add(Card(Row($"Hintergründe für {selectedMon.ShortName}", activeDesc, Buttons(exportActiveLog, restoreExamples, folder, add), ""), gallery));

        // ---- Live Wallpaper-Engine-Eigenschaften (Slider, Farben, Optionen, Toggles) ----
        var propsCard = BuildWallpaperPropertiesCard(curActiveFile);
        if (propsCard != null)
        {
            p.Children.Add(Section("Wallpaper-Eigenschaften (Live)"));
            p.Children.Add(propsCard);
        }

        // ---- Zufälliger Hintergrund ----
        p.Children.Add(Section($"Zufälliger Hintergrund ({selectedMon.ShortName})"));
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
                    Filter = "Videos & Bilder|*.mp4;*.m4v;*.wmv;*.mov;*.avi;*.mkv;*.jpg;*.jpeg;*.png;*.bmp;*.webp;*.jfif|Alle Dateien|*.*"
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

            p.Children.Add(Card(
                Row("Neuen Zeitraum anlegen", "Datumsformat: TT.MM. (z. B. 01.12.) oder TT.MM.JJJJ", dateInputs, ""),
                Row("Bezeichnung (optional)", "z. B. Winter, Geburtstag, Weihnachten", Buttons(nameBox, yearlyBox)),
                Row("Bild oder Video", null, Buttons(chosenFileLabel, pickSchedFile, addSched), content: schedMsg)));
        }

        // ---- Wiedergabe ----
        bool curMuted = editPrimaryWallpaper ? s.WallpaperMuted : (prof.WallpaperMuted ?? true);
        double curVol = editPrimaryWallpaper ? s.WallpaperVolume : (prof.WallpaperVolume ?? s.WallpaperVolume);

        p.Children.Add(Section($"Video-Wiedergabe & Ton ({selectedMon.ShortName})"));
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
        return p;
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

    // =====================================================================
    //  Wallpaper Engine 1-Klick-Import
    // =====================================================================
    FrameworkElement? BuildWallpaperPropertiesCard(string? activeManifest)
    {
        if (string.IsNullOrWhiteSpace(activeManifest) ||
            !System.IO.Path.GetFileName(activeManifest).Equals(SceneWallpaper.ManifestFileName, StringComparison.OrdinalIgnoreCase))
            return null;

        var dir = System.IO.Path.GetDirectoryName(activeManifest);
        if (string.IsNullOrEmpty(dir)) return null;
        var projPath = System.IO.Path.Combine(dir, "project.json");
        if (!System.IO.File.Exists(projPath)) return null;

        try
        {
            var opts = new System.Text.Json.JsonDocumentOptions { CommentHandling = System.Text.Json.JsonCommentHandling.Skip, AllowTrailingCommas = true };
            using var doc = System.Text.Json.JsonDocument.Parse(System.IO.File.ReadAllText(projPath), opts);
            if (!doc.RootElement.TryGetProperty("general", out var gen) ||
                !gen.TryGetProperty("properties", out var props) ||
                props.ValueKind != System.Text.Json.JsonValueKind.Object)
                return null;

            var overrides = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
            var manifest = WebWallpaperWindow.TryReadManifest(activeManifest);
            if (!string.IsNullOrWhiteSpace(manifest?.UserPropertiesJson))
            {
                try
                {
                    using var odoc = System.Text.Json.JsonDocument.Parse(manifest.UserPropertiesJson, opts);
                    if (odoc.RootElement.ValueKind == System.Text.Json.JsonValueKind.Object)
                    {
                        foreach (var ov in odoc.RootElement.EnumerateObject())
                        {
                            var v = ov.Value.ValueKind == System.Text.Json.JsonValueKind.Object && ov.Value.TryGetProperty("value", out var iv)
                                ? iv : ov.Value;
                            overrides[ov.Name] = v.ValueKind switch
                            {
                                System.Text.Json.JsonValueKind.True => true,
                                System.Text.Json.JsonValueKind.False => false,
                                System.Text.Json.JsonValueKind.Number when v.TryGetDouble(out var d) => d,
                                System.Text.Json.JsonValueKind.String => v.GetString(),
                                _ => v.GetRawText()
                            };
                        }
                    }
                }
                catch { }
            }

            void PushLive()
            {
                var json = System.Text.Json.JsonSerializer.Serialize(overrides);
                WallpaperEngine.UpdateUserProperties(activeManifest, json);
            }

            var rows = new List<UIElement>();
            foreach (var prop in props.EnumerateObject())
            {
                if (prop.Value.ValueKind != System.Text.Json.JsonValueKind.Object) continue;
                var key = prop.Name;
                var type = prop.Value.TryGetProperty("type", out var tEl) && tEl.ValueKind == System.Text.Json.JsonValueKind.String
                    ? (tEl.GetString() ?? "").ToLowerInvariant() : "";
                if (type is "text" && !prop.Value.TryGetProperty("value", out _)) continue; // Nur Überschrift ohne Wert
                var label = prop.Value.TryGetProperty("text", out var lEl) && lEl.ValueKind == System.Text.Json.JsonValueKind.String
                    ? (lEl.GetString() ?? key) : key;
                label = System.Text.RegularExpressions.Regex.Replace(label, "<[^>]+>", "").Trim();
                if (string.IsNullOrEmpty(label)) label = key;

                prop.Value.TryGetProperty("value", out var defVal);

                if (type == "bool")
                {
                    bool cur = overrides.TryGetValue(key, out var ov) && ov is bool b
                        ? b : (defVal.ValueKind == System.Text.Json.JsonValueKind.True);
                    rows.Add(Row(label, null, Toggle(cur, v => { overrides[key] = v; PushLive(); })));
                }
                else if (type == "slider")
                {
                    double min = prop.Value.TryGetProperty("min", out var mn) && mn.TryGetDouble(out var mnv) ? mnv : 0;
                    double max = prop.Value.TryGetProperty("max", out var mx) && mx.TryGetDouble(out var mxv) ? mxv : 100;
                    if (max <= min) max = min + 1;
                    double cur = overrides.TryGetValue(key, out var ov) && ov is double d
                        ? d : (defVal.ValueKind == System.Text.Json.JsonValueKind.Number && defVal.TryGetDouble(out var dv) ? dv : min);
                    double step = prop.Value.TryGetProperty("step", out var st) && st.TryGetDouble(out var stv) && stv > 0 ? stv : 0;
                    rows.Add(Row(label, null, SliderBox(min, max, cur, v => step >= 1 ? $"{v:0}" : $"{v:0.##}", v => { overrides[key] = v; PushLive(); }, snap: step)));
                }
                else if (type == "combo" && prop.Value.TryGetProperty("options", out var optArr) && optArr.ValueKind == System.Text.Json.JsonValueKind.Array)
                {
                    var items = new List<(string Val, string Lbl)>();
                    foreach (var o in optArr.EnumerateArray())
                    {
                        if (o.ValueKind != System.Text.Json.JsonValueKind.Object) continue;
                        var ovVal = o.TryGetProperty("value", out var ove) ? (ove.ValueKind == System.Text.Json.JsonValueKind.String ? ove.GetString() ?? "" : ove.GetRawText()) : "";
                        var ovLbl = o.TryGetProperty("label", out var ole) && ole.ValueKind == System.Text.Json.JsonValueKind.String ? (ole.GetString() ?? ovVal) : ovVal;
                        items.Add((ovVal, ovLbl));
                    }
                    if (items.Count > 0)
                    {
                        string cur = overrides.TryGetValue(key, out var ov) ? Convert.ToString(ov, System.Globalization.CultureInfo.InvariantCulture) ?? ""
                            : (defVal.ValueKind == System.Text.Json.JsonValueKind.String ? defVal.GetString() ?? "" : defVal.ToString());
                        var cb = new ComboBox { Width = 220 };
                        foreach (var it in items) cb.Items.Add(new ComboBoxItem { Content = it.Lbl, Tag = it.Val });
                        int selIdx = items.FindIndex(x => string.Equals(x.Val, cur, StringComparison.OrdinalIgnoreCase));
                        cb.SelectedIndex = selIdx >= 0 ? selIdx : 0;
                        cb.SelectionChanged += (_, _) =>
                        {
                            if (cb.SelectedItem is ComboBoxItem cbi && cbi.Tag is string sv)
                            {
                                overrides[key] = sv;
                                PushLive();
                            }
                        };
                        rows.Add(Row(label, null, cb));
                    }
                }
                else if (type == "color")
                {
                    string raw = overrides.TryGetValue(key, out var ov) ? Convert.ToString(ov, System.Globalization.CultureInfo.InvariantCulture) ?? "1 1 1"
                        : (defVal.ValueKind == System.Text.Json.JsonValueKind.String ? defVal.GetString() ?? "1 1 1" : "1 1 1");
                    string hex = WeColorToHex(raw);
                    var swatch = new Border
                    {
                        Width = 24, Height = 24, CornerRadius = new CornerRadius(6), Margin = new Thickness(0, 0, 8, 0),
                        Background = new SolidColorBrush(ParseColorOrDefault(hex)),
                        BorderBrush = new SolidColorBrush(Color.FromArgb(0x40, 255, 255, 255)), BorderThickness = new Thickness(1)
                    };
                    var tb = new TextBox { Text = hex, Width = 110 };
                    tb.TextChanged += (_, _) =>
                    {
                        var h = tb.Text.Trim();
                        if (h.StartsWith('#') && h.Length == 7 && TryHexToWeColor(h, out var weCol, out var wpfCol))
                        {
                            swatch.Background = new SolidColorBrush(wpfCol);
                            overrides[key] = weCol;
                            PushLive();
                        }
                    };
                    var ctrl = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Children = { swatch, tb } };
                    rows.Add(Row(label, "Hex-Farbe (z. B. #38C6F4)", ctrl));
                }
                else if (type is "textinput" or "file" or "directory")
                {
                    string cur = overrides.TryGetValue(key, out var ov) ? Convert.ToString(ov) ?? ""
                        : (defVal.ValueKind == System.Text.Json.JsonValueKind.String ? defVal.GetString() ?? "" : "");
                    rows.Add(Row(label, null, Input(cur, v => { overrides[key] = v; PushLive(); }, 220)));
                }
                if (rows.Count >= 24) break;
            }

            if (rows.Count == 0) return null;
            var resetBtn = Btn("Standardwerte", () =>
            {
                overrides.Clear();
                WallpaperEngine.UpdateUserProperties(activeManifest, "{}");
                RefreshPage("wallpaper");
            });
            rows.Add(Row("Eigenschaften zurücksetzen", "Stellt die Standardwerte dieses Wallpapers wieder her", resetBtn, "\uE777"));
            return Card(rows.ToArray());
        }
        catch { return null; }
    }

    static string WeColorToHex(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "#FFFFFF";
        if (raw.StartsWith('#') && raw.Length == 7) return raw.ToUpperInvariant();
        var parts = raw.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length >= 3 &&
            double.TryParse(parts[0], System.Globalization.CultureInfo.InvariantCulture, out var r) &&
            double.TryParse(parts[1], System.Globalization.CultureInfo.InvariantCulture, out var g) &&
            double.TryParse(parts[2], System.Globalization.CultureInfo.InvariantCulture, out var b))
        {
            if (r <= 1.0 && g <= 1.0 && b <= 1.0) { r *= 255; g *= 255; b *= 255; }
            return $"#{(int)Math.Clamp(Math.Round(r), 0, 255):X2}{(int)Math.Clamp(Math.Round(g), 0, 255):X2}{(int)Math.Clamp(Math.Round(b), 0, 255):X2}";
        }
        return "#FFFFFF";
    }

    static Color ParseColorOrDefault(string hex)
    {
        try { return (Color)ColorConverter.ConvertFromString(hex); }
        catch { return Colors.White; }
    }

    static bool TryHexToWeColor(string hex, out string weColor, out Color wpfColor)
    {
        weColor = "1 1 1";
        wpfColor = Colors.White;
        try
        {
            wpfColor = (Color)ColorConverter.ConvertFromString(hex);
            weColor = string.Format(System.Globalization.CultureInfo.InvariantCulture, "{0:0.###} {1:0.###} {2:0.###}",
                wpfColor.R / 255.0, wpfColor.G / 255.0, wpfColor.B / 255.0);
            return true;
        }
        catch { return false; }
    }

    string? _weCustomFolder;
    WallpaperEngineScanResult? _weScan;
    bool _weScanning;
    System.Threading.CancellationTokenSource? _weCts;
    bool _weSkipExisting = true;
    readonly bool _weIncludeScenePreviews = true;
    bool _weApplySettings = true;
    string? _weLastSummary;
    bool _weLastSummaryIsError;
    string _weFilterKind = "all";
    string _weSearchQuery = "";
    bool _weShowAllTiles;

    async void TriggerWeScanAsync()
    {
        if (_weScanning) return;
        _weScanning = true;
        try
        {
            var res = await System.Threading.Tasks.Task.Run(() => WallpaperEngineImporter.Scan(_weCustomFolder));
            _weScan = res;
        }
        catch (Exception ex)
        {
            Config.Log(ex);
        }
        finally
        {
            _weScanning = false;
            if (IsLoaded && _page == "weimport") RefreshPage("weimport");
        }
    }

    FrameworkElement WallpaperEngineImportPage()
    {
        var p = Page("Wallpaper Engine", "Universeller 1-Klick-Konverter: überträgt & konvertiert ALLE deine Wallpaper-Engine-Projekte (Videos, WebM, MKV/MOV/AVI, GIFs, Bilder, Web, Szenen .pkg/entpackt, Presets & Apps) direkt lauffähig nach FancyEngine.");
        if (_weScan == null)
            TriggerWeScanAsync();
        var scan = _weScan ?? new WallpaperEngineScanResult();

        var weStatus = new TextBlock
        {
            FontSize = 12.5,
            Foreground = _weLastSummaryIsError
                ? new SolidColorBrush(Color.FromRgb(0xFF, 0x6B, 0x6B))
                : new SolidColorBrush(Color.FromRgb(0x63, 0xE6, 0x8C)),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(2, 8, 0, 0),
            Text = _weLastSummary ?? "",
            Visibility = string.IsNullOrWhiteSpace(_weLastSummary) ? Visibility.Collapsed : Visibility.Visible
        };

        var weBarFill = new Border { Height = 6, CornerRadius = new CornerRadius(3), HorizontalAlignment = HorizontalAlignment.Left, Width = 0 };
        weBarFill.SetResourceReference(Border.BackgroundProperty, "AccentBarBrush");
        var weBarWrap = new Grid
        {
            Height = 6,
            Margin = new Thickness(0, 10, 0, 2),
            Visibility = Visibility.Collapsed,
            Children =
            {
                new Border { Height = 6, CornerRadius = new CornerRadius(3), Background = new SolidColorBrush(Color.FromArgb(0x28, 255, 255, 255)) },
                weBarFill
            }
        };

        Button? transferBtn = null;
        Button? cancelBtn = null;

        int transferCount = scan.Items.Count(it =>
            (it.IsDirectlySupported || (_weIncludeScenePreviews && it.HasPreviewFallback)) &&
            (!_weSkipExisting || !it.AlreadyImported));

        async void StartTransfer(IReadOnlyList<WallpaperEngineItem>? explicitTargets, bool applySettings, bool? skipExistingOverride = null)
        {
            if (_weCts != null) return;
            _weCts = new System.Threading.CancellationTokenSource();
            if (transferBtn != null)
            {
                transferBtn.IsEnabled = false;
                transferBtn.Content = "Wird synchronisiert …";
            }
            ShowWeSyncProgress("Wird synchronisiert …", "Durchsuche Steam-Bibliotheken & Wallpaper Engine …");

            var prog = new Progress<(double Percent, string Status)>(u => UpdateWeSyncProgress(u.Percent, u.Status));

            var opts = new WallpaperEngineImportOptions
            {
                SkipExisting = skipExistingOverride ?? _weSkipExisting,
                IncludeScenePreviews = _weIncludeScenePreviews,
                ApplySettingsAndActive = applySettings
            };

            WallpaperEngineImportResult? finalResult = null;
            bool nothingFound = false;

            try
            {
                var liveScan = explicitTargets == null
                    ? await System.Threading.Tasks.Task.Run(() => WallpaperEngineImporter.Scan(_weCustomFolder), _weCts.Token)
                    : scan;
                var targets = explicitTargets ?? liveScan.Items;

                if (targets.Count == 0 && !(applySettings && liveScan.ConfigSnapshot?.HasAnySetting == true))
                {
                    await System.Threading.Tasks.Task.Delay(450, _weCts.Token);
                    nothingFound = true;
                    finalResult = new WallpaperEngineImportResult
                    {
                        Summary = "Es wurden keine Wallpaper-Engine-Dateien zum Synchronisieren gefunden."
                    };
                    if (liveScan.ScannedFolders.Count == 0)
                    {
                        finalResult.Errors.Add("Wallpaper Engine wurde in keiner Steam-Bibliothek gefunden (erwarteter Pfad: …\\steamapps\\workshop\\content\\431960).");
                        finalResult.Errors.Add("Lösung: Klicke auf „Ordner wählen …“ und wähle deinen Wallpaper-Engine- oder Workshop-Ordner manuell aus, oder füge unten direkt Workshop-Links ein.");
                    }
                    else
                    {
                        finalResult.Errors.Add("Wallpaper-Engine-Ordner wurden gefunden, enthalten aber noch keine heruntergeladenen Wallpaper.");
                    }
                }
                else
                {
                    finalResult = await WallpaperEngineImporter.ImportItemsAsync(targets, liveScan.ConfigSnapshot, opts, prog, _weCts.Token);
                    if (finalResult.ImportedCount == 0 && finalResult.SkippedExistingCount == 0 && !finalResult.SettingsApplied && !finalResult.Cancelled)
                    {
                        nothingFound = true;
                        if (finalResult.SkippedUnsupportedCount > 0 && finalResult.Errors.Count == 0)
                            finalResult.Errors.Add($"{finalResult.SkippedUnsupportedCount} Einträge sind proprietäre .pkg-Szenen oder Web-Wallpaper (keine Videos). Aktiviere „Vorschaubilder von Szenen / Web übernehmen“, um zumindest deren Vorschaubilder zu importieren.");
                    }
                    if (finalResult.SettingsApplied || finalResult.ImportedCount > 0)
                    {
                        WallpaperEngine.Apply();
                        WallpaperEngine.UpdateAudio();
                    }
                }

                _weLastSummary = finalResult.Summary;
                _weLastSummaryIsError = finalResult.Cancelled || nothingFound || (finalResult.ImportedCount == 0 && finalResult.FailedCount > 0);
            }
            catch (OperationCanceledException)
            {
                finalResult = new WallpaperEngineImportResult { Cancelled = true, Summary = "Synchronisierung wurde abgebrochen." };
                _weLastSummary = finalResult.Summary;
                _weLastSummaryIsError = true;
            }
            catch (Exception ex)
            {
                Config.Log(ex);
                finalResult = new WallpaperEngineImportResult
                {
                    FailedCount = 1,
                    Summary = "Bei der Synchronisierung ist ein unerwarteter Fehler aufgetreten."
                };
                finalResult.Errors.Add(ex.Message);
                _weLastSummary = finalResult.Summary;
                _weLastSummaryIsError = true;
            }
            finally
            {
                _weCts?.Dispose();
                _weCts = null;
                if (IsLoaded)
                {
                    try { _weScan = await System.Threading.Tasks.Task.Run(() => WallpaperEngineImporter.Scan(_weCustomFolder)); }
                    catch (Exception ex) { Config.Log(ex); }
                    if (IsLoaded)
                    {
                        RefreshPage("weimport");
                        if (finalResult != null)
                            ShowWeSyncResult(finalResult, nothingFound);
                    }
                }
            }
        }

        string btnLabel = transferCount > 0
            ? $"Alles mit 1 Klick übertragen ({transferCount})"
            : "Alles mit 1 Klick übertragen";
        transferBtn = Btn(btnLabel, () => StartTransfer(null, _weApplySettings), accent: true);
        transferBtn.IsEnabled = _weCts == null;

        cancelBtn = Btn("Abbrechen", () => _weCts?.Cancel());
        cancelBtn.Visibility = Visibility.Collapsed;

        var rescanBtn = Btn("Neu suchen", () =>
        {
            _weLastSummary = null;
            _weScan = null;
            RefreshPage("weimport");
        });

        var reconvertAllBtn = Btn("Alle neu konvertieren", () => StartTransfer(null, _weApplySettings, skipExistingOverride: false));
        reconvertAllBtn.IsEnabled = _weCts == null;

        var pickFolderBtn = Btn("Ordner wählen …", () =>
        {
            var init = _weCustomFolder ?? scan.ScannedFolders.FirstOrDefault() ?? Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
            var d = new OpenFolderDialog
            {
                Title = "Wallpaper-Engine- oder Steam-Workshop-Ordner (431960) wählen",
                InitialDirectory = System.IO.Directory.Exists(init) ? init : Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86)
            };
            if (d.ShowDialog(this) != true) return;
            _weCustomFolder = d.FolderName;
            _weLastSummary = null;
            _weScan = null;
            RefreshPage("weimport");
        });

        var openGalleryBtn = Btn("Zur Galerie", () => ShowPage("wallpaper"));

        // ---- Status-Text ----
        string detectSummary;
        if (_weScanning && _weScan == null)
        {
            detectSummary = "Durchsuche Steam-Bibliotheken & Wallpaper Engine …";
        }
        else if (scan.Items.Count > 0)
        {
            var stats = new List<string>();
            if (scan.VideoCount > 0) stats.Add($"{scan.VideoCount} Videos/GIF");
            if (scan.ImageCount > 0) stats.Add($"{scan.ImageCount} Bilder");
            if (scan.WebCount > 0) stats.Add($"{scan.WebCount} Web");
            if (scan.SceneCount > 0) stats.Add($"{scan.SceneCount} Szenen/Presets");
            if (scan.AppCount > 0) stats.Add($"{scan.AppCount} Apps");
            if (scan.AlreadyImportedCount > 0) stats.Add($"{scan.AlreadyImportedCount} bereits in FancyEngine");
            if (scan.ConfigSnapshot?.HasAnySetting == true) stats.Add("Einstellungen erkannt");
            detectSummary = string.Join(" · ", stats);
        }
        else if (scan.ScannedFolders.Count > 0)
        {
            detectSummary = "Wallpaper-Engine-Ordner gefunden, aber noch keine heruntergeladenen Wallpaper darin entdeckt.";
        }
        else
        {
            detectSummary = "Wallpaper Engine wurde in den Standard-Steam-Bibliotheken nicht automatisch gefunden. Wähle den Workshop-Ordner (…\\steamapps\\workshop\\content\\431960) manuell aus.";
        }

        var folderHint = scan.ScannedFolders.Count > 0
            ? "Gefundene Quellen: " + string.Join("  |  ", scan.ScannedFolders)
            : "Tipp: Standardpfad ist meist C:\\Program Files (x86)\\Steam\\steamapps\\workshop\\content\\431960";

        var heroExtra = new StackPanel
        {
            Margin = new Thickness(0, 6, 0, 2),
            Children =
            {
                new TextBlock
                {
                    Text = folderHint,
                    FontSize = 11.5,
                    Foreground = Subtle,
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, 0, 0, 10)
                },
                Buttons(transferBtn, reconvertAllBtn, cancelBtn, rescanBtn, pickFolderBtn, openGalleryBtn),
                weBarWrap,
                weStatus
            }
        };

        p.Children.Add(Card(
            Row("1-Klick-Übertragung aus Wallpaper Engine", detectSummary, null, "\uE896", heroExtra)));

        // ---- Workshop-Links, IDs & URLs direkt einfügen ----
        var linkInput = new TextBox
        {
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            Height = 76,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalContentAlignment = VerticalAlignment.Top,
            Padding = new Thickness(10, 8, 10, 8),
            ToolTip = "Steam-Workshop-Links, Workshop-IDs, YouTube-Links oder direkte Video-/Bild-URLs (eine oder mehrere Zeilen)"
        };
        var linkHint = new TextBlock
        {
            Text = "Steam-Workshop-Links, IDs, YouTube-Links oder Bild-/Video-URLs einfügen (eine oder mehrere Zeilen) …",
            Foreground = Subtle,
            FontSize = 12.5,
            IsHitTestVisible = false,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(12, 9, 12, 0)
        };
        linkInput.TextChanged += (_, _) =>
            linkHint.Visibility = string.IsNullOrEmpty(linkInput.Text) ? Visibility.Visible : Visibility.Collapsed;
        var linkBox = new Grid { Margin = new Thickness(0, 8, 0, 10), Children = { linkInput, linkHint } };

        var pasteLinksBtn = Btn("Aus Zwischenablage einfügen", () =>
        {
            try
            {
                var clip = Clipboard.GetText();
                if (!string.IsNullOrWhiteSpace(clip))
                    linkInput.Text = string.IsNullOrWhiteSpace(linkInput.Text) ? clip.Trim() : linkInput.Text.TrimEnd() + "\n" + clip.Trim();
            }
            catch { }
        });

        Button? importLinksBtn = null;
        importLinksBtn = Btn("Links laden & zu Hintergründen hinzufügen", async () =>
        {
            if (_weCts != null) return;
            var raw = linkInput.Text.Trim();
            if (string.IsNullOrWhiteSpace(raw))
            {
                weStatus.Visibility = Visibility.Visible;
                weStatus.Foreground = new SolidColorBrush(Color.FromRgb(0xFF, 0x6B, 0x6B));
                weStatus.Text = "Bitte zuerst mindestens einen Workshop-Link, eine ID oder eine URL einfügen.";
                return;
            }

            _weCts = new System.Threading.CancellationTokenSource();
            importLinksBtn!.IsEnabled = false;
            importLinksBtn.Content = "Wird synchronisiert …";
            ShowWeSyncProgress("Wird synchronisiert …", "Prüfe Workshop-Links & URLs …");

            var prog = new Progress<(double Percent, string Status)>(u => UpdateWeSyncProgress(u.Percent, u.Status));
            WallpaperEngineImportResult? finalResult = null;

            try
            {
                finalResult = await WallpaperEngineImporter.ImportLinksAsync(raw, _weCustomFolder, prog, _weCts.Token);
                _weLastSummary = finalResult.Summary;
                _weLastSummaryIsError = finalResult.Cancelled || (finalResult.ImportedCount == 0 && finalResult.FailedCount > 0);
                if (finalResult.ImportedCount > 0) linkInput.Text = "";
            }
            catch (OperationCanceledException)
            {
                finalResult = new WallpaperEngineImportResult { Cancelled = true, Summary = "Synchronisierung wurde abgebrochen." };
                _weLastSummary = finalResult.Summary;
                _weLastSummaryIsError = true;
            }
            catch (Exception ex)
            {
                Config.Log(ex);
                finalResult = new WallpaperEngineImportResult { FailedCount = 1, Summary = "Fehler beim Laden der Links." };
                finalResult.Errors.Add(ex.Message);
                _weLastSummary = finalResult.Summary;
                _weLastSummaryIsError = true;
            }
            finally
            {
                _weCts?.Dispose();
                _weCts = null;
                if (IsLoaded)
                {
                    try { _weScan = await System.Threading.Tasks.Task.Run(() => WallpaperEngineImporter.Scan(_weCustomFolder)); }
                    catch (Exception ex) { Config.Log(ex); }
                    if (IsLoaded)
                    {
                        RefreshPage("weimport");
                        if (finalResult != null)
                            ShowWeSyncResult(finalResult, nothingFound: finalResult.ImportedCount == 0 && finalResult.SkippedExistingCount == 0);
                    }
                }
            }
        }, accent: true);

        var linksExtra = new StackPanel
        {
            Children =
            {
                linkBox,
                Buttons(pasteLinksBtn, importLinksBtn)
            }
        };

        p.Children.Add(Card(
            Row("Workshop-Links & URLs direkt zu Hintergründen hinzufügen",
                "Erkennt Steam-Workshop-Links (steamcommunity.com/sharedfiles/filedetails/?id=…), Workshop-IDs, YouTube-Links und direkte Video-/Bild-URLs",
                null, "\uE71B", linksExtra)));

        // ---- Optionen ----
        p.Children.Add(Section("Übertragungs-Optionen"));
        p.Children.Add(Card(
            Row("Aktives Wallpaper & Einstellungen übernehmen",
                scan.ConfigSnapshot?.HasAnySetting == true
                    ? "Übernimmt Ton, Lautstärke, Pausieren bei Vollbild/Akku und dein aktuell aktives Wallpaper aus config.json"
                    : "Übernimmt Ton, Lautstärke und Pause-Verhalten, sobald eine Wallpaper-Engine config.json gefunden wird",
                Toggle(_weApplySettings, v => { _weApplySettings = v; RefreshPage("weimport"); }), "\uE713"),
            Row("Bereits vorhandene überspringen",
                "Überspringt Wallpaper, die schon in deiner FancyEngine-Bibliothek liegen (vermeidet Duplikate)",
                Toggle(_weSkipExisting, v => { _weSkipExisting = v; RefreshPage("weimport"); }), "\uE8FB")));

        // ---- Gefundene Wallpaper (mit Suche & Typ-Filter) ----
        if (scan.Items.Count > 0)
        {
            var filtered = scan.Items.Where(it =>
            {
                if (!string.IsNullOrWhiteSpace(_weSearchQuery) &&
                    !it.Title.Contains(_weSearchQuery, StringComparison.CurrentCultureIgnoreCase) &&
                    !it.Id.Contains(_weSearchQuery, StringComparison.OrdinalIgnoreCase))
                    return false;
                return _weFilterKind switch
                {
                    "video" => it.Kind is WallpaperEngineItemKind.Video or WallpaperEngineItemKind.WebmVideo or WallpaperEngineItemKind.AnimatedImage,
                    "scene" => it.Kind is WallpaperEngineItemKind.Scene or WallpaperEngineItemKind.Preset,
                    "web" => it.Kind == WallpaperEngineItemKind.Web,
                    "image" => it.Kind == WallpaperEngineItemKind.Image,
                    "app" => it.Kind == WallpaperEngineItemKind.Application,
                    _ => true
                };
            }).ToList();

            p.Children.Add(Section($"Gefundene Wallpaper ({filtered.Count} von {scan.Items.Count})"));

            var filterBar = new StackPanel { Margin = new Thickness(0, 4, 0, 8) };
            var searchBox = new TextBox { Text = _weSearchQuery, Width = 260, HorizontalAlignment = HorizontalAlignment.Left, ToolTip = "Nach Titel oder Workshop-ID filtern …" };
            searchBox.KeyDown += (_, e) => { if (e.Key == Key.Enter) { _weSearchQuery = searchBox.Text.Trim(); RefreshPage("weimport"); } };
            var searchGo = Btn("Filtern", () => { _weSearchQuery = searchBox.Text.Trim(); RefreshPage("weimport"); });
            searchGo.Padding = new Thickness(12, 6, 12, 6);
            var typeSeg = Segmented(
                [("all", "Alle"), ("video", "Video/GIF"), ("scene", "Szenen"), ("web", "Web"), ("image", "Bild"), ("app", "App")],
                _weFilterKind, v => { _weFilterKind = v; }, "weimport");
            var topControls = new WrapPanel { Margin = new Thickness(0, 0, 0, 8), Children = { Buttons(searchBox, searchGo) } };
            filterBar.Children.Add(topControls);
            filterBar.Children.Add(typeSeg);

            var gallery = new WrapPanel { Margin = new Thickness(0, 6, 0, 10) };

            int limit = _weShowAllTiles ? filtered.Count : 60;
            foreach (var item in filtered.Take(limit))
            {
                gallery.Children.Add(WallpaperEngineTile(item, () =>
                {
                    if (!item.IsDirectlySupported && !item.HasPreviewFallback) return;
                    if (item.AlreadyImported && !string.IsNullOrEmpty(item.ExistingTargetPath) && WallpaperEngine.EntryExists(item.ExistingTargetPath))
                    {
                        Config.Current.WallpaperFile = item.ExistingTargetPath;
                        Config.Current.WallpaperRandomEnabled = false;
                        Config.Current.WallpaperEnabled = true;
                        SaveNow();
                        WallpaperEngine.Apply();
                        _weLastSummary = $"Aktiviert: {item.Title}";
                        _weLastSummaryIsError = false;
                        RefreshPage("weimport");
                    }
                    else
                    {
                        StartTransfer([item], applySettings: false);
                    }
                }));
            }

            var listItems = new List<UIElement> { filterBar, gallery };
            if (!_weShowAllTiles && filtered.Count > limit)
            {
                var showAllBtn = Btn($"Alle {filtered.Count} Einträge anzeigen", () => { _weShowAllTiles = true; RefreshPage("weimport"); });
                listItems.Add(Row($"Es werden {limit} von {filtered.Count} Einträgen angezeigt.",
                    $"„Alles mit 1 Klick übertragen“ konvertiert trotzdem alle {scan.SupportedCount} Wallpaper.", showAllBtn));
            }
            p.Children.Add(Card(listItems.ToArray()));
        }

        return p;
    }

    FrameworkElement WallpaperEngineTile(WallpaperEngineItem item, Action onClick)
    {
        var thumbSrc = !string.IsNullOrEmpty(item.PreviewPath) && System.IO.File.Exists(item.PreviewPath)
            ? item.PreviewPath
            : (System.IO.File.Exists(item.MediaPath) ? item.MediaPath : null);
        var thumb = thumbSrc != null ? IconLoader.Thumbnail(thumbSrc, 220) : null;

        var preview = new Grid
        {
            Height = 96,
            ClipToBounds = true,
            Background = thumb != null
                ? new ImageBrush(thumb) { Stretch = Stretch.UniformToFill }
                : new SolidColorBrush(Color.FromArgb(0x20, 255, 255, 255))
        };

        var badgeBg = item.Kind switch
        {
            WallpaperEngineItemKind.Video => Color.FromArgb(0xCC, 0x0A, 0x84, 0xFF),
            WallpaperEngineItemKind.WebmVideo => Color.FromArgb(0xCC, 0x7C, 0x5C, 0xFF),
            WallpaperEngineItemKind.AnimatedImage => Color.FromArgb(0xCC, 0xE8, 0x43, 0x93),
            WallpaperEngineItemKind.Image => Color.FromArgb(0xCC, 0x00, 0xA8, 0x8F),
            WallpaperEngineItemKind.Web => Color.FromArgb(0xCC, 0x00, 0xB4, 0xD8),
            WallpaperEngineItemKind.Scene => Color.FromArgb(0xCC, 0xA2, 0x59, 0xFF),
            WallpaperEngineItemKind.Preset => Color.FromArgb(0xCC, 0xFF, 0x95, 0x00),
            WallpaperEngineItemKind.Application => Color.FromArgb(0xCC, 0xFF, 0x55, 0x55),
            _ => Color.FromArgb(0xCC, 0x55, 0x55, 0x65)
        };

        preview.Children.Add(new Border
        {
            CornerRadius = new CornerRadius(5),
            Padding = new Thickness(6, 2, 6, 2),
            Margin = new Thickness(6),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            Background = new SolidColorBrush(badgeBg),
            Child = new TextBlock { Text = item.KindLabel.ToUpperInvariant(), FontSize = 9.5, FontWeight = FontWeights.Bold, Foreground = Brushes.White }
        });

        if (item.AlreadyImported)
        {
            preview.Children.Add(new Border
            {
                CornerRadius = new CornerRadius(5),
                Padding = new Thickness(6, 2, 6, 2),
                Margin = new Thickness(6),
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Top,
                Background = new SolidColorBrush(Color.FromArgb(0xD8, 0x1E, 0x9E, 0x49)),
                Child = new TextBlock { Text = "✓ ÜBERTRAGEN", FontSize = 9.5, FontWeight = FontWeights.Bold, Foreground = Brushes.White }
            });
        }

        var subText = string.IsNullOrEmpty(item.SizeLabel)
            ? item.SourceLabel
            : $"{item.SourceLabel} · {item.SizeLabel}";

        var footer = new StackPanel
        {
            Margin = new Thickness(8, 7, 8, 8),
            Children =
            {
                new TextBlock { Text = item.Title, FontSize = 12.5, FontWeight = FontWeights.Medium, Foreground = Brushes.White, TextTrimming = TextTrimming.CharacterEllipsis },
                new TextBlock { Text = subText, FontSize = 10.5, Foreground = Subtle, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 2, 0, 0) }
            }
        };

        var card = new Border
        {
            Width = 172,
            Margin = new Thickness(0, 0, 10, 10),
            CornerRadius = new CornerRadius(10),
            ClipToBounds = true,
            Cursor = item.IsDirectlySupported || item.HasPreviewFallback ? Cursors.Hand : Cursors.Arrow,
            Opacity = item.IsDirectlySupported || _weIncludeScenePreviews ? 1.0 : 0.62,
            Background = new SolidColorBrush(Color.FromArgb(0x16, 255, 255, 255)),
            BorderThickness = new Thickness(1),
            BorderBrush = item.AlreadyImported
                ? new SolidColorBrush(Color.FromArgb(0x70, 0x30, 0xD1, 0x58))
                : new SolidColorBrush(Color.FromArgb(0x22, 255, 255, 255)),
            ToolTip = item.AlreadyImported
                ? $"{item.Title}\nBereits übertragen – klicken zum Aktivieren"
                : (item.IsDirectlySupported ? $"{item.Title}\nKlicken zum einzelnen Übertragen" : $"{item.Title}\nSzene/Web-Wallpaper (kein Video)"),
            Child = new StackPanel { Children = { preview, footer } }
        };

        card.MouseLeftButtonUp += (_, _) => onClick();
        return card;
    }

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

    // =====================================================================
    //  Custom Task-Manager (minimalistisches Homescreen-Design, Opt-in)
    // =====================================================================
    FrameworkElement TaskManagerPage()
    {
        var p = Page("Task-Manager", "Minimalistischer Task-Manager im cleanen FancyEngine-Homescreen-Design – gleicher Aufbau & alle Funktionen (Prozesse, Leistung, App-Verlauf, Autostart, Benutzer, Details, Dienste).");
        var s = Config.Current;
        bool ifeoActive = TaskManagerSystemHook.IsSystemReplaced();

        var openBtn = Btn("Task-Manager jetzt öffnen", () => App.Current.OpenTaskManager(force: true), accent: true);
        var origBtn = Btn("Windows-Original", () => TaskManagerSystemHook.LaunchOriginalWindowsTaskManager(this));

        p.Children.Add(Card(
            Row("Custom Task-Manager aktivieren",
                "Standardmäßig aus – nach dem Einschalten übernimmt FancyEngine den Tastenkürzel Strg+Shift+Esc und erscheint als aktives Modul in der OS-Zentrale",
                Toggle(s.TaskManagerEnabled, v => { s.TaskManagerEnabled = v; RefreshPage("taskmgr"); }), "\uE9D9"),
            Row("Direkt starten",
                "Öffnet das FancyEngine Task-Manager-Fenster sofort oder startet als Fallback den originalen Windows Task-Manager",
                Buttons(origBtn, openBtn), "\uE768")));

        p.Children.Add(Section("Integration & Verhalten"));
        p.Children.Add(Card(
            Row("Strg + Shift + Esc abfangen",
                "Öffnet beim Drücken von Strg+Shift+Esc direkt das minimalistische FancyEngine-Design (ohne Adminrechte)",
                Toggle(s.TaskManagerInterceptShortcut, v => s.TaskManagerInterceptShortcut = v), "\uE765"),
            Row("Windows Task-Manager systemweit ersetzen (optional)",
                ifeoActive
                    ? "✓ Aktiv (IFEO): Auch Taskleiste-Rechtsklick & Strg+Alt+Entf → Task-Manager öffnen das FancyEngine-Design"
                    : "Nutzt den offiziellen Windows-IFEO-Schlüssel (wie Process Explorer, verändert keine Systemdateien, 1-Klick rückgängig)",
                Btn(ifeoActive ? "System-Ersatz aufheben" : "Systemweit ersetzen (Admin)", () =>
                {
                    bool target = !TaskManagerSystemHook.IsSystemReplaced();
                    if (TaskManagerSystemHook.SetSystemReplaced(target))
                    {
                        if (target) s.TaskManagerEnabled = true;
                        Changed();
                        RefreshPage("taskmgr");
                    }
                }, accent: !ifeoActive), "\uE7EF"),
            Row("Immer im Vordergrund",
                "Hält das Task-Manager-Fenster über anderen Programmen",
                Toggle(s.TaskManagerAlwaysOnTop, v => s.TaskManagerAlwaysOnTop = v), "\uE718"),
            Row("Aktualisierungsgeschwindigkeit",
                "Wie oft CPU, RAM, Datenträger, Netzwerk und Prozessliste aktualisiert werden",
                Segmented(
                    [("500", "Hoch (0,5 s)"), ("1000", "Normal (1 s)"), ("2000", "Niedrig (2 s)")],
                    s.TaskManagerUpdateMs.ToString(),
                    v => { if (int.TryParse(v, out int ms)) s.TaskManagerUpdateMs = ms; },
                    "taskmgr"), "\uEC4A")));

        return p;
    }

    /// <summary>Interaktiver visueller 68-Tasten-Per-Key-Editor für das MonsGeek FUN68 ISO HE (mit Drag-Malen &amp; Schnellvorlagen).</summary>
    // =====================================================================
    //  KI & MCP-Server (Opt-in · /fancyengine für Claude & Antigravity)
    // =====================================================================
    FrameworkElement McpPage()
    {
        var p = Page("KI & MCP", "Aktiviere den lokalen FancyEngine MCP-Server, damit Claude Desktop, Claude Code, Antigravity CLI und Antigravity IDE über /fancyengine deinen Desktop sehen, einrichten, Apps verteilen, Popups zeigen und Hardware steuern können.");
        var s = Config.Current;

        var statusTxt = new TextBlock { FontSize = 12.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) };
        var easyStatusTxt = new TextBlock { FontSize = 12, Foreground = new SolidColorBrush(Color.FromRgb(0x9E, 0xEA, 0xFF)), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0), Visibility = Visibility.Collapsed };
        var actionFeedback = new TextBlock { FontSize = 12, Foreground = new SolidColorBrush(Color.FromRgb(0x8E, 0xF0, 0xAA)), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0), Visibility = Visibility.Collapsed };
        Button? stopAgentBtn = null;

        void SyncMcpStatus()
        {
            if (s.McpEnabled && FancyMcpServer.IsRunning)
            {
                string last = FancyMcpServer.LastToolCalled != null
                    ? $" · Letztes Tool: {FancyMcpServer.LastToolCalled} ({FancyMcpServer.TotalRequestsHandled} Anfragen)"
                    : $" · Bereit für KI-Agenten ({FancyMcpServer.ToolCount} Tools, Vision, Popups, Ressourcen & /fancyengine)";
                statusTxt.Text = $"✓ MCP-Server aktiv auf {FancyMcpServer.EndpointUrl} (nur lokal 127.0.0.1){last}";
                statusTxt.Foreground = new SolidColorBrush(Color.FromRgb(0x8E, 0xF0, 0xAA));
            }
            else if (s.McpEnabled && !string.IsNullOrWhiteSpace(FancyMcpServer.LastError))
            {
                statusTxt.Text = $"⚠ Fehler beim Starten des MCP-Servers: {FancyMcpServer.LastError}";
                statusTxt.Foreground = new SolidColorBrush(Color.FromRgb(0xFF, 0x8A, 0x80));
            }
            else
            {
                statusTxt.Text = "○ MCP-Server ist aus (Opt-in). Schalte ihn oben ein, damit KI-Clients zugreifen dürfen.";
                statusTxt.Foreground = Subtle;
            }

            if (!string.IsNullOrWhiteSpace(AiEasySetup.ActiveStatusText))
            {
                easyStatusTxt.Text = AiEasySetup.ActiveStatusText;
                easyStatusTxt.Visibility = Visibility.Visible;
            }
            else
            {
                easyStatusTxt.Visibility = Visibility.Collapsed;
            }
            if (stopAgentBtn != null)
                stopAgentBtn.Visibility = AiEasySetup.IsAgentRunning ? Visibility.Visible : Visibility.Collapsed;
        }

        stopAgentBtn = Btn("Agent stoppen", () => AiEasySetup.StopRunningAgent());
        stopAgentBtn.Visibility = AiEasySetup.IsAgentRunning ? Visibility.Visible : Visibility.Collapsed;

        SyncMcpStatus();
        FancyMcpServer.StateChanged += SyncMcpStatus;
        AiEasySetup.StateChanged += SyncMcpStatus;
        p.Unloaded += (_, _) =>
        {
            FancyMcpServer.StateChanged -= SyncMcpStatus;
            AiEasySetup.StateChanged -= SyncMcpStatus;
        };

        // ---- EASY KI-SETUP (1-Klick Headless-Introducing mit Install/Login/Model-Abruf) ----
        p.Children.Add(Section("Easy KI-Setup · 1-Klick Headless-Introducing"));
        var easyWrap = new WrapPanel { Margin = new Thickness(0, 8, 0, 4) };
        foreach (var spec in AiEasySetup.Clients)
        {
            bool installed = AiEasySetup.IsInstalled(spec);
            var localSpec = spec;
            var tile = new Border
            {
                Width = 212, Padding = new Thickness(12, 10, 12, 10), Margin = new Thickness(0, 0, 10, 10),
                CornerRadius = new CornerRadius(12), Cursor = Cursors.Hand,
                Background = installed
                    ? (Brush)Application.Current.Resources["AccentSoftBrush"]
                    : new SolidColorBrush(Color.FromArgb(0x14, 255, 255, 255)),
                BorderThickness = new Thickness(1),
                BorderBrush = installed
                    ? (Brush)Application.Current.Resources["AccentBrush"]
                    : new SolidColorBrush(Color.FromArgb(0x22, 255, 255, 255)),
                Child = new StackPanel
                {
                    Children =
                    {
                        new DockPanel
                        {
                            Children =
                            {
                                new TextBlock { Text = localSpec.ShortTag.ToUpperInvariant(), FontSize = 9.5, FontWeight = FontWeights.Bold, Foreground = Subtle },
                                new TextBlock
                                {
                                    Text = installed ? "✓ BEREIT" : "⬇ INSTALL",
                                    FontSize = 9.5, FontWeight = FontWeights.Bold, HorizontalAlignment = HorizontalAlignment.Right,
                                    Foreground = new SolidColorBrush(installed ? Color.FromRgb(0x8E, 0xF7, 0xAD) : Color.FromRgb(0xFF, 0xDB, 0x8A))
                                }
                            }
                        },
                        new TextBlock { Text = localSpec.Name, FontSize = 14, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White, Margin = new Thickness(0, 4, 0, 2) },
                        new TextBlock { Text = installed ? "Klicken → Modelle abrufen & Headless starten" : "Klicken → Installieren, Login & starten", FontSize = 11, Foreground = Subtle, TextWrapping = TextWrapping.Wrap }
                    }
                }
            };
            tile.MouseLeftButtonUp += async (_, _) =>
            {
                if (_easySetupBusy) return;
                _easySetupBusy = true;
                try
                {
                    await AiEasySetup.RunEasySetupWizardAsync(this, localSpec, () => Dispatcher.BeginInvoke(() => { if (IsLoaded) RefreshPage("mcp"); }));
                }
                catch (Exception ex)
                {
                    Config.Log(ex);
                }
                finally
                {
                    _easySetupBusy = false;
                }
            };
            easyWrap.Children.Add(tile);
        }

        var easyStack = new StackPanel { Children = { easyWrap, easyStatusTxt } };
        p.Children.Add(Card(
            Row("KI-Client anklicken → automatisches Setup & Introducing",
                "Prüft Installation (fragt ggf. nach Install), öffnet bei Bedarf Login im Terminal, trägt MCP & Skill ein, ruft Live-Modelle ab, lässt Modell & Reasoning wählen und startet das interaktive Popup-Introducing im Headless-Mode!",
                stopAgentBtn, "\uE945", easyStack)));

        // ---- MCP-Server Opt-in Master Switch ----
        p.Children.Add(Section("MCP-Server (Opt-in)"));
        var testPopupBtn = Btn("Test-Popup", () => McpPopups.ShowToast("FancyEngine MCP bereit", "Dein KI-Agent kann jetzt Popups, Rückfragen & Desktop-Steuerung nutzen.", "success", 5));
        var masterToggle = Toggle(s.McpEnabled, v => { s.McpEnabled = v; FancyMcpServer.Apply(); RefreshPage("mcp"); });

        p.Children.Add(Card(
            Row("MCP-Server aktivieren (lokal 127.0.0.1)",
                $"Standardmäßig aus – nach dem Einschalten stehen {FancyMcpServer.ToolCount} MCP-Tools, Screenshots, Glas-Popups, Fenster-Verteilung und /fancyengine bereit",
                Buttons(testPopupBtn, masterToggle), "\uE99A", statusTxt)));

        // ---- 1-Klick-Installation für alle 8 KI-Clients ----
        p.Children.Add(Section("1-Klick-Einrichtung: /fancyengine & Agent-Skill (8 Clients)"));

        var installAllBtn = Btn("Für alle 8 Clients installieren", () =>
        {
            if (!s.McpEnabled) { s.McpEnabled = true; Changed(); FancyMcpServer.Apply(); }
            var (_, msg) = McpClientInstaller.InstallForAllClients();
            actionFeedback.Text = msg;
            actionFeedback.Visibility = Visibility.Visible;
            RefreshPage("mcp");
        }, accent: true);

        var clients = McpClientInstaller.InspectAll();
        var clientCards = new StackPanel { Margin = new Thickness(0, 8, 0, 2) };
        foreach (var c in clients)
        {
            bool ready = c.McpRegistered && c.SkillAndCommandInstalled;
            var badge = new Border
            {
                CornerRadius = new CornerRadius(6), Padding = new Thickness(8, 3, 8, 3), Margin = new Thickness(0, 0, 8, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Background = new SolidColorBrush(ready
                    ? Color.FromArgb(0x38, 0x30, 0xD1, 0x58)
                    : (c.ClientDetected ? Color.FromArgb(0x30, 0x38, 0xC6, 0xF4) : Color.FromArgb(0x22, 255, 255, 255))),
                Child = new TextBlock
                {
                    Text = ready ? "✓ EINGERICHTET" : (c.ClientDetected ? "ERKANNT" : "OPTIONAL"),
                    FontSize = 10, FontWeight = FontWeights.Bold,
                    Foreground = new SolidColorBrush(ready
                        ? Color.FromRgb(0x8E, 0xF7, 0xAD)
                        : (c.ClientDetected ? Color.FromRgb(0x9E, 0xEA, 0xFF) : Color.FromRgb(0xBB, 0xBB, 0xCC)))
                }
            };

            string cid = c.Id;
            var installBtn = Btn(ready ? "Aktualisieren" : "Einrichten", () =>
            {
                if (!s.McpEnabled) { s.McpEnabled = true; Changed(); FancyMcpServer.Apply(); }
                var (_, msg) = McpClientInstaller.InstallForClient(cid);
                actionFeedback.Text = msg;
                actionFeedback.Visibility = Visibility.Visible;
                RefreshPage("mcp");
            }, accent: !ready && c.ClientDetected);
            installBtn.Padding = new Thickness(11, 5, 11, 5);

            var rightBtns = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            rightBtns.Children.Add(badge);
            rightBtns.Children.Add(installBtn);
            if (c.McpRegistered)
            {
                var remBtn = Btn("Entfernen", () =>
                {
                    McpClientInstaller.UninstallForClient(cid);
                    RefreshPage("mcp");
                });
                remBtn.Padding = new Thickness(10, 5, 10, 5);
                remBtn.Margin = new Thickness(6, 0, 0, 0);
                rightBtns.Children.Add(remBtn);
            }
            DockPanel.SetDock(rightBtns, Dock.Right);

            var dock = new DockPanel { LastChildFill = true };
            dock.Children.Add(rightBtns);
            dock.Children.Add(new StackPanel
            {
                Margin = new Thickness(0, 0, 10, 0),
                Children =
                {
                    new TextBlock { Text = $"{c.Name}  ·  {c.CommandNote}", FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White },
                    new TextBlock { Text = c.Description, FontSize = 11.5, Foreground = Subtle, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) }
                }
            });

            clientCards.Children.Add(new Border
            {
                CornerRadius = new CornerRadius(10), Padding = new Thickness(12, 9, 12, 9), Margin = new Thickness(0, 0, 0, 6),
                Background = new SolidColorBrush(Color.FromArgb(0x14, 255, 255, 255)),
                BorderBrush = new SolidColorBrush(ready ? Color.FromArgb(0x55, 0x30, 0xD1, 0x58) : Color.FromArgb(0x20, 255, 255, 255)),
                BorderThickness = new Thickness(1),
                Child = dock
            });
        }

        p.Children.Add(Card(
            Row("Claude, Antigravity, Codex, Gemini CLI, OpenCode & Cursor",
                "Installiert automatisch die MCP-Konfiguration (ohne andere Server zu überschreiben), den KI-Skill (SKILL.md) und den /fancyengine Befehl",
                installAllBtn, "\uE896", new StackPanel { Children = { actionFeedback, clientCards } })));

        // ---- Berechtigungen & Sicherheit ----
        p.Children.Add(Section("Berechtigungen für KI-Agenten"));
        p.Children.Add(Card(
            Row("Desktop & Fenster sehen (Screenshots)",
                "Erlaubt fancyengine_screenshot, damit die KI deinen Desktop, Widgets und Fenster selbst sehen & prüfen kann",
                Toggle(s.McpAllowScreenshots, v => s.McpAllowScreenshots = v), "\uE722"),
            Row("Apps starten & Fenster verteilen",
                "Erlaubt der KI, Apps zu öffnen und offene Fenster sauber im Splitscreen, Grid oder auf mehreren Monitoren zu verteilen",
                Toggle(s.McpAllowWindowControl, v => s.McpAllowWindowControl = v), "\uE737"),
            Row("Glas-Popups, Rückfragen & Formulare",
                "Erlaubt der KI, dezente Status-Popups sowie klickbare Rückfragen & Setup-Formulare direkt auf dem Desktop anzuzeigen",
                Toggle(s.McpAllowPopups, v => s.McpAllowPopups = v), "\uEA8F"),
            Row("Hardware, RGB, Audio & Prozesse steuern",
                "Erlaubt der KI, PC-RGB, FUN68-Tastatur-RGB (Per-Key & Live-Gaming), Lautstärke/Booster und Prozesse/Task-Manager zu steuern",
                Toggle(s.McpAllowSystemActions, v => s.McpAllowSystemActions = v), "\uE790"),
            Row("Lokaler MCP-Port (127.0.0.1)",
                "Standard 47391 – nur lokal auf diesem PC erreichbar",
                Input(s.McpPort.ToString(), txt => { if (int.TryParse(txt, out int port) && port is >= 1024 and <= 65000) { s.McpPort = port; FancyMcpServer.Apply(); } }, width: 96), "\uE968")));

        return p;
    }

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

    FrameworkElement TaskbarPage()
    {
        var p = Page("Taskleiste", "Transparente, unscharfe oder Acryl-Taskleiste direkt in FancyEngine eingebaut – ersetzt TranslucentTB ohne Zusatz-App.");
        var s = Config.Current;

        var deskAccent = s.TaskbarStates.TryGetValue("desktop", out var da) ? da.Accent : "clear";
        string quickCurrent = !s.TaskbarEnabled ? "normal" : deskAccent;
        var quickButtons = new WrapPanel { Margin = new Thickness(0, 6, 0, 4) };
        void AddQuickTaskbar(string key, string label)
        {
            var b = Btn(label, () =>
            {
                TaskbarEngine.ApplyQuickPreset(key);
                Changed();
                RefreshPage("taskbar");
            }, accent: string.Equals(quickCurrent, key, StringComparison.OrdinalIgnoreCase));
            b.Margin = new Thickness(0, 0, 8, 6);
            quickButtons.Children.Add(b);
        }
        AddQuickTaskbar("clear", "Transparent (Klar)");
        AddQuickTaskbar("blur", "Unscharf (Blur)");
        AddQuickTaskbar("acrylic", "Acryl (Glas)");
        AddQuickTaskbar("normal", "Windows-Normal");

        var topRows = new List<UIElement>
        {
            Row("Transparente Taskleiste (1-Klick-Stil)",
                "Aktiviert sofort eine durchsichtige, unscharfe oder Acryl-Taskleiste auf allen Monitoren (ersetzt TranslucentTB)",
                null, "", quickButtons),
            Row("Transparente Taskleiste aktiv", "Ein = FancyEngine steuert die Taskleisten-Transparenz · Aus = normales Windows-Aussehen",
                Toggle(s.TaskbarEnabled, v => { s.TaskbarEnabled = v; RefreshPage("taskbar"); }), "\uE790"),
            Row("Taskleiste komplett ausblenden",
                "Blendet die Windows-Taskleiste dauerhaft komplett aus – sie erscheint auch am unteren Rand nicht mehr (beim Beenden oder Deaktivieren sofort wieder da).",
                Toggle(s.TaskbarCompletelyHidden, v => { s.TaskbarCompletelyHidden = v; RefreshPage("taskbar"); }), "\uE711"),
            Row("Taskleiste auf dem Desktop automatisch ausblenden",
                "Aus = die Leiste bleibt immer sichtbar · Ein = klappt auf dem leeren Desktop animiert weg und fährt am unteren Rand wieder hoch.",
                Toggle(s.TaskbarHideOnDesktop, v => s.TaskbarHideOnDesktop = v), "\uE73F"),
        };

        if (TaskbarEngine.IsTranslucentTbRunning())
        {
            topRows.Add(Row("TranslucentTB erkannt",
                "TranslucentTB läuft aktuell noch im Hintergrund und kann sich mit FancyEngine überschneiden. Beende es hier und deinstalliere es bei Bedarf.",
                Btn("TranslucentTB beenden", () =>
                {
                    TaskbarEngine.StopTranslucentTb();
                    TaskbarEngine.Apply();
                    RefreshPage("taskbar");
                }, accent: true), "\uE7BA"));
        }

        var backupPath = System.IO.Path.Combine(Config.Dir, "Backup", "translucenttb-settings.json");
        if (System.IO.File.Exists(backupPath))
        {
            topRows.Add(Row("Gesicherte TranslucentTB-Einstellung", "Deine alte TranslucentTB-Konfiguration übernehmen",
                Btn("Einstellung laden", () =>
                {
                    if (TaskbarEngine.ImportTranslucentTB(backupPath)) { Changed(); RefreshPage("taskbar"); }
                }), ""));
        }
        p.Children.Add(Card(topRows.ToArray()));

        string[] accents = ["normal", "opaque", "clear", "blur", "acrylic"];
        string[] labels = ["Normal", "Deckend", "Klar", "Unscharf", "Acryl"];
        foreach (var (key, name, desc) in TaskbarAppearance.States)
        {
            var a = s.TaskbarStates.TryGetValue(key, out var x) ? x : s.TaskbarStates[key] = new TaskbarAppearance();
            var seg = new StackPanel { Orientation = Orientation.Horizontal };
            for (int i = 0; i < accents.Length; i++)
            {
                var acc = accents[i];
                var b = new Button { Content = labels[i], Padding = new Thickness(12, 6, 12, 6), Margin = new Thickness(i == 0 ? 0 : 4, 0, 0, 0) };
                b.Style = (Style)FindResource(a.Accent == acc ? "AccentButton" : "FlatButton");
                b.Click += (_, _) => { a.Accent = acc; Changed(); RefreshPage("taskbar"); };
                seg.Children.Add(b);
            }
            var color = Input(a.Color, v => { if (Theme.TryParse(v, out _)) a.Color = v.Trim(); }, 120);
            var rows = new List<UIElement>
            {
                Row(name, desc.Length > 0 ? desc : null, key == "desktop" ? null : Toggle(a.Enabled, v => a.Enabled = v)),
                Row("Effekt", null, seg),
            };
            if (a.Accent != "normal")
                rows.Add(Row("Farbe", "#AARRGGBB – AA = Deckkraft (00 = ganz durchsichtig)", color));
            p.Children.Add(Card(rows.ToArray()));
        }
        return p;
    }

    /// <summary>Durchsuchbare Liste aller installierten Apps + Dateiauswahl.</summary>
    Border AppPicker(string hintText, Action<string, string> onPick)
    {
        var search = new TextBox();
        var hint = new TextBlock { Text = "Apps durchsuchen …", Foreground = Subtle, IsHitTestVisible = false, Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, FontSize = 14 };
        var list = new ListBox
        {
            Height = 300, Background = Brushes.Transparent, BorderThickness = new Thickness(0), Margin = new Thickness(0, 10, 0, 6),
            ItemContainerStyle = (Style)FindResource("DarkListItem")
        };
        ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
        VirtualizingPanel.SetIsVirtualizing(list, true);
        list.ItemTemplate = AppTemplate();
        List<AppEntry> all = new();
        void Filter()
        {
            var q = search.Text.Trim();
            hint.Visibility = q.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            list.ItemsSource = q.Length == 0 ? all : all.Where(a => a.Name.Contains(q, StringComparison.CurrentCultureIgnoreCase)).ToList();
        }
        search.TextChanged += (_, _) => Filter();
        list.MouseLeftButtonUp += (_, e) =>
        {
            if (ItemsControl.ContainerFromElement(list, (DependencyObject)e.OriginalSource) is ListBoxItem { DataContext: AppEntry a })
                onPick(a.Name, a.Target);
        };
        _ = LoadApps();
        async System.Threading.Tasks.Task LoadApps()
        {
            try
            {
                all = await AppIndex.GetAsync();
                Filter();
            }
            catch (Exception ex)
            {
                Config.Log(ex);
            }
        }

        var file = Btn("Programm oder Verknüpfung wählen …", () =>
        {
            var d = new OpenFileDialog { Filter = "Programme & Verknüpfungen|*.exe;*.lnk;*.url;*.bat|Alle Dateien|*.*" };
            if (d.ShowDialog(this) == true)
                onPick(System.IO.Path.GetFileNameWithoutExtension(d.FileName), d.FileName);
        });
        var searchGrid = new Grid { Children = { search, hint } };
        return Card(new StackPanel
        {
            Margin = new Thickness(0, 12, 0, 12),
            Children = { searchGrid, list, new TextBlock { Text = hintText, Foreground = Subtle, FontSize = 12, Margin = new Thickness(2, 0, 0, 10) }, file }
        });
    }

    FrameworkElement LookPage()
    {
        var p = Page("Design & Farben", "Akzentfarbe, App-Hintergrund, Schriftart und Name für FancyEngine. Fenster-Effekte wie Wobbly Windows & Titelleisten findest du unter „Fenster & Effekte“.");
        var s = Config.Current;

        var hex = Input(s.Accent, v =>
        {
            if (!Theme.TryParse(v, out _)) return;
            s.Accent = v.Trim();
            Theme.Apply(s.Accent);
        }, 140);
        var swatches = new WrapPanel { Margin = new Thickness(0, 4, 0, 14) };
        foreach (var c in Swatches)
        {
            Theme.TryParse(c, out var col);
            bool selected = string.Equals(c, s.Accent, StringComparison.OrdinalIgnoreCase);
            var dot = new Grid { Width = 38, Height = 38, Margin = new Thickness(0, 0, 10, 10), Cursor = Cursors.Hand, ToolTip = c };
            dot.Children.Add(new Ellipse { Stroke = selected ? Brushes.White : Brushes.Transparent, StrokeThickness = 2 });
            dot.Children.Add(new Ellipse { Margin = new Thickness(5), Fill = new SolidColorBrush(col) });
            dot.MouseLeftButtonUp += (_, _) => { hex.Text = c; RefreshPage("look"); };
            swatches.Children.Add(dot);
        }
        p.Children.Add(Card(
            Row("Akzentfarbe", "Für die Welle, den Kalender, Schalter und Hervorhebungen", null, ""),
            swatches,
            Row("Eigene Farbe", "Hex-Wert, z. B. #38C6F4", hex)));

        // ---- FancyEngine App-Hintergrund (Sportwagen & Epic Scenes) ----
        var backdropWrap = new WrapPanel { Margin = new Thickness(0, 6, 0, 10) };

        void SetBackdrop(string? file, string? accent = null)
        {
            s.AppBackdrop = file;
            if (!string.IsNullOrEmpty(accent))
            {
                s.Accent = accent;
                Theme.Apply(accent);
            }
            ApplyAppBackdrop();
            Changed();
            RefreshPage("look");
        }

        // Schlichtes Dunkel (kein Bild)
        bool noneSelected = string.IsNullOrWhiteSpace(s.AppBackdrop);
        var noneTile = new Border
        {
            Width = 158, Margin = new Thickness(0, 0, 10, 10), CornerRadius = new CornerRadius(10), ClipToBounds = true,
            Cursor = Cursors.Hand, BorderThickness = new Thickness(noneSelected ? 2 : 1),
            Background = new SolidColorBrush(Color.FromRgb(0x14, 0x14, 0x1D)),
            Child = new StackPanel
            {
                Children =
                {
                    new Border
                    {
                        Height = 76, Background = new SolidColorBrush(Color.FromRgb(0x0E, 0x0E, 0x15)),
                        Child = new TextBlock { Text = "\uE708", FontFamily = (FontFamily)FindResource("IconFont"), FontSize = 22, Foreground = Subtle, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }
                    },
                    new TextBlock { Text = "Schlichtes Dunkel", FontSize = 12, FontWeight = FontWeights.Medium, Foreground = Brushes.White, Margin = new Thickness(8, 6, 8, 7), TextTrimming = TextTrimming.CharacterEllipsis }
                }
            }
        };
        if (noneSelected) noneTile.SetResourceReference(Border.BorderBrushProperty, "AccentBrush");
        else noneTile.BorderBrush = new SolidColorBrush(Color.FromArgb(0x22, 255, 255, 255));
        noneTile.MouseLeftButtonUp += (_, _) => SetBackdrop("");
        backdropWrap.Children.Add(noneTile);

        foreach (var bp in AppBackdrops.All)
        {
            bool sel = string.Equals(s.AppBackdrop, bp.FileName, StringComparison.OrdinalIgnoreCase);
            var bmp = AppBackdrops.LoadBitmap(bp.FileName, decodeWidth: 360);
            Theme.TryParse(bp.Accent, out var acc);

            var img = new Grid
            {
                Height = 76, ClipToBounds = true,
                Background = bmp != null ? new ImageBrush(bmp) { Stretch = Stretch.UniformToFill } : new SolidColorBrush(Color.FromArgb(0x28, acc.R, acc.G, acc.B))
            };
            img.Children.Add(new Border
            {
                CornerRadius = new CornerRadius(4), Padding = new Thickness(5, 1.5, 5, 1.5), Margin = new Thickness(5),
                HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
                Background = new SolidColorBrush(Color.FromArgb(0xCC, acc.R, acc.G, acc.B)),
                Child = new TextBlock { Text = bp.Category, FontSize = 8.5, FontWeight = FontWeights.Bold, Foreground = Brushes.White }
            });

            var tile = new Border
            {
                Width = 158, Margin = new Thickness(0, 0, 10, 10), CornerRadius = new CornerRadius(10), ClipToBounds = true,
                Cursor = Cursors.Hand, BorderThickness = new Thickness(sel ? 2 : 1),
                Background = new SolidColorBrush(Color.FromArgb(0x18, 255, 255, 255)),
                BorderBrush = sel ? new SolidColorBrush(acc) : new SolidColorBrush(Color.FromArgb(0x22, 255, 255, 255)),
                Child = new StackPanel
                {
                    Children =
                    {
                        img,
                        new TextBlock { Text = bp.Title, FontSize = 12, FontWeight = FontWeights.Medium, Foreground = Brushes.White, Margin = new Thickness(8, 6, 8, 7), TextTrimming = TextTrimming.CharacterEllipsis }
                    }
                }
            };
            var captured = bp;
            tile.MouseLeftButtonUp += (_, _) => SetBackdrop(captured.FileName, captured.Accent);
            backdropWrap.Children.Add(tile);
        }

        // Falls ein eigenes Bild gewählt wurde, als aktive Kachel anzeigen
        if (!string.IsNullOrWhiteSpace(s.AppBackdrop) &&
            !AppBackdrops.All.Any(p2 => string.Equals(p2.FileName, s.AppBackdrop, StringComparison.OrdinalIgnoreCase)) &&
            System.IO.File.Exists(s.AppBackdrop))
        {
            var customBmp = AppBackdrops.LoadBitmap(s.AppBackdrop, decodeWidth: 360);
            var customTile = new Border
            {
                Width = 158, Margin = new Thickness(0, 0, 10, 10), CornerRadius = new CornerRadius(10), ClipToBounds = true,
                Cursor = Cursors.Hand, BorderThickness = new Thickness(2),
                Background = new SolidColorBrush(Color.FromArgb(0x18, 255, 255, 255)),
                Child = new StackPanel
                {
                    Children =
                    {
                        new Grid
                        {
                            Height = 76, ClipToBounds = true,
                            Background = customBmp != null ? new ImageBrush(customBmp) { Stretch = Stretch.UniformToFill } : new SolidColorBrush(Color.FromArgb(0x28, 255, 255, 255))
                        },
                        new TextBlock { Text = System.IO.Path.GetFileNameWithoutExtension(s.AppBackdrop), FontSize = 12, FontWeight = FontWeights.Medium, Foreground = Brushes.White, Margin = new Thickness(8, 6, 8, 7), TextTrimming = TextTrimming.CharacterEllipsis }
                    }
                }
            };
            customTile.SetResourceReference(Border.BorderBrushProperty, "AccentBrush");
            backdropWrap.Children.Add(customTile);
        }

        var pickCustomBackdrop = Btn("Eigenes Bild …", () =>
        {
            var d = new OpenFileDialog { Filter = "Bilder|*.png;*.jpg;*.jpeg;*.webp;*.bmp" };
            if (d.ShowDialog(this) == true) SetBackdrop(d.FileName);
        });

        p.Children.Add(Card(
            Row("FancyEngine App-Hintergrund", "Standard-Hintergrund oder eigenes Bild für die FancyEngine-App wählen (dein PC-Desktop bleibt unberührt)",
                pickCustomBackdrop, "\uEB9F"),
            backdropWrap,
            Row("Hintergrund-Helligkeit", "Wie stark das Bild hinter der App-Oberfläche durchscheint",
                SliderBox(0.10, 0.75, s.AppBackdropOpacity, v => $"{v * 100:0} %", v => { s.AppBackdropOpacity = v; ApplyAppBackdrop(); }))));

        var fonts = new WrapPanel { Margin = new Thickness(0, 4, 0, 12) };
        var installed = new HashSet<string>(Fonts.SystemFontFamilies.Select(f => f.Source), StringComparer.OrdinalIgnoreCase);
        foreach (var f in FontChoices.Where(installed.Contains))
        {
            bool sel = string.Equals(f, s.Font, StringComparison.OrdinalIgnoreCase);
            var tile = new Border
            {
                Width = 150, Height = 84, Margin = new Thickness(0, 0, 10, 10), CornerRadius = new CornerRadius(10), Cursor = Cursors.Hand,
                Background = new SolidColorBrush(Color.FromArgb(0x10, 255, 255, 255)), BorderThickness = new Thickness(sel ? 2 : 1),
                Child = new StackPanel
                {
                    VerticalAlignment = VerticalAlignment.Center,
                    Children =
                    {
                        new TextBlock { Text = "23:49", FontFamily = new FontFamily(f), FontSize = 28, FontWeight = FontWeights.Light, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center },
                        new TextBlock { Text = f, FontSize = 11, Foreground = Subtle, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 2, 0, 0) }
                    }
                }
            };
            if (sel) tile.SetResourceReference(Border.BorderBrushProperty, "AccentBrush");
            else tile.BorderBrush = new SolidColorBrush(Color.FromArgb(0x18, 255, 255, 255));
            tile.MouseLeftButtonUp += (_, _) => { s.Font = f; Changed(); RefreshPage("look"); };
            fonts.Children.Add(tile);
        }
        p.Children.Add(Card(Row("Schriftart", "Für Uhr, Datum, Kalender und Start-Intro", null, ""), fonts));

        p.Children.Add(Card(
            Row("Anzeigename", "Erscheint im Start-Intro und auf dem Sperrbildschirm",
                Input(s.Title, v => s.Title = v.Trim().Length > 0 ? v.Trim() : "FancyEngine"), ""),
            Row("Fenster-Effekte & Titelleisten", "Titelleisten-Farben, Wobbly Windows, Alt+Ziehen und Fenster-Animationen",
                Btn("Zu Fenster & Effekte →", () => ShowPage("windows")), "\uE737")));
        return p;
    }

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
            Row("Eigenes Video", "Optional: .mp4 / .wmv (aktiv bei Stil „Eigenes Video“)", Buttons(video, Btn("…", () =>
            {
                var d = new OpenFileDialog { Filter = "Videos|*.mp4;*.wmv;*.avi;*.mov|Alle Dateien|*.*" };
                if (d.ShowDialog(this) == true) { video.Text = d.FileName; s.BootStyle = "video"; RefreshPage("boot"); }
            })), ""),
            Row("Vorschau", null, Btn("Abspielen", () => { SaveNow(); App.Current.PlayBoot(null); }, accent: true), "")));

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

    FrameworkElement VolumePage()
    {
        var p = Page("Lautstärke & Audio", "Steuere Geräte- und App-Lautstärken, Mikrofon-Pegel sowie den systemweiten Audio-Booster (0 % – 600 %) und Bass-Boost.");
        var s = Config.Current;

        // ---- Großer Maximum-Knopf ----
        var maxAll = Btn("Alles auf Maximum", () =>
        {
            VolumeEngine.MaxAllOutputs();
            VolumeEngine.MaxAllMics(boost: true);
            if (VolumeEngine.ApoConfigDir() != null)
            {
                s.SoundBoostEnabled = true;
                if (s.SoundBoostPercent < 200) s.SoundBoostPercent = 250;
                s.BoostLoudness = true;
                s.VolumeKeepMax = true;
                Changed();
                VolumeEngine.ApplyBoost();
            }
            VolumeEngine.PlayTestTone();
            RefreshPage("volume");
        }, accent: true);
        maxAll.Padding = new Thickness(22, 12, 22, 12);
        maxAll.FontSize = 14.5;
        p.Children.Add(Card(
            Row("Maximale Lautstärke", "Stellt Headset/Lautsprecher, alle Apps (Browser, Spotify, Spiele …) auf 100 % und aktiviert direkt den System-Sound-Booster (250 %).", maxAll, "")));

        p.Children.Add(BoostCard());

        // ---- Ausgabe ----
        p.Children.Add(Section("Kopfhörer & Lautsprecher"));
        var outRows = new List<UIElement>
        {
            Row("Gesamtlautstärke", VolumeEngine.OutputName(), LiveSlider(VolumeEngine.GetOutput(), VolumeEngine.SetOutput), "")
        };
        var apps = VolumeEngine.GetApps();
        if (apps.Count == 0)
            outRows.Add(Row("Apps", "Gerade spielt keine App Ton ab.", null));
        foreach (var a in apps)
        {
            int pid = a.Pid;
            outRows.Add(Row(a.Name, a.Muted ? "Stumm" : null, LiveSlider(a.Volume, v => VolumeEngine.SetApp(pid, v))));
        }
        outRows.Add(Row("", null, Buttons(
            Btn("Alle Apps auf 100 %", () => { VolumeEngine.MaxAllOutputs(); RefreshPage("volume"); }),
            Btn("Aktualisieren", () => RefreshPage("volume")))));
        p.Children.Add(Card(outRows.ToArray()));

        // ---- Mikrofon ----
        p.Children.Add(Section("Mikrofon"));
        var micRows = new List<UIElement>
        {
            Row("Mikrofon-Pegel", VolumeEngine.MicName(), LiveSlider(VolumeEngine.GetMic(), VolumeEngine.SetMic), "")
        };
        foreach (var b in VolumeEngine.GetMicBoost())
        {
            if (b.MaxDb - b.MinDb < 0.5f) continue;
            string name = b.Name;
            var sl = new Slider { Minimum = b.MinDb, Maximum = b.MaxDb, Value = Math.Clamp(b.Db, b.MinDb, b.MaxDb), Width = 220 };
            var lbl = new TextBlock { Text = $"{b.Db:+0;-0;0} dB", Width = 58, TextAlignment = TextAlignment.Right, Foreground = Subtle, FontSize = 13, VerticalAlignment = VerticalAlignment.Center };
            sl.ValueChanged += (_, e) => { lbl.Text = $"{e.NewValue:+0;-0;0} dB"; VolumeEngine.SetMicBoost(name, (float)e.NewValue); };
            micRows.Add(Row(name, $"Verstärkung {b.MinDb:0} bis {b.MaxDb:+0} dB", new StackPanel { Orientation = Orientation.Horizontal, Children = { sl, lbl } }));
        }
        micRows.Add(Row("", "Volle Verstärkung macht dich sehr laut – je nach Mikrofon rauscht es dann etwas mehr.", Buttons(
            Btn("Mikrofon auf Maximum", () => { VolumeEngine.MaxAllMics(boost: true); RefreshPage("volume"); }, accent: true))));
        p.Children.Add(Card(micRows.ToArray()));

        // ---- Automatik ----
        p.Children.Add(Section("Automatisch"));
        p.Children.Add(Card(
            Row("Ton immer auf Maximum halten", "Setzt Headset und jede App (z. B. Browser/YouTube) alle paar Sekunden wieder auf 100 % – auch nach Neustart.",
                Toggle(s.VolumeKeepMax, v => s.VolumeKeepMax = v), ""),
            Row("Mikrofon immer auf Maximum halten", "Falls Discord, Spiele oder Windows den Pegel wieder herunterregeln.",
                Toggle(s.VolumeKeepMicMax, v => s.VolumeKeepMicMax = v), null),
            Row("Dabei auch Mikrofon-Verstärkung maximal", null,
                Toggle(s.VolumeKeepMicBoost, v => s.VolumeKeepMicBoost = v), null),
            Row("Bei Anrufen nichts leiser machen", "Windows senkt sonst andere Töne um 80 %, sobald Discord & Co. ein Gespräch erkennen.",
                LiveToggle(VolumeEngine.DuckingOff, v => VolumeEngine.DuckingOff = v), null)));

        p.Children.Add(Card(
            Row("Windows-Sound-Verbesserungen", "Optional für noch gleichmäßigere Lautstärke: Gerät → Eigenschaften → Verbesserungen → „Lautstärkeausgleich“.",
                Btn("Windows-Sound öffnen", () =>
                {
                    try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("mmsys.cpl") { UseShellExecute = true })?.Dispose(); }
                    catch (Exception ex) { Config.Log(ex); }
                }), "")));
        return p;
    }

    /// <summary>Systemweiter Sound-Ultimate-Booster (0 % – 600 % zusätzlich zur Windows-Lautstärke, inkl. Bass-Boost).</summary>
    FrameworkElement BoostCard()
    {
        var s = Config.Current;
        var wrap = new StackPanel();
        wrap.Children.Add(Section("System-Audio-Booster (0 % – 600 %, Equalizer APO)"));

        if (VolumeEngine.ApoConfigDir() == null)
        {
            wrap.Children.Add(Card(
                Row("Equalizer APO fehlt", "Für echten System-Sound-Boost über 100 % (und unter 100 %) braucht Windows Equalizer APO: installieren, dein Ausgabegerät anhaken, PC neu starten.",
                    Btn("Download-Seite öffnen", () =>
                    {
                        try { Process.Start(new ProcessStartInfo("https://sourceforge.net/projects/equalizerapo/") { UseShellExecute = true })?.Dispose(); }
                        catch (Exception ex) { Config.Log(ex); }
                    }, accent: true), ""),
                Row("Schon installiert?", null, Btn("Erneut prüfen", () => RefreshPage("volume")))));
            return wrap;
        }

        var msg = new TextBlock { FontSize = 12.5, Foreground = new SolidColorBrush(Color.FromRgb(0xFF, 0x6B, 0x6B)), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) };
        var debounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(45) };
        debounce.Tick += (_, _) =>
        {
            debounce.Stop();
            msg.Text = VolumeEngine.ApplyBoost() ?? "";
        };
        wrap.Unloaded += (_, _) => debounce.Stop();

        static string PercentLabel(double pct)
        {
            if (pct <= 0.5) return "0 % (Stumm)";
            double db = VolumeEngine.PercentToDb(pct);
            if (Math.Abs(db) < 0.05) return "100 % (0 dB)";
            return $"{pct:0} % ({(db > 0 ? "+" : "")}{db:0.0} dB)";
        }

        var pctSlider = new Slider
        {
            Minimum = 0, Maximum = VolumeEngine.SoundBoostMaxPercent,
            Value = Math.Clamp(s.SoundBoostPercent, 0, VolumeEngine.SoundBoostMaxPercent),
            Width = 220, TickFrequency = 5, IsSnapToTickEnabled = true
        };
        var pctLbl = new TextBlock
        {
            Text = PercentLabel(pctSlider.Value), Width = 126, TextAlignment = TextAlignment.Right,
            Foreground = Brushes.White, FontWeight = FontWeights.SemiBold, FontSize = 13, VerticalAlignment = VerticalAlignment.Center
        };
        pctSlider.ValueChanged += (_, e) =>
        {
            pctLbl.Text = PercentLabel(e.NewValue);
            s.SoundBoostPercent = e.NewValue;
            if (!s.SoundBoostEnabled && Math.Abs(e.NewValue - 100) > 1) s.SoundBoostEnabled = true;
            Changed();
            debounce.Stop();
            debounce.Start();
        };
        var pctBox = new StackPanel { Orientation = Orientation.Horizontal, Children = { pctSlider, pctLbl } };

        void SetPercent(double pct)
        {
            s.SoundBoostEnabled = true;
            s.SoundBoostPercent = pct;
            pctSlider.Value = pct;
            Changed();
            msg.Text = VolumeEngine.ApplyBoost() ?? "";
            if (pct > 0) VolumeEngine.PlayTestTone();
            RefreshPage("volume");
        }

        var presets = new WrapPanel { Margin = new Thickness(0, 2, 0, 2) };
        foreach (var (label, pct) in new (string, double)[]
                 { ("0 %", 0), ("50 %", 50), ("100 %", 100), ("150 %", 150), ("200 %", 200), ("300 %", 300), ("450 %", 450), ("600 %", 600) })
        {
            bool active = s.SoundBoostEnabled && Math.Abs(s.SoundBoostPercent - pct) < 3;
            var b = Btn(label, () => SetPercent(pct), accent: active);
            b.Padding = new Thickness(11, 6, 11, 6);
            b.FontSize = 12;
            b.Margin = new Thickness(0, 0, 6, 6);
            presets.Children.Add(b);
        }
        var testBtn = Btn("Testton", VolumeEngine.PlayTestTone);
        testBtn.Padding = new Thickness(11, 6, 11, 6);
        testBtn.FontSize = 12;
        testBtn.Margin = new Thickness(0, 0, 0, 6);
        presets.Children.Add(testBtn);

        var bassSlider = new Slider { Minimum = 0, Maximum = 12, Value = Math.Clamp(s.SoundBassBoostDb, 0, 12), Width = 200, TickFrequency = 0.5, IsSnapToTickEnabled = true };
        var bassLbl = new TextBlock { Text = s.SoundBassBoostDb < 0.1 ? "Aus" : $"+{s.SoundBassBoostDb:0.0} dB", Width = 70, TextAlignment = TextAlignment.Right, Foreground = Subtle, FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center };
        bassSlider.ValueChanged += (_, e) =>
        {
            bassLbl.Text = e.NewValue < 0.1 ? "Aus" : $"+{e.NewValue:0.0} dB";
            s.SoundBassBoostDb = e.NewValue;
            if (!s.SoundBoostEnabled && e.NewValue > 0.1) s.SoundBoostEnabled = true;
            Changed();
            debounce.Stop();
            debounce.Start();
        };
        var bassBox = new StackPanel { Orientation = Orientation.Horizontal, Children = { bassSlider, bassLbl } };

        var micSlider = new Slider { Minimum = 0, Maximum = VolumeEngine.BoostMaxDb, Value = Math.Clamp(s.BoostMicDb, 0, VolumeEngine.BoostMaxDb), Width = 200, TickFrequency = 1, IsSnapToTickEnabled = true };
        var micLbl = new TextBlock { Text = s.BoostMicDb < 0.5 ? "0 dB" : $"+{s.BoostMicDb:0} dB", Width = 70, TextAlignment = TextAlignment.Right, Foreground = Subtle, FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center };
        micSlider.ValueChanged += (_, e) =>
        {
            micLbl.Text = e.NewValue < 0.5 ? "0 dB" : $"+{e.NewValue:0} dB";
            s.BoostMicDb = (float)e.NewValue;
            Changed();
            debounce.Stop();
            debounce.Start();
        };
        var micBox = new StackPanel { Orientation = Orientation.Horizontal, Children = { micSlider, micLbl } };

        var stage = VolumeEngine.DetectApoStage(NAudio.CoreAudioApi.DataFlow.Render);
        bool apoActive = stage != null;
        var statusBrush = new SolidColorBrush(apoActive ? Color.FromRgb(0x30, 0xD1, 0x58) : Color.FromRgb(0xFF, 0xB0, 0x20));
        var statusText = new TextBlock
        {
            Text = apoActive
                ? $"✓ Aktiv auf „{VolumeEngine.OutputName()}“ (Stage: {stage}) – wirkt sofort für alle Apps, Spiele & Browser"
                : $"⚠ Equalizer APO ist für „{VolumeEngine.OutputName()}“ noch nicht angehakt – rechts aktivieren & PC neu starten",
            FontSize = 12, Foreground = statusBrush, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 3, 0, 0)
        };

        var presetsRow = new StackPanel
        {
            Margin = new Thickness(0, 8, 0, 8),
            Children =
            {
                new TextBlock { Text = "Schnellwahl", FontSize = 13, Foreground = Subtle, Margin = new Thickness(2, 0, 0, 8) },
                presets
            }
        };

        var rows = new List<UIElement>
        {
            Row("System-Audio-Booster aktivieren",
                "Systemweiter Lautstärke-Booster über Equalizer APO (0 % bis 600 % zusätzlich zur Windows-Lautstärke)",
                Toggle(s.SoundBoostEnabled, v => { s.SoundBoostEnabled = v; VolumeEngine.ApplyBoost(); RefreshPage("volume"); }), "\uE767", statusText),
            Row("Zusatz-Lautstärke (0 % – 600 %)", "100 % = Original · unter 100 % = leiser · über 100 % = Boost bis 600 % (+15,6 dB)", pctBox, ""),
            presetsRow,
            Row("Bass-Boost", "Tiefbass-Anhebung bei 90 Hz (0 bis +12 dB)", bassBox, "\uEC4F"),
            Row("YouTube / Stimmen-Klarheit", "Hebt Stimmen und Mitten zusätzlich an, damit leise Videos ähnlich laut klingen wie Spotify",
                Toggle(s.BoostLoudness, v => { s.BoostLoudness = v; if (v) s.SoundBoostEnabled = true; debounce.Stop(); debounce.Start(); }), ""),
            Row("Mikrofon-Booster", $"{VolumeEngine.MicName()} · andere hören dich lauter", micBox, ""),
        };

        if (!apoActive)
            rows.Insert(1, Row("Gerät für Booster aktivieren", "Öffnet den Equalizer-APO Device Selector – dort dein aktuelles Ausgabegerät anhaken.",
                Btn("Device Selector öffnen", VolumeEngine.OpenApoConfigurator, accent: true), ""));

        // Gleich beim Öffnen prüfen, ob FancyEngine die Datei schreiben darf
        var first = VolumeEngine.ApplyBoost();
        if (first != null && first.StartsWith("Kein Schreibzugriff"))
            rows.Insert(0, Row("Einmal freischalten", "FancyEngine darf die Booster-Einstellung noch nicht speichern. Windows fragt einmal nach Admin-Rechten.",
                Btn("Freischalten", () => { VolumeEngine.GrantApoAccess(); RefreshPage("volume"); }, accent: true), ""));
        else if (!string.IsNullOrEmpty(first))
        {
            msg.Text = first;
            rows.Add(Row("", null, null, content: msg));
        }

        wrap.Children.Add(Card(rows.ToArray()));
        return wrap;
    }

    /// <summary>Regler 0–100 %, der sofort die echte Lautstärke setzt (nicht in der Konfiguration).</summary>
    static FrameworkElement LiveSlider(float value, Action<float> set)
    {
        var s = new Slider { Minimum = 0, Maximum = 100, Value = Math.Round(Math.Clamp(value, 0, 1) * 100), Width = 220, TickFrequency = 1, IsSnapToTickEnabled = true };
        var lbl = new TextBlock { Text = $"{s.Value:0} %", Width = 58, TextAlignment = TextAlignment.Right, Foreground = Subtle, FontSize = 13, VerticalAlignment = VerticalAlignment.Center };
        s.ValueChanged += (_, e) => { lbl.Text = $"{e.NewValue:0} %"; set((float)(e.NewValue / 100)); };
        return new StackPanel { Orientation = Orientation.Horizontal, Children = { s, lbl } };
    }

    static CheckBox LiveToggle(bool value, Action<bool> set)
    {
        var c = new CheckBox { IsChecked = value, Margin = new Thickness(0) };
        c.Checked += (_, _) => set(true);
        c.Unchecked += (_, _) => set(false);
        return c;
    }

    FrameworkElement NotifyPage()
    {
        var p = Page("Benachrichtigungen", "FancyEngine zeigt Windows-Mitteilungen im eigenen Glas-Look oben rechts und sammelt sie im Startmenü.");
        var s = Config.Current;

        var status = new TextBlock { FontSize = 12, Foreground = Subtle, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 3, 0, 0) };
        void Upd() => status.Text = "Status: " + NotificationCenter.Status;
        Upd();
        NotificationCenter.StatusChanged += Upd;
        p.Unloaded += (_, _) => NotificationCenter.StatusChanged -= Upd;

        p.Children.Add(Card(
            Row("Eigene Benachrichtigungen", null,
                Toggle(s.NotificationsEnabled, v => { s.NotificationsEnabled = v; }), "", status),
            Row("Test-Benachrichtigung", "Zeigt sofort ein Beispiel-Banner", Btn("Anzeigen", NotificationCenter.ShowTest, accent: true), "")));

        p.Children.Add(Section("Windows-Benachrichtigungen"));
        p.Children.Add(Card(
            Row("Windows-Banner automatisch aus",
                "Solange „Eigene Benachrichtigungen“ aktiv ist, schaltet FancyEngine die Windows-Banner automatisch aus (Mitteilungszentrale bleibt aktiv) und stellt sie beim Ausschalten oder Beenden wieder her.",
                Btn("Windows-Einstellungen öffnen", () => Launch.Start("ms-settings:notifications")), ""),
            Row("Zugriff auf Mitteilungen", "Falls der Status „Kein Zugriff“ zeigt: hier FancyEngine bzw. Desktop-Apps erlauben",
                Btn("Datenschutz öffnen", () => Launch.Start("ms-settings:privacy-notifications")), "")));

        p.Children.Add(Section("Verhalten"));
        p.Children.Add(Card(
            Row("Nicht stören", "Keine Banner – Mitteilungen landen nur im Startmenü", Toggle(s.NotificationsDoNotDisturb, v => s.NotificationsDoNotDisturb = v), ""),
            Row("Ruhig bei Vollbild", "Keine Banner, während ein Spiel oder Film im Vollbild läuft", Toggle(s.NotificationsQuietInFullscreen, v => s.NotificationsQuietInFullscreen = v), ""),
            Row("Anzeigedauer", null, SliderBox(3, 15, s.NotificationSeconds, v => $"{v:0} s", v => s.NotificationSeconds = v, snap: 1), "")));
        return p;
    }

    TextBox CountdownDateInput()
    {
        var s = Config.Current;
        var text = s.CountdownDate is DateTime d
            ? d.ToString(d.TimeOfDay == TimeSpan.Zero ? "dd.MM.yyyy" : "dd.MM.yyyy HH:mm", System.Globalization.CultureInfo.GetCultureInfo("de-DE"))
            : "";
        var t = Input(text, v =>
        {
            v = v.Trim();
            if (v.Length == 0) { s.CountdownDate = null; return; }
            string[] formats = ["d.M.yyyy H:mm", "d.M.yyyy HH:mm", "d.M.yyyy", "d.M.yy H:mm", "d.M.yy"];
            if (DateTime.TryParseExact(v, formats, System.Globalization.CultureInfo.GetCultureInfo("de-DE"),
                    System.Globalization.DateTimeStyles.AllowWhiteSpaces, out var parsed))
                s.CountdownDate = parsed;
        }, 200);
        t.ToolTip = "TT.MM.JJJJ HH:MM";
        return t;
    }

    void PickCountdownImage()
    {
        var d = new OpenFileDialog { Filter = "Bilder|*.jpg;*.jpeg;*.png;*.bmp;*.webp;*.jfif|Alle Dateien|*.*" };
        if (d.ShowDialog(this) != true) return;
        try
        {
            // In den FancyEngine-Ordner kopieren -> bleibt, auch wenn das Original verschoben wird
            var dir = System.IO.Path.Combine(Config.Dir, "Countdown");
            System.IO.Directory.CreateDirectory(dir);
            var target = System.IO.Path.Combine(dir, System.IO.Path.GetFileName(d.FileName));
            if (!string.Equals(System.IO.Path.GetFullPath(d.FileName), System.IO.Path.GetFullPath(target), StringComparison.OrdinalIgnoreCase))
                System.IO.File.Copy(d.FileName, target, true);
            Config.Current.CountdownImage = target;
            Changed();
            RefreshPage("desktop");
        }
        catch (Exception ex)
        {
            Config.Log(ex);
            MessageBox.Show(this, "Das Bild konnte nicht übernommen werden:\n" + ex.Message, "FancyEngine", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    FrameworkElement SystemPage()
    {
        var p = Page("System & Updates", "Autostart, automatische GitHub-Updates, Tastenkürzel und Wartung.");
        var s = Config.Current;

        p.Children.Add(Card(
            Row("Mit Windows starten", "FancyEngine startet automatisch direkt nach der Anmeldung",
                LiveToggle(Autostart.IsEnabled, v => { try { Autostart.Set(v); } catch (Exception ex) { Config.Log(ex); } }), ""),
            Row("Startmenü & Windows-Suche", "Windows-Taste, Start-Symbol und Suchfeld-Overlay verwaltest du direkt in ihren eigenen Tabs",
                Buttons(Btn("Startmenü →", () => ShowPage("startmenu")), Btn("Windows-Suche →", () => ShowPage("search"))), "")));

        // ---- Automatische Updates (GitHub) ----
        p.Children.Add(Section("Updates (GitHub)"));
        var updStatus = new TextBlock { FontSize = 12, Foreground = Subtle, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 3, 0, 0) };
        Button? updBtn = null;
        void SyncUpd()
        {
            updStatus.Text = $"Installiert: v{AutoUpdater.CurrentVersionText} · {AutoUpdater.Status}";
            updStatus.Foreground = AutoUpdater.LastCheckFailed
                ? new SolidColorBrush(Color.FromRgb(0xFF, 0x6B, 0x6B))
                : (AutoUpdater.Status.StartsWith("✓") || AutoUpdater.Status.StartsWith("⬆")
                    ? new SolidColorBrush(Color.FromRgb(0x63, 0xE6, 0x8C))
                    : Subtle);
            if (updBtn != null)
            {
                updBtn.IsEnabled = !AutoUpdater.IsBusy;
                updBtn.Content = AutoUpdater.IsBusy ? "Prüft …" : "Jetzt prüfen & updaten";
            }
        }
        updBtn = Btn("Jetzt prüfen & updaten", () => { _ = AutoUpdater.CheckAndUpdateAsync(autoInstall: true); SyncUpd(); }, accent: true);
        var openGhBtn = Btn("GitHub Releases", () => Launch.Start(AutoUpdater.LatestReleasePageUrl));
        SyncUpd();
        AutoUpdater.StatusChanged += SyncUpd;
        p.Unloaded += (_, _) => AutoUpdater.StatusChanged -= SyncUpd;

        p.Children.Add(Card(
            Row("Automatische Updates (GitHub)",
                "Prüft alle 20 Sekunden automatisch auf neue Releases von Pikaswelt/FancyEngine und fragt einmalig pro Sitzung per Popup nach",
                Toggle(s.AutoUpdateEnabled, v => s.AutoUpdateEnabled = v), "\uE896", updStatus),
            Row("Manuell prüfen", "Sucht sofort nach einer neuen Version auf GitHub und installiert sie bei Bedarf", Buttons(openGhBtn, updBtn), "\uE72C")));

        p.Children.Add(Section("Tastenkürzel"));
        p.Children.Add(Card(
            Row("Sperrbildschirm öffnen", null, Kbd("Strg", "Alt", "L"), ""),
            Row("Startmenü öffnen", "Zusätzlich zu Windows-Taste & Taskleisten-Startsymbol", Kbd("Strg", "Alt", "Leertaste"), ""),
            Row("Windows-Suche öffnen", "Zusätzlich zum Klick ins Taskleisten-Suchfeld", Kbd("Win", "S"), "\uE721")));

        p.Children.Add(Section("Wartung"));
        p.Children.Add(Card(
            Row("Einstellungsordner", Config.Dir, Btn("Öffnen", () => Process.Start(new ProcessStartInfo(Config.Dir) { UseShellExecute = true })?.Dispose()), ""),
            Row("Alles zurücksetzen", "Setzt alle Einstellungen inklusive PIN und Positionen zurück", Btn("Zurücksetzen", () =>
            {
                if (MessageBox.Show(this, "Wirklich alle FancyEngine-Einstellungen zurücksetzen?", "FancyEngine",
                        MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
                Config.ResetAll();
                Theme.Apply(Config.Current.Accent);
                App.Current.ApplySettings();
                ShowPage("system");
            }), ""),
            Row("FancyEngine beenden", "Entfernt alle Widgets bis zum nächsten Start", Btn("Beenden", () => { SaveNow(); App.Current.Quit(); }), "")));
        return p;
    }

    // =====================================================================
    //  Bausteine
    // =====================================================================
    static Brush Subtle => (Brush)Application.Current.Resources["SubtleTextBrush"];

    static StackPanel Page(string title, string subtitle)
    {
        var p = new StackPanel();
        p.Children.Add(new TextBlock { Text = title, FontSize = 30, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White, Margin = new Thickness(0, 0, 0, 6) });
        p.Children.Add(new TextBlock { Text = subtitle, FontSize = 13.5, Foreground = Subtle, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 24) });
        return p;
    }

    static TextBlock Section(string text)
    {
        var t = new TextBlock { Text = text.ToUpper(), FontSize = 11.5, FontWeight = FontWeights.Bold, Margin = new Thickness(4, 14, 0, 10) };
        t.SetResourceReference(TextBlock.ForegroundProperty, "AccentBrush");
        return t;
    }

    static readonly Brush CardFill = Theme.Frozen(new LinearGradientBrush(
        new GradientStopCollection
        {
            new(Color.FromRgb(0x19, 0x19, 0x22), 0),
            new(Color.FromRgb(0x14, 0x14, 0x1B), 1),
        }, new Point(0, 0), new Point(0, 1)));
    static readonly Brush CardEdge = Theme.Frozen(new LinearGradientBrush(
        new GradientStopCollection
        {
            new(Color.FromArgb(0x28, 255, 255, 255), 0),
            new(Color.FromArgb(0x10, 255, 255, 255), 1),
        }, new Point(0, 0), new Point(0, 1)));
    static readonly Brush DividerFill = Theme.Frozen(new SolidColorBrush(Color.FromArgb(0x12, 255, 255, 255)));

    static Border Card(params UIElement[] rows)
    {
        var sp = new StackPanel();
        for (int i = 0; i < rows.Length; i++)
        {
            if (i > 0 && rows[i] is not WrapPanel && rows[i - 1] is not WrapPanel)
                sp.Children.Add(new Rectangle { Height = 1, Fill = DividerFill });
            sp.Children.Add(rows[i]);
        }
        return new Border
        {
            Background = CardFill,
            BorderBrush = CardEdge,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(15),
            Padding = new Thickness(20, 4, 20, 4),
            Margin = new Thickness(0, 0, 0, 14),
            Child = sp
        };
    }

    static FrameworkElement Row(string title, string? desc, UIElement? control, string? glyph = null, UIElement? content = null)
    {
        var g = new Grid { MinHeight = 58, Margin = new Thickness(0, 6, 0, 6) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition());
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        if (glyph != null)
        {
            var ic = new Border
            {
                Width = 36, Height = 36, CornerRadius = new CornerRadius(10), Margin = new Thickness(0, 0, 14, 0), VerticalAlignment = VerticalAlignment.Center,
                BorderBrush = Theme.Frozen(new SolidColorBrush(Color.FromArgb(0x1A, 255, 255, 255))), BorderThickness = new Thickness(1),
                Child = new TextBlock { Text = glyph, FontFamily = (FontFamily)Application.Current.Resources["IconFont"], FontSize = 16, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }
            };
            ic.SetResourceReference(Border.BackgroundProperty, "AccentSoftBrush");
            ((TextBlock)ic.Child).Foreground = Brushes.White;
            g.Children.Add(ic);
        }

        var left = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        if (title.Length > 0) left.Children.Add(new TextBlock { Text = title, FontSize = 14.5, Foreground = Brushes.White });
        if (!string.IsNullOrEmpty(desc))
            left.Children.Add(new TextBlock { Text = desc, FontSize = 12, Foreground = Subtle, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 3, 0, 0) });
        if (content != null) left.Children.Add(content);
        Grid.SetColumn(left, 1);
        g.Children.Add(left);

        if (control is FrameworkElement fe)
        {
            fe.VerticalAlignment = VerticalAlignment.Center;
            fe.Margin = new Thickness(20, 0, 0, 0);
            Grid.SetColumn(fe, 2);
            g.Children.Add(fe);
        }
        return g;
    }

    CheckBox Toggle(bool value, Action<bool> set)
    {
        var c = new CheckBox { IsChecked = value, Margin = new Thickness(0) };
        c.Checked += (_, _) => { set(true); Changed(); };
        c.Unchecked += (_, _) => { set(false); Changed(); };
        return c;
    }

    FrameworkElement SliderBox(double min, double max, double value, Func<double, string> fmt, Action<double> set, double snap = 0)
    {
        var s = new Slider { Minimum = min, Maximum = max, Value = Math.Clamp(value, min, max), Width = 220 };
        if (snap > 0) { s.TickFrequency = snap; s.IsSnapToTickEnabled = true; }
        var lbl = new TextBlock { Text = fmt(s.Value), Width = 58, TextAlignment = TextAlignment.Right, Foreground = Subtle, FontSize = 13, VerticalAlignment = VerticalAlignment.Center };
        s.ValueChanged += (_, e) => { lbl.Text = fmt(e.NewValue); set(e.NewValue); Changed(); };
        return new StackPanel { Orientation = Orientation.Horizontal, Children = { s, lbl } };
    }

    TextBox Input(string value, Action<string> set, double width = 260)
    {
        var t = new TextBox { Text = value, Width = width };
        t.TextChanged += (_, _) => { set(t.Text); Changed(); };
        return t;
    }

    /// <summary>Knopfleiste zur Auswahl genau einer Möglichkeit.</summary>
    FrameworkElement Segmented((string Key, string Label)[] options, string current, Action<string> set, string page)
    {
        var sp = new WrapPanel { MaxWidth = 440 };
        for (int i = 0; i < options.Length; i++)
        {
            var (key, label) = options[i];
            var b = Btn(label, () => { set(key); Changed(); RefreshPage(page); }, accent: key == current);
            b.Padding = new Thickness(14, 6, 14, 6);
            b.Margin = new Thickness(0, 2, 4, 2);
            sp.Children.Add(b);
        }
        return sp;
    }

    /// <summary>Stadt eingeben → Ort suchen → Wetter-Widget einschalten.</summary>
    FrameworkElement WeatherSearch()
    {
        var s = Config.Current;
        var box = new TextBox { Text = s.WeatherCity, Width = 200 };
        Button? go = null;
        async void Search()
        {
            if (string.IsNullOrWhiteSpace(box.Text)) return;
            go!.IsEnabled = false;
            go.Content = "Suche …";
            (string Name, double Lat, double Lon)? r = null;
            try
            {
                r = await WeatherWidget.Geocode(box.Text);
            }
            catch (Exception ex)
            {
                Config.Log(ex);
            }
            if (!IsLoaded) return;
            go.IsEnabled = true;
            go.Content = "Suchen";
            if (r is not { } hit) { go.Content = "Nicht gefunden"; return; }
            s.WeatherCity = box.Text.Trim();
            s.WeatherPlace = hit.Name;
            s.WeatherLat = hit.Lat;
            s.WeatherLon = hit.Lon;
            s.Widget("weather").Enabled = true;
            Changed();
            RefreshPage("desktop");
        }
        go = Btn("Suchen", Search, accent: true);
        box.KeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Enter) Search(); };
        return Buttons(box, go);
    }

    static Button Btn(string text, Action click, bool accent = false)
    {
        var b = new Button { Content = text, Style = (Style)Application.Current.FindResource(accent ? "AccentButton" : "FlatButton"), Padding = new Thickness(16, 8, 16, 8) };
        b.Click += (_, _) => click();
        return b;
    }

    static Button IconBtn(string glyph, string tip, Action click)
    {
        var b = new Button { Content = glyph, ToolTip = tip, Style = (Style)Application.Current.FindResource("IconButton"), Width = 34, Height = 34, FontSize = 13 };
        b.Click += (_, _) => click();
        return b;
    }

    static StackPanel Buttons(params FrameworkElement[] items)
    {
        var sp = new StackPanel { Orientation = Orientation.Horizontal };
        for (int i = 0; i < items.Length; i++)
        {
            items[i].Margin = new Thickness(i == 0 ? 0 : 8, 0, 0, 0);
            sp.Children.Add(items[i]);
        }
        return sp;
    }

    static StackPanel Kbd(params string[] keys)
    {
        var sp = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var k in keys)
            sp.Children.Add(new Border
            {
                CornerRadius = new CornerRadius(6), Padding = new Thickness(10, 4, 10, 5), Margin = new Thickness(6, 0, 0, 0),
                Background = new SolidColorBrush(Color.FromArgb(0x16, 255, 255, 255)),
                BorderBrush = new SolidColorBrush(Color.FromArgb(0x26, 255, 255, 255)), BorderThickness = new Thickness(1, 1, 1, 2),
                Child = new TextBlock { Text = k, Foreground = Brushes.White, FontSize = 12.5 }
            });
        return sp;
    }

    static DataTemplate AppTemplate()
    {
        var panel = new FrameworkElementFactory(typeof(StackPanel));
        panel.SetValue(StackPanel.OrientationProperty, Orientation.Horizontal);
        var img = new FrameworkElementFactory(typeof(Image));
        img.SetBinding(Image.SourceProperty, new System.Windows.Data.Binding("Icon"));
        img.SetValue(WidthProperty, 24.0);
        img.SetValue(HeightProperty, 24.0);
        img.SetValue(RenderOptions.BitmapScalingModeProperty, BitmapScalingMode.HighQuality);
        var txt = new FrameworkElementFactory(typeof(TextBlock));
        txt.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding("Name"));
        txt.SetValue(TextBlock.ForegroundProperty, Brushes.White);
        txt.SetValue(TextBlock.FontSizeProperty, 13.5);
        txt.SetValue(MarginProperty, new Thickness(12, 0, 0, 0));
        txt.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
        panel.AppendChild(img);
        panel.AppendChild(txt);
        return new DataTemplate { VisualTree = panel };
    }
}
