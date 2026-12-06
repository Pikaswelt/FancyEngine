using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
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
    Image,
    Web,
    Scene,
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
    public required WallpaperEngineItemKind Kind { get; init; }
    public required string SourceLabel { get; init; }
    public long FileSizeBytes { get; init; }
    public bool AlreadyImported { get; set; }
    public string? ExistingTargetPath { get; set; }

    public bool IsDirectlySupported => Kind is WallpaperEngineItemKind.Video or WallpaperEngineItemKind.WebmVideo
        or WallpaperEngineItemKind.Image or WallpaperEngineItemKind.Web or WallpaperEngineItemKind.Scene;
    public bool HasPreviewFallback => Kind == WallpaperEngineItemKind.Unsupported && !string.IsNullOrEmpty(PreviewPath) && File.Exists(PreviewPath);

    public string KindLabel => Kind switch
    {
        WallpaperEngineItemKind.Video => "Video",
        WallpaperEngineItemKind.WebmVideo => "WebM-Video",
        WallpaperEngineItemKind.Image => "Bild",
        WallpaperEngineItemKind.Web => "Web",
        WallpaperEngineItemKind.Scene => "Szene",
        _ => "App"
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

    public int SupportedCount => Items.Count(i => i.IsDirectlySupported);
    public int VideoCount => Items.Count(i => i.Kind is WallpaperEngineItemKind.Video or WallpaperEngineItemKind.WebmVideo);
    public int ImageCount => Items.Count(i => i.Kind == WallpaperEngineItemKind.Image);
    public int WebCount => Items.Count(i => i.Kind == WallpaperEngineItemKind.Web);
    public int SceneCount => Items.Count(i => i.Kind == WallpaperEngineItemKind.Scene);
    public int AlreadyImportedCount => Items.Count(i => i.IsDirectlySupported && i.AlreadyImported);
    public int PendingCount => Items.Count(i => i.IsDirectlySupported && !i.AlreadyImported);
}

