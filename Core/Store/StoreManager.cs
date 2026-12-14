using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;

namespace FancyEngine;

/// <summary>Verwaltet Downloads, SHA-256-Prüfung, Installation und Layout-Anwendung für den FancyEngine Store.</summary>
public static class StoreManager
{
    static readonly HttpClient Http = CreateHttpClient();

    static StoreCatalog? _memoryCatalog;
    static DateTime _lastFetchUtc = DateTime.MinValue;

    public static string? LastError { get; private set; }
    public static bool IsFromCache { get; private set; }

    public static string StoreDir => Path.Combine(Config.Dir, "Store");
    public static string WidgetsDir => Path.Combine(StoreDir, "widgets");
    public static string LayoutsDir => Path.Combine(StoreDir, "layouts");
    public static string PreviewsDir => Path.Combine(StoreDir, "previews");
    static string CatalogCachePath => Path.Combine(StoreDir, "catalog-cache.json");

    static HttpClient CreateHttpClient()
    {
        var c = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        c.DefaultRequestHeaders.UserAgent.ParseAdd($"FancyEngine/{AutoUpdater.CurrentVersionText}");
        return c;
    }

    public static string WidgetInstallDir(string id) => Path.Combine(WidgetsDir, id);
    public static string LayoutInstallDir(string id) => Path.Combine(LayoutsDir, id);

    // ---------- Verfügbarkeit & Abfragen ----------
    public static InstalledStoreWidget? GetInstalledWidget(string idOrKey)
    {
        var list = Config.Current.InstalledStoreWidgets;
        if (list == null || list.Count == 0) return null;
        var clean = StoreCatalogRules.ExtractStoreId(idOrKey) ?? idOrKey;
        return list.FirstOrDefault(w =>
            string.Equals(w.Id, clean, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(w.NativeKey, clean, StringComparison.OrdinalIgnoreCase));
    }

    public static bool IsWidgetInstalled(string idOrKey)
    {
        var inst = GetInstalledWidget(idOrKey);
        if (inst == null) return false;
        if (string.Equals(inst.Kind, "web", StringComparison.OrdinalIgnoreCase))
        {
            var entry = string.IsNullOrWhiteSpace(inst.Entry) ? "index.html" : inst.Entry;
            return StoreCatalogRules.IsSafeRelativePath(entry) &&
                   File.Exists(Path.Combine(WidgetInstallDir(inst.Id), entry.Replace('/', Path.DirectorySeparatorChar)));
        }
        return true;
    }

    public static bool IsWidgetAvailable(string key) =>
        StoreCatalogRules.IsDefaultWidget(key) || IsWidgetInstalled(key);

    public static InstalledStoreLayout? GetInstalledLayout(string id) =>
        Config.Current.InstalledStoreLayouts?.FirstOrDefault(l => string.Equals(l.Id, id, StringComparison.OrdinalIgnoreCase));

    public static IReadOnlyList<(string Key, string Name, Func<WidgetWindow> Create)> GetAvailableWidgetTypes()
    {
        var result = new List<(string Key, string Name, Func<WidgetWindow> Create)>();
        foreach (var item in App.AllBuiltInWidgetTypes)
        {
            if (StoreCatalogRules.IsDefaultWidget(item.Key) || IsWidgetInstalled(item.Key))
                result.Add(item);
        }

        foreach (var inst in Config.Current.InstalledStoreWidgets ?? [])
        {
            if (!string.Equals(inst.Kind, "web", StringComparison.OrdinalIgnoreCase)) continue;
            if (!IsWidgetInstalled(inst.Id)) continue;
            var captured = inst;
            result.Add(("store:" + captured.Id, captured.Name, () => new StoreWebWidget(captured)));
        }
        return result;
    }

    // ---------- Katalog laden ----------
    public static async Task<StoreCatalog> GetCatalogAsync(bool forceRefresh = false, CancellationToken ct = default)
    {
        if (!forceRefresh && _memoryCatalog != null && DateTime.UtcNow - _lastFetchUtc < TimeSpan.FromMinutes(10))
            return _memoryCatalog;

        try
        {
            LastError = null;
            using var resp = await Http.GetAsync(StoreCatalogRules.CatalogUrl + "?t=" + DateTimeOffset.UtcNow.ToUnixTimeSeconds(), ct);
            resp.EnsureSuccessStatusCode();
            var json = await resp.Content.ReadAsStringAsync(ct);
            var parsed = StoreCatalogRules.ParseCatalog(json);
            if (parsed == null) throw new InvalidDataException("Ungültiges catalog.json-Format.");

            Directory.CreateDirectory(StoreDir);
            var tmp = CatalogCachePath + ".tmp";
            await File.WriteAllTextAsync(tmp, json, ct);
            File.Move(tmp, CatalogCachePath, overwrite: true);

            _memoryCatalog = parsed;
            _lastFetchUtc = DateTime.UtcNow;
            IsFromCache = false;
            return parsed;
        }
        catch (Exception ex)
        {
            Config.Log(ex);
            LastError = "Store-Katalog konnte nicht live von GitHub geladen werden – zeige zwischengespeicherten Stand.";
            if (File.Exists(CatalogCachePath))
            {
                try
                {
                    var cached = StoreCatalogRules.ParseCatalog(await File.ReadAllTextAsync(CatalogCachePath, ct));
                    if (cached != null)
                    {
                        _memoryCatalog = cached;
                        IsFromCache = true;
                        return cached;
                    }
                }
                catch { }
            }
            IsFromCache = true;
            return _memoryCatalog ?? StoreCatalogRules.BuiltinFallbackCatalog();
        }
    }

    public static async Task<string?> EnsurePreviewCachedAsync(string? repoRelPath, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(repoRelPath) || !StoreCatalogRules.IsSafeRelativePath(repoRelPath)) return null;
        Directory.CreateDirectory(PreviewsDir);
        var safeName = repoRelPath.Replace('/', '_').Replace('\\', '_');
        var local = Path.Combine(PreviewsDir, safeName);
        if (File.Exists(local) && new FileInfo(local).Length > 0) return local;
        try
        {
            var bytes = await Http.GetByteArrayAsync(StoreCatalogRules.RawBaseUrl + EscapeUrlPath(repoRelPath), ct);
            if (bytes.Length == 0 || bytes.Length > 8 * 1024 * 1024) return null;
            var tmp = local + "." + Guid.NewGuid().ToString("N")[..8] + ".tmp";
            try
            {
                await File.WriteAllBytesAsync(tmp, bytes, ct);
                File.Move(tmp, local, overwrite: true);
            }
            catch
            {
                try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
                throw;
            }
            return local;
        }
        catch { return null; }
    }

