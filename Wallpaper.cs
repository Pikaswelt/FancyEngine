using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using WF = System.Windows.Forms;

namespace FancyEngine;

/// <summary>
/// Hintergrund: Bilder werden direkt als Windows-Hintergrund gesetzt (kostet nichts),
/// Videos laufen in einem Fenster hinter den Desktopsymbolen (wie Lively) und pausieren,
/// sobald ein Fenster den Desktop verdeckt.
/// </summary>
public static class WallpaperEngine
{
    public static readonly string[] VideoExt = [".mp4", ".m4v", ".wmv", ".mov", ".avi", ".mkv"];
    public static readonly string[] ImageExt = [".jpg", ".jpeg", ".png", ".bmp", ".webp", ".jfif"];

    static VideoWallpaperWindow? _window;
    static string? _applied;

    public static bool IsVideo(string path) => VideoExt.Contains(Path.GetExtension(path).ToLowerInvariant());
    public static bool IsImage(string path) => ImageExt.Contains(Path.GetExtension(path).ToLowerInvariant());

    public static void Apply()
    {
        var file = Config.Current.WallpaperFile;
        if (string.IsNullOrWhiteSpace(file) || !File.Exists(file))
        {
            StopVideo();
            _applied = null;
            return;
        }

        if (IsImage(file))
        {
            StopVideo();
            if (_applied != file)
            {
                // SPI_SETDESKWALLPAPER, dauerhaft speichern + Änderung melden
                Native.SystemParametersInfo(0x0014, 0, file, 0x01 | 0x02);
                _applied = file;
            }
            return;
        }

        if (IsVideo(file))
        {
            if (_window == null)
            {
                _window = new VideoWallpaperWindow();
                _window.Closed += OnWindowClosed;
                _window.Show();
            }
            _window.Play(file, Config.Current.WallpaperMuted);
            _applied = file;
        }
    }

    static void StopVideo()
    {
        if (_window == null) return;
        var w = _window;
        _window = null;
        w.Closed -= OnWindowClosed;
        w.Close();
    }

    // Explorer neu gestartet -> unser Fenster wurde mit dem Desktop zerstört -> neu anlegen
    static void OnWindowClosed(object? sender, EventArgs e)
    {
        _window = null;
        if (App.Exiting) return;
        var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        t.Tick += (_, _) => { t.Stop(); Apply(); };
        t.Start();
    }

    public static void Shutdown() => StopVideo();

    /// <summary>Video-Fenster neu aufbauen (z. B. nach Umschalten von "Fest im Desktop verankern").</summary>
    public static void Restart()
    {
        StopVideo();
        _applied = null;
        Apply();
    }

    /// <summary>Kopiert eine Datei in die FancyEngine-Bibliothek und gibt den neuen Pfad zurück.</summary>
    public static string Import(string source)
    {
        Directory.CreateDirectory(Config.WallpaperDir);
        var target = Path.Combine(Config.WallpaperDir, Path.GetFileName(source));
        if (!string.Equals(Path.GetFullPath(source), Path.GetFullPath(target), StringComparison.OrdinalIgnoreCase))
            File.Copy(source, target, true);
        return target;
    }

    public static string[] Library()
    {
        if (!Directory.Exists(Config.WallpaperDir)) return [];
        return Directory.EnumerateFiles(Config.WallpaperDir)
            .Where(f => IsVideo(f) || IsImage(f))
            .OrderByDescending(File.GetLastWriteTime)
            .ToArray();
    }
}


/// <summary>
/// Vollbild-Videofenster ganz unten in FancyEngines Desktop-Ebene (unter allen Widgets und Fenstern).
/// Ein normales Fenster statt Einhängen in Explorer – Windows 11 24H2 zeichnet fremde Fenster dort nicht mehr.
/// </summary>
public sealed class VideoWallpaperWindow : Window
{
    readonly MediaElement _video = new()
    {
        LoadedBehavior = MediaState.Manual, UnloadedBehavior = MediaState.Close,
        Stretch = Stretch.UniformToFill, ScrubbingEnabled = false, IsMuted = true
    };
    bool _paused;

