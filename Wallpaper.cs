using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Interop;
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

    static IVideoSurface? _window;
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
                // Fest im Desktop: echtes Kindfenster unter den Symbolen, sonst eigenes Fenster ganz unten
                _window = (DesktopLayer.CanEmbed ? (IVideoSurface?)EmbeddedVideo.TryCreate() : null) ?? new VideoWallpaperWindow();
                _window.Closed += OnWindowClosed;
                if (_window is Window w) w.Show();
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

    /// <summary>Video-Fenster schließen; das nächste Apply baut es neu (z. B. eingebettet, sobald der Desktop da ist).</summary>
    public static void Reset()
    {
        StopVideo();
        _applied = null;
    }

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
public sealed class VideoWallpaperWindow : Window, IVideoSurface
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
            DesktopLayer.Attach(this, bottom: true, embed: false);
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
        if (_video.Source != uri)
        {
            Background = WallpaperPoster.Brush(file); // Standbild, bis das erste Videobild da ist – nie schwarz
            _video.Source = uri;
        }
        if (!ShouldPause()) { _video.Play(); _paused = false; WallpaperPoster.CaptureLater(_video, file); }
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
        else if (!pause && _paused)
        {
            _video.Play(); _paused = false;
            if (_video.Source != null) WallpaperPoster.CaptureLater(_video, _video.Source.LocalPath);
        }
    }

    void OnPower(object? sender, Microsoft.Win32.PowerModeChangedEventArgs e)
    {
        if (e.Mode == Microsoft.Win32.PowerModes.StatusChange) Dispatcher.BeginInvoke(UpdatePause);
    }
}
/// <summary>
/// Standbild eines Video-Hintergrunds. Wird einmal aus dem laufenden Video gesichert und als echter
/// Windows-Hintergrund gesetzt: Direkt nach der Anmeldung (bevor FancyEngine läuft und das Video geöffnet ist)
/// zeigt Windows schon dieses Bild statt Schwarz, und das Video übernimmt danach nahtlos.
/// </summary>
public static class WallpaperPoster
{
    static string Dir => Path.Combine(Config.WallpaperDir, ".poster");
    static string? _armedFor;

    public static string PathFor(string video)
    {
        var fi = new FileInfo(video);
        return Path.Combine(Dir, $"{Path.GetFileNameWithoutExtension(video)}-{fi.Length:x}-{fi.LastWriteTimeUtc.Ticks:x}.jpg");
    }

    /// <summary>Standbild als Hintergrund-Pinsel (oder Schwarz, solange es noch keins gibt).</summary>
    public static Brush Brush(string video)
    {
        try
        {
            var p = PathFor(video);
            if (File.Exists(p))
            {
                var bi = new BitmapImage();
                bi.BeginInit();
                bi.CacheOption = BitmapCacheOption.OnLoad; // Datei nicht gesperrt halten
                bi.UriSource = new Uri(p);
                bi.EndInit();
                bi.Freeze();
                var b = new ImageBrush(bi) { Stretch = Stretch.UniformToFill };
                b.Freeze();
                EnsureWindowsWallpaper(p);
                return b;
            }
        }
        catch (Exception ex) { Config.Log(ex); }
        return Brushes.Black;
    }

    /// <summary>Kurz nach dem Abspielstart ein Bild aus dem Video sichern (nur einmal pro Video).</summary>
    public static void CaptureLater(MediaElement video, string file)
    {
        if (_armedFor == file) return;
        try { if (File.Exists(PathFor(file))) { _armedFor = file; return; } } catch { return; }
        _armedFor = file;
        var t = new DispatcherTimer(DispatcherPriority.Background, video.Dispatcher) { Interval = TimeSpan.FromSeconds(1.5) };
        t.Tick += (_, _) => { t.Stop(); if (!Capture(video, file)) _armedFor = null; };
        t.Start();
    }