    // ---------- Widget installieren / deinstallieren ----------
    public static async Task InstallWidgetAsync(StoreWidgetEntry entry, bool autoEnable = true, Action<string>? progress = null, CancellationToken ct = default)
    {
        if (!StoreCatalogRules.IsValidStoreId(entry.Id))
            throw new InvalidOperationException($"Ungültige Widget-ID: {entry.Id}");

        var targetDir = WidgetInstallDir(entry.Id);
        // Laufendes Web-Widget vorher schließen, damit Dateien beim Update frei sind und neu geladen werden
        if (string.Equals(entry.Kind, "web", StringComparison.OrdinalIgnoreCase))
            Application.Current.Dispatcher.Invoke(() => App.Current.CloseWidget("store:" + entry.Id));

        if (entry.Files != null && entry.Files.Count > 0)
        {
            await DownloadFilesVerifiedAsync(entry.Files, targetDir, progress, ct);
        }
        else if (string.Equals(entry.Kind, "web", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"Widget „{entry.Name}“ enthält keine herunterladbaren Dateien.");
        }

        var s = Config.Current;
        s.InstalledStoreWidgets ??= new();
        s.InstalledStoreWidgets.RemoveAll(w => string.Equals(w.Id, entry.Id, StringComparison.OrdinalIgnoreCase));
        s.InstalledStoreWidgets.Add(new InstalledStoreWidget
        {
            Id = entry.Id,
            Name = entry.Name,
            Version = entry.Version,
            Kind = entry.Kind,
            NativeKey = entry.NativeKey,
            Entry = entry.Entry,
            Width = Math.Clamp(entry.Width, 120, 1200),
            Height = Math.Clamp(entry.Height, 80, 1200),
            Interactive = entry.Interactive,
            Author = entry.Author,
            Description = entry.Description,
            Glyph = string.IsNullOrWhiteSpace(entry.Glyph) ? "\uE74C" : entry.Glyph
        });

        var key = StoreCatalogRules.WidgetKeyFor(entry);
        if (autoEnable) s.Widget(key).Enabled = true;

        Config.Save();
        Application.Current.Dispatcher.Invoke(() => App.Current.ApplySettings());
    }