    public VideoWallpaperWindow()
    {
        Title = "FancyEngine Wallpaper";
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        ShowActivated = false;
        Background = Brushes.Black;
        Content = _video;
        Left = Top = -32000;
        Width = Height = 10;

        _video.MediaEnded += (_, _) => { _video.Position = TimeSpan.Zero; _video.Play(); }; // Endlosschleife
        _video.MediaFailed += (_, e) => Config.Log(e.ErrorException);
        _video.MediaOpened += (_, _) =>
        {
            if (Environment.GetEnvironmentVariable("FANCYENGINE_TRACE") == "1" || Environment.GetEnvironmentVariable("NOVASHELL_TRACE") == "1")
                File.AppendAllText(Path.Combine(Config.Dir, "startup.txt"), $"\nVideo geöffnet: {_video.NaturalVideoWidth}x{_video.NaturalVideoHeight}");
        };

        SourceInitialized += (_, _) =>
        {
            Native.AddExStyle(this, Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE);
            Native.ClearOwner(this);
            Native.PlaceOn(this, WF.Screen.PrimaryScreen!.Bounds, topmost: false);
            DesktopLayer.Attach(this, bottom: true);
        };
        Loaded += (_, _) => { Native.PlaceOn(this, WF.Screen.PrimaryScreen!.Bounds, topmost: false); DesktopLayer.Restack(); };
        DesktopLayer.CoveredChanged += OnCovered;
        Microsoft.Win32.SystemEvents.PowerModeChanged += OnPower;
        Closed += (_, _) =>
        {
            DesktopLayer.CoveredChanged -= OnCovered;
            Microsoft.Win32.SystemEvents.PowerModeChanged -= OnPower;
            DesktopLayer.Detach(this);
        };

        // Rechtsklick auf den Desktop -> eigenes Menü (das Video liegt über dem Windows-Desktop)
        ContextMenu = BuildMenu();
    }

    static ContextMenu BuildMenu()
    {
        MenuItem Item(string text, Action a)
        {
            var m = new MenuItem { Header = text };
            m.Click += (_, _) => a();
            return m;
        }
        return new ContextMenu
        {
            Items =
            {
                Item("Hintergrund ändern …", () => App.Current.OpenSettings(page: "wallpaper")),
                Item("Widgets anordnen", () => App.Current.SetEditMode(true)),
                Item("FancyEngine-Einstellungen", () => App.Current.OpenSettings()),
                new Separator(),
                Item("Anzeigeeinstellungen", () => Launch.Start("ms-settings:display")),
                Item("Personalisieren", () => Launch.Start("ms-settings:personalization")),
            }
        };
    }

    public void Play(string file, bool muted)
    {
        _video.IsMuted = muted;
        var uri = new Uri(file);
        if (_video.Source != uri) _video.Source = uri;
        if (!ShouldPause()) { _video.Play(); _paused = false; }
        else { _video.Pause(); _paused = true; }
    }

    static bool ShouldPause()
    {
        var s = Config.Current;
        return (DesktopLayer.Covered && s.WallpaperPauseWhenCovered) ||
               (s.WallpaperPauseOnBatterySaver && Native.BatterySaverOn());
    }

    // Nichts zu sehen oder Energiesparmodus -> Video anhalten (spart GPU/CPU wie bei Lively)
    void OnCovered(bool _) => UpdatePause();

    void UpdatePause()
    {
        bool pause = ShouldPause();
        if (pause && !_paused) { _video.Pause(); _paused = true; }
        else if (!pause && _paused) { _video.Play(); _paused = false; }
    }

    void OnPower(object? sender, Microsoft.Win32.PowerModeChangedEventArgs e)
    {
        if (e.Mode == Microsoft.Win32.PowerModes.StatusChange) Dispatcher.BeginInvoke(UpdatePause);
    }
}