public sealed class WallpaperEngineImportOptions
{
    public bool SkipExisting { get; init; } = true;
    public bool IncludeScenePreviews { get; init; }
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
/// Findet Wallpaper-Engine-Installationen und Steam-Workshop-Bibliotheken (AppID 431960) automatisch
/// und überträgt alle kompatiblen Videos, Bilder sowie Einstellungen per 1-Klick nach FancyEngine.
/// </summary>
public static class WallpaperEngineImporter
{
    const string AppId = "431960";
    static readonly Regex LibraryPathRx = new(@"""path""\s+""([^""]+)""", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    static readonly Regex WorkshopUrlIdRx = new(@"(?:steamcommunity\.com/(?:sharedfiles|workshop)/filedetails/\?[^\s]*?id=|workshop/content/431960/)(\d{6,15})", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    static readonly Regex PureWorkshopIdRx = new(@"^\d{7,15}$", RegexOptions.Compiled);
    static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(45) };
    static readonly string[] ExtraVideoExt = [".webm"];

    public static WallpaperEngineScanResult Scan(string? customFolder = null)
    {
        var libraries = DiscoverSteamLibraries();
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
        }

        string? configJsonPath = null;
        foreach (var lib in libraries)
        {
            AddRoot(Path.Combine(lib, "steamapps", "workshop", "content", AppId), "Steam Workshop");
            var common = Path.Combine(lib, "steamapps", "common", "wallpaper_engine");
            AddRoot(Path.Combine(common, "projects", "myprojects"), "Eigene Projekte");
            AddRoot(Path.Combine(common, "projects", "defaultprojects"), "Standard-Projekte");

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

        var existingLibraryFiles = BuildExistingLookup();
        var items = new List<WallpaperEngineItem>();
        var seenFolders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var (root, label) in scanRoots)
        {
            ScanRoot(root, label, seenFolders, existingLibraryFiles, items);
        }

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
            progress?.Report((pct, $"Übertrage {i + 1}/{toProcess.Count}: {item.Title} …"));

            try
            {
                var sourceFile = usePreviewOnly ? item.PreviewPath! : item.MediaPath;
                if (!File.Exists(sourceFile))
                {
                    result.FailedCount++;
                    result.Errors.Add($"{item.Title}: Quelldatei nicht gefunden.");
                    continue;
                }

                string importedPath;
                if (!usePreviewOnly && item.Kind == WallpaperEngineItemKind.Web)
                {
                    progress?.Report((pct, $"Übertrage Web-Wallpaper {i + 1}/{toProcess.Count}: {item.Title} …"));
                    importedPath = await SceneWallpaper.ImportWebAsync(item.FolderPath, item.Title, item.RelativeFile, item.PreviewPath, ct);
                }
                else if (!usePreviewOnly && item.Kind == WallpaperEngineItemKind.Scene)
                {
                    progress?.Report((pct, $"Entpacke Szene {i + 1}/{toProcess.Count}: {item.Title} …"));
                    importedPath = await SceneWallpaper.ImportSceneAsync(item.FolderPath, item.Title, item.RelativeFile, item.PreviewPath, ct);
                }
                else if (!usePreviewOnly && item.Kind == WallpaperEngineItemKind.WebmVideo)
                {
                    if (ffmpegExe != null)
                    {
                        progress?.Report((pct, $"Konvertiere WebM {i + 1}/{toProcess.Count}: {item.Title} …"));
                        var mp4Target = BuildTargetPath(item, ".mp4");
                        bool ok = await ConvertWebmToMp4Async(ffmpegExe, sourceFile, mp4Target, ct);
                        if (!ok)
                        {
                            result.FailedCount++;
                            result.Errors.Add($"{item.Title}: WebM→MP4 Konvertierung mit ffmpeg fehlgeschlagen.");
                            continue;
                        }
                        importedPath = mp4Target;
                        result.ConvertedWebmCount++;
                    }
                    else
                    {
                        // Ohne ffmpeg nicht direkt in WPF abspielbar
                        result.SkippedUnsupportedCount++;
                        result.Errors.Add($"{item.Title}: WebM-Video benötigt ffmpeg zur Konvertierung.");
                        continue;
                    }
                }
                else
                {
                    var ext = Path.GetExtension(sourceFile).ToLowerInvariant();
                    var target = BuildTargetPath(item, ext);
                    await CopyFileAsync(sourceFile, target, ct);
                    importedPath = target;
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

        // Auch wenn das aktive Wallpaper bereits früher importiert wurde, zuordnen
        if (!result.Cancelled && options.ApplySettingsAndActive && configSnapshot != null)
        {
            if (matchedActiveTarget == null && normalizedActiveSource != null)
            {
                var existing = items.FirstOrDefault(it =>
                    !string.IsNullOrEmpty(it.ExistingTargetPath) &&
                    File.Exists(it.ExistingTargetPath) &&
                    MatchesActiveWallpaper(it, normalizedActiveSource));
                matchedActiveTarget = existing?.ExistingTargetPath;
            }

            var s = Config.Current;
            bool changed = false;

            if (configSnapshot.Muted.HasValue) { s.WallpaperMuted = configSnapshot.Muted.Value; changed = true; }
            if (configSnapshot.Volume.HasValue) { s.WallpaperVolume = Math.Clamp(configSnapshot.Volume.Value, 0.0, 1.0); changed = true; }
            if (configSnapshot.PauseWhenCovered.HasValue) { s.WallpaperPauseWhenCovered = configSnapshot.PauseWhenCovered.Value; changed = true; }
            if (configSnapshot.PauseOnBatterySaver.HasValue) { s.WallpaperPauseOnBatterySaver = configSnapshot.PauseOnBatterySaver.Value; changed = true; }

            if (!string.IsNullOrEmpty(matchedActiveTarget) && File.Exists(matchedActiveTarget))
            {
                s.WallpaperRandomEnabled = false;
                s.WallpaperFile = matchedActiveTarget;
                result.ActiveWallpaperSet = Path.GetFileName(matchedActiveTarget);
                changed = true;
            }
            else if (string.IsNullOrEmpty(s.WallpaperFile))
            {
                var first = items.FirstOrDefault(it => !string.IsNullOrEmpty(it.ExistingTargetPath) && File.Exists(it.ExistingTargetPath));
                if (first?.ExistingTargetPath != null)
                {
                    s.WallpaperFile = first.ExistingTargetPath;
                    result.ActiveWallpaperSet = Path.GetFileName(first.ExistingTargetPath);
                    changed = true;
                }
            }

            if (changed)
            {
                result.SettingsApplied = true;
                try { Config.Save(); } catch (Exception ex) { Config.Log(ex); }
            }
        }

        progress?.Report((100, result.Cancelled ? "Übertragung abgebrochen." : "Übertragung abgeschlossen."));

        var parts = new List<string>();
        if (result.ImportedCount > 0) parts.Add($"{result.ImportedCount} übertragen");
        if (result.ConvertedWebmCount > 0) parts.Add($"{result.ConvertedWebmCount} WebM→MP4");
        if (result.SkippedExistingCount > 0) parts.Add($"{result.SkippedExistingCount} bereits vorhanden");
        if (result.SkippedUnsupportedCount > 0) parts.Add($"{result.SkippedUnsupportedCount} Szenen/Web übersprungen");
        if (result.FailedCount > 0) parts.Add($"{result.FailedCount} fehlgeschlagen");
        if (!string.IsNullOrEmpty(result.ActiveWallpaperSet)) parts.Add($"Aktiv: {result.ActiveWallpaperSet}");
        else if (result.SettingsApplied) parts.Add("Einstellungen übernommen");

        result.Summary = parts.Count > 0
            ? (result.Cancelled ? "Abgebrochen: " : "Fertig: ") + string.Join(" · ", parts)
            : (result.Cancelled ? "Übertragung abgebrochen." : "Keine neuen Hintergründe zum Übertragen gefunden.");

        return result;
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

        // Registry: HKCU & HKLM
        try
        {
            using var k1 = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam");
            TryAddSteamRoot(k1?.GetValue("SteamPath") as string);
        }
        catch { }

        try
        {
            using var k2 = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\WOW6432Node\Valve\Steam");
            TryAddSteamRoot(k2?.GetValue("InstallPath") as string);
        }
        catch { }

        try
        {
            using var k3 = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Valve\Steam");
            TryAddSteamRoot(k3?.GetValue("InstallPath") as string);
        }
        catch { }

        // Standardpfade auf allen festen Laufwerken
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
            }
        }
        catch { }

        // libraryfolders.vdf auslesen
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
        Dictionary<string, string> existingLookup,
        List<WallpaperEngineItem> items)
    {
        // Falls der Ordner selbst ein einzelnes Wallpaper-Projekt ist
        if (File.Exists(Path.Combine(root, "project.json")))
        {
            if (seenFolders.Add(root))
            {
                var single = TryParseProjectFolder(root, sourceLabel, existingLookup);
                if (single != null) items.Add(single);
            }
            return;
        }

        // Unterordner nach project.json durchsuchen
        bool foundProject = false;
        try
        {
            foreach (var dir in Directory.EnumerateDirectories(root))
            {
                if (!File.Exists(Path.Combine(dir, "project.json"))) continue;
                foundProject = true;
                if (!seenFolders.Add(dir)) continue;
                var item = TryParseProjectFolder(dir, sourceLabel, existingLookup);
                if (item != null) items.Add(item);
            }
        }
        catch (Exception ex) { Config.Log(ex); }

        // Fallback: wenn der Nutzer einen Ordner mit losen Videos/Bildern gewählt hat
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
                        PreviewPath = WallpaperEngine.IsImage(file) ? file : null,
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

    static WallpaperEngineItem? TryParseProjectFolder(string folder, string sourceLabel, Dictionary<string, string> existingLookup)
    {
        var jsonPath = Path.Combine(folder, "project.json");
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(jsonPath));
            var root = doc.RootElement;

            var folderName = Path.GetFileName(folder);
            var title = GetString(root, "title");
            if (string.IsNullOrWhiteSpace(title)) title = folderName;

            var type = (GetString(root, "type") ?? "").Trim().ToLowerInvariant();
            var relFile = GetString(root, "file");
            var relPreview = GetString(root, "preview");

            string? previewPath = ResolveRelativeFile(folder, relPreview);
            if (previewPath == null)
            {
                foreach (var fallback in new[] { "preview.jpg", "preview.png", "preview.jpeg", "preview.webp", "preview.gif" })
                {
                    var p = Path.Combine(folder, fallback);
                    if (File.Exists(p)) { previewPath = p; break; }
                }
            }

            string? mediaPath = ResolveRelativeFile(folder, relFile);
            var kind = WallpaperEngineItemKind.Unsupported;

            if (mediaPath != null)
                kind = ClassifyFile(mediaPath);

            // Typ aus project.json berücksichtigen (web / scene / video)
            if (kind == WallpaperEngineItemKind.Unsupported)
            {
                if (type == "web" || File.Exists(Path.Combine(folder, "index.html")))
                {
                    kind = WallpaperEngineItemKind.Web;
                    mediaPath ??= Path.Combine(folder, "index.html");
                }
                else if (type == "scene" || Directory.EnumerateFiles(folder, "*.pkg").Any())
                {
                    kind = WallpaperEngineItemKind.Scene;
                    mediaPath ??= Directory.EnumerateFiles(folder, "*.pkg").FirstOrDefault() ?? jsonPath;
                }
                else if (type == "video")
                {
                    var vid = Directory.EnumerateFiles(folder)
                        .Where(f => WallpaperEngine.IsVideo(f) || IsWebm(f))
                        .OrderByDescending(f => new FileInfo(f).Length)
                        .FirstOrDefault();
                    if (vid != null)
                    {
                        mediaPath = vid;
                        kind = ClassifyFile(vid);
                    }
                }
            }

            long size = 0;
            if (mediaPath != null && File.Exists(mediaPath))
                size = new FileInfo(mediaPath).Length;
            else if (previewPath != null && File.Exists(previewPath))
                size = new FileInfo(previewPath).Length;

            var item = new WallpaperEngineItem
            {
                Id = folderName,
                Title = title.Trim(),
                FolderPath = folder,
                MediaPath = mediaPath ?? previewPath ?? jsonPath,
                RelativeFile = relFile,
                PreviewPath = previewPath,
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

    static WallpaperEngineItemKind ClassifyFile(string path)
    {
        if (WallpaperEngine.IsVideo(path)) return WallpaperEngineItemKind.Video;
        if (IsWebm(path)) return WallpaperEngineItemKind.WebmVideo;
        if (WallpaperEngine.IsImage(path)) return WallpaperEngineItemKind.Image;
        var ext = Path.GetExtension(path).ToLowerInvariant();
        if (ext is ".html" or ".htm") return WallpaperEngineItemKind.Web;
        if (ext == ".pkg") return WallpaperEngineItemKind.Scene;
        return WallpaperEngineItemKind.Unsupported;
    }

    static bool IsWebm(string path) =>
        ExtraVideoExt.Contains(Path.GetExtension(path).ToLowerInvariant());

    static string? ResolveRelativeFile(string folder, string? rel)
    {
        if (string.IsNullOrWhiteSpace(rel)) return null;
        try
        {
            var cleaned = rel.Replace('/', '\\').TrimStart('\\');
            var p = Path.Combine(folder, cleaned);
            return File.Exists(p) ? p : null;
        }
        catch { return null; }
    }

    // ---------- Wallpaper Engine config.json ----------
    static WallpaperEngineConfigSnapshot? TryParseConfig(string configPath)
    {
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(configPath));
            var root = doc.RootElement;

            // Wallpaper Engine speichert unter dem Windows-Benutzernamen (z. B. root["Chris"]["general"]) oder root["?installdirectory"]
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
                    // audio
                    if (u.TryGetProperty("audio", out var audio) && audio.ValueKind == JsonValueKind.Object)
                    {
                        if (TryGetBool(audio, "mute", out var m)) muted = m;
                        if (TryGetDouble(audio, "volume", out var v)) volume = v > 1.0 ? v / 100.0 : v;
                    }
                    // playback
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

                // Aktives Wallpaper (selectedwallpapers -> erster Monitor -> file)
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

            return new WallpaperEngineConfigSnapshot
            {
                ConfigPath = configPath,
                ActiveWallpaperFile = activeFile,
                Muted = muted,
                Volume = volume,
                PauseWhenCovered = pauseCovered,
                PauseOnBatterySaver = pauseBattery
            };
        }
        catch (Exception ex)
        {
            Config.Log(ex);
            return null;
        }
    }

