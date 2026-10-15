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

    /// <summary>Alle Desktop-Widgets: Schlüssel, Anzeigename, Erzeugung.</summary>
    public static readonly (string Key, string Name, Func<WidgetWindow> Create)[] WidgetTypes =
    [
        ("label", "Label oben links", () => new LabelWidget()),
        ("clock", "Uhr & Datum", () => new ClockWidget()),
        ("calendar", "Kalender", () => new CalendarWidget()),
        ("visualizer", "Audio-Welle", () => new VisualizerWidget()),
        ("media", "Spotify / Musik", () => new MediaWidget()),
        ("weather", "Wetter", () => new WeatherWidget()),
        ("system", "System", () => new SystemWidget()),
        ("dock", "Dock", () => new DockWidget()),
    ];

    Mutex? _mutex;
    bool _ownsMutex;
    WF.NotifyIcon? _tray;
    WF.ToolStripMenuItem? _editItem;
    readonly Dictionary<string, WidgetWindow> _widgets = new();
    LauncherWindow? _launcher;
    LockWindow? _lock;
    readonly List<Window> _blackouts = new();
    SettingsWindow? _settings;
    Window? _editBar;
    KeyboardHook? _kb;
    HwndSource? _msg;
    readonly DispatcherTimer _idleTimer = new() { Interval = TimeSpan.FromSeconds(15) };
    bool _booting;
    bool _bootPending; // Intro steht noch aus (läuft direkt nach der ersten PIN-Eingabe)

    public bool IsLocked => _lock != null;
    /// <summary>Sperrbildschirm oder Intro verdecken den Bildschirm.</summary>
    public bool IsCovered => _lock != null || _booting;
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

        _mutex = new Mutex(true, @"Local\FancyEngine.SingleInstance", out _ownsMutex);
        var openSignal = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\FancyEngine.OpenSettings");
        if (!_ownsMutex)
        {
            // Läuft schon -> dort die Einstellungen öffnen
            openSignal.Set();
            Shutdown();
            return;
        }
        ThreadPool.RegisterWaitForSingleObject(openSignal,
            (_, _) => Dispatcher.BeginInvoke(() => OpenSettings()), null, Timeout.Infinite, executeOnlyOnce: false);
        var quitSignal = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\FancyEngine.Quit");
        ThreadPool.RegisterWaitForSingleObject(quitSignal,
            (_, _) => Dispatcher.BeginInvoke(() => { if (!IsLocked) { Exiting = true; Shutdown(); } }), null, Timeout.Infinite, executeOnlyOnce: false);

        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        DispatcherUnhandledException += (_, ex) => { Config.Log(ex.Exception); ex.Handled = true; };

        Config.Load();
        Theme.Apply(Config.Current.Accent);

        _kb = new KeyboardHook();
        _kb.WinKeyTapped += () => Dispatcher.BeginInvoke(ToggleLauncher);
        CreateHotkeys();
        CreateTray();

        _idleTimer.Tick += (_, _) => CheckIdle();
        SystemEvents.PowerModeChanged += OnPowerModeChanged;

        int pv = Array.IndexOf(e.Args, "--preview");
        if (pv >= 0 && pv + 1 < e.Args.Length)
        {
            ApplySettings();
            OpenSettings();
            Preview.Run(e.Args[pv + 1], () => _widgets.Values.ToArray(), _settings!);
            return;
        }

        _bootPending = Config.Current.BootAnimation && !e.Args.Contains("--no-boot");
        if (Config.Current.LockOnStart && Config.HasPin)
        {
            // Zuerst sofort die PIN-Abfrage, erst danach den Rest aufbauen.
            // Das Intro startet direkt nach der PIN (OnUnlocked).
            Lock();
            Dispatcher.BeginInvoke(FinishStartup, DispatcherPriority.Background);
        }
        else if (_bootPending)
        {
            _bootPending = false;
            PlayBoot(null);
            // Alles hinter dem Intro aufbauen (Taskleiste wird unsichtbar ausgeblendet)
            Dispatcher.BeginInvoke(FinishStartup, DispatcherPriority.Background);
        }
        else FinishStartup();
    }

    void FinishStartup()
    {
        ApplySettings();
        if (!Config.HasPin && Config.Current.LockOnStart) OpenSettings(page: "lock");
        Dispatcher.BeginInvoke(() =>
        {
            if (Environment.GetEnvironmentVariable("FANCYENGINE_TRACE") == "1" || Environment.GetEnvironmentVariable("NOVASHELL_TRACE") == "1")
                System.IO.File.WriteAllText(System.IO.Path.Combine(Config.Dir, "startup.txt"),
                    $"{(DateTime.Now - System.Diagnostics.Process.GetCurrentProcess().StartTime).TotalMilliseconds:0} ms");
            _ = AppIndex.GetAsync(); // App-Liste erst nach dem Start vorwärmen
            Install.EnsureRegistered(); // Startmenü + "Installierte Apps"
            System.Threading.Tasks.Task.Run(Autostart.Upgrade); // Autostart ohne Windows-Startverzögerung
            Native.TrimMemory();
        }, DispatcherPriority.ApplicationIdle);
    }

    /// <summary>Übernimmt geänderte Einstellungen sofort, ohne Neustart.</summary>
    public void ApplySettings()
    {
        var s = Config.Current;
        foreach (var (key, _, create) in WidgetTypes)
        {
            bool on = s.Widget(key).Enabled;
            _widgets.TryGetValue(key, out var w);
            if (on && w == null)
            {
                w = create();
                _widgets[key] = w;
                w.Show();
            }
            else if (!on && w != null)
            {
                w.Close();
                _widgets.Remove(key);
            }
            else w?.ApplyConfig();
        }

        // Desktop-Apps: ein Symbol-Widget pro App
        var wanted = s.DesktopApps.ToDictionary(a => "icon:" + a.Id);
        foreach (var key in _widgets.Keys.Where(k => k.StartsWith("icon:") && !wanted.ContainsKey(k)).ToList())
        {
            _widgets[key].Close();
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
            }
        }
        DesktopLayer.SetHideIcons(s.HideDesktopIcons);
        DesktopLayer.EnsureHooks();
        WallpaperEngine.Apply();
        TaskbarEngine.Apply();
        TaskbarHider.Apply();
        TitlebarEngine.Apply();

        _kb!.WinOpensLauncher = s.WinKeyOpensLauncher;
        _kb.Update();

        if (s.AutoLockMinutes > 0 && Config.HasPin) _idleTimer.Start();
        else _idleTimer.Stop();

        UpdateTrayIcon();
    }

    // ---------- Widgets anordnen ----------
    public void SetEditMode(bool on)
    {
        if (EditMode == on) return;
        EditMode = on;
        foreach (var w in _widgets.Values) w.UpdateEditVisual();
        if (_editItem != null) _editItem.Checked = on;
        if (on) ShowEditBar();
        else { _editBar?.Close(); _editBar = null; }
        _settings?.SyncEditMode();
    }

    public void ResetWidgetPositions()
    {
        foreach (var c in Config.Current.Widgets.Values) c.X = c.Y = null;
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
        if (_lock != null || _booting || !Config.HasPin) return;
        _launcher?.Hide();
        SetEditMode(false);

        foreach (var scr in WF.Screen.AllScreens.Where(s => !s.Primary))
        {
            var b = new BlackoutWindow(scr.Bounds);
            b.Show();
            _blackouts.Add(b);
        }

        _lock = new LockWindow();
        _lock.Unlocked += OnUnlocked;
        _lock.Show();
        Native.ForceForeground(_lock);

        _kb!.BlockSystemKeys = true;
        _kb.Update();
    }

    void OnUnlocked()
    {
        _kb!.BlockSystemKeys = false;
        _kb.Update();
        foreach (var b in _blackouts) b.Close();
        _blackouts.Clear();
        _lock = null;
        if (_bootPending)
        {
            _bootPending = false;
            PlayBoot(null); // ohne Verzögerung direkt nach der PIN
            return;
        }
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

    // ---------- Boot-Animation ----------
    public void PlayBoot(Action? then)
    {
        if (IsLocked || _booting) return;
        _booting = true;
        var w = new BootWindow();
        w.Closed += (_, _) =>
        {
            _booting = false;
            then?.Invoke();
            Dispatcher.BeginInvoke(Native.TrimMemory, DispatcherPriority.ApplicationIdle);
        };
        w.Show();
        Native.ForceForeground(w);
    }

    // ---------- Startmenü / Dock ----------
    public void ToggleLauncher()
    {
        if (IsLocked || _booting) return;
        _launcher ??= new LauncherWindow();
        if (_launcher.IsVisible) _launcher.Hide();
        else _launcher.ShowLauncher();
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

    public void AddDesktopApp(string name, string path)
    {
        var list = Config.Current.DesktopApps;
        if (list.Any(a => string.Equals(a.Path, path, StringComparison.OrdinalIgnoreCase))) return;
        list.Add(new DesktopApp { Name = name, Path = path });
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
        if (_settings == null)
        {
            _settings = new SettingsWindow();
            _settings.Closed += (_, _) => { _settings = null; Dispatcher.BeginInvoke(Native.TrimMemory, DispatcherPriority.ApplicationIdle); };
            _settings.Show();
        }
        if (page != null) _settings.ShowPage(page);
        if (_settings.WindowState == WindowState.Minimized) _settings.WindowState = WindowState.Normal;
        Native.ForceForeground(_settings);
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
                handled = true;
            }
            return IntPtr.Zero;
        });
        const uint mods = Native.MOD_CONTROL | Native.MOD_ALT | Native.MOD_NOREPEAT;
        Native.RegisterHotKey(_msg.Handle, 1, mods, 0x4C /* L */);
        Native.RegisterHotKey(_msg.Handle, 2, mods, 0x20 /* Leertaste */);
    }

    // ---------- Tray ----------
    void CreateTray()
    {
        var menu = new WF.ContextMenuStrip();
        menu.Items.Add("Einstellungen", null, (_, _) => OpenSettings());
        _editItem = new WF.ToolStripMenuItem("Widgets anordnen", null, (_, _) => SetEditMode(!EditMode));
        menu.Items.Add(_editItem);
        menu.Items.Add("Startmenü öffnen   (Strg+Alt+Leertaste)", null, (_, _) => ToggleLauncher());
        menu.Items.Add("Jetzt sperren   (Strg+Alt+L)", null, (_, _) => Lock());
        menu.Items.Add("Start-Animation abspielen", null, (_, _) => PlayBoot(null));
        menu.Items.Add(new WF.ToolStripSeparator());
        menu.Items.Add("Beenden", null, (_, _) => Quit());
        menu.Opening += (_, e) => e.Cancel = IsLocked;

        _tray = new WF.NotifyIcon { Text = "FancyEngine", ContextMenuStrip = menu, Visible = true };
        _tray.DoubleClick += (_, _) => OpenSettings();
    }

    void UpdateTrayIcon()
    {
        if (_tray == null) return;
        var c = Theme.Accent;
        using var bmp = new SD.Bitmap(32, 32);
        using (var g = SD.Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SD.Drawing2D.SmoothingMode.AntiAlias;
            g.TextRenderingHint = SD.Text.TextRenderingHint.AntiAliasGridFit;
            using var brush = new SD.SolidBrush(SD.Color.FromArgb(c.R, c.G, c.B));
            g.FillEllipse(brush, 1, 1, 30, 30);
            using var font = new SD.Font("Segoe UI", 17, SD.FontStyle.Bold, SD.GraphicsUnit.Pixel);
            using var fmt = new SD.StringFormat { Alignment = SD.StringAlignment.Center, LineAlignment = SD.StringAlignment.Center };
            g.DrawString("N", font, SD.Brushes.White, new SD.RectangleF(0, 1, 32, 32), fmt);
        }
        IntPtr h = bmp.GetHicon();
        var old = _tray.Icon;
        _tray.Icon = (SD.Icon)SD.Icon.FromHandle(h).Clone();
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
        SystemEvents.PowerModeChanged -= OnPowerModeChanged;
        AudioMonitor.Instance.Stop();
        TaskbarHider.Stop();          // Taskleiste wieder einblenden
        TitlebarEngine.Stop();        // Titelleisten wieder normal
        TaskbarEngine.Stop();         // Taskleiste wieder normal
        WallpaperEngine.Shutdown();
        DesktopLayer.RestoreIcons(); // Windows-Symbole wieder einblenden
        DesktopLayer.Shutdown();
        _kb?.Dispose();
        if (_msg != null)
        {
            Native.UnregisterHotKey(_msg.Handle, 1);
            Native.UnregisterHotKey(_msg.Handle, 2);
            _msg.Dispose();
        }
        if (_tray != null) { _tray.Visible = false; _tray.Dispose(); }
        if (_ownsMutex) _mutex?.ReleaseMutex();
        base.OnExit(e);
    }
}