    static bool Capture(MediaElement video, string file)
    {
        try
        {
            if (video.Source == null || !string.Equals(video.Source.LocalPath, Path.GetFullPath(file), StringComparison.OrdinalIgnoreCase)) return false;
            if (video.NaturalVideoWidth == 0 || video.ActualWidth < 2 || video.ActualHeight < 2) return false;
            var dpi = VisualTreeHelper.GetDpi(video);
            int w = (int)Math.Round(video.ActualWidth * dpi.DpiScaleX), h = (int)Math.Round(video.ActualHeight * dpi.DpiScaleY);
            var rtb = new RenderTargetBitmap(w, h, dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
            rtb.Render(video);
            if (IsBlank(rtb)) return false; // Video noch nicht gezeichnet -> beim nächsten Abspielen erneut
            // RenderTargetBitmap zeichnet das Video in Originalgröße statt gestreckt – Rest bleibt schwarz -> abschneiden
            BitmapSource frame = CropToContent(rtb);

            Directory.CreateDirectory(Dir);
            // Alte Standbilder desselben Videos aufräumen (nur unsere eigenen Dateien in .poster)
            foreach (var old in Directory.EnumerateFiles(Dir, Path.GetFileNameWithoutExtension(file) + "-*.jpg")) { try { File.Delete(old); } catch { } }
            var path = PathFor(file);
            var enc = new JpegBitmapEncoder { QualityLevel = 92 };
            enc.Frames.Add(BitmapFrame.Create(frame));
            using (var fs = File.Create(path)) enc.Save(fs);
            EnsureWindowsWallpaper(path);
            return true;
        }
        catch (Exception ex) { Config.Log(ex); return false; }
    }

    /// <summary>Schneidet schwarze Ränder ab (Bereich, in dem wirklich Bild ist).</summary>
    static BitmapSource CropToContent(BitmapSource b)
    {
        int w = b.PixelWidth, h = b.PixelHeight, stride = w * 4;
        var px = new byte[stride * h];
        b.CopyPixels(px, stride, 0);
        bool Lit(int x, int y) { int i = y * stride + x * 4; return px[i] + px[i + 1] + px[i + 2] > 36; }
        bool ColLit(int x) { for (int y = 0; y < h; y += 4) if (Lit(x, y)) return true; return false; }
        bool RowLit(int y) { for (int x = 0; x < w; x += 4) if (Lit(x, y)) return true; return false; }
        int l = 0, r = w - 1, t = 0, btm = h - 1;
        while (l < r && !ColLit(l)) l++;
        while (r > l && !ColLit(r)) r--;
        while (t < btm && !RowLit(t)) t++;
        while (btm > t && !RowLit(btm)) btm--;
        int cw = r - l + 1, ch = btm - t + 1;
        // Nur zuschneiden, wenn wirklich ein großer schwarzer Rand da ist (dunkle Videos nicht anknabbern)
        if (cw < w * 0.2 || ch < h * 0.2 || (cw > w * 0.97 && ch > h * 0.97)) return b;
        var c = new CroppedBitmap(b, new Int32Rect(l, t, cw, ch));
        c.Freeze();
        return c;
    }

    static bool IsBlank(BitmapSource b)
    {
        int stride = b.PixelWidth * 4;
        var px = new byte[stride * b.PixelHeight];
        b.CopyPixels(px, stride, 0);
        long sum = 0; int n = 0;
        for (int y = 0; y < b.PixelHeight; y += Math.Max(1, b.PixelHeight / 16))
            for (int x = 0; x < b.PixelWidth; x += Math.Max(1, b.PixelWidth / 16))
            {
                int i = y * stride + x * 4;
                sum += px[i] + px[i + 1] + px[i + 2]; n++;
            }
        return n == 0 || sum / (n * 3.0) < 4; // praktisch alles schwarz
    }

    /// <summary>Standbild als Windows-Hintergrund ("Ausfüllen") – im Hintergrund, das kann kurz dauern.</summary>
    static void EnsureWindowsWallpaper(string path)
    {
        System.Threading.Tasks.Task.Run(() =>
        {
            try
            {
                var cur = new System.Text.StringBuilder(520);
                Native.GetDeskWallpaper(cur);
                if (string.Equals(cur.ToString(), path, StringComparison.OrdinalIgnoreCase)) return;
                using (var k = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(@"Control Panel\Desktop"))
                {
                    k.SetValue("WallpaperStyle", "10"); // Ausfüllen – wie das Video (UniformToFill)
                    k.SetValue("TileWallpaper", "0");
                }
                Native.SystemParametersInfo(0x0014 /* SPI_SETDESKWALLPAPER */, 0, path, 0x01 | 0x02);
            }
            catch (Exception ex) { Config.Log(ex); }
        });
    }
}

/// <summary>Video-Hintergrund als Fenster (eigenes Fenster oder eingebettet im Desktop).</summary>
public interface IVideoSurface
{
    void Play(string file, bool muted);
    void Close();
    event EventHandler? Closed;
}

/// <summary>
/// Video direkt im Windows-Desktop: ein echtes Kindfenster von Progman, gleich unter den Desktopsymbolen.
/// Seit 24H2 zeichnet Progman per DirectComposition – das Fenster muss schon beim Erstellen "layered" sein,
/// darum ein HwndSource statt eines WPF-Window (dem lässt sich der Stil nicht nachträglich geben).
/// </summary>
public sealed class EmbeddedVideo : IVideoSurface
{
    readonly LayeredHost _host;
    readonly HwndSource _src;
    readonly Grid _root;
    readonly MediaElement _video = new()
    {
        LoadedBehavior = MediaState.Manual, UnloadedBehavior = MediaState.Close,
        Stretch = Stretch.UniformToFill, ScrubbingEnabled = false, IsMuted = true
    };
    bool _paused, _closed;
    public event EventHandler? Closed;

