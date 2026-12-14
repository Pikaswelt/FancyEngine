using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Windows.Media.Control;

namespace FancyEngine;

public partial class App
{
    ControlCenterWindow? center;
    internal void ToggleControlCenter()
    {
        if (IsCovered || Exiting) return;
        if (center != null) { center.Close(); return; }
        _launcher?.HideLauncher();
        _search?.HideSearch();
        center = new ControlCenterWindow();
        center.Closed += (_, _) => center = null;
        center.Show();
        if (center != null) Native.ForceForeground(center);
    }
}

internal sealed class ControlCenterWindow : Window
{
    internal static readonly Dictionary<string,string> Labels = new()
    {
        ["profiles"] = "Profile", ["volume"] = "Lautstärke", ["brightness"] = "Helligkeit",
        ["wifi"] = "WLAN", ["bt"] = "Bluetooth", ["rgb"] = "PC-RGB",
        ["mic"] = "Mikrofon", ["capture"] = "Aufzeichnung", ["wall"] = "Hintergrund",
        ["quiet"] = "Nicht stören", ["sound"] = "Audiogeräte", ["task"] = "Task-Manager",
        ["windows"] = "Fenster", ["usage"] = "Nutzungszeit", ["settings"] = "Einstellungen",
        ["stats"] = "Systemlast", ["player"] = "Medien"
    };
    internal static string[] Order(ProfileOptions o) => o.Order.Concat(Labels.Keys)
        .Where(k => k != null && Labels.ContainsKey(k)).Distinct().ToArray();
    internal static bool Tile(string key) => key is not ("profiles" or "stats" or "volume" or "brightness" or "player");

