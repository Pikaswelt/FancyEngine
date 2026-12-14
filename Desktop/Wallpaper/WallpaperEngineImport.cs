using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace FancyEngine;

public enum WallpaperEngineItemKind
{
    Video,
    WebmVideo,
    AnimatedImage,
    Image,
    Web,
    Scene,
    Preset,
    Application,
    Unsupported
}

public sealed class WallpaperEngineItem
{
    public required string Id { get; init; }
    public required string Title { get; init; }
    public required string FolderPath { get; init; }
    public required string MediaPath { get; init; }
    public string? RelativeFile { get; init; }
    public string? PreviewPath { get; init; }
    public string? PresetBaseRef { get; init; }
    public string? PresetPropertiesJson { get; init; }
    public string? AppArguments { get; init; }
    public required WallpaperEngineItemKind Kind { get; init; }
    public required string SourceLabel { get; init; }
    public long FileSizeBytes { get; init; }
    public bool AlreadyImported { get; set; }
    public string? ExistingTargetPath { get; set; }

    public bool IsDirectlySupported => Kind != WallpaperEngineItemKind.Unsupported;
    public bool HasPreviewFallback => Kind == WallpaperEngineItemKind.Unsupported && !string.IsNullOrEmpty(PreviewPath) && File.Exists(PreviewPath);

    public string KindLabel => Kind switch
    {
        WallpaperEngineItemKind.Video => "Video",
        WallpaperEngineItemKind.WebmVideo => "WebM-Video",
        WallpaperEngineItemKind.AnimatedImage => "Animiert",
        WallpaperEngineItemKind.Image => "Bild",
        WallpaperEngineItemKind.Web => "Web",
        WallpaperEngineItemKind.Scene => "Szene",
        WallpaperEngineItemKind.Preset => "Preset",
        WallpaperEngineItemKind.Application => "App",
        _ => "Vorschau"
    };

    public string SizeLabel
    {
        get
        {
            if (FileSizeBytes <= 0) return "";
            if (FileSizeBytes >= 1024L * 1024L * 1024L) return $"{FileSizeBytes / (1024.0 * 1024.0 * 1024.0):0.00} GB";
            if (FileSizeBytes >= 1024L * 1024L) return $"{FileSizeBytes / (1024.0 * 1024.0):0.0} MB";
            return $"{Math.Max(1, FileSizeBytes / 1024)} KB";
        }
    }
}

public sealed class WallpaperEngineConfigSnapshot
{
    public string? ConfigPath { get; init; }
    public string? ActiveWallpaperFile { get; init; }
    public bool? Muted { get; init; }
    public double? Volume { get; init; }
    public bool? PauseWhenCovered { get; init; }
    public bool? PauseOnBatterySaver { get; init; }
    public Dictionary<string, string> WallpaperPropertiesByPath { get; init; } = new(StringComparer.OrdinalIgnoreCase);

    public bool HasAnySetting =>
        !string.IsNullOrEmpty(ActiveWallpaperFile) ||
        Muted.HasValue || Volume.HasValue ||
        PauseWhenCovered.HasValue || PauseOnBatterySaver.HasValue;
}

public sealed class WallpaperEngineScanResult
{
    public List<string> SteamLibraries { get; init; } = new();
    public List<string> ScannedFolders { get; init; } = new();
    public List<WallpaperEngineItem> Items { get; init; } = new();
    public WallpaperEngineConfigSnapshot? ConfigSnapshot { get; init; }

    public int SupportedCount => Items.Count(i => i.IsDirectlySupported || i.HasPreviewFallback);
    public int VideoCount => Items.Count(i => i.Kind is WallpaperEngineItemKind.Video or WallpaperEngineItemKind.WebmVideo or WallpaperEngineItemKind.AnimatedImage);
    public int ImageCount => Items.Count(i => i.Kind == WallpaperEngineItemKind.Image);
    public int WebCount => Items.Count(i => i.Kind == WallpaperEngineItemKind.Web);
    public int SceneCount => Items.Count(i => i.Kind is WallpaperEngineItemKind.Scene or WallpaperEngineItemKind.Preset);
    public int AppCount => Items.Count(i => i.Kind == WallpaperEngineItemKind.Application);
    public int AlreadyImportedCount => Items.Count(i => i.AlreadyImported);
    public int PendingCount => Items.Count(i => (i.IsDirectlySupported || i.HasPreviewFallback) && !i.AlreadyImported);
}

public sealed class WallpaperEngineImportOptions
{
    public bool SkipExisting { get; init; } = true;
    public bool IncludeScenePreviews { get; init; } = true;
    public bool ApplySettingsAndActive { get; init; } = true;
}

public sealed class WallpaperEngineImportResult
{
    public int ImportedCount { get; set; }
    public int ConvertedWebmCount { get; set; }
    public int SkippedExistingCount { get; set; }
    public int SkippedUnsupportedCount { get; set; }
    public int FailedCount { get; set; }
    public bool SettingsApplied { get; set; }
    public string? ActiveWallpaperSet { get; set; }
    public bool Cancelled { get; set; }
    public string Summary { get; set; } = "";
    public List<string> Errors { get; } = new();
}

/// <summary>
/// Universeller Wallpaper-Engine-Konverter: findet alle Steam-Workshop-Bibliotheken (AppID 431960),
/// eigene &amp; Standard-Projekte und importiert verschiedene Typen (Video, WebM, MKV/MOV/AVI, GIF/WebP,
/// Bild, Web, Szene .pkg/.mpkg/entpackt, Preset, App .exe) mit formatabhängiger Wiedergabetreue.
/// </summary>
public static class WallpaperEngineImporter
{
    const string AppId = "431960";
    static readonly Regex LibraryPathRx = new(@"""path""\s+""([^""]+)""", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    static readonly Regex WorkshopUrlIdRx = new(@"(?:steamcommunity\.com/(?:sharedfiles|workshop)/filedetails/\?[^\s]*?id=|workshop/content/431960/)(\d{6,15})", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    static readonly Regex PureWorkshopIdRx = new(@"^\d{7,15}$", RegexOptions.Compiled);
    static readonly HttpClient Http = CreateHttp();

    static HttpClient CreateHttp()
    {
        var c = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
        c.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) FancyEngine");
        return c;
    }

    public static WallpaperEngineScanResult Scan(string? customFolder = null, bool includeSteamLibraries = true)
    {
        var libraries = includeSteamLibraries ? DiscoverSteamLibraries() : new List<string>();
        var scanRoots = new List<(string Path, string Label)>();
        var seenRoots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void AddRoot(string? dir, string label)
        {
            if (string.IsNullOrWhiteSpace(dir)) return;
            try
            {
                var full = Path.GetFullPath(dir);
                if (Directory.Exists(full) && seenRoots.Add(full))
                    scanRoots.Add((full, label));
            }
            catch { }
        }

        if (!string.IsNullOrWhiteSpace(customFolder) && Directory.Exists(customFolder))
        {
            AddRoot(customFolder, "Eigener Ordner");
            AddRoot(Path.Combine(customFolder, "steamapps", "workshop", "content", AppId), "Steam Workshop");
            AddRoot(Path.Combine(customFolder, "projects", "myprojects"), "Eigene Projekte");
            AddRoot(Path.Combine(customFolder, "projects", "defaultprojects"), "Standard-Projekte");
            AddRoot(Path.Combine(customFolder, "projects", "backup"), "Backup-Projekte");
        }

        string? configJsonPath = null;
        foreach (var lib in libraries)
        {
            AddRoot(Path.Combine(lib, "steamapps", "workshop", "content", AppId), "Steam Workshop");
            var common = Path.Combine(lib, "steamapps", "common", "wallpaper_engine");
            AddRoot(Path.Combine(common, "projects", "myprojects"), "Eigene Projekte");
            AddRoot(Path.Combine(common, "projects", "defaultprojects"), "Standard-Projekte");
            AddRoot(Path.Combine(common, "projects", "backup"), "Backup-Projekte");

            if (configJsonPath == null)
            {
                var cfg = Path.Combine(common, "config.json");
                if (File.Exists(cfg)) configJsonPath = cfg;
            }
        }

        if (configJsonPath == null && !string.IsNullOrWhiteSpace(customFolder))
        {
            var directCfg = Path.Combine(customFolder, "config.json");
            if (File.Exists(directCfg)) configJsonPath = directCfg;
        }
        if (includeSteamLibraries && libraries.Count == 0) libraries = DiscoverSteamLibraries();

        var existingLookup = BuildExistingLookup();
        var items = new List<WallpaperEngineItem>();
        var seenFolders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var (root, label) in scanRoots)
            ScanRoot(root, label, seenFolders, existingLookup, items);

        items = items
            .OrderByDescending(i => i.IsDirectlySupported)
            .ThenBy(i => i.AlreadyImported)
            .ThenBy(i => i.Title, StringComparer.CurrentCultureIgnoreCase)
            .ToList();

        return new WallpaperEngineScanResult
        {
            SteamLibraries = libraries,
            ScannedFolders = scanRoots.Select(r => r.Path).ToList(),
            Items = items,
            ConfigSnapshot = configJsonPath != null ? TryParseConfig(configJsonPath) : null
        };
    }

