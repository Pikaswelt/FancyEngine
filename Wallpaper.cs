using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using WF = System.Windows.Forms;

namespace NovaShell;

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

    /// <summary>Kopiert eine Datei in die NovaShell-Bibliothek und gibt den neuen Pfad zurück.</summary>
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

/// <summary>Vollbild-Videofenster, eingehängt in die Desktop-Ebene von Explorer.</summary>
public sealed class VideoWallpaperWindow : Window
{
    readonly MediaElement _video = new()
    {
        LoadedBehavior = MediaState.Manual, UnloadedBehavior = MediaState.Close,
        Stretch = Stretch.UniformToFill, ScrubbingEnabled = false, IsMuted = true
    };
    IntPtr _parent, _defView;
    bool _paused;

    public VideoWallpaperWindow()
    {
        Title = "NovaShell Wallpaper";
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
        SourceInitialized += (_, _) => AttachToDesktop();
        // Show() holt das Fenster nach oben -> danach wieder unter die Symbol-Ebene
        Loaded += (_, _) => Place();
        ContentRendered += (_, _) => Place();
        DesktopLayer.CoveredChanged += OnCovered;
        Closed += (_, _) => DesktopLayer.CoveredChanged -= OnCovered;
    }

    public void Play(string file, bool muted)
    {
        _video.IsMuted = muted;
        var uri = new Uri(file);
        if (_video.Source != uri) _video.Source = uri;
        if (!(DesktopLayer.Covered && Config.Current.WallpaperPauseWhenCovered)) { _video.Play(); _paused = false; }
        else { _video.Pause(); _paused = true; }
    }

    // Nichts zu sehen -> Video anhalten (spart GPU/CPU wie bei Lively)
    void OnCovered(bool covered)
    {
        if (!Config.Current.WallpaperPauseWhenCovered) covered = false;
        if (covered && !_paused) { _video.Pause(); _paused = true; }
        else if (!covered && _paused) { _video.Play(); _paused = false; }
    }

    void AttachToDesktop()
    {
        var hwnd = Native.Handle(this);
        var progman = Native.FindWindow("Progman", null);
        // Explorer anweisen, die Hintergrund-Ebene (WorkerW) anzulegen
        Native.SendMessageTimeout(progman, 0x052C, new IntPtr(0xD), new IntPtr(1), 0, 1000, out _);
        Native.SendMessageTimeout(progman, 0x052C, IntPtr.Zero, IntPtr.Zero, 0, 1000, out _);

        var innerWorker = Native.FindWindowEx(progman, IntPtr.Zero, "WorkerW", null);
        if (innerWorker != IntPtr.Zero)
        {
            // Windows 11 24H2+: WorkerW liegt in Progman -> wir kommen zwischen Symbole und WorkerW
            _parent = progman;
            _defView = Native.FindWindowEx(progman, IntPtr.Zero, "SHELLDLL_DefView", null);
        }
        else
        {
            // Älteres Windows: eigenes WorkerW hinter dem Fenster mit den Symbolen
            IntPtr worker = IntPtr.Zero;
            Native.EnumWindows((h, _) =>
            {
                if (Native.FindWindowEx(h, IntPtr.Zero, "SHELLDLL_DefView", null) == IntPtr.Zero) return true;
                worker = Native.FindWindowEx(IntPtr.Zero, h, "WorkerW", null);
                return false;
            }, IntPtr.Zero);
            _parent = worker != IntPtr.Zero ? worker : progman;
        }

        Native.SetParent(hwnd, _parent);
        Place();
    }

    void Place()
    {
        if (_parent == IntPtr.Zero) return;
        var b = WF.Screen.PrimaryScreen!.Bounds;
        var p = new Native.POINT { x = b.X, y = b.Y };
        Native.ScreenToClient(_parent, ref p);
        var after = _defView != IntPtr.Zero ? _defView : IntPtr.Zero; // direkt unter die Symbol-Ebene
        Native.SetWindowPos(Native.Handle(this), after, p.x, p.y, b.Width, b.Height, Native.SWP_NOACTIVATE);
    }
}