    // ---------- Helpers ----------
    static Dictionary<string, string> BuildExistingLookup()
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (!Directory.Exists(Config.WallpaperDir)) return map;
        try
        {
            foreach (var f in Directory.EnumerateFiles(Config.WallpaperDir))
            {
                var name = Path.GetFileNameWithoutExtension(f);
                map.TryAdd(name, f);
            }
            foreach (var d in Directory.EnumerateDirectories(Config.WallpaperDir))
            {
                var mf = Path.Combine(d, SceneWallpaper.ManifestFileName);
                if (File.Exists(mf))
                    map.TryAdd(Path.GetFileName(d), mf);
            }
        }
        catch { }
        return map;
    }

    static void MarkIfExisting(WallpaperEngineItem item, Dictionary<string, string> lookup)
    {
        var baseName = BuildSafeFileStem(item);
        if (lookup.TryGetValue(baseName, out var found))
        {
            item.AlreadyImported = true;
            item.ExistingTargetPath = found;
            return;
        }

        // Auch prüfen, ob eine Datei mit dem Workshop-ID-Suffix oder Titel existiert
        var withId = $"{baseName} [{item.Id}]";
        if (lookup.TryGetValue(withId, out found))
        {
            item.AlreadyImported = true;
            item.ExistingTargetPath = found;
        }
    }