    public static async Task<WallpaperEngineImportResult> ImportItemsAsync(
        IReadOnlyList<WallpaperEngineItem> items,
        WallpaperEngineConfigSnapshot? configSnapshot,
        WallpaperEngineImportOptions options,
        IProgress<(double Percent, string Status)>? progress,
        CancellationToken ct)
    {
        var result = new WallpaperEngineImportResult();
        Directory.CreateDirectory(Config.WallpaperDir);

        var toProcess = new List<(WallpaperEngineItem Item, bool UsePreviewOnly)>();
        foreach (var item in items)
        {
            if (item.IsDirectlySupported)
            {
                if (options.SkipExisting && item.AlreadyImported)
                {
                    result.SkippedExistingCount++;
                    continue;
                }
                toProcess.Add((item, false));
            }
            else if (options.IncludeScenePreviews && item.HasPreviewFallback)
            {
                if (options.SkipExisting && item.AlreadyImported)
                {
                    result.SkippedExistingCount++;
                    continue;
                }
                toProcess.Add((item, true));
            }
            else
            {
                result.SkippedUnsupportedCount++;
            }
        }

        string? ffmpegExe = null;
        var ffmpegDir = YouTubeWallpaper.FindFfmpegDir();
        if (!string.IsNullOrEmpty(ffmpegDir))
        {
            var candidate = Path.Combine(ffmpegDir, "ffmpeg.exe");
            if (File.Exists(candidate)) ffmpegExe = candidate;
        }

        var steamLibraries = DiscoverSteamLibraries();
        string? matchedActiveTarget = null;
        string? normalizedActiveSource = NormalizePath(configSnapshot?.ActiveWallpaperFile);

        int total = Math.Max(1, toProcess.Count);
        for (int i = 0; i < toProcess.Count; i++)
        {
            if (ct.IsCancellationRequested)
            {
                result.Cancelled = true;
                break;
            }

            var (item, usePreviewOnly) = toProcess[i];
            double pct = (double)i / total * 100.0;
            progress?.Report((pct, $"Konvertiere {i + 1}/{toProcess.Count}: {item.Title} …"));

            try
            {
                string? importedPath = await ImportSingleItemAsync(item, usePreviewOnly, ffmpegExe, steamLibraries, configSnapshot, pct, i + 1, toProcess.Count, progress, result, ct);
                if (string.IsNullOrEmpty(importedPath))
                {
                    result.FailedCount++;
                    result.Errors.Add($"{item.Title}: Konnte nicht konvertiert werden.");
                    continue;
                }

                item.AlreadyImported = true;
                item.ExistingTargetPath = importedPath;
                result.ImportedCount++;

                if (normalizedActiveSource != null && MatchesActiveWallpaper(item, normalizedActiveSource))
                    matchedActiveTarget = importedPath;
            }
            catch (OperationCanceledException)
            {
                result.Cancelled = true;
                break;
            }
            catch (Exception ex)
            {
                Config.Log(ex);
                result.FailedCount++;
                result.Errors.Add($"{item.Title}: {ex.Message}");
            }
        }

        if (!result.Cancelled && options.ApplySettingsAndActive && configSnapshot != null)
        {
            if (matchedActiveTarget == null && normalizedActiveSource != null)
            {
                var existing = items.FirstOrDefault(it =>
                    !string.IsNullOrEmpty(it.ExistingTargetPath) &&
                    WallpaperEngine.EntryExists(it.ExistingTargetPath) &&
                    MatchesActiveWallpaper(it, normalizedActiveSource));
                matchedActiveTarget = existing?.ExistingTargetPath;
            }

            var s = Config.Current;
            bool changed = false;

            if (configSnapshot.Muted.HasValue) { s.WallpaperMuted = configSnapshot.Muted.Value; changed = true; }
            if (configSnapshot.Volume.HasValue) { s.WallpaperVolume = Math.Clamp(configSnapshot.Volume.Value, 0.0, 1.0); changed = true; }
            if (configSnapshot.PauseWhenCovered.HasValue) { s.WallpaperPauseWhenCovered = configSnapshot.PauseWhenCovered.Value; changed = true; }
            if (configSnapshot.PauseOnBatterySaver.HasValue) { s.WallpaperPauseOnBatterySaver = configSnapshot.PauseOnBatterySaver.Value; changed = true; }

            if (!string.IsNullOrEmpty(matchedActiveTarget) && WallpaperEngine.EntryExists(matchedActiveTarget))
            {
                s.WallpaperRandomEnabled = false;
                s.WallpaperFile = matchedActiveTarget;
                result.ActiveWallpaperSet = WallpaperEngine.GetDisplayName(matchedActiveTarget);
                changed = true;
            }
            else if (string.IsNullOrEmpty(s.WallpaperFile))
            {
                var first = items.FirstOrDefault(it => !string.IsNullOrEmpty(it.ExistingTargetPath) && WallpaperEngine.EntryExists(it.ExistingTargetPath));
                if (first?.ExistingTargetPath != null)
                {
                    s.WallpaperFile = first.ExistingTargetPath;
                    result.ActiveWallpaperSet = WallpaperEngine.GetDisplayName(first.ExistingTargetPath);
                    changed = true;
                }
            }

            if (changed)
            {
                result.SettingsApplied = true;
                try { Config.Save(); } catch (Exception ex) { Config.Log(ex); }
            }
        }

        progress?.Report((100, result.Cancelled ? "Konvertierung abgebrochen." : "Alle Wallpaper konvertiert."));

        var parts = new List<string>();
        if (result.ImportedCount > 0) parts.Add($"{result.ImportedCount} konvertiert & übertragen");
        if (result.ConvertedWebmCount > 0) parts.Add($"{result.ConvertedWebmCount} WebM/Video gewandelt");
        if (result.SkippedExistingCount > 0) parts.Add($"{result.SkippedExistingCount} bereits vorhanden");
        if (result.SkippedUnsupportedCount > 0) parts.Add($"{result.SkippedUnsupportedCount} leer übersprungen");
        if (result.FailedCount > 0) parts.Add($"{result.FailedCount} fehlgeschlagen");
        if (!string.IsNullOrEmpty(result.ActiveWallpaperSet)) parts.Add($"Aktiv: {result.ActiveWallpaperSet}");
        else if (result.SettingsApplied) parts.Add("Einstellungen übernommen");

        result.Summary = parts.Count > 0
            ? (result.Cancelled ? "Abgebrochen: " : "Fertig: ") + string.Join(" · ", parts)
            : (result.Cancelled ? "Übertragung abgebrochen." : "Keine neuen Hintergründe zum Übertragen gefunden.");

        return result;
    }