    readonly DispatcherTimer timer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(2) };
    readonly DispatcherTimer brightnessDelay = new() { Interval = TimeSpan.FromMilliseconds(180) };
    readonly SystemSample sample = new();
    readonly TextBlock clock = Label("", 13), status = Label("", 13), track = Label("Keine Wiedergabe", 13);
    readonly TextBlock profile = Label("", 13);
    readonly WrapPanel profileButtons = new();
    readonly ProfileOptions options = Config.Current.Profiles;
    GlobalSystemMediaTransportControlsSessionManager? manager;
    bool reading, closed;
    readonly MonitorInfo monitor;

    internal ControlCenterWindow()
    {
        Title = "FancyEngine · Kontrollzentrum";
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        Topmost = true;
        Background = new SolidColorBrush(Color.FromRgb(19,22,32));
        Foreground = Brushes.White;
        FontFamily = new FontFamily("Segoe UI Variable, Segoe UI");
        Native.GetCursorPos(out var cur);
        monitor = MonitorHelper.GetMonitors().FirstOrDefault(m => m.Bounds.Contains(cur.x, cur.y)) ?? MonitorHelper.PrimaryMonitor();
        var area = monitor.WorkAreaDip;
        Width = Math.Min(442, area.Width - 24);
        MaxHeight = area.Height - 24;
        SizeToContent = SizeToContent.Height;
        Left = area.Right - Width - 12;
        Top = area.Top + 12;
        SizeChanged += (_, _) => Top = area.Bottom - ActualHeight - 12;
        SourceInitialized += (_, _) => { Native.UseDarkTitleBar(this); Native.RoundCorners(this); };
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) Close(); };
        Deactivated += (_, _) => { if (IsVisible && !closed) Close(); };
        Closed += (_, _) =>
        {
            closed = true;
            ProfileManager.Changed -= RefreshProfiles;
            timer.Stop();
            brightnessDelay.Stop();
            if (!reading) sample.Dispose();
        };

        var body = new StackPanel { Margin = new Thickness(15,14,15,12) };
        var head = new DockPanel { Margin = new Thickness(4,0,4,9) };
        void Right(UIElement item) { DockPanel.SetDock(item, Dock.Right); head.Children.Add(item); }
        Right(ButtonFor("×", Close));
        Right(clock);
        head.Children.Add(Label("Kontrollzentrum", 21));
        body.Children.Add(head);
        var cards = new WrapPanel();
        foreach (var key in Order(options).Where(key => !options.Hidden.Contains(key)))
        {
            var child = CardContent(key);
            bool tile = Tile(key);
            bool large = options.Large.Contains(key);
            double width = (Width - 52) / (tile ? large ? 1.5 : 3 : 1);
            cards.Children.Add(new Border
            {
                Width = width - 6, Margin = new Thickness(3), CornerRadius = new CornerRadius(12),
                Background = new SolidColorBrush(Color.FromRgb(33,38,53)),
                Padding = new Thickness(tile ? 0 : large ? 19 : 12), Child = child
            });
        }
        body.Children.Add(cards);
        body.Children.Add(ButtonFor("Profile und Kacheln anpassen", () => Settings("profiles")));
        Content = new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        ProfileManager.Changed += RefreshProfiles;
        RefreshProfiles();
        timer.Tick += (_, _) => Update();
        Loaded += (_, _) => { if (!closed) { Update(); timer.Start(); } };
    }

    static TextBlock Label(string text, double size) => new()
    {
        Text = text, Foreground = Brushes.White, FontSize = size, VerticalAlignment = VerticalAlignment.Center,
        FontWeight = FontWeights.SemiBold, Margin = new Thickness(3), TextTrimming = TextTrimming.CharacterEllipsis
    };

    Button ButtonFor(object text, Action action, bool active = false)
    {
        var b = new Button { Content = text, Style = (Style)FindResource(active ? "AccentButton" : "FlatButton"),
            Padding = new Thickness(9,8,9,8), Margin = new Thickness(2), FontSize = 12 };
        b.Click += (_, _) => action();
        return b;
    }

    void Settings(string page) { Close(); App.Current.OpenSettings(page); }
    void WindowsSettings(string name)
    {
        Close();
        try { Process.Start(new ProcessStartInfo("ms-settings:" + name) { UseShellExecute = true })?.Dispose(); }
        catch (Exception ex) { Config.Log(ex); }
    }

    FrameworkElement CardContent(string key)
    {
        var s = Config.Current;
        switch (key)
        {
            case "profiles": return new StackPanel { Children = { profile, profileButtons } };
            case "volume": return Level(false);
            case "brightness": return Level(true);
            case "stats": status.HorizontalAlignment = HorizontalAlignment.Center; return status;
            case "player":
                var controls = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
                foreach (var (symbol, action, tip) in new[] { ("\uE892", -1, "Zurück"), ("\uE768  \uE769", 0, "Start / Pause"), ("\uE893", 1, "Weiter") })
                {
                    var b = ButtonFor(symbol, () => Media(action));
                    b.FontFamily = (FontFamily)FindResource("IconFont");
                    b.ToolTip = tip;
                    controls.Children.Add(b);
                }
                track.HorizontalAlignment = HorizontalAlignment.Center;
                return new StackPanel { Children = { track, controls } };
        }
        var (glyph, actionForTile) = ActionFor(key);
        var icon = Label(glyph, 18);
        icon.FontFamily = (FontFamily)FindResource("IconFont");
        icon.HorizontalAlignment = HorizontalAlignment.Center;
        var name = Label(Labels[key], 12);
        name.HorizontalAlignment = HorizontalAlignment.Center;
        var tile = ButtonFor(new StackPanel { Children = { icon, name } }, actionForTile);
        void Sync()
        {
            bool on = key switch
            {
                "quiet" => s.NotificationsDoNotDisturb || ProfileManager.Current.Quiet,
                "mic" => VolumeEngine.MicMuted,
                "wall" => PerformanceManager.PauseWallpaper,
                _ => false
            };
            name.Text = key == "mic" && on ? "Stumm" : Labels[key];
            tile.Style = (Style)FindResource(on ? "AccentButton" : "FlatButton");
            tile.ToolTip = key switch
            {
                "wifi" or "bt" or "capture" or "sound" => "Windows-Einstellungen öffnen",
                "quiet" when ProfileManager.Current.Quiet => "Das aktive Profil unterdrückt Banner",
                "mic" => VolumeEngine.MicName(),
                _ => Labels[key]
            };
            if (key == "quiet") tile.IsEnabled = !ProfileManager.Current.Quiet;
        }
        Sync();
        tile.Click += (_, _) => { if (!closed) Sync(); };
        if (key is "quiet" or "wall")
        {
            ProfileManager.Changed += Sync;
            Closed += (_, _) => ProfileManager.Changed -= Sync;
        }
        return tile;
    }

    (string, Action) ActionFor(string key) => key switch
    {
        "wifi" => ("\uE701", () => WindowsSettings("network-wifi")),
        "bt" => ("\uE702", () => WindowsSettings("bluetooth")),
        "capture" => ("\uE714", () => WindowsSettings("gaming-gamedvr")),
        "sound" => ("\uE767", () => WindowsSettings("sound")),
        "mic" => ("\uE720", VolumeEngine.ToggleMic),
        "wall" => ("\uE91B", () => Settings("wallpaper")),
        "rgb" => ("\uE790", () => Settings("rgb")),
        "windows" => ("\uE7C4", () => Settings("windows-live")),
        "usage" => ("\uE9D9", () => Settings("usage")),
        "settings" => ("\uE713", () => Settings("home")),
        "task" => ("\uE9D9", () => { Close(); App.Current.OpenTaskManager(); }),
        "quiet" => ("\uE708", () =>
        {
            var s = Config.Current;
            s.NotificationsDoNotDisturb = !s.NotificationsDoNotDisturb;
            if (s.NotificationsDoNotDisturb) ToastHost.CloseAll();
            Config.Save();
        }),
        _ => throw new ArgumentOutOfRangeException(nameof(key))
    };

    void RefreshProfiles()
    {
        var id = ProfileManager.Active;
        profile.Text = (id == "" ? "Standard" : ProfileOptions.Names[id]) +
            (ProfileManager.Manual != null ? "  ·  Manuell" : options.Automatic ? "  ·  Automatisch" : "");
        profileButtons.Children.Clear();
        foreach (var (key, title) in ProfileOptions.Names)
            profileButtons.Children.Add(ButtonFor(title, () => Pick(key), key == id));
        profileButtons.Children.Add(ButtonFor("Standard", () => Pick(""), id == ""));
        if (options.Automatic) profileButtons.Children.Add(ButtonFor("Automatik", () => Pick(null), ProfileManager.Manual == null));
        void Pick(string? key) { ProfileManager.Choose(key); RefreshProfiles(); }
    }

    FrameworkElement Level(bool brightness)
    {
        string name = brightness ? $"Helligkeit · Monitor {monitor.Index}" : "Lautstärke";
        var caption = Label(name, 12);
        var slider = new Slider { Minimum = 0, Maximum = 100, IsEnabled = !brightness, Margin = new Thickness(4,6,4,0) };
        if (!brightness)
        {
            caption.ToolTip = VolumeEngine.OutputName();
            slider.Value = VolumeEngine.GetOutput() * 100;
            caption.Text = $"{name}   {slider.Value:0} %";
            slider.ValueChanged += (_, _) => { caption.Text = $"{name}   {slider.Value:0} %"; VolumeEngine.SetOutput((float)slider.Value / 100); };
        }
        else
        {
            void Unavailable()
            {
                slider.IsEnabled = false;
                caption.Text = "Helligkeit in Windows öffnen";
                caption.Cursor = Cursors.Hand;
                caption.MouseLeftButtonUp += (_, _) => WindowsSettings("display");
            }
            Loaded += async (_, _) =>
            {
                var value = await Brightness.Access(Native.Handle(this));
                if (closed) return;
                if (value == null) { Unavailable(); return; }
                slider.Value = value.Value;
                slider.IsEnabled = true;
                caption.Text = $"{name}   {value} %";
                slider.ValueChanged += (_, _) =>
                {
                    caption.Text = $"{name}   {slider.Value:0} %";
                    brightnessDelay.Stop();
                    brightnessDelay.Start();
                };
            };
            brightnessDelay.Tick += async (_, _) =>
            {
                brightnessDelay.Stop();
                if (await Brightness.Access(Native.Handle(this), (int)Math.Round(slider.Value)) == null && !closed) Unavailable();
            };
        }
        return new StackPanel { Children = { caption, slider } };
    }

    async void Media(int action)
    {
        try
        {
            var session = manager?.GetCurrentSession();
            if (session == null) return;
            if (action == 0) await session.TryTogglePlayPauseAsync();
            else if (action < 0) await session.TrySkipPreviousAsync();
            else await session.TrySkipNextAsync();
        }
        catch (Exception ex) { Config.Log(ex); }
    }

    async void Update()
    {
        if (reading || closed) return;
        clock.Text = DateTime.Now.ToString("HH:mm");
        reading = true;
        try
        {
            if (!options.Hidden.Contains("stats")) status.Text = await Task.Run(sample.Read);
            if (closed || options.Hidden.Contains("player")) return;
            manager ??= await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
            var session = manager.GetCurrentSession();
            if (session == null) track.Text = "Keine Wiedergabe";
            else
            {
                var info = await session.TryGetMediaPropertiesAsync();
                track.Text = string.IsNullOrEmpty(info.Artist) ? info.Title : $"{info.Artist} · {info.Title}";
            }
        }
        catch { track.Text = "Mediensteuerung nicht verfügbar"; }
        finally { reading = false; if (closed) sample.Dispose(); }
    }
}
