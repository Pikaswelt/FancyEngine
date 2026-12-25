using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using SD = System.Drawing;
using WF = System.Windows.Forms;

namespace FancyEngine;

public partial class App : Application
{
    public static new App Current => (App)Application.Current;
    public static bool Exiting { get; private set; }

    /// <summary>Alle eingebauten Desktop-Widgets (7 Kern-Widgets + optionale Store-Widgets).</summary>
    public static readonly (string Key, string Name, Func<WidgetWindow> Create)[] AllBuiltInWidgetTypes =
    [
        ("label", "Text-Banner", () => new LabelWidget()),
        ("clock", "Uhr & Datum", () => new ClockWidget()),
        ("calendar", "Kalender", () => new CalendarWidget()),
        ("visualizer", "Audio-Visualizer", () => new VisualizerWidget()),
        ("media", "Spotify / Musik", () => new MediaWidget()),
        ("weather", "Wetter", () => new WeatherWidget()),
        ("system", "System-Monitor", () => new SystemWidget()),
        ("countdown", "Release-Countdown", () => new CountdownWidget()),
        ("discord", "Discord (Calls & Chats)", () => new DiscordWidget()),
        ("dock", "Dock", () => new DockWidget()),
    ];

    /// <summary>Verfügbare Desktop-Widgets: die 7 Standard-Widgets plus im Store heruntergeladene Widgets.</summary>
    public static (string Key, string Name, Func<WidgetWindow> Create)[] WidgetTypes =>
        StoreManager.GetAvailableWidgetTypes().ToArray();

    WF.NotifyIcon? _tray;
    WF.ToolStripMenuItem? _editItem;
    EventWaitHandle? _openSignal, _introSignal, _taskMgrSignal, _quitSignal;
    RegisteredWaitHandle? _openWait, _introWait, _taskMgrWait, _quitWait;
    readonly Dictionary<string, WidgetWindow> _widgets = new();
    LauncherWindow? _launcher;
    SearchWindow? _search;
    BootWindow? _boot;
    Action? _bootThen;
    volatile LockWindow? _lock;
    readonly List<Window> _blackouts = new();
    SettingsWindow? _settings;
    FancyTaskManagerWindow? _taskMgr;
    Window? _editBar;
    KeyboardHook? _kb;
    HwndSource? _msg;
    readonly DispatcherTimer _idleTimer = new() { Interval = TimeSpan.FromSeconds(15) };
    volatile bool _booting; // auch vom Hook-Thread gelesen (IsCovered)
    bool _bootPending; // Intro steht noch aus (läuft direkt nach der ersten PIN-Eingabe)
    bool _taskMgrPending; // Task-Manager nach dem Entsperren direkt öffnen (bei --taskmgr mit aktivem LockOnStart)
    bool _deferred;    // Hintergrundarbeit wartet, bis das Intro durch ist
    LoadProgress? _loading; // Ladebildschirm: das Intro mit Hintergrundbild bleibt stehen, bis der Desktop dahinter fertig ist