    static string BuildSafeFileStem(WallpaperEngineItem item)
    {
        var raw = string.IsNullOrWhiteSpace(item.Title) ? item.Id : item.Title;
        var invalid = Path.GetInvalidFileNameChars();
        var cleaned = new string(raw.Select(c => invalid.Contains(c) ? '_' : c).ToArray()).Trim().TrimEnd('.');
        if (cleaned.Length > 72) cleaned = cleaned[..72].Trim();
        if (string.IsNullOrWhiteSpace(cleaned)) cleaned = $"WE_{item.Id}";
        return $"WE - {cleaned}";
    }

    static string BuildTargetPath(WallpaperEngineItem item, string ext)
    {
        if (!ext.StartsWith('.')) ext = "." + ext;
        var stem = BuildSafeFileStem(item);
        var path = Path.Combine(Config.WallpaperDir, stem + ext);
        if (File.Exists(path))
        {
            // Falls eine andere Datei gleichen Namens existiert, Workshop-ID anhängen
            var alt = Path.Combine(Config.WallpaperDir, $"{stem} [{item.Id}]{ext}");
            return alt;
        }
        return path;
    }

    static bool MatchesActiveWallpaper(WallpaperEngineItem item, string normalizedActivePath)
    {
        var normFolder = NormalizePath(item.FolderPath);
        if (normFolder != null && normalizedActivePath.StartsWith(normFolder, StringComparison.OrdinalIgnoreCase))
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

    static async Task<bool> ConvertWebmToMp4Async(string ffmpegExe, string source, string targetMp4, CancellationToken ct)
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
            await proc.WaitForExitAsync(ct);

            if (proc.ExitCode == 0 && File.Exists(tmp))
            {
                File.Move(tmp, targetMp4, overwrite: true);
                return true;
            }
            return false;
        }
        finally
        {
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
        }
    }

    // ---------- Bulk Link / Workshop-URL Import ----------
    public static async Task<WallpaperEngineImportResult> ImportLinksAsync(
        string rawInput,
        string? customFolder,
        IProgress<(double Percent, string Status)>? progress,
        CancellationToken ct)
    {
        var result = new WallpaperEngineImportResult();
        Directory.CreateDirectory(Config.WallpaperDir);

        var tokens = (rawInput ?? "")
            .Split(['\r', '\n', ',', ';', ' ', '\t'], StringSplitOptions.RemoveEmptyEntries)
            .Select(t => t.Trim().Trim('"'))
            .Where(t => t.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (tokens.Count == 0)
        {
            result.Summary = "Bitte mindestens einen Workshop-Link, eine ID oder eine Bild-/Video-URL einfügen.";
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
                // 1) YouTube-Link -> direkt über YouTubeWallpaper laden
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
                        if (item != null && (item.IsDirectlySupported || item.HasPreviewFallback))
                        {
                            var sub = await ImportItemsAsync([item], null,
                                new WallpaperEngineImportOptions { SkipExisting = false, IncludeScenePreviews = true, ApplySettingsAndActive = false },
                                progress, ct);
                            result.ImportedCount += sub.ImportedCount;
                            result.ConvertedWebmCount += sub.ConvertedWebmCount;
                            result.FailedCount += sub.FailedCount;
                            if (item.ExistingTargetPath != null)
                                result.ActiveWallpaperSet = Path.GetFileName(item.ExistingTargetPath);
                            continue;
                        }
                    }

                    // Nicht lokal vorhanden -> Steam Web API nach Titel, file_url & preview_url fragen
                    var meta = await FetchSteamWorkshopMetaAsync(wsId, ct);
                    var title = string.IsNullOrWhiteSpace(meta.Title) ? $"Workshop_{wsId}" : meta.Title;
                    var downloadUrl = !string.IsNullOrWhiteSpace(meta.FileUrl) ? meta.FileUrl : meta.PreviewUrl;

                    if (!string.IsNullOrWhiteSpace(downloadUrl))
                    {
                        progress?.Report((pct, $"Lade „{title}“ ({i + 1}/{tokens.Count}) …"));
                        var saved = await DownloadUrlToLibraryAsync(downloadUrl, $"WE - {SanitizeName(title)}", wsId, ct);
                        if (saved != null)
                        {
                            result.ImportedCount++;
                            result.ActiveWallpaperSet = Path.GetFileName(saved);
                            // Falls nur Preview verfügbar war, optional Steam-Seite öffnen, damit man es abonnieren kann
                            if (string.IsNullOrWhiteSpace(meta.FileUrl) && steamOpened < 3)
                            {
                                steamOpened++;
                                try { Process.Start(new ProcessStartInfo($"steam://url/CommunityFilePage/{wsId}") { UseShellExecute = true })?.Dispose(); } catch { }
                            }
                            continue;
                        }
                    }

                    // Fallback: Steam-Seite öffnen
                    if (steamOpened < 3)
                    {
                        steamOpened++;
                        try { Process.Start(new ProcessStartInfo($"steam://url/CommunityFilePage/{wsId}") { UseShellExecute = true })?.Dispose(); } catch { }
                    }
                    result.FailedCount++;
                    result.Errors.Add($"Workshop #{wsId}: Nicht lokal heruntergeladen und keine direkte Datei über Steam-API verfügbar (Steam-Seite zum Abonnieren geöffnet).");
                    continue;
                }

                // 3) Direkte HTTP/HTTPS Bild- oder Video-URL
                if (Uri.TryCreate(token, UriKind.Absolute, out var uri) && (uri.Scheme == "http" || uri.Scheme == "https"))
                {
                    progress?.Report((pct, $"Lade URL ({i + 1}/{tokens.Count}) …"));
                    var name = Path.GetFileNameWithoutExtension(uri.LocalPath);
                    if (string.IsNullOrWhiteSpace(name)) name = $"Download_{DateTime.Now:HHmmss}";
                    var saved = await DownloadUrlToLibraryAsync(token, SanitizeName(name), null, ct);
                    if (saved != null)
                    {
                        result.ImportedCount++;
                        result.ActiveWallpaperSet = Path.GetFileName(saved);
                    }
                    else
                    {
                        result.FailedCount++;
                        result.Errors.Add($"URL nicht ladbar: {token}");
                    }
                    continue;
                }

                // 4) Lokaler Datei- oder Ordnerpfad
                if (File.Exists(token) && (WallpaperEngine.IsVideo(token) || WallpaperEngine.IsImage(token)))
                {
                    progress?.Report((pct, $"Kopiere Datei ({i + 1}/{tokens.Count}) …"));
                    var imported = WallpaperEngine.Import(token);
                    result.ImportedCount++;
                    result.ActiveWallpaperSet = Path.GetFileName(imported);
                    continue;
                }
                if (Directory.Exists(token))
                {
                    var subScan = Scan(token);
                    if (subScan.Items.Count > 0)
                    {
                        var sub = await ImportItemsAsync(subScan.Items, null,
                            new WallpaperEngineImportOptions { SkipExisting = true, IncludeScenePreviews = false, ApplySettingsAndActive = false },
                            progress, ct);
                        result.ImportedCount += sub.ImportedCount;
                        result.SkippedExistingCount += sub.SkippedExistingCount;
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

    static async Task<string?> DownloadUrlToLibraryAsync(string url, string safeStem, string? idSuffix, CancellationToken ct)
    {
        using var resp = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
        if (!resp.IsSuccessStatusCode) return null;

        var contentType = resp.Content.Headers.ContentType?.MediaType?.ToLowerInvariant() ?? "";
        var uriExt = "";
        try { uriExt = Path.GetExtension(new Uri(url).LocalPath).ToLowerInvariant(); } catch { }

        string ext = uriExt;
        if (string.IsNullOrEmpty(ext) || (!WallpaperEngine.VideoExt.Contains(ext) && !WallpaperEngine.ImageExt.Contains(ext) && ext != ".webm"))
        {
            ext = contentType switch
            {
                "video/mp4" => ".mp4",
                "video/webm" => ".webm",
                "image/png" => ".png",
                "image/webp" => ".webp",
                "image/jpeg" or "image/jpg" => ".jpg",
                _ => ".jpg"
            };
        }

        var target = Path.Combine(Config.WallpaperDir, $"{safeStem}{ext}");
        if (File.Exists(target) && !string.IsNullOrEmpty(idSuffix))
            target = Path.Combine(Config.WallpaperDir, $"{safeStem} [{idSuffix}]{ext}");

        var tmp = target + ".part";
        try
        {
            await using (var src = await resp.Content.ReadAsStreamAsync(ct))
            await using (var dst = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None, 262144, useAsync: true))
            {
                await src.CopyToAsync(dst, 262144, ct);
            }

            if (ext == ".webm")
            {
                var ffmpegDir = YouTubeWallpaper.FindFfmpegDir();
                var ffmpegExe = ffmpegDir != null ? Path.Combine(ffmpegDir, "ffmpeg.exe") : null;
                if (ffmpegExe != null && File.Exists(ffmpegExe))
                {
                    var mp4Target = Path.ChangeExtension(target, ".mp4");
                    if (await ConvertWebmToMp4Async(ffmpegExe, tmp, mp4Target, ct))
                    {
                        try { File.Delete(tmp); } catch { }
                        return mp4Target;
                    }
                }
            }

            File.Move(tmp, target, overwrite: true);
            return target;
        }
        finally
        {
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
        }
    }

    static string SanitizeName(string raw)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var cleaned = new string(raw.Select(c => invalid.Contains(c) ? '_' : c).ToArray()).Trim().TrimEnd('.');
        if (cleaned.Length > 72) cleaned = cleaned[..72].Trim();
        return string.IsNullOrWhiteSpace(cleaned) ? "Wallpaper" : cleaned;
    }

    static string? GetString(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out var el) && el.ValueKind == JsonValueKind.String ? el.GetString() : null;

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