    static async Task<string?> ImportSingleItemAsync(
        WallpaperEngineItem item,
        bool usePreviewOnly,
        string? ffmpegExe,
        List<string> steamLibraries,
        WallpaperEngineConfigSnapshot? configSnapshot,
        double pct, int idx, int total,
        IProgress<(double Percent, string Status)>? progress,
        WallpaperEngineImportResult result,
        CancellationToken ct)
    {
        if (usePreviewOnly)
        {
            if (string.IsNullOrEmpty(item.PreviewPath) || !File.Exists(item.PreviewPath)) return null;
            var ext = Path.GetExtension(item.PreviewPath).ToLowerInvariant();
            if (ext == ".gif")
                return await SceneWallpaper.ImportWebVideoAsync(item.PreviewPath, item.Title, item.PreviewPath, isAnimatedImage: true, ct, item.Id);
            var target = BuildTargetPath(item, ext);
            await CopyFileAsync(item.PreviewPath, target, ct);
            return target;
        }

        var effectivePropsJson = item.PresetPropertiesJson ?? LookupConfigPropertiesForItem(item, configSnapshot);

        switch (item.Kind)
        {
            case WallpaperEngineItemKind.Web:
                progress?.Report((pct, $"Konvertiere Web-Wallpaper {idx}/{total}: {item.Title} …"));
                return await SceneWallpaper.ImportWebAsync(item.FolderPath, item.Title, item.RelativeFile, item.PreviewPath, ct, item.Id, effectivePropsJson);

            case WallpaperEngineItemKind.Scene:
                progress?.Report((pct, $"Konvertiere Szene {idx}/{total}: {item.Title} …"));
                return await SceneWallpaper.ImportSceneAsync(item.FolderPath, item.Title, item.RelativeFile, item.PreviewPath, ct, item.Id, effectivePropsJson, steamLibraries);

            case WallpaperEngineItemKind.Application:
                progress?.Report((pct, $"Konvertiere App-Wallpaper {idx}/{total}: {item.Title} …"));
                return await SceneWallpaper.ImportApplicationAsync(item.FolderPath, item.Title, item.RelativeFile, item.PreviewPath, ct, item.Id, item.AppArguments);

            case WallpaperEngineItemKind.Preset:
            {
                progress?.Report((pct, $"Löse Preset auf {idx}/{total}: {item.Title} …"));
                // Tiefe verkettete Preset-Auflösung (Preset -> Preset -> Basisprojekt, bis 4 Ebenen)
                var curPreset = item;
                string? mergedProps = effectivePropsJson;
                WallpaperEngineItem? resolvedBase = null;
                for (int hop = 0; hop < 4; hop++)
                {
                    var baseFolder = ResolvePresetBaseFolder(curPreset, steamLibraries);
                    if (baseFolder == null) break;
                    var baseItem = TryParseProjectFolder(baseFolder, item.SourceLabel, new ExistingLookup());
                    if (baseItem == null) break;
                    if (baseItem.Kind != WallpaperEngineItemKind.Preset)
                    {
                        resolvedBase = baseItem;
                        break;
                    }
                    curPreset = baseItem;
                    if (string.IsNullOrWhiteSpace(mergedProps)) mergedProps = baseItem.PresetPropertiesJson;
                }
                if (resolvedBase != null)
                {
                    var mergedItem = new WallpaperEngineItem
                    {
                        Id = item.Id,
                        Title = item.Title,
                        FolderPath = resolvedBase.FolderPath,
                        MediaPath = resolvedBase.MediaPath,
                        RelativeFile = resolvedBase.RelativeFile,
                        PreviewPath = item.PreviewPath ?? resolvedBase.PreviewPath,
                        PresetPropertiesJson = mergedProps,
                        AppArguments = resolvedBase.AppArguments,
                        Kind = resolvedBase.Kind,
                        SourceLabel = item.SourceLabel,
                        FileSizeBytes = resolvedBase.FileSizeBytes
                    };
                    return await ImportSingleItemAsync(mergedItem, false, ffmpegExe, steamLibraries, configSnapshot, pct, idx, total, progress, result, ct);
                }
                // Fallback falls Basisprojekt nicht lokal installiert: Szene/Preview aus dem Preset-Ordner
                if (File.Exists(Path.Combine(item.FolderPath, "scene.json")) ||
                    Directory.EnumerateFiles(item.FolderPath, "*.pkg").Any() ||
                    Directory.EnumerateFiles(item.FolderPath, "*.mpkg").Any() ||
                    Directory.EnumerateFiles(item.FolderPath, "*.wepkg").Any())
                    return await SceneWallpaper.ImportSceneAsync(item.FolderPath, item.Title, item.RelativeFile, item.PreviewPath, ct, item.Id, mergedProps, steamLibraries);
                if (!string.IsNullOrEmpty(item.PreviewPath) && File.Exists(item.PreviewPath))
                    return await ImportSingleItemAsync(item, true, ffmpegExe, steamLibraries, configSnapshot, pct, idx, total, progress, result, ct);
                return null;
            }

            case WallpaperEngineItemKind.AnimatedImage:
            {
                if (!File.Exists(item.MediaPath)) return null;
                progress?.Report((pct, $"Übernehme Originalanimation {idx}/{total}: {item.Title} …"));
                return await SceneWallpaper.ImportWebVideoAsync(item.MediaPath, item.Title, item.PreviewPath, isAnimatedImage: true, ct, item.Id);
            }

            case WallpaperEngineItemKind.WebmVideo:
            {
                if (!File.Exists(item.MediaPath)) return null;
                // GPU-WebView2 spielt WebM (VP8/VP9/AV1) verlustfrei, sofort & komplett OHNE ffmpeg ab!
                progress?.Report((pct, $"Konvertiere WebM-Video {idx}/{total}: {item.Title} …"));
                result.ConvertedWebmCount++;
                return await SceneWallpaper.ImportWebVideoAsync(item.MediaPath, item.Title, item.PreviewPath, isAnimatedImage: false, ct, item.Id);
            }

            case WallpaperEngineItemKind.Video:
            {
                if (!File.Exists(item.MediaPath)) return null;
                var ext = Path.GetExtension(item.MediaPath).ToLowerInvariant();
                // Container, die WPF/Chromium oft nicht nativ können (.avi, .flv, .ts, .mkv) -> wenn möglich per ffmpeg nach H.264-MP4, sonst WebView2-Video
                if (ext is ".avi" or ".flv" or ".ts" or ".mkv")
                {
                    if (ffmpegExe != null)
                    {
                        progress?.Report((pct, $"Wandle {ext.ToUpperInvariant()}→MP4 {idx}/{total}: {item.Title} …"));
                        var mp4Target = BuildTargetPath(item, ".mp4");
                        if (await ConvertToMp4Async(ffmpegExe, item.MediaPath, mp4Target, ct))
                        {
                            result.ConvertedWebmCount++;
                            return mp4Target;
                        }
                    }
                    // Fallback ohne ffmpeg: WebView2-Video-Wrapper (spielt MKV/MOV/OGV direkt hardwarebeschleunigt)
                    result.ConvertedWebmCount++;
                    return await SceneWallpaper.ImportWebVideoAsync(item.MediaPath, item.Title, item.PreviewPath, isAnimatedImage: false, ct, item.Id);
                }

                // .mp4 / .m4v / .wmv / .mov / .ogv -> direkt kopieren (und falls WPF MediaElement beim Abspielen einen exotischen Codec nicht kann, übernimmt WebView2 automatisch!)
                if (ext == ".ogv")
                    return await SceneWallpaper.ImportWebVideoAsync(item.MediaPath, item.Title, item.PreviewPath, isAnimatedImage: false, ct, item.Id);

                var target = BuildTargetPath(item, ext);
                await CopyFileAsync(item.MediaPath, target, ct);
                return target;
            }

            case WallpaperEngineItemKind.Image:
            {
                if (!File.Exists(item.MediaPath)) return null;
                // Animierte WebP-Dateien als animiertes Web-Wallpaper importieren!
                if (IsAnimatedWebp(item.MediaPath))
                    return await SceneWallpaper.ImportWebVideoAsync(item.MediaPath, item.Title, item.PreviewPath, isAnimatedImage: true, ct, item.Id);

                var ext = Path.GetExtension(item.MediaPath).ToLowerInvariant();
                var target = BuildTargetPath(item, ext);
                await CopyFileAsync(item.MediaPath, target, ct);
                return target;
            }

            default:
                if (!string.IsNullOrEmpty(item.PreviewPath) && File.Exists(item.PreviewPath))
                    return await ImportSingleItemAsync(item, true, ffmpegExe, steamLibraries, configSnapshot, pct, idx, total, progress, result, ct);
                return null;
        }
    }

    static string? ResolvePresetBaseFolder(WallpaperEngineItem item, List<string> libraries)
    {
        var r = item.PresetBaseRef;
        if (string.IsNullOrWhiteSpace(r)) return null;
        var norm = r.Replace('/', '\\').Trim();

        // 1) Direkter Pfad
        if (Directory.Exists(norm) && File.Exists(Path.Combine(norm, "project.json"))) return norm;
        if (File.Exists(norm))
        {
            var dir = Path.GetDirectoryName(norm);
            if (!string.IsNullOrEmpty(dir) && File.Exists(Path.Combine(dir, "project.json"))) return dir;
        }

        // 2) Workshop-ID aus Referenz extrahieren
        var wsId = ExtractWorkshopId(norm);
        if (wsId != null)
        {
            var f = FindLocalWorkshopFolder(wsId, libraries, null);
            if (f != null) return f;
        }

        // 3) Relativer Name unter defaultprojects / myprojects / workshop
        var nameOnly = Path.GetFileName(norm.TrimEnd('\\'));
        foreach (var lib in libraries)
        {
            foreach (var cand in new[]
                     {
                         Path.Combine(lib, "steamapps", "common", "wallpaper_engine", "projects", "defaultprojects", nameOnly),
                         Path.Combine(lib, "steamapps", "common", "wallpaper_engine", "projects", "myprojects", nameOnly),
                         Path.Combine(lib, "steamapps", "workshop", "content", AppId, nameOnly)
                     })
            {
                if (Directory.Exists(cand) && File.Exists(Path.Combine(cand, "project.json")))
                    return cand;
            }
        }
        return null;
    }