    public bool IsLocked => _lock != null;
    /// <summary>Sperrbildschirm oder Intro verdecken den Bildschirm.</summary>
    public bool IsCovered => _lock != null || _booting;
    /// <summary>Welcher Bereich gerade zu sehen ist und damit die Musik bestimmt.</summary>
    internal bool ModesPlaySound => _modeWindow?.PlaysSound == true;
    internal void UpdateModesSound() => _modeWindow?.UpdateSound();
    internal MusicArea CurrentMusicArea => MusicRules.Area(_lock != null, _booting, _modeWindow != null, _workStarted);
    public bool EditMode { get; private set; }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        if (e.Args.Contains("--uninstall"))
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            Install.Uninstall();
            Shutdown();
            return;
        }

        if (EngineModes.Solo != SoloTask.None)
        {
            StartSolo();
            return;
        }

        // Läuft die App schon, antwortet Program.Main – hier nur auf die Zurufe der zweiten Instanz hören.
        _openSignal = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\FancyEngine.OpenSettings");
        _introSignal = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\FancyEngine.Intro");
        _openWait = ThreadPool.RegisterWaitForSingleObject(_openSignal,
            (_, _) => Dispatcher.BeginInvoke(() => OpenSettings()), null, Timeout.Infinite, executeOnlyOnce: false);
        _introWait = ThreadPool.RegisterWaitForSingleObject(_introSignal,
            (_, _) => Dispatcher.BeginInvoke(() => PlayBoot(null)), null, Timeout.Infinite, executeOnlyOnce: false);
        _taskMgrSignal = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\FancyEngine.TaskManager");
        _taskMgrWait = ThreadPool.RegisterWaitForSingleObject(_taskMgrSignal,
            (_, _) => Dispatcher.BeginInvoke(() => OpenTaskManager(force: true)), null, Timeout.Infinite, executeOnlyOnce: false);
        _quitSignal = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\FancyEngine.Quit");
        _quitWait = ThreadPool.RegisterWaitForSingleObject(_quitSignal,
            (_, _) => Dispatcher.BeginInvoke(() => { if (!IsLocked) { Exiting = true; Shutdown(); } }), null, Timeout.Infinite, executeOnlyOnce: false);

        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        DispatcherUnhandledException += (_, ex) => { Config.Log(ex.Exception); ex.Handled = true; };

        // Config wurde bereits in Program.Main früh geladen (für RAM-Cache-Prefetch)
        if (Config.Current.Version == 0) Config.Load();
        Theme.Apply(Config.Current.Accent);
        TraceBegin();

        _kb = new KeyboardHook();
        _kb.WinKeyTapped += () =>
        {
            TaskbarShellHook.NoteStartRequest();
            Dispatcher.BeginInvoke(ToggleLauncher);
        };
        _kb.TaskManagerRequested += () => Dispatcher.BeginInvoke(() => OpenTaskManager());
        _kb.WinLTapped += () => Dispatcher.BeginInvoke(Lock);
        _kb.WinSTapped += () =>
        {
            TaskbarShellHook.NoteSearchRequest();
            Dispatcher.BeginInvoke(() => ToggleSearch());
        };
        _kb.NativeWinUsed += TaskbarShellHook.NoteNativeKey;
        TaskbarShellHook.StartButtonClicked += ToggleLauncher;
        // Ein verspätetes Shell-Ereignis ist kein zweiter Tastendruck.
        TaskbarShellHook.NativeStartOpened += () =>
        {
            if (_launcher?.IsOpen != true) ToggleLauncher();
        };
        TaskbarShellHook.NativeMenuDismissed += RestoreOpenMenu;
        TaskbarShellHook.SearchBoxClicked += rect => ToggleSearch(rect);
        CreateHotkeys();

        _idleTimer.Tick += (_, _) => CheckIdle();
        SystemEvents.PowerModeChanged += OnPowerModeChanged;

        int pv = Array.IndexOf(e.Args, "--preview");
        if (pv >= 0 && pv + 1 < e.Args.Length)
        {
            CreateTray();
            ApplySettings();
            OpenSettings();
            Preview.Run(e.Args[pv + 1], () => _widgets.Values.ToArray(), _settings!);
            return;
        }

        bool launchTaskMgr = e.Args.Contains("--taskmgr");
        _modesPending = Config.Current.StartModes.Enabled && !launchTaskMgr;
        _bootPending = Config.Current.BootAnimation && !e.Args.Contains("--no-boot") && !launchTaskMgr;
        // Allererster Start: gleich mit dem Intro begrüßen, es gibt noch keine PIN und nichts zu sperren
        bool firstRun = Config.FirstRun && !launchTaskMgr;
        // Ohne Hintergrundbild (bestehende Einstellungen) läuft das Intro wie bisher einfach durch
        if (_bootPending && BootWindow.HasBackdrop) _loading = new LoadProgress(StartupStepCount());
        if (Config.Current.LockOnStart && !firstRun)
        {
            // Zuerst sofort den Sperrbildschirm zeigen (mit oder ohne PIN), erst danach den Rest aufbauen.
            // Das Intro bzw. --taskmgr startet direkt nach dem Entsperren (OnUnlocked) und ist bis dahin schon bereit.
            _taskMgrPending = launchTaskMgr;
            TraceMark(null);
            Lock();
            TraceMark("Sperrbildschirm");
            Dispatcher.BeginInvoke(() =>
            {
                TraceMark(null); CreateTray(); TraceMark("Tray");
                WarmBoot(); TraceMark("Intro vorwärmen");
                FinishStartup(openLockSetup: !launchTaskMgr);
            }, DispatcherPriority.Background);
        }
        else if (_bootPending)
        {
            _bootPending = false;
            if (Native.UserDesktopVisible()) StartWithIntro();
            else
            {
                // Direkt nach der Anmeldung zeigt Windows noch "Willkommen": das Intro würde ungesehen ablaufen.
                // Die Zeit nutzen, um Intro und Video vorzubereiten – und genau dann starten, wenn der Desktop erscheint.
                TraceLabel("Warte auf Desktop");
                WarmBoot();
                WhenUserDesktopVisible(StartWithIntro);
            }
        }
        else
        {
            CreateTray();
            FinishStartup(openLockSetup: !launchTaskMgr);
            ShowPendingModes();
            if (launchTaskMgr) Dispatcher.BeginInvoke(() => OpenTaskManager(force: true), DispatcherPriority.Loaded);
        }
    }

    /// <summary>Nur ein einzelnes Fenster zeigen, während FancyEngine 2 den Desktop stellt.</summary>
    async void StartSolo()
    {
        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        DispatcherUnhandledException += (_, ex) => { Config.Log(ex.Exception); ex.Handled = true; };
        Theme.Apply(Config.Current.Accent);
        if (EngineModes.Solo == SoloTask.UpdateCheck)
        {
            await System.Threading.Tasks.Task.Delay(TimeSpan.FromSeconds(15));
            if (!await AutoUpdater.PromptIfNewerAsync()) { Quit(); return; }
        }
        else if (EngineModes.Solo == SoloTask.Picker) EngineModes.ShowPicker();
        else OpenTaskManager(force: true);
        if (Windows.Count == 0) { Quit(); return; }
        ShutdownMode = ShutdownMode.OnLastWindowClose;
    }

    void StartWithIntro()
    {
        TraceLabel("Intro startet");
        PlayStartupIntro(); // erstes sichtbares Bild ist das Intro
        // Tray, Widgets und Taskleiste entstehen dahinter
        Dispatcher.BeginInvoke(() => { CreateTray(); FinishStartup(); }, DispatcherPriority.Background);
    }

    /// <summary>Wartet (ohne zu blockieren), bis der Benutzer-Desktop sichtbar ist – höchstens 60 s.</summary>
    void WhenUserDesktopVisible(Action then)
    {
        var started = DateTime.UtcNow;
        var t = new DispatcherTimer(DispatcherPriority.Normal) { Interval = TimeSpan.FromMilliseconds(100) };
        t.Tick += (_, _) =>
        {
            if (Exiting) { t.Stop(); return; }
            if (!Native.UserDesktopVisible() && DateTime.UtcNow - started < TimeSpan.FromSeconds(60)) return;
            t.Stop();
            then();
        };
        t.Start();
    }

    DispatcherTimer? _hostWait;

    /// <summary>
    /// "Fest im Desktop verankern", aber Explorer ist noch nicht da (Autostart läuft vor Explorer, oder Explorer
    /// wurde neu gestartet): Widgets laufen solange als normales Fenster und werden eingehängt, sobald der Desktop steht.
    /// </summary>
    void WaitForDesktopHost()
    {
        if (_hostWait != null) return;
        var started = DateTime.UtcNow;
        _hostWait = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(250) };
        _hostWait.Tick += (_, _) =>
        {
            if (Exiting) { _hostWait!.Stop(); _hostWait = null; return; }
            if (!DesktopLayer.HostReady)
            {
                if (DateTime.UtcNow - started < TimeSpan.FromMinutes(3)) return;
                _hostWait!.Stop(); _hostWait = null; // Desktop kommt nicht – beim bisherigen Modus bleiben
                return;
            }
            _hostWait!.Stop(); _hostWait = null;
            TraceLabel("Desktop bereit – Widgets werden eingehängt");
            foreach (var w in _widgets.Values.ToList()) w.CloseByApp();
            _widgets.Clear();
            WallpaperEngine.Reset();
            ApplySettings();
        };
        _hostWait.Start();
    }

    async void FinishStartup(bool openLockSetup = true)
    {
        // Zwischen den Schritten Eingaben und Zeichnen durchlassen – am Stück meldet Windows "antwortet nicht"
        TraceMark(null);
        foreach (var step in ApplySteps())
        {
            TraceMark(step);
            _loading?.Step();
            await Dispatcher.Yield(DispatcherPriority.Background);
            if (Exiting) return;
            TraceMark(null);
        }
        if (openLockSetup && !Config.HasPin && Config.Current.LockOnStart) { /* LockScreen funktioniert auch ohne PIN */ }
        _ = Dispatcher.BeginInvoke(() =>
        {
            TraceLabel("Alles bereit");
            _loading?.Complete();
            _loading = null;
            // Läuft das Intro, wartet alles andere: das Video soll die Leitung für sich haben
            if (_booting) _deferred = true;
            else StartWork();
        }, DispatcherPriority.ApplicationIdle);
    }

    /// <summary>Was im Hintergrund nachläuft: App-Liste, Startmenü-Eintrag, Autostart, Hintergrund-Video.</summary>
    void StartWork()
    {
        TraceMark(null);
        _ = AppIndex.GetAsync();                            // App-Liste erst nach dem Start vorwärmen
        Install.EnsureRegisteredAsync();                    // Startmenü + "Installierte Apps"
        System.Threading.Tasks.Task.Run(Autostart.Upgrade); // Autostart ohne Windows-Startverzögerung
        try { System.Diagnostics.Process.GetCurrentProcess().PriorityClass = System.Diagnostics.ProcessPriorityClass.Normal; } catch { }
        TraceMark("Registrierung");
        WallpaperEngine.Apply();
        TraceMark("Hintergrund-Video");
        RgbEngine.Init();
        KeyboardRgbEngine.Init();
        FancyMcpServer.Apply();
        _workStarted = true;
        UsageTracker.Apply();
        ProfileManager.Evaluate();
        TraceMark("RGB/Profile");
        NotificationCenter.Apply();                         // eigene Benachrichtigungen
        TraceMark("Benachrichtigungen");
        PrewarmLauncher();                                  // Startmenü + Bild/Video im Hintergrund vorwärmen (0 ms Öffnen)
        TraceMark("Startmenü vorwärmen");
        PrewarmSearch();                                    // Custom Windows-Suche im Hintergrund vorwärmen (0 ms Öffnen)
        TraceMark("Suche vorwärmen");
        AutoUpdater.ScheduleAutoCheck();                    // prüft beim Start und alle 2 Minuten auf GitHub-Updates (einmaliges Popup pro Sitzung)
        MusicEngine.Update();
        EngineModes.OfferOnce(() => !IsCovered && _modeWindow == null && !_modesPending);
        if (!_booting) Native.TrimMemory();
    }

    LauncherWindow CreateLauncher()
    {
        var window = new LauncherWindow();
        window.Closed += (_, _) => { if (_launcher == window) _launcher = null; };
        return window;
    }

    SearchWindow CreateSearch()
    {
        var window = new SearchWindow();
        window.Closed += (_, _) => { if (_search == window) _search = null; };
        return window;
    }

    void PrewarmLauncher()
    {
        try
        {
            if (Config.Current.Launcher.WinKeyMode == "off" && !Config.Current.Launcher.ExtraMenuKeyEnabled) return;
            _launcher ??= CreateLauncher();
            _launcher.Prewarm();
        }
        catch (Exception ex) { Config.Log(ex); }
    }

    void PrewarmSearch()
    {
        try
        {
            if (!Config.Current.Search.Enabled) return;
            _search ??= CreateSearch();
            _search.Prewarm();
        }
        catch (Exception ex) { Config.Log(ex); }
    }

    /// <summary>Übernimmt geänderte Einstellungen sofort, ohne Neustart.</summary>
    public void ApplySettings()
    {
        TraceMark(null);
        foreach (var step in ApplySteps()) TraceMark(step);
    }

    /// <summary>Schritte in <see cref="ApplySteps"/>, die immer anfallen (alles nach Widgets und Desktop-Apps).</summary>
    const int FixedApplySteps = 12;

    /// <summary>Grobe Zahl der Startschritte für den Ladebalken; ausgelassene Schritte gleicht er am Ende aus.</summary>
    static int StartupStepCount()
    {
        var s = Config.Current;
        return FixedApplySteps + s.DesktopApps.Count + WidgetTypes.Count(w => s.Widget(w.Key).Enabled);
    }

    /// <summary>Die einzelnen Schritte von <see cref="ApplySettings"/>; beim Start liegt dazwischen jeweils eine Pause.</summary>
    IEnumerable<string> ApplySteps()
    {
        var s = Config.Current;

        // "Fest im Desktop verankern" umgeschaltet -> alle Widgets neu aufbauen
        if (_embedApplied != null && _embedApplied != s.EmbedInDesktop)
        {
            foreach (var w in _widgets.Values.ToList()) w.CloseByApp();
            _widgets.Clear();
            WallpaperEngine.Restart();
        }
        _embedApplied = s.EmbedInDesktop;
        // Verankern gewünscht, aber Explorer noch nicht bereit -> jetzt als Fenster, gleich danach eingehängt
        if (DesktopLayer.CanEmbed && !DesktopLayer.HostReady) WaitForDesktopHost();

        foreach (var widget in ApplyWidgetSteps()) yield return widget;

        // Desktop-Apps: ein Symbol-Widget pro App (nur auf Monitoren, die Desktop-Apps erlauben)
        var wanted = s.DesktopApps
            .Where(a =>
            {
                var mon = MonitorHelper.ResolveMonitor(a.MonitorId);
                return s.Monitor(mon.DeviceName, mon.IsPrimary).AllowsDesktopApps;
            })
            .ToDictionary(a => "icon:" + a.Id);
        foreach (var key in _widgets.Keys.Where(k => k.StartsWith("icon:") && !wanted.ContainsKey(k)).ToList())
        {
            _widgets[key].CloseByApp();
            _widgets.Remove(key);
        }
        foreach (var (key, app) in wanted)
        {
            if (_widgets.TryGetValue(key, out var w)) w.ApplyConfig();
            else
            {
                w = new DesktopAppWidget(app);
                _widgets[key] = w;
                w.Show();
                yield return "Desktop-App";
            }
        }
        DesktopLayer.SetHideIcons(s.HideDesktopIcons);
        DesktopLayer.EnsureHooks();
        yield return "DesktopLayer";
        // Während das Intro läuft kein zweites Video starten – das würde das Intro ausbremsen
        // (hinter dem Ladebildschirm schon: dort steht nur ein Bild, und der Desktop soll danach fertig sein)
        if (!_booting || _loading != null) WallpaperEngine.Apply();
        yield return "Wallpaper";
        TaskbarEngine.Apply();
        yield return "Taskbar";
        TaskbarHider.Apply();
        yield return "TaskbarHider";
        TitlebarEngine.Apply();
        yield return "Titlebar";
        WindowSwipeEngine.Apply();
        LinuxWindowDragEngine.Apply();
        WobblyWindowEngine.Apply();
        yield return "Fenstereffekte";
        TaskbarShellHook.Apply();
        yield return "TaskbarShellHook";

        // Win+L durch FancyEngine-Video-Sperrbildschirm ersetzen (wenn aktiviert)
        if (s.ReplaceWinLock) WinLockPolicy.SetEnabled(true, allowElevate: false);
        else WinLockPolicy.Restore();

        _kb!.WinKeyMode = s.Launcher.WinKeyMode;
        _kb.InterceptWinL = s.ReplaceWinLock && WinLockPolicy.IsEnabled;
        _kb.InterceptWinS = s.Search.Enabled && s.Search.InterceptWinS;
        _kb.ExtraMenuKeyEnabled = s.Launcher.ExtraMenuKeyEnabled;
        _kb.ExtraMenuKeyVk = s.Launcher.ExtraMenuKeyVk;
        _kb.ExtraMenuKeyCtrl = s.Launcher.ExtraMenuKeyCtrl;
        _kb.ExtraMenuKeyAlt = s.Launcher.ExtraMenuKeyAlt;
        _kb.ExtraMenuKeyShift = s.Launcher.ExtraMenuKeyShift;
        _taskMgr?.UpdateOptions();
        _kb.InterceptTaskManagerShortcut = s.TaskManagerEnabled && s.TaskManagerInterceptShortcut;
        _kb.Update();
        if (_workStarted) NotificationCenter.Apply();

        yield return "WinLock/Tastatur";
        VolumeEngine.Apply();
        yield return "Volume";
        RgbEngine.Apply();
        KeyboardRgbEngine.Apply();
        yield return "RGB";
        FancyMcpServer.Apply();
        yield return "MCP";
        CursorEngine.Apply();
        yield return "Cursor";

        if (s.AutoLockMinutes > 0) _idleTimer.Start();
        else _idleTimer.Stop();

        UpdateTrayIcon();
        _settings?.ApplyAppBackdrop();
        _launcher?.RefreshLiveCustomization();
        _search?.RefreshLiveCustomization();
        if (_workStarted) { ProfileManager.Evaluate(); UsageTracker.Apply(); }
        MusicEngine.Update();
    }

    internal void CloseWidget(string key)
    {
        if (_widgets.TryGetValue(key, out var w))
        {
            w.CloseByApp();
            _widgets.Remove(key);
        }
    }

    internal void ApplyWidgets()
    {
        foreach (var _ in ApplyWidgetSteps()) { }
    }

    IEnumerable<string> ApplyWidgetSteps()
    {
        var s = Config.Current;
        var available = WidgetTypes;
        var availableKeys = new HashSet<string>(available.Select(w => w.Key), StringComparer.OrdinalIgnoreCase);

        foreach (var key in _widgets.Keys.Where(k => !k.StartsWith("icon:", StringComparison.Ordinal) && !availableKeys.Contains(k)).ToList())
        {
            _widgets[key].CloseByApp();
            _widgets.Remove(key);
        }

        foreach (var (key, _, create) in available)
        {
            var wc = s.Widget(key);
            var mon = MonitorHelper.ResolveMonitor(wc.MonitorId);
            var prof = s.Monitor(mon.DeviceName, mon.IsPrimary);
            bool on = wc.Enabled && prof.AllowsWidgets && (EditMode ||
                (key == "dock" ? !ProfileManager.Current.HideDock : !ProfileManager.Current.PauseWidgets));
            _widgets.TryGetValue(key, out var w);
            if (on && w == null)
            {
                w = create();
                _widgets[key] = w;
                w.Show();
                yield return "Widget " + key;
            }
            else if (!on && w != null)
            {
                w.CloseByApp();
                _widgets.Remove(key);
            }
            else w?.ApplyConfig();
        }
    }

    bool? _embedApplied;
    bool _workStarted;
    DispatcherTimer? _rebuild;

    /// <summary>Ein Widget wurde von außen geschlossen (z. B. Explorer-Neustart) -> kurz warten, dann neu anlegen.</summary>
    public void WidgetLost(WidgetWindow w)
    {
        if (_widgets.TryGetValue(w.Key, out var cur) && cur == w) _widgets.Remove(w.Key);
        if (_rebuild == null)
        {
            _rebuild = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
            _rebuild.Tick += (_, _) => { _rebuild.Stop(); if (!Exiting) ApplySettings(); };
        }
        _rebuild.Stop();
        _rebuild.Start();
    }

    // ---------- Widgets anordnen ----------
    public void SetEditMode(bool on)
    {
        if (EditMode == on) return;
        EditMode = on;
        if (ProfileManager.Current.PauseWidgets || ProfileManager.Current.HideDock) ApplyWidgets();
        foreach (var w in _widgets.Values) w.UpdateEditVisual();
        if (_editItem != null) _editItem.Checked = on;
        if (on) ShowEditBar();
        else { _editBar?.Close(); _editBar = null; }
        _settings?.SyncEditMode();
    }

    public void ResetWidgetPositions() => ResetWidgetPositions(null);

    public void ResetWidgetPositions(string? monitorId)
    {
        if (string.IsNullOrWhiteSpace(monitorId))
        {
            foreach (var c in Config.Current.Widgets.Values) c.X = c.Y = null;
        }
        else
        {
            foreach (var (key, _, _) in WidgetTypes)
            {
                var c = Config.Current.Widget(key);
                if (MonitorHelper.SameMonitor(c.MonitorId, monitorId))
                    c.X = c.Y = null;
            }
            foreach (var app in Config.Current.DesktopApps)
            {
                if (MonitorHelper.SameMonitor(app.MonitorId, monitorId))
                {
                    var c = Config.Current.Widget("icon:" + app.Id);
                    c.X = c.Y = null;
                }
            }
        }
        Config.Save();
        ApplySettings();
    }

    public void ResetDesktopAppPositions() => ResetDesktopAppPositions(null);

    /// <summary>Ordnet Desktop-Apps sauber ohne Überlappung im Desktop-Raster an (optional nur für einen bestimmten Monitor).</summary>
    public void ResetDesktopAppPositions(string? monitorId)
    {
        foreach (var app in Config.Current.DesktopApps)
        {
            if (!string.IsNullOrWhiteSpace(monitorId) && !MonitorHelper.SameMonitor(app.MonitorId, monitorId))
                continue;
            var c = Config.Current.Widget("icon:" + app.Id);
            c.X = null;
            c.Y = null;
            c.Scale = 1.0;
        }
        Config.Save();
        ApplySettings();
    }

    void ShowEditBar()
    {
        var done = new Button { Content = "Fertig", Style = (Style)FindResource("AccentButton"), Padding = new Thickness(18, 6, 18, 6), Margin = new Thickness(16, 0, 0, 0) };
        done.Click += (_, _) => SetEditMode(false);
        var reset = new Button { Content = "Zurücksetzen", Style = (Style)FindResource("FlatButton"), Padding = new Thickness(14, 6, 14, 6), Margin = new Thickness(8, 0, 0, 0) };
        reset.Click += (_, _) => ResetWidgetPositions();
        var bar = new Border
        {
            CornerRadius = new CornerRadius(14),
            Background = (Brush)FindResource("GlassStrongBrush"),
            BorderBrush = (Brush)FindResource("GlassBorderBrush"),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(18, 10, 10, 10),
            Margin = new Thickness(0, 16, 0, 0),
            Child = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Children =
                {
                    new TextBlock { Text = "", FontFamily = (FontFamily)FindResource("IconFont"), Foreground = (Brush)FindResource("AccentBrush"), FontSize = 16, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) },
                    new TextBlock { Text = "Ziehen = verschieben  ·  Ecke ziehen oder Mausrad = Größe ändern", Foreground = Brushes.White, FontSize = 13, VerticalAlignment = VerticalAlignment.Center },
                    reset, done
                }
            }
        };
        _editBar = new Window
        {
            WindowStyle = WindowStyle.None, AllowsTransparency = true, Background = Brushes.Transparent,
            ShowInTaskbar = false, Topmost = true, ResizeMode = ResizeMode.NoResize,
            SizeToContent = SizeToContent.WidthAndHeight, Content = bar, ShowActivated = false
        };
        _editBar.Loaded += (_, _) =>
        {
            var wa = SystemParameters.WorkArea;
            _editBar.Left = wa.Left + (wa.Width - _editBar.ActualWidth) / 2;
            _editBar.Top = wa.Top;
        };
        _editBar.Show();
    }

    // ---------- Sperren ----------
    public void Lock()
    {
        if (_lock != null || _booting) return;
        _launcher?.HideLauncher();
        _search?.HideSearch();
        center?.Close();
        SetEditMode(false);
        if (_modeWindow != null) { _modeWindow.Close(); _modesPending = true; }

        foreach (var scr in WF.Screen.AllScreens.Where(s => !s.Primary))
        {
            var b = new BlackoutWindow(scr.Bounds);
            b.Show();
            _blackouts.Add(b);
        }

        _lock = new LockWindow();
        UsageTracker.Focus();
        _lock.Unlocked += OnUnlocked;
        _lock.Show();
        Native.ForceForeground(_lock);

        _kb!.BlockSystemKeys = true;
        _kb.Update();
        MusicEngine.Update();
    }

    /// <summary>Zeigt eine unverbindliche Vorschau des Sperrbildschirms (auch ohne PIN).</summary>
    public void PreviewLockScreen()
    {
        if (_lock != null || _booting) return;
        var w = new LockWindow(previewMode: true);
        MusicEngine.SetPreview(MusicArea.Lock);
        w.Closed += (_, _) => MusicEngine.SetPreview(MusicArea.None);
        w.Show();
        Native.ForceForeground(w);
    }

    void OnUnlocked()
    {
        _kb!.BlockSystemKeys = false;
        _kb.Update();
        Dispatcher.BeginInvoke(ProfileManager.Evaluate, DispatcherPriority.Background);
        _lock = null; // die PIN-Ebene schließt sich gleich selbst
        UsageTracker.Focus();
        bool boot = _bootPending;
        _bootPending = false;
        bool openTaskMgr = _taskMgrPending;
        _taskMgrPending = false;
        // Erst das Intro (deckt den Bildschirm ab), dann kommt der Desktop zum Vorschein – kein Flackern
        if (boot) PlayStartupIntro();
        else ShowPendingModes();
        MusicEngine.Update();
        foreach (var b in _blackouts) b.Close();
        _blackouts.Clear();
        if (openTaskMgr) Dispatcher.BeginInvoke(() => OpenTaskManager(force: true), DispatcherPriority.Loaded);
        if (boot) return;
        Dispatcher.BeginInvoke(Native.TrimMemory, DispatcherPriority.ApplicationIdle);
    }

    void CheckIdle()
    {
        var mins = Config.Current.AutoLockMinutes;
        if (mins <= 0 || IsLocked || _booting) return;
        if (DesktopLayer.ForegroundIsFullscreen()) return; // z. B. Film oder Spiel
        if (Native.IdleTime() >= TimeSpan.FromMinutes(mins)) Lock();
    }

    void OnPowerModeChanged(object? sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode == PowerModes.Resume && Config.Current.LockOnResume)
            Dispatcher.BeginInvoke(Lock);
    }

    // ---------- Start-Animation ----------

    /// <summary>Das Intro-Fenster: einmal bauen, danach immer wiederverwenden (sonst wartet man jedes Mal).</summary>
    BootWindow Boot()
    {
        if (_boot != null) return _boot;
        var w = new BootWindow();
        if (_loading != null)
        {
            w.Hold = () => _loading != null;
            w.Progress = () => _loading?.Value ?? 1;
        }
        w.Done += () =>
        {
            w.Hold = null;
            w.Progress = null;
            _booting = false;
            WallpaperEngine.Apply();               // jetzt darf das Hintergrund-Video starten
            if (_deferred) { _deferred = false; StartWork(); }
            var then = _bootThen;
            _bootThen = null;
            then?.Invoke();
            MusicEngine.Update();
        };
        _boot = w;
        return w;
    }

    /// <summary>Baut die Start-Animation im Hintergrund auf und öffnet das Video – danach kommt sie ohne Verzögerung.</summary>
    public void WarmBoot()
    {
        if (_boot != null || !Config.Current.BootAnimation) return;
        if (string.Equals(Config.Current.BootStyle, "stripe", StringComparison.OrdinalIgnoreCase)) return; // Streifen-Intro ist immer sofort bereit
        Boot().Prepare();
    }

    /// <summary>Spielt die Start-Animation sofort ab (Streifen-Logo, Wellen-Intro oder eigenes Video).</summary>
    public void PlayBoot(Action? then)
    {
        if (IsLocked || _booting) return;
        center?.Close();
        _booting = true;
        _bootThen = then;

        if (string.Equals(Config.Current.BootStyle, "stripe", StringComparison.OrdinalIgnoreCase))
        {
            var stripe = new StripeIntroWindow();
            stripe.Done += () =>
            {
                _booting = false;
                WallpaperEngine.Apply();
                if (_deferred) { _deferred = false; StartWork(); }
                var t = _bootThen;
                _bootThen = null;
                t?.Invoke();
                MusicEngine.Update();
            };
            stripe.Play();
            MusicEngine.Update();
            return;
        }

        Boot().Play();
        MusicEngine.Update();
    }

    // ---------- Messwerte (FANCYENGINE_TRACE=1 schreibt nach %APPDATA%\FancyEngine\startup.txt) ----------
    static bool Trace =>
        Environment.GetEnvironmentVariable("FANCYENGINE_TRACE") == "1" ||
        Environment.GetEnvironmentVariable("NOVASHELL_TRACE") == "1";

    static void TraceBegin()
    {
        if (!Trace) return;
        try { System.IO.File.WriteAllText(System.IO.Path.Combine(Config.Dir, "startup.txt"), $"Start {DateTime.Now:HH:mm:ss.fff} ({Native.SinceBoot():0.0} s nach Systemstart, Prozess +{Native.SinceStart():0} ms)"); } catch { }
    }

    static long _markTicks;

    /// <summary>Dauer seit der letzten Marke – zeigt, welcher Startschritt den UI-Thread aufhält.</summary>
    static void TraceMark(string? step)
    {
        if (!Trace) return;
        var now = System.Diagnostics.Stopwatch.GetTimestamp();
        if (step != null)
        {
            var ms = System.Diagnostics.Stopwatch.GetElapsedTime(_markTicks, now).TotalMilliseconds;
            if (ms >= 15) TraceLabel($"  {step} dauerte {ms:0} ms, fertig bei");
        }
        _markTicks = System.Diagnostics.Stopwatch.GetTimestamp();
    }

    static void TraceLabel(string label)
    {
        if (!Trace) return;
        try { System.IO.File.AppendAllText(System.IO.Path.Combine(Config.Dir, "startup.txt"), $"\n{label}: {Native.SinceStart():0} ms"); } catch { }
    }

    // ---------- Startmenü / Suche / Dock ----------
    public void ToggleLauncher()
    {
        if (IsLocked || _booting) return;
        _search?.HideSearch();
        _launcher ??= CreateLauncher();
        _launcherWanted = !_launcher.IsOpen;
        if (_launcherWanted) _launcher.ShowLauncher();
        else _launcher.HideLauncher();
    }

    bool _launcherWanted; // Ergebnis der letzten Umschaltung

    /// <summary>
    /// Das Windows-Menü ist kurz dazwischengekommen und wieder zu. Das eigene Menü hat dabei den Fokus verloren
    /// und sich eventuell geschlossen – den gewünschten Zustand wiederherstellen, ohne erneut umzuschalten.
    /// </summary>
    void RestoreOpenMenu()
    {
        if (IsLocked || _booting) return;
        if (_search?.IsOpen == true) Native.ForceForeground(_search);
        else if (_launcherWanted && _launcher != null)
        {
            if (_launcher.IsOpen) Native.ForceForeground(_launcher);
            else _launcher.ShowLauncher();
        }
    }

    public void OpenLauncherEditor()
    {
        if (IsLocked || _booting) return;
        _search?.HideSearch();
        _launcher ??= CreateLauncher();
        _launcher.ShowLauncherInEditMode();
    }

    internal void ToggleSearch(Native.RECT? anchor = null)
    {
        if (IsLocked || _booting) return;
        _launcherWanted = false;
        _launcher?.HideLauncher();
        _search ??= CreateSearch();
        if (_search.IsOpen) _search.HideSearch();
        else _search.ShowSearch(anchor);
    }

    public void OpenSearchCustomizer()
    {
        if (IsLocked || _booting) return;
        _launcher?.HideLauncher();
        _search ??= CreateSearch();
        _search.ShowSearch(openCustomizer: true);
    }

    public void PinToDock(string name, string target)
    {
        var items = Config.Current.DockItems;
        if (items.Any(i => string.Equals(i.Path, target, StringComparison.OrdinalIgnoreCase))) return;
        items.Add(new DockItem { Name = name, Path = target });
        Config.Save();
        ApplySettings();
        _settings?.RefreshDockPage();
    }

    public void UnpinFromDock(DockItem item)
    {
        Config.Current.DockItems.Remove(item);
        Config.Save();
        ApplySettings();
        _settings?.RefreshDockPage();
    }

    public void AddDesktopApp(string name, string path) => AddDesktopApp(name, path, null);

    public void AddDesktopApp(string name, string path, string? monitorId)
    {
        var list = Config.Current.DesktopApps;
        var existing = list.FirstOrDefault(a => string.Equals(a.Path, path, StringComparison.OrdinalIgnoreCase));
        if (existing != null)
        {
            if (!string.IsNullOrWhiteSpace(monitorId))
            {
                existing.MonitorId = monitorId;
                var wc = Config.Current.Widget("icon:" + existing.Id);
                wc.MonitorId = monitorId;
                wc.X = wc.Y = null;
                Config.Save();
                ApplySettings();
                _settings?.RefreshPage("apps");
            }
            return;
        }
        var app = new DesktopApp { Name = name, Path = path, MonitorId = monitorId };
        list.Add(app);
        if (!string.IsNullOrWhiteSpace(monitorId))
            Config.Current.Widget("icon:" + app.Id).MonitorId = monitorId;
        Config.Save();
        ApplySettings();
        _settings?.RefreshPage("apps");
    }

    public void RemoveDesktopApp(DesktopApp app)
    {
        Config.Current.DesktopApps.Remove(app);
        Config.Current.Widgets.Remove("icon:" + app.Id);
        Config.Save();
        ApplySettings();
        _settings?.RefreshPage("apps");
    }

    /// <summary>Übernimmt alle Symbole aus dem Windows-Desktopordner als Widgets.</summary>
    public int ImportDesktopIcons()
    {
        var list = Config.Current.DesktopApps;
        int added = 0;
        foreach (var a in ShellSettings.DesktopFolderItems())
        {
            if (list.Any(x => string.Equals(x.Path, a.Path, StringComparison.OrdinalIgnoreCase))) continue;
            list.Add(a);
            added++;
        }
        Config.Save();
        ApplySettings();
        _settings?.RefreshPage("apps");
        return added;
    }

    public void OpenSettings(string? page = null)
    {
        if (IsLocked) return;
        bool wasMinimized = false;
        if (_settings == null)
        {
            _settings = new SettingsWindow();
            _settings.Closed += (_, _) => { _settings = null; Dispatcher.BeginInvoke(Native.TrimMemory, DispatcherPriority.ApplicationIdle); };
            _settings.Show();
        }
        else if (_settings.WindowState == WindowState.Minimized)
        {
            _settings.WindowState = WindowState.Normal;
            wasMinimized = true;
        }
        if (page != null) _settings.ShowPage(page);
        if (wasMinimized) _settings.PlaySlideIn(centerOnWorkArea: false);
        Native.ForceForeground(_settings);
    }

    public void OpenTaskManager(bool force = false)
    {
        if (Exiting) return;
        if (IsLocked) { _taskMgrPending = true; return; }
        _launcher?.HideLauncher();
        if (!ShellActions.UseCustomTaskManager(Config.Current.TaskManagerEnabled, force))
        {
            TaskManagerSystemHook.LaunchOriginalWindowsTaskManager(_settings);
            return;
        }

        try
        {
            _search?.HideSearch();
            center?.Close();
            if (_taskMgr == null)
            {
                var window = new FancyTaskManagerWindow();
                window.Closed += (_, _) => { if (_taskMgr == window) _taskMgr = null; };
                _taskMgr = window;
            }
            if (!_taskMgr.IsVisible) _taskMgr.Show();
            if (_taskMgr.WindowState == WindowState.Minimized) _taskMgr.WindowState = WindowState.Normal;
            Native.ForceForeground(_taskMgr);
        }
        catch (Exception ex)
        {
            Config.Log(ex);
            var failed = _taskMgr;
            _taskMgr = null;
            try { failed?.Close(); } catch { }
            string error = $"Der FancyEngine Task-Manager konnte nicht geöffnet werden.\n{ex.Message}";
            if (TaskManagerSystemHook.IsSystemReplaced())
                MessageBox.Show(error, "FancyEngine", MessageBoxButton.OK, MessageBoxImage.Warning);
            else if (MessageBox.Show(error + "\n\nStattdessen den Windows Task-Manager öffnen?", "FancyEngine",
                         MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes)
                TaskManagerSystemHook.LaunchOriginalWindowsTaskManager(_settings);
        }
    }

    // ---------- Hotkeys (Strg+Alt+L sperren, Strg+Alt+Leertaste Startmenü) ----------
    void CreateHotkeys()
    {
        var p = new HwndSourceParameters("FancyEngineHotkeys") { Width = 0, Height = 0, WindowStyle = 0, ParentWindow = new IntPtr(-3) };
        _msg = new HwndSource(p);
        _msg.AddHook((IntPtr h, int msg, IntPtr w, IntPtr l, ref bool handled) =>
        {
            if (msg == Native.WM_HOTKEY)
            {
                if ((int)w == 1) Lock();
                else if ((int)w == 2) ToggleLauncher();
                else if ((int)w == 3) ToggleControlCenter();
                handled = true;
            }
            return IntPtr.Zero;
        });
        const uint mods = Native.MOD_CONTROL | Native.MOD_ALT | Native.MOD_NOREPEAT;
        Native.RegisterHotKey(_msg.Handle, 1, mods, 0x4C /* L */);
        centerShortcut = Native.RegisterHotKey(_msg.Handle, 3, mods, 0x4B /* K */);
        Native.RegisterHotKey(_msg.Handle, 2, mods, 0x20 /* Leertaste */);
    }

    // ---------- Tray ----------
    bool centerShortcut;
    void CreateTray()
    {
        var menu = new WF.ContextMenuStrip();
        menu.Items.Add(centerShortcut ? "Kontrollzentrum   (Strg+Alt+K)" : "Kontrollzentrum", null, (_, _) => ToggleControlCenter());
        menu.Items.Add("Einstellungen", null, (_, _) => OpenSettings());
        menu.Items.Add("Task-Manager öffnen", null, (_, _) => OpenTaskManager());
        menu.Items.Add("PC-Beleuchtung (RGB)", null, (_, _) => OpenSettings(page: "rgb"));
        menu.Items.Add("Tastatur-RGB", null, (_, _) => OpenSettings(page: "keyboard"));
        menu.Items.Add("Lautstärke & Sound-Booster", null, (_, _) => OpenSettings(page: "volume"));
        _editItem = new WF.ToolStripMenuItem("Widgets anordnen", null, (_, _) => SetEditMode(!EditMode));
        menu.Items.Add(_editItem);
        menu.Items.Add("Startmenü öffnen   (Strg+Alt+Leertaste)", null, (_, _) => ToggleLauncher());
        menu.Items.Add("Windows-Suche öffnen   (Win+S)", null, (_, _) => ToggleSearch());
        menu.Items.Add("Startmenü anpassen …", null, (_, _) => OpenSettings(page: "startmenu"));
        menu.Items.Add("Windows-Suche anpassen …", null, (_, _) => OpenSettings(page: "search"));
        menu.Items.Add("Jetzt sperren   (Strg+Alt+L)", null, (_, _) => Lock());
        menu.Items.Add("Start-Intro abspielen", null, (_, _) => PlayBoot(null));
        menu.Items.Add(new WF.ToolStripSeparator());
        if (EngineModes.Available)
        {
            menu.Items.Add(new WF.ToolStripMenuItem("Modus: Standard") { Checked = true });
            menu.Items.Add("Modus: Performance (Beta)", null, (_, _) => EngineModes.Switch(EngineModeRules.Performance));
            menu.Items.Add("Modi vergleichen …", null, (_, _) => EngineModes.ShowPicker());
            menu.Items.Add(new WF.ToolStripSeparator());
        }
        menu.Items.Add("Beenden", null, (_, _) => Quit());
        menu.Opening += (_, e) => e.Cancel = IsLocked;

        _tray = new WF.NotifyIcon { Text = "FancyEngine", ContextMenuStrip = menu, Visible = true };
        _tray.DoubleClick += (_, _) => OpenSettings();
    }

    Color? _lastTrayAccent;

    void UpdateTrayIcon()
    {
        if (_tray == null) return;
        var c = Theme.Accent;
        if (_lastTrayAccent == c && _tray.Icon != null) return;
        _lastTrayAccent = c;
        using var bmp = new SD.Bitmap(32, 32);
        using (var g = SD.Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SD.Drawing2D.SmoothingMode.AntiAlias;
            g.TextRenderingHint = SD.Text.TextRenderingHint.AntiAliasGridFit;
            using var brush = new SD.SolidBrush(SD.Color.FromArgb(c.R, c.G, c.B));
            g.FillEllipse(brush, 1, 1, 30, 30);
            using var font = new SD.Font("Segoe UI", 17, SD.FontStyle.Bold, SD.GraphicsUnit.Pixel);
            using var fmt = new SD.StringFormat { Alignment = SD.StringAlignment.Center, LineAlignment = SD.StringAlignment.Center };
            g.DrawString("F", font, SD.Brushes.White, new SD.RectangleF(0, 1, 32, 32), fmt);
        }
        IntPtr h = bmp.GetHicon();
        var old = _tray.Icon;
        using var tmpIcon = SD.Icon.FromHandle(h);
        _tray.Icon = (SD.Icon)tmpIcon.Clone();
        Native.DestroyIcon(h);
        old?.Dispose();
    }

    public void Quit()
    {
        if (IsLocked) return;
        Exiting = true;
        Shutdown();
    }

    protected override void OnSessionEnding(SessionEndingCancelEventArgs e)
    {
        Exiting = true;
        base.OnSessionEnding(e);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        Exiting = true;
        if (EngineModes.Solo != SoloTask.None) { base.OnExit(e); return; } // der Desktop gehört FancyEngine 2
        _idleTimer.Stop();
        _hostWait?.Stop();
        _rebuild?.Stop();
        UsageTracker.Stop();
        ProfileManager.Stop();
        AutoUpdater.Stop();
        SystemEvents.PowerModeChanged -= OnPowerModeChanged;
        MusicEngine.Shutdown();
        AudioMonitor.Instance.Stop();
        VolumeEngine.Shutdown();
        RgbEngine.Shutdown();
        KeyboardRgbEngine.Shutdown();
        AiEasySetup.StopRunningAgent();
        FancyMcpServer.Shutdown();
        CursorEngine.Shutdown();
        NotificationCenter.Stop();
        TaskbarHider.Stop();          // Taskleiste wieder einblenden
        TitlebarEngine.Stop();        // Titelleisten wieder normal
        WindowSwipeEngine.Stop();     // Fenster-Animationen lösen
        LinuxWindowDragEngine.Stop(); // Alt+Ziehen-Hook lösen
        WobblyWindowEngine.Stop();    // Wobbly Windows sauber beenden & Fenster wiederherstellen
        TaskbarShellHook.Stop();      // Taskleisten-Start/Suche-Hook lösen
        WinLockPolicy.Restore();      // Normales Win+L wiederherstellen
        TaskbarEngine.Stop();         // Taskleiste wieder normal
        MonitorHelper.CloseIdentifyOverlays();
        WallpaperEngine.Shutdown();
        DesktopLayer.RestoreIcons(); // Windows-Symbole wieder einblenden
        DesktopLayer.Shutdown();
        try { _taskMgr?.Close(); } catch { }
        try { _settings?.Close(); } catch { }
        try { _editBar?.Close(); } catch { }
        try { _boot?.Close(); } catch { }
        try { _launcher?.Close(); } catch { }
        try { _search?.Close(); } catch { }
        foreach (var b in _blackouts.ToList()) { try { b.Close(); } catch { } }
        _blackouts.Clear();
        _kb?.Dispose();
        try { _openWait?.Unregister(_openSignal); _openSignal?.Dispose(); } catch { }
        try { _introWait?.Unregister(_introSignal); _introSignal?.Dispose(); } catch { }
        try { _taskMgrWait?.Unregister(_taskMgrSignal); _taskMgrSignal?.Dispose(); } catch { }
        try { _quitWait?.Unregister(_quitSignal); _quitSignal?.Dispose(); } catch { }
        if (_msg != null)
        {
            Native.UnregisterHotKey(_msg.Handle, 1);
            Native.UnregisterHotKey(_msg.Handle, 2);
            if (centerShortcut) Native.UnregisterHotKey(_msg.Handle, 3);
            _msg.Dispose();
        }
        if (_tray != null) { _tray.Visible = false; _tray.Dispose(); }
        base.OnExit(e);
    }
}
