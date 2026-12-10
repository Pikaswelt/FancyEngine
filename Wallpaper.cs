using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Interop;
using System.Windows.Threading;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;
using WF = System.Windows.Forms;

namespace FancyEngine;

/// <summary>
/// Hintergrund: Bilder werden direkt als Windows-Hintergrund gesetzt (kostet nichts),
/// Videos laufen in einem Fenster hinter den Desktopsymbolen (wie Lively) und pausieren,
/// sobald ein Fenster den Desktop verdeckt.
/// </summary>
public static class WallpaperEngine
{
    public static readonly string[] VideoExt = [".mp4", ".m4v", ".wmv", ".mov", ".avi", ".mkv", ".webm", ".ogv", ".flv", ".ts"];
    public static readonly string[] WebVideoExt = [".webm", ".ogv", ".gif"];
    public static readonly string[] ImageExt = [".jpg", ".jpeg", ".png", ".bmp", ".webp", ".jfif"];
    public static readonly string[] WebExt = [".html", ".htm", ".fancyweb"];

    static readonly System.Collections.Generic.HashSet<string> WebFallbackVideos = new(StringComparer.OrdinalIgnoreCase);

    static IVideoSurface? _window;
    static string? _applied;
    static string? _originalWindowsWallpaper;
    static string? _randomPick;
    static DispatcherTimer? _randomTimer;
    static DispatcherTimer? _scheduleTimer;
    static int _randomTimerMinutes = -1;
    static bool _eventsHooked;

    public static string? ActiveFile => _applied;
    public static string ActiveSourceLabel { get; private set; } = "";

    public static bool IsVideo(string path) => VideoExt.Contains(Path.GetExtension(path).ToLowerInvariant());
    public static bool IsWebVideo(string path) => WebVideoExt.Contains(Path.GetExtension(path).ToLowerInvariant()) || WebFallbackVideos.Contains(path);
    public static void MarkWebVideo(string path) { if (!string.IsNullOrWhiteSpace(path)) WebFallbackVideos.Add(path); }
    public static bool IsImage(string path) => ImageExt.Contains(Path.GetExtension(path).ToLowerInvariant());
    public static bool IsApplicationWallpaper(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        if (Path.GetFileName(path).Equals(SceneWallpaper.ManifestFileName, StringComparison.OrdinalIgnoreCase))
        {
            var m = WebWallpaperWindow.TryReadManifest(path);
            return string.Equals(m?.Type, "application", StringComparison.OrdinalIgnoreCase);
        }
        return false;
    }
    public static bool IsWebOrScene(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        if (IsApplicationWallpaper(path)) return false;
        if (path.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
            path.StartsWith("http://", StringComparison.OrdinalIgnoreCase)) return true;
        if (Path.GetFileName(path).Equals(SceneWallpaper.ManifestFileName, StringComparison.OrdinalIgnoreCase)) return true;
        if (WebExt.Contains(Path.GetExtension(path).ToLowerInvariant())) return true;
        if (IsWebVideo(path)) return true;
        return Directory.Exists(path) && File.Exists(Path.Combine(path, SceneWallpaper.ManifestFileName));
    }

    /// <summary>Falls WPF MediaElement ein Video nicht dekodieren kann (z. B. AV1/HEVC/VP9/10-Bit), automatisch nahtlos an WebView2 übergeben!</summary>
    public static void FallbackToWebVideo(string file)
    {
        if (string.IsNullOrWhiteSpace(file) || !WebFallbackVideos.Add(file)) return;
        Application.Current?.Dispatcher.BeginInvoke(() =>
        {
            if (string.Equals(_applied, file, StringComparison.OrdinalIgnoreCase))
            {
                StopVideo();
                _applied = null;
                Apply();
            }
        });
    }

    public static bool EntryExists(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        if (path.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
            path.StartsWith("http://", StringComparison.OrdinalIgnoreCase)) return true;
        return File.Exists(path) || Directory.Exists(path);
    }

