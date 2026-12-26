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
        ("home",      "\uE80F", "Home",               "Übersicht",          "übersicht dashboard start schnellstart status"),
        ("os",        "\uE770", "OS",                 null,                 "os zentrale betriebssystem shell desktop modus"),
        ("windows-live", "\uE7C4", "Offene Fenster",  null, "wechseln anordnen links rechts teilen monitor"),
        ("usage",     "\uE9D9", "Nutzungszeit",       null, "stats spiele games spielzeit apps laufzeit statistik bildschirmzeit"),
        ("profiles",  "\uE9D9", "Profile & Kontrolle", null,                "gaming kino energie automatisch regeln fokus kontrollzentrum leistung fps"),
        ("store",     "\uE719", "Store",              null,                 "store shop download erweiterungen widgets layouts community github spotify discord countdown pomodoro notizen"),
        ("presets",   "",      "Vorlagen",           null,                 "presets homescreens layouts themes designs"),

        ("desktop",   "",      "Desktop & Widgets",  "Desktop & Menüs",    "widgets uhr kalender wetter spotify musik discord countdown visualizer banner anordnen schriftfarbe hintergrundfarbe farbe textfarbe"),
        ("apps",      "",      "Desktop-Apps",       null,                 "symbole icons verknüpfungen website shortcuts"),
        ("dock",      "",      "Dock",               null,                 "leiste angeheftet programme schnellstart"),
        ("startmenu", "\uE71D", "Startmenü",          null,                 "windows taste start button symbol launcher angeheftet menü"),
        ("search",    "\uE721", "Windows-Suche",      null,                 "suchfeld suchleiste aktuelle suchen bing google hintergrundbild win+s"),
        ("taskbar",   "",      "Taskleiste",         null,                 "transparent translucenttb blur acryl klar ausblenden"),

        ("wallpaper", "",      "Hintergründe",       "Hintergrund & Optik","wallpaper video youtube web szene zufall zeitplan bibliothek monitor musik spotify lied"),
        ("weimport",  "\uE896", "Wallpaper Engine",   null,                 "steam workshop import sync konvertieren pkg"),
        ("look",      "",      "Design & Farben",    null,                 "akzentfarbe schrift font app hintergrund name theme"),
        ("windows",   "\uE737", "Fenster & Effekte",  null,                 "wobbly wackeln jelly smooth titelleiste tab animation swipe einblenden alt ziehen verschieben skalieren linux"),
        ("cursor",    "\uE962", "Mauszeiger",         null,                 "cursor zeiger pfeil hand cur ani"),

        ("volume",    "",      "Lautstärke & Audio", "Audio & Hardware",   "sound booster equalizer apo bass mikrofon lautsprecher 600% sound ultimate"),
        ("rgb",       "\uE790", "PC-Beleuchtung",     null,                 "rgb led mystic light msi gaming mode verlauf farben"),
        ("keyboard",  "\uE765", "Tastatur-RGB",       null,                 "tastatur keyboard rgb beleuchtung farben per key"),

        ("taskmgr",   "\uE9D9", "Task-Manager",       "System & Sicherheit","prozesse cpu ram leistung taskmanager"),
        ("notify",    "",      "Benachrichtigungen", null,                 "mitteilungen toast banner nicht stören dnd"),
        ("lock",      "",      "Sperrbildschirm",    null,                 "pin sperren win+l lockscreen video passwort musik spotify wartebildschirm"),
        ("startmodes", "\uE8A9", "Startmodi", null, "startmodus start modi start-modus start-modi startmodi editor vorschau startbildschirm startprofile auswahl autostart apps skripte gaming fokus intro musik spotify"),
        ("boot",      "",      "Start-Intro",        null,                 "boot animation startanimation video balken wipe streifen musik spotify ladebildschirm"),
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
        VersionFooterText.Text = $"FancyEngine {AutoUpdater.CurrentVersionText}";
        SourceInitialized += (_, _) => { Native.UseDarkTitleBar(this); Native.RoundCorners(this); };

        _apply.Tick += (_, _) => { _apply.Stop(); App.Current.ApplySettings(); };
        _save.Tick += (_, _) => { _save.Stop(); SaveNow(); };
        Closed += (_, _) =>
        {
            try { _ytCts?.Cancel(); } catch { }
            try { _weCts?.Cancel(); } catch { }
            try { _kbResCts?.Cancel(); } catch { }
            try { _storeCts?.Cancel(); } catch { }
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
        var tile = GroupTiles["Übersicht"];
        int matchCount = 0;

        foreach (var (key, glyph, title, group, keywords) in Pages)
        {
            if (!string.IsNullOrEmpty(group))
            {
                pendingGroup = group;
                tile = GroupTiles[group];
            }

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
                    FontSize = 11.5,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = Subtle,
                    Margin = new Thickness(8, Nav.Children.Count == 0 ? 0 : 14, 0, 5)
                });
                pendingGroup = null;
            }

            var rb = new RadioButton
            {
                Content = title,
                Tag = glyph,
                Background = tile,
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
        FrameworkElement content = key switch
        {
            "home" => HomePage(),
            "os" => OsPage(),
            "desktop" => DesktopPage(),
            "store" => StorePage(),
            "presets" => PresetsPage(),
            "dock" => DockPage(),
            "startmenu" => StartMenuPage(),
            "usage" => UsagePage(),
            "windows-live" => WindowOverview(),
            "profiles" => ProfilesPage(),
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
            "startmodes" => StartModesPage(),
            "boot" => BootPage(),
            "mcp" => McpPage(),
            "system" => SystemPage(),
            _ => HomePage(),
        };
        FoldSections(content, key);
        PageHost.Content = content;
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
    void Max_Click(object sender, RoutedEventArgs e) => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    /// <summary>Farbe der Symbolkacheln je Bereich der Seitenleiste.</summary>
    static readonly Dictionary<string, Brush> GroupTiles = new()
    {
        ["Übersicht"] = Tile(0x0A84FF), ["Desktop & Menüs"] = Tile(0xFF9500), ["Hintergrund & Optik"] = Tile(0xAF52DE),
        ["Audio & Hardware"] = Tile(0xFF2D55), ["System & Sicherheit"] = Tile(0x8E8E93),
    };

    static Brush Tile(int rgb) => Theme.Frozen(new SolidColorBrush(Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb)));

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
    //  Bausteine
    // =====================================================================
    static Brush Subtle => (Brush)Application.Current.Resources["SubtleTextBrush"];

    static StackPanel Page(string title, string subtitle)
    {
        var p = new StackPanel();
        p.Children.Add(new TextBlock { Text = title, FontFamily = new FontFamily("Segoe UI Variable Display, Segoe UI"), FontSize = 24, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White, Margin = new Thickness(0, 0, 0, 4) });
        p.Children.Add(new TextBlock { Text = subtitle, FontSize = 13, Foreground = Subtle, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 18) });
        return p;
    }

    static TextBlock Section(string text)
    {
        return new TextBlock { Text = text, Tag = new SectionMark(text), FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White, Margin = new Thickness(4, 10, 0, 8) };
    }

    static readonly Brush CardFill = Tile(0x2A2A2D);
    static readonly Brush CardEdge = Theme.Frozen(new SolidColorBrush(Color.FromArgb(0x14, 255, 255, 255)));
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
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(16, 2, 16, 2),
            Margin = new Thickness(0, 0, 0, 14),
            Child = sp
        };
    }

    static FrameworkElement Row(string title, string? desc, UIElement? control, string? glyph = null, UIElement? content = null)
    {
        var g = new Grid { MinHeight = 38, Margin = new Thickness(0, 5, 0, 5) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition
        {
            Width = new GridLength(1, GridUnitType.Star),
            MinWidth = (!string.IsNullOrEmpty(title) || !string.IsNullOrEmpty(desc)) ? 180 : 0
        });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        if (glyph != null)
        {
            var ic = new Border
            {
                Width = 28, Height = 28, CornerRadius = new CornerRadius(7), Margin = new Thickness(0, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock { Text = glyph, FontFamily = (FontFamily)Application.Current.Resources["IconFont"], FontSize = 14, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }
            };
            ic.SetResourceReference(Border.BackgroundProperty, "AccentBrush");
            ((TextBlock)ic.Child).SetResourceReference(TextBlock.ForegroundProperty, "OnAccentBrush");
            g.Children.Add(ic);
        }

        var left = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        if (title.Length > 0) left.Children.Add(new TextBlock { Text = title, Tag = RowTitle, FontSize = 13.5, Foreground = Brushes.White });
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
