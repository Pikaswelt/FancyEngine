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
/// Bilder und GIFs werden direkt aus der Originaldatei hinter den Desktopsymbolen angezeigt.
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

    const string SpanSurfaceKey = "__span__";

    sealed class SurfaceSlot
    {
        public string Key { get; init; } = "";
        public IVideoSurface? Window;
        public string? AppliedFile;
        public string SourceLabel = "";
        public System.Drawing.Rectangle Bounds;
        public bool IsPrimary;
        public bool Muted = true;
        public double Volume = 0.65;
        public string? RandomPick;
        public DispatcherTimer? RandomTimer;
        public int RandomTimerMinutes;
    }

    static readonly System.Collections.Generic.Dictionary<string, SurfaceSlot> Surfaces = new(StringComparer.OrdinalIgnoreCase);
    static string? _primaryRandomPick;
    static DispatcherTimer? _primaryRandomTimer;
    static DispatcherTimer? _scheduleTimer;
    static int _primaryRandomTimerMinutes = -1;
    static bool _eventsHooked;

    public static string? ActiveFile
    {
        get
        {
            if (Surfaces.TryGetValue(SpanSurfaceKey, out var span) && span.AppliedFile != null)
                return span.AppliedFile;
            var primary = MonitorHelper.PrimaryMonitor().DeviceName;
            return Surfaces.TryGetValue(primary, out var slot) ? slot.AppliedFile : null;
        }
    }

    public static string ActiveSourceLabel
    {
        get
        {
            if (Surfaces.TryGetValue(SpanSurfaceKey, out var span) && !string.IsNullOrEmpty(span.SourceLabel))
                return span.SourceLabel;
            var primary = MonitorHelper.PrimaryMonitor().DeviceName;
            return Surfaces.TryGetValue(primary, out var slot) ? slot.SourceLabel : "";
        }
    }

    public static string? GetActiveFile(string? monitorId)
    {
        if (string.Equals(Config.Current.MonitorLayoutMode, "span", StringComparison.OrdinalIgnoreCase))
            return Surfaces.TryGetValue(SpanSurfaceKey, out var span) ? span.AppliedFile : null;
        var mon = MonitorHelper.ResolveMonitor(monitorId);
        return Surfaces.TryGetValue(mon.DeviceName, out var slot) ? slot.AppliedFile : null;
    }

    public static string GetActiveSourceLabel(string? monitorId)
    {
        if (string.Equals(Config.Current.MonitorLayoutMode, "span", StringComparison.OrdinalIgnoreCase))
            return Surfaces.TryGetValue(SpanSurfaceKey, out var span) ? span.SourceLabel : "";
        var mon = MonitorHelper.ResolveMonitor(monitorId);
        return Surfaces.TryGetValue(mon.DeviceName, out var slot) ? slot.SourceLabel : "";
    }

    public static bool IsVideo(string path) => VideoExt.Contains(Path.GetExtension(path).ToLowerInvariant());
    public static bool IsWebVideo(string path) => WebVideoExt.Contains(Path.GetExtension(path).ToLowerInvariant()) || WebFallbackVideos.Contains(path);
    public static void MarkWebVideo(string path) { if (!string.IsNullOrWhiteSpace(path)) WebFallbackVideos.Add(path); }
    public static bool IsImage(string path) => ImageExt.Contains(Path.GetExtension(path).ToLowerInvariant());
    // Render original bytes in the existing image surface, bypassing the Windows JPEG cache.
    public static bool IsDirectImage(string path) =>
        IsImage(path) || path.EndsWith(".gif", StringComparison.OrdinalIgnoreCase);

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
            bool any = false;
            foreach (var slot in Surfaces.Values.ToList())
            {
                if (string.Equals(slot.AppliedFile, file, StringComparison.OrdinalIgnoreCase))
                {
                    StopSlotWindow(slot);
                    slot.AppliedFile = null;
                    any = true;
                }
            }
            if (any) Apply();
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
        if (Path.GetFileName(path) == AppBackdrops.DefaultFileName) return "Alpenlicht";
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
        if (IsDirectImage(path) && File.Exists(path)) return path;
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

    public static string RandomFolderPath(string? customFolder = null)
    {
        var custom = customFolder ?? Config.Current.WallpaperRandomFolder;
        return !string.IsNullOrWhiteSpace(custom) && Directory.Exists(custom) ? custom : Config.WallpaperDir;
    }

    public static string[] RandomPool(string? customFolder = null)
    {
        ExampleWallpapers.EnsureSeeded();
        var dir = RandomFolderPath(customFolder);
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

    /// <summary>Wählt sofort ein neues zufälliges Hintergrundbild/Video aus dem Ordner (optional für einen bestimmten Monitor).</summary>
    public static void NextRandom(string? monitorId = null)
    {
        var primary = MonitorHelper.PrimaryMonitor();
        if (string.IsNullOrWhiteSpace(monitorId) || MonitorHelper.SameMonitor(monitorId, primary.DeviceName))
        {
            var pool = RandomPool();
            var next = PickRandomFromPool(pool, _primaryRandomPick ?? ActiveFile);
            if (next == null) return;
            _primaryRandomPick = next;
            Apply();
            RestartRandomTimer();
            return;
        }

        var mon = MonitorHelper.ResolveMonitor(monitorId);
        var prof = Config.Current.Monitor(mon.DeviceName, mon.IsPrimary);
        var slot = GetOrCreateSlot(mon.DeviceName, mon.Bounds, mon.IsPrimary);
        var secPool = RandomPool(prof.WallpaperRandomFolder);
        var secNext = PickRandomFromPool(secPool, slot.RandomPick ?? slot.AppliedFile);
        if (secNext == null) return;
        slot.RandomPick = secNext;
        Apply();
        if (slot.RandomTimer != null && slot.RandomTimer.IsEnabled)
        {
            slot.RandomTimer.Stop();
            slot.RandomTimer.Start();
        }
    }

    static SurfaceSlot GetOrCreateSlot(string key, System.Drawing.Rectangle bounds, bool isPrimary)
    {
        if (!Surfaces.TryGetValue(key, out var slot))
            Surfaces[key] = slot = new SurfaceSlot { Key = key };
        slot.Bounds = bounds;
        slot.IsPrimary = isPrimary;
        return slot;
    }

    static (string? File, string Source) ResolvePrimaryFile()
    {
        var s = Config.Current;
        var primary = MonitorHelper.PrimaryMonitor();
        var primaryProfile = s.Monitor(primary.DeviceName, isPrimary: true);
        if (primaryProfile.IsOff || !s.WallpaperEnabled ||
            string.Equals(primaryProfile.WallpaperSource, "none", StringComparison.OrdinalIgnoreCase))
        {
            return (null, "Aus");
        }

        var sched = ActiveScheduleEntry();
        if (sched != null)
        {
            var label = string.IsNullOrWhiteSpace(sched.Name)
                ? $"Zeitplan ({sched.DateRangeLabel()})"
                : $"Zeitplan: {sched.Name}";
            return (sched.File, label);
        }

        if (s.WallpaperRandomEnabled)
        {
            var pool = RandomPool();
            if (pool.Length > 0)
            {
                if (string.IsNullOrEmpty(_primaryRandomPick) ||
                    !pool.Any(f => string.Equals(f, _primaryRandomPick, StringComparison.OrdinalIgnoreCase)))
                {
                    _primaryRandomPick = PickRandomFromPool(pool, ActiveFile);
                }
                if (_primaryRandomPick != null)
                    return (_primaryRandomPick, "Zufall");
            }
        }
        else
        {
            _primaryRandomPick = null;
        }

        if (!string.IsNullOrWhiteSpace(s.WallpaperFile) && EntryExists(s.WallpaperFile))
            return (s.WallpaperFile, "Manuell");

        return (null, "");
    }

    static (string? File, string Source) ResolveSecondaryFile(SurfaceSlot slot, MonitorProfile prof, string? primaryFile)
    {
        if (prof.IsOff || string.Equals(prof.WallpaperSource, "none", StringComparison.OrdinalIgnoreCase))
            return (null, "Aus");

        if (string.Equals(prof.WallpaperSource, "clone", StringComparison.OrdinalIgnoreCase))
            return (primaryFile, string.IsNullOrWhiteSpace(primaryFile) ? "Aus" : "Geklont");

        if (prof.WallpaperRandomEnabled)
        {
            var pool = RandomPool(prof.WallpaperRandomFolder);
            if (pool.Length > 0)
            {
                if (string.IsNullOrEmpty(slot.RandomPick) ||
                    !pool.Any(f => string.Equals(f, slot.RandomPick, StringComparison.OrdinalIgnoreCase)))
                {
                    slot.RandomPick = PickRandomFromPool(pool, slot.AppliedFile);
                }
                if (slot.RandomPick != null)
                    return (slot.RandomPick, "Zufall");
            }
        }
        else
        {
            slot.RandomPick = null;
        }

        if (!string.IsNullOrWhiteSpace(prof.WallpaperFile) && EntryExists(prof.WallpaperFile))
            return (prof.WallpaperFile, "Manuell");

        return (null, "");
    }

    static void SyncTimers()
    {
        if (!_eventsHooked)
        {
            _eventsHooked = true;
            Microsoft.Win32.SystemEvents.TimeChanged += OnSystemTimeOrPower;
            Microsoft.Win32.SystemEvents.PowerModeChanged += OnPowerModeChanged;
            Microsoft.Win32.SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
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
                    var (resolved, _) = ResolvePrimaryFile();
                    if (!string.Equals(resolved, ActiveFile, StringComparison.OrdinalIgnoreCase))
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
            if (_primaryRandomTimer == null || _primaryRandomTimerMinutes != mins)
            {
                _primaryRandomTimer?.Stop();
                _primaryRandomTimerMinutes = mins;
                _primaryRandomTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMinutes(mins) };
                _primaryRandomTimer.Tick += (_, _) =>
                {
                    if (App.Exiting || App.Current.IsLocked) return;
                    if (ActiveScheduleEntry() != null) return;
                    NextRandom();
                };
                _primaryRandomTimer.Start();
            }
            else if (!_primaryRandomTimer.IsEnabled)
            {
                _primaryRandomTimer.Start();
            }
        }
        else
        {
            _primaryRandomTimer?.Stop();
            _primaryRandomTimerMinutes = 0;
        }

        // Pro-Monitor-Zufallstimer für Nebenmonitore im per-monitor Modus
        bool perMon = string.Equals(s.MonitorLayoutMode, "per-monitor", StringComparison.OrdinalIgnoreCase);
        foreach (var mon in MonitorHelper.GetMonitors())
        {
            if (mon.IsPrimary) continue;
            var prof = s.Monitor(mon.DeviceName, isPrimary: false);
            int secMins = perMon && !prof.IsOff &&
                          string.Equals(prof.WallpaperSource, "custom", StringComparison.OrdinalIgnoreCase) &&
                          prof.WallpaperRandomEnabled
                ? Math.Max(0, prof.WallpaperRandomIntervalMinutes)
                : 0;
            if (Surfaces.TryGetValue(mon.DeviceName, out var slot))
                SyncSlotRandomTimer(slot, mon.DeviceName, secMins);
            else if (secMins > 0)
                SyncSlotRandomTimer(GetOrCreateSlot(mon.DeviceName, mon.Bounds, false), mon.DeviceName, secMins);
        }
    }

    static void SyncSlotRandomTimer(SurfaceSlot slot, string deviceName, int mins)
    {
        if (mins > 0)
        {
            if (slot.RandomTimer == null || slot.RandomTimerMinutes != mins)
            {
                slot.RandomTimer?.Stop();
                slot.RandomTimerMinutes = mins;
                slot.RandomTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMinutes(mins) };
                slot.RandomTimer.Tick += (_, _) =>
                {
                    if (App.Exiting || App.Current.IsLocked) return;
                    NextRandom(deviceName);
                };
                slot.RandomTimer.Start();
            }
            else if (!slot.RandomTimer.IsEnabled)
            {
                slot.RandomTimer.Start();
            }
        }
        else
        {
            slot.RandomTimer?.Stop();
            slot.RandomTimerMinutes = 0;
        }
    }

    static void RestartRandomTimer()
    {
        if (_primaryRandomTimer != null && _primaryRandomTimer.IsEnabled)
        {
            _primaryRandomTimer.Stop();
            _primaryRandomTimer.Start();
        }
    }

    static void OnSystemTimeOrPower(object? sender, EventArgs e)
    {
        Application.Current?.Dispatcher.BeginInvoke(Apply);
    }

    static void OnDisplaySettingsChanged(object? sender, EventArgs e)
    {
        Application.Current?.Dispatcher.BeginInvoke(() =>
        {
            if (App.Exiting) return;
            Apply();
            App.Current.ApplySettings();
        });
    }

    static void OnPowerModeChanged(object? sender, Microsoft.Win32.PowerModeChangedEventArgs e)
    {
        if (e.Mode == Microsoft.Win32.PowerModes.Resume)
            Application.Current?.Dispatcher.BeginInvoke(Apply);
    }

    public static void Apply()
    {
        SyncTimers();
        var s = Config.Current;
        var monitors = MonitorHelper.GetMonitors();
        var layout = (s.MonitorLayoutMode ?? "per-monitor").ToLowerInvariant();
        var (primaryFile, primarySource) = ResolvePrimaryFile();
        var activeKeys = new System.Collections.Generic.HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (layout == "span")
        {
            activeKeys.Add(SpanSurfaceKey);
            var vBounds = MonitorHelper.VirtualScreenBounds();
            var slot = GetOrCreateSlot(SpanSurfaceKey, vBounds, isPrimary: true);
            ApplyToSlot(slot, primaryFile, primarySource, vBounds, isPrimary: true,
                EffectiveMuted(), Math.Clamp(s.WallpaperVolume, 0, 1));
        }
        else
        {
            foreach (var mon in monitors)
            {
                activeKeys.Add(mon.DeviceName);
                var prof = s.Monitor(mon.DeviceName, mon.IsPrimary);
                var slot = GetOrCreateSlot(mon.DeviceName, mon.Bounds, mon.IsPrimary);

                string? file;
                string source;
                bool muted;
                double volume;

                if (layout == "clone")
                {
                    if (prof.IsOff)
                    {
                        file = null;
                        source = "Aus";
                    }
                    else
                    {
                        file = primaryFile;
                        source = mon.IsPrimary ? primarySource : (string.IsNullOrWhiteSpace(primaryFile) ? "Aus" : "Geklont");
                    }
                    muted = mon.IsPrimary ? EffectiveMuted() : true;
                    volume = Math.Clamp(s.WallpaperVolume, 0, 1);
                }
                else // per-monitor
                {
                    if (mon.IsPrimary)
                    {
                        file = primaryFile;
                        source = primarySource;
                        muted = EffectiveMuted();
                        volume = Math.Clamp(s.WallpaperVolume, 0, 1);
                    }
                    else
                    {
                        (file, source) = ResolveSecondaryFile(slot, prof, primaryFile);
                        muted = EffectiveMutedForMonitor(prof);
                        volume = Math.Clamp(prof.WallpaperVolume ?? s.WallpaperVolume, 0, 1);
                    }
                }

                ApplyToSlot(slot, file, source, mon.Bounds, mon.IsPrimary, muted, volume);
            }
        }

        // Getrennte Monitore / alten Span-Slot sauber schließen
        foreach (var key in Surfaces.Keys.Where(k => !activeKeys.Contains(k)).ToList())
        {
            var old = Surfaces[key];
            old.RandomTimer?.Stop();
            StopSlotWindow(old);
            Surfaces.Remove(key);
        }

        bool anyUnmutedMedia = Surfaces.Values.Any(sl => sl.Window != null && !IsSilentImageSlot(sl) && !IsSlotConfigMuted(sl));
        WallpaperAudioDucking.Sync(hasVideo: anyUnmutedMedia);
    }

    static bool IsSilentImageSlot(SurfaceSlot slot) =>
        slot.Window is ImageWallpaperWindow ||
        (slot.AppliedFile != null && IsDirectImage(slot.AppliedFile) && File.Exists(slot.AppliedFile));

    static bool IsSlotConfigMuted(SurfaceSlot slot)
    {
        var s = Config.Current;
        if (slot.IsPrimary || string.Equals(slot.Key, SpanSurfaceKey, StringComparison.OrdinalIgnoreCase))
            return s.WallpaperMuted;
        if (string.Equals(s.MonitorLayoutMode, "clone", StringComparison.OrdinalIgnoreCase))
            return true;
        var prof = s.Monitor(slot.Key, isPrimary: false);
        return prof.WallpaperMuted ?? true;
    }

    static void ApplyToSlot(SurfaceSlot slot, string? file, string sourceLabel, System.Drawing.Rectangle bounds,
        bool isPrimary, bool muted, double volume)
    {
        slot.Bounds = bounds;
        slot.IsPrimary = isPrimary;
        slot.SourceLabel = sourceLabel;
        slot.Muted = muted;
        slot.Volume = volume;

        if (string.IsNullOrWhiteSpace(file) || !EntryExists(file))
        {
            StopSlotWindow(slot);
            slot.AppliedFile = null;
            return;
        }

        if (IsApplicationWallpaper(file))
        {
            if (slot.Window is not AppWallpaperWindow)
            {
                StopSlotWindow(slot);
                slot.Window = new AppWallpaperWindow(bounds, isPrimary);
                slot.Window.Closed += OnWindowClosed;
                if (slot.Window is Window w) w.Show();
            }
            else
            {
                slot.Window.UpdateBounds(bounds);
            }
            slot.Window.Play(file, muted, volume);
            slot.AppliedFile = file;
            return;
        }

        bool directWebImage = File.Exists(file) &&
            (file.EndsWith(".gif", StringComparison.OrdinalIgnoreCase) ||
             file.EndsWith(".webp", StringComparison.OrdinalIgnoreCase));
        if (directWebImage || IsWebOrScene(file))
        {
            if (slot.Window is not WebWallpaperWindow)
            {
                StopSlotWindow(slot);
                slot.Window = new WebWallpaperWindow(bounds, isPrimary);
                slot.Window.Closed += OnWindowClosed;
                if (slot.Window is Window w) w.Show();
            }
            else
            {
                slot.Window.UpdateBounds(bounds);
            }
            bool changed = !string.Equals(slot.AppliedFile, file, StringComparison.OrdinalIgnoreCase);
            slot.Window.Play(file, directWebImage || muted, volume);
            slot.AppliedFile = file;
            if (isPrimary && changed && directWebImage && IsImage(file) && Config.Current.SyncWindowsLockScreen &&
                string.IsNullOrWhiteSpace(Config.Current.WallpaperPath))
                _ = WindowsLockScreen.ApplyAsync(file);
            return;
        }

        if (IsImage(file))
        {
            bool starter = string.Equals(file, AppBackdrops.ResolvePath(AppBackdrops.DefaultFileName), StringComparison.OrdinalIgnoreCase);
            if (slot.Window is not ImageWallpaperWindow)
            {
                StopSlotWindow(slot);
                slot.Window = new ImageWallpaperWindow(bounds);
                slot.Window.Closed += OnWindowClosed;
                if (slot.Window is Window w) w.Show();
            }
            else
            {
                slot.Window.UpdateBounds(bounds);
            }
            bool changedImg = !string.Equals(slot.AppliedFile, file, StringComparison.OrdinalIgnoreCase);
            slot.Window.Play(file, true, 0);
            slot.AppliedFile = file;
            if (!starter && isPrimary && changedImg && Config.Current.SyncWindowsLockScreen && string.IsNullOrWhiteSpace(Config.Current.WallpaperPath))
                _ = WindowsLockScreen.ApplyAsync(file);
            return;
        }

        if (IsVideo(file))
        {
            if (slot.Window is WebWallpaperWindow or AppWallpaperWindow or ImageWallpaperWindow)
                StopSlotWindow(slot);
            if (slot.Window == null)
            {
                // Fest im Desktop: echtes Kindfenster unter den Symbolen, sonst eigenes Fenster ganz unten
                slot.Window = (DesktopLayer.CanEmbed ? (IVideoSurface?)EmbeddedVideo.TryCreate(bounds, isPrimary) : null)
                              ?? new VideoWallpaperWindow(bounds, isPrimary);
                slot.Window.Closed += OnWindowClosed;
                if (slot.Window is Window w) w.Show();
            }
            else
            {
                slot.Window.UpdateBounds(bounds);
            }
            bool changed = !string.Equals(slot.AppliedFile, file, StringComparison.OrdinalIgnoreCase);
            slot.Window.Play(file, muted, volume);
            slot.AppliedFile = file;
            if (isPrimary && changed && Config.Current.SyncWindowsLockScreen && string.IsNullOrWhiteSpace(Config.Current.WallpaperPath))
                _ = WindowsLockScreen.ApplyAsync(file);
        }
    }

    public static bool EffectiveMuted()
    {
        var s = Config.Current;
        if (s.WallpaperMuted || MusicEngine.SilencesWallpaper) return true;
        if (s.WallpaperAutoMuteOnAudio && WallpaperAudioDucking.ShouldMute) return true;
        return false;
    }

    public static bool EffectiveMutedForMonitor(MonitorProfile prof)
    {
        var s = Config.Current;
        bool muted = prof.WallpaperMuted ?? true;
        if (muted || MusicEngine.SilencesWallpaper) return true;
        if (s.WallpaperAutoMuteOnAudio && WallpaperAudioDucking.ShouldMute) return true;
        return false;
    }

    /// <summary>Aktualisiert Lautstärke &amp; Stummschaltung sofort auf allen aktiven Monitoren, ohne Videos neu zu starten.</summary>
    public static void UpdateAudio()
    {
        var s = Config.Current;
        bool anyUnmutedMedia = false;
        foreach (var slot in Surfaces.Values)
        {
            if (slot.Window == null || IsSilentImageSlot(slot)) continue;
            bool muted;
            double vol;
            if (slot.IsPrimary || string.Equals(slot.Key, SpanSurfaceKey, StringComparison.OrdinalIgnoreCase))
            {
                muted = EffectiveMuted();
                vol = Math.Clamp(s.WallpaperVolume, 0, 1);
            }
            else if (string.Equals(s.MonitorLayoutMode, "clone", StringComparison.OrdinalIgnoreCase))
            {
                muted = true;
                vol = Math.Clamp(s.WallpaperVolume, 0, 1);
            }
            else
            {
                var prof = s.Monitor(slot.Key, isPrimary: false);
                muted = EffectiveMutedForMonitor(prof);
                vol = Math.Clamp(prof.WallpaperVolume ?? s.WallpaperVolume, 0, 1);
            }
            slot.Muted = muted;
            slot.Volume = vol;
            slot.Window.SetAudio(muted, vol);
            if (!IsSlotConfigMuted(slot)) anyUnmutedMedia = true;
        }
        WallpaperAudioDucking.Sync(hasVideo: anyUnmutedMedia);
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
            foreach (var slot in Surfaces.Values)
            {
                if (slot.Window is WebWallpaperWindow web && string.Equals(slot.AppliedFile, manifestPath, StringComparison.OrdinalIgnoreCase))
                    web.ApplyUserPropertiesOverride(manifestPath);
            }
        }
        catch (Exception ex) { Config.Log(ex); }
    }

    static void StopSlotWindow(SurfaceSlot slot)
    {
        if (slot.Window == null) return;
        var w = slot.Window;
        slot.Window = null;
        w.Closed -= OnWindowClosed;
        w.Close();
    }

    static void StopAllVideos()
    {
        WallpaperAudioDucking.Sync(hasVideo: false);
        foreach (var slot in Surfaces.Values.ToList())
        {
            slot.RandomTimer?.Stop();
            StopSlotWindow(slot);
        }
        Surfaces.Clear();
    }

    // Explorer neu gestartet -> unser Fenster wurde mit dem Desktop zerstört -> neu anlegen
    static void OnWindowClosed(object? sender, EventArgs e)
    {
        foreach (var slot in Surfaces.Values)
        {
            if (ReferenceEquals(slot.Window, sender))
            {
                slot.Window = null;
                slot.AppliedFile = null;
            }
        }
        if (App.Exiting) return;
        var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        t.Tick += (_, _) => { t.Stop(); Apply(); };
        t.Start();
    }

    public static void Shutdown()
    {
        _primaryRandomTimer?.Stop();
        _scheduleTimer?.Stop();
        if (_eventsHooked)
        {
            _eventsHooked = false;
            Microsoft.Win32.SystemEvents.TimeChanged -= OnSystemTimeOrPower;
            Microsoft.Win32.SystemEvents.PowerModeChanged -= OnPowerModeChanged;
            Microsoft.Win32.SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
        }
        StopAllVideos();
        WallpaperAudioDucking.Shutdown();
        ParityLog.FlushAll();
    }

    /// <summary>Video-Fenster schließen; das nächste Apply baut sie neu (z. B. eingebettet, sobald der Desktop da ist).</summary>
    public static void Reset()
    {
        StopAllVideos();
    }

    /// <summary>Video-Fenster neu aufbauen (z. B. nach Umschalten von "Fest im Desktop verankern").</summary>
    public static void Restart()
    {
        StopAllVideos();
        Apply();
    }

    /// <summary>Kopiert eine Datei in die FancyEngine-Bibliothek und gibt den neuen Pfad zurück.</summary>
    public static string Import(string source)
    {
        Directory.CreateDirectory(Config.WallpaperDir);
        var target = Path.Combine(Config.WallpaperDir, Path.GetFileName(source));
        if (string.Equals(Path.GetFullPath(source), Path.GetFullPath(target), StringComparison.OrdinalIgnoreCase))
            return target;

        if (IsDirectImage(source))
        {
            // Preserve different originals with identical filenames. Reuse identical imports.
            string stem = Path.GetFileNameWithoutExtension(source);
            string ext = Path.GetExtension(source);
            byte[]? sourceHash = null;
            for (int suffix = 2; File.Exists(target); suffix++)
            {
                if (new FileInfo(source).Length == new FileInfo(target).Length)
                {
                    sourceHash ??= HashFile(source);
                    if (sourceHash.AsSpan().SequenceEqual(HashFile(target))) return target;
                }
                target = Path.Combine(Config.WallpaperDir, $"{stem} ({suffix}){ext}");
            }
            File.Copy(source, target);
            return target;
        }
        File.Copy(source, target, true);
        return target;
    }

    static byte[] HashFile(string path)
    {
        using var stream = File.OpenRead(path);
        return System.Security.Cryptography.SHA256.HashData(stream);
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
    System.Drawing.Rectangle _bounds;
    readonly bool _isPrimary;

    public VideoWallpaperWindow(System.Drawing.Rectangle? targetBounds = null, bool isPrimary = true)
    {
        _bounds = targetBounds ?? Native.PrimaryScreenBounds();
        _isPrimary = isPrimary;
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
            Native.PlaceOn(this, _bounds, topmost: false);
            DesktopLayer.LockZOrder(this, noActivate: true);
            DesktopLayer.Attach(this, bottom: true, embed: false);
        };
        Loaded += (_, _) => { Native.PlaceOn(this, _bounds, topmost: false); DesktopLayer.Restack(); };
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
            Background = WallpaperPoster.Brush(file, applyToDesktop: _isPrimary); // Standbild, bis das erste Videobild da ist – nie schwarz
            _video.Source = uri;
        }
        if (!ShouldPause()) { _video.Play(); _paused = false; WallpaperPoster.CaptureLater(_video, file, applyToDesktop: _isPrimary); }
        else { _video.Pause(); _paused = true; }
    }

    public void UpdateBounds(System.Drawing.Rectangle bounds)
    {
        if (_bounds == bounds) return;
        _bounds = bounds;
        if (IsLoaded) Native.PlaceOn(this, _bounds, topmost: false);
    }

    public void SetAudio(bool muted, double volume)
    {
        _video.IsMuted = muted;
        _video.Volume = Math.Clamp(volume, 0, 1);
    }

    bool ShouldPause()
    {
        var s = Config.Current;
        return PerformanceManager.PauseWallpaper || (DesktopLayer.IsBoundsCovered(_bounds) && s.WallpaperPauseWhenCovered) ||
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
            if (_video.Source != null) WallpaperPoster.CaptureLater(_video, _video.Source.LocalPath, applyToDesktop: _isPrimary);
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

    internal static bool IsBlank(BitmapSource b)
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

/// <summary>Video-/Bild-Hintergrund als Fenster (eigenes Fenster oder eingebettet im Desktop).</summary>
public interface IVideoSurface
{
    void Play(string file, bool muted, double volume);
    void SetAudio(bool muted, double volume);
    void UpdateBounds(System.Drawing.Rectangle bounds);
    void Close();
    event EventHandler? Closed;
}

/// <summary>Leichtgewichtiges statisches Bild-Wallpaper pro Bildschirm (0 % CPU, überschreibt keine anderen Monitore).</summary>
public sealed class ImageWallpaperWindow : Window, IVideoSurface
{
    readonly Image _img = new() { Stretch = Stretch.UniformToFill };
    System.Drawing.Rectangle _bounds;
    string? _currentFile;

    public ImageWallpaperWindow(System.Drawing.Rectangle bounds)
    {
        _bounds = bounds;
        Title = "FancyEngine Image Wallpaper";
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        ShowActivated = false;
        Background = Brushes.Black;
        Content = _img;
        Left = Top = -32000;
        Width = Height = 10;

        SourceInitialized += (_, _) =>
        {
            Native.AddExStyle(this, Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE);
            Native.ClearOwner(this);
            Native.PlaceOn(this, _bounds, topmost: false);
            DesktopLayer.LockZOrder(this, noActivate: true);
            DesktopLayer.Attach(this, bottom: true, embed: DesktopLayer.CanEmbed, bounds: _bounds);
        };
        Loaded += (_, _) =>
        {
            if (!DesktopLayer.IsWindowEmbedded(this))
                Native.PlaceOn(this, _bounds, topmost: false);
            DesktopLayer.Restack();
        };
        Closed += (_, _) => DesktopLayer.Detach(this);
    }

    public void Play(string file, bool muted, double volume)
    {
        if (string.Equals(_currentFile, file, StringComparison.OrdinalIgnoreCase)) return;
        _currentFile = file;
        try
        {
            var bi = new BitmapImage();
            bi.BeginInit();
            bi.CacheOption = BitmapCacheOption.OnLoad;
            if (Path.GetFileName(file) == AppBackdrops.DefaultFileName)
                bi.DecodePixelWidth = Math.Clamp(Math.Max(_bounds.Width, (int)(_bounds.Height * 16.0 / 9)), 800, 3840);
            bi.UriSource = new Uri(Path.GetFullPath(file), UriKind.Absolute);
            bi.EndInit();
            bi.Freeze();
            _img.Source = bi;
        }
        catch (Exception ex) { Config.Log(ex); }
    }

    public void SetAudio(bool muted, double volume) { }

    public void UpdateBounds(System.Drawing.Rectangle bounds)
    {
        if (_bounds == bounds) return;
        _bounds = bounds;
        if (!IsLoaded) return;
        if (DesktopLayer.IsWindowEmbedded(this))
            DesktopLayer.UpdateEmbeddedBounds(this, _bounds);
        else
            Native.PlaceOn(this, _bounds, topmost: false);
    }
}

/// <summary>
/// Erkennt, ob eine andere App (Spotify, Spiel, Browser) gerade Ton abspielt oder Vollbild aktiv ist,
/// und schaltet den Video-Hintergrund-Ton automatisch stumm. Läuft nur, wenn Video-Ton aktiv ist.
/// </summary>
internal static class WallpaperAudioDucking
{
    static readonly object PidLock = new();
    static readonly System.Collections.Generic.HashSet<uint> ExtraOwnRoots = new();
    static readonly object AudioLock = new();
    static DispatcherTimer? _timer;
    static MMDeviceEnumerator? _enum; // unter AudioLock
    static bool _shutdown;            // unter AudioLock
    static long _lastOtherAudioTick;

    // Nur vom UI-Thread benutzt
    static bool _otherAudio, _known, _checking;
    static int _run; // zählt bei jedem Stopp hoch: ein Ergebnis von davor gilt nicht mehr

    /// <summary>Andere App spielt Ton – oder das steht noch nicht fest (dann lieber still als kurz dazwischenplärren).</summary>
    public static bool ShouldMute => _otherAudio || !_known;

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
        // Spielt eigene Musik, ist das Video ohnehin stumm
        bool need = hasVideo && s.WallpaperAutoMuteOnAudio && !MusicEngine.SilencesWallpaper;
        if (!need)
        {
            _timer?.Stop();
            _otherAudio = _known = false;
            _run++;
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
        if (DesktopLayer.ForegroundIsFullscreen()) { Report(true); return; }
        if (_checking) return;
        _checking = true;
        int run = _run;
        var ui = Dispatcher.CurrentDispatcher;
        // Die Abfrage aller Audio-Sitzungen und Prozesse dauert spürbar – nicht auf dem UI-Thread
        System.Threading.Tasks.Task.Run(() =>
        {
            bool other = DetectOtherAudioSession();
            ui.BeginInvoke(() =>
            {
                _checking = false;
                if (run == _run) Report(other);
                else if (_timer?.IsEnabled == true) Check(); // inzwischen neu gestartet
            });
        });
    }

    static void Report(bool busy)
    {
        long now = Environment.TickCount64;
        if (busy) _lastOtherAudioTick = now;

        // 1,6 s Nachlauf, damit zwischen zwei Spotify-Songs nicht kurz der Wallpaper-Ton aufblitzt
        bool active = busy || (now - _lastOtherAudioTick < 1600 && _lastOtherAudioTick != 0);
        if (active != _otherAudio || !_known)
        {
            _otherAudio = active;
            _known = true;
            WallpaperEngine.UpdateAudio();
        }
    }

    static bool DetectOtherAudioSession()
    {
        lock (AudioLock)
        {
            if (_shutdown) return false;
            try
            {
                _enum ??= new MMDeviceEnumerator();
                using var dev = _enum.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
                uint[] extra;
                lock (PidLock) extra = ExtraOwnRoots.ToArray();
                // Eigene Prozess-Hierarchie inkl. WebView2-BrowserProcessId & App-Wallpaper-Child ausschließen!
                return ScanSessions(dev, Native.GetOwnProcessTreePids(extra));
            }
            catch { return false; }
        }
    }

    /// <summary>
    /// FancyEngine selbst, sein WebView2 und App-Hintergründe – aber nicht, was der Nutzer über Dock oder Startmenü
    /// gestartet hat: Diese Apps sind zwar auch Kindprozesse, ihr Ton ist für die Musik aber fremd.
    /// </summary>
    internal static System.Collections.Generic.HashSet<uint> OwnPidsWithoutLaunchedApps()
    {
        uint[] extra;
        lock (PidLock) extra = ExtraOwnRoots.ToArray();
        var tree = Native.GetOwnProcessTreePids(extra);
        var own = Native.GetProcessTreePids(extra);
        own.Add((uint)Environment.ProcessId);
        foreach (var p in System.Diagnostics.Process.GetProcessesByName("msedgewebview2"))
            using (p) if (tree.Contains((uint)p.Id)) own.Add((uint)p.Id);
        return own;
    }

    /// <summary>Spielt auf diesem Gerät gerade eine App hörbar Ton, die nicht zu <paramref name="ownPids"/> gehört?</summary>
    internal static bool ScanSessions(MMDevice dev, System.Collections.Generic.HashSet<uint> ownPids)
    {
        try
        {
            var sessions = dev.AudioSessionManager.Sessions;
            try
            {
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
        _run++;
        // Hängt gerade eine Abfrage, räumt das Prozessende auf – das Beenden soll nicht darauf warten
        if (!System.Threading.Monitor.TryEnter(AudioLock, 300)) return;
        try
        {
            _shutdown = true;
            try { _enum?.Dispose(); } catch { }
            _enum = null;
        }
        finally { System.Threading.Monitor.Exit(AudioLock); }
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
    readonly IntPtr _embedParent;
    readonly bool _isPrimary;
    System.Drawing.Rectangle _bounds;
    readonly MediaElement _video = new()
    {
        LoadedBehavior = MediaState.Manual, UnloadedBehavior = MediaState.Close,
        Stretch = Stretch.UniformToFill, ScrubbingEnabled = false, IsMuted = true
    };
    bool _paused, _closed;
    string? _currentFile;
    public event EventHandler? Closed;

    EmbeddedVideo(DesktopLayer.EmbedTarget target, System.Drawing.Rectangle bounds, bool isPrimary)
    {
        _embedParent = target.Parent;
        _bounds = bounds;
        _isPrimary = isPrimary;
        // Multi-Monitor-Koordinaten sauber in Client-Koordinaten des Desktop-Hosts umrechnen!
        var pt = new Native.POINT { x = bounds.Left, y = bounds.Top };
        Native.ScreenToClient(target.Parent, ref pt);
        var localRect = new System.Drawing.Rectangle(pt.x, pt.y, bounds.Width, bounds.Height);

        _host = new LayeredHost(target.Parent, localRect, useLayered: target.Is24H2);
        _host.Destroyed += Finish; // Explorer neu gestartet -> Fenster ist mit dem Desktop verschwunden
        DesktopLayer.DetachInput(target.Parent);
        var p = new HwndSourceParameters("FancyEngine Video")
        {
            ParentWindow = _host.Handle,
            WindowStyle = Native.WS_CHILD | 0x10000000 /* WS_VISIBLE */,
            PositionX = 0, PositionY = 0, Width = bounds.Width, Height = bounds.Height,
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

    public static EmbeddedVideo? TryCreate(System.Drawing.Rectangle? bounds = null, bool isPrimary = true)
    {
        var target = DesktopLayer.EmbedHostTarget();
        if (target == null) return null;
        try { return new EmbeddedVideo(target, bounds ?? Native.PrimaryScreenBounds(), isPrimary); }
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
            _root.Background = WallpaperPoster.Brush(file, applyToDesktop: _isPrimary); // Standbild, bis das erste Videobild da ist – nie schwarz
            _video.Source = uri;
        }
        UpdatePause(force: true);
    }

    public void UpdateBounds(System.Drawing.Rectangle bounds)
    {
        if (_closed || _bounds == bounds) return;
        _bounds = bounds;
        var pt = new Native.POINT { x = bounds.Left, y = bounds.Top };
        Native.ScreenToClient(_embedParent, ref pt);
        Native.MoveWindow(_host.Handle, pt.x, pt.y, bounds.Width, bounds.Height, true);
        Native.MoveWindow(_src.Handle, 0, 0, bounds.Width, bounds.Height, true);
    }

    public void SetAudio(bool muted, double volume)
    {
        _video.IsMuted = muted;
        _video.Volume = Math.Clamp(volume, 0, 1);
    }

    bool ShouldPause()
    {
        var s = Config.Current;
        return PerformanceManager.PauseWallpaper || (DesktopLayer.IsBoundsCovered(_bounds) && s.WallpaperPauseWhenCovered) ||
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
            if (_video.Source != null) WallpaperPoster.CaptureLater(_video, _video.Source.LocalPath, applyToDesktop: _isPrimary);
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