    public static string GetDisplayName(string path)
    {
        if (Path.GetFileName(path).Equals(SceneWallpaper.ManifestFileName, StringComparison.OrdinalIgnoreCase))
        {
            var m = WebWallpaperWindow.TryReadManifest(path);
            if (!string.IsNullOrWhiteSpace(m?.Title)) return m.Title;
            return Path.GetFileName(Path.GetDirectoryName(path) ?? path);
        }
        return Path.GetFileNameWithoutExtension(path);
    }

    public static string? GetKindBadge(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        if (Path.GetFileName(path).Equals(SceneWallpaper.ManifestFileName, StringComparison.OrdinalIgnoreCase))
        {
            var m = WebWallpaperWindow.TryReadManifest(path);
            return m?.Type?.ToLowerInvariant() switch
            {
                "scene" => "SZENE",
                "video-web" => "VIDEO",
                "gif" => "GIF",
                "application" => "APP",
                _ => "WEB"
            };
        }
        if (path.EndsWith(".gif", StringComparison.OrdinalIgnoreCase)) return "GIF";
        if (IsVideo(path)) return "VIDEO";
        if (IsWebOrScene(path)) return "WEB";
        return null;
    }

    public static string? GetPreviewPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        if (Path.GetFileName(path).Equals(SceneWallpaper.ManifestFileName, StringComparison.OrdinalIgnoreCase))
        {
            var dir = Path.GetDirectoryName(path);
            if (dir == null) return null;
            var m = WebWallpaperWindow.TryReadManifest(path);
            if (!string.IsNullOrWhiteSpace(m?.Preview))
            {
                var p = Path.Combine(dir, m.Preview.Replace('/', '\\'));
                if (File.Exists(p)) return p;
            }
            foreach (var f in new[] { "preview.jpg", "preview.png", "preview.webp", "preview.gif" })
            {
                var p = Path.Combine(dir, f);
                if (File.Exists(p)) return p;
            }
            return null;
        }
        return IsWebOrScene(path) ? null : path;
    }

    public static void DeleteFromLibrary(string path)
    {
        try
        {
            if (Path.GetFileName(path).Equals(SceneWallpaper.ManifestFileName, StringComparison.OrdinalIgnoreCase))
            {
                var dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir))
                {
                    var baseDir = Path.GetFullPath(Config.WallpaperDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
                    var fullDir = Path.GetFullPath(dir);
                    if (fullDir.StartsWith(baseDir, StringComparison.OrdinalIgnoreCase) && Directory.Exists(fullDir))
                    {
                        Directory.Delete(fullDir, true);
                        return;
                    }
                }
            }
            if (File.Exists(path)) File.Delete(path);
        }
        catch (Exception ex) { Config.Log(ex); }
    }

    public static WallpaperScheduleEntry? ActiveScheduleEntry(DateTime? forDate = null)
    {
        var s = Config.Current;
        if (!s.WallpaperScheduleEnabled || s.WallpaperSchedules == null || s.WallpaperSchedules.Count == 0)
            return null;
        var today = (forDate ?? DateTime.Today).Date;
        return s.WallpaperSchedules.FirstOrDefault(e => e.Matches(today) && File.Exists(e.File));
    }

    public static string RandomFolderPath()
    {
        var custom = Config.Current.WallpaperRandomFolder;
        return !string.IsNullOrWhiteSpace(custom) && Directory.Exists(custom) ? custom : Config.WallpaperDir;
    }

    public static string[] RandomPool()
    {
        ExampleWallpapers.EnsureSeeded();
        var dir = RandomFolderPath();
        if (!Directory.Exists(dir)) return [];
        try
        {
            var list = Directory.EnumerateFiles(dir)
                .Where(f => IsVideo(f) || IsImage(f) || IsWebOrScene(f))
                .ToList();
            foreach (var sub in Directory.EnumerateDirectories(dir))
            {
                if (Path.GetFileName(sub).StartsWith('.')) continue;
                var mf = Path.Combine(sub, SceneWallpaper.ManifestFileName);
                if (File.Exists(mf)) list.Add(mf);
            }
            return list.ToArray();
        }
        catch (Exception ex) { Config.Log(ex); return []; }
    }

    static string? PickRandomFromPool(string[] pool, string? avoid = null)
    {
        if (pool.Length == 0) return null;
        if (pool.Length == 1) return pool[0];
        var candidates = avoid != null
            ? pool.Where(f => !string.Equals(f, avoid, StringComparison.OrdinalIgnoreCase)).ToArray()
            : pool;
        if (candidates.Length == 0) candidates = pool;
        return candidates[Random.Shared.Next(candidates.Length)];
    }

    /// <summary>Wählt sofort ein neues zufälliges Hintergrundbild/Video aus dem Ordner.</summary>
    public static void NextRandom()
    {
        var pool = RandomPool();
        var next = PickRandomFromPool(pool, _randomPick ?? _applied);
        if (next == null) return;
        _randomPick = next;
        Apply();
        RestartRandomTimer();
    }

    static string? ResolveFile()
    {
        var s = Config.Current;
        if (!s.WallpaperEnabled)
        {
            ActiveSourceLabel = "Aus";
            return null;
        }

        var sched = ActiveScheduleEntry();
        if (sched != null)
        {
            ActiveSourceLabel = string.IsNullOrWhiteSpace(sched.Name)
                ? $"Zeitplan ({sched.DateRangeLabel()})"
                : $"Zeitplan: {sched.Name}";
            return sched.File;
        }

        if (s.WallpaperRandomEnabled)
        {
            var pool = RandomPool();
            if (pool.Length > 0)
            {
                if (string.IsNullOrEmpty(_randomPick) ||
                    !pool.Any(f => string.Equals(f, _randomPick, StringComparison.OrdinalIgnoreCase)))
                {
                    _randomPick = PickRandomFromPool(pool, _applied);
                }
                if (_randomPick != null)
                {
                    ActiveSourceLabel = "Zufall";
                    return _randomPick;
                }
            }
        }
        else
        {
            _randomPick = null;
        }

        if (!string.IsNullOrWhiteSpace(s.WallpaperFile) && EntryExists(s.WallpaperFile))
        {
            ActiveSourceLabel = "Manuell";
            return s.WallpaperFile;
        }

        ActiveSourceLabel = "";
        return null;
    }

    static void SyncTimers()
    {
        if (!_eventsHooked)
        {
            _eventsHooked = true;
            Microsoft.Win32.SystemEvents.TimeChanged += OnSystemTimeOrPower;
            Microsoft.Win32.SystemEvents.PowerModeChanged += OnPowerModeChanged;
        }

        var s = Config.Current;
        bool needSchedule = s.WallpaperEnabled && s.WallpaperScheduleEnabled && s.WallpaperSchedules.Any(e => e.Enabled);
        if (needSchedule)
        {
            if (_scheduleTimer == null)
            {
                _scheduleTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMinutes(1) };
                _scheduleTimer.Tick += (_, _) =>
                {
                    if (App.Exiting) return;
                    var resolved = ResolveFile();
                    if (!string.Equals(resolved, _applied, StringComparison.OrdinalIgnoreCase))
                        Apply();
                };
            }
            if (!_scheduleTimer.IsEnabled) _scheduleTimer.Start();
        }
        else
        {
            _scheduleTimer?.Stop();
        }

        int mins = (s.WallpaperEnabled && s.WallpaperRandomEnabled) ? Math.Max(0, s.WallpaperRandomIntervalMinutes) : 0;
        if (mins > 0)
        {
            if (_randomTimer == null || _randomTimerMinutes != mins)
            {
                _randomTimer?.Stop();
                _randomTimerMinutes = mins;
                _randomTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMinutes(mins) };
                _randomTimer.Tick += (_, _) =>
                {
                    if (App.Exiting || App.Current.IsLocked) return;
                    if (ActiveScheduleEntry() != null) return;
                    NextRandom();
                };
                _randomTimer.Start();
            }
            else if (!_randomTimer.IsEnabled)
            {
                _randomTimer.Start();
            }
        }
        else
        {
            _randomTimer?.Stop();
            _randomTimerMinutes = 0;
        }
    }

    static void RestartRandomTimer()
    {
        if (_randomTimer != null && _randomTimer.IsEnabled)
        {
            _randomTimer.Stop();
            _randomTimer.Start();
        }
    }

    static void OnSystemTimeOrPower(object? sender, EventArgs e)
    {
        Application.Current?.Dispatcher.BeginInvoke(Apply);
    }

    static void OnPowerModeChanged(object? sender, Microsoft.Win32.PowerModeChangedEventArgs e)
    {
        if (e.Mode == Microsoft.Win32.PowerModes.Resume)
            Application.Current?.Dispatcher.BeginInvoke(Apply);
    }

    public static void Apply()
    {
        SyncTimers();
        var file = ResolveFile();
        if (string.IsNullOrWhiteSpace(file) || !EntryExists(file))
        {
            StopVideo();
            if (!Config.Current.WallpaperEnabled && _applied != null && IsImage(_applied) &&
                !string.IsNullOrWhiteSpace(_originalWindowsWallpaper) && File.Exists(_originalWindowsWallpaper))
            {
                Native.SystemParametersInfo(0x0014, 0, _originalWindowsWallpaper, 0x01 | 0x02);
            }
            _applied = null;
            return;
        }

        if (IsApplicationWallpaper(file))
        {
            if (_window is not AppWallpaperWindow)
            {
                StopVideo();
                _window = new AppWallpaperWindow();
                _window.Closed += OnWindowClosed;
                if (_window is Window w) w.Show();
            }
            _window.Play(file, EffectiveMuted(), Math.Clamp(Config.Current.WallpaperVolume, 0, 1));
            _applied = file;
            WallpaperAudioDucking.Sync(hasVideo: true);
            return;
        }

        if (IsWebOrScene(file))
        {
            if (_window is not WebWallpaperWindow)
            {
                StopVideo();
                _window = new WebWallpaperWindow();
                _window.Closed += OnWindowClosed;
                if (_window is Window w) w.Show();
            }
            _window.Play(file, EffectiveMuted(), Math.Clamp(Config.Current.WallpaperVolume, 0, 1));
            _applied = file;
            WallpaperAudioDucking.Sync(hasVideo: true);
            return;
        }

        if (IsImage(file))
        {
            StopVideo();
            if (!string.Equals(_applied, file, StringComparison.OrdinalIgnoreCase))
            {
                if (_originalWindowsWallpaper == null)
                {
                    var sb = new System.Text.StringBuilder(512);
                    Native.GetDeskWallpaper(sb);
                    var cur = sb.ToString().Trim();
                    if (!string.IsNullOrWhiteSpace(cur) && File.Exists(cur) &&
                        !string.Equals(cur, file, StringComparison.OrdinalIgnoreCase))
                        _originalWindowsWallpaper = cur;
                }
                // SPI_SETDESKWALLPAPER, dauerhaft speichern + Änderung melden
                Native.SystemParametersInfo(0x0014, 0, file, 0x01 | 0x02);
                _applied = file;
                if (Config.Current.SyncWindowsLockScreen && string.IsNullOrWhiteSpace(Config.Current.WallpaperPath))
                    _ = WindowsLockScreen.ApplyAsync(file);
            }
            return;
        }

        if (IsVideo(file))
        {
            if (_window is WebWallpaperWindow or AppWallpaperWindow) StopVideo();
            if (_window == null)
            {
                // Fest im Desktop: echtes Kindfenster unter den Symbolen, sonst eigenes Fenster ganz unten
                _window = (DesktopLayer.CanEmbed ? (IVideoSurface?)EmbeddedVideo.TryCreate() : null) ?? new VideoWallpaperWindow();
                _window.Closed += OnWindowClosed;
                if (_window is Window w) w.Show();
            }
            bool changed = !string.Equals(_applied, file, StringComparison.OrdinalIgnoreCase);
            _window.Play(file, EffectiveMuted(), Math.Clamp(Config.Current.WallpaperVolume, 0, 1));
            _applied = file;
            WallpaperAudioDucking.Sync(hasVideo: true);
            if (changed && Config.Current.SyncWindowsLockScreen && string.IsNullOrWhiteSpace(Config.Current.WallpaperPath))
                _ = WindowsLockScreen.ApplyAsync(file);
        }
    }

    public static bool EffectiveMuted()
    {
        var s = Config.Current;
        if (s.WallpaperMuted) return true;
        if (s.WallpaperAutoMuteOnAudio && WallpaperAudioDucking.OtherAudioActive) return true;
        return false;
    }

    /// <summary>Aktualisiert Lautstärke & Stummschaltung sofort, ohne das Video neu zu starten.</summary>
    public static void UpdateAudio()
    {
        if (_window == null) return;
        _window.SetAudio(EffectiveMuted(), Math.Clamp(Config.Current.WallpaperVolume, 0, 1));
        WallpaperAudioDucking.Sync(hasVideo: true);
    }

    /// <summary>Speichert geänderte Wallpaper-Engine-Benutzereigenschaften in fancy.wallpaper.json und überträgt sie live.</summary>
    public static void UpdateUserProperties(string manifestPath, string userPropertiesJson)
    {
        try
        {
            var m = WebWallpaperWindow.TryReadManifest(manifestPath);
            if (m == null) return;
            m.UserPropertiesJson = userPropertiesJson;
            File.WriteAllText(manifestPath, System.Text.Json.JsonSerializer.Serialize(m, new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
            if (_window is WebWallpaperWindow web && string.Equals(_applied, manifestPath, StringComparison.OrdinalIgnoreCase))
                web.ApplyUserPropertiesOverride(manifestPath);
        }
        catch (Exception ex) { Config.Log(ex); }
    }

    static void StopVideo()
    {
        WallpaperAudioDucking.Sync(hasVideo: false);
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

    public static void Shutdown()
    {
        _randomTimer?.Stop();
        _scheduleTimer?.Stop();
        if (_eventsHooked)
        {
            _eventsHooked = false;
            Microsoft.Win32.SystemEvents.TimeChanged -= OnSystemTimeOrPower;
            Microsoft.Win32.SystemEvents.PowerModeChanged -= OnPowerModeChanged;
        }
        StopVideo();
        WallpaperAudioDucking.Shutdown();
        ParityLog.FlushAll();
    }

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
        ExampleWallpapers.EnsureSeeded();
        if (!Directory.Exists(Config.WallpaperDir)) return [];
        var list = Directory.EnumerateFiles(Config.WallpaperDir)
            .Where(f => IsVideo(f) || IsImage(f) || IsWebOrScene(f))
            .ToList();
        foreach (var sub in Directory.EnumerateDirectories(Config.WallpaperDir))
        {
            if (Path.GetFileName(sub).StartsWith('.')) continue;
            var mf = Path.Combine(sub, SceneWallpaper.ManifestFileName);
            if (File.Exists(mf)) list.Add(mf);
        }
        return list.OrderByDescending(File.GetLastWriteTime).ToArray();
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
    string? _currentFile;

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
        _video.MediaFailed += (_, e) =>
        {
            Config.Log(e.ErrorException);
            if (_currentFile != null)
            {
                ParityLog.RecordRuntime(_currentFile, "ERROR", "VIDEO", "VIDEO_MEDIA_FAILED", "WPF MediaElement konnte Video nicht decodieren — Wechsel auf WebView2-Video-Fallback.", details: e.ErrorException?.Message);
                WallpaperEngine.FallbackToWebVideo(_currentFile);
            }
        };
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
            DesktopLayer.LockZOrder(this, noActivate: true);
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
                Item("Zufälligen Hintergrund wechseln", () => WallpaperEngine.NextRandom()),
                Item("Widgets anordnen", () => App.Current.SetEditMode(true)),
                Item("FancyEngine-Einstellungen", () => App.Current.OpenSettings()),
                new Separator(),
                Item("Anzeigeeinstellungen", () => Launch.Start("ms-settings:display")),
                Item("Personalisieren", () => Launch.Start("ms-settings:personalization")),
            }
        };
    }

    public void Play(string file, bool muted, double volume)
    {
        _currentFile = file;
        _video.IsMuted = muted;
        _video.Volume = Math.Clamp(volume, 0, 1);
        var uri = new Uri(Path.GetFullPath(file), UriKind.Absolute);
        if (_video.Source != uri)
        {
            Background = WallpaperPoster.Brush(file); // Standbild, bis das erste Videobild da ist – nie schwarz
            _video.Source = uri;
        }
        if (!ShouldPause()) { _video.Play(); _paused = false; WallpaperPoster.CaptureLater(_video, file); }
        else { _video.Pause(); _paused = true; }
    }

    public void SetAudio(bool muted, double volume)
    {
        _video.IsMuted = muted;
        _video.Volume = Math.Clamp(volume, 0, 1);
    }

    static bool ShouldPause()
    {
        var s = Config.Current;
        return (DesktopLayer.Covered && s.WallpaperPauseWhenCovered) ||
               (s.WallpaperPauseOnBatterySaver && Native.BatterySaverOn());
    }

    // Nichts zu sehen oder Energiesparmodus -> Video anhalten (spart GPU/CPU wie bei Lively)
    void OnCovered(bool _)
    {
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(UpdatePause); return; }
        UpdatePause();
    }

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
    public static Brush Brush(string video, bool applyToDesktop = true)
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
                if (applyToDesktop) EnsureWindowsWallpaper(p);
                return b;
            }
        }
        catch (Exception ex) { Config.Log(ex); }
        return Brushes.Black;
    }

    /// <summary>Kurz nach dem Abspielstart ein Bild aus dem Video sichern (nur einmal pro Video).</summary>
    public static void CaptureLater(MediaElement video, string file, bool applyToDesktop = true)
    {
        if (_armedFor == file) return;
        try { if (File.Exists(PathFor(file))) { _armedFor = file; return; } } catch { return; }
        _armedFor = file;
        var t = new DispatcherTimer(DispatcherPriority.Background, video.Dispatcher) { Interval = TimeSpan.FromSeconds(1.5) };
        t.Tick += (_, _) => { t.Stop(); if (!Capture(video, file, applyToDesktop)) _armedFor = null; };
        t.Start();
    }

    static bool Capture(MediaElement video, string file, bool applyToDesktop)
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
            if (applyToDesktop) EnsureWindowsWallpaper(path);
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
    void Play(string file, bool muted, double volume);
    void SetAudio(bool muted, double volume);
    void Close();
    event EventHandler? Closed;
}

