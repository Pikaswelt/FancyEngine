using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Shell;
using System.Windows.Threading;
using Microsoft.Win32;
using SD = System.Drawing;

namespace FancyEngine;

/// <summary>
/// Minimalistischer, cleaner FancyEngine Task-Manager im Homescreen-Glas-Design:
/// gleicher Aufbau &amp; Funktionsumfang wie der Windows-Task-Manager
/// (Prozesse, Leistung, App-Verlauf, Autostart-Apps, Benutzer, Details, Dienste).
/// </summary>
public sealed class FancyTaskManagerWindow : Window
{
    static readonly Brush SubtleBrush = Theme.Frozen(new SolidColorBrush(Color.FromArgb(0x88, 255, 255, 255)));
    static readonly Brush DimBrush = Theme.Frozen(new SolidColorBrush(Color.FromArgb(0x52, 255, 255, 255)));
    static readonly Brush CardBg = Theme.Frozen(new SolidColorBrush(Color.FromArgb(0x9E, 0x11, 0x12, 0x1A)));
    static readonly Brush CardBorder = Theme.Frozen(new SolidColorBrush(Color.FromArgb(0x18, 255, 255, 255)));
    static readonly Brush SurfaceBg = Theme.Frozen(new SolidColorBrush(Color.FromArgb(0x70, 0x17, 0x18, 0x24)));

    static readonly (string Key, string Glyph, string Title)[] NavItems =
    [
        ("processes",   "\uE74C", "Prozesse"),
        ("performance", "\uE9D9", "Leistung"),
        ("history",     "\uE81C", "App-Verlauf"),
        ("startup",     "\uE7E8", "Autostart-Apps"),
        ("users",       "\uE77B", "Benutzer"),
        ("details",     "\uE8FD", "Details"),
        ("services",    "\uE912", "Dienste"),
    ];

    readonly Dictionary<string, RadioButton> _navBtns = new();
    readonly ContentControl _pageHost = new() { HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch };
    readonly TextBox _searchBox;
    readonly Button _topmostBtn;
    readonly TextBlock _footerStatus;
    readonly DispatcherTimer _timer = new();

    readonly ObservableCollection<ProcessRowItem> _processItems = new();
    readonly ObservableCollection<ProcessRowItem> _detailItems = new();
    readonly ObservableCollection<AppHistoryItem> _historyItems = new();
    readonly ObservableCollection<StartupAppItem> _startupItems = new();
    readonly ObservableCollection<WindowsServiceItem> _serviceItems = new();

    readonly Dictionary<int, (TimeSpan Cpu, long IoBytes, DateTime Stamp)> _prevProcSample = new();
    readonly Dictionary<int, (string ExeName, string FilePath)> _procPathCache = new();
    readonly Dictionary<string, AppHistoryItem> _historyMap = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, ImageSource?> _iconCache = new(StringComparer.OrdinalIgnoreCase);
    List<ProcessRowItem> _lastSnapshotRows = new();
    List<StartupAppItem> _allStartupApps = new();
    List<WindowsServiceItem> _allServices = new();

    // Performance-Verlauf (60 Sekunden)
    const int HistoryLen = 60;
    readonly double[] _cpuHist = new double[HistoryLen];
    readonly double[] _ramHist = new double[HistoryLen];
    readonly double[] _diskHist = new double[HistoryLen];
    readonly double[] _netHist = new double[HistoryLen];
    readonly double[] _gpuHist = new double[HistoryLen];

    ulong _prevIdle, _prevKernel, _prevUser;
    long _prevNetRx, _prevNetTx, _prevDiskBytes;
    DateTime _prevPerfStamp = DateTime.MinValue;
    bool _samplingBusy;

    // Aktuelle System-Metriken
    double _cpuPct, _ramPct, _diskMbps, _netMbps, _netRxKbps, _netTxKbps;
    readonly SystemSample _gpu = new();
    double? _gpuPct;
    double _ramUsedGb, _ramTotalGb, _ramAvailGb, _ramCommitGb, _ramCommitLimitGb;
    int _procCount, _threadCount, _handleCount;
    string _cpuName = "Prozessor";
    int _cpuMhz;
    string _gpuName = "Grafikkarte";
    double _gpuVramGb;
    string _netAdapterName = "Netzwerk";
    string _netIpv4 = "—";
    string _netLinkSpeed = "—";

    string _activeTab = "processes";
    string _activePerfMetric = "cpu";
    string _searchQuery = "";
    string _sortCol = "Cpu";
    bool _sortDesc = true;
    int? _selectedPid;

    // UI-Referenzen für Live-Updates ohne Flackern
    TextBlock? _totCpu, _totRam, _totDisk, _totNet;
    ListView? _procList, _detailList, _histList, _startupList, _serviceList;
    Action? _refreshPerfUi;
    Action? _redrawPerfGraph;
    Action? _refreshUsersUi;
    bool _closed;