    static bool IsAnimatedWebp(string file)
    {
        if (!file.EndsWith(".webp", StringComparison.OrdinalIgnoreCase)) return false;
        try
        {
            using var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read);
            var hdr = new byte[Math.Min(128, fs.Length)];
            int n = fs.Read(hdr, 0, hdr.Length);
            var ascii = System.Text.Encoding.ASCII.GetString(hdr, 0, n);
            return ascii.Contains("ANIM", StringComparison.Ordinal);
        }
        catch { return false; }
    }

    // ---------- Discovery ----------
    public static List<string> DiscoverSteamLibraries()
    {
        var roots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void TryAddSteamRoot(string? p)
        {
            if (string.IsNullOrWhiteSpace(p)) return;
            try
            {
                var norm = Path.GetFullPath(p.Replace('/', '\\'));
                if (Directory.Exists(norm)) roots.Add(norm);
            }
            catch { }
        }

        try { using var k1 = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam"); TryAddSteamRoot(k1?.GetValue("SteamPath") as string); } catch { }
        try { using var k2 = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\WOW6432Node\Valve\Steam"); TryAddSteamRoot(k2?.GetValue("InstallPath") as string); } catch { }
        try { using var k3 = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Valve\Steam"); TryAddSteamRoot(k3?.GetValue("InstallPath") as string); } catch { }

        try
        {
            foreach (var drive in DriveInfo.GetDrives().Where(d => d.IsReady && d.DriveType == DriveType.Fixed))
            {
                var r = drive.RootDirectory.FullName;
                TryAddSteamRoot(Path.Combine(r, "Program Files (x86)", "Steam"));
                TryAddSteamRoot(Path.Combine(r, "Program Files", "Steam"));
                TryAddSteamRoot(Path.Combine(r, "Steam"));
                TryAddSteamRoot(Path.Combine(r, "SteamLibrary"));
                TryAddSteamRoot(Path.Combine(r, "Games", "Steam"));
                TryAddSteamRoot(Path.Combine(r, "Games", "SteamLibrary"));
                TryAddSteamRoot(Path.Combine(r, "Spiele", "Steam"));
                TryAddSteamRoot(Path.Combine(r, "Spiele", "SteamLibrary"));
            }
        }
        catch { }

        var libraries = new HashSet<string>(roots, StringComparer.OrdinalIgnoreCase);
        foreach (var steamRoot in roots.ToList())
        {
            var vdf = Path.Combine(steamRoot, "steamapps", "libraryfolders.vdf");
            if (!File.Exists(vdf)) continue;
            try
            {
                var text = File.ReadAllText(vdf);
                foreach (Match m in LibraryPathRx.Matches(text))
                {
                    var raw = m.Groups[1].Value.Replace(@"\\", @"\").Replace('/', '\\');
                    if (Directory.Exists(raw))
                        libraries.Add(Path.GetFullPath(raw));
                }
            }
            catch (Exception ex) { Config.Log(ex); }
        }

        return libraries.OrderBy(p => p, StringComparer.OrdinalIgnoreCase).ToList();
    }

    // ---------- Scanning ----------
    static void ScanRoot(
        string root,
        string sourceLabel,
        HashSet<string> seenFolders,
        ExistingLookup existingLookup,
        List<WallpaperEngineItem> items,
        int depth = 0)
    {
        if (File.Exists(Path.Combine(root, "project.json")))
        {
            if (seenFolders.Add(root))
            {
                var single = TryParseProjectFolder(root, sourceLabel, existingLookup);
                if (single != null) items.Add(single);
            }
            return;
        }

        bool foundProject = false;
        try
        {
            foreach (var dir in Directory.EnumerateDirectories(root))
            {
                if (File.Exists(Path.Combine(dir, "project.json")))
                {
                    foundProject = true;
                    if (!seenFolders.Add(dir)) continue;
                    var item = TryParseProjectFolder(dir, sourceLabel, existingLookup);
                    if (item != null) items.Add(item);
                }
                else if (depth < 2 && sourceLabel == "Eigener Ordner")
                {
                    ScanRoot(dir, sourceLabel, seenFolders, existingLookup, items, depth + 1);
                }
            }
        }
        catch (Exception ex) { Config.Log(ex); }

        if (!foundProject && sourceLabel == "Eigener Ordner")
        {
            try
            {
                foreach (var file in Directory.EnumerateFiles(root))
                {
                    var kind = ClassifyFile(file);
                    if (kind == WallpaperEngineItemKind.Unsupported) continue;
                    var title = Path.GetFileNameWithoutExtension(file);
                    var fi = new FileInfo(file);
                    var item = new WallpaperEngineItem
                    {
                        Id = title,
                        Title = title,
                        FolderPath = root,
                        MediaPath = file,
                        RelativeFile = Path.GetFileName(file),
                        PreviewPath = WallpaperEngine.IsImage(file) || kind == WallpaperEngineItemKind.AnimatedImage ? file : null,
                        Kind = kind,
                        SourceLabel = sourceLabel,
                        FileSizeBytes = fi.Exists ? fi.Length : 0
                    };
                    MarkIfExisting(item, existingLookup);
                    items.Add(item);
                }
            }
            catch (Exception ex) { Config.Log(ex); }
        }
    }

    static WallpaperEngineItem? TryParseProjectFolder(string folder, string sourceLabel, ExistingLookup existingLookup)
    {
        var jsonPath = Path.Combine(folder, "project.json");
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(jsonPath), new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
            var root = doc.RootElement;

            var folderName = Path.GetFileName(folder);
            var title = GetString(root, "title");
            if (string.IsNullOrWhiteSpace(title)) title = folderName;

            var type = (GetString(root, "type") ?? "").Trim().ToLowerInvariant();
            var relFile = GetString(root, "file");
            var relPreview = GetString(root, "preview");
            var appArgs = GetString(root, "arguments");

            string? previewPath = ResolveRelativeFile(folder, relPreview);
            if (previewPath == null)
            {
                foreach (var fallback in new[] { "preview.jpg", "preview.png", "preview.jpeg", "preview.bmp", "preview.webp", "preview.gif" })
                {
                    var p = Path.Combine(folder, fallback);
                    if (File.Exists(p)) { previewPath = p; break; }
                }
            }

            string? mediaPath = ResolveRelativeFile(folder, relFile);
            string? presetBaseRef = null;
            string? presetPropsJson = null;
            var kind = WallpaperEngineItemKind.Unsupported;

            // Preset-Projekte zuerst erkennen (haben "preset"-Block oder type="preset")
            if (type == "preset" || root.TryGetProperty("preset", out _))
            {
                kind = WallpaperEngineItemKind.Preset;
                presetBaseRef = GetString(root, "file") ?? GetStringOrNumber(root, "dependency") ?? GetStringOrNumber(root, "workshopid");
                if (root.TryGetProperty("preset", out var pObj) && pObj.ValueKind == JsonValueKind.Object)
                {
                    presetBaseRef ??= GetString(pObj, "file") ?? GetStringOrNumber(pObj, "dependency") ?? GetStringOrNumber(pObj, "workshopid");
                    if (pObj.TryGetProperty("properties", out var pp) && pp.ValueKind == JsonValueKind.Object)
                        presetPropsJson = pp.GetRawText();
                    else if (presetPropsJson == null)
                        presetPropsJson = pObj.GetRawText();
                }
                if (presetPropsJson == null && root.TryGetProperty("general", out var g) && g.TryGetProperty("properties", out var gp) && gp.ValueKind == JsonValueKind.Object)
                    presetPropsJson = gp.GetRawText();
            }

            // Expliziten Projekttyp aus project.json vor generischer Dateiendung respektieren
            // (sonst werden Szenen mit Bild-/Video-Referenz fälschlich als statisches Bild eingestuft!)
            if (kind == WallpaperEngineItemKind.Unsupported)
            {
                if ((type == "scene" || string.IsNullOrEmpty(type)) &&
                    ((mediaPath != null && Path.GetExtension(mediaPath).Equals(".json", StringComparison.OrdinalIgnoreCase) && LooksLikeScene(mediaPath)) || File.Exists(Path.Combine(folder, "scene.json")) ||
                     Directory.EnumerateFiles(folder, "*.pkg", SearchOption.AllDirectories).Any() ||
                     Directory.EnumerateFiles(folder, "*.mpkg", SearchOption.AllDirectories).Any() ||
                     Directory.EnumerateFiles(folder, "*.wepkg", SearchOption.AllDirectories).Any()))
                {
                    kind = WallpaperEngineItemKind.Scene;
                    mediaPath ??= Directory.EnumerateFiles(folder, "*.pkg", SearchOption.AllDirectories).FirstOrDefault()
                                  ?? Directory.EnumerateFiles(folder, "*.mpkg", SearchOption.AllDirectories).FirstOrDefault()
                                  ?? Directory.EnumerateFiles(folder, "*.wepkg", SearchOption.AllDirectories).FirstOrDefault()
                                  ?? Path.Combine(folder, "scene.json");
                }
                else if (type == "web")
                {
                    kind = WallpaperEngineItemKind.Web;
                    mediaPath ??= File.Exists(Path.Combine(folder, "index.html"))
                        ? Path.Combine(folder, "index.html")
                        : Directory.EnumerateFiles(folder, "*.htm*", SearchOption.AllDirectories).FirstOrDefault() ?? jsonPath;
                }
            }

            if (kind == WallpaperEngineItemKind.Unsupported && mediaPath != null)
                kind = ClassifyFile(mediaPath);

            // Typ aus project.json & Dateistruktur zuverlässig bestimmen
            if (kind == WallpaperEngineItemKind.Unsupported)
            {
                if (type == "web" || File.Exists(Path.Combine(folder, "index.html")) || File.Exists(Path.Combine(folder, "index.htm")))
                {
                    kind = WallpaperEngineItemKind.Web;
                    mediaPath ??= File.Exists(Path.Combine(folder, "index.html"))
                        ? Path.Combine(folder, "index.html")
                        : Directory.EnumerateFiles(folder, "*.htm*", SearchOption.AllDirectories).FirstOrDefault() ?? jsonPath;
                }
                else if (type == "scene" ||
                         File.Exists(Path.Combine(folder, "scene.json")) ||
                         Directory.EnumerateFiles(folder, "*.pkg", SearchOption.AllDirectories).Any() ||
                         Directory.EnumerateFiles(folder, "*.mpkg", SearchOption.AllDirectories).Any() ||
                         Directory.EnumerateFiles(folder, "*.wepkg", SearchOption.AllDirectories).Any())
                {
                    kind = WallpaperEngineItemKind.Scene;
                    mediaPath ??= Directory.EnumerateFiles(folder, "*.pkg", SearchOption.AllDirectories).FirstOrDefault()
                                  ?? Directory.EnumerateFiles(folder, "*.mpkg", SearchOption.AllDirectories).FirstOrDefault()
                                  ?? Directory.EnumerateFiles(folder, "*.wepkg", SearchOption.AllDirectories).FirstOrDefault()
                                  ?? (File.Exists(Path.Combine(folder, "scene.json")) ? Path.Combine(folder, "scene.json") : jsonPath);
                }
                else if (type == "video")
                {
                    var vid = Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories)
                        .Where(f => !string.Equals(f, previewPath, StringComparison.OrdinalIgnoreCase) &&
                                    !Path.GetFileName(f).StartsWith("preview.", StringComparison.OrdinalIgnoreCase))
                        .Where(f => ClassifyFile(f) is WallpaperEngineItemKind.Video or WallpaperEngineItemKind.WebmVideo or WallpaperEngineItemKind.AnimatedImage)
                        .OrderByDescending(f => new FileInfo(f).Length)
                        .FirstOrDefault();
                    if (vid != null)
                    {
                        mediaPath = vid;
                        kind = ClassifyFile(vid);
                    }
                }
                else if (type == "application" || Directory.EnumerateFiles(folder, "*.exe", SearchOption.AllDirectories).Any())
                {
                    kind = WallpaperEngineItemKind.Application;
                    mediaPath ??= Directory.EnumerateFiles(folder, "*.exe", SearchOption.AllDirectories).FirstOrDefault() ?? jsonPath;
                }
                else
                {
                    // Letzter Scan: irgendeine Media-Datei im Ordner finden
                    var anyMedia = Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories)
                        .Where(f => !Path.GetFileName(f).StartsWith("preview.", StringComparison.OrdinalIgnoreCase))
                        .Select(f => (File: f, Kind: ClassifyFile(f)))
                        .FirstOrDefault(x => x.Kind != WallpaperEngineItemKind.Unsupported);
                    if (anyMedia.File != null)
                    {
                        mediaPath = anyMedia.File;
                        kind = anyMedia.Kind;
                    }
                }
            }

            long size = 0;
            if (mediaPath != null && File.Exists(mediaPath)) size = new FileInfo(mediaPath).Length;
            else if (previewPath != null && File.Exists(previewPath)) size = new FileInfo(previewPath).Length;

            var item = new WallpaperEngineItem
            {
                Id = folderName,
                Title = title.Trim(),
                FolderPath = folder,
                MediaPath = mediaPath ?? previewPath ?? jsonPath,
                RelativeFile = relFile,
                PreviewPath = previewPath,
                PresetBaseRef = presetBaseRef,
                PresetPropertiesJson = presetPropsJson,
                AppArguments = appArgs,
                Kind = kind,
                SourceLabel = sourceLabel,
                FileSizeBytes = size
            };

            MarkIfExisting(item, existingLookup);
            return item;
        }
        catch (Exception ex)
        {
            Config.Log(ex);
            return null;
        }
    }

    static bool LooksLikeScene(string path)
    {
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(path), new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
            return doc.RootElement.TryGetProperty("objects", out var objects) && objects.ValueKind == JsonValueKind.Array;
        }
        catch (JsonException) { return false; }
        catch (InvalidOperationException) { return false; }
    }

    static WallpaperEngineItemKind ClassifyFile(string path)
    {
        var ext = Path.GetExtension(path).ToLowerInvariant();
        if (ext == ".webm") return WallpaperEngineItemKind.WebmVideo;
        if (ext == ".gif") return WallpaperEngineItemKind.AnimatedImage;
        if (WallpaperEngine.IsVideo(path)) return WallpaperEngineItemKind.Video;
        if (WallpaperEngine.IsImage(path)) return WallpaperEngineItemKind.Image;
        if (ext is ".html" or ".htm") return WallpaperEngineItemKind.Web;
        if (ext is ".pkg" or ".mpkg" or ".wepkg") return WallpaperEngineItemKind.Scene;
        if (ext == ".exe") return WallpaperEngineItemKind.Application;
        return WallpaperEngineItemKind.Unsupported;
    }

    static string? ResolveRelativeFile(string folder, string? rel)
    {
        if (string.IsNullOrWhiteSpace(rel)) return null;
        try
        {
            var cleaned = rel.Replace('/', '\\').TrimStart('\\');
            if (Path.IsPathRooted(cleaned)) return null;
            var baseDir = Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
            var p = Path.GetFullPath(Path.Combine(folder, cleaned));
            if (!p.StartsWith(baseDir, StringComparison.OrdinalIgnoreCase)) return null;
            return File.Exists(p) ? p : null;
        }
        catch { return null; }
    }

    // ---------- Wallpaper Engine config.json ----------
    static WallpaperEngineConfigSnapshot? TryParseConfig(string configPath)
    {
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(configPath), new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
            var root = doc.RootElement;

            JsonElement? userNode = null;
            if (root.TryGetProperty(Environment.UserName, out var exactUser) && exactUser.ValueKind == JsonValueKind.Object)
                userNode = exactUser;
            else
            {
                foreach (var prop in root.EnumerateObject())
                {
                    if (prop.Value.ValueKind == JsonValueKind.Object && prop.Value.TryGetProperty("general", out _))
                    {
                        userNode = prop.Value;
                        break;
                    }
                }
            }

            if (userNode == null) return new WallpaperEngineConfigSnapshot { ConfigPath = configPath };

            string? activeFile = null;
            bool? muted = null;
            double? volume = null;
            bool? pauseCovered = null;
            bool? pauseBattery = null;

            if (userNode.Value.TryGetProperty("general", out var gen) && gen.ValueKind == JsonValueKind.Object)
            {
                if (gen.TryGetProperty("user", out var u) && u.ValueKind == JsonValueKind.Object)
                {
                    if (u.TryGetProperty("audio", out var audio) && audio.ValueKind == JsonValueKind.Object)
                    {
                        if (TryGetBool(audio, "mute", out var m)) muted = m;
                        else if (TryGetBool(audio, "audiomute", out var am)) muted = am;
                        if (TryGetDouble(audio, "volume", out var v)) volume = v > 1.0 ? v / 100.0 : v;
                        else if (TryGetDouble(audio, "audiovolume", out var av)) volume = av > 1.0 ? av / 100.0 : av;
                        if (!muted.HasValue && volume.HasValue && volume.Value > 0.01) muted = false;
                    }
                    if (u.TryGetProperty("playback", out var pb) && pb.ValueKind == JsonValueKind.Object)
                    {
                        var maxMode = GetString(pb, "maximized") ?? GetString(pb, "fullscreen");
                        if (!string.IsNullOrEmpty(maxMode))
                            pauseCovered = !maxMode.Equals("run", StringComparison.OrdinalIgnoreCase);

                        var batMode = GetString(pb, "battery");
                        if (!string.IsNullOrEmpty(batMode))
                            pauseBattery = !batMode.Equals("run", StringComparison.OrdinalIgnoreCase);
                    }
                }

                if (gen.TryGetProperty("wallpaperconfig", out var wc) &&
                    wc.TryGetProperty("selectedwallpapers", out var sw) &&
                    sw.ValueKind == JsonValueKind.Object)
                {
                    foreach (var mon in sw.EnumerateObject())
                    {
                        if (mon.Value.ValueKind != JsonValueKind.Object) continue;
                        var f = GetString(mon.Value, "file");
                        if (!string.IsNullOrWhiteSpace(f)) { activeFile = f; break; }
                    }
                }
            }

            var wpPropsByPath = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            void CollectWProperties(JsonElement wpRoot)
            {
                if (wpRoot.ValueKind != JsonValueKind.Object) return;
                foreach (var entry in wpRoot.EnumerateObject())
                {
                    if (entry.Value.ValueKind != JsonValueKind.Object) continue;
                    var normKey = NormalizePath(entry.Name);
                    if (string.IsNullOrEmpty(normKey)) continue;
                    // WE speichert pro Monitor ("Monitor0" oder "\\.\DISPLAY1": { ... }) oder direkt { "prop": val }
                    JsonElement propsObj = entry.Value;
                    if (propsObj.TryGetProperty("properties", out var innerProps) && innerProps.ValueKind == JsonValueKind.Object)
                        propsObj = innerProps;
                    else
                    {
                        foreach (var sub in propsObj.EnumerateObject())
                        {
                            if ((sub.Name.StartsWith("Monitor", StringComparison.OrdinalIgnoreCase) ||
                                 sub.Name.StartsWith(@"\\.\DISPLAY", StringComparison.OrdinalIgnoreCase) ||
                                 sub.Name.StartsWith("DISPLAY", StringComparison.OrdinalIgnoreCase)) &&
                                sub.Value.ValueKind == JsonValueKind.Object)
                            {
                                propsObj = sub.Value;
                                break;
                            }
                        }
                    }
                    if (propsObj.ValueKind == JsonValueKind.Object)
                    {
                        wpPropsByPath[normKey] = propsObj.GetRawText();
                        var dirKey = Path.GetDirectoryName(normKey);
                        if (!string.IsNullOrEmpty(dirKey))
                            wpPropsByPath.TryAdd(dirKey, propsObj.GetRawText());
                    }
                }
            }

            if (userNode.Value.TryGetProperty("wproperties", out var topWp))
                CollectWProperties(topWp);
            if (userNode.Value.TryGetProperty("general", out var genWp) && genWp.ValueKind == JsonValueKind.Object &&
                genWp.TryGetProperty("wproperties", out var nestedWp))
                CollectWProperties(nestedWp);

            return new WallpaperEngineConfigSnapshot
            {
                ConfigPath = configPath,
                ActiveWallpaperFile = activeFile,
                Muted = muted,
                Volume = volume,
                PauseWhenCovered = pauseCovered,
                PauseOnBatterySaver = pauseBattery,
                WallpaperPropertiesByPath = wpPropsByPath
            };
        }
        catch (Exception ex)
        {
            Config.Log(ex);
            return null;
        }
    }

    static string? LookupConfigPropertiesForItem(WallpaperEngineItem item, WallpaperEngineConfigSnapshot? cfg)
    {
        if (cfg == null || cfg.WallpaperPropertiesByPath.Count == 0) return null;
        var normProj = NormalizePath(Path.Combine(item.FolderPath, "project.json"));
        if (normProj != null && cfg.WallpaperPropertiesByPath.TryGetValue(normProj, out var p1)) return p1;
        var normMedia = NormalizePath(item.MediaPath);
        if (normMedia != null && cfg.WallpaperPropertiesByPath.TryGetValue(normMedia, out var p2)) return p2;
        var normFolder = NormalizePath(item.FolderPath)?.TrimEnd('\\');
        if (normFolder != null && cfg.WallpaperPropertiesByPath.TryGetValue(normFolder, out var p3)) return p3;
        return null;
    }

    // ---------- Existing Lookup ----------
    sealed class ExistingLookup
    {
        public Dictionary<string, (string Path, bool UpToDate)> ByStem { get; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, (string Path, bool UpToDate)> BySourceId { get; } = new(StringComparer.OrdinalIgnoreCase);
    }

    static ExistingLookup BuildExistingLookup()
    {
        var map = new ExistingLookup();
        if (!Directory.Exists(Config.WallpaperDir)) return map;
        try
        {
            foreach (var f in Directory.EnumerateFiles(Config.WallpaperDir))
                map.ByStem.TryAdd(Path.GetFileNameWithoutExtension(f), (f, true));
            foreach (var d in Directory.EnumerateDirectories(Config.WallpaperDir))
            {
                var mf = Path.Combine(d, SceneWallpaper.ManifestFileName);
                if (!File.Exists(mf)) continue;
                var m = WebWallpaperWindow.TryReadManifest(mf);
                // Ältere Konvertierungen (z. B. v0.6.0 ohne WebGL2/TEXB0004/Audio-Fix) automatisch als Update markieren!
                bool upToDate = m != null && m.ConverterVersion >= SceneWallpaper.CurrentConverterVersion &&
                    (!string.Equals(m.Type, "scene", StringComparison.OrdinalIgnoreCase) || m.HasModelRendererUpdate);
                map.ByStem.TryAdd(Path.GetFileName(d), (mf, upToDate));
                if (!string.IsNullOrWhiteSpace(m?.SourceId))
                    map.BySourceId.TryAdd(m.SourceId, (mf, upToDate));
            }
        }
        catch { }
        return map;
    }

    static void MarkIfExisting(WallpaperEngineItem item, ExistingLookup lookup)
    {
        if (!string.IsNullOrWhiteSpace(item.Id) && lookup.BySourceId.TryGetValue(item.Id, out var byId))
        {
            item.AlreadyImported = byId.UpToDate;
            item.ExistingTargetPath = byId.Path;
            return;
        }
        var baseName = BuildSafeFileStem(item);
        if (lookup.ByStem.TryGetValue(baseName, out var found))
        {
            item.AlreadyImported = found.UpToDate;
            item.ExistingTargetPath = found.Path;
            return;
        }
        var withId = $"{baseName} [{item.Id}]";
        if (lookup.ByStem.TryGetValue(withId, out found))
        {
            item.AlreadyImported = found.UpToDate;
            item.ExistingTargetPath = found.Path;
        }
    }

    static string BuildSafeFileStem(WallpaperEngineItem item)
    {
        var raw = string.IsNullOrWhiteSpace(item.Title) ? item.Id : item.Title;
        return SceneWallpaper.SanitizeDirName($"WE - {raw}");
    }

    static string BuildTargetPath(WallpaperEngineItem item, string ext)
    {
        if (!ext.StartsWith('.')) ext = "." + ext;
        if (!string.IsNullOrWhiteSpace(item.ExistingTargetPath) &&
            string.Equals(Path.GetExtension(item.ExistingTargetPath), ext, StringComparison.OrdinalIgnoreCase) &&
            item.ExistingTargetPath.StartsWith(Config.WallpaperDir, StringComparison.OrdinalIgnoreCase))
            return item.ExistingTargetPath;
        var stem = BuildSafeFileStem(item);
        var path = Path.Combine(Config.WallpaperDir, stem + ext);
        if (File.Exists(path))
        {
            var safeId = SceneWallpaper.SanitizeDirName(string.IsNullOrWhiteSpace(item.Id) ? "id" : item.Id);
            return Path.Combine(Config.WallpaperDir, $"{stem} [{safeId}]{ext}");
        }
        return path;
    }

    static bool MatchesActiveWallpaper(WallpaperEngineItem item, string normalizedActivePath)
    {
        var normFolder = NormalizePath(item.FolderPath)?.TrimEnd('\\');
        if (!string.IsNullOrEmpty(normFolder) &&
            (string.Equals(normalizedActivePath.TrimEnd('\\'), normFolder, StringComparison.OrdinalIgnoreCase) ||
             normalizedActivePath.StartsWith(normFolder + "\\", StringComparison.OrdinalIgnoreCase)))
            return true;
        var normMedia = NormalizePath(item.MediaPath);
        return normMedia != null && string.Equals(normMedia, normalizedActivePath, StringComparison.OrdinalIgnoreCase);
    }

    static string? NormalizePath(string? p)
    {
        if (string.IsNullOrWhiteSpace(p)) return null;
        try { return Path.GetFullPath(p.Replace('/', '\\')); }
        catch { return p.Replace('/', '\\'); }
    }

    static async Task CopyFileAsync(string source, string destination, CancellationToken ct)
    {
        const int bufferSize = 1024 * 256;
        await using var src = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize, useAsync: true);
        await using var dst = new FileStream(destination, FileMode.Create, FileAccess.Write, FileShare.None, bufferSize, useAsync: true);
        await src.CopyToAsync(dst, bufferSize, ct);
    }

    static async Task<bool> ConvertToMp4Async(string ffmpegExe, string source, string targetMp4, CancellationToken ct)
    {
        var tmp = targetMp4 + ".tmp.mp4";
        try
        {
            var psi = new ProcessStartInfo(ffmpegExe)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardError = true,
                RedirectStandardOutput = true
            };
            psi.ArgumentList.Add("-y");
            psi.ArgumentList.Add("-i");
            psi.ArgumentList.Add(source);
            psi.ArgumentList.Add("-c:v");
            psi.ArgumentList.Add("libx264");
            psi.ArgumentList.Add("-preset");
            psi.ArgumentList.Add("veryfast");
            psi.ArgumentList.Add("-crf");
            psi.ArgumentList.Add("18");
            psi.ArgumentList.Add("-pix_fmt");
            psi.ArgumentList.Add("yuv420p");
            psi.ArgumentList.Add("-c:a");
            psi.ArgumentList.Add("aac");
            psi.ArgumentList.Add("-movflags");
            psi.ArgumentList.Add("+faststart");
            psi.ArgumentList.Add(tmp);

            using var proc = Process.Start(psi);
            if (proc == null) return false;

            using var reg = ct.Register(() => { try { if (!proc.HasExited) proc.Kill(entireProcessTree: true); } catch { } });
            // Stdout/Stderr asynchron leeren, damit ffmpeg nie wegen vollem Buffer blockiert!
            var errTask = proc.StandardError.ReadToEndAsync(ct);
            var outTask = proc.StandardOutput.ReadToEndAsync(ct);
            await proc.WaitForExitAsync(ct);
            try { await Task.WhenAll(errTask, outTask); } catch { }

            if (proc.ExitCode == 0 && File.Exists(tmp) && new FileInfo(tmp).Length > 4096)
            {
                File.Move(tmp, targetMp4, overwrite: true);
                return true;
            }
            return false;
        }
        catch { return false; }
        finally
        {
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
        }
    }

    // ---------- Bulk Link / Workshop-URL / Datei / ZIP / PKG Import ----------
    public static async Task<WallpaperEngineImportResult> ImportLinksAsync(
        string rawInput,
        string? customFolder,
        IProgress<(double Percent, string Status)>? progress,
        CancellationToken ct)
    {
        var result = new WallpaperEngineImportResult();
        Directory.CreateDirectory(Config.WallpaperDir);

        var tokens = (rawInput ?? "")
            .Split(['\r', '\n', ',', ';', '\t'], StringSplitOptions.RemoveEmptyEntries)
            .Select(t => t.Trim().Trim('"'))
            .Where(t => t.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (tokens.Count == 0)
        {
            result.Summary = "Bitte mindestens einen Workshop-Link, eine ID, eine Datei oder eine URL einfügen.";
            return result;
        }

        var libraries = DiscoverSteamLibraries();
        var existingLookup = BuildExistingLookup();
        int steamOpened = 0;

        for (int i = 0; i < tokens.Count; i++)
        {
            if (ct.IsCancellationRequested) { result.Cancelled = true; break; }
            var token = tokens[i];
            double pct = (double)i / tokens.Count * 100.0;

            try
            {
                // 1) YouTube-Link
                if (YouTubeWallpaper.IsValidUrl(token))
                {
                    progress?.Report((pct, $"Lade YouTube-Video ({i + 1}/{tokens.Count}) …"));
                    var yt = await YouTubeWallpaper.DownloadAsync(token, Config.Current.WallpaperYoutubeQuality, progress, ct);
                    if (yt.Ok && !string.IsNullOrEmpty(yt.FilePath))
                    {
                        result.ImportedCount++;
                        result.ActiveWallpaperSet = Path.GetFileName(yt.FilePath);
                    }
                    else
                    {
                        result.FailedCount++;
                        result.Errors.Add($"YouTube ({token}): {yt.Message}");
                    }
                    continue;
                }

                // 2) Steam Workshop Link oder reine Workshop-ID
                var wsId = ExtractWorkshopId(token);
                if (wsId != null)
                {
                    progress?.Report((pct, $"Prüfe Steam Workshop #{wsId} ({i + 1}/{tokens.Count}) …"));
                    var localFolder = FindLocalWorkshopFolder(wsId, libraries, customFolder);
                    if (localFolder != null)
                    {
                        var item = TryParseProjectFolder(localFolder, "Steam Workshop", existingLookup);
                        if (item != null)
                        {
                            var sub = await ImportItemsAsync([item], null,
                                new WallpaperEngineImportOptions { SkipExisting = false, IncludeScenePreviews = true, ApplySettingsAndActive = false },
                                progress, ct);
                            result.ImportedCount += sub.ImportedCount;
                            result.ConvertedWebmCount += sub.ConvertedWebmCount;
                            result.FailedCount += sub.FailedCount;
                            result.Errors.AddRange(sub.Errors);
                            if (item.ExistingTargetPath != null)
                                result.ActiveWallpaperSet = WallpaperEngine.GetDisplayName(item.ExistingTargetPath);
                            continue;
                        }
                    }

                    var meta = await FetchSteamWorkshopMetaAsync(wsId, ct);
                    var title = string.IsNullOrWhiteSpace(meta.Title) ? $"Workshop_{wsId}" : meta.Title;
                    var downloadUrl = !string.IsNullOrWhiteSpace(meta.FileUrl) ? meta.FileUrl : null;

                    if (!string.IsNullOrWhiteSpace(downloadUrl))
                    {
                        progress?.Report((pct, $"Lade „{title}“ ({i + 1}/{tokens.Count}) …"));
                        var saved = await DownloadUrlToLibraryAsync(downloadUrl, title, wsId, ct);
                        if (saved != null)
                        {
                            result.ImportedCount++;
                            result.ActiveWallpaperSet = WallpaperEngine.GetDisplayName(saved);
                            continue;
                        }
                    }

                    if (steamOpened < 3)
                    {
                        steamOpened++;
                        try { Process.Start(new ProcessStartInfo($"steam://url/CommunityFilePage/{wsId}") { UseShellExecute = true })?.Dispose(); } catch { }
                    }
                    result.FailedCount++;
                    result.Errors.Add($"Workshop #{wsId} („{title}“): Noch nicht lokal über Steam heruntergeladen – bitte in Steam abonnieren und anschließend 1-Klick-Sync starten.");
                    continue;
                }

                // 3) Direkte HTTP/HTTPS URL
                if (Uri.TryCreate(token, UriKind.Absolute, out var uri) && (uri.Scheme == "http" || uri.Scheme == "https"))
                {
                    progress?.Report((pct, $"Lade URL ({i + 1}/{tokens.Count}) …"));
                    var name = Path.GetFileNameWithoutExtension(uri.LocalPath);
                    if (string.IsNullOrWhiteSpace(name)) name = $"Download_{DateTime.Now:HHmmss}";
                    var saved = await DownloadUrlToLibraryAsync(token, name, null, ct);
                    if (saved != null)
                    {
                        result.ImportedCount++;
                        result.ActiveWallpaperSet = WallpaperEngine.GetDisplayName(saved);
                    }
                    else
                    {
                        result.FailedCount++;
                        result.Errors.Add($"URL nicht ladbar: {token}");
                    }
                    continue;
                }

                // 4) Lokale Datei (Video, Bild, WebM, GIF, HTML, PKG, ZIP, EXE)
                if (File.Exists(token))
                {
                    var ext = Path.GetExtension(token).ToLowerInvariant();
                    var title = Path.GetFileNameWithoutExtension(token);
                    if (ext == ".zip")
                    {
                        progress?.Report((pct, $"Entpacke ZIP-Wallpaper ({i + 1}/{tokens.Count}) …"));
                        var tempDir = Path.Combine(Path.GetTempPath(), "FancyEngine-ZipImport-" + Guid.NewGuid().ToString("N")[..8]);
                        try
                        {
                            ZipFile.ExtractToDirectory(token, tempDir, overwriteFiles: true);
                            var subScan = Scan(tempDir, includeSteamLibraries: false);
                            if (subScan.Items.Count > 0)
                            {
                                var sub = await ImportItemsAsync(subScan.Items, null,
                                    new WallpaperEngineImportOptions { SkipExisting = false, IncludeScenePreviews = true, ApplySettingsAndActive = false },
                                    progress, ct);
                                result.ImportedCount += sub.ImportedCount;
                                result.FailedCount += sub.FailedCount;
                                result.Errors.AddRange(sub.Errors);
                            }
                        }
                        finally { try { Directory.Delete(tempDir, true); } catch { } }
                        continue;
                    }
                    if (ext is ".pkg" or ".mpkg" or ".wepkg")
                    {
                        var mf = await SceneWallpaper.ImportSceneAsync(Path.GetDirectoryName(token)!, title, Path.GetFileName(token), null, ct);
                        result.ImportedCount++;
                        result.ActiveWallpaperSet = WallpaperEngine.GetDisplayName(mf);
                        continue;
                    }
                    if (ext is ".html" or ".htm")
                    {
                        var mf = await SceneWallpaper.ImportWebAsync(token, title, Path.GetFileName(token), null, ct);
                        result.ImportedCount++;
                        result.ActiveWallpaperSet = WallpaperEngine.GetDisplayName(mf);
                        continue;
                    }
                    if (ext is ".webm" or ".gif" or ".ogv")
                    {
                        var mf = await SceneWallpaper.ImportWebVideoAsync(token, title, null, ext == ".gif", ct);
                        result.ImportedCount++;
                        result.ActiveWallpaperSet = WallpaperEngine.GetDisplayName(mf);
                        continue;
                    }
                    if (WallpaperEngine.IsVideo(token) || WallpaperEngine.IsImage(token))
                    {
                        var imported = WallpaperEngine.Import(token);
                        result.ImportedCount++;
                        result.ActiveWallpaperSet = Path.GetFileName(imported);
                        continue;
                    }
                }

                // 5) Lokaler Ordner
                if (Directory.Exists(token))
                {
                    var subScan = Scan(token, includeSteamLibraries: false);
                    if (subScan.Items.Count > 0)
                    {
                        var sub = await ImportItemsAsync(subScan.Items, null,
                            new WallpaperEngineImportOptions { SkipExisting = false, IncludeScenePreviews = true, ApplySettingsAndActive = false },
                            progress, ct);
                        result.ImportedCount += sub.ImportedCount;
                        result.SkippedExistingCount += sub.SkippedExistingCount;
                        result.FailedCount += sub.FailedCount;
                        result.Errors.AddRange(sub.Errors);
                        continue;
                    }
                }

                result.FailedCount++;
                result.Errors.Add($"Nicht erkannt oder nicht gefunden: {token}");
            }
            catch (OperationCanceledException)
            {
                result.Cancelled = true;
                break;
            }
            catch (Exception ex)
            {
                Config.Log(ex);
                result.FailedCount++;
                result.Errors.Add($"{token}: {ex.Message}");
            }
        }

        progress?.Report((100, result.Cancelled ? "Abgebrochen." : "Fertig."));

        var parts = new List<string>();
        if (result.ImportedCount > 0) parts.Add($"{result.ImportedCount} zu Hintergründen hinzugefügt");
        if (result.SkippedExistingCount > 0) parts.Add($"{result.SkippedExistingCount} bereits vorhanden");
        if (result.FailedCount > 0) parts.Add($"{result.FailedCount} nicht direkt ladbar");
        if (steamOpened > 0) parts.Add("Steam für Abo geöffnet");

        result.Summary = parts.Count > 0
            ? (result.Cancelled ? "Abgebrochen: " : "✓ ") + string.Join(" · ", parts)
            : "Keine kompatiblen Links erkannt.";
        return result;
    }

    static string? ExtractWorkshopId(string input)
    {
        var m = WorkshopUrlIdRx.Match(input);
        if (m.Success) return m.Groups[1].Value;
        if (PureWorkshopIdRx.IsMatch(input)) return input;
        return null;
    }

    static string? FindLocalWorkshopFolder(string workshopId, List<string> libraries, string? customFolder)
    {
        foreach (var lib in libraries)
        {
            var p = Path.Combine(lib, "steamapps", "workshop", "content", AppId, workshopId);
            if (Directory.Exists(p)) return p;
        }
        if (!string.IsNullOrWhiteSpace(customFolder))
        {
            var direct = Path.Combine(customFolder, workshopId);
            if (Directory.Exists(direct)) return direct;
            var nested = Path.Combine(customFolder, "steamapps", "workshop", "content", AppId, workshopId);
            if (Directory.Exists(nested)) return nested;
        }
        return null;
    }

    static async Task<(string? Title, string? FileUrl, string? PreviewUrl)> FetchSteamWorkshopMetaAsync(string workshopId, CancellationToken ct)
    {
        try
        {
            using var content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["itemcount"] = "1",
                ["publishedfileids[0]"] = workshopId
            });
            using var resp = await Http.PostAsync("https://api.steampowered.com/ISteamRemoteStorage/GetPublishedFileDetails/v1/", content, ct);
            if (!resp.IsSuccessStatusCode) return (null, null, null);
            var json = await resp.Content.ReadAsStringAsync(ct);
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.TryGetProperty("response", out var r) &&
                r.TryGetProperty("publishedfiledetails", out var arr) &&
                arr.ValueKind == JsonValueKind.Array &&
                arr.GetArrayLength() > 0)
            {
                var item = arr[0];
                return (GetString(item, "title"), GetString(item, "file_url"), GetString(item, "preview_url"));
            }
        }
        catch (Exception ex) { Config.Log(ex); }
        return (null, null, null);
    }

    static async Task<string?> DownloadUrlToLibraryAsync(string url, string rawTitle, string? idSuffix, CancellationToken ct)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var dlUri) ||
            (dlUri.Scheme != Uri.UriSchemeHttp && dlUri.Scheme != Uri.UriSchemeHttps))
            return null;
        using var resp = await Http.GetAsync(dlUri, HttpCompletionOption.ResponseHeadersRead, ct);
        if (!resp.IsSuccessStatusCode) return null;

        var contentType = resp.Content.Headers.ContentType?.MediaType?.ToLowerInvariant() ?? "";
        var uriExt = "";
        try { uriExt = Path.GetExtension(new Uri(url).LocalPath).ToLowerInvariant(); } catch { }

        string ext = uriExt;
        if (string.IsNullOrEmpty(ext) || (!WallpaperEngine.VideoExt.Contains(ext) && !WallpaperEngine.ImageExt.Contains(ext) && ext is not (".gif" or ".zip")))
        {
            ext = contentType switch
            {
                "video/mp4" => ".mp4",
                "video/webm" => ".webm",
                "image/gif" => ".gif",
                "image/png" => ".png",
                "image/webp" => ".webp",
                "image/jpeg" or "image/jpg" => ".jpg",
                "application/zip" => ".zip",
                _ => ".jpg"
            };
        }

        var cleanTitle = string.IsNullOrWhiteSpace(rawTitle) ? "Wallpaper" : rawTitle.Trim();
        var safeStem = SceneWallpaper.SanitizeDirName(cleanTitle.StartsWith("WE - ", StringComparison.OrdinalIgnoreCase) ? cleanTitle : $"WE - {cleanTitle}");
        var target = Path.Combine(Config.WallpaperDir, $"{safeStem}{ext}");
        if (File.Exists(target) && !string.IsNullOrEmpty(idSuffix))
            target = Path.Combine(Config.WallpaperDir, SceneWallpaper.SanitizeDirName($"{safeStem} [{idSuffix}]") + ext);

        var tmp = Path.Combine(Path.GetTempPath(), $"FancyEngine-Dl-{Guid.NewGuid():N}{ext}");
        try
        {
            await using (var src = await resp.Content.ReadAsStreamAsync(ct))
            await using (var dst = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None, 262144, useAsync: true))
            {
                await src.CopyToAsync(dst, 262144, ct);
            }

            if (ext is ".webm" or ".gif")
            {
                var mf = await SceneWallpaper.ImportWebVideoAsync(tmp, cleanTitle, null, ext == ".gif", ct, idSuffix);
                return mf;
            }
            if (ext == ".zip")
            {
                var tempDir = Path.Combine(Path.GetTempPath(), "FancyEngine-DlZip-" + Guid.NewGuid().ToString("N")[..8]);
                try
                {
                    ZipFile.ExtractToDirectory(tmp, tempDir, overwriteFiles: true);
                    var sub = Scan(tempDir, includeSteamLibraries: false);
                    if (sub.Items.Count > 0)
                    {
                        await ImportItemsAsync([sub.Items[0]], null,
                            new WallpaperEngineImportOptions { SkipExisting = false, IncludeScenePreviews = true, ApplySettingsAndActive = false },
                            null, ct);
                        return sub.Items[0].ExistingTargetPath;
                    }
                }
                finally { try { Directory.Delete(tempDir, true); } catch { } }
                return null;
            }

            File.Move(tmp, target, overwrite: true);
            return target;
        }
        finally
        {
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
        }
    }

    static string? GetString(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out var el) && el.ValueKind == JsonValueKind.String ? el.GetString() : null;

    static string? GetStringOrNumber(JsonElement obj, string name)
    {
        if (!obj.TryGetProperty(name, out var el)) return null;
        if (el.ValueKind == JsonValueKind.String) return el.GetString();
        if (el.ValueKind == JsonValueKind.Number) return el.GetRawText();
        return null;
    }

    static bool TryGetBool(JsonElement obj, string name, out bool value)
    {
        value = false;
        if (!obj.TryGetProperty(name, out var el)) return false;
        if (el.ValueKind == JsonValueKind.True) { value = true; return true; }
        if (el.ValueKind == JsonValueKind.False) { value = false; return true; }
        return false;
    }

    static bool TryGetDouble(JsonElement obj, string name, out double value)
    {
        value = 0;
        if (!obj.TryGetProperty(name, out var el)) return false;
        if (el.ValueKind == JsonValueKind.Number && el.TryGetDouble(out value)) return true;
        return false;
    }
}