/// <summary>
/// Erkennt, ob eine andere App (Spotify, Spiel, Browser) gerade Ton abspielt oder Vollbild aktiv ist,
/// und schaltet den Video-Hintergrund-Ton automatisch stumm. Läuft nur, wenn Video-Ton aktiv ist.
/// </summary>
internal static class WallpaperAudioDucking
{
    static readonly object PidLock = new();
    static readonly System.Collections.Generic.HashSet<uint> ExtraOwnRoots = new();
    static DispatcherTimer? _timer;
    static MMDeviceEnumerator? _enum;
    static long _lastOtherAudioTick;

    public static bool OtherAudioActive { get; private set; }

    public static void RegisterOwnPid(uint pid)
    {
        if (pid == 0) return;
        lock (PidLock) ExtraOwnRoots.Add(pid);
    }

    public static void UnregisterOwnPid(uint pid)
    {
        if (pid == 0) return;
        lock (PidLock) ExtraOwnRoots.Remove(pid);
    }

    public static void Sync(bool hasVideo)
    {
        var s = Config.Current;
        bool need = hasVideo && !s.WallpaperMuted && s.WallpaperAutoMuteOnAudio;
        if (!need)
        {
            _timer?.Stop();
            if (OtherAudioActive)
            {
                OtherAudioActive = false;
            }
            return;
        }

        if (_timer == null)
        {
            _timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(500) };
            _timer.Tick += (_, _) => Check();
        }
        if (!_timer.IsEnabled)
        {
            Check();
            _timer.Start();
        }
    }

    static void Check()
    {
        if (App.Exiting) { _timer?.Stop(); return; }
        bool busy = DesktopLayer.ForegroundIsFullscreen() || DetectOtherAudioSession();
        long now = Environment.TickCount64;
        if (busy) _lastOtherAudioTick = now;

        // 1,6 s Nachlauf, damit zwischen zwei Spotify-Songs nicht kurz der Wallpaper-Ton aufblitzt
        bool active = busy || (now - _lastOtherAudioTick < 1600 && _lastOtherAudioTick != 0);
        if (active != OtherAudioActive)
        {
            OtherAudioActive = active;
            WallpaperEngine.UpdateAudio();
        }
    }

    static bool DetectOtherAudioSession()
    {
        try
        {
            _enum ??= new MMDeviceEnumerator();
            using var dev = _enum.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
            var sessions = dev.AudioSessionManager.Sessions;
            try
            {
                uint[] extra;
                lock (PidLock) extra = ExtraOwnRoots.ToArray();
                // Eigene Prozess-Hierarchie inkl. WebView2-BrowserProcessId & App-Wallpaper-Child ausschließen!
                var ownPids = Native.GetOwnProcessTreePids(extra);
                for (int i = 0; i < sessions.Count; i++)
                {
                    var ses = sessions[i];
                    try
                    {
                        if (ses.State != AudioSessionState.AudioSessionStateActive) continue;
                        if (ses.IsSystemSoundsSession) continue;
                        uint pid = ses.GetProcessID;
                        if (pid == 0 || ownPids.Contains(pid)) continue;
                        if (ses.SimpleAudioVolume.Mute) continue;
                        if (ses.AudioMeterInformation.MasterPeakValue > 0.002f) return true;
                    }
                    finally
                    {
                        (ses as IDisposable)?.Dispose();
                    }
                }
            }
            finally
            {
                (sessions as IDisposable)?.Dispose();
            }
        }
        catch { }
        return false;
    }

    public static void Shutdown()
    {
        _timer?.Stop();
        try { _enum?.Dispose(); } catch { }
        _enum = null;
    }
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
    string? _currentFile;
    public event EventHandler? Closed;

    EmbeddedVideo(DesktopLayer.EmbedTarget target)
    {
        var b = Native.PrimaryScreenBounds();
        // Multi-Monitor-Koordinaten sauber in Client-Koordinaten des Desktop-Hosts umrechnen!
        var pt = new Native.POINT { x = b.Left, y = b.Top };
        Native.ScreenToClient(target.Parent, ref pt);
        var localRect = new System.Drawing.Rectangle(pt.x, pt.y, b.Width, b.Height);

        _host = new LayeredHost(target.Parent, localRect, useLayered: target.Is24H2);
        _host.Destroyed += Finish; // Explorer neu gestartet -> Fenster ist mit dem Desktop verschwunden
        DesktopLayer.DetachInput(target.Parent);
        var p = new HwndSourceParameters("FancyEngine Video")
        {
            ParentWindow = _host.Handle,
            WindowStyle = Native.WS_CHILD | 0x10000000 /* WS_VISIBLE */,
            PositionX = 0, PositionY = 0, Width = b.Width, Height = b.Height,
        };
        _root = new Grid { Background = Brushes.Black, Children = { _video } };
        _src = new HwndSource(p) { RootVisual = _root };

        _video.MediaEnded += (_, _) => { _video.Position = TimeSpan.Zero; _video.Play(); };
        _video.MediaFailed += (_, e) =>
        {
            Config.Log(e.ErrorException);
            if (_currentFile != null)
            {
                ParityLog.RecordRuntime(_currentFile, "ERROR", "VIDEO", "VIDEO_MEDIA_FAILED", "WPF MediaElement konnte Video nicht decodieren — Wechsel auf WebView2-Video-Fallback.", details: e.ErrorException?.Message);
                WallpaperEngine.FallbackToWebVideo(_currentFile);
            }
        };
        DesktopLayer.CoveredChanged += OnCovered;
        Microsoft.Win32.SystemEvents.PowerModeChanged += OnPower;
        DesktopLayer.KeepBelowIcons(_host.Handle);
    }

    public static EmbeddedVideo? TryCreate()
    {
        var target = DesktopLayer.EmbedHostTarget();
        if (target == null) return null;
        try { return new EmbeddedVideo(target); }
        catch (Exception ex) { Config.Log(ex); return null; }
    }

    public void Play(string file, bool muted, double volume)
    {
        _currentFile = file;
        _video.IsMuted = muted;
        _video.Volume = Math.Clamp(volume, 0, 1);
        var uri = new Uri(Path.GetFullPath(file), UriKind.Absolute);
        if (_video.Source != uri)
        {
            _root.Background = WallpaperPoster.Brush(file); // Standbild, bis das erste Videobild da ist – nie schwarz
            _video.Source = uri;
        }
        UpdatePause(force: true);
    }

    public void SetAudio(bool muted, double volume)
    {
        _video.IsMuted = muted;
        _video.Volume = Math.Clamp(volume, 0, 1);
    }

    static bool ShouldPause()
    {
        var s = Config.Current;
        return (DesktopLayer.Covered && s.WallpaperPauseWhenCovered) ||
               (s.WallpaperPauseOnBatterySaver && Native.BatterySaverOn());
    }

    void OnCovered(bool _)
    {
        if (!_video.Dispatcher.CheckAccess()) { _video.Dispatcher.BeginInvoke(() => UpdatePause()); return; }
        UpdatePause();
    }

    void UpdatePause(bool force = false)
    {
        if (_closed) return;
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

    public LayeredHost(IntPtr parent, System.Drawing.Rectangle b, bool useLayered = true)
    {
        CreateHandle(new WF.CreateParams
        {
            Caption = "FancyEngine Wallpaper", Parent = parent,
            X = b.X, Y = b.Y, Width = b.Width, Height = b.Height,
            Style = Native.WS_CHILD | 0x10000000 /* WS_VISIBLE */ | 0x04000000 /* WS_CLIPSIBLINGS */ | 0x02000000 /* WS_CLIPCHILDREN */,
            ExStyle = (useLayered ? Native.WS_EX_LAYERED : 0) | Native.WS_EX_NOACTIVATE | Native.WS_EX_TOOLWINDOW,
        });
        if (useLayered)
            Native.SetLayeredWindowAttributes(Handle, 0, 255, 0x2 /* LWA_ALPHA */);
    }

    protected override void WndProc(ref WF.Message m)
    {
        if (m.Msg == 0x0002 /* WM_DESTROY */) Destroyed?.Invoke();
        base.WndProc(ref m);
    }
}