    public FancyTaskManagerWindow()
    {
        Title = "FancyEngine Task-Manager";
        Width = 1120;
        Height = 720;
        MinWidth = 860;
        MinHeight = 540;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.CanResize;
        Background = new SolidColorBrush(Color.FromRgb(0x0A, 0x0B, 0x11));
        UseLayoutRounding = true;
        Topmost = Config.Current.TaskManagerAlwaysOnTop;

        WindowChrome.SetWindowChrome(this, new WindowChrome
        {
            CaptionHeight = 46,
            ResizeBorderThickness = new Thickness(6),
            GlassFrameThickness = new Thickness(0),
            CornerRadius = new CornerRadius(0),
            UseAeroCaptionButtons = false
        });

        SourceInitialized += (_, _) => { Native.UseDarkTitleBar(this); Native.RoundCorners(this); };

        // Hardware-Basisdaten einmalig auslesen
        ReadStaticHardwareInfo();

        // Root-Grid mit subtilem Homescreen-Glow
        var root = new Grid();
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(206) });
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        // Dezenter Ambient-Glow wie im Homescreen
        var glow = new Border { IsHitTestVisible = false, Opacity = 0.13 };
        Grid.SetColumnSpan(glow, 2);
        glow.Background = new RadialGradientBrush
        {
            Center = new Point(0.86, 0.06),
            GradientOrigin = new Point(0.86, 0.06),
            RadiusX = 0.62,
            RadiusY = 0.62,
            GradientStops =
            {
                new GradientStop(Theme.Accent, 0),
                new GradientStop(Colors.Transparent, 1)
            }
        };
        root.Children.Add(glow);

        // ---- Linke Navigation (exakt wie Windows Task-Manager, nur clean & minimalistisch) ----
        var sideBorder = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(0xC2, 0x0E, 0x0F, 0x16)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x16, 255, 255, 255)),
            BorderThickness = new Thickness(0, 0, 1, 0)
        };
        var sideGrid = new Grid { Margin = new Thickness(14, 16, 14, 14) };
        sideGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        sideGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        sideGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        // Brand Header
        var brand = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(6, 2, 0, 22) };
        brand.Children.Add(new Border
        {
            Width = 32, Height = 32, CornerRadius = new CornerRadius(9),
            Background = (Brush)Application.Current.Resources["AccentSoftBrush"],
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x36, 255, 255, 255)), BorderThickness = new Thickness(1),
            Child = new TextBlock
            {
                Text = "\uE9D9", FontFamily = (FontFamily)Application.Current.Resources["IconFont"],
                FontSize = 14, Foreground = Brushes.White,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
            }
        });
        brand.Children.Add(new StackPanel
        {
            Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                new TextBlock { Text = "Task-Manager", Foreground = Brushes.White, FontSize = 14.5, FontWeight = FontWeights.SemiBold },
                new TextBlock { Text = "FancyEngine OS", Foreground = DimBrush, FontSize = 10.5 }
            }
        });
        Grid.SetRow(brand, 0);
        sideGrid.Children.Add(brand);

        var navPanel = new StackPanel();
        WindowChrome.SetIsHitTestVisibleInChrome(navPanel, true);
        foreach (var (key, glyph, title) in NavItems)
        {
            var rb = new RadioButton
            {
                Content = title,
                Tag = glyph,
                GroupName = "tm_nav",
                Style = (Style)Application.Current.FindResource("NavItem")
            };
            rb.Checked += (_, _) => { if (_activeTab != key) SwitchTab(key); };
            _navBtns[key] = rb;
            navPanel.Children.Add(rb);
        }
        Grid.SetRow(navPanel, 1);
        sideGrid.Children.Add(navPanel);

        // Dezenter Footer links: Einstellungen & Original-Taskmgr
        var sideFooter = new StackPanel { Margin = new Thickness(2, 8, 2, 0) };
        WindowChrome.SetIsHitTestVisibleInChrome(sideFooter, true);
        var openOrig = MakeMiniBtn("Windows-Original", "\uE8A7", () => TaskManagerSystemHook.LaunchOriginalWindowsTaskManager(this));
        openOrig.HorizontalContentAlignment = HorizontalAlignment.Left;
        openOrig.Margin = new Thickness(0, 0, 0, 6);
        var openCfg = MakeMiniBtn("Task-Manager-Optionen", "\uE713", () => App.Current.OpenSettings(page: "taskmgr"));
        openCfg.HorizontalContentAlignment = HorizontalAlignment.Left;
        sideFooter.Children.Add(openOrig);
        sideFooter.Children.Add(openCfg);
        var quit = MakeMiniBtn("FancyEngine beenden", "\uE7E8", QuitFancyEngine);
        quit.HorizontalContentAlignment = HorizontalAlignment.Left;
        quit.Margin = new Thickness(0, 6, 0, 0);
        sideFooter.Children.Add(quit);
        Grid.SetRow(sideFooter, 2);
        sideGrid.Children.Add(sideFooter);

        sideBorder.Child = sideGrid;
        Grid.SetColumn(sideBorder, 0);
        root.Children.Add(sideBorder);

        // ---- Rechte Hauptfläche ----
        var mainGrid = new Grid();
        mainGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(50) });
        mainGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        mainGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(30) });

        // Top Bar: Minimalistische Suche + Neuen Task ausführen + Pin + Fensterbuttons
        var topBar = new DockPanel { Margin = new Thickness(20, 6, 8, 4), LastChildFill = false };

        _searchBox = new TextBox
        {
            Width = 290, Height = 32, FontSize = 12.5, VerticalContentAlignment = VerticalAlignment.Center,
            ToolTip = "Suchen (Strg+F)"
        };
        WindowChrome.SetIsHitTestVisibleInChrome(_searchBox, true);
        var searchPlaceholder = new TextBlock
        {
            Text = "Name, Herausgeber oder PID suchen …",
            Foreground = DimBrush, FontSize = 12, IsHitTestVisible = false,
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(11, 0, 0, 0)
        };
        _searchBox.TextChanged += (_, _) =>
        {
            _searchQuery = _searchBox.Text.Trim();
            searchPlaceholder.Visibility = string.IsNullOrEmpty(_searchQuery) ? Visibility.Visible : Visibility.Collapsed;
            ApplyFilter();
        };
        var searchWrap = new Grid { VerticalAlignment = VerticalAlignment.Center };
        searchWrap.Children.Add(_searchBox);
        searchWrap.Children.Add(searchPlaceholder);
        DockPanel.SetDock(searchWrap, Dock.Left);
        topBar.Children.Add(searchWrap);

        // Fenster-Steuerung rechts
        var winBtns = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        WindowChrome.SetIsHitTestVisibleInChrome(winBtns, true);

        var runBtn = MakeMiniBtn("Neuen Task ausführen", "\uE710", ShowRunNewTaskDialog, accent: false);
        runBtn.Margin = new Thickness(0, 0, 6, 0);
        winBtns.Children.Add(runBtn);

        _topmostBtn = MakeIconCaption("\uE718", "Immer im Vordergrund umschalten", () =>
        {
            Topmost = !Topmost;
            Config.Current.TaskManagerAlwaysOnTop = Topmost;
            Config.Save();
            UpdateTopmostVisual();
        });
        _topmostBtn.Margin = new Thickness(0, 0, 6, 0);
        winBtns.Children.Add(_topmostBtn);
        UpdateTopmostVisual();

        winBtns.Children.Add(MakeIconCaption("\uE921", "Minimieren", () => WindowState = WindowState.Minimized));
        winBtns.Children.Add(MakeIconCaption("\uE922", "Maximieren", () => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized));
        winBtns.Children.Add(MakeIconCaption("\uE8BB", "Schließen", Close));

        DockPanel.SetDock(winBtns, Dock.Right);
        topBar.Children.Add(winBtns);

        Grid.SetRow(topBar, 0);
        mainGrid.Children.Add(topBar);

        // Seiteninhalt
        _pageHost.Margin = new Thickness(20, 4, 20, 8);
        Grid.SetRow(_pageHost, 1);
        mainGrid.Children.Add(_pageHost);

        // Minimalistische Statuszeile unten
        var footBorder = new Border
        {
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x14, 255, 255, 255)),
            BorderThickness = new Thickness(0, 1, 0, 0),
            Background = new SolidColorBrush(Color.FromArgb(0x66, 0x0B, 0x0C, 0x12)),
            Padding = new Thickness(20, 0, 20, 0)
        };
        _footerStatus = new TextBlock
        {
            Text = "Lade Live-Systemdaten …", FontSize = 11, Foreground = SubtleBrush,
            VerticalAlignment = VerticalAlignment.Center
        };
        footBorder.Child = _footerStatus;
        Grid.SetRow(footBorder, 2);
        mainGrid.Children.Add(footBorder);

        Grid.SetColumn(mainGrid, 1);
        root.Children.Add(mainGrid);
        Content = root;

        // Tastenkürzel im Fenster (Strg+F Suche, Entf Task beenden, F5 Aktualisieren, Esc Schließen wenn Suche leer)
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.F && (Keyboard.Modifiers & ModifierKeys.Control) != 0)
            {
                _searchBox.Focus();
                _searchBox.SelectAll();
                e.Handled = true;
            }
            else if (e.Key == Key.Escape)
            {
                if (_searchBox.Text.Length > 0) _searchBox.Clear();
                else Close();
                e.Handled = true;
            }
            else if (e.Key == Key.F5)
            {
                _ = SampleNowAsync();
                e.Handled = true;
            }
            else if (e.Key == Key.Delete && !_searchBox.IsFocused && _activeTab is "processes" or "details")
            {
                KillSelectedProcess(tree: false);
                e.Handled = true;
            }
        };

        SwitchTab("processes");

        UpdateOptions();
        _timer.Tick += async (_, _) => await SampleNowAsync();
        Loaded += async (_, _) =>
        {
            await SampleNowAsync();
            if (!_closed) _timer.Start();
        };
        Closed += (_, _) =>
        {
            _closed = true;
            _timer.Stop();
            if (!_samplingBusy) _gpu.Dispose();
        };
    }

    internal void UpdateOptions()
    {
        Topmost = Config.Current.TaskManagerAlwaysOnTop;
        UpdateTopmostVisual();
        _timer.Interval = TimeSpan.FromMilliseconds(Math.Clamp(Config.Current.TaskManagerUpdateMs, 500, 3000));
    }

    public void PlaySlideIn() => WindowSwipeEngine.AnimateWpf(this, centerOnWorkArea: false);

    void UpdateTopmostVisual()
    {
        _topmostBtn.Foreground = Topmost ? (Brush)Application.Current.Resources["AccentBrush"] : SubtleBrush;
        _topmostBtn.ToolTip = Topmost ? "Immer im Vordergrund: AN" : "Immer im Vordergrund: AUS";
    }

    static Button MakeIconCaption(string glyph, string tip, Action click)
    {
        var b = new Button
        {
            Content = glyph, ToolTip = tip, Width = 38, Height = 30, FontSize = 10,
            Style = (Style)Application.Current.FindResource("IconButton")
        };
        b.Click += (_, _) => click();
        return b;
    }

    static Button MakeMiniBtn(string text, string glyph, Action click, bool accent = false)
    {
        var b = new Button
        {
            Style = (Style)Application.Current.FindResource(accent ? "AccentButton" : "FlatButton"),
            Padding = new Thickness(11, 6, 11, 6),
            FontSize = 12,
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Children =
                {
                    new TextBlock { Text = glyph, FontFamily = (FontFamily)Application.Current.Resources["IconFont"], FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 7, 0) },
                    new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center }
                }
            }
        };
        b.Click += (_, _) => click();
        return b;
    }

    void SwitchTab(string key)
    {
        _activeTab = key;
        if (_navBtns.TryGetValue(key, out var rb) && rb.IsChecked != true) rb.IsChecked = true;
        _refreshPerfUi = null;
        _redrawPerfGraph = null;
        _refreshUsersUi = null;

        _pageHost.Content = key switch
        {
            "processes" => BuildProcessesPage(),
            "performance" => BuildPerformancePage(),
            "history" => BuildHistoryPage(),
            "startup" => BuildStartupPage(),
            "users" => BuildUsersPage(),
            "details" => BuildDetailsPage(),
            "services" => BuildServicesPage(),
            _ => BuildProcessesPage(),
        };
        ApplyFilter();
    }

    // =========================================================================
    //  TAB 1: PROZESSE (Apps + Hintergrundprozesse, Live-Totals, Sortierung)
    // =========================================================================
    FrameworkElement BuildProcessesPage()
    {
        var grid = new Grid();
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        // Minimalistische Live-Totals-Leiste oben (wie Windows Task-Manager, nur clean wie Homescreen)
        var metricsBar = new System.Windows.Controls.Primitives.UniformGrid { Columns = 4, Margin = new Thickness(0, 0, 0, 10) };
        Border MetricChip(string title, string glyph, out TextBlock valTb, string perfKey)
        {
            valTb = new TextBlock { Text = "0 %", FontSize = 20, FontWeight = FontWeights.Light, Foreground = Brushes.White };
            var b = new Border
            {
                CornerRadius = new CornerRadius(12), Padding = new Thickness(14, 10, 14, 10), Margin = new Thickness(0, 0, 8, 0),
                Background = CardBg, BorderBrush = CardBorder, BorderThickness = new Thickness(1), Cursor = Cursors.Hand,
                Child = new StackPanel
                {
                    Children =
                    {
                        new StackPanel
                        {
                            Orientation = Orientation.Horizontal,
                            Children =
                            {
                                new TextBlock { Text = glyph, FontFamily = (FontFamily)Application.Current.Resources["IconFont"], FontSize = 11.5, Foreground = SubtleBrush, Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center },
                                new TextBlock { Text = title, FontSize = 11, Foreground = SubtleBrush, VerticalAlignment = VerticalAlignment.Center }
                            }
                        },
                        valTb
                    }
                }
            };
            b.MouseLeftButtonUp += (_, _) => { _activePerfMetric = perfKey; SwitchTab("performance"); };
            return b;
        }

        metricsBar.Children.Add(MetricChip("CPU", "\uE950", out _totCpu, "cpu"));
        metricsBar.Children.Add(MetricChip("ARBEITSSPEICHER", "\uE964", out _totRam, "ram"));
        metricsBar.Children.Add(MetricChip("DATENTRÄGER", "\uEDA2", out _totDisk, "disk"));
        metricsBar.Children.Add(MetricChip("NETZWERK", "\uE701", out _totNet, "net"));
        Grid.SetRow(metricsBar, 0);
        grid.Children.Add(metricsBar);

        // Aktionsleiste
        var bar = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
        var titleLbl = new TextBlock { Text = "Prozesse", FontSize = 15, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White, VerticalAlignment = VerticalAlignment.Center };
        DockPanel.SetDock(titleLbl, Dock.Left);
        bar.Children.Add(titleLbl);

        var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var endBtn = MakeMiniBtn("Task beenden", "\uE711", () => KillSelectedProcess(tree: false), accent: true);
        endBtn.Margin = new Thickness(0, 0, 6, 0);
        var pathBtn = MakeMiniBtn("Dateipfad", "\uE8B7", OpenSelectedProcessPath);
        pathBtn.Margin = new Thickness(0, 0, 6, 0);
        var refreshBtn = MakeMiniBtn("Aktualisieren", "\uE72C", () => _ = SampleNowAsync());
        actions.Children.Add(endBtn);
        actions.Children.Add(pathBtn);
        actions.Children.Add(refreshBtn);
        DockPanel.SetDock(actions, Dock.Right);
        bar.Children.Add(actions);
        Grid.SetRow(bar, 1);
        grid.Children.Add(bar);

        // Prozessliste im Glas-Card-Rahmen
        _procList = CreateStyledListView(_processItems);
        var gv = new GridView { ColumnHeaderContainerStyle = MakeDarkHeaderStyle() };
        gv.Columns.Add(MakeNameColumn(290));
        gv.Columns.Add(MakeTextColumn("Gruppe", nameof(ProcessRowItem.GroupLabel), 120, SubtleBrush));
        gv.Columns.Add(MakeTextColumn("Status", nameof(ProcessRowItem.StatusText), 95, SubtleBrush));
        gv.Columns.Add(MakeTextColumn("CPU", nameof(ProcessRowItem.CpuDisplay), 82, Brushes.White, TextAlignment.Right));
        gv.Columns.Add(MakeTextColumn("Speicher", nameof(ProcessRowItem.MemoryDisplay), 108, Brushes.White, TextAlignment.Right));
        gv.Columns.Add(MakeTextColumn("Datenträger", nameof(ProcessRowItem.DiskDisplay), 96, SubtleBrush, TextAlignment.Right));
        gv.Columns.Add(MakeTextColumn("Threads", nameof(ProcessRowItem.Threads), 68, DimBrush, TextAlignment.Right));
        _procList.View = gv;
        _procList.ContextMenu = BuildProcessContextMenu();
        _procList.SelectionChanged += (_, _) => { if (_procList.SelectedItem is ProcessRowItem r) _selectedPid = r.Pid; };
        _procList.AddHandler(GridViewColumnHeader.ClickEvent, new RoutedEventHandler(OnProcessHeaderClick));

        var listCard = WrapInGlassCard(_procList);
        Grid.SetRow(listCard, 2);
        grid.Children.Add(listCard);
        return grid;
    }

    void OnProcessHeaderClick(object sender, RoutedEventArgs e)
    {
        if (e.OriginalSource is not GridViewColumnHeader hdr || hdr.Column?.Header is not string h) return;
        string col = h switch
        {
            "Name" => "Name",
            "Gruppe" => "Group",
            "CPU" => "Cpu",
            "Speicher" or "Arbeitsspeicher" => "Ram",
            "Datenträger" => "Disk",
            "PID" => "Pid",
            "Threads" => "Threads",
            _ => "Cpu"
        };
        if (_sortCol == col) _sortDesc = !_sortDesc;
        else { _sortCol = col; _sortDesc = col is "Cpu" or "Ram" or "Disk" or "Threads"; }
        ApplyFilter();
    }

    // =========================================================================
    //  TAB 2: LEISTUNG (CPU, RAM, Datenträger, Netzwerk, GPU mit Live-Graphen)
    // =========================================================================
    FrameworkElement BuildPerformancePage()
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(226) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var leftPanel = new StackPanel { Margin = new Thickness(0, 0, 14, 0) };
        var rightHost = new Border
        {
            CornerRadius = new CornerRadius(14), Padding = new Thickness(20, 18, 20, 18),
            Background = CardBg, BorderBrush = CardBorder, BorderThickness = new Thickness(1)
        };

        var cardMap = new Dictionary<string, (Border Card, TextBlock Sub, Canvas Mini)>();
        (string Key, string Title, string Glyph)[] perfTabs =
        [
            ("cpu",  "CPU",             "\uE950"),
            ("ram",  "Arbeitsspeicher", "\uE964"),
            ("disk", "Datenträger",     "\uEDA2"),
            ("net",  "Netzwerk",        "\uE701"),
            ("gpu",  "GPU",             "\uE7F4"),
        ];

        foreach (var (pk, pTitle, pGlyph) in perfTabs)
        {
            var sub = new TextBlock { Text = "…", FontSize = 11.5, Foreground = SubtleBrush, Margin = new Thickness(0, 2, 0, 0) };
            var mini = new Canvas { Width = 64, Height = 30, ClipToBounds = true, VerticalAlignment = VerticalAlignment.Center };
            var dp = new DockPanel();
            DockPanel.SetDock(mini, Dock.Left);
            dp.Children.Add(mini);
            dp.Children.Add(new StackPanel
            {
                Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center,
                Children =
                {
                    new TextBlock { Text = pTitle, FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White },
                    sub
                }
            });

            var c = new Border
            {
                CornerRadius = new CornerRadius(12), Padding = new Thickness(11, 9, 11, 9), Margin = new Thickness(0, 0, 0, 8),
                Cursor = Cursors.Hand, BorderThickness = new Thickness(1), Child = dp
            };
            c.MouseLeftButtonUp += (_, _) => { _activePerfMetric = pk; _refreshPerfUi?.Invoke(); };
            cardMap[pk] = (c, sub, mini);
            leftPanel.Children.Add(c);
        }

        // Rechte Detailansicht
        var detailTitle = new TextBlock { FontSize = 22, FontWeight = FontWeights.Light, Foreground = Brushes.White };
        var detailSub = new TextBlock { FontSize = 12, Foreground = SubtleBrush, Margin = new Thickness(0, 2, 0, 12), TextTrimming = TextTrimming.CharacterEllipsis };
        var bigGraphCanvas = new Canvas { Height = 230, ClipToBounds = true };
        var bigGraphFrame = new Border
        {
            CornerRadius = new CornerRadius(12), Padding = new Thickness(10),
            Background = new SolidColorBrush(Color.FromArgb(0x70, 0x07, 0x08, 0x0D)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x22, 255, 255, 255)), BorderThickness = new Thickness(1),
            Child = bigGraphCanvas
        };
        var statsGrid = new System.Windows.Controls.Primitives.UniformGrid { Columns = 3, Margin = new Thickness(0, 16, 0, 0) };
        var extraPanel = new StackPanel { Margin = new Thickness(0, 14, 0, 0) };

        var rightScroll = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = new StackPanel { Children = { detailTitle, detailSub, bigGraphFrame, statsGrid, extraPanel } }
        };
        rightHost.Child = rightScroll;

        void AddStat(string label, string value)
        {
            statsGrid.Children.Add(new StackPanel
            {
                Margin = new Thickness(0, 0, 14, 12),
                Children =
                {
                    new TextBlock { Text = label, FontSize = 11, Foreground = DimBrush },
                    new TextBlock { Text = value, FontSize = 17, FontWeight = FontWeights.Light, Foreground = Brushes.White, Margin = new Thickness(0, 2, 0, 0) }
                }
            });
        }

        void RefreshPerf()
        {
            var accent = Theme.Accent;
            foreach (var (pk, tuple) in cardMap)
            {
                bool sel = pk == _activePerfMetric;
                tuple.Card.Background = sel ? (Brush)Application.Current.Resources["AccentSoftBrush"] : CardBg;
                tuple.Card.BorderBrush = sel ? (Brush)Application.Current.Resources["AccentBrush"] : CardBorder;

                double[] data = pk switch
                {
                    "cpu" => _cpuHist,
                    "ram" => _ramHist,
                    "disk" => _diskHist,
                    "net" => _netHist,
                    _ => _gpuHist
                };
                double maxScale = pk switch
                {
                    "disk" => Math.Max(10, data.Max() * 1.25),
                    "net" => Math.Max(5, data.Max() * 1.25),
                    _ => 100
                };
                tuple.Sub.Text = pk switch
                {
                    "cpu" => $"{_cpuPct:0} % · {_cpuMhz / 1000.0:0.00} GHz",
                    "ram" => $"{_ramUsedGb:0.0} / {_ramTotalGb:0.0} GB ({_ramPct:0} %)",
                    "disk" => $"{_diskMbps:0.0} MB/s",
                    "net" => $"{_netMbps:0.0} MBit/s",
                    _ => _gpuPct.HasValue ? $"{_gpuPct:0} %" : (_gpuVramGb > 0 ? $"{_gpuVramGb:0.0} GB VRAM" : "Aktiv")
                };
                DrawSparkline(tuple.Mini, data, maxScale, accent, showGrid: false);
            }

            statsGrid.Children.Clear();
            extraPanel.Children.Clear();
            double[] activeData;
            double activeMax = 100;

            if (_activePerfMetric == "cpu")
            {
                detailTitle.Text = "CPU";
                detailSub.Text = _cpuName;
                activeData = _cpuHist;
                var up = TimeSpan.FromMilliseconds(Environment.TickCount64);
                AddStat("Auslastung", $"{_cpuPct:0} %");
                AddStat("Basisgeschwindigkeit", _cpuMhz > 0 ? $"{_cpuMhz / 1000.0:0.00} GHz" : "—");
                AddStat("Logische Prozessoren", Environment.ProcessorCount.ToString());
                AddStat("Prozesse", _procCount.ToString());
                AddStat("Threads", _threadCount.ToString());
                AddStat("Betriebszeit", $"{(int)up.TotalDays}:{up.Hours:00}:{up.Minutes:00}:{up.Seconds:00}");
            }
            else if (_activePerfMetric == "ram")
            {
                detailTitle.Text = "Arbeitsspeicher";
                detailSub.Text = $"{_ramTotalGb:0.0} GB physischer RAM";
                activeData = _ramHist;
                AddStat("In Verwendung", $"{_ramUsedGb:0.0} GB ({_ramPct:0} %)");
                AddStat("Verfügbar", $"{_ramAvailGb:0.0} GB");
                AddStat("Zugesichert", $"{_ramCommitGb:0.0} / {_ramCommitLimitGb:0.0} GB");
                AddStat("Handles", _handleCount.ToString("N0"));
                AddStat("Prozesse", _procCount.ToString());
                AddStat("Auslastung", $"{_ramPct:0.0} %");
            }
            else if (_activePerfMetric == "disk")
            {
                detailTitle.Text = "Datenträger";
                detailSub.Text = "Aktive Datenträger-I/O & Laufwerke";
                activeData = _diskHist;
                activeMax = Math.Max(20, _diskHist.Max() * 1.25);
                AddStat("Durchsatz gesamt", $"{_diskMbps:0.0} MB/s");
                AddStat("Prozesse aktiv", _procCount.ToString());
                AddStat("Aktualisierung", $"{Config.Current.TaskManagerUpdateMs} ms");

                foreach (var drv in DriveInfo.GetDrives().Where(d => d.IsReady && d.DriveType == DriveType.Fixed))
                {
                    double tot = drv.TotalSize / 1073741824.0;
                    double used = (drv.TotalSize - drv.AvailableFreeSpace) / 1073741824.0;
                    double pct = tot > 0 ? used / tot : 0;
                    extraPanel.Children.Add(MakeDriveBar($"{drv.Name.TrimEnd('\\')} ({drv.VolumeLabel})", $"{used:0.0} / {tot:0.0} GB frei: {drv.AvailableFreeSpace / 1073741824.0:0.0} GB", pct));
                }
            }
            else if (_activePerfMetric == "net")
            {
                detailTitle.Text = "Netzwerk";
                detailSub.Text = _netAdapterName;
                activeData = _netHist;
                activeMax = Math.Max(10, _netHist.Max() * 1.25);
                AddStat("Empfangen", FormatRate(_netRxKbps));
                AddStat("Senden", FormatRate(_netTxKbps));
                AddStat("Gesamt", $"{_netMbps:0.00} MBit/s");
                AddStat("IPv4-Adresse", _netIpv4);
                AddStat("Verbindungsrate", _netLinkSpeed);
                AddStat("Adapter", _netAdapterName);
            }
            else
            {
                detailTitle.Text = "GPU";
                detailSub.Text = _gpuName;
                activeData = _gpuHist;
                AddStat("Grafikkarte", _gpuName);
                AddStat("Dedizierter VRAM", _gpuVramGb > 0 ? $"{_gpuVramGb:0.0} GB" : "System");
                AddStat("Auslastung", _gpuPct.HasValue ? $"{_gpuPct:0} %" : "Systemverwaltet");
            }

            DrawSparkline(bigGraphCanvas, activeData, activeMax, accent, showGrid: true);
        }

        void RedrawBigGraph()
        {
            double[] activeData = _activePerfMetric switch
            {
                "cpu" => _cpuHist,
                "ram" => _ramHist,
                "disk" => _diskHist,
                "net" => _netHist,
                _ => _gpuHist
            };
            double activeMax = _activePerfMetric switch
            {
                "disk" => Math.Max(20, _diskHist.Max() * 1.25),
                "net" => Math.Max(10, _netHist.Max() * 1.25),
                _ => 100
            };
            DrawSparkline(bigGraphCanvas, activeData, activeMax, Theme.Accent, showGrid: true);
        }

        _refreshPerfUi = RefreshPerf;
        _redrawPerfGraph = RedrawBigGraph;
        bigGraphCanvas.SizeChanged += (_, _) => _redrawPerfGraph?.Invoke();
        RefreshPerf();

        Grid.SetColumn(leftPanel, 0);
        Grid.SetColumn(rightHost, 1);
        grid.Children.Add(leftPanel);
        grid.Children.Add(rightHost);
        return grid;
    }

    static Border MakeDriveBar(string title, string sub, double frac)
    {
        var fill = new Border
        {
            Height = 6, CornerRadius = new CornerRadius(3), HorizontalAlignment = HorizontalAlignment.Left,
            Background = (Brush)Application.Current.Resources["AccentBarBrush"],
            Width = Math.Max(8, 360 * Math.Clamp(frac, 0, 1))
        };
        var track = new Grid
        {
            Height = 6, Margin = new Thickness(0, 6, 0, 0),
            Children = { new Border { Height = 6, CornerRadius = new CornerRadius(3), Background = new SolidColorBrush(Color.FromArgb(0x22, 255, 255, 255)) }, fill }
        };
        return new Border
        {
            CornerRadius = new CornerRadius(10), Padding = new Thickness(12, 8, 12, 8), Margin = new Thickness(0, 0, 0, 8),
            Background = SurfaceBg,
            Child = new StackPanel
            {
                Children =
                {
                    new DockPanel
                    {
                        Children =
                        {
                            new TextBlock { Text = title, FontSize = 12.5, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White },
                            new TextBlock { Text = sub, FontSize = 11.5, Foreground = SubtleBrush, HorizontalAlignment = HorizontalAlignment.Right }
                        }
                    },
                    track
                }
            }
        };
    }

    static void DrawSparkline(Canvas canvas, double[] values, double maxVal, Color accent, bool showGrid)
    {
        canvas.Children.Clear();
        double w = canvas.ActualWidth > 10 ? canvas.ActualWidth : (double.IsNaN(canvas.Width) ? 540 : canvas.Width);
        double h = canvas.ActualHeight > 10 ? canvas.ActualHeight : (double.IsNaN(canvas.Height) ? 200 : canvas.Height);
        if (w < 8 || h < 8) return;

        if (showGrid)
        {
            var gridPen = new SolidColorBrush(Color.FromArgb(0x14, 255, 255, 255));
            for (int i = 1; i <= 3; i++)
            {
                double y = h * i / 4.0;
                canvas.Children.Add(new Line { X1 = 0, X2 = w, Y1 = y, Y2 = y, Stroke = gridPen, StrokeThickness = 1 });
            }
            for (int i = 1; i <= 5; i++)
            {
                double x = w * i / 6.0;
                canvas.Children.Add(new Line { X1 = x, X2 = x, Y1 = 0, Y2 = h, Stroke = gridPen, StrokeThickness = 1 });
            }
        }

        var linePts = new PointCollection();
        var areaPts = new PointCollection { new Point(0, h) };
        double step = w / Math.Max(1, values.Length - 1);
        for (int i = 0; i < values.Length; i++)
        {
            double x = i * step;
            double norm = Math.Clamp(values[i] / Math.Max(0.001, maxVal), 0, 1);
            double y = h - norm * (h - 4) - 2;
            var pt = new Point(x, y);
            linePts.Add(pt);
            areaPts.Add(pt);
        }
        areaPts.Add(new Point(w, h));

        var fillGrad = new LinearGradientBrush(
            Color.FromArgb(0x52, accent.R, accent.G, accent.B),
            Color.FromArgb(0x04, accent.R, accent.G, accent.B),
            new Point(0, 0), new Point(0, 1));

        canvas.Children.Add(new Polygon { Points = areaPts, Fill = fillGrad });
        canvas.Children.Add(new Polyline
        {
            Points = linePts,
            Stroke = new SolidColorBrush(accent),
            StrokeThickness = showGrid ? 2.0 : 1.35,
            StrokeLineJoin = PenLineJoin.Round
        });
    }

    // =========================================================================
    //  TAB 3: APP-VERLAUF
    // =========================================================================
    FrameworkElement BuildHistoryPage()
    {
        var grid = new Grid();
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var bar = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
        bar.Children.Add(new TextBlock { Text = "App-Verlauf (seit Sitzungsstart)", FontSize = 15, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White, VerticalAlignment = VerticalAlignment.Center });
        var clearBtn = MakeMiniBtn("Nutzungsverlauf löschen", "\uE74D", () => { _historyMap.Clear(); _historyItems.Clear(); });
        DockPanel.SetDock(clearBtn, Dock.Right);
        bar.Children.Add(clearBtn);
        Grid.SetRow(bar, 0);
        grid.Children.Add(bar);

        _histList = CreateStyledListView(_historyItems);
        var gv = new GridView { ColumnHeaderContainerStyle = MakeDarkHeaderStyle() };
        gv.Columns.Add(MakeTextColumn("App", nameof(AppHistoryItem.Name), 280, Brushes.White));
        gv.Columns.Add(MakeTextColumn("CPU-Zeit", nameof(AppHistoryItem.CpuTimeDisplay), 130, Brushes.White, TextAlignment.Right));
        gv.Columns.Add(MakeTextColumn("Speicher-Spitze", nameof(AppHistoryItem.PeakRamDisplay), 140, SubtleBrush, TextAlignment.Right));
        gv.Columns.Add(MakeTextColumn("Datenträger-I/O", nameof(AppHistoryItem.IoDisplay), 140, SubtleBrush, TextAlignment.Right));
        _histList.View = gv;

        var card = WrapInGlassCard(_histList);
        Grid.SetRow(card, 1);
        grid.Children.Add(card);
        return grid;
    }

    // =========================================================================
    //  TAB 4: AUTOSTART-APPS (echtes Windows StartupApproved Enable/Disable)
    // =========================================================================
    FrameworkElement BuildStartupPage()
    {
        LoadStartupApps();

        var grid = new Grid();
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var bar = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
        bar.Children.Add(new TextBlock { Text = "Autostart-Apps", FontSize = 15, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White, VerticalAlignment = VerticalAlignment.Center });

        var acts = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var enBtn = MakeMiniBtn("Aktivieren", "\uE73E", () => ToggleSelectedStartup(true), accent: true);
        enBtn.Margin = new Thickness(0, 0, 6, 0);
        var disBtn = MakeMiniBtn("Deaktivieren", "\uE711", () => ToggleSelectedStartup(false));
        disBtn.Margin = new Thickness(0, 0, 6, 0);
        var refBtn = MakeMiniBtn("Neu laden", "\uE72C", LoadStartupApps);
        acts.Children.Add(enBtn); acts.Children.Add(disBtn); acts.Children.Add(refBtn);
        DockPanel.SetDock(acts, Dock.Right);
        bar.Children.Add(acts);
        Grid.SetRow(bar, 0);
        grid.Children.Add(bar);

        _startupList = CreateStyledListView(_startupItems);
        var gv = new GridView { ColumnHeaderContainerStyle = MakeDarkHeaderStyle() };
        gv.Columns.Add(MakeTextColumn("Name", nameof(StartupAppItem.Name), 220, Brushes.White));
        gv.Columns.Add(MakeTextColumn("Status", nameof(StartupAppItem.StatusDisplay), 115, Brushes.White));
        gv.Columns.Add(MakeTextColumn("Quelle", nameof(StartupAppItem.ScopeLabel), 130, SubtleBrush));
        gv.Columns.Add(MakeTextColumn("Befehl / Pfad", nameof(StartupAppItem.Command), 360, DimBrush));
        _startupList.View = gv;

        var cm = new ContextMenu();
        var mEn = new MenuItem { Header = "Aktivieren" }; mEn.Click += (_, _) => ToggleSelectedStartup(true);
        var mDis = new MenuItem { Header = "Deaktivieren" }; mDis.Click += (_, _) => ToggleSelectedStartup(false);
        var mOpen = new MenuItem { Header = "Dateipfad öffnen" };
        mOpen.Click += (_, _) =>
        {
            if (_startupList.SelectedItem is StartupAppItem it) OpenExplorerForPath(ExtractExeFromCommand(it.Command));
        };
        cm.Items.Add(mEn); cm.Items.Add(mDis); cm.Items.Add(new Separator()); cm.Items.Add(mOpen);
        _startupList.ContextMenu = cm;

        var card = WrapInGlassCard(_startupList);
        Grid.SetRow(card, 1);
        grid.Children.Add(card);
        return grid;
    }

    // =========================================================================
    //  TAB 5: BENUTZER
    // =========================================================================
    FrameworkElement BuildUsersPage()
    {
        var wrap = new StackPanel();
        var userSummary = new TextBlock { FontSize = 13, Foreground = SubtleBrush, Margin = new Thickness(0, 4, 0, 0) };
        var userCard = new Border
        {
            CornerRadius = new CornerRadius(14), Padding = new Thickness(18, 14, 18, 14), Margin = new Thickness(0, 0, 0, 12),
            Background = CardBg, BorderBrush = CardBorder, BorderThickness = new Thickness(1),
            Child = new StackPanel
            {
                Children =
                {
                    new TextBlock { Text = $"{Environment.UserName} ({Environment.MachineName})", FontSize = 18, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White },
                    userSummary
                }
            }
        };
        wrap.Children.Add(userCard);

        var appsList = _procList = CreateStyledListView(_processItems);
        appsList.SelectionChanged += (_, _) => { if (appsList.SelectedItem is ProcessRowItem row) _selectedPid = row.Pid; };
        var gv = new GridView { ColumnHeaderContainerStyle = MakeDarkHeaderStyle() };
        gv.Columns.Add(MakeNameColumn(320));
        gv.Columns.Add(MakeTextColumn("CPU", nameof(ProcessRowItem.CpuDisplay), 90, Brushes.White, TextAlignment.Right));
        gv.Columns.Add(MakeTextColumn("Arbeitsspeicher", nameof(ProcessRowItem.MemoryDisplay), 120, Brushes.White, TextAlignment.Right));
        gv.Columns.Add(MakeTextColumn("Status", nameof(ProcessRowItem.StatusText), 100, SubtleBrush));
        appsList.View = gv;
        appsList.ContextMenu = BuildProcessContextMenu();
        appsList.Height = 460;
        wrap.Children.Add(WrapInGlassCard(appsList));

        _refreshUsersUi = () =>
        {
            userSummary.Text = $"Sitzung aktiv · {_procCount} Prozesse · CPU {_cpuPct:0} % · Arbeitsspeicher {_ramUsedGb:0.0} / {_ramTotalGb:0.0} GB";
        };
        _refreshUsersUi();
        return wrap;
    }

    // =========================================================================
    //  TAB 6: DETAILS (flache technische Prozessliste mit PID & Priorität)
    // =========================================================================
    FrameworkElement BuildDetailsPage()
    {
        var grid = new Grid();
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var bar = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
        bar.Children.Add(new TextBlock { Text = "Details", FontSize = 15, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White, VerticalAlignment = VerticalAlignment.Center });
        var acts = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var killBtn = MakeMiniBtn("Task beenden", "\uE711", () => KillSelectedProcess(tree: false), accent: true);
        killBtn.Margin = new Thickness(0, 0, 6, 0);
        var treeBtn = MakeMiniBtn("Prozessbaum beenden", "\uE74D", () => KillSelectedProcess(tree: true));
        acts.Children.Add(killBtn); acts.Children.Add(treeBtn);
        DockPanel.SetDock(acts, Dock.Right);
        bar.Children.Add(acts);
        Grid.SetRow(bar, 0);
        grid.Children.Add(bar);

        _detailList = CreateStyledListView(_detailItems);
        var gv = new GridView { ColumnHeaderContainerStyle = MakeDarkHeaderStyle() };
        gv.Columns.Add(MakeTextColumn("Name", nameof(ProcessRowItem.ExeName), 200, Brushes.White));
        gv.Columns.Add(MakeTextColumn("PID", nameof(ProcessRowItem.Pid), 72, SubtleBrush, TextAlignment.Right));
        gv.Columns.Add(MakeTextColumn("Status", nameof(ProcessRowItem.StatusText), 90, SubtleBrush));
        gv.Columns.Add(MakeTextColumn("Priorität", nameof(ProcessRowItem.PriorityLabel), 100, SubtleBrush));
        gv.Columns.Add(MakeTextColumn("CPU", nameof(ProcessRowItem.CpuDisplay), 72, Brushes.White, TextAlignment.Right));
        gv.Columns.Add(MakeTextColumn("Arbeitsspeicher", nameof(ProcessRowItem.MemoryDisplay), 110, Brushes.White, TextAlignment.Right));
        gv.Columns.Add(MakeTextColumn("Pfad", nameof(ProcessRowItem.FilePath), 240, DimBrush));
        _detailList.View = gv;
        _detailList.ContextMenu = BuildProcessContextMenu();
        _detailList.SelectionChanged += (_, _) => { if (_detailList.SelectedItem is ProcessRowItem r) _selectedPid = r.Pid; };
        _detailList.AddHandler(GridViewColumnHeader.ClickEvent, new RoutedEventHandler(OnProcessHeaderClick));

        var card = WrapInGlassCard(_detailList);
        Grid.SetRow(card, 1);
        grid.Children.Add(card);
        return grid;
    }

    // =========================================================================
    //  TAB 7: DIENSTE (Windows-Dienste per advapi32 SCM)
    // =========================================================================
    FrameworkElement BuildServicesPage()
    {
        LoadServices();

        var grid = new Grid();
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var bar = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
        bar.Children.Add(new TextBlock { Text = "Windows-Dienste", FontSize = 15, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White, VerticalAlignment = VerticalAlignment.Center });

        var acts = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var actBtn = MakeMiniBtn("Starten", "\uE768", () => _ = ControlSelectedServiceAsync("start"), accent: true);
        var startBtn = actBtn;
        startBtn.Margin = new Thickness(0, 0, 6, 0);
        var stopBtn = MakeMiniBtn("Beenden", "\uE71A", () => _ = ControlSelectedServiceAsync("stop"));
        stopBtn.Margin = new Thickness(0, 0, 6, 0);
        var restBtn = MakeMiniBtn("Neu starten", "\uE72C", () => _ = ControlSelectedServiceAsync("restart"));
        restBtn.Margin = new Thickness(0, 0, 6, 0);
        var refBtn = MakeMiniBtn("Aktualisieren", "\uE895", LoadServices);
        acts.Children.Add(startBtn); acts.Children.Add(stopBtn); acts.Children.Add(restBtn); acts.Children.Add(refBtn);
        DockPanel.SetDock(acts, Dock.Right);
        bar.Children.Add(acts);
        Grid.SetRow(bar, 0);
        grid.Children.Add(bar);

        _serviceList = CreateStyledListView(_serviceItems);
        var gv = new GridView { ColumnHeaderContainerStyle = MakeDarkHeaderStyle() };
        gv.Columns.Add(MakeTextColumn("Name", nameof(WindowsServiceItem.ServiceName), 200, Brushes.White));
        gv.Columns.Add(MakeTextColumn("PID", nameof(WindowsServiceItem.PidDisplay), 68, SubtleBrush, TextAlignment.Right));
        gv.Columns.Add(MakeTextColumn("Beschreibung", nameof(WindowsServiceItem.DisplayName), 350, SubtleBrush));
        gv.Columns.Add(MakeTextColumn("Status", nameof(WindowsServiceItem.StatusLabel), 130, Brushes.White));
        _serviceList.View = gv;

        var cm = new ContextMenu();
        var mStart = new MenuItem { Header = "Starten" }; mStart.Click += (_, _) => _ = ControlSelectedServiceAsync("start");
        var mStop = new MenuItem { Header = "Beenden" }; mStop.Click += (_, _) => _ = ControlSelectedServiceAsync("stop");
        var mRestart = new MenuItem { Header = "Neu starten" }; mRestart.Click += (_, _) => _ = ControlSelectedServiceAsync("restart");
        cm.Items.Add(mStart); cm.Items.Add(mStop); cm.Items.Add(mRestart);
        _serviceList.ContextMenu = cm;

        var card = WrapInGlassCard(_serviceList);
        Grid.SetRow(card, 1);
        grid.Children.Add(card);
        return grid;
    }

    // =========================================================================
    //  UI-Helfer für minimalistische Tabellen
    // =========================================================================
    static Border WrapInGlassCard(UIElement child) => new()
    {
        CornerRadius = new CornerRadius(14),
        Padding = new Thickness(2, 4, 2, 4),
        Background = CardBg,
        BorderBrush = CardBorder,
        BorderThickness = new Thickness(1),
        Child = child
    };

    static Style MakeDarkHeaderStyle()
    {
        var st = new Style(typeof(GridViewColumnHeader));
        st.Setters.Add(new Setter(Control.BackgroundProperty, Brushes.Transparent));
        st.Setters.Add(new Setter(Control.ForegroundProperty, SubtleBrush));
        st.Setters.Add(new Setter(Control.BorderBrushProperty, new SolidColorBrush(Color.FromArgb(0x16, 255, 255, 255))));
        st.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(0, 0, 0, 1)));
        st.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(8, 8, 8, 8)));
        st.Setters.Add(new Setter(Control.FontSizeProperty, 11.5));
        st.Setters.Add(new Setter(Control.FontWeightProperty, FontWeights.SemiBold));
        st.Setters.Add(new Setter(Control.HorizontalContentAlignmentProperty, HorizontalAlignment.Left));
        st.Setters.Add(new Setter(FrameworkElement.CursorProperty, Cursors.Hand));

        var tpl = new ControlTemplate(typeof(GridViewColumnHeader));
        var bd = new FrameworkElementFactory(typeof(Border));
        bd.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Control.BackgroundProperty));
        bd.SetValue(Border.BorderBrushProperty, new TemplateBindingExtension(Control.BorderBrushProperty));
        bd.SetValue(Border.BorderThicknessProperty, new TemplateBindingExtension(Control.BorderThicknessProperty));
        bd.SetValue(Border.PaddingProperty, new TemplateBindingExtension(Control.PaddingProperty));
        var cp = new FrameworkElementFactory(typeof(ContentPresenter));
        cp.SetValue(ContentPresenter.VerticalAlignmentProperty, VerticalAlignment.Center);
        cp.SetValue(ContentPresenter.HorizontalAlignmentProperty, new TemplateBindingExtension(Control.HorizontalContentAlignmentProperty));
        bd.AppendChild(cp);
        tpl.VisualTree = bd;
        st.Setters.Add(new Setter(Control.TemplateProperty, tpl));

        var hov = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
        hov.Setters.Add(new Setter(Control.ForegroundProperty, Brushes.White));
        hov.Setters.Add(new Setter(Control.BackgroundProperty, new SolidColorBrush(Color.FromArgb(0x12, 255, 255, 255))));
        st.Triggers.Add(hov);
        return st;
    }

    static ListView CreateStyledListView<T>(ObservableCollection<T> source)
    {
        var lv = new ListView
        {
            ItemsSource = source,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Foreground = Brushes.White,
            FontSize = 12.5,
            SelectionMode = SelectionMode.Single,
        };
        ScrollViewer.SetHorizontalScrollBarVisibility(lv, ScrollBarVisibility.Auto);
        VirtualizingPanel.SetIsVirtualizing(lv, true);
        VirtualizingPanel.SetVirtualizationMode(lv, VirtualizationMode.Recycling);

        var rowStyle = new Style(typeof(ListViewItem));
        rowStyle.Setters.Add(new Setter(Control.ForegroundProperty, Brushes.White));
        rowStyle.Setters.Add(new Setter(Control.BackgroundProperty, Brushes.Transparent));
        rowStyle.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(0)));
        rowStyle.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(6, 5, 6, 5)));
        rowStyle.Setters.Add(new Setter(Control.HorizontalContentAlignmentProperty, HorizontalAlignment.Stretch));
        var hoverTrg = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
        hoverTrg.Setters.Add(new Setter(Control.BackgroundProperty, new SolidColorBrush(Color.FromArgb(0x16, 255, 255, 255))));
        var selTrg = new Trigger { Property = ListBoxItem.IsSelectedProperty, Value = true };
        selTrg.Setters.Add(new Setter(Control.BackgroundProperty, new SolidColorBrush(Color.FromArgb(0x2E, Theme.Accent.R, Theme.Accent.G, Theme.Accent.B))));
        rowStyle.Triggers.Add(hoverTrg);
        rowStyle.Triggers.Add(selTrg);
        lv.ItemContainerStyle = rowStyle;
        return lv;
    }

    static GridViewColumn MakeNameColumn(double width)
    {
        var dt = new DataTemplate();
        var sp = new FrameworkElementFactory(typeof(StackPanel));
        sp.SetValue(StackPanel.OrientationProperty, Orientation.Horizontal);

        var img = new FrameworkElementFactory(typeof(Image));
        img.SetBinding(Image.SourceProperty, new Binding(nameof(ProcessRowItem.Icon)));
        img.SetValue(FrameworkElement.WidthProperty, 16.0);
        img.SetValue(FrameworkElement.HeightProperty, 16.0);
        img.SetValue(FrameworkElement.MarginProperty, new Thickness(0, 0, 8, 0));
        img.SetValue(RenderOptions.BitmapScalingModeProperty, BitmapScalingMode.HighQuality);
        sp.AppendChild(img);

        var tb = new FrameworkElementFactory(typeof(TextBlock));
        tb.SetBinding(TextBlock.TextProperty, new Binding(nameof(ProcessRowItem.DisplayName)));
        tb.SetValue(TextBlock.ForegroundProperty, Brushes.White);
        tb.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
        tb.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        sp.AppendChild(tb);

        dt.VisualTree = sp;
        return new GridViewColumn { Header = "Name", Width = width, CellTemplate = dt };
    }

    static GridViewColumn MakeTextColumn(string header, string bindingPath, double width, Brush fg, TextAlignment align = TextAlignment.Left)
    {
        var dt = new DataTemplate();
        var tb = new FrameworkElementFactory(typeof(TextBlock));
        tb.SetBinding(TextBlock.TextProperty, new Binding(bindingPath));
        tb.SetValue(TextBlock.ForegroundProperty, fg);
        tb.SetValue(TextBlock.TextAlignmentProperty, align);
        tb.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
        tb.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Stretch);
        dt.VisualTree = tb;
        return new GridViewColumn { Header = header, Width = width, CellTemplate = dt };
    }

    ContextMenu BuildProcessContextMenu()
    {
        var cm = new ContextMenu();
        MenuItem Item(string title, Action click) { var m = new MenuItem { Header = title }; m.Click += (_, _) => click(); return m; }
        cm.Items.Add(Item("Task beenden", () => KillSelectedProcess(tree: false)));
        cm.Items.Add(Item("Prozessbaum beenden", () => KillSelectedProcess(tree: true)));
        cm.Items.Add(new Separator());

        var prio = new MenuItem { Header = "Priorität festlegen" };
        prio.Items.Add(Item("Echtzeit", () => SetSelectedPriority(ProcessPriorityClass.RealTime)));
        prio.Items.Add(Item("Hoch", () => SetSelectedPriority(ProcessPriorityClass.High)));
        prio.Items.Add(Item("Höher als normal", () => SetSelectedPriority(ProcessPriorityClass.AboveNormal)));
        prio.Items.Add(Item("Normal", () => SetSelectedPriority(ProcessPriorityClass.Normal)));
        prio.Items.Add(Item("Niedriger als normal", () => SetSelectedPriority(ProcessPriorityClass.BelowNormal)));
        prio.Items.Add(Item("Niedrig", () => SetSelectedPriority(ProcessPriorityClass.Idle)));
        cm.Items.Add(prio);

        cm.Items.Add(new Separator());
        cm.Items.Add(Item("Dateipfad öffnen", OpenSelectedProcessPath));
        cm.Items.Add(Item("Zu Details wechseln", () => { SwitchTab("details"); SelectPidInList(_detailList, _selectedPid); }));
        cm.Items.Add(Item("Online suchen", () =>
        {
            var r = GetSelectedProcessRow();
            if (r != null) Launch.Start($"https://www.google.com/search?q={Uri.EscapeDataString(r.ExeName)}");
        }));
        return cm;
    }

    // =========================================================================
    //  Live-Datenerfassung (asynchron im Hintergrund -> UI bleibt butterweich)
    // =========================================================================
    async Task SampleNowAsync()
    {
        if (_samplingBusy || !IsLoaded || _closed || WindowState == WindowState.Minimized) return;
        _samplingBusy = true;
        try
        {
            var snap = await Task.Run(CollectSystemSnapshot);
            if (_closed || !IsLoaded) return;

            _cpuPct = snap.CpuPct;
            _ramPct = snap.RamPct;
            _ramUsedGb = snap.RamUsedGb;
            _ramTotalGb = snap.RamTotalGb;
            _ramAvailGb = snap.RamAvailGb;
            _ramCommitGb = snap.RamCommitGb;
            _ramCommitLimitGb = snap.RamCommitLimitGb;
            _diskMbps = snap.DiskMbps;
            _netRxKbps = snap.NetRxKbps;
            _netTxKbps = snap.NetTxKbps;
            _netMbps = (_netRxKbps + _netTxKbps) / 1000.0;
            _procCount = snap.ProcCount;
            _threadCount = snap.ThreadCount;
            _handleCount = snap.HandleCount;

            PushHistory(_cpuHist, _cpuPct);
            PushHistory(_ramHist, _ramPct);
            PushHistory(_diskHist, _diskMbps);
            PushHistory(_netHist, _netMbps);
            _gpuPct = snap.Gpu;
            PushHistory(_gpuHist, _gpuPct ?? 0);

            // Icons auf UI-Thread aus Cache auflösen (nur für neue App-Pfade)
            foreach (var r in snap.Rows)
            {
                if (!string.IsNullOrEmpty(r.FilePath))
                    r.Icon = GetCachedIcon(r.FilePath);
            }

            // App-Verlauf akkumulieren
            foreach (var r in snap.Rows.Where(x => x.IsApp))
            {
                if (!_historyMap.TryGetValue(r.ExeName, out var h))
                {
                    h = new AppHistoryItem { Name = r.DisplayName };
                    _historyMap[r.ExeName] = h;
                }
                h.CpuTime = TimeSpan.FromSeconds(Math.Max(h.CpuTime.TotalSeconds, r.TotalCpuSeconds));
                h.PeakRamMb = Math.Max(h.PeakRamMb, r.MemoryMb);
                h.TotalIoBytes = Math.Max(h.TotalIoBytes, r.TotalIoBytes);
            }

            _lastSnapshotRows = snap.Rows;
            UpdateProcessCollections(snap.Rows);

            if (_totCpu != null) _totCpu.Text = $"{_cpuPct:0} %";
            if (_totRam != null) _totRam.Text = $"{_ramPct:0} % · {_ramUsedGb:0.0} GB";
            if (_totDisk != null) _totDisk.Text = $"{_diskMbps:0.0} MB/s";
            if (_totNet != null) _totNet.Text = $"{_netMbps:0.0} MBit/s";

            _footerStatus.Text = $"Prozesse: {_procCount}   ·   CPU: {_cpuPct:0} %   ·   Arbeitsspeicher: {_ramUsedGb:0.0} / {_ramTotalGb:0.0} GB ({_ramPct:0} %)   ·   Datenträger: {_diskMbps:0.0} MB/s   ·   Netzwerk: {_netMbps:0.0} MBit/s";

            _refreshPerfUi?.Invoke();
            _refreshUsersUi?.Invoke();
        }
        catch (Exception ex)
        {
            Config.Log(ex);
            _footerStatus.Text = "Systemdaten nicht verfügbar. F5 versucht es erneut.";
        }
        finally { _samplingBusy = false; if (_closed) _gpu.Dispose(); }
    }

    sealed class SystemSnapshot
    {
        public double? Gpu;
        public double CpuPct, RamPct, RamUsedGb, RamTotalGb, RamAvailGb, RamCommitGb, RamCommitLimitGb;
        public double DiskMbps, NetRxKbps, NetTxKbps;
        public int ProcCount, ThreadCount, HandleCount;
        public List<ProcessRowItem> Rows = new();
    }

    SystemSnapshot CollectSystemSnapshot()
    {
        var snap = new SystemSnapshot { Gpu = _gpu.ReadGpu() };
        var now = DateTime.UtcNow;
        double dtSec = _prevPerfStamp == DateTime.MinValue ? 1.0 : Math.Clamp((now - _prevPerfStamp).TotalSeconds, 0.2, 5.0);
        _prevPerfStamp = now;

        // 1. CPU gesamt über Win32 GetSystemTimes (ultraschnell, kein PerformanceCounter-Overhead)
        if (GetSystemTimes(out ulong idle, out ulong kernel, out ulong user))
        {
            if (_prevKernel > 0)
            {
                ulong dIdle = idle - _prevIdle;
                ulong dTotal = (kernel - _prevKernel) + (user - _prevUser);
                if (dTotal > 0) snap.CpuPct = Math.Clamp((1.0 - (double)dIdle / dTotal) * 100.0, 0, 100);
            }
            _prevIdle = idle; _prevKernel = kernel; _prevUser = user;
        }

        // 2. RAM über GlobalMemoryStatusEx
        var mem = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
        if (GlobalMemoryStatusEx(ref mem))
        {
            snap.RamTotalGb = mem.ullTotalPhys / 1073741824.0;
            snap.RamAvailGb = mem.ullAvailPhys / 1073741824.0;
            snap.RamUsedGb = Math.Max(0, snap.RamTotalGb - snap.RamAvailGb);
            snap.RamPct = mem.dwMemoryLoad;
            snap.RamCommitLimitGb = mem.ullTotalPageFile / 1073741824.0;
            snap.RamCommitGb = Math.Max(0, (mem.ullTotalPageFile - mem.ullAvailPageFile) / 1073741824.0);
        }

        // 3. Netzwerk gesamt (Delta Bytes aller aktiven NICs)
        long rxTotal = 0, txTotal = 0;
        try
        {
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up || ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                var st = ni.GetIPv4Statistics();
                rxTotal += st.BytesReceived;
                txTotal += st.BytesSent;
            }
            if (_prevNetRx > 0 && rxTotal >= _prevNetRx && txTotal >= _prevNetTx)
            {
                snap.NetRxKbps = (rxTotal - _prevNetRx) * 8.0 / 1000.0 / dtSec;
                snap.NetTxKbps = (txTotal - _prevNetTx) * 8.0 / 1000.0 / dtSec;
            }
            _prevNetRx = rxTotal; _prevNetTx = txTotal;
        }
        catch { }

        // 4. Prozesse + CPU % + RAM + Disk I/O
        int cpuCores = Math.Max(1, Environment.ProcessorCount);
        long totalDiskBytes = 0;
        var seenPids = new HashSet<int>();
        var procs = Process.GetProcesses();
        snap.ProcCount = procs.Length;
        var pathBuf = new StringBuilder(1024);

        foreach (var p in procs)
        {
            try
            {
                int pid = p.Id;
                seenPids.Add(pid);
                if (pid == 0) continue;

                double memMb = p.WorkingSet64 / 1048576.0;
                int threads = p.Threads.Count;
                snap.ThreadCount += threads;
                try { snap.HandleCount += p.HandleCount; } catch { }

                bool isApp = false;
                bool hung = false;
                string title = "";
                try
                {
                    if (p.MainWindowHandle != IntPtr.Zero && !string.IsNullOrWhiteSpace(p.MainWindowTitle))
                    {
                        isApp = true;
                        title = p.MainWindowTitle.Trim();
                        hung = IsHungAppWindow(p.MainWindowHandle);
                    }
                }
                catch { }

                double cpuPct = 0;
                double totalCpuSec = 0;
                TimeSpan cpuTime = TimeSpan.Zero;
                try { cpuTime = p.TotalProcessorTime; totalCpuSec = cpuTime.TotalSeconds; } catch { }

                long ioBytes = 0;
                try
                {
                    if (GetProcessIoCounters(p.Handle, out var io))
                        ioBytes = (long)(io.ReadTransferCount + io.WriteTransferCount);
                }
                catch { }
                totalDiskBytes += ioBytes;

                double diskMbSec = 0;
                if (_prevProcSample.TryGetValue(pid, out var prev))
                {
                    double pDt = Math.Max(0.15, (now - prev.Stamp).TotalSeconds);
                    double dCpu = (cpuTime - prev.Cpu).TotalSeconds;
                    if (dCpu >= 0) cpuPct = Math.Clamp(dCpu / (pDt * cpuCores) * 100.0, 0, 100);
                    if (ioBytes >= prev.IoBytes) diskMbSec = (ioBytes - prev.IoBytes) / 1048576.0 / pDt;
                }
                _prevProcSample[pid] = (cpuTime, ioBytes, now);

                string procName = p.ProcessName;
                string filePath;
                if (_procPathCache.TryGetValue(pid, out var cachedPath) &&
                    string.Equals(cachedPath.ExeName, procName, StringComparison.OrdinalIgnoreCase))
                {
                    filePath = cachedPath.FilePath;
                }
                else
                {
                    filePath = QueryImagePath(pid, pathBuf);
                    _procPathCache[pid] = (procName, filePath);
                }

                string prioLabel = "Normal";
                try
                {
                    prioLabel = p.PriorityClass switch
                    {
                        ProcessPriorityClass.RealTime => "Echtzeit",
                        ProcessPriorityClass.High => "Hoch",
                        ProcessPriorityClass.AboveNormal => "Höher",
                        ProcessPriorityClass.BelowNormal => "Niedriger",
                        ProcessPriorityClass.Idle => "Niedrig",
                        _ => "Normal"
                    };
                }
                catch { }

                string exe = procName + ".exe";
                string disp = isApp && !string.IsNullOrWhiteSpace(title)
                    ? $"{procName} – {title}"
                    : procName;

                snap.Rows.Add(new ProcessRowItem
                {
                    Pid = pid,
                    ExeName = exe,
                    DisplayName = disp,
                    IsApp = isApp,
                    GroupLabel = isApp ? "App" : "Hintergrund",
                    StatusText = hung ? "Keine Rückmeldung" : "Wird ausgeführt",
                    CpuPercent = cpuPct,
                    TotalCpuSeconds = totalCpuSec,
                    MemoryMb = memMb,
                    DiskMbPerSec = diskMbSec,
                    TotalIoBytes = ioBytes,
                    Threads = threads,
                    PriorityLabel = prioLabel,
                    FilePath = filePath,
                });
            }
            catch { }
            finally { p.Dispose(); }
        }

        // Beendete PIDs aufräumen
        foreach (var stale in _prevProcSample.Keys.Where(id => !seenPids.Contains(id)).ToList())
        {
            _prevProcSample.Remove(stale);
            _procPathCache.Remove(stale);
        }

        if (_prevDiskBytes > 0 && totalDiskBytes >= _prevDiskBytes)
            snap.DiskMbps = Math.Clamp((totalDiskBytes - _prevDiskBytes) / 1048576.0 / dtSec, 0, 10000);
        _prevDiskBytes = totalDiskBytes;

        return snap;
    }

    void UpdateProcessCollections(List<ProcessRowItem> rows)
    {
        IEnumerable<ProcessRowItem> filtered = rows;
        if (!string.IsNullOrWhiteSpace(_searchQuery))
        {
            filtered = filtered.Where(r =>
                r.DisplayName.Contains(_searchQuery, StringComparison.OrdinalIgnoreCase) ||
                r.ExeName.Contains(_searchQuery, StringComparison.OrdinalIgnoreCase) ||
                r.Pid.ToString().Contains(_searchQuery, StringComparison.OrdinalIgnoreCase));
        }

        List<ProcessRowItem> sorted = (_sortCol, _sortDesc) switch
        {
            ("Name", true) => filtered.OrderByDescending(r => r.DisplayName, StringComparer.OrdinalIgnoreCase).ToList(),
            ("Name", false) => filtered.OrderBy(r => r.DisplayName, StringComparer.OrdinalIgnoreCase).ToList(),
            ("Group", true) => filtered.OrderByDescending(r => r.IsApp).ThenByDescending(r => r.CpuPercent).ToList(),
            ("Group", false) => filtered.OrderBy(r => r.IsApp).ThenByDescending(r => r.CpuPercent).ToList(),
            ("Ram", true) => filtered.OrderByDescending(r => r.MemoryMb).ToList(),
            ("Ram", false) => filtered.OrderBy(r => r.MemoryMb).ToList(),
            ("Disk", true) => filtered.OrderByDescending(r => r.DiskMbPerSec).ToList(),
            ("Disk", false) => filtered.OrderBy(r => r.DiskMbPerSec).ToList(),
            ("Pid", true) => filtered.OrderByDescending(r => r.Pid).ToList(),
            ("Pid", false) => filtered.OrderBy(r => r.Pid).ToList(),
            ("Threads", true) => filtered.OrderByDescending(r => r.Threads).ToList(),
            ("Threads", false) => filtered.OrderBy(r => r.Threads).ToList(),
            (_, false) => filtered.OrderBy(r => r.CpuPercent).ThenByDescending(r => r.MemoryMb).ToList(),
            _ => filtered.OrderByDescending(r => r.IsApp).ThenByDescending(r => r.CpuPercent).ThenByDescending(r => r.MemoryMb).ToList(),
        };

        if (_activeTab is "processes" or "users") SyncProcesses(_processItems, sorted, _procList);
        if (_activeTab == "details")
        {
            // Hier gibt es keine Gruppe „Apps zuerst“
            if (_sortCol == "Cpu" && _sortDesc) sorted = sorted.OrderByDescending(r => r.CpuPercent).ThenByDescending(r => r.MemoryMb).ToList();
            SyncProcesses(_detailItems, sorted, _detailList);
        }
        if (_activeTab != "history") return;

        var histSorted = _historyMap.Values
            .Where(h => string.IsNullOrWhiteSpace(_searchQuery) || h.Name.Contains(_searchQuery, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(h => h.CpuTime)
            .ToList();
        ReplaceCollection(_historyItems, histSorted, null);
    }

    /// <summary>
    /// Gleicht die Liste zeilenweise ab, statt sie jede Sekunde neu aufzubauen: Scrollposition, Auswahl und
    /// Mauszeiger-Hervorhebung bleiben erhalten, nichts flackert.
    /// </summary>
    void SyncProcesses(ObservableCollection<ProcessRowItem> target, List<ProcessRowItem> source, ListView? list)
    {
        // Unter einem offenen Kontextmenü darf die Zeile nicht wegrutschen
        if (list?.ContextMenu?.IsOpen == true) return;

        var wanted = source.Select(r => (r.Pid, r.ExeName)).ToHashSet();
        for (int i = target.Count - 1; i >= 0; i--)
            if (!wanted.Contains((target[i].Pid, target[i].ExeName))) target.RemoveAt(i);

        var known = target.ToDictionary(r => r.Pid);
        for (int i = 0; i < source.Count; i++)
        {
            var row = source[i];
            if (!known.TryGetValue(row.Pid, out var current)) { target.Insert(i, row); continue; }
            current.Update(row);
            if (!ReferenceEquals(target[i], current)) target.Move(target.IndexOf(current), i);
        }
        if (list is { SelectedItem: null }) SelectPidInList(list, _selectedPid);
    }

    void ReplaceCollection<T>(ObservableCollection<T> target, List<T> source, ListView? keepSelectionList)
    {
        int? wantedPid = _selectedPid;
        target.Clear();
        foreach (var item in source) target.Add(item);
        if (keepSelectionList != null && wantedPid.HasValue)
            SelectPidInList(keepSelectionList, wantedPid);
    }

    static void SelectPidInList(ListView? lv, int? pid)
    {
        if (lv == null || !pid.HasValue) return;
        foreach (var it in lv.Items)
        {
            if (it is ProcessRowItem r && r.Pid == pid.Value)
            {
                lv.SelectedItem = it;
                break;
            }
        }
    }

    void ApplyFilter()
    {
        if (_activeTab == "startup") ApplyStartupFilter();
        else if (_activeTab == "services") ApplyServiceFilter();
        else if (_lastSnapshotRows.Count > 0) UpdateProcessCollections(_lastSnapshotRows);
        else _ = SampleNowAsync();
    }

    // =========================================================================
    //  Prozess-Aktionen (Task beenden, Baum beenden, Priorität, Neuen Task starten)
    // =========================================================================
    ProcessRowItem? GetSelectedProcessRow()
    {
        var list = _activeTab == "details" ? _detailList : _procList;
        return list?.SelectedItem as ProcessRowItem;
    }

    void KillSelectedProcess(bool tree)
    {
        var row = GetSelectedProcessRow();
        if (row == null) return;
        if (row.Pid == Environment.ProcessId)
        {
            QuitFancyEngine();
            return;
        }
        if (CriticalProcesses.Contains(row.ExeName) &&
            MessageBox.Show(this, $"„{row.ExeName}“ gehört zu Windows. Wird der Prozess beendet, kann Windows sofort abstürzen und nicht gespeicherte Arbeit geht verloren.\n\nTrotzdem beenden?",
                "FancyEngine Task-Manager", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes)
            return;
        try
        {
            using var p = Process.GetProcessById(row.Pid);
            p.Kill(entireProcessTree: tree);
            _ = SampleNowAsync();
        }
        catch (InvalidOperationException) when (tree)
        {
            // Windows meldet das, wenn FancyEngine selbst zu diesem Baum gehört (z. B. bei explorer.exe)
            MessageBox.Show(this, $"FancyEngine gehört selbst zum Prozessbaum von „{row.ExeName}“. Beende stattdessen nur den einzelnen Task.", "FancyEngine Task-Manager", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"Prozess „{row.ExeName}“ (PID {row.Pid}) konnte nicht beendet werden:\n{ex.Message}", "Zugriff verweigert", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    static readonly HashSet<string> CriticalProcesses = new(StringComparer.OrdinalIgnoreCase)
        { "System.exe", "smss.exe", "csrss.exe", "wininit.exe", "winlogon.exe", "services.exe", "lsass.exe", "svchost.exe", "dwm.exe" };

    /// <summary>Regulär beenden statt abschießen: Taskleiste, Mauszeiger, Desktop-Symbole und Win+L werden zurückgestellt.</summary>
    void QuitFancyEngine()
    {
        if (MessageBox.Show(this, "FancyEngine wirklich beenden?\n\nWidgets, Hintergrund und das eigene Startmenü verschwinden, Taskleiste und Windows-Taste sind wieder wie bei Windows.",
                "FancyEngine beenden", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        Dispatcher.BeginInvoke(App.Current.Quit);
    }

    void SetSelectedPriority(ProcessPriorityClass prio)
    {
        var row = GetSelectedProcessRow();
        if (row == null) return;
        try
        {
            using var p = Process.GetProcessById(row.Pid);
            p.PriorityClass = prio;
            _ = SampleNowAsync();
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"Priorität konnte nicht geändert werden:\n{ex.Message}", "FancyEngine Task-Manager", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    void OpenSelectedProcessPath()
    {
        var row = GetSelectedProcessRow();
        if (row != null) OpenExplorerForPath(row.FilePath);
    }

    static void OpenExplorerForPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return;
        try { Process.Start("explorer.exe", $"/select,\"{path}\"")?.Dispose(); } catch { }
    }

    void ShowRunNewTaskDialog()
    {
        var dlg = new Window
        {
            Title = "Neuen Task ausführen",
            Width = 440, Height = 210, ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, Owner = this,
            Background = new SolidColorBrush(Color.FromRgb(0x11, 0x12, 0x1A)),
            WindowStyle = WindowStyle.ToolWindow, Foreground = Brushes.White
        };
        dlg.SourceInitialized += (_, _) => Native.UseDarkTitleBar(dlg);

        var input = new TextBox { Height = 32, FontSize = 13, VerticalContentAlignment = VerticalAlignment.Center };
        var adminCb = new CheckBox { Content = "Diesen Task mit Administratorrechten erstellen", Foreground = SubtleBrush, Margin = new Thickness(0, 10, 0, 14) };

        void RunNow()
        {
            var raw = input.Text.Trim();
            if (string.IsNullOrEmpty(raw)) return;
            try
            {
                var (file, args) = SplitCommand(raw);
                var psi = new ProcessStartInfo(file, args) { UseShellExecute = true };
                if (adminCb.IsChecked == true) psi.Verb = "runas";
                Process.Start(psi)?.Dispose();
                dlg.Close();
            }
            catch (Exception ex)
            {
                MessageBox.Show(dlg, $"Konnte nicht gestartet werden:\n{ex.Message}", "Neuen Task ausführen", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        input.KeyDown += (_, e) => { if (e.Key == Key.Enter) RunNow(); };
        var okBtn = MakeMiniBtn("Ausführen", "\uE768", RunNow, accent: true);
        var cancelBtn = MakeMiniBtn("Abbrechen", "\uE711", dlg.Close);
        cancelBtn.Margin = new Thickness(0, 0, 8, 0);

        dlg.Content = new StackPanel
        {
            Margin = new Thickness(18),
            Children =
            {
                new TextBlock { Text = "Gib den Namen eines Programms, Ordners, Dokuments oder einer Internetressource ein:", TextWrapping = TextWrapping.Wrap, FontSize = 12, Foreground = SubtleBrush, Margin = new Thickness(0, 0, 0, 10) },
                input,
                adminCb,
                new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Children = { cancelBtn, okBtn } }
            }
        };
        dlg.Loaded += (_, _) => input.Focus();
        dlg.ShowDialog();
    }

    static (string File, string Args) SplitCommand(string raw)
    {
        if (raw.StartsWith('"'))
        {
            int end = raw.IndexOf('"', 1);
            if (end > 1) return (raw[1..end], raw[(end + 1)..].Trim());
        }
        if (File.Exists(raw)) return (raw, "");
        int sp = raw.IndexOf(' ');
        return sp > 0 ? (raw[..sp], raw[(sp + 1)..].Trim()) : (raw, "");
    }

    // =========================================================================
    //  Autostart-Apps laden & umschalten (kompatibel mit Windows StartupApproved)
    // =========================================================================
    void LoadStartupApps()
    {
        var list = new List<StartupAppItem>();
        ReadRunKey(Registry.CurrentUser, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run", @"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run", "Benutzer (HKCU)", true, list);
        ReadRunKey(Registry.LocalMachine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run", @"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run", "System (HKLM)", false, list);

        try
        {
            var startupDir = Environment.GetFolderPath(Environment.SpecialFolder.Startup);
            if (Directory.Exists(startupDir))
            {
                foreach (var f in Directory.EnumerateFiles(startupDir))
                {
                    var name = System.IO.Path.GetFileName(f);
                    if (name.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)) continue;
                    bool enabled = IsStartupApprovedEnabled(Registry.CurrentUser, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\StartupFolder", name);
                    list.Add(new StartupAppItem
                    {
                        Name = System.IO.Path.GetFileNameWithoutExtension(f),
                        RegistryValueName = name,
                        Command = f,
                        ScopeLabel = "Autostart-Ordner",
                        ApprovedSubKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\StartupFolder",
                        IsCurrentUser = true,
                        IsEnabled = enabled
                    });
                }
            }
        }
        catch { }

        _allStartupApps = list;
        ApplyStartupFilter();
    }

    void ApplyStartupFilter()
    {
        _startupItems.Clear();
        foreach (var it in _allStartupApps
            .Where(x => string.IsNullOrWhiteSpace(_searchQuery) || x.Name.Contains(_searchQuery, StringComparison.OrdinalIgnoreCase) || x.Command.Contains(_searchQuery, StringComparison.OrdinalIgnoreCase))
            .OrderBy(x => x.Name))
        {
            _startupItems.Add(it);
        }
    }

    static void ReadRunKey(RegistryKey root, string runPath, string approvedPath, string scope, bool isUser, List<StartupAppItem> dst)
    {
        try
        {
            using var k = root.OpenSubKey(runPath);
            if (k == null) return;
            foreach (var name in k.GetValueNames())
            {
                var cmd = k.GetValue(name)?.ToString() ?? "";
                bool enabled = IsStartupApprovedEnabled(root, approvedPath, name);
                dst.Add(new StartupAppItem
                {
                    Name = name,
                    RegistryValueName = name,
                    Command = cmd,
                    ScopeLabel = scope,
                    ApprovedSubKey = approvedPath,
                    IsCurrentUser = isUser,
                    IsEnabled = enabled
                });
            }
        }
        catch { }
    }

    static bool IsStartupApprovedEnabled(RegistryKey root, string approvedPath, string valueName)
    {
        try
        {
            using var k = root.OpenSubKey(approvedPath);
            if (k?.GetValue(valueName) is byte[] b && b.Length > 0)
                return b[0] is 0x02 or 0x06; // Windows-Standard: 0x02/0x06 = Aktiviert, 0x03 = Deaktiviert
        }
        catch { }
        return true;
    }

    void ToggleSelectedStartup(bool enable)
    {
        if (_startupList?.SelectedItem is not StartupAppItem item) return;
        try
        {
            var data = new byte[12];
            data[0] = enable ? (byte)0x02 : (byte)0x03;
            var root = item.IsCurrentUser ? Registry.CurrentUser : Registry.LocalMachine;
            using var k = root.CreateSubKey(item.ApprovedSubKey)
                ?? throw new UnauthorizedAccessException("Registrierungsschlüssel konnte nicht geöffnet werden.");
            k.SetValue(item.RegistryValueName, data, RegistryValueKind.Binary);
            LoadStartupApps();
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"Autostart-Status konnte nicht geändert werden (für System-Einträge sind ggf. Adminrechte nötig):\n{ex.Message}", "Autostart-Apps", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    static string ExtractExeFromCommand(string cmd)
    {
        var (f, _) = SplitCommand(cmd.Trim());
        return Environment.ExpandEnvironmentVariables(f);
    }

    // =========================================================================
    //  Windows-Dienste laden & steuern (Win32 SCM + sc.exe)
    // =========================================================================
    void LoadServices()
    {
        _allServices = EnumerateWindowsServices();
        ApplyServiceFilter();
    }

    void ApplyServiceFilter()
    {
        _serviceItems.Clear();
        foreach (var s in _allServices
            .Where(x => string.IsNullOrWhiteSpace(_searchQuery) ||
                        x.ServiceName.Contains(_searchQuery, StringComparison.OrdinalIgnoreCase) ||
                        x.DisplayName.Contains(_searchQuery, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(x => x.IsRunning)
            .ThenBy(x => x.ServiceName, StringComparer.OrdinalIgnoreCase))
        {
            _serviceItems.Add(s);
        }
    }

    async Task ControlSelectedServiceAsync(string action)
    {
        if (_serviceList?.SelectedItem is not WindowsServiceItem svc) return;
        string serviceName = svc.ServiceName;
        try
        {
            string psCmd = action switch
            {
                "start" => $"Start-Service -Name '{serviceName.Replace("'", "''")}'",
                "stop" => $"Stop-Service -Name '{serviceName.Replace("'", "''")}' -Force",
                _ => $"Restart-Service -Name '{serviceName.Replace("'", "''")}' -Force"
            };
            string encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(psCmd));
            await Task.Run(() =>
            {
                var psi = new ProcessStartInfo("powershell.exe", $"-NoProfile -WindowStyle Hidden -EncodedCommand {encoded}")
                {
                    UseShellExecute = true,
                    Verb = "runas",
                    WindowStyle = ProcessWindowStyle.Hidden
                };
                using var p = Process.Start(psi);
                p?.WaitForExit(10000);
            });
            if (!_closed && IsLoaded) LoadServices();
        }
        catch { }
    }

    static List<WindowsServiceItem> EnumerateWindowsServices()
    {
        var result = new List<WindowsServiceItem>();
        IntPtr scm = OpenSCManager(null, null, 0x0001 | 0x0004 /* CONNECT | ENUMERATE_SERVICE */);
        if (scm == IntPtr.Zero) return result;
        try
        {
            uint needed = 0, count = 0, resume = 0;
            EnumServicesStatusEx(scm, 0 /* SC_ENUM_PROCESS_INFO */, 0x30 /* WIN32 */, 0x03 /* STATE_ALL */, IntPtr.Zero, 0, out needed, out count, ref resume, null);
            if (needed == 0) return result;

            IntPtr buf = Marshal.AllocHGlobal((int)needed);
            try
            {
                resume = 0;
                if (EnumServicesStatusEx(scm, 0, 0x30, 0x03, buf, needed, out _, out count, ref resume, null))
                {
                    int structSize = Marshal.SizeOf<ENUM_SERVICE_STATUS_PROCESS>();
                    for (uint i = 0; i < count; i++)
                    {
                        var st = Marshal.PtrToStructure<ENUM_SERVICE_STATUS_PROCESS>(IntPtr.Add(buf, (int)(i * structSize)));
                        bool running = st.ServiceStatusProcess.dwCurrentState == 4;
                        string status = st.ServiceStatusProcess.dwCurrentState switch
                        {
                            4 => "Wird ausgeführt",
                            1 => "Beendet",
                            2 => "Wird gestartet",
                            3 => "Wird beendet",
                            7 => "Angehalten",
                            _ => "Unbekannt"
                        };
                        result.Add(new WindowsServiceItem
                        {
                            ServiceName = st.lpServiceName ?? "",
                            DisplayName = st.lpDisplayName ?? "",
                            Pid = (int)st.ServiceStatusProcess.dwProcessId,
                            IsRunning = running,
                            StatusLabel = status
                        });
                    }
                }
            }
            finally { Marshal.FreeHGlobal(buf); }
        }
        catch { }
        finally { CloseServiceHandle(scm); }
        return result;
    }

    // =========================================================================
    //  Hardware-Info & Icon-Cache
    // =========================================================================
    void ReadStaticHardwareInfo()
    {
        try
        {
            using var k = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0");
            _cpuName = k?.GetValue("ProcessorNameString")?.ToString()?.Trim() ?? "Prozessor";
            if (k?.GetValue("~MHz") is int mhz) _cpuMhz = mhz;
        }
        catch { }

        try
        {
            using var gpuKey = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}\0000");
            _gpuName = gpuKey?.GetValue("DriverDesc")?.ToString()?.Trim() ?? "Grafikkarte";
            if (gpuKey?.GetValue("HardwareInformation.qwMemorySize") is long vram && vram > 0)
                _gpuVramGb = vram / 1073741824.0;
        }
        catch { }

        try
        {
            var activeNic = NetworkInterface.GetAllNetworkInterfaces()
                .FirstOrDefault(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback);
            if (activeNic != null)
            {
                _netAdapterName = activeNic.Description;
                _netLinkSpeed = activeNic.Speed >= 1_000_000_000
                    ? $"{activeNic.Speed / 1_000_000_000.0:0.0} GBit/s"
                    : $"{activeNic.Speed / 1_000_000.0:0} MBit/s";
                var ip = activeNic.GetIPProperties().UnicastAddresses.FirstOrDefault(a => a.Address.AddressFamily == AddressFamily.InterNetwork);
                if (ip != null) _netIpv4 = ip.Address.ToString();
            }
        }
        catch { }
    }

    ImageSource? GetCachedIcon(string exePath)
    {
        if (_iconCache.TryGetValue(exePath, out var cached)) return cached;
        try
        {
            using var ic = SD.Icon.ExtractAssociatedIcon(exePath);
            if (ic != null)
            {
                var src = System.Windows.Interop.Imaging.CreateBitmapSourceFromHIcon(ic.Handle, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                src.Freeze();
                _iconCache[exePath] = src;
                return src;
            }
        }
        catch { }
        _iconCache[exePath] = null;
        return null;
    }

    static void PushHistory(double[] arr, double val)
    {
        Array.Copy(arr, 1, arr, 0, arr.Length - 1);
        arr[^1] = val;
    }

    static string FormatRate(double kbps) => kbps >= 1000 ? $"{kbps / 1000.0:0.0} MBit/s" : $"{kbps:0} KBit/s";

    // ---- Win32 P/Invoke ----
    [StructLayout(LayoutKind.Sequential)]
    struct MEMORYSTATUSEX
    {
        public uint dwLength, dwMemoryLoad;
        public ulong ullTotalPhys, ullAvailPhys, ullTotalPageFile, ullAvailPageFile, ullTotalVirtual, ullAvailVirtual, ullAvailExtendedVirtual;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct IO_COUNTERS
    {
        public ulong ReadOperationCount, WriteOperationCount, OtherOperationCount, ReadTransferCount, WriteTransferCount, OtherTransferCount;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct SERVICE_STATUS_PROCESS
    {
        public uint dwServiceType, dwCurrentState, dwControlsAccepted, dwWin32ExitCode, dwServiceSpecificExitCode, dwCheckPoint, dwWaitHint, dwProcessId, dwServiceFlags;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct ENUM_SERVICE_STATUS_PROCESS
    {
        public string lpServiceName;
        public string lpDisplayName;
        public SERVICE_STATUS_PROCESS ServiceStatusProcess;
    }

    static string QueryImagePath(int pid, StringBuilder buf)
    {
        IntPtr h = OpenProcess(0x1000 /* PROCESS_QUERY_LIMITED_INFORMATION */, false, (uint)pid);
        if (h == IntPtr.Zero) return "";
        try
        {
            buf.Clear();
            uint cap = (uint)buf.Capacity;
            return QueryFullProcessImageName(h, 0, buf, ref cap) ? buf.ToString() : "";
        }
        catch { return ""; }
        finally { CloseHandle(h); }
    }

    [DllImport("user32.dll")] static extern bool IsHungAppWindow(IntPtr hwnd);
    [DllImport("kernel32.dll")] static extern bool GetSystemTimes(out ulong idle, out ulong kernel, out ulong user);
    [DllImport("kernel32.dll")] static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX lpBuffer);
    [DllImport("kernel32.dll")] static extern bool GetProcessIoCounters(IntPtr hProcess, out IO_COUNTERS lpIoCounters);
    [DllImport("kernel32.dll", SetLastError = true)] static extern IntPtr OpenProcess(uint access, bool inheritHandle, uint processId);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool QueryFullProcessImageName(IntPtr hProcess, uint flags, StringBuilder exeName, ref uint size);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr handle);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode)] static extern IntPtr OpenSCManager(string? machine, string? db, uint access);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode)] static extern bool EnumServicesStatusEx(IntPtr scm, int infoLevel, uint serviceType, uint serviceState, IntPtr services, uint bufSize, out uint bytesNeeded, out uint servicesReturned, ref uint resumeHandle, string? groupName);
    [DllImport("advapi32.dll")] static extern bool CloseServiceHandle(IntPtr handle);
}

// =========================================================================
//  Datenmodelle für die Task-Manager-Listen
// =========================================================================
public sealed class ProcessRowItem : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>Übernimmt die Messwerte einer neueren Aufnahme desselben Prozesses.</summary>
    public void Update(ProcessRowItem newer)
    {
        if (ReferenceEquals(this, newer)) return;
        (DisplayName, IsApp, GroupLabel, StatusText) = (newer.DisplayName, newer.IsApp, newer.GroupLabel, newer.StatusText);
        (CpuPercent, TotalCpuSeconds, MemoryMb, DiskMbPerSec) = (newer.CpuPercent, newer.TotalCpuSeconds, newer.MemoryMb, newer.DiskMbPerSec);
        (TotalIoBytes, Threads, PriorityLabel, FilePath, Icon) = (newer.TotalIoBytes, newer.Threads, newer.PriorityLabel, newer.FilePath, newer.Icon);
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
    }

    public int Pid { get; init; }
    public string ExeName { get; init; } = "";
    public string DisplayName { get; set; } = "";
    public bool IsApp { get; set; }
    public string GroupLabel { get; set; } = "";
    public string StatusText { get; set; } = "";
    public double CpuPercent { get; set; }
    public double TotalCpuSeconds { get; set; }
    public double MemoryMb { get; set; }
    public double DiskMbPerSec { get; set; }
    public long TotalIoBytes { get; set; }
    public int Threads { get; set; }
    public string PriorityLabel { get; set; } = "Normal";
    public string FilePath { get; set; } = "";
    public ImageSource? Icon { get; set; }

    public string CpuDisplay => CpuPercent < 0.05 ? "0,0 %" : $"{CpuPercent:0.0} %";
    public string MemoryDisplay => MemoryMb >= 1024 ? $"{MemoryMb / 1024.0:0.00} GB" : $"{MemoryMb:0.0} MB";
    public string DiskDisplay => DiskMbPerSec < 0.05 ? "0,0 MB/s" : $"{DiskMbPerSec:0.0} MB/s";
}

public sealed class AppHistoryItem
{
    public string Name { get; init; } = "";
    public TimeSpan CpuTime { get; set; }
    public double PeakRamMb { get; set; }
    public long TotalIoBytes { get; set; }

    public string CpuTimeDisplay => $"{(int)CpuTime.TotalHours}:{CpuTime.Minutes:00}:{CpuTime.Seconds:00}";
    public string PeakRamDisplay => PeakRamMb >= 1024 ? $"{PeakRamMb / 1024.0:0.00} GB" : $"{PeakRamMb:0.0} MB";
    public string IoDisplay => TotalIoBytes >= 1073741824 ? $"{TotalIoBytes / 1073741824.0:0.00} GB" : $"{TotalIoBytes / 1048576.0:0.0} MB";
}

public sealed class StartupAppItem
{
    public string Name { get; init; } = "";
    public string RegistryValueName { get; init; } = "";
    public string Command { get; init; } = "";
    public string ScopeLabel { get; init; } = "";
    public string ApprovedSubKey { get; init; } = "";
    public bool IsCurrentUser { get; init; }
    public bool IsEnabled { get; init; }

    public string StatusDisplay => IsEnabled ? "Aktiviert" : "Deaktiviert";
}

public sealed class WindowsServiceItem
{
    public string ServiceName { get; init; } = "";
    public string DisplayName { get; init; } = "";
    public int Pid { get; init; }
    public bool IsRunning { get; init; }
    public string StatusLabel { get; init; } = "";

    public string PidDisplay => Pid > 0 ? Pid.ToString() : "—";
}

// =========================================================================
//  Systemweiter Task-Manager-Ersatz (offizieller Windows IFEO-Registry-Key)
// =========================================================================
public static class TaskManagerSystemHook
{
    const string IfeoPath = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Image File Execution Options\taskmgr.exe";

    public static bool IsSystemReplaced()
    {
        try
        {
            using var k = Registry.LocalMachine.OpenSubKey(IfeoPath);
            var dbg = k?.GetValue("Debugger")?.ToString() ?? "";
            return dbg.Contains("FancyEngine", StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; }
    }

    /// <summary>
    /// Setzt oder entfernt den offiziellen Windows-IFEO-Eintrag (wie Process Explorer),
    /// damit selbst Taskleiste &amp; Strg+Alt+Entf → Task-Manager das FancyEngine-Design öffnen.
    /// Systemdateien werden nicht verändert und es lässt sich mit 1 Klick rückgängig machen.
    /// </summary>
    public static bool SetSystemReplaced(bool enable)
    {
        try
        {
            string exe = Environment.ProcessPath ?? "";
            if (enable && string.IsNullOrWhiteSpace(exe)) return false;

            string psCmd = enable
                ? $"New-Item -Path 'HKLM:\\{IfeoPath}' -Force | Out-Null; Set-ItemProperty -Path 'HKLM:\\{IfeoPath}' -Name 'Debugger' -Value '\"{exe.Replace("'", "''")}\" --taskmgr'"
                : $"Remove-ItemProperty -Path 'HKLM:\\{IfeoPath}' -Name 'Debugger' -ErrorAction SilentlyContinue";

            string encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(psCmd));
            var psi = new ProcessStartInfo("powershell.exe", $"-NoProfile -WindowStyle Hidden -EncodedCommand {encoded}")
            {
                UseShellExecute = true,
                Verb = "runas",
                WindowStyle = ProcessWindowStyle.Hidden
            };
            using var p = Process.Start(psi);
            p?.WaitForExit(10000);
            return IsSystemReplaced() == enable;
        }
        catch { return false; }
    }

    public static void LaunchOriginalWindowsTaskManager(Window? owner)
    {
        if (IsSystemReplaced())
        {
            // Ein Fensteraufruf darf eine systemweite Einstellung nicht dauerhaft ändern.
            const string text = "Der systemweite Ersatz ist aktiv. Um das Windows-Original zu öffnen, hebe den Ersatz unter Einstellungen → Task-Manager ausdrücklich auf.";
            if (owner == null) MessageBox.Show(text, "FancyEngine", MessageBoxButton.OK, MessageBoxImage.Information);
            else MessageBox.Show(owner, text, "FancyEngine", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        try
        {
            var path = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "taskmgr.exe");
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true })?.Dispose();
        }
        catch (Exception ex)
        {
            Config.Log(ex);
            MessageBox.Show("Der Windows Task-Manager konnte nicht gestartet werden.", "FancyEngine",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }
}