    public static void UninstallWidget(string id)
    {
        var s = Config.Current;
        var existing = GetInstalledWidget(id);
        if (existing != null)
        {
            var key = string.Equals(existing.Kind, "native", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(existing.NativeKey)
                ? existing.NativeKey
                : "store:" + existing.Id;
            s.Widget(key).Enabled = false;
            s.InstalledStoreWidgets?.RemoveAll(w => string.Equals(w.Id, existing.Id, StringComparison.OrdinalIgnoreCase));
        }
        else
        {
            s.InstalledStoreWidgets?.RemoveAll(w => string.Equals(w.Id, id, StringComparison.OrdinalIgnoreCase));
        }

        var targetId = existing?.Id ?? id;
        if (StoreCatalogRules.IsValidStoreId(targetId))
        {
            try
            {
                var dir = WidgetInstallDir(targetId);
                if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
            }
            catch (Exception ex) { Config.Log(ex); }
        }

        Config.Save();
        Application.Current.Dispatcher.Invoke(() => App.Current.ApplySettings());
    }

    // ---------- Layout installieren & anwenden ----------
    public static async Task InstallAndApplyLayoutAsync(StoreLayoutEntry entry, StoreCatalog catalog, Action<string>? progress = null, CancellationToken ct = default)
    {
        if (!StoreCatalogRules.IsValidStoreId(entry.Id))
            throw new InvalidOperationException($"Ungültige Layout-ID: {entry.Id}");

        var targetDir = LayoutInstallDir(entry.Id);
        if (entry.Files == null || entry.Files.Count == 0)
            throw new InvalidOperationException($"Layout „{entry.Name}“ enthält keine Dateien.");

        progress?.Invoke($"Lade Layout „{entry.Name}“ …");
        await DownloadFilesVerifiedAsync(entry.Files, targetDir, progress, ct);

        var manifestPath = Path.Combine(targetDir, "layout.json");
        if (!File.Exists(manifestPath))
            throw new FileNotFoundException("layout.json im Layout-Paket fehlt.");

        var manifest = StoreCatalogRules.ParseLayoutManifest(await File.ReadAllTextAsync(manifestPath, ct))
            ?? throw new InvalidDataException("layout.json konnte nicht gelesen werden.");

        // Benötigte Store-Widgets automatisch mit herunterladen
        foreach (var reqId in (manifest.RequiredWidgets ?? []).Concat(entry.RequiredWidgets ?? []).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (StoreCatalogRules.IsDefaultWidget(reqId) || IsWidgetInstalled(reqId)) continue;
            var widgetEntry = catalog.Widgets.FirstOrDefault(w => string.Equals(w.Id, reqId, StringComparison.OrdinalIgnoreCase));
            if (widgetEntry == null) continue;
            progress?.Invoke($"Installiere benötigtes Widget „{widgetEntry.Name}“ …");
            await InstallWidgetAsync(widgetEntry, autoEnable: false, progress, ct);
        }

        progress?.Invoke("Wende Layout an …");
        Application.Current.Dispatcher.Invoke(() => ApplyDownloadedLayout(entry, manifest, targetDir));
    }

    public static bool ReapplyInstalledLayout(string id)
    {
        if (!StoreCatalogRules.IsValidStoreId(id)) return false;
        var dir = LayoutInstallDir(id);
        var manifestPath = Path.Combine(dir, "layout.json");
        if (!File.Exists(manifestPath)) return false;
        var manifest = StoreCatalogRules.ParseLayoutManifest(File.ReadAllText(manifestPath));
        if (manifest == null) return false;
        var entry = new StoreLayoutEntry { Id = id, Name = manifest.Name, Version = manifest.Version, Author = manifest.Author, Description = manifest.Description };
        ApplyDownloadedLayout(entry, manifest, dir);
        return true;
    }

    static void ApplyDownloadedLayout(StoreLayoutEntry entry, StoreLayoutManifest manifest, string layoutDir)
    {
        // Vor dem Wechsel immer Snapshot sichern, damit der Nutzer jederzeit zurück kann
        HomescreenPresets.SaveSnapshot();

        var s = Config.Current;
        var t = manifest.Theme;
        if (t != null)
        {
            if (!string.IsNullOrWhiteSpace(t.Accent)) s.Accent = t.Accent;
            if (!string.IsNullOrWhiteSpace(t.Font)) s.Font = t.Font;
            if (t.LabelText != null) s.LabelText = t.LabelText;
            if (!string.IsNullOrWhiteSpace(t.TitlebarColor)) s.TitlebarColor = t.TitlebarColor;
            if (t.TaskbarHideOnDesktop.HasValue) s.TaskbarHideOnDesktop = t.TaskbarHideOnDesktop.Value;
            if (t.Clock24h.HasValue) s.Clock24h = t.Clock24h.Value;
            if (t.ClockShowSeconds.HasValue) s.ClockShowSeconds = t.ClockShowSeconds.Value;
            if (!string.IsNullOrWhiteSpace(t.VisualizerStyle)) s.VisualizerStyle = t.VisualizerStyle;
            if (t.VisualizerWidth.HasValue) s.VisualizerWidth = Math.Clamp(t.VisualizerWidth.Value, 150, 900);
            s.WidgetTextColor = t.WidgetTextColor;
            s.WidgetBackgroundColor = t.WidgetBackgroundColor;
            if (t.WidgetBackgroundOpacity.HasValue) s.WidgetBackgroundOpacity = Math.Clamp(t.WidgetBackgroundOpacity.Value, 0, 1);
            if (t.DockShowStart.HasValue) s.DockShowStart = t.DockShowStart.Value;
            if (t.DockShowTools.HasValue) s.DockShowTools = t.DockShowTools.Value;
        }

        // Wallpaper übernehmen (falls im Layout enthalten) und Hauptmonitor-Profil synchronisieren
        bool wallpaperChanged = false;
        if (manifest.Wallpaper != null)
        {
            if (!string.IsNullOrWhiteSpace(manifest.Wallpaper.File) && StoreCatalogRules.IsSafeRelativePath(manifest.Wallpaper.File))
            {
                var wallSrc = Path.Combine(layoutDir, manifest.Wallpaper.File.Replace('/', Path.DirectorySeparatorChar));
                if (File.Exists(wallSrc))
                {
                    var imported = WallpaperEngine.Import(wallSrc);
                    s.WallpaperEnabled = true;
                    s.WallpaperRandomEnabled = false;
                    s.WallpaperFile = imported;
                    wallpaperChanged = true;
                }
            }
            else if (StoreCatalogRules.IsAllowedHttpsUrl(manifest.Wallpaper.Url))
            {
                s.WallpaperEnabled = true;
                s.WallpaperRandomEnabled = false;
                s.WallpaperFile = manifest.Wallpaper.Url;
                wallpaperChanged = true;
            }
        }
        if (wallpaperChanged)
        {
            var prim = MonitorHelper.PrimaryMonitor();
            var primProf = s.Monitor(prim.DeviceName, isPrimary: true);
            if (primProf.IsOff) primProf.Mode = "full";
            s.SyncPrimaryMonitorFromLegacy();
        }

        // Erst alle verfügbaren Widgets deaktivieren, dann Layout-Widgets anwenden
        foreach (var (wKey, _, _) in GetAvailableWidgetTypes())
            s.Widget(wKey).Enabled = false;

        var wa = SystemParameters.WorkArea;
        foreach (var (wKey, place) in manifest.Widgets ?? new())
        {
            if (!IsWidgetAvailable(wKey)) continue;
            var wc = s.Widget(wKey);
            wc.Enabled = place.Enabled;
            wc.X = StoreCatalogRules.ResolveCoordinate(place.X, place.XPercent, wa.Left, wa.Width);
            wc.Y = StoreCatalogRules.ResolveCoordinate(place.Y, place.YPercent, wa.Top, wa.Height);
            wc.MonitorId = null;
            if (place.Scale.HasValue) wc.Scale = Math.Clamp(place.Scale.Value, 0.5, 2.5);
            if (place.Opacity.HasValue) wc.Opacity = Math.Clamp(place.Opacity.Value, 0.2, 1.0);
            wc.TextColor = place.TextColor;
            wc.BackgroundColor = place.BackgroundColor;
        }

        s.ActivePreset = "store:" + entry.Id;
        s.InstalledStoreLayouts ??= new();
        s.InstalledStoreLayouts.RemoveAll(l => string.Equals(l.Id, entry.Id, StringComparison.OrdinalIgnoreCase));
        s.InstalledStoreLayouts.Add(new InstalledStoreLayout
        {
            Id = entry.Id,
            Name = entry.Name,
            Version = entry.Version,
            Author = entry.Author,
            Description = entry.Description
        });

        Theme.Apply(s.Accent);
        Config.Save();
        App.Current.ApplySettings();
    }

    public static void UninstallLayout(string id)
    {
        Config.Current.InstalledStoreLayouts?.RemoveAll(l => string.Equals(l.Id, id, StringComparison.OrdinalIgnoreCase));
        if (StoreCatalogRules.IsValidStoreId(id))
        {
            try
            {
                var dir = LayoutInstallDir(id);
                if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
            }
            catch (Exception ex) { Config.Log(ex); }
        }
        Config.Save();
    }

    // ---------- Eigenes Layout als PR-Paket exportieren ----------
    public static string ExportCurrentLayout(string targetBaseDir, string rawId, string name, string author, string description, bool includeWallpaper)
    {
        var id = SanitizeId(rawId);
        if (!StoreCatalogRules.IsValidStoreId(id))
            id = "mein-layout";

        var outDir = Path.Combine(targetBaseDir, id);
        Directory.CreateDirectory(outDir);

        var s = Config.Current;
        var wa = SystemParameters.WorkArea;
        var reqWidgets = new List<string>();
        var widgets = new Dictionary<string, StoreLayoutWidgetPlacement>();

        foreach (var (wKey, _, _) in GetAvailableWidgetTypes())
        {
            var wc = s.Widget(wKey);
            if (!wc.Enabled) continue;

            if (StoreCatalogRules.IsStoreNativeWidget(wKey))
                reqWidgets.Add(wKey);
            else if (StoreCatalogRules.ExtractStoreId(wKey) is string sid)
                reqWidgets.Add(sid);

            double? xp = wc.X.HasValue && wa.Width > 0 ? Math.Round(Math.Clamp((wc.X.Value - wa.Left) / wa.Width, 0, 0.95), 3) : null;
            double? yp = wc.Y.HasValue && wa.Height > 0 ? Math.Round(Math.Clamp((wc.Y.Value - wa.Top) / wa.Height, 0, 0.95), 3) : null;

            widgets[wKey] = new StoreLayoutWidgetPlacement
            {
                Enabled = true,
                XPercent = xp,
                YPercent = yp,
                Scale = Math.Round(wc.Scale, 2),
                Opacity = Math.Round(wc.Opacity, 2),
                TextColor = string.IsNullOrWhiteSpace(wc.TextColor) ? null : wc.TextColor,
                BackgroundColor = string.IsNullOrWhiteSpace(wc.BackgroundColor) ? null : wc.BackgroundColor
            };
        }

        StoreLayoutWallpaper? wall = null;
        string? preview = null;
        if (includeWallpaper && !string.IsNullOrWhiteSpace(s.WallpaperFile))
        {
            if (StoreCatalogRules.IsAllowedHttpsUrl(s.WallpaperFile))
            {
                wall = new StoreLayoutWallpaper { Url = s.WallpaperFile };
            }
            else if (File.Exists(s.WallpaperFile))
            {
                var ext = Path.GetExtension(s.WallpaperFile).ToLowerInvariant();
                if (ext is ".jpg" or ".jpeg" or ".png" or ".bmp" or ".webp" or ".gif" or ".mp4" or ".webm")
                {
                    var wallName = "wallpaper" + ext;
                    File.Copy(s.WallpaperFile, Path.Combine(outDir, wallName), overwrite: true);
                    wall = new StoreLayoutWallpaper { File = wallName };
                    if (ext is ".jpg" or ".jpeg" or ".png" or ".bmp" or ".webp" or ".gif")
                        preview = wallName;
                }
            }
        }

        var manifest = new StoreLayoutManifest
        {
            Id = id,
            Name = string.IsNullOrWhiteSpace(name) ? id : name.Trim(),
            Version = "1.0.0",
            Author = string.IsNullOrWhiteSpace(author) ? Environment.UserName : author.Trim(),
            Description = string.IsNullOrWhiteSpace(description) ? "Exportiertes FancyEngine-Layout." : description.Trim(),
            Tags = ["community", "layout"],
            Preview = preview,
            Wallpaper = wall,
            RequiredWidgets = reqWidgets.Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
            Theme = new StoreLayoutTheme
            {
                Accent = s.Accent,
                Font = s.Font,
                LabelText = s.LabelText,
                TitlebarColor = s.TitlebarColor,
                TaskbarHideOnDesktop = s.TaskbarHideOnDesktop,
                Clock24h = s.Clock24h,
                ClockShowSeconds = s.ClockShowSeconds,
                VisualizerStyle = s.VisualizerStyle,
                VisualizerWidth = s.VisualizerWidth,
                WidgetTextColor = string.IsNullOrWhiteSpace(s.WidgetTextColor) ? null : s.WidgetTextColor,
                WidgetBackgroundColor = string.IsNullOrWhiteSpace(s.WidgetBackgroundColor) ? null : s.WidgetBackgroundColor,
                WidgetBackgroundOpacity = Math.Round(s.WidgetBackgroundOpacity, 2),
                DockShowStart = s.DockShowStart,
                DockShowTools = s.DockShowTools
            },
            Widgets = widgets
        };

        var jsonOpts = new JsonSerializerOptions
        {
            WriteIndented = true,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull
        };
        File.WriteAllText(Path.Combine(outDir, "layout.json"), JsonSerializer.Serialize(manifest, jsonOpts) + "\n");
        return outDir;
    }

    static string SanitizeId(string input)
    {
        var chars = (input ?? "").Trim().ToLowerInvariant()
            .Select(ch => (ch is >= 'a' and <= 'z' or >= '0' and <= '9') ? ch : '-')
            .ToArray();
        var s = new string(chars);
        while (s.Contains("--")) s = s.Replace("--", "-");
        return s.Trim('-');
    }

    // ---------- Download & SHA-256 ----------
    static async Task DownloadFilesVerifiedAsync(List<StoreFileEntry> files, string targetDir, Action<string>? progress, CancellationToken ct)
    {
        var stagingDir = targetDir + ".staging";
        if (Directory.Exists(stagingDir)) Directory.Delete(stagingDir, recursive: true);
        Directory.CreateDirectory(stagingDir);

        try
        {
            for (int i = 0; i < files.Count; i++)
            {
                var f = files[i];
                if (!StoreCatalogRules.IsSafeRelativePath(f.Relative) || !StoreCatalogRules.IsSafeRelativePath(f.Path))
                    throw new InvalidOperationException($"Unsicherer Dateipfad im Store-Paket: {f.Relative}");

                progress?.Invoke($"Lade Datei {i + 1}/{files.Count}: {f.Relative} …");
                var bytes = await Http.GetByteArrayAsync(StoreCatalogRules.RawBaseUrl + EscapeUrlPath(f.Path), ct);
                if (!StoreCatalogRules.VerifySha256(bytes, f.Sha256))
                    throw new InvalidDataException($"SHA-256-Prüfsumme stimmt nicht für {f.Relative}.");

                var dest = Path.Combine(stagingDir, f.Relative.Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                await File.WriteAllBytesAsync(dest, bytes, ct);
            }

            if (Directory.Exists(targetDir)) Directory.Delete(targetDir, recursive: true);
            Directory.CreateDirectory(Path.GetDirectoryName(targetDir)!);
            Directory.Move(stagingDir, targetDir);
        }
        catch
        {
            try { if (Directory.Exists(stagingDir)) Directory.Delete(stagingDir, recursive: true); } catch { }
            throw;
        }
    }

    static string EscapeUrlPath(string rel) =>
        string.Join("/", rel.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries).Select(Uri.EscapeDataString));
}