    EmbeddedVideo(IntPtr desktop)
    {
        var b = WF.Screen.PrimaryScreen!.Bounds;
        // WPF entfernt "layered" bei eigenen Fenstern wieder -> schlanker Win32-Container mit dem Stil, WPF-Inhalt darin
        _host = new LayeredHost(desktop, b);
        _host.Destroyed += Finish; // Explorer neu gestartet -> Fenster ist mit dem Desktop verschwunden
        DesktopLayer.DetachInput(desktop);
        var p = new HwndSourceParameters("FancyEngine Video")
        {
            ParentWindow = _host.Handle,
            WindowStyle = Native.WS_CHILD | 0x10000000 /* WS_VISIBLE */,
            PositionX = 0, PositionY = 0, Width = b.Width, Height = b.Height,
        };
        _root = new Grid { Background = Brushes.Black, Children = { _video } };
        _src = new HwndSource(p) { RootVisual = _root };

        _video.MediaEnded += (_, _) => { _video.Position = TimeSpan.Zero; _video.Play(); };
        _video.MediaFailed += (_, e) => Config.Log(e.ErrorException);
        DesktopLayer.CoveredChanged += OnCovered;
        Microsoft.Win32.SystemEvents.PowerModeChanged += OnPower;
        DesktopLayer.KeepBelowIcons(_host.Handle);
    }

    public static EmbeddedVideo? TryCreate()
    {
        var host = DesktopLayer.EmbedHostHandle();
        if (host == IntPtr.Zero) return null;
        try { return new EmbeddedVideo(host); }
        catch (Exception ex) { Config.Log(ex); return null; }
    }

    public void Play(string file, bool muted)
    {
        _video.IsMuted = muted;
        var uri = new Uri(file);
        if (_video.Source != uri)
        {
            _root.Background = WallpaperPoster.Brush(file); // Standbild, bis das erste Videobild da ist – nie schwarz
            _video.Source = uri;
        }
        UpdatePause(force: true);
    }

    static bool ShouldPause()
    {
        var s = Config.Current;
        return (DesktopLayer.Covered && s.WallpaperPauseWhenCovered) ||
               (s.WallpaperPauseOnBatterySaver && Native.BatterySaverOn());
    }

    void OnCovered(bool _) => UpdatePause();

    void UpdatePause(bool force = false)
    {
        bool pause = ShouldPause();
        if (pause && (!_paused || force)) { _video.Pause(); _paused = true; }
        else if (!pause && (_paused || force))
        {
            _video.Play(); _paused = false;
            if (_video.Source != null) WallpaperPoster.CaptureLater(_video, _video.Source.LocalPath);
        }
    }

    void OnPower(object? sender, Microsoft.Win32.PowerModeChangedEventArgs e)
    {
        if (e.Mode == Microsoft.Win32.PowerModes.StatusChange) _video.Dispatcher.BeginInvoke(() => UpdatePause());
    }

    public void Close()
    {
        if (_closed) return;
        _video.Close();
        _src.Dispose();
        _host.DestroyHandle();
        Finish();
    }

    void Finish()
    {
        if (_closed) return;
        _closed = true;
        DesktopLayer.CoveredChanged -= OnCovered;
        Microsoft.Win32.SystemEvents.PowerModeChanged -= OnPower;
        DesktopLayer.ForgetBelowIcons(_host.Handle);
        Closed?.Invoke(this, EventArgs.Empty);
    }
}

/// <summary>Leeres Win32-Kindfenster mit WS_EX_LAYERED – nötig, damit Progman (24H2+) es überhaupt zeichnet.</summary>
internal sealed class LayeredHost : WF.NativeWindow
{
    public event Action? Destroyed;

    public LayeredHost(IntPtr parent, System.Drawing.Rectangle b)
    {
        CreateHandle(new WF.CreateParams
        {
            Caption = "FancyEngine Wallpaper", Parent = parent,
            X = b.X, Y = b.Y, Width = b.Width, Height = b.Height,
            Style = Native.WS_CHILD | 0x10000000 /* WS_VISIBLE */ | 0x04000000 /* WS_CLIPSIBLINGS */ | 0x02000000 /* WS_CLIPCHILDREN */,
            ExStyle = Native.WS_EX_LAYERED | Native.WS_EX_NOACTIVATE | Native.WS_EX_TOOLWINDOW,
        });
        Native.SetLayeredWindowAttributes(Handle, 0, 255, 0x2 /* LWA_ALPHA */);
    }

    protected override void WndProc(ref WF.Message m)
    {
        if (m.Msg == 0x0002 /* WM_DESTROY */) Destroyed?.Invoke();
        base.WndProc(ref m);
    }
}
