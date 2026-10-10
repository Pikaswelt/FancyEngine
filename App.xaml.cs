using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using Microsoft.Win32;
using SD = System.Drawing;
using WF = System.Windows.Forms;

namespace NovaShell;

public partial class App : Application
{
    public static new App Current => (App)Application.Current;
    public static bool Exiting { get; private set; }

    Mutex? _mutex;
    bool _ownsMutex;
    WF.NotifyIcon? _tray;
    DockWindow? _dock;
    LauncherWindow? _launcher;
    LockWindow? _lock;
    readonly List<Window> _blackouts = new();
    SettingsWindow? _settings;
    KeyboardHook? _kb;
    HwndSource? _msg;
    readonly DispatcherTimer _idleTimer = new() { Interval = TimeSpan.FromSeconds(15) };
    bool _booting;

    public bool IsLocked => _lock != null;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        _mutex = new Mutex(true, @"Local\NovaShell.SingleInstance", out _ownsMutex);
        if (!_ownsMutex) { Shutdown(); return; }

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

        bool skipBoot = e.Args.Contains("--no-boot");
        if (Config.Current.BootAnimation && !skipBoot) PlayBoot(AfterBoot);
        else AfterBoot();
    }

    void AfterBoot()
    {
        ApplySettings();
        if (Config.Current.LockOnStart) Lock();
        if (!Config.HasPin) OpenSettings(firstRun: true);
        _ = AppIndex.GetAsync(); // App-Liste vorwärmen, damit das Startmenü sofort da ist
        Dispatcher.BeginInvoke(Native.TrimMemory, DispatcherPriority.ApplicationIdle);
    }

    /// <summary>Übernimmt geänderte Einstellungen ohne Neustart.</summary>
    public void ApplySettings()
    {
        var s = Config.Current;
        if (s.DockEnabled && _dock == null) { _dock = new DockWindow(); _dock.Show(); }
        else if (!s.DockEnabled && _dock != null) { _dock.Close(); _dock = null; }
        _dock?.Refresh();

        _kb!.WinOpensLauncher = s.WinKeyOpensLauncher;
        _kb.Update();

        if (s.AutoLockMinutes > 0 && Config.HasPin) _idleTimer.Start();
        else _idleTimer.Stop();

        UpdateTrayIcon();
    }

    // ---------- Sperren ----------
    public void Lock()
    {
        if (_lock != null || _booting || !Config.HasPin) return;
        _launcher?.Hide();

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
        Dispatcher.BeginInvoke(Native.TrimMemory, DispatcherPriority.ApplicationIdle);
    }

    void CheckIdle()
    {
        var mins = Config.Current.AutoLockMinutes;
        if (mins <= 0 || IsLocked || _booting) return;
        if (_dock?.FullscreenAppActive == true) return; // z. B. Film im Vollbild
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
        _dock?.Refresh();
    }

    public void UnpinFromDock(DockItem item)
    {
        Config.Current.DockItems.Remove(item);
        Config.Save();
        _dock?.Refresh();
    }

    public void OpenSettings(bool firstRun = false)
    {
        if (IsLocked) return;
        if (_settings == null)
        {
            _settings = new SettingsWindow(firstRun);
            _settings.Closed += (_, _) => _settings = null;
            _settings.Show();
        }
        _settings.Activate();
    }

    // ---------- Hotkeys (Strg+Alt+L sperren, Strg+Alt+Leertaste Startmenü) ----------
    void CreateHotkeys()
    {
        var p = new HwndSourceParameters("NovaShellHotkeys") { Width = 0, Height = 0, WindowStyle = 0, ParentWindow = new IntPtr(-3) };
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
        menu.Items.Add("Startmenü öffnen   (Strg+Alt+Leertaste)", null, (_, _) => ToggleLauncher());
        menu.Items.Add("Jetzt sperren   (Strg+Alt+L)", null, (_, _) => Lock());
        menu.Items.Add("Boot-Animation abspielen", null, (_, _) => PlayBoot(null));
        menu.Items.Add("Einstellungen", null, (_, _) => OpenSettings());
        menu.Items.Add(new WF.ToolStripSeparator());
        menu.Items.Add("Beenden", null, (_, _) => Quit());
        menu.Opening += (_, e) => e.Cancel = IsLocked;

        _tray = new WF.NotifyIcon { Text = "NovaShell", ContextMenuStrip = menu, Visible = true };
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
        _kb?.Dispose();
        if (_msg != null)
        {
            Native.UnregisterHotKey(_msg.Handle, 1);
            Native.UnregisterHotKey(_msg.Handle, 2);
            _msg.Dispose();
        }
        _dock?.UnregisterBar();
        if (_tray != null) { _tray.Visible = false; _tray.Dispose(); }
        if (_ownsMutex) _mutex?.ReleaseMutex();
        base.OnExit(e);
    }
}
