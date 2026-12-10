using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace FancyEngine;

/// <summary>
/// Vollständiger 1:1 Wallpaper-Engine-Konverter &amp; WebGL2-Szenen-Renderer:
/// - Entpackt .pkg/.mpkg, lose Projekte UND gemeinsame Wallpaper-Engine-Standardassets (&lt;wallpaper_engine&gt;/assets)
/// - Dekodiert ALLE .tex-Versionen inkl. TEXB0001–0004 (auch MP4-Videotexturen mit V4-Header!),
///   RGBA8888, DXT1/3/5, RG88 (normal &amp; Flowmap), R8, LZ4, DDS, TGA, PNG/JPG/GIF/WebP/BMP/MP4/WebM
///   sowie mehrseitige &amp; rotierte TEXS0001–0003 Spritesheets
/// - Parst scene.json inkl. Parent-Child-Hierarchie, Keyframe-Timeline-Animationen (c0/c1/c2 Bezier),
///   User-Property-Overrides, maskierter GPU-Effekte (WaterWaves, WaterRipple, WaterFlow/Flowmap,
///   Shake, FoliageSway, Scroll, Pulse, Glow, GodRays, Fire, Clouds, Spin, Tint, HueShift, Chromatic,
///   Glitch/VHS, Vignette, Blur, Audio), vollwertiger Partikel-Emitter &amp; Audio-Playlists.
/// </summary>
public static partial class SceneWallpaper
{
    public const string ManifestFileName = "fancy.wallpaper.json";
    public const int CurrentConverterVersion = 13;

    enum Rg88Mode { Sprite, Mask, FlowMap, Opaque }

    static readonly HashSet<string> KnownAssetExts = new(StringComparer.OrdinalIgnoreCase)
    {
        ".tex", ".json", ".png", ".jpg", ".jpeg", ".webp", ".gif", ".bmp", ".tga", ".dds",
        ".mp4", ".webm", ".ogv", ".mov", ".mkv", ".mp3", ".ogg", ".wav", ".flac", ".m4a", ".aac",
        ".mdl", ".frag", ".vert", ".h", ".html", ".htm", ".pkg", ".mpkg", ".ttf", ".otf", ".woff", ".woff2"
    };

    /// <summary>Erstellt einen Online-Web-Wallpaper-Eintrag (z. B. https://...) in der Bibliothek.</summary>
    public static string CreateWebUrlEntry(string url, string? customTitle = null)
    {
        Directory.CreateDirectory(Config.WallpaperDir);
        var uri = new Uri(url);
        var title = string.IsNullOrWhiteSpace(customTitle)
            ? uri.Host.Replace("www.", "", StringComparison.OrdinalIgnoreCase)
            : customTitle.Trim();
        var dir = AllocateTargetDir("Web - " + title, null);
        Directory.CreateDirectory(dir);

        var manifestPath = Path.Combine(dir, ManifestFileName);
        var manifest = new WebWallpaperManifest
        {
            Type = "web",
            Title = title,
            Url = url,
            ConverterVersion = CurrentConverterVersion
        };
        File.WriteAllText(manifestPath, JsonSerializer.Serialize(manifest, new JsonSerializerOptions { WriteIndented = true }));
        return manifestPath;
    }

    /// <summary>Kopiert ein lokales Web-Wallpaper (HTML-Ordner oder einzelne .html-Datei) in die Bibliothek.</summary>
    public static async Task<string> ImportWebAsync(
        string sourceFolderOrHtml,
        string title,
        string? entryRelative,
        string? previewFile,
        CancellationToken ct,
        string? sourceId = null,
        string? userPropertiesOverrideJson = null)
    {
        Directory.CreateDirectory(Config.WallpaperDir);
        var targetDir = AllocateTargetDir("WE - " + title, sourceId);
        Directory.CreateDirectory(targetDir);

        string entryName;
        if (File.Exists(sourceFolderOrHtml))
        {
            var srcDir = Path.GetDirectoryName(sourceFolderOrHtml)!;
            entryName = Path.GetFileName(sourceFolderOrHtml);
            if (File.Exists(Path.Combine(srcDir, "project.json")))
                await CopyDirectoryAsync(srcDir, targetDir, ct);
            else
                File.Copy(sourceFolderOrHtml, Path.Combine(targetDir, entryName), true);
        }
        else
        {
            await CopyDirectoryAsync(sourceFolderOrHtml, targetDir, ct);
            entryName = string.IsNullOrWhiteSpace(entryRelative) ? "index.html" : entryRelative.Replace('\\', '/').TrimStart('/');
            if (!File.Exists(Path.Combine(targetDir, entryName.Replace('/', '\\'))))
            {
                var anyHtml = Directory.EnumerateFiles(targetDir, "*.htm*", SearchOption.AllDirectories).FirstOrDefault();
                if (anyHtml != null) entryName = Path.GetRelativePath(targetDir, anyHtml).Replace('\\', '/');
            }
        }

        string? relPreview = CopyPreviewIfNeeded(previewFile, targetDir);
        var manifest = new WebWallpaperManifest
        {
            Type = "web",
            Title = title,
            Entry = entryName,
            Preview = relPreview,
            SourceId = sourceId,
            UserPropertiesJson = userPropertiesOverrideJson,
            ConverterVersion = CurrentConverterVersion
        };
        var manifestPath = Path.Combine(targetDir, ManifestFileName);
        await File.WriteAllTextAsync(manifestPath, JsonSerializer.Serialize(manifest, new JsonSerializerOptions { WriteIndented = true }), ct);
        using (ParityLog.BeginImportScope(targetDir, title, "web", sourceFolderOrHtml, sourceId))
            ParityLog.FinishImportScope(manifestPath, CurrentConverterVersion);
        return manifestPath;
    }

    /// <summary>
    /// Verpackt WebM-, MKV-, OGV-, MOV-, MP4- oder animierte GIF-/WebP-Wallpaper
    /// als GPU-beschleunigtes WebView2-Video-Wallpaper (läuft 100 % ohne ffmpeg oder externe Codecs).
    /// </summary>
    public static async Task<string> ImportWebVideoAsync(
        string sourceMediaFile,
        string title,
        string? previewFile,
        bool isAnimatedImage,
        CancellationToken ct,
        string? sourceId = null)
    {
        Directory.CreateDirectory(Config.WallpaperDir);
        var targetDir = AllocateTargetDir("WE - " + title, sourceId);
        Directory.CreateDirectory(targetDir);

        var ext = Path.GetExtension(sourceMediaFile).ToLowerInvariant();
        if (string.IsNullOrWhiteSpace(ext)) ext = isAnimatedImage ? ".gif" : ".webm";
        var mediaName = "media" + ext;
        var mediaTarget = Path.Combine(targetDir, mediaName);
        await CopyFileAsync(sourceMediaFile, mediaTarget, ct);

        string? relPreview = CopyPreviewIfNeeded(previewFile, targetDir);
        if (relPreview == null && isAnimatedImage)
            relPreview = mediaName;

        string safeTitle = System.Net.WebUtility.HtmlEncode(title);
        string mediaJson = JsonSerializer.Serialize(mediaName);
        string html = isAnimatedImage
            ? """
              <!DOCTYPE html>
              <html lang="de"><head><meta charset="utf-8"/><title>__TITLE__</title>
              <style>*{margin:0;padding:0}html,body{width:100%;height:100%;overflow:hidden;background:#000}img{position:fixed;inset:0;width:100%;height:100%;object-fit:cover;user-select:none;pointer-events:none}</style>
              </head><body><img src=__MEDIA__ alt=""/></body></html>
              """.Replace("__TITLE__", safeTitle).Replace("__MEDIA__", mediaJson)
            : """
              <!DOCTYPE html>
              <html lang="de"><head><meta charset="utf-8"/><title>__TITLE__</title>
              <style>*{margin:0;padding:0}html,body{width:100%;height:100%;overflow:hidden;background:#000}video{position:fixed;inset:0;width:100%;height:100%;object-fit:cover;user-select:none;pointer-events:none}</style>
              </head><body>
              <video id="v" autoplay loop playsinline preload="auto"></video>
              <script>
              (() => {
                const v = document.getElementById('v');
                v.dataset.baseVolume = '1';
                v.src = __MEDIA__;
                function syncAudio() {
                  v.muted = !!window.__feMuted;
                  v.volume = Math.max(0, Math.min(1, Number(window.__feVolume ?? 0.65)));
                  if (v.paused) v.play().catch(() => { v.muted = true; v.play().catch(() => {}); });
                }
                window.__feOnVolumeChange = syncAudio;
                window.__feOnResume = syncAudio;
                syncAudio();
              })();
              </script>
              </body></html>
              """.Replace("__TITLE__", safeTitle).Replace("__MEDIA__", mediaJson);

        await File.WriteAllTextAsync(Path.Combine(targetDir, "index.html"), html, Encoding.UTF8, ct);

        var manifest = new WebWallpaperManifest
        {
            Type = isAnimatedImage ? "gif" : "video-web",
            Title = title,
            Entry = "index.html",
            Media = mediaName,
            Preview = relPreview,
            SourceId = sourceId,
            ConverterVersion = CurrentConverterVersion
        };
        var manifestPath = Path.Combine(targetDir, ManifestFileName);
        await File.WriteAllTextAsync(manifestPath, JsonSerializer.Serialize(manifest, new JsonSerializerOptions { WriteIndented = true }), ct);
        using (ParityLog.BeginImportScope(targetDir, title, "video", Path.GetDirectoryName(sourceMediaFile), sourceId))
            ParityLog.FinishImportScope(manifestPath, CurrentConverterVersion);
        return manifestPath;
    }

    /// <summary>Importiert ein Wallpaper-Engine-Anwendungs-Wallpaper (type="application", .exe) in die Bibliothek.</summary>
    public static async Task<string> ImportApplicationAsync(
        string sourceFolder,
        string title,
        string? exeRelative,
        string? previewFile,
        CancellationToken ct,
        string? sourceId = null,
        string? arguments = null)
    {
        Directory.CreateDirectory(Config.WallpaperDir);
        var targetDir = AllocateTargetDir("WE - " + title, sourceId);
        Directory.CreateDirectory(targetDir);

        string exeFull = "";
        if (!string.IsNullOrWhiteSpace(exeRelative))
        {
            var cleanedExe = exeRelative.Replace('/', '\\').TrimStart('\\');
            if (!Path.IsPathRooted(cleanedExe))
            {
                var srcBase = Path.GetFullPath(sourceFolder).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
                var cand = Path.GetFullPath(Path.Combine(sourceFolder, cleanedExe));
                if (cand.StartsWith(srcBase, StringComparison.OrdinalIgnoreCase) && File.Exists(cand))
                    exeFull = cand;
            }
        }
        if (string.IsNullOrEmpty(exeFull))
            exeFull = Directory.EnumerateFiles(sourceFolder, "*.exe", SearchOption.AllDirectories).FirstOrDefault() ?? "";

        long totalBytes = 0;
        const long maxStandaloneAppBytes = 4L * 1024 * 1024 * 1024; // Bis 4 GB komplett standalone kopieren (läuft ohne Steam/WE!)
        try
        {
            foreach (var f in Directory.EnumerateFiles(sourceFolder, "*", SearchOption.AllDirectories))
            {
                totalBytes += new FileInfo(f).Length;
                if (totalBytes > maxStandaloneAppBytes) break;
            }
        }
        catch { }

        string exeEntry;
        if (totalBytes <= maxStandaloneAppBytes && !string.IsNullOrEmpty(exeFull))
        {
            await CopyDirectoryAsync(sourceFolder, targetDir, ct);
            exeEntry = Path.GetRelativePath(sourceFolder, exeFull).Replace('\\', '/');
        }
        else
        {
            exeEntry = exeFull;
        }

        string? relPreview = CopyPreviewIfNeeded(previewFile, targetDir);
        var manifest = new WebWallpaperManifest
        {
            Type = "application",
            Title = title,
            Executable = exeEntry,
            Arguments = string.IsNullOrWhiteSpace(arguments) ? null : arguments,
            Preview = relPreview,
            SourceId = sourceId,
            ConverterVersion = CurrentConverterVersion
        };
        var manifestPath = Path.Combine(targetDir, ManifestFileName);
        await File.WriteAllTextAsync(manifestPath, JsonSerializer.Serialize(manifest, new JsonSerializerOptions { WriteIndented = true }), ct);
        using (ParityLog.BeginImportScope(targetDir, title, "application", sourceFolder, sourceId))
            ParityLog.FinishImportScope(manifestPath, CurrentConverterVersion);
        return manifestPath;
    }

    /// <summary>
    /// Importiert eine Wallpaper-Engine-Szene (.pkg/.mpkg oder entpackter Projektordner):
    /// entpackt alle Texturen (.tex inkl. TEXB0004-Videos &amp; mehrseitigen TEXS-Spritesheets),
    /// Effekt-Masken/Flowmaps, Sounds/Playlists, Partikel &amp; Keyframe-Animationen aus scene.json
    /// und erzeugt einen hardwarebeschleunigten WebGL2-Szenen-Renderer.
    /// </summary>
    public static async Task<string> ImportSceneAsync(
        string sourceFolder,
        string title,
        string? pkgRelative,
        string? previewFile,
        CancellationToken ct,
        string? sourceId = null,
        string? userPropertiesOverrideJson = null,
        IReadOnlyList<string>? steamLibraries = null,
        string? explicitTargetDir = null)
    {
        Directory.CreateDirectory(Config.WallpaperDir);
        var targetDir = !string.IsNullOrWhiteSpace(explicitTargetDir)
            ? explicitTargetDir
            : AllocateTargetDir("WE - " + title, sourceId);
        Directory.CreateDirectory(targetDir);
        string? existingPreview = null;
        if (string.IsNullOrWhiteSpace(previewFile))
        {
            var prevManifest = WebWallpaperWindow.TryReadManifest(Path.Combine(targetDir, ManifestFileName));
            if (!string.IsNullOrWhiteSpace(prevManifest?.Preview) &&
                !prevManifest.Preview.StartsWith("assets/", StringComparison.OrdinalIgnoreCase) &&
                File.Exists(Path.Combine(targetDir, prevManifest.Preview)))
                existingPreview = prevManifest.Preview;
        }
        var assetsDir = Path.Combine(targetDir, "assets");
        // Alte Assets beim Neu-Konvertieren sauber entfernen
        try { if (Directory.Exists(assetsDir)) Directory.Delete(assetsDir, true); } catch { }
        Directory.CreateDirectory(assetsDir);

        var sceneData = new SceneRenderData { Title = title };
        using var parityScope = ParityLog.BeginImportScope(targetDir, title, "scene", sourceFolder, sourceId);

        await Task.Run(() =>
        {
            try
            {
                var libs = steamLibraries ?? WallpaperEngineImporter.DiscoverSteamLibraries();
                using var vfs = SceneVfs.Build(sourceFolder, pkgRelative, libs);
                var userProps = LoadUserProperties(sourceFolder, userPropertiesOverrideJson);
                sceneData.UserProps = userProps;
                var decodedCache = new Dictionary<string, DecodedTex?>(StringComparer.OrdinalIgnoreCase);
                int assetCounter = 0;

                DecodedTex? ExtractTextureAsset(string? rawRef, Rg88Mode rg88Mode = Rg88Mode.Sprite)
                {
                    if (string.IsNullOrWhiteSpace(rawRef)) return null;
                    var candidates = BuildAssetPathCandidates(rawRef, "materials", [".tex", ".png", ".jpg", ".jpeg", ".webp", ".gif", ".mp4", ".webm", ".bmp", ".tga", ".dds"]);
                    string cachePrefix = rg88Mode switch { Rg88Mode.FlowMap => "flow|", Rg88Mode.Mask => "mask|", Rg88Mode.Opaque => "opaque|", _ => "tex|" };
                    bool anyFoundInVfs = false;
                    string? foundPath = null;
                    foreach (var cand in candidates)
                    {
                        var cacheKey = cachePrefix + cand;
                        if (decodedCache.TryGetValue(cacheKey, out var hit)) return hit;
                        var bytes = vfs.TryRead(cand);
                        if (bytes == null || bytes.Length < 12) continue;
                        anyFoundInVfs = true;
                        foundPath = cand;

                        var ext = Path.GetExtension(cand).ToLowerInvariant();
                        DecodedTex? dec = null;
                        var stem = $"tex_{++assetCounter}";

                        if (ext == ".tex")
                            dec = TryDecodeTex(bytes, assetsDir, stem, rg88Mode);
                        else if (ext is ".mp4" or ".webm" or ".ogv" or ".mov")
                        {
                            var fn = stem + ext;
                            File.WriteAllBytes(Path.Combine(assetsDir, fn), bytes);
                            dec = new DecodedTex(fn, 1920, 1080, 1920, 1080, IsVideo: true, Frames: null, AtlasFiles: null);
                        }
                        else if (ext is ".png" or ".jpg" or ".jpeg" or ".webp" or ".gif" or ".bmp")
                        {
                            var fn = stem + ext;
                            var p = Path.Combine(assetsDir, fn);
                            File.WriteAllBytes(p, bytes);
                            TryReadImageDimensions(p, out int w, out int h);
                            int rw = w > 0 ? w : 512, rh = h > 0 ? h : 512;
                            dec = new DecodedTex(fn, rw, rh, rw, rh, IsVideo: false, Frames: null, AtlasFiles: null);
                        }
                        else if (ext == ".dds")
                            dec = TryDecodeDds(bytes, assetsDir, stem, null, rg88Mode: rg88Mode);
                        else if (ext == ".tga")
                            dec = TryDecodeTga(bytes, assetsDir, stem, null);

                        decodedCache[cacheKey] = dec;
                        if (dec != null)
                        {
                            ParityLog.UpdateImportStats(st => st.TexturesDecoded++);
                            return dec;
                        }
                    }
                    ParityLog.UpdateImportStats(st => st.TexturesFailed++);
                    if (anyFoundInVfs)
                        ParityLog.RecordImport("ERROR", "TEXTURE", "TEX_DECODE_FAILED", "Textur im Paket gefunden, aber Decodierung fehlgeschlagen.", sourceRef: foundPath ?? rawRef);
                    else
                        ParityLog.RecordImport("ERROR", "TEXTURE", "TEX_NOT_FOUND", "Referenzierte Textur nicht im PKG/Projekt/WE-Assets gefunden.", sourceRef: rawRef);
                    return null;
                }

                // 1) scene.json parsen (falls vorhanden)
                var declaredScene = !string.IsNullOrWhiteSpace(pkgRelative) &&
                    pkgRelative.EndsWith(".json", StringComparison.OrdinalIgnoreCase) &&
                    !Path.GetFileName(pkgRelative).Equals("project.json", StringComparison.OrdinalIgnoreCase)
                    ? vfs.TryRead(pkgRelative) : null;
                var sceneBytes = declaredScene ?? vfs.TryRead("scene.json") ?? vfs.TryReadByFileName("scene.json");
                if (sceneBytes != null)
                {
                    ParseFullSceneJson(sceneBytes, vfs, userProps, assetsDir, ExtractTextureAsset, ref assetCounter, sceneData, ct);
                }
                else
                {
                    ParityLog.RecordImport("ERROR", "SCENE", "SCENE_JSON_MISSING", "scene.json nicht im PKG oder Projektordner gefunden — Szene kann nicht 1:1 rekonstruiert werden.", sourceRef: pkgRelative ?? "scene.json");
                }

                // 2) Audio-Fallback: Falls scene.json keine Sounds eingetragen hat, aber im Projekt/PKG Sounddateien liegen
                if (sceneData.SoundGroups.Count == 0)
                {
                    var fallbackTracks = new List<string>();
                    foreach (var path in vfs.ProjectPaths)
                    {
                        if (ct.IsCancellationRequested || fallbackTracks.Count >= 12) break;
                        var ext = Path.GetExtension(path).ToLowerInvariant();
                        if (ext is not (".mp3" or ".ogg" or ".wav" or ".flac" or ".m4a" or ".aac")) continue;
                        var data = vfs.TryRead(path);
                        if (data == null || data.Length < 512 || data.Length > 60 * 1024 * 1024) continue;
                        var fn = $"sound_{++assetCounter}{ext}";
                        File.WriteAllBytes(Path.Combine(assetsDir, fn), data);
                        fallbackTracks.Add("assets/" + fn);
                    }
                    if (fallbackTracks.Count > 0)
                    {
                        ParityLog.RecordImport("WARN", "AUDIO", "AUDIO_FALLBACK", $"Keine Sound-Gruppen in scene.json — {fallbackTracks.Count} Audiodateien per Fallback im Loop eingebunden.");
                        sceneData.SoundGroups.Add(new SceneSoundGroupSpec
                        {
                            Tracks = fallbackTracks,
                            Volume = 0.85,
                            Mode = "loop"
                        });
                    }
                }

                // 3) Visueller Fallback: Falls scene.json keine Ebenen aufgelöst hat, alle Projekt-Medien direkt extrahieren
                if (sceneData.Layers.Count == 0 && sceneData.Meshes.Count == 0)
                {
                    ParityLog.RecordImport("ERROR", "SCENE", "VISUAL_FALLBACK", "scene.json hat 0 Ebenen und 0 3D-Meshes aufgelöst — roher Medien-Fallback aktiv (nicht 1:1).");
                    ParityLog.UpdateImportStats(st => st.FallbackMode = "visual_fallback");
                    var fallbackVisuals = new List<(DecodedTex Dec, string Name, long Area)>();
                    foreach (var path in vfs.ProjectPaths)
                    {
                        if (ct.IsCancellationRequested) break;
                        var ext = Path.GetExtension(path).ToLowerInvariant();
                        if (ext is ".mp4" or ".webm" or ".ogv" && fallbackVisuals.Count < 16)
                        {
                            var data = vfs.TryRead(path);
                            if (data != null && data.Length > 2048 && data.Length < 350 * 1024 * 1024)
                            {
                                var fn = $"vid_{++assetCounter}{ext}";
                                File.WriteAllBytes(Path.Combine(assetsDir, fn), data);
                                fallbackVisuals.Add((new DecodedTex(fn, 1920, 1080, 1920, 1080, IsVideo: true, Frames: null, AtlasFiles: null), path, 1920L * 1080 * 4));
                            }
                        }
                        else if ((ext == ".tex" || ext is ".png" or ".jpg" or ".jpeg" or ".webp" or ".gif") && fallbackVisuals.Count < 40)
                        {
                            var fileName = Path.GetFileName(path);
                            if (fileName.StartsWith("preview.", StringComparison.OrdinalIgnoreCase)) continue;
                            if (path.Contains("/masks/", StringComparison.OrdinalIgnoreCase) || path.StartsWith("masks/", StringComparison.OrdinalIgnoreCase)) continue;
                            var dec = ExtractTextureAsset(path, Rg88Mode.Sprite);
                            if (dec != null && (dec.IsVideo || (dec.Width >= 128 && dec.Height >= 128)))
                                fallbackVisuals.Add((dec, path, dec.IsVideo ? 8_000_000L : (long)dec.Width * dec.Height));
                        }
                    }

                    var ordered = fallbackVisuals
                        .OrderByDescending(x => x.Dec.IsVideo)
                        .ThenByDescending(x => x.Dec.Frames != null && x.Dec.Frames.Count > 1)
                        .ThenByDescending(x => x.Area)
                        .Take(8)
                        .ToList();

                    for (int i = 0; i < ordered.Count; i++)
                    {
                        var (dec, name, _) = ordered[i];
                        bool isMaskLike = name.Contains("mask", StringComparison.OrdinalIgnoreCase) ||
                                          name.Contains("noise", StringComparison.OrdinalIgnoreCase) ||
                                          name.Contains("flow", StringComparison.OrdinalIgnoreCase);
                        if (i > 0 && isMaskLike) continue;

                        sceneData.Layers.Add(new SceneLayerSpec
                        {
                            Id = -(i + 1),
                            Src = "assets/" + dec.FileName,
                            AtlasFiles = dec.AtlasFiles?.Select(f => "assets/" + f).ToList(),
                            AtlasWidth = dec.AtlasWidth,
                            AtlasHeight = dec.AtlasHeight,
                            IsVideo = dec.IsVideo,
                            FullCover = i == 0,
                            Width = dec.Width,
                            Height = dec.Height,
                            X = sceneData.OrthoW / 2.0,
                            Y = sceneData.OrthoH / 2.0,
                            ScaleX = 1.0,
                            ScaleY = 1.0,
                            Alpha = i == 0 ? 1.0 : 0.85,
                            Blend = i == 0 ? "normal" : "screen",
                            ParallaxX = i == 0 ? 0.45 : 0.75 + i * 0.15,
                            ParallaxY = i == 0 ? 0.45 : 0.75 + i * 0.15,
                            Frames = dec.Frames
                        });
                    }
                }
            }
            catch (Exception ex)
            {
                ParityLog.RecordImport("ERROR", "SCENE", "IMPORT_EXCEPTION", "Ausnahme beim Importieren der Szene.", details: ex.ToString());
                Config.Log(ex);
            }
        }, ct);

        // Preview-Bild / animiertes preview.gif sichern
        string? relPreview = CopyPreviewIfNeeded(previewFile, targetDir);
        string? animGifRel = null;
        var gifPath = Path.Combine(sourceFolder, "preview.gif");
        if (File.Exists(gifPath))
        {
            try
            {
                File.Copy(gifPath, Path.Combine(assetsDir, "preview.gif"), true);
                animGifRel = "assets/preview.gif";
            }
            catch { }
        }

        if (sceneData.Layers.Count == 0 && sceneData.Meshes.Count == 0)
        {
            ParityLog.RecordImport("ERROR", "SCENE", "PREVIEW_ONLY_FALLBACK", "Keine visuellen Ebenen/Meshes extrahierbar — zeige nur statisches Preview-Bild/GIF (nicht 1:1).");
            ParityLog.UpdateImportStats(st => st.FallbackMode = "preview_fallback");
            var fallbackSrc = animGifRel ?? relPreview;
            if (!string.IsNullOrEmpty(fallbackSrc))
            {
                sceneData.Layers.Add(new SceneLayerSpec
                {
                    Id = -1,
                    Src = fallbackSrc,
                    FullCover = true,
                    X = sceneData.OrthoW / 2.0,
                    Y = sceneData.OrthoH / 2.0,
                    ScaleX = 1,
                    ScaleY = 1,
                    Alpha = 1,
                    Blend = "normal",
                    ParallaxX = 0.5,
                    ParallaxY = 0.5
                });
            }
        }

        if (relPreview == null) relPreview = existingPreview;
        if (relPreview == null && sceneData.Layers.Count > 0)
        {
            var firstImg = sceneData.Layers.FirstOrDefault(l => !l.IsVideo && !string.IsNullOrEmpty(l.Src));
            if (firstImg != null) relPreview = firstImg.Src;
        }

        var html = BuildMultiLayerSceneHtml(sceneData);
        await File.WriteAllTextAsync(Path.Combine(targetDir, "index.html"), html, Encoding.UTF8, ct);

        var srcProj = Path.Combine(sourceFolder, "project.json");
        if (File.Exists(srcProj))
            try { File.Copy(srcProj, Path.Combine(targetDir, "project.json"), true); } catch { }

        var manifest = new WebWallpaperManifest
        {
            Type = "scene",
            HasModelRendererUpdate = true,
            Title = title,
            Entry = "index.html",
            Preview = relPreview,
            SourceId = sourceId,
            SourceFolder = sourceFolder,
            UserPropertiesJson = userPropertiesOverrideJson,
            ConverterVersion = CurrentConverterVersion
        };
        var manifestPath = Path.Combine(targetDir, ManifestFileName);
        await File.WriteAllTextAsync(manifestPath, JsonSerializer.Serialize(manifest, new JsonSerializerOptions { WriteIndented = true }), ct);
        ParityLog.UpdateImportStats(st =>
        {
            st.LayersCount = sceneData.Layers.Count;
            st.MeshesCount = sceneData.Meshes.Count;
            st.ParticlesCount = sceneData.Particles.Count;
            st.EffectsCount = sceneData.Layers.Sum(l => l.Effects.Count);
            st.CustomShaderEffectsCount = sceneData.Layers.Sum(l => l.Effects.Count(e => e.CustomPipeline != null));
            st.BuiltinFallbackEffectsCount = st.EffectsCount - st.CustomShaderEffectsCount;
            st.TextsCount = sceneData.Texts.Count;
            st.SoundGroupsCount = sceneData.SoundGroups.Count;
            st.ScriptsCount = sceneData.Nodes.Sum(n =>
                (n.OriginScript != null ? 1 : 0) + (n.ScaleScript != null ? 1 : 0) + (n.AngleScript != null ? 1 : 0) +
                (n.AlphaScript != null ? 1 : 0) + (n.ColorScript != null ? 1 : 0) + (n.VisibleScript != null ? 1 : 0))
                + sceneData.Texts.Count(t => !string.IsNullOrEmpty(t.TextScript));
        });
        ParityLog.FinishImportScope(manifestPath, CurrentConverterVersion);
        try
        {
            var dbg = new
            {
                converterVersion = CurrentConverterVersion,
                orthoW = sceneData.OrthoW,
                orthoH = sceneData.OrthoH,
                meshes = sceneData.Meshes.Select(m => new { m.Material, m.Texture }),
                layers = sceneData.Layers.Select(l => new
                {
                    l.Id, l.ZOrder, l.Name, l.Src, l.IsVideo, l.IsEffectLayer, l.Width, l.Height, l.HasPuppetMdl,
                    puppetBones = l.Puppet?.Bones.Count ?? 0,
                    puppetAnims = l.Puppet?.Anims.Count ?? 0,
                    frames = l.Frames?.Count ?? 0,
                    effects = l.Effects.Select(e => new { e.Kind, e.Strength, e.Speed, e.Scale, e.Amount, e.MaskSrc, e.FlowSrc, e.BlendSrc, e.BlendMode })
                }),
                particles = sceneData.Particles.Select(p => new
                {
                    p.ZOrder, p.Src, p.Count, p.Rate, p.AnimationMode, p.TrailMode, p.X, p.Y, p.EmitW, p.EmitH,
                    p.VxMin, p.VxMax, p.VyMin, p.VyMax, p.GravityX, p.GravityY, p.LifeMin, p.LifeMax,
                    frames = p.Frames?.Count ?? 0
                }),
                texts = sceneData.Texts.Select(t => new { t.Id, t.ZOrder, t.Text, hasScript = !string.IsNullOrEmpty(t.TextScript) }),
                soundGroups = sceneData.SoundGroups.Select(g => new { g.Mode, g.Volume, tracks = g.Tracks.Count })
            };
            await File.WriteAllTextAsync(Path.Combine(targetDir, "scene-debug.json"),
                JsonSerializer.Serialize(dbg, new JsonSerializerOptions { WriteIndented = true }), ct);
        }
        catch { }
        return manifestPath;
    }

    // ---------- Scene Graph Models ----------
    sealed class SceneRenderData
    {
        public string Title { get; set; } = "";
        public double OrthoW { get; set; } = 1920;
        public double OrthoH { get; set; } = 1080;
        public string ClearColor { get; set; } = "#0b0d14";
        public bool Parallax { get; set; } = true;
        public double ParallaxAmount { get; set; } = 0.5;
        public double ParallaxDelay { get; set; } = 0.1;
        public double ParallaxMouseInfluence { get; set; } = 1.0;
        public bool CameraShake { get; set; }
        public double CameraShakeAmplitude { get; set; } = 0.5;
        public double CameraShakeRoughness { get; set; } = 1.0;
        public double CameraShakeSpeed { get; set; } = 1.0;
        public bool Bloom { get; set; } = false;
        public double BloomStrength { get; set; } = 1.5;
        public double BloomThreshold { get; set; } = 0.65;
        public ModelEnvironment? Environment3D { get; set; }
        public List<Mesh> Meshes { get; } = new();
        public double[][]? Camera { get; set; }
        public List<SceneNodeSpec> Nodes { get; } = new();
        public List<SceneLayerSpec> Layers { get; } = new();
        public List<SceneParticleSpec> Particles { get; } = new();
        public List<SceneSoundGroupSpec> SoundGroups { get; } = new();
        public List<SceneTextSpec> Texts { get; } = new();
        public List<SceneFontSpec> Fonts { get; } = new();
        public Dictionary<string, JsonElement>? UserProps { get; set; }
    }

    sealed class AnimKeyframe
    {
        public double F { get; set; } // frame
        public double V { get; set; } // value
        public double Bx { get; set; }
        public double By { get; set; }
        public double Fx { get; set; }
        public double Fy { get; set; }
    }

    sealed class AnimTrack
    {
        public double Fps { get; set; } = 30;
        public double Length { get; set; }
        public string Mode { get; set; } = "loop";
        public List<AnimKeyframe>? C0 { get; set; }
        public List<AnimKeyframe>? C1 { get; set; }
        public List<AnimKeyframe>? C2 { get; set; }
    }

    sealed class SceneNodeSpec
    {
        public int Id { get; set; }
        public int? ParentId { get; set; }
        public string? Name { get; set; }
        public double X { get; set; }
        public double Y { get; set; } // WE Y-up Koordinaten!
        public double Z { get; set; }
        public double ScaleX { get; set; } = 1;
        public double ScaleY { get; set; } = 1;
        public double ScaleZ { get; set; } = 1;
        public double AngleX { get; set; }
        public double AngleY { get; set; }
        public double AngleRad { get; set; }
        public double Alpha { get; set; } = 1;
        public string? Color { get; set; }
        public bool Visible { get; set; } = true;
        public AnimTrack? OriginAnim { get; set; }
        public AnimTrack? ScaleAnim { get; set; }
        public AnimTrack? AngleAnim { get; set; }
        public AnimTrack? AlphaAnim { get; set; }
        public string? OriginScript { get; set; }
        public string? ScaleScript { get; set; }
        public string? AngleScript { get; set; }
        public string? AlphaScript { get; set; }
        public string? ColorScript { get; set; }
        public string? VisibleScript { get; set; }
    }

    sealed class BoneSimSpec
    {
        public double Gravity { get; set; } = 0;
        public double Stiffness { get; set; } = 25;
        public double Damping { get; set; } = 0.85;
        public double Mass { get; set; } = 1.0;
        public double MinAngle { get; set; } = -0.6;
        public double MaxAngle { get; set; } = 0.6;
        public double Drag { get; set; } = 0.2;
    }

    sealed class PuppetBoneSpec
    {
        public string? Name { get; set; }
        public int Parent { get; set; } = -1;
        public float[] Mat { get; set; } = Array.Empty<float>(); // 16 floats column-major
        public BoneSimSpec? Sim { get; set; }
    }

    sealed class PuppetAttachmentSpec
    {
        public int BoneIndex { get; set; }
        public string Name { get; set; } = "";
        public float[] Mat { get; set; } = Array.Empty<float>();
    }

    sealed class PuppetAnimSpec
    {
        public int Id { get; set; }
        public string Name { get; set; } = "";
        public string Mode { get; set; } = "loop";
        public double Fps { get; set; } = 30;
        public int Length { get; set; } = 1;
        public List<float[]> BoneFrames { get; set; } = new(); // per bone: flat [px,py,pz,ax,ay,az,sx,sy,sz, ...]
    }

    sealed class PuppetAnimLayerSpec
    {
        public int AnimId { get; set; }
        public double Blend { get; set; } = 1.0;
        public double Rate { get; set; } = 1.0;
        public bool Visible { get; set; } = true;
    }

    sealed class ScenePuppetSpec
    {
        public float[] Pos { get; set; } = Array.Empty<float>(); // 3 floats per vertex
        public float[] Uv { get; set; } = Array.Empty<float>();  // 2 floats per vertex
        public int[] Bi { get; set; } = Array.Empty<int>();      // 4 bone indices per vertex
        public float[] Bw { get; set; } = Array.Empty<float>();  // 4 bone weights per vertex
        public int[] Idx { get; set; } = Array.Empty<int>();     // triangle indices
        public List<PuppetBoneSpec> Bones { get; set; } = new();
        public List<PuppetAnimSpec> Anims { get; set; } = new();
        public List<PuppetAnimLayerSpec> AnimLayers { get; set; } = new();
        public List<PuppetAttachmentSpec>? Attachments { get; set; }
    }

    sealed class SceneEffectSpec
    {
        public string Kind { get; set; } = "";
        public double Speed { get; set; } = 1.0;
        public double Strength { get; set; } = 0.15;
        public double Scale { get; set; } = 5.0;
        public double Amount { get; set; } = 1.0;
        public double Power { get; set; } = 1.4;
        public double Friction { get; set; }
        public double Phase { get; set; }
        public double TimeOffset { get; set; }
        public double SpeedX { get; set; }
        public double SpeedY { get; set; }
        public bool HasExplicitScroll { get; set; }
        public double DirX { get; set; } = 1.0;
        public double DirY { get; set; } = 0.25;
        public double Min { get; set; }
        public double Max { get; set; } = 1.0;
        public bool Invert { get; set; }
        public bool PulseAlpha { get; set; } = true;
        public bool PulseColor { get; set; } = true;
        public string? BlendSrc { get; set; }
        public string? BlendMode { get; set; }
        public double Brightness { get; set; } = 1.0;
        public double Contrast { get; set; } = 1.0;
        public double Saturation { get; set; } = 1.0;
        public double Hue { get; set; }
        public double Tolerance { get; set; } = 0.12;
        public double Fuzziness { get; set; } = 0.08;
        public double OffsetX { get; set; }
        public double OffsetY { get; set; }
        public double ScaleX { get; set; } = 1.0;
        public double ScaleY { get; set; } = 1.0;
        public double Angle { get; set; }
        public double Ratio { get; set; } = 1.0;
        public double Perspective { get; set; }
        public string? MaskSrc { get; set; }
        public string? FlowSrc { get; set; }
        public string? Color { get; set; }
        public CustomEffectPipelineSpec? CustomPipeline { get; set; }
    }

    sealed class SceneLayerSpec
    {
        public int Id { get; set; }
        public int ZOrder { get; set; }
        public int? ParentId { get; set; }
        public string? Name { get; set; }
        public bool HasPuppetMdl { get; set; }
        public ScenePuppetSpec? Puppet { get; set; }
        public string Src { get; set; } = "";
        public List<string>? AtlasFiles { get; set; }
        public int AtlasWidth { get; set; }
        public int AtlasHeight { get; set; }
        public bool IsVideo { get; set; }
        public bool IsSolid { get; set; }
        public bool IsEffectLayer { get; set; }
        public bool FullCover { get; set; }
        public bool Nearest { get; set; }
        public bool ClampUVs { get; set; }
        public CustomShaderPassSpec? CustomMaterialShader { get; set; }
        public double Width { get; set; }
        public double Height { get; set; }
        public double X { get; set; } // WE Y-up Koordinaten (wird im Renderer transformiert)
        public double Y { get; set; }
        public double ScaleX { get; set; } = 1;
        public double ScaleY { get; set; } = 1;
        public double AngleRad { get; set; }
        public double Alpha { get; set; } = 1;
        public string Alignment { get; set; } = "center";
        public string Blend { get; set; } = "normal";
        public string? Tint { get; set; }
        public double ParallaxX { get; set; } = 0.5;
        public double ParallaxY { get; set; } = 0.5;
        public List<SceneEffectSpec> Effects { get; set; } = new();
        public List<TexSpriteFrame>? Frames { get; set; }
        public AnimTrack? OriginAnim { get; set; }
        public AnimTrack? ScaleAnim { get; set; }
        public AnimTrack? AngleAnim { get; set; }
        public AnimTrack? AlphaAnim { get; set; }
    }

    sealed class ParticleEmitZone
    {
        public double OriginX { get; set; }
        public double OriginY { get; set; }
        public double EmitW { get; set; }
        public double EmitH { get; set; }
        public double DistMinX { get; set; }
        public double DistMinY { get; set; }
        public bool Sphere { get; set; }
        public double Weight { get; set; } = 1.0;
    }

    sealed class SceneParticleSpec
    {
        public int Id { get; set; }
        public int ZOrder { get; set; }
        public int? ParentId { get; set; }
        public string? Src { get; set; }
        public List<string>? AtlasFiles { get; set; }
        public int AtlasWidth { get; set; }
        public int AtlasHeight { get; set; }
        public List<TexSpriteFrame>? Frames { get; set; }
        public string AnimationMode { get; set; } = "sequence";
        public double SequenceMult { get; set; } = 1.0;
        public double X { get; set; } // WE Y-up
        public double Y { get; set; }
        public double ScaleX { get; set; } = 1.0;
        public double ScaleY { get; set; } = 1.0;
        public double AngleRad { get; set; }
        public double SpeedMult { get; set; } = 1.0;
        public double EmitOriginX { get; set; }
        public double EmitOriginY { get; set; }
        public double EmitW { get; set; } = 1920;
        public double EmitH { get; set; } = 1080;
        public double DistMinX { get; set; }
        public double DistMinY { get; set; }
        public bool SphereEmitter { get; set; }
        public List<ParticleEmitZone>? EmitZones { get; set; }
        public int Count { get; set; } = 48;
        public double Rate { get; set; } = 12;
        public int Instantaneous { get; set; }
        public double LifeMin { get; set; } = 2.0;
        public double LifeMax { get; set; } = 6.0;
        public double SizeMin { get; set; } = 10;
        public double SizeMax { get; set; } = 28;
        public double VxMin { get; set; }
        public double VxMax { get; set; }
        public double VyMin { get; set; }
        public double VyMax { get; set; }
        public double GravityX { get; set; }
        public double GravityY { get; set; }
        public double Drag { get; set; }
        public double AngDrag { get; set; }
        public double TurbSpeed { get; set; }
        public double TurbScale { get; set; }
        public double FadeIn { get; set; } = 0.15;
        public double FadeOut { get; set; } = 0.75;
        public double SizeStart { get; set; } = 1.0;
        public double SizeEnd { get; set; } = 1.0;
        public double SizeChangeStart { get; set; }
        public double SizeChangeEnd { get; set; } = 1.0;
        public string? ColorStart { get; set; }
        public string? ColorEnd { get; set; }
        public double ColorChangeStart { get; set; }
        public double ColorChangeEnd { get; set; } = 1.0;
        public double? AlphaStart { get; set; }
        public double? AlphaEnd { get; set; }
        public double AlphaChangeStart { get; set; }
        public double AlphaChangeEnd { get; set; } = 1.0;
        public double OscAlphaFreq { get; set; }
        public double OscAlphaScale { get; set; }
        public double OscSizeFreq { get; set; }
        public double OscSizeScale { get; set; }
        public double OscPosFreq { get; set; }
        public double OscPosScale { get; set; }
        public double VortexSpeed { get; set; }
        public double VortexDistInner { get; set; }
        public double VortexDistOuter { get; set; } = 500;
        public double VortexOffX { get; set; }
        public double VortexOffY { get; set; }
        public double AttractStrength { get; set; }
        public double AttractThreshold { get; set; } = 400;
        public bool AttractMouse { get; set; }
        public double AlphaMin { get; set; } = 1.0;
        public double AlphaMax { get; set; } = 1.0;
        public double RotMin { get; set; }
        public double RotMax { get; set; }
        public double RotXMin { get; set; }
        public double RotXMax { get; set; }
        public double RotYMin { get; set; }
        public double RotYMax { get; set; }
        public double AngVelMin { get; set; }
        public double AngVelMax { get; set; }
        public double AngVelXMin { get; set; }
        public double AngVelXMax { get; set; }
        public double AngVelYMin { get; set; }
        public double AngVelYMax { get; set; }
        public string ColorMin { get; set; } = "#ffffff";
        public string ColorMax { get; set; } = "#ffffff";
        public double Brightness { get; set; } = 1.0;
        public bool TrailMode { get; set; }
        public double TrailLength { get; set; } = 0.08;
        public double LayerAlpha { get; set; } = 1.0;
        public string Blend { get; set; } = "lighter";
        public double ParallaxX { get; set; } = 0.8;
        public double ParallaxY { get; set; } = 0.8;
        public bool EmitFollowMouse { get; set; }
        public bool WorldSpace { get; set; }
        public bool RopeMode { get; set; }
        public List<string>? ColorList { get; set; }
        public double CapVelocity { get; set; }
        public bool CollisionBounds { get; set; }
        public double CollisionBounce { get; set; } = 0.6;
        public double? CollisionPlaneY { get; set; }
        public double BoidsRadius { get; set; }
        public double BoidsStrength { get; set; }
        public double RadialSpeedMin { get; set; }
        public double RadialSpeedMax { get; set; }
        public double ForceStrength { get; set; }
        public double ForceDirX { get; set; }
        public double ForceDirY { get; set; }
        public bool ForceMouse { get; set; }
        public double AudioEmitMult { get; set; }
        public List<SceneParticleChildSpec>? Children { get; set; }
    }

    sealed class SceneParticleChildSpec
    {
        public string Type { get; set; } = "static"; // static, eventfollow, eventspawn, eventdeath
        public double Probability { get; set; } = 1.0;
        public SceneParticleSpec? Particle { get; set; }
    }

    sealed class SceneSoundGroupSpec
    {
        public int Id { get; set; }
        public string? Name { get; set; }
        public List<string> Tracks { get; set; } = new();
        public double Volume { get; set; } = 0.85;
        public string Mode { get; set; } = "loop"; // "loop", "random", "single"
        public double MinTime { get; set; }
        public double MaxTime { get; set; }
        public bool StartSilent { get; set; }
    }

    sealed class SceneTextSpec
    {
        public int Id { get; set; }
        public int ZOrder { get; set; }
        public int? ParentId { get; set; }
        public string? Name { get; set; }
        public string Text { get; set; } = "";
        public string? TextScript { get; set; }
        public string? FontFamily { get; set; }
        public bool DropShadow { get; set; }
        public string? OutlineColor { get; set; }
        public double OutlineSize { get; set; }
        public string Alignment { get; set; } = "center";
        public string VerticalAlignment { get; set; } = "center";
        public double Padding { get; set; }
        public double MaxWidth { get; set; }
        public string? BackgroundColor { get; set; }
        public double X { get; set; } // WE Y-up
        public double Y { get; set; }
        public double FontSize { get; set; } = 42;
        public string Color { get; set; } = "#ffffff";
        public double Alpha { get; set; } = 1;
        public double ParallaxX { get; set; } = 1.0;
        public double ParallaxY { get; set; } = 1.0;
    }

    sealed record TexSpriteFrame(int ImageId, float Duration, float X, float Y, float W, float Wy, float Hx, float H);
    sealed record DecodedTex(string FileName, int Width, int Height, int AtlasWidth, int AtlasHeight, bool IsVideo, List<TexSpriteFrame>? Frames, List<string>? AtlasFiles, bool ClampUVs = false, bool Nearest = false);

    // ---------- User Properties (project.json + Preset Overrides) ----------
    static Dictionary<string, JsonElement> LoadUserProperties(string sourceFolder, string? overrideJson)
    {
        var map = new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase);
        try
        {
            var proj = Path.Combine(sourceFolder, "project.json");
            if (File.Exists(proj))
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(proj), new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
                if (doc.RootElement.TryGetProperty("general", out var gen) &&
                    gen.TryGetProperty("properties", out var props) &&
                    props.ValueKind == JsonValueKind.Object)
                {
                    foreach (var p in props.EnumerateObject())
                    {
                        if (p.Value.ValueKind == JsonValueKind.Object && p.Value.TryGetProperty("value", out var v))
                            map[p.Name] = v.Clone();
                        else
                            map[p.Name] = p.Value.Clone();
                    }
                }
            }
        }
        catch { }

        if (!string.IsNullOrWhiteSpace(overrideJson))
        {
            try
            {
                using var doc = JsonDocument.Parse(overrideJson, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
                if (doc.RootElement.ValueKind == JsonValueKind.Object)
                {
                    foreach (var p in doc.RootElement.EnumerateObject())
                    {
                        if (p.Value.ValueKind == JsonValueKind.Object && p.Value.TryGetProperty("value", out var v))
                            map[p.Name] = v.Clone();
                        else
                            map[p.Name] = p.Value.Clone();
                    }
                }
            }
            catch { }
        }
        return map;
    }

    // ---------- Full scene.json Parser ----------
    static void ParseFullSceneJson(
        byte[] jsonBytes,
        SceneVfs vfs,
        Dictionary<string, JsonElement> userProps,
        string assetsDir,
        Func<string?, Rg88Mode, DecodedTex?> extractTex,
        ref int assetCounter,
        SceneRenderData data,
        CancellationToken ct)
    {
        try
        {
            using var doc = JsonDocument.Parse(jsonBytes, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
            var root = doc.RootElement;

            if (root.TryGetProperty("general", out var gen) && gen.ValueKind == JsonValueKind.Object)
            {
                if (gen.TryGetProperty("orthogonalprojection", out var op) && op.ValueKind == JsonValueKind.Object)
                {
                    if (op.TryGetProperty("width", out var ow) && ow.TryGetDouble(out var w) && w > 64) data.OrthoW = w;
                    if (op.TryGetProperty("height", out var oh) && oh.TryGetDouble(out var h) && h > 64) data.OrthoH = h;
                }
                if (gen.TryGetProperty("clearcolor", out var cc))
                {
                    if (TryParseColorVec(ResolvePropString(cc, userProps), out var hex)) data.ClearColor = hex;
                }
                data.Parallax = ReadBoolProp(gen, "cameraparallax", userProps, true);
                data.ParallaxAmount = Math.Clamp(ReadNumberProp(gen, "cameraparallaxamount", userProps, 0.5), 0, 2);
                data.ParallaxDelay = Math.Clamp(ReadNumberProp(gen, "cameraparallaxdelay", userProps, 0.1), 0.01, 2.0);
                data.ParallaxMouseInfluence = Math.Clamp(ReadNumberProp(gen, "cameraparallaxmouseinfluence", userProps, 1.0), 0, 2);
                data.CameraShake = ReadBoolProp(gen, "camerashake", userProps, false);
                data.CameraShakeAmplitude = Math.Clamp(ReadNumberProp(gen, "camerashakeamplitude", userProps, 0.5), 0, 4);
                data.CameraShakeRoughness = Math.Clamp(ReadNumberProp(gen, "camerashakeroughness", userProps, 1.0), 0.1, 4);
                data.CameraShakeSpeed = Math.Clamp(ReadNumberProp(gen, "camerashakespeed", userProps, 1.0), 0.05, 5);
                data.Bloom = ReadBoolProp(gen, "bloom", userProps, false);
                data.BloomStrength = Math.Clamp(ReadNumberProp(gen, "bloomstrength", userProps, 1.5), 0, 5);
                data.BloomThreshold = Math.Clamp(ReadNumberProp(gen, "bloomthreshold", userProps, 0.65), 0.05, 2.0);
            }

            if (!root.TryGetProperty("objects", out var objects) || objects.ValueKind != JsonValueKind.Array)
                return;

            int autoId = 100000;
            int zOrder = 0;
            var fontCache = new Dictionary<string, SceneFontSpec?>(StringComparer.OrdinalIgnoreCase);
            foreach (var obj in objects.EnumerateArray())
            {
                if (ct.IsCancellationRequested) break;
                if (obj.ValueKind != JsonValueKind.Object) continue;
                int myZ = ++zOrder;

                int objId = obj.TryGetProperty("id", out var idEl) && idEl.ValueKind == JsonValueKind.Number && idEl.TryGetInt32(out var parsedId)
                    ? parsedId : ++autoId;
                int? parentId = obj.TryGetProperty("parent", out var parEl) && parEl.ValueKind == JsonValueKind.Number && parEl.TryGetInt32(out var parsedPar)
                    ? parsedPar : null;
                string? objName = ReadStringProp(obj, "name", userProps);

                bool visible = ReadBoolProp(obj, "visible", userProps, true);
                double defX = parentId.HasValue ? 0 : data.OrthoW / 2.0;
                double defY = parentId.HasValue ? 0 : data.OrthoH / 2.0;
                var (ox, oy, oz) = ReadVec3Prop(obj, "origin", userProps, defX, defY, 0);
                var (sx, sy, sz) = ReadVec3Prop(obj, "scale", userProps, 1, 1, 1);
                var (rx, ry, rz) = ReadVec3Prop(obj, "angles", userProps, 0, 0, 0);
                double alpha = ReadNumberProp(obj, "alpha", userProps, 1.0);

                var originAnim = ReadAnimTrack(obj, "origin");
                var scaleAnim = ReadAnimTrack(obj, "scale");
                var angleAnim = ReadAnimTrack(obj, "angles");
                var alphaAnim = ReadAnimTrack(obj, "alpha");

                var originScript = ReadScriptProp(obj, "origin");
                var scaleScript = ReadScriptProp(obj, "scale");
                var angleScript = ReadScriptProp(obj, "angles");
                var alphaScript = ReadScriptProp(obj, "alpha");
                var colorScript = ReadScriptProp(obj, "color");
                var visibleScript = ReadScriptProp(obj, "visible");

                string? nodeColorHex = null;
                if (obj.TryGetProperty("color", out var nodeColProp) && TryParseColorVec(ResolvePropString(nodeColProp, userProps), out var nch))
                    nodeColorHex = nch;

                // Jedes Objekt (auch reine Parent-Container & 3D-Nodes!) in die Knotenliste aufnehmen
                data.Nodes.Add(new SceneNodeSpec
                {
                    Id = objId,
                    ParentId = parentId,
                    Name = objName,
                    X = ox,
                    Y = oy,
                    Z = oz,
                    ScaleX = sx,
                    ScaleY = sy,
                    ScaleZ = sz,
                    AngleX = rx,
                    AngleY = ry,
                    AngleRad = rz,
                    Alpha = Math.Clamp(alpha, 0, 1),
                    Color = nodeColorHex,
                    Visible = visible,
                    OriginAnim = originAnim,
                    ScaleAnim = scaleAnim,
                    AngleAnim = angleAnim,
                    AlphaAnim = alphaAnim,
                    OriginScript = originScript,
                    ScaleScript = scaleScript,
                    AngleScript = angleScript,
                    AlphaScript = alphaScript,
                    ColorScript = colorScript,
                    VisibleScript = visibleScript
                });

                // Sound-Objekte nur abspielen, wenn sichtbar (oder Skript-gesteuert)
                if (obj.TryGetProperty("sound", out var soundProp))
                {
                    if (!visible && visibleScript == null) continue;
                    var soundRefs = ExtractSoundRefs(soundProp, userProps);
                    if (soundRefs.Count > 0)
                    {
                        double vol = Math.Clamp(ReadNumberProp(obj, "volume", userProps, 0.85), 0, 1);
                        string mode = (ReadStringProp(obj, "playbackmode", userProps) ?? "loop").ToLowerInvariant();
                        double minTime = Math.Max(0, ReadNumberProp(obj, "mintime", userProps, 0));
                        double maxTime = Math.Max(minTime, ReadNumberProp(obj, "maxtime", userProps, minTime));
                        bool startSilent = ReadBoolProp(obj, "startsilent", userProps, false);

                        var tracks = new List<string>();
                        foreach (var sRef in soundRefs)
                        {
                            var found = vfs.TryReadAnyWithPath(BuildAssetPathCandidates(sRef, "sounds", [".mp3", ".ogg", ".wav", ".flac", ".m4a", ".aac"]));
                            if (found == null || found.Value.Bytes.Length < 256 || found.Value.Bytes.Length > 60 * 1024 * 1024)
                            {
                                ParityLog.RecordImport("WARN", "AUDIO", "SOUND_MISSING", "Sound-Datei nicht gefunden oder ungültige Größe.", objName, sRef);
                                continue;
                            }
                            var ext = Path.GetExtension(found.Value.Path).ToLowerInvariant();
                            if (string.IsNullOrEmpty(ext)) ext = ".mp3";
                            var fn = $"sound_{++assetCounter}{ext}";
                            File.WriteAllBytes(Path.Combine(assetsDir, fn), found.Value.Bytes);
                            tracks.Add("assets/" + fn);
                        }
                        if (tracks.Count > 0)
                        {
                            data.SoundGroups.Add(new SceneSoundGroupSpec
                            {
                                Id = objId,
                                Name = objName,
                                Tracks = tracks,
                                Volume = vol,
                                Mode = mode,
                                MinTime = minTime,
                                MaxTime = maxTime,
                                StartSilent = startSilent
                            });
                        }
                        continue;
                    }
                }

                var (px, py) = ReadVec2Prop(obj, "parallaxDepth", userProps, 1, 1);
                string? tintHex = null;
                if (obj.TryGetProperty("color", out var colProp) && TryParseColorVec(ResolvePropString(colProp, userProps), out var ch))
                {
                    if (!ch.Equals("#FFFFFF", StringComparison.OrdinalIgnoreCase)) tintHex = ch;
                }

                // 2) Partikel-System (Pfad ODER inline JSON-Objekt, bis zu 96 Emitter)
                if (obj.TryGetProperty("particle", out var partProp))
                {
                    if (data.Particles.Count >= 96)
                    {
                        ParityLog.RecordImport("WARN", "PARTICLE", "PARTICLE_CAP_EXCEEDED", "Partikel-Emitter übersprungen (Limit von 96 Emittern erreicht).", objName);
                        continue;
                    }
                    SceneParticleSpec? pSpec = null;
                    if (partProp.ValueKind == JsonValueKind.Object)
                    {
                        pSpec = ParseParticleJson(partProp, obj, vfs, userProps, extractTex, assetsDir, objId, parentId, myZ, ox, oy, sx, sy, rz, data.OrthoW, data.OrthoH, alpha, tintHex, px, py);
                        if (pSpec == null)
                            ParityLog.RecordImport("ERROR", "PARTICLE", "PARTICLE_PARSE_FAILED", "Inline-Partikel-Objekt konnte nicht geparst werden (fehlende Textur oder ungültige Struktur).", objName);
                    }
                    else
                    {
                        var particleRef = ResolvePropString(partProp, userProps);
                        if (!string.IsNullOrWhiteSpace(particleRef) && !particleRef.Equals("None", StringComparison.OrdinalIgnoreCase))
                        {
                            var pBytes = vfs.TryReadAny(BuildAssetPathCandidates(particleRef, "particles", [".json"]));
                            if (pBytes != null)
                            {
                                try
                                {
                                    using var pDoc = JsonDocument.Parse(pBytes, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
                                    pSpec = ParseParticleJson(pDoc.RootElement, obj, vfs, userProps, extractTex, assetsDir, objId, parentId, myZ, ox, oy, sx, sy, rz, data.OrthoW, data.OrthoH, alpha, tintHex, px, py);
                                    if (pSpec == null)
                                        ParityLog.RecordImport("ERROR", "PARTICLE", "PARTICLE_PARSE_FAILED", "Partikel-JSON geladen, aber kein gültiger Emitter erzeugt (z. B. Material/Textur fehlt).", objName, particleRef);
                                }
                                catch (Exception pex)
                                {
                                    ParityLog.RecordImport("ERROR", "PARTICLE", "PARTICLE_JSON_ERROR", "Partikel-JSON konnte nicht geparst werden.", objName, particleRef, pex.Message);
                                }
                            }
                            else
                            {
                                ParityLog.RecordImport("ERROR", "PARTICLE", "PARTICLE_JSON_MISSING", "Partikel-JSON nicht im PKG/Projekt/WE-Assets gefunden.", objName, particleRef);
                            }
                        }
                    }
                    if (pSpec != null)
                    {
                        data.Particles.Add(pSpec);
                        continue;
                    }
                }

                // 3) Text-Objekt (inkl. SceneScript für Uhren/Datum, Alignment & exakte Z-Reihenfolge)
                var textProp = ReadStringProp(obj, "text", userProps);
                var textScript = ReadScriptProp(obj, "text");
                if ((!string.IsNullOrWhiteSpace(textProp) && !textProp.StartsWith("models/", StringComparison.OrdinalIgnoreCase)) || !string.IsNullOrWhiteSpace(textScript))
                {
                    string hAlign = (ReadStringProp(obj, "horizontalalign", userProps) ?? "center").ToLowerInvariant();
                    string vAlign = (ReadStringProp(obj, "verticalalign", userProps) ?? "center").ToLowerInvariant();
                    double pad = Math.Clamp(ReadNumberProp(obj, "padding", userProps, 0), 0, 200);
                    double maxW = Math.Clamp(ReadNumberProp(obj, "maxwidth", userProps, 0), 0, 4096);
                    string? bgHex = null;
                    if (obj.TryGetProperty("backgroundcolor", out var bgProp) && TryParseColorVec(ResolvePropString(bgProp, userProps), out var bgh))
                    {
                        bool opaqueBg = ReadBoolProp(obj, "opaquebackground", userProps, false);
                        if (opaqueBg || !bgh.Equals("#000000", StringComparison.OrdinalIgnoreCase)) bgHex = bgh;
                    }
                    var fontRef = ReadStringProp(obj, "font", userProps);
                    var fontSpec = ExtractFontAsset(fontRef, vfs, assetsDir, fontCache, ref assetCounter);
                    if (!string.IsNullOrWhiteSpace(fontRef) && fontSpec == null)
                        ParityLog.RecordImport("WARN", "FONT", "FONT_MISSING", "Benutzerdefinierte Schriftart nicht gefunden — Systemschrift-Fallback aktiv.", objName, fontRef);
                    if (obj.TryGetProperty("effects", out var txtEffs) && txtEffs.ValueKind == JsonValueKind.Array && txtEffs.GetArrayLength() > 0)
                        ParityLog.RecordImport("WARN", "TEXT", "TEXT_EFFECTS_UNSUPPORTED", $"Text-Ebene hat {txtEffs.GetArrayLength()} Effekt(e), die aktuell nicht auf Text-Objekte angewendet werden.", objName);
                    if (fontSpec != null && !data.Fonts.Any(f => f.Family == fontSpec.Family))
                        data.Fonts.Add(fontSpec);
                    bool dropShadow = ReadBoolProp(obj, "dropshadow", userProps, false);
                    string? outlineHex = null;
                    double outlineSz = 0;
                    if (obj.TryGetProperty("outline", out var outProp) && ReadBoolProp(obj, "outline", userProps, false))
                    {
                        outlineSz = Math.Clamp(ReadNumberProp(obj, "outlinesize", userProps, 2.0), 0.5, 24.0);
                        if (obj.TryGetProperty("outlinecolor", out var ocProp) && TryParseColorVec(ResolvePropString(ocProp, userProps), out var och))
                            outlineHex = och;
                        else outlineHex = "#000000";
                    }
                    data.Texts.Add(new SceneTextSpec
                    {
                        Id = objId,
                        ZOrder = myZ,
                        ParentId = parentId,
                        Name = objName,
                        Text = textProp ?? "",
                        TextScript = textScript,
                        FontFamily = fontSpec?.Family,
                        DropShadow = dropShadow,
                        OutlineColor = outlineHex,
                        OutlineSize = outlineSz,
                        Alignment = hAlign,
                        VerticalAlignment = vAlign,
                        Padding = pad,
                        MaxWidth = maxW,
                        BackgroundColor = bgHex,
                        X = ox,
                        Y = oy,
                        FontSize = Math.Clamp(ReadNumberProp(obj, "pointsize", userProps, 40), 8, 240),
                        Color = tintHex ?? "#ffffff",
                        Alpha = Math.Clamp(alpha, 0, 1),
                        ParallaxX = px,
                        ParallaxY = py
                    });
                    continue;
                }

                // 4) Bild- / Video- / Solid- / Puppet- / 3D-Model- / Compose- & Postprocess-Effekt-Ebene
                if ((visible || visibleScript != null) && ReadStringProp(obj, "model", userProps) is string model &&
                    (model.EndsWith(".mdl", StringComparison.OrdinalIgnoreCase) || model.EndsWith(".json", StringComparison.OrdinalIgnoreCase)))
                    LoadMeshes(model, obj, root, userProps, vfs, material => ResolveModelToTexture(material, vfs, extractTex),
                        name => extractTex(name, default)?.FileName, data, objId);
                var imageRef = ReadStringProp(obj, "image", userProps);
                if (string.IsNullOrWhiteSpace(imageRef)) continue;

                var resolved = ResolveModelToTexture(imageRef, vfs, extractTex);
                bool copyBg = ReadBoolProp(obj, "copybackground", userProps, false) || (resolved?.CopyBg ?? false);
                bool isEffectQuad = copyBg ||
                    imageRef.Contains("util/effect", StringComparison.OrdinalIgnoreCase) ||
                    imageRef.Contains("composelayer", StringComparison.OrdinalIgnoreCase) ||
                    (imageRef.Contains("fullscreen", StringComparison.OrdinalIgnoreCase) && !imageRef.Contains("solid", StringComparison.OrdinalIgnoreCase));
                bool isSolid = resolved?.Tex == null &&
                    (imageRef.Contains("fullscreen", StringComparison.OrdinalIgnoreCase) ||
                     imageRef.Contains("solidlayer", StringComparison.OrdinalIgnoreCase) ||
                     imageRef.Contains("util/quad", StringComparison.OrdinalIgnoreCase) ||
                     imageRef.Contains("util/solid", StringComparison.OrdinalIgnoreCase) ||
                     imageRef.Contains("util/effect", StringComparison.OrdinalIgnoreCase) ||
                     imageRef.Contains("composelayer", StringComparison.OrdinalIgnoreCase));
                if (resolved?.Tex == null && !isSolid)
                {
                    ParityLog.RecordImport("ERROR", "SCENE", "LAYER_DROPPED_NO_TEXTURE", "Bild-/Modell-Ebene übersprungen: Textur konnte nicht aufgelöst oder decodiert werden.", objName, imageRef);
                    continue;
                }

                double defaultW = resolved?.Tex?.Width ?? data.OrthoW;
                double defaultH = resolved?.Tex?.Height ?? data.OrthoH;
                var (sizeW, sizeH) = ReadVec2Prop(obj, "size", userProps, defaultW, defaultH);
                if (sizeW <= 0) sizeW = defaultW;
                if (sizeH <= 0) sizeH = defaultH;

                var effects = ParseLayerEffects(obj, vfs, userProps, extractTex);
                bool isEffectLayer = isSolid && isEffectQuad && effects.Count > 0;
                if (isSolid && isEffectQuad && !isEffectLayer && tintHex == null && (resolved?.Blend ?? "normal") == "normal")
                    continue;

                // Puppet-Mesh & Skelett-Animation (.mdl) parsen!
                ScenePuppetSpec? puppetSpec = null;
                bool hasPuppet = !string.IsNullOrWhiteSpace(resolved?.PuppetPath) ||
                    (obj.TryGetProperty("animationlayers", out var animLayersCheck) &&
                     animLayersCheck.ValueKind == JsonValueKind.Array && animLayersCheck.GetArrayLength() > 0);
                if (!string.IsNullOrWhiteSpace(resolved?.PuppetPath))
                {
                    puppetSpec = TryParsePuppetMdl(resolved.PuppetPath, obj, vfs, userProps);
                    if (puppetSpec == null)
                        ParityLog.RecordImport("ERROR", "PUPPET", "PUPPET_MDL_FAILED", "Puppet-Warp/Skelett (.mdl) konnte nicht geparst werden — Ebene wird flach ohne Puppet-Animation gerendert.", objName, resolved.PuppetPath);
                }
                else if (hasPuppet)
                {
                    ParityLog.RecordImport("WARN", "PUPPET", "PUPPET_ANIM_NO_MDL", "Ebene hat animationlayers, aber keinen aufgelösten Puppet-.mdl-Pfad.", objName, imageRef);
                }

                string alignment = (ReadStringProp(obj, "alignment", userProps) ?? "center").ToLowerInvariant();

                bool fullCover = !parentId.HasValue
                    && (sizeW * Math.Abs(sx) >= data.OrthoW * 0.9 && sizeH * Math.Abs(sy) >= data.OrthoH * 0.9)
                    && data.Layers.Count == 0;

                data.Layers.Add(new SceneLayerSpec
                {
                    Id = objId,
                    ZOrder = myZ,
                    ParentId = parentId,
                    Name = objName,
                    HasPuppetMdl = hasPuppet,
                    Puppet = puppetSpec,
                    Src = resolved?.Tex != null ? "assets/" + resolved.Tex.FileName : "",
                    AtlasFiles = resolved?.Tex?.AtlasFiles?.Select(f => "assets/" + f).ToList(),
                    AtlasWidth = resolved?.Tex?.AtlasWidth ?? 0,
                    AtlasHeight = resolved?.Tex?.AtlasHeight ?? 0,
                    IsVideo = resolved?.Tex?.IsVideo ?? false,
                    IsSolid = isSolid && !isEffectLayer,
                    IsEffectLayer = isEffectLayer,
                    FullCover = fullCover,
                    Nearest = resolved?.Tex?.Nearest ?? false,
                    ClampUVs = resolved?.Tex?.ClampUVs ?? false,
                    Width = sizeW,
                    Height = sizeH,
                    X = ox,
                    Y = oy,
                    ScaleX = sx,
                    ScaleY = sy,
                    AngleRad = rz,
                    Alpha = Math.Clamp(alpha, 0, 1),
                    Alignment = alignment,
                    Blend = resolved?.Blend ?? "normal",
                    Tint = tintHex,
                    ParallaxX = px,
                    ParallaxY = py,
                    Effects = effects,
                    Frames = resolved?.Tex?.Frames,
                    OriginAnim = originAnim,
                    ScaleAnim = scaleAnim,
                    AngleAnim = angleAnim,
                    AlphaAnim = alphaAnim
                });
            }
        }
        catch (Exception ex)
        {
            ParityLog.RecordImport("ERROR", "SCENE", "SCENE_PARSE_EXCEPTION", "Ausnahme beim Parsen von scene.json.", details: ex.ToString());
            Config.Log(ex);
        }
    }

    static List<string> ExtractSoundRefs(JsonElement soundProp, Dictionary<string, JsonElement> userProps)
    {
        var list = new List<string>();
        if (soundProp.ValueKind == JsonValueKind.Array)
        {
            foreach (var el in soundProp.EnumerateArray())
            {
                var s = ResolvePropString(el, userProps);
                if (!string.IsNullOrWhiteSpace(s)) list.Add(s);
            }
        }
        else
        {
            var s = ResolvePropString(soundProp, userProps);
            if (!string.IsNullOrWhiteSpace(s)) list.Add(s);
        }
        return list;
    }

    // ---------- Effect Parser (effect.json Defaults + Uniforms + Combos + Masken/Flowmaps/Blend-Texturen!) ----------
    static List<SceneEffectSpec> ParseLayerEffects(
        JsonElement obj,
        SceneVfs vfs,
        Dictionary<string, JsonElement> userProps,
        Func<string?, Rg88Mode, DecodedTex?> extractTex)
    {
        var list = new List<SceneEffectSpec>();
        if (!obj.TryGetProperty("effects", out var effArr) || effArr.ValueKind != JsonValueKind.Array)
            return list;

        var jsonOpts = new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };

        foreach (var ef in effArr.EnumerateArray())
        {
            if (ef.ValueKind != JsonValueKind.Object) continue;
            if (!ReadBoolProp(ef, "visible", userProps, true)) continue;

            var fileRaw = ReadStringProp(ef, "file", userProps) ?? "";
            var file = fileRaw.ToLowerInvariant();
            var name = (ReadStringProp(ef, "name", userProps) ?? "").ToLowerInvariant();

            // 1:1 Original-Shader-Pipeline (inkl. Multi-Pass FBOs & #include) versuchen!
            var customPipeline = TryReadCustomEffectPipeline(ef, fileRaw, vfs, userProps, extractTex);

            string kind = ClassifyEffectKind(file, allowLooseWave: false);
            if (string.IsNullOrEmpty(kind)) kind = ClassifyEffectKind(name, allowLooseWave: false);
            if (string.IsNullOrEmpty(kind))
            {
                if (customPipeline != null) kind = "custom";
                else
                {
                    ParityLog.RecordImport("ERROR", "EFFECT", "EFFECT_UNSUPPORTED_SKIPPED", $"Effekt nicht unterstützt und Custom-Shader-Pipeline fehlgeschlagen — Effekt komplett übersprungen.", ReadStringProp(obj, "name", userProps), string.IsNullOrEmpty(fileRaw) ? name : fileRaw);
                    continue;
                }
            }
            else if (customPipeline == null)
            {
                ParityLog.RecordImport("WARN", "EFFECT", "EFFECT_BUILTIN_APPROX", $"Original-WE-Shader für Effekt '{kind}' nicht extrahiert — Built-in-Näherung statt 1:1-Shader aktiv.", ReadStringProp(obj, "name", userProps), string.IsNullOrEmpty(fileRaw) ? name : fileRaw);
            }

            var spec = new SceneEffectSpec { Kind = kind, CustomPipeline = customPipeline };

            // Default-Werte nach Effekttyp
            switch (kind)
            {
                case "opacity": spec.Amount = 1.0; break;
                case "blend": spec.Amount = 1.0; spec.BlendMode = "normal"; break;
                case "tint": spec.Amount = 1.0; spec.Color = "#ffffff"; break;
                case "color": spec.Brightness = 1.0; spec.Contrast = 1.0; spec.Saturation = 1.0; spec.Hue = 0.0; break;
                case "colorkey": spec.Color = "#000000"; spec.Tolerance = 0.12; spec.Fuzziness = 0.08; break;
                case "reflection": spec.Amount = 0.7; spec.DirX = 0; spec.DirY = 1; spec.OffsetY = 0.5; break;
                case "refraction": spec.Strength = 0.08; break;
                case "transform": spec.ScaleX = 1; spec.ScaleY = 1; break;
                case "cursorripple": spec.Strength = 0.06; spec.Speed = 2.0; spec.Scale = 10.0; break;
                case "waterwaves": spec.Speed = 3.0; spec.Scale = 20.0; spec.Strength = 0.04; spec.Ratio = 1.0; break;
                case "waterripple": spec.Speed = 2.0; spec.Scale = 12.0; spec.Strength = 0.03; break;
                case "waterflow": spec.Speed = 0.35; spec.Strength = 0.08; break;
                case "shake": spec.Speed = 2.5; spec.Strength = 0.06; spec.Scale = 3.0; break;
                case "foliagesway": spec.Speed = 1.6; spec.Strength = 0.05; spec.Scale = 3.0; break;
                case "scroll": spec.SpeedX = 0.0; spec.SpeedY = 0.0; break;
                case "pulse": spec.Speed = 2.0; spec.Amount = 0.4; spec.Min = 0.0; spec.Max = 1.0; spec.Power = 1.0; break;
                case "glow": spec.Speed = 1.5; spec.Strength = 0.45; break;
                case "godrays": spec.Speed = 1.0; spec.Strength = 0.45; break;
                case "fire": spec.Speed = 2.5; spec.Strength = 0.45; break;
                case "clouds": spec.Speed = 0.6; spec.Strength = 0.35; break;
                case "spin": spec.Speed = 0.5; break;
                case "hueshift": spec.Speed = 0.25; spec.Strength = 1.0; break;
                case "chromatic": spec.Strength = 0.008; break;
                case "glitch": spec.Speed = 3.0; spec.Strength = 0.25; break;
                case "vignette": spec.Strength = 0.45; break;
                case "blur": spec.Strength = 0.5; break;
                case "radialblur": spec.Strength = 0.35; spec.OffsetX = 0.5; spec.OffsetY = 0.5; break;
                case "depthparallax": spec.Strength = 0.04; spec.Scale = 1.0; break;
                case "edgeglow": spec.Strength = 0.7; spec.Color = "#ffffff"; break;
                case "fisheye": spec.Strength = 0.35; break;
                case "swirl": spec.Strength = 1.2; spec.Scale = 0.6; spec.OffsetX = 0.5; spec.OffsetY = 0.5; break;
                case "scanlines": spec.Strength = 0.35; spec.Scale = 240.0; break;
                case "filmgrain": spec.Strength = 0.14; spec.Speed = 12.0; break;
                case "pixelate": spec.Scale = 96.0; spec.Strength = 1.0; break;
                case "glint": spec.Strength = 0.55; spec.Speed = 0.65; spec.Color = "#ffffff"; break;
                case "audio": spec.Strength = 0.35; break;
            }

            bool hasFlowCombo = false;
            var texturesBySlot = new Dictionary<int, string>();

            void AbsorbConstantValues(JsonElement cv)
            {
                if (cv.ValueKind != JsonValueKind.Object) return;
                foreach (var prop in cv.EnumerateObject())
                {
                    var k = prop.Name.ToLowerInvariant();
                    if (k.StartsWith("g_") || k.StartsWith("u_") || k.StartsWith("ui_")) k = k[(k.IndexOf('_') + 1)..];
                    var strVal = ResolvePropString(prop.Value, userProps);
                    bool hasNum = TryResolvePropNumber(prop.Value, userProps, out double numVal);

                    if (k is "speed" or "animationspeed" or "pulsespeed" or "scrollspeed" or "flowspeed" or "wavespeed" or "swayspeed" or "shakerate" or "timescale" or "rate")
                    {
                        if (hasNum) spec.Speed = numVal;
                    }
                    else if (k is "speedx" or "scrollspeedx" or "xspeed" or "scrollx" or "u_scrollx")
                    {
                        if (hasNum) { spec.SpeedX = numVal; spec.HasExplicitScroll = true; }
                    }
                    else if (k is "speedy" or "scrollspeedy" or "yspeed" or "scrolly" or "u_scrolly")
                    {
                        if (hasNum) { spec.SpeedY = numVal; spec.HasExplicitScroll = true; }
                    }
                    else if (k is "strength" or "power" or "intensity" or "amplitude" or "magnitude" or "distortion" or "amount" or "blendamount" or "flowamount" or "flowstrength" or "flowscale" or "flowpower" or "wavestrength" or "waveamplitude" or "shakestrength" or "shakeamplitude" or "swaystrength" or "blurscale" or "scale_blur" or "depth" or "depthscale" or "parallaxscale")
                    {
                        if (hasNum)
                        {
                            if (k == "power" && kind is "foliagesway" or "pulse") spec.Power = Math.Clamp(numVal, 0.2, 6.0);
                            else if ((k is "amount" or "blendamount") && kind is "pulse" or "opacity" or "blend" or "tint" or "reflection") spec.Amount = numVal;
                            else spec.Strength = numVal;
                        }
                    }
                    else if (k is "friction")
                    {
                        if (hasNum) spec.Friction = Math.Clamp(numVal, 0, 2);
                    }
                    else if (k is "pulseamount" or "multiply" or "opacity" or "alpha" or "u_alpha")
                    {
                        if (hasNum) spec.Amount = numVal;
                    }
                    else if (k is "brightness")
                    {
                        if (hasNum) spec.Brightness = numVal;
                    }
                    else if (k is "contrast")
                    {
                        if (hasNum) spec.Contrast = numVal;
                    }
                    else if (k is "saturation")
                    {
                        if (hasNum) spec.Saturation = numVal;
                    }
                    else if (k is "hue" or "hueshift")
                    {
                        if (hasNum) spec.Hue = numVal;
                    }
                    else if (k is "tolerance" or "threshold")
                    {
                        if (hasNum) spec.Tolerance = numVal;
                    }
                    else if (k is "fuzziness" or "smoothness" or "softness")
                    {
                        if (hasNum) spec.Fuzziness = numVal;
                    }
                    else if (k is "ratio" or "aspect")
                    {
                        if (hasNum) spec.Ratio = numVal;
                    }
                    else if (k is "perspective")
                    {
                        if (hasNum) spec.Perspective = numVal;
                    }
                    else if (k is "scale" or "frequency" or "noise" or "noisescale")
                    {
                        if (!string.IsNullOrWhiteSpace(strVal))
                        {
                            var parts = strVal.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                            if (parts.Length >= 2 &&
                                double.TryParse(parts[0], CultureInfo.InvariantCulture, out var scx) &&
                                double.TryParse(parts[1], CultureInfo.InvariantCulture, out var scy))
                            {
                                spec.ScaleX = scx; spec.ScaleY = scy; spec.Scale = (Math.Abs(scx) + Math.Abs(scy)) * 0.5;
                            }
                            else if (hasNum) { spec.Scale = numVal; spec.ScaleX = numVal; spec.ScaleY = numVal; }
                        }
                        else if (hasNum) { spec.Scale = numVal; spec.ScaleX = numVal; spec.ScaleY = numVal; }
                    }
                    else if (k is "offset" or "position" or "center")
                    {
                        if (!string.IsNullOrWhiteSpace(strVal))
                        {
                            var parts = strVal.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                            if (parts.Length >= 2 &&
                                double.TryParse(parts[0], CultureInfo.InvariantCulture, out var ofx) &&
                                double.TryParse(parts[1], CultureInfo.InvariantCulture, out var ofy))
                            {
                                spec.OffsetX = ofx; spec.OffsetY = ofy;
                            }
                            else if (hasNum) { spec.OffsetY = numVal; spec.Phase = numVal; }
                        }
                        else if (hasNum) { spec.OffsetY = numVal; spec.Phase = numVal; }
                    }
                    else if (k is "phase" or "timeoffset" or "flowphase")
                    {
                        if (hasNum) spec.Phase = numVal;
                    }
                    else if (k is "angle" or "rotation")
                    {
                        if (hasNum) spec.Angle = numVal;
                    }
                    else if (k is "direction" or "scroll" or "velocity" or "flow")
                    {
                        if (!string.IsNullOrWhiteSpace(strVal))
                        {
                            var parts = strVal.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                            if (parts.Length >= 2 &&
                                double.TryParse(parts[0], CultureInfo.InvariantCulture, out var vx) &&
                                double.TryParse(parts[1], CultureInfo.InvariantCulture, out var vy))
                            {
                                if (kind == "scroll") { spec.SpeedX = vx; spec.SpeedY = vy; spec.HasExplicitScroll = true; }
                                else { spec.DirX = vx; spec.DirY = vy; }
                            }
                            else if (hasNum)
                            {
                                spec.DirX = Math.Cos(numVal);
                                spec.DirY = Math.Sin(numVal);
                                spec.Angle = numVal;
                            }
                        }
                        else if (hasNum)
                        {
                            spec.DirX = Math.Cos(numVal);
                            spec.DirY = Math.Sin(numVal);
                            spec.Angle = numVal;
                        }
                    }
                    else if (k is "bounds" or "minmax" or "range")
                    {
                        if (!string.IsNullOrWhiteSpace(strVal))
                        {
                            var parts = strVal.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                            if (parts.Length >= 2 &&
                                double.TryParse(parts[0], CultureInfo.InvariantCulture, out var b0) &&
                                double.TryParse(parts[1], CultureInfo.InvariantCulture, out var b1))
                            {
                                spec.Min = b0;
                                spec.Max = b1;
                            }
                        }
                    }
                    else if (k is "color" or "tint" or "glowcolor" or "raycolor" or "keycolor" or "tintcolor")
                    {
                        if (TryParseColorVec(strVal, out var hex)) spec.Color = hex;
                    }
                }
            }

            void AbsorbCombos(JsonElement combos)
            {
                if (combos.ValueKind != JsonValueKind.Object) return;
                foreach (var c in combos.EnumerateObject())
                {
                    var cn = c.Name.ToUpperInvariant();
                    TryResolvePropNumber(c.Value, userProps, out var cv);
                    if (cn.Contains("FLOW") && cv > 0) hasFlowCombo = true;
                    if (cn == "INVERT" && cv > 0) spec.Invert = true;
                    if (cn == "PULSEALPHA") spec.PulseAlpha = cv > 0;
                    if (cn == "PULSECOLOR") spec.PulseColor = cv > 0;
                    if (cn == "BLENDMODE")
                    {
                        spec.BlendMode = ((int)Math.Round(cv)) switch
                        {
                            0 => "normal",
                            1 => "darken",
                            2 => "multiply",
                            4 => "lighten",
                            5 => "screen",
                            6 => "colordodge",
                            7 => "add",
                            9 => "overlay",
                            10 => "softlight",
                            15 => "subtract",
                            31 => "add",
                            _ => spec.BlendMode ?? "normal"
                        };
                    }
                }
            }

            void AbsorbPass(JsonElement pass)
            {
                if (pass.ValueKind != JsonValueKind.Object) return;
                if (pass.TryGetProperty("constantshadervalues", out var cv)) AbsorbConstantValues(cv);
                if (pass.TryGetProperty("combos", out var combos)) AbsorbCombos(combos);
                if (pass.TryGetProperty("textures", out var texArr) && texArr.ValueKind == JsonValueKind.Array)
                {
                    int ti = 0;
                    foreach (var tEl in texArr.EnumerateArray())
                    {
                        var tRef = ResolvePropString(tEl, userProps);
                        if (ti >= 1 && !string.IsNullOrWhiteSpace(tRef) && !tRef.StartsWith("_rt_", StringComparison.OrdinalIgnoreCase))
                            texturesBySlot[ti] = tRef;
                        ti++;
                    }
                }
            }

            // 1) Defaults aus effect.json & deren Pass-Materials laden (damit unveränderte WE-Standardwerte greifen!)
            if (!string.IsNullOrWhiteSpace(fileRaw))
            {
                var efBytes = vfs.TryReadAny(BuildAssetPathCandidates(fileRaw, "effects", [".json"]));
                if (efBytes != null)
                {
                    try
                    {
                        using var efDoc = JsonDocument.Parse(efBytes, jsonOpts);
                        if (efDoc.RootElement.TryGetProperty("passes", out var defPasses) && defPasses.ValueKind == JsonValueKind.Array)
                        {
                            foreach (var dp in defPasses.EnumerateArray())
                            {
                                if (dp.ValueKind != JsonValueKind.Object) continue;
                                var matPath = ReadRawStringProp(dp, "material");
                                if (!string.IsNullOrWhiteSpace(matPath))
                                {
                                    var mBytes = vfs.TryReadAny(BuildAssetPathCandidates(matPath, "materials", [".json"]));
                                    if (mBytes != null)
                                    {
                                        try
                                        {
                                            using var mDoc = JsonDocument.Parse(mBytes, jsonOpts);
                                            if (mDoc.RootElement.TryGetProperty("passes", out var mp) && mp.ValueKind == JsonValueKind.Array)
                                            {
                                                foreach (var mpass in mp.EnumerateArray()) AbsorbPass(mpass);
                                            }
                                        }
                                        catch { }
                                    }
                                }
                                AbsorbPass(dp);
                            }
                        }
                    }
                    catch { }
                }
            }

            // 2) Instanz-Überschreibungen aus scene.json anwenden
            if (ef.TryGetProperty("constantshadervalues", out var topCv))
                AbsorbConstantValues(topCv);

            if (ef.TryGetProperty("passes", out var passes) && passes.ValueKind == JsonValueKind.Array)
            {
                foreach (var pass in passes.EnumerateArray())
                    AbsorbPass(pass);
            }

            // 3) Texturen nach Effekttyp und Slot sauber zuordnen!
            bool expectedMask = false;
            if (kind == "waterflow")
            {
                // In WE waterflow liegt die Opacity-Maske oft auf textures[1] und die Flowmap auf textures[2]!
                var flowEntry = texturesBySlot.OrderBy(x => x.Key)
                    .Where(x =>
                    {
                        var tl = x.Value.ToLowerInvariant();
                        return !(tl.Contains("timemask") || tl.Contains("timeoffset") || tl.Contains("phase")) && tl.Contains("flow");
                    })
                    .Cast<KeyValuePair<int, string>?>()
                    .FirstOrDefault()
                    ?? texturesBySlot.OrderBy(x => x.Key)
                    .Where(x =>
                    {
                        var tl = x.Value.ToLowerInvariant();
                        return !(tl.Contains("timemask") || tl.Contains("timeoffset") || tl.Contains("phase"))
                            && !tl.Contains("opacity") && !tl.Contains("mask");
                    })
                    .Cast<KeyValuePair<int, string>?>()
                    .FirstOrDefault();

                if (flowEntry.HasValue)
                {
                    var dec = extractTex(flowEntry.Value.Value, Rg88Mode.FlowMap);
                    if (dec != null) spec.FlowSrc = "assets/" + dec.FileName;
                }

                foreach (var kv in texturesBySlot.OrderBy(x => x.Key))
                {
                    if (flowEntry.HasValue && kv.Key == flowEntry.Value.Key) continue;
                    string tLower = kv.Value.ToLowerInvariant();
                    if (tLower.Contains("timemask") || tLower.Contains("timeoffset") || tLower.Contains("phase")) continue;
                    if (spec.MaskSrc == null && !tLower.Contains("flow"))
                    {
                        expectedMask = true;
                        var dec = extractTex(kv.Value, Rg88Mode.Mask);
                        if (dec != null) spec.MaskSrc = "assets/" + dec.FileName;
                    }
                }
            }
            else
            {
                foreach (var kv in texturesBySlot.OrderBy(x => x.Key))
                {
                    int ti = kv.Key;
                    string tRef = kv.Value;
                    string tLower = tRef.ToLowerInvariant();
                    bool isTimeMask = tLower.Contains("timemask") || tLower.Contains("timeoffset") || tLower.Contains("phase");

                    if (kind == "blend")
                    {
                        if (ti == 1 && spec.BlendSrc == null)
                        {
                            var dec = extractTex(tRef, Rg88Mode.Sprite);
                            if (dec != null) spec.BlendSrc = "assets/" + dec.FileName;
                        }
                        else if (ti >= 2 && spec.MaskSrc == null && !isTimeMask)
                        {
                            expectedMask = true;
                            var dec = extractTex(tRef, Rg88Mode.Mask);
                            if (dec != null) spec.MaskSrc = "assets/" + dec.FileName;
                        }
                        continue;
                    }

                    if (kind is "refraction" or "depthparallax")
                    {
                        if (ti == 1 && spec.FlowSrc == null)
                        {
                            var dec = extractTex(tRef, Rg88Mode.FlowMap);
                            if (dec != null) spec.FlowSrc = "assets/" + dec.FileName;
                        }
                        else if (ti >= 2 && spec.MaskSrc == null && !isTimeMask)
                        {
                            expectedMask = true;
                            var dec = extractTex(tRef, Rg88Mode.Mask);
                            if (dec != null) spec.MaskSrc = "assets/" + dec.FileName;
                        }
                        continue;
                    }

                    if (isTimeMask) continue;

                    bool looksFlow = tLower.Contains("flow") || (kind == "shake" && ti == 2 && hasFlowCombo);
                    if (looksFlow && spec.FlowSrc == null)
                    {
                        var dec = extractTex(tRef, Rg88Mode.FlowMap);
                        if (dec != null) spec.FlowSrc = "assets/" + dec.FileName;
                    }
                    else if (spec.MaskSrc == null)
                    {
                        expectedMask = true;
                        var dec = extractTex(tRef, Rg88Mode.Mask);
                        if (dec != null) spec.MaskSrc = "assets/" + dec.FileName;
                    }
                }
            }

            if (expectedMask && spec.MaskSrc == null && kind == "opacity" && spec.CustomPipeline == null)
            {
                ParityLog.RecordImport("WARN", "EFFECT", "EFFECT_DROPPED_NO_MASK", "Opacity-Effekt übersprungen, weil die Masken-Textur fehlt.", ReadStringProp(obj, "name", userProps), fileRaw);
                continue;
            }
            if (kind == "blend" && spec.BlendSrc == null && spec.CustomPipeline == null)
            {
                ParityLog.RecordImport("WARN", "EFFECT", "EFFECT_DROPPED_NO_BLEND_TEX", "Blend-Effekt übersprungen, weil die Blend-Textur fehlt.", ReadStringProp(obj, "name", userProps), fileRaw);
                continue;
            }

            list.Add(spec);
        }
        return list;
    }

    static string ClassifyEffectKind(string combined, bool allowLooseWave = true)
    {
        if (combined.Contains("fluidsimulation") || combined.Contains("fluid_sim") || combined.Contains("fluid")) return "fluidsimulation";
        if (combined.Contains("depthparallax") || combined.Contains("depth_parallax")) return "depthparallax";
        if (combined.Contains("opacity")) return "opacity";
        if (combined.Contains("colorkey") || combined.Contains("chromakey")) return "colorkey";
        if (combined.Contains("waterflow") || combined.Contains("flowmap")) return "waterflow";
        if (combined.Contains("waterwaves") || combined.Contains("water_waves")) return "waterwaves";
        if (combined.Contains("cursorripple")) return "cursorripple";
        if (combined.Contains("waterripple") || combined.Contains("ripple")) return "waterripple";
        if (combined.Contains("foliagesway") || combined.Contains("sway")) return "foliagesway";
        if (combined.Contains("shake")) return "shake";
        if (combined.Contains("iris") || combined.Contains("eyeblink") || combined.Contains("eye_blink")) return "iris";
        if (combined.Contains("scroll") || combined.Contains("/pan") || combined.Contains("pan_") || combined.Contains("_pan") || combined == "pan") return "scroll";
        if (combined.Contains("pulse") || combined.Contains("blink") || combined.Contains("flicker")) return "pulse";
        if (combined.Contains("godray") || combined.Contains("lightshaft") || combined.Contains("sunbeam")) return "godrays";
        if (combined.Contains("caustic")) return "caustics";
        if (combined.Contains("fire") || combined.Contains("flame") || combined.Contains("nitro") || combined.Contains("burn") || combined.Contains("dissolve")) return "fire";
        if (combined.Contains("cloud") || combined.Contains("fog") || combined.Contains("mist") || combined.Contains("smoke")) return "clouds";
        if (combined.Contains("edgeglow") || combined.Contains("edgedetect") || combined.Contains("outline")) return "edgeglow";
        if (combined.Contains("glint") || combined.Contains("shine")) return "glint";
        if (combined.Contains("glow") || combined.Contains("bloom") || combined.Contains("aura")) return "glow";
        if (combined.Contains("spin") || combined.Contains("rotate") || combined.Contains("orbit")) return "spin";
        if (combined.Contains("hueshift") || combined.Contains("rainbow") || combined.Contains("colorcycle")) return "hueshift";
        if (combined.Contains("tint") || combined.Contains("colorize") || combined.Contains("duotone")) return "tint";
        if (combined.Contains("invert") || combined.Contains("negative")) return "invert";
        if (combined.Contains("grayscale") || combined.Contains("greyscale") || combined.Contains("desaturate")) return "grayscale";
        if (combined.Contains("sepia")) return "sepia";
        if (combined.Contains("posterize")) return "posterize";
        if (combined.Contains("emboss")) return "emboss";
        if (combined.Contains("sharpen")) return "sharpen";
        if (combined.Contains("xray") || combined.Contains("x-ray")) return "xray";
        if (combined.Contains("halftone") || combined.Contains("dotscreen")) return "halftone";
        if (combined.Contains("kaleidoscope")) return "kaleidoscope";
        if (combined.Contains("localcontrast") || combined.Contains("coloradjustment") || combined.Contains("/color/") || combined.Contains("lut")) return "color";
        if (combined.Contains("refraction") || combined.Contains("displace")) return "refraction";
        if (combined.Contains("reflection")) return "reflection";
        if (combined.Contains("/blend/") || combined.EndsWith("blend.json")) return "blend";
        if (combined.Contains("transform") || combined.Contains("perspective") || combined.Contains("skew")) return "transform";
        if (combined.Contains("chromatic") || combined.Contains("aberration")) return "chromatic";
        if (combined.Contains("scanline") || combined.Contains("crt")) return "scanlines";
        if (combined.Contains("filmgrain") || combined.Contains("grain")) return "filmgrain";
        if (combined.Contains("pixelate") || combined.Contains("mosaic")) return "pixelate";
        if (combined.Contains("fisheye") || combined.Contains("warp")) return "fisheye";
        if (combined.Contains("swirl") || combined.Contains("twirl") || combined.Contains("polar")) return "swirl";
        if (combined.Contains("radialblur") || combined.Contains("zoomblur") || combined.Contains("motionblur")) return "radialblur";
        if (combined.Contains("glitch") || combined.Contains("vhs")) return "glitch";
        if (combined.Contains("vignette")) return "vignette";
        if (combined.Contains("blur")) return "blur";
        if (combined.Contains("audio") || combined.Contains("visualizer") || combined.Contains("spectrum")) return "audio";
        if (combined.Contains("distort") || (allowLooseWave && combined.Contains("wave"))) return "waterwaves";
        return "";
    }

    sealed record ResolvedModel(DecodedTex? Tex, string Blend, string? PuppetPath = null, bool CopyBg = false, bool MatFound = false);

    static string MapMaterialBlend(string? raw) => (raw ?? "normal").ToLowerInvariant() switch
    {
        "additive" or "add" or "lighter" or "colordodge" => "lighter",
        "screen" => "screen",
        "multiply" => "multiply",
        "darken" => "darken",
        "lighten" => "lighten",
        "subtract" => "subtract",
        "opaque" => "opaque",
        _ => "normal"
    };

    static ResolvedModel? ResolveModelToTexture(string modelOrMatRef, SceneVfs vfs, Func<string?, Rg88Mode, DecodedTex?> extractTex)
    {
        string blend = "normal";
        string? materialRef = null;
        string? texRef = null;
        string? puppetPath = null;
        bool matFound = false;
        bool copyBg = false;

        var modelBytes = vfs.TryReadAny(BuildAssetPathCandidates(modelOrMatRef, "models", [".json"]));
        if (modelBytes != null)
        {
            try
            {
                using var doc = JsonDocument.Parse(modelBytes, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
                materialRef = ReadRawStringProp(doc.RootElement, "material");
                puppetPath = ReadRawStringProp(doc.RootElement, "puppet");
                if (doc.RootElement.TryGetProperty("copybackground", out var cb) && cb.ValueKind == JsonValueKind.True)
                    copyBg = true;
            }
            catch { }
        }
        materialRef ??= modelOrMatRef;

        var matBytes = vfs.TryReadAny(BuildAssetPathCandidates(materialRef, "materials", [".json"]));
        if (matBytes != null)
        {
            matFound = true;
            try
            {
                using var doc = JsonDocument.Parse(matBytes, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
                var rootBlend = ReadRawStringProp(doc.RootElement, "blending");
                if (!string.IsNullOrWhiteSpace(rootBlend))
                    blend = MapMaterialBlend(rootBlend);
                if (doc.RootElement.TryGetProperty("passes", out var passes) && passes.ValueKind == JsonValueKind.Array && passes.GetArrayLength() > 0)
                {
                    foreach (var pass in passes.EnumerateArray())
                    {
                        if (pass.ValueKind != JsonValueKind.Object) continue;
                        if (blend == "normal")
                        {
                            var b = ReadRawStringProp(pass, "blending");
                            if (!string.IsNullOrWhiteSpace(b))
                                blend = MapMaterialBlend(b);
                            else if (pass.TryGetProperty("combos", out var combos) && combos.ValueKind == JsonValueKind.Object)
                            {
                                foreach (var c in combos.EnumerateObject())
                                {
                                    if (c.Name.Equals("ADDITIVE", StringComparison.OrdinalIgnoreCase) &&
                                        c.Value.ValueKind == JsonValueKind.Number && c.Value.TryGetInt32(out var av) && av != 0)
                                    {
                                        blend = "lighter";
                                        break;
                                    }
                                }
                            }
                        }
                        if (texRef == null && pass.TryGetProperty("textures", out var texArr) && texArr.ValueKind == JsonValueKind.Array)
                        {
                            foreach (var t in texArr.EnumerateArray())
                            {
                                if (t.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(t.GetString()))
                                {
                                    var ts = t.GetString()!;
                                    if (ts.Equals("_rt_FullFrameBuffer", StringComparison.OrdinalIgnoreCase)) { copyBg = true; continue; }
                                    if (!ts.StartsWith("_rt_", StringComparison.OrdinalIgnoreCase))
                                    {
                                        texRef = ts;
                                        break;
                                    }
                                }
                            }
                        }
                    }
                }
            }
            catch { }
        }

        var texMode = blend == "opaque" ? Rg88Mode.Opaque : Rg88Mode.Sprite;
        var dec = extractTex(texRef, texMode) ?? extractTex(materialRef, texMode) ?? extractTex(modelOrMatRef, texMode);
        return (dec != null || matFound || copyBg) ? new ResolvedModel(dec, blend, puppetPath, copyBg, matFound) : null;
    }

    // ---------- 1:1 Wallpaper Engine Puppet .mdl Parser (MDLV / MDLS / MDAT / MDLA) ----------
    static ScenePuppetSpec? TryParsePuppetMdl(
        string puppetPath,
        JsonElement sceneObj,
        SceneVfs vfs,
        Dictionary<string, JsonElement> userProps)
    {
        try
        {
            var bytes = vfs.TryReadAny(BuildAssetPathCandidates(puppetPath, "models", [".mdl"]));
            if (bytes == null || bytes.Length < 48) return null;

            using var ms = new MemoryStream(bytes);
            using var br = new BinaryReader(ms, Encoding.UTF8);

            static int ReadMdlVer(BinaryReader r)
            {
                var s = ReadNullTermString(r, 16);
                if (s.Length >= 8 && int.TryParse(s[4..8], out var v)) return v;
                return 0;
            }

            var mdlvMagic = ReadNullTermString(br, 16);
            if (!mdlvMagic.StartsWith("MDLV", StringComparison.Ordinal)) return null;

            int mdlFlag = br.ReadInt32();
            if (mdlFlag == 9) return null; // unvollständige Puppet-Datei
            _ = br.ReadInt32(); // unk 1
            _ = br.ReadInt32(); // unk 1
            _ = ReadNullTermString(br, 512); // material json
            _ = br.ReadInt32(); // 0

            const uint StdHerald = 0x01800009;
            const uint AltHerald = 0x0180000F;
            const uint StdVertBytes = 4 * (3 + 4 + 4 + 2);     // 52 Bytes
            const uint AltVertBytes = 4 * (3 + 7 + 4 + 4 + 2); // 80 Bytes

            bool altFormat = false;
            uint curr = br.ReadUInt32();
            if (curr == 0)
            {
                altFormat = true;
                while (curr != AltHerald && ms.Position + 4 <= ms.Length)
                    curr = br.ReadUInt32();
                if (curr != AltHerald || ms.Position + 4 > ms.Length) return null;
                curr = br.ReadUInt32();
            }
            else if (curr == StdHerald)
            {
                if (ms.Position + 4 > ms.Length) return null;
                curr = br.ReadUInt32();
            }

            uint vertStride = altFormat ? AltVertBytes : StdVertBytes;
            if (curr == 0 || curr % vertStride != 0 || ms.Position + curr > ms.Length) return null;
            int vertCount = (int)(curr / vertStride);
            if (vertCount <= 0 || vertCount > 16384) return null;

            var pos = new float[vertCount * 3];
            var uv = new float[vertCount * 2];
            var bi = new int[vertCount * 4];
            var bw = new float[vertCount * 4];

            for (int i = 0; i < vertCount; i++)
            {
                pos[i * 3] = br.ReadSingle();
                pos[i * 3 + 1] = br.ReadSingle();
                pos[i * 3 + 2] = br.ReadSingle();
                if (altFormat) ms.Position += 28; // 7 * uint32
                for (int k = 0; k < 4; k++) bi[i * 4 + k] = (int)br.ReadUInt32();
                for (int k = 0; k < 4; k++) bw[i * 4 + k] = br.ReadSingle();
                uv[i * 2] = br.ReadSingle();
                uv[i * 2 + 1] = br.ReadSingle();
            }

            if (ms.Position + 4 > ms.Length) return null;
            uint idxBytes = br.ReadUInt32();
            if (idxBytes == 0 || idxBytes % 6 != 0 || ms.Position + idxBytes > ms.Length) return null;
            int idxCount = (int)(idxBytes / 2);
            if (idxCount > 65536) return null;
            var idx = new int[idxCount];
            for (int i = 0; i < idxCount; i++)
            {
                int iv = br.ReadUInt16();
                if (iv >= vertCount) return null;
                idx[i] = iv;
            }

            // MDLS (Skelett / Knochen)
            int mdlsVer = ReadMdlVer(br);
            if (ms.Position + 8 > ms.Length) return null;
            _ = br.ReadUInt32(); // bones section size
            ushort boneCount = br.ReadUInt16();
            _ = br.ReadUInt16(); // unk
            if (boneCount == 0 || boneCount > 256) return null;

            var bones = new List<PuppetBoneSpec>(boneCount);
            for (int i = 0; i < boneCount; i++)
            {
                var boneName = ReadNullTermString(br, 256); // bone name
                _ = br.ReadInt32(); // unk
                uint parent = br.ReadUInt32();
                uint matBytes = br.ReadUInt32();
                if (matBytes != 64 || ms.Position + 64 > ms.Length) return null;
                var mat = new float[16];
                for (int m = 0; m < 16; m++) mat[m] = br.ReadSingle();
                var simJson = ReadNullTermString(br, 4096); // bone simulation json
                bones.Add(new PuppetBoneSpec
                {
                    Name = boneName,
                    Parent = parent == 0xFFFFFFFFu ? -1 : (int)parent,
                    Mat = mat,
                    Sim = ParseBoneSim(simJson)
                });
            }

            if (mdlsVer > 1 && ms.Position + 10 < ms.Length)
            {
                _ = br.ReadInt16(); // unk
                byte hasTrans = br.ReadByte();
                if (hasTrans != 0) ms.Position += boneCount * 64L;
                if (ms.Position + 4 <= ms.Length)
                {
                    uint unkCount = br.ReadUInt32();
                    ms.Position += unkCount * 12L;
                }
                if (ms.Position + 5 <= ms.Length)
                {
                    _ = br.ReadUInt32(); // unk
                    byte hasOffTrans = br.ReadByte();
                    if (hasOffTrans != 0) ms.Position += boneCount * 76L; // 3 floats + 16 floats
                }
                if (ms.Position + 1 <= ms.Length)
                {
                    byte hasIdx = br.ReadByte();
                    if (hasIdx != 0) ms.Position += boneCount * 4L;
                }
            }

            // MDAT-Sektionen (Attachments!) & Füll-Nullen bis MDLA lesen
            var attachments = new List<PuppetAttachmentSpec>();
            int mdlaVer = 0;
            bool foundMdla = false;
            int guard = 0;
            while (ms.Position < ms.Length && guard++ < 4096)
            {
                var token = ReadNullTermString(br, 64);
                if (token.Length == 8)
                {
                    var head = token[..4];
                    if (head == "MDAT" && ms.Position + 6 <= ms.Length)
                    {
                        _ = br.ReadUInt32();
                        ushort attCount = br.ReadUInt16();
                        for (int a = 0; a < attCount && ms.Position + 66 <= ms.Length; a++)
                        {
                            ushort bIdx = br.ReadUInt16();
                            var attName = ReadNullTermString(br, 256);
                            var amat = new float[16];
                            for (int m = 0; m < 16 && ms.Position + 4 <= ms.Length; m++) amat[m] = br.ReadSingle();
                            attachments.Add(new PuppetAttachmentSpec { BoneIndex = bIdx, Name = attName, Mat = amat });
                        }
                    }
                    else if (head == "MDLA")
                    {
                        int.TryParse(token[4..8], out mdlaVer);
                        foundMdla = true;
                        break;
                    }
                }
            }

            var anims = new List<PuppetAnimSpec>();
            if (foundMdla && mdlaVer > 0 && ms.Position + 8 <= ms.Length)
            {
                _ = br.ReadUInt32(); // end size
                uint animCount = br.ReadUInt32();
                if (animCount > 64) animCount = 64;

                for (uint ai = 0; ai < animCount && ms.Position + 16 < ms.Length; ai++)
                {
                    int animId = 0;
                    int zeroGuard = 0;
                    while (animId == 0 && ms.Position + 4 <= ms.Length && zeroGuard++ < 64)
                        animId = br.ReadInt32();
                    if (animId <= 0) break;

                    _ = br.ReadInt32(); // unk
                    var animName = ReadNullTermString(br, 256);
                    if (string.IsNullOrEmpty(animName)) animName = ReadNullTermString(br, 256);
                    var mode = ReadNullTermString(br, 32).ToLowerInvariant();
                    if (string.IsNullOrEmpty(mode)) mode = "loop";
                    float fps = br.ReadSingle();
                    if (fps <= 0 || !float.IsFinite(fps)) fps = 30f;
                    int length = br.ReadInt32();
                    _ = br.ReadInt32(); // unk
                    uint bNum = br.ReadUInt32();
                    if (bNum > 256) break;

                    var boneFrames = new List<float[]>((int)bNum);
                    bool animOk = true;
                    for (uint biIdx = 0; biIdx < bNum; biIdx++)
                    {
                        if (ms.Position + 8 > ms.Length) { animOk = false; break; }
                        _ = br.ReadInt32(); // unk
                        uint fBytes = br.ReadUInt32();
                        if (fBytes % 36 != 0 || ms.Position + fBytes > ms.Length) { animOk = false; break; }
                        int fCount = (int)(fBytes / 36);
                        var arr = new float[fCount * 9];
                        for (int k = 0; k < arr.Length; k++) arr[k] = br.ReadSingle();
                        boneFrames.Add(arr);
                    }
                    if (!animOk) break;

                    anims.Add(new PuppetAnimSpec
                    {
                        Id = animId,
                        Name = animName,
                        Mode = mode,
                        Fps = fps,
                        Length = Math.Max(1, length),
                        BoneFrames = boneFrames
                    });

                    if (altFormat)
                    {
                        if (ms.Position + 2 <= ms.Length) ms.Position += 2;
                    }
                    else if (mdlaVer == 3)
                    {
                        if (ms.Position + 1 <= ms.Length) ms.Position += 1;
                    }
                    else if (ms.Position + 4 <= ms.Length)
                    {
                        uint extraCount = br.ReadUInt32();
                        if (extraCount <= 128)
                        {
                            for (uint ei = 0; ei < extraCount && ms.Position + 4 < ms.Length; ei++)
                            {
                                _ = br.ReadSingle();
                                _ = ReadNullTermString(br, 1024);
                            }
                        }
                    }
                }
            }

            bool hasPhysics = bones.Any(b => b.Sim != null);
            if (anims.Count == 0 && !hasPhysics) return null;

            // animationlayers aus scene.json auslesen
            var animLayers = new List<PuppetAnimLayerSpec>();
            if (sceneObj.TryGetProperty("animationlayers", out var alArr) && alArr.ValueKind == JsonValueKind.Array)
            {
                foreach (var al in alArr.EnumerateArray())
                {
                    if (al.ValueKind != JsonValueKind.Object) continue;
                    int aId = (int)Math.Round(ReadNumberProp(al, "animation", userProps, -1));
                    double blend = Math.Clamp(ReadNumberProp(al, "blend", userProps, 1.0), 0, 2);
                    double rate = Math.Clamp(ReadNumberProp(al, "rate", userProps, 1.0), 0, 10);
                    bool vis = ReadBoolProp(al, "visible", userProps, true);
                    if (aId > 0) animLayers.Add(new PuppetAnimLayerSpec { AnimId = aId, Blend = blend, Rate = rate, Visible = vis });
                }
            }
            if (animLayers.Count == 0 && anims.Count > 0)
            {
                animLayers.Add(new PuppetAnimLayerSpec { AnimId = anims[0].Id, Blend = 1.0, Rate = 1.0, Visible = true });
            }

            return new ScenePuppetSpec
            {
                Pos = pos,
                Uv = uv,
                Bi = bi,
                Bw = bw,
                Idx = idx,
                Bones = bones,
                Anims = anims,
                AnimLayers = animLayers,
                Attachments = attachments.Count > 0 ? attachments : null
            };
        }
        catch
        {
            return null;
        }
    }

    static BoneSimSpec? ParseBoneSim(string? simJson)
    {
        if (string.IsNullOrWhiteSpace(simJson) || !simJson.Contains('{')) return null;
        try
        {
            using var doc = JsonDocument.Parse(simJson, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
            var r = doc.RootElement;
            if (r.ValueKind != JsonValueKind.Object) return null;
            bool active = false;
            var spec = new BoneSimSpec();
            if (r.TryGetProperty("gravity", out var gr) && gr.TryGetDouble(out var gv)) { spec.Gravity = gv; active = true; }
            if (r.TryGetProperty("stiffness", out var st) && st.TryGetDouble(out var sv)) { spec.Stiffness = Math.Clamp(sv, 0.5, 200); active = true; }
            if (r.TryGetProperty("damping", out var da) && da.TryGetDouble(out var dv)) { spec.Damping = Math.Clamp(dv, 0.05, 0.99); active = true; }
            if (r.TryGetProperty("mass", out var ma) && ma.TryGetDouble(out var mv)) { spec.Mass = Math.Clamp(mv, 0.05, 50); active = true; }
            if (r.TryGetProperty("drag", out var dr) && dr.TryGetDouble(out var drv)) { spec.Drag = Math.Clamp(drv, 0, 10); active = true; }
            if (r.TryGetProperty("minangle", out var mina) && mina.TryGetDouble(out var minv)) { spec.MinAngle = minv; active = true; }
            if (r.TryGetProperty("maxangle", out var maxa) && maxa.TryGetDouble(out var maxv)) { spec.MaxAngle = maxv; active = true; }
            if (r.TryGetProperty("constraints", out var cons) && cons.ValueKind == JsonValueKind.Object)
            {
                if (cons.TryGetProperty("spring", out var sp) && sp.ValueKind == JsonValueKind.Object)
                {
                    if (sp.TryGetProperty("strength", out var sps) && sps.TryGetDouble(out var spsv)) { spec.Stiffness = Math.Clamp(spsv, 0.5, 200); active = true; }
                    if (sp.TryGetProperty("dampening", out var spd) && spd.TryGetDouble(out var spdv)) { spec.Damping = Math.Clamp(1.0 - spdv * 0.1, 0.1, 0.99); active = true; }
                }
            }
            return active ? spec : null;
        }
        catch { return null; }
    }

    // ---------- Full Particle System Parser ----------
    static SceneParticleSpec? ParseParticleJson(
        JsonElement root,
        JsonElement sceneObj,
        SceneVfs vfs,
        Dictionary<string, JsonElement> userProps,
        Func<string?, Rg88Mode, DecodedTex?> extractTex,
        string assetsDir,
        int objId,
        int? parentId,
        int zOrder,
        double ox, double oy, double sx, double sy, double rz,
        double orthoW, double orthoH, double alpha, string? tint,
        double px, double py, int depth = 0)
    {
        try
        {
            string? matRef = ReadRawStringProp(root, "material");
            ResolvedModel? rm = !string.IsNullOrWhiteSpace(matRef) ? ResolveModelToTexture(matRef, vfs, extractTex) : null;

            string animMode = (ReadRawStringProp(root, "animationmode") ?? "sequence").ToLowerInvariant();
            int pFlags = (int)Math.Round(ReadNumberProp(root, "flags", userProps, 0));
            string resolvedBlend = (rm != null && rm.MatFound) ? rm.Blend : "lighter";
            var spec = new SceneParticleSpec
            {
                Id = objId,
                ZOrder = zOrder,
                ParentId = parentId,
                Src = rm?.Tex != null ? "assets/" + rm.Tex.FileName : null,
                AtlasFiles = rm?.Tex?.AtlasFiles?.Select(f => "assets/" + f).ToList(),
                AtlasWidth = rm?.Tex?.AtlasWidth ?? 0,
                AtlasHeight = rm?.Tex?.AtlasHeight ?? 0,
                Frames = rm?.Tex?.Frames,
                AnimationMode = animMode,
                SequenceMult = ReadNumberProp(root, "sequencemultiplier", userProps, 1.0),
                X = ox,
                Y = oy,
                ScaleX = sx,
                ScaleY = sy,
                AngleRad = rz,
                EmitW = orthoW * 0.8,
                EmitH = orthoH * 0.4,
                Count = (int)Math.Clamp(ReadNumberProp(root, "maxcount", userProps, 48), 1, 4096),
                LayerAlpha = Math.Clamp(alpha, 0, 1),
                Blend = resolvedBlend,
                ColorMin = tint ?? "#ffffff",
                ColorMax = tint ?? "#ffffff",
                ParallaxX = px,
                ParallaxY = py,
                WorldSpace = (pFlags & 1) != 0
            };

            if (spec.Blend == "normal" && rm?.Tex != null && !rm.Tex.IsVideo)
            {
                if (spec.AtlasFiles != null && spec.AtlasFiles.Count > 0)
                {
                    for (int ai = 0; ai < spec.AtlasFiles.Count; ai++)
                    {
                        var updated = TryStripOpaqueBlackParticleBg(assetsDir, spec.AtlasFiles[ai]);
                        if (updated != null)
                        {
                            spec.AtlasFiles[ai] = updated;
                            if (ai == 0) spec.Src = updated;
                        }
                    }
                }
                else if (!string.IsNullOrEmpty(spec.Src))
                {
                    var updated = TryStripOpaqueBlackParticleBg(assetsDir, spec.Src);
                    if (updated != null) spec.Src = updated;
                }
            }

            // Renderer-Typ (sprite / spritetrail / rope)
            if (root.TryGetProperty("renderer", out var renderers) && renderers.ValueKind == JsonValueKind.Array)
            {
                foreach (var ren in renderers.EnumerateArray())
                {
                    if (ren.ValueKind != JsonValueKind.Object) continue;
                    var rn = (ReadRawStringProp(ren, "name") ?? "").ToLowerInvariant();
                    if (rn.Contains("rope"))
                    {
                        spec.RopeMode = true;
                        spec.TrailLength = Math.Clamp(ReadNumberProp(ren, "length", userProps, 0.08), 0.01, 2.0);
                    }
                    else if (rn.Contains("trail"))
                    {
                        spec.TrailMode = true;
                        spec.TrailLength = Math.Clamp(ReadNumberProp(ren, "length", userProps, 0.08), 0.01, 2.0);
                    }
                }
            }

            // Control-Points (Maus-Verknüpfung & Offset erkennen)
            var mouseControlPoints = new HashSet<int>();
            var cpOffsets = new Dictionary<int, (double X, double Y)>();
            if (root.TryGetProperty("controlpoint", out var cps) && cps.ValueKind == JsonValueKind.Array)
            {
                foreach (var cp in cps.EnumerateArray())
                {
                    if (cp.ValueKind != JsonValueKind.Object) continue;
                    int cpId = (int)Math.Round(ReadNumberProp(cp, "id", userProps, -1));
                    int cpFlags = (int)Math.Round(ReadNumberProp(cp, "flags", userProps, 0));
                    bool lockMouse = ReadBoolProp(cp, "locktomouse", userProps, false) || (cpFlags & 2) != 0;
                    if (cpId >= 0)
                    {
                        if (lockMouse) mouseControlPoints.Add(cpId);
                        var (cpx, cpy, _) = ReadVec3Prop(cp, "offset", userProps, 0, 0, 0);
                        if (Math.Abs(cpx) > 0.001 || Math.Abs(cpy) > 0.001)
                            cpOffsets[cpId] = (cpx, cpy);
                    }
                }
            }

            // Emitter-Bereich, DistMin, Instantaneous & Rate (lokale Koordinaten, ohne doppelte sx/sy-Skalierung!)
            if (root.TryGetProperty("emitter", out var emitters) && emitters.ValueKind == JsonValueKind.Array)
            {
                var zones = new List<ParticleEmitZone>();
                bool firstEmitter = true;
                foreach (var em in emitters.EnumerateArray())
                {
                    if (em.ValueKind != JsonValueKind.Object) continue;
                    var en = (ReadRawStringProp(em, "name") ?? "").ToLowerInvariant();
                    double emRate = Math.Clamp(ReadNumberProp(em, "rate", userProps, firstEmitter ? spec.Rate : 0), 0.0, 240);
                    int emInst = (int)Math.Clamp(ReadNumberProp(em, "instantaneous", userProps, 0), 0, 1024);
                    if (firstEmitter) { spec.Rate = emRate; spec.Instantaneous = emInst; }
                    else { spec.Rate = Math.Min(240, spec.Rate + emRate); spec.Instantaneous = Math.Min(1024, spec.Instantaneous + emInst); }

                    int emCp = (int)Math.Round(ReadNumberProp(em, "controlpoint", userProps, 0));
                    if (mouseControlPoints.Contains(emCp)) spec.EmitFollowMouse = true;
                    double audioMode = ReadNumberProp(em, "audioprocessingmode", userProps, 0);
                    if (audioMode > 0) spec.AudioEmitMult = Math.Max(spec.AudioEmitMult, Math.Clamp(ReadNumberProp(em, "audioprocessingexponent", userProps, 1.5), 0.5, 5.0));
                    double radMin = ReadNumberProp(em, "speedmin", userProps, 0);
                    double radMax = ReadNumberProp(em, "speedmax", userProps, 0);
                    if (Math.Abs(radMin) > 0.01 || Math.Abs(radMax) > 0.01)
                    {
                        spec.RadialSpeedMin = radMin;
                        spec.RadialSpeedMax = Math.Max(radMin, radMax);
                    }
                    var (cpOffX, cpOffY) = cpOffsets.TryGetValue(emCp, out var cpo) ? cpo : (0.0, 0.0);
                    var (eox, eoy, _) = ReadVec3Prop(em, "origin", userProps, 0, 0, 0);
                    eox += cpOffX;
                    eoy += cpOffY;
                    bool hasDir = em.TryGetProperty("directions", out _);
                    var (dirX, dirY, _) = ReadVec3Prop(em, "directions", userProps, 1, 1, 0);
                    double dirScaleX = hasDir ? Math.Abs(dirX) : 1.0;
                    double dirScaleY = hasDir ? Math.Abs(dirY) : 1.0;

                    bool isSphere = en.Contains("sphere");
                    double defMax = isSphere ? 250 : (en.Contains("box") ? 400 : 0);
                    var (dmx, dmy, _) = ReadVec3Prop(em, "distancemax", userProps, defMax, defMax, 0);
                    var (dnx, dny, _) = ReadVec3Prop(em, "distancemin", userProps, 0, 0, 0);
                    double ew = Math.Max(0, Math.Abs(dmx) * 2 * dirScaleX);
                    double eh = Math.Max(0, Math.Abs(dmy) * 2 * dirScaleY);
                    double dminX = Math.Abs(dnx) * dirScaleX;
                    double dminY = Math.Abs(dny) * dirScaleY;

                    if (firstEmitter)
                    {
                        spec.SphereEmitter = isSphere;
                        spec.EmitOriginX = eox;
                        spec.EmitOriginY = eoy;
                        spec.EmitW = ew;
                        spec.EmitH = eh;
                        spec.DistMinX = dminX;
                        spec.DistMinY = dminY;
                    }
                    zones.Add(new ParticleEmitZone
                    {
                        OriginX = eox,
                        OriginY = eoy,
                        EmitW = ew,
                        EmitH = eh,
                        DistMinX = dminX,
                        DistMinY = dminY,
                        Sphere = isSphere,
                        Weight = Math.Max(0.1, emRate + emInst)
                    });
                    firstEmitter = false;
                }
                if (zones.Count > 1) spec.EmitZones = zones;
            }

            bool hasVel = false;
            // Initializers
            if (root.TryGetProperty("initializer", out var inits) && inits.ValueKind == JsonValueKind.Array)
            {
                foreach (var ini in inits.EnumerateArray())
                {
                    if (ini.ValueKind != JsonValueKind.Object) continue;
                    var name = (ReadRawStringProp(ini, "name") ?? "").ToLowerInvariant();
                    if (name.Contains("lifetimerandom"))
                    {
                        spec.LifeMin = Math.Clamp(ReadNumberProp(ini, "min", userProps, 1.5), 0.15, 40);
                        spec.LifeMax = Math.Clamp(ReadNumberProp(ini, "max", userProps, 6.0), spec.LifeMin, 60);
                    }
                    else if (name.Contains("sizerandom"))
                    {
                        spec.SizeMin = Math.Clamp(ReadNumberProp(ini, "min", userProps, 10), 1, 320);
                        spec.SizeMax = Math.Clamp(ReadNumberProp(ini, "max", userProps, 28), spec.SizeMin, 420);
                    }
                    else if (name.Contains("velocity") && !name.Contains("angular") && !name.Contains("turbulent"))
                    {
                        if (ini.TryGetProperty("min", out _) || ini.TryGetProperty("max", out _))
                        {
                            var (minX, minY, _) = ReadVec3Prop(ini, "min", userProps, 0, 0, 0);
                            var (maxX, maxY, _) = ReadVec3Prop(ini, "max", userProps, 0, 0, 0);
                            spec.VxMin = Math.Min(minX, maxX);
                            spec.VxMax = Math.Max(minX, maxX);
                            spec.VyMin = Math.Min(minY, maxY);
                            spec.VyMax = Math.Max(minY, maxY);
                            hasVel = true;
                        }
                        else if (ini.TryGetProperty("value", out _) || ini.TryGetProperty("velocity", out _))
                        {
                            var key = ini.TryGetProperty("value", out _) ? "value" : "velocity";
                            var (vx, vy, _) = ReadVec3Prop(ini, key, userProps, 0, 0, 0);
                            spec.VxMin = vx; spec.VxMax = vx;
                            spec.VyMin = vy; spec.VyMax = vy;
                            hasVel = true;
                        }
                    }
                    else if (name.Contains("turbulentvelocity"))
                    {
                        double spdMin = ReadNumberProp(ini, "speedmin", userProps, 20);
                        double spdMax = ReadNumberProp(ini, "speedmax", userProps, 80);
                        if (spdMax < spdMin) (spdMin, spdMax) = (spdMax, spdMin);
                        double scale = Math.Clamp(ReadNumberProp(ini, "scale", userProps, 1.0), 0.0, 4.0);
                        var (fx, fy, _) = ReadVec3Prop(ini, "forward", userProps, 0, 1, 0);
                        var (rx, ry, _) = ReadVec3Prop(ini, "right", userProps, -fy, fx, 0);
                        double flen = Math.Sqrt(fx * fx + fy * fy);
                        if (flen > 0.001) { fx /= flen; fy /= flen; } else { fx = 0; fy = 1; }
                        double rlen = Math.Sqrt(rx * rx + ry * ry);
                        if (rlen > 0.001) { rx /= rlen; ry /= rlen; } else { rx = -fy; ry = fx; }
                        double avg = (spdMin + spdMax) * 0.5;
                        double halfFwd = (spdMax - spdMin) * 0.5;
                        double spread = Math.Abs(avg) * Math.Min(1.0, scale * 0.45);
                        double cx = fx * avg, cy = fy * avg;
                        double hwX = Math.Abs(fx) * halfFwd + Math.Abs(rx) * spread;
                        double hwY = Math.Abs(fy) * halfFwd + Math.Abs(ry) * spread;
                        spec.VxMin = cx - hwX;
                        spec.VxMax = cx + hwX;
                        spec.VyMin = cy - hwY;
                        spec.VyMax = cy + hwY;
                        hasVel = true;
                    }
                    else if (name.Contains("colorlist"))
                    {
                        var cl = new List<string>();
                        if (ini.TryGetProperty("colors", out var cArr) && cArr.ValueKind == JsonValueKind.Array)
                        {
                            foreach (var ce in cArr.EnumerateArray())
                            {
                                var cs = ce.ValueKind == JsonValueKind.Object && ce.TryGetProperty("color", out var cv)
                                    ? ResolvePropString(cv, userProps) : ResolvePropString(ce, userProps);
                                if (TryParseColorVec(cs, out var chx)) cl.Add(chx);
                            }
                        }
                        if (cl.Count > 0) spec.ColorList = cl;
                    }
                    else if (name.Contains("colorrandom"))
                    {
                        if (ini.TryGetProperty("min", out var cmin) && TryParseColorVec(ResolvePropString(cmin, userProps), out var h0))
                            spec.ColorMin = h0;
                        if (ini.TryGetProperty("max", out var cmax) && TryParseColorVec(ResolvePropString(cmax, userProps), out var h1))
                            spec.ColorMax = h1;
                    }
                    else if (name.Contains("alpharandom"))
                    {
                        spec.AlphaMin = Math.Clamp(ReadNumberProp(ini, "min", userProps, 0.35), 0.02, 1.0);
                        spec.AlphaMax = Math.Clamp(ReadNumberProp(ini, "max", userProps, 0.9), spec.AlphaMin, 1.0);
                    }
                    else if (name.Contains("rotationrandom"))
                    {
                        var (rx0, ry0, r0) = ReadVec3Prop(ini, "min", userProps, 0, 0, 0);
                        var (rx1, ry1, r1) = ReadVec3Prop(ini, "max", userProps, 0, 0, 6.28);
                        spec.RotXMin = rx0; spec.RotXMax = rx1;
                        spec.RotYMin = ry0; spec.RotYMax = ry1;
                        spec.RotMin = r0; spec.RotMax = r1;
                    }
                    else if (name.Contains("angularvelocity"))
                    {
                        var (wx0, wy0, w0) = ReadVec3Prop(ini, "min", userProps, 0, 0, -1.5);
                        var (wx1, wy1, w1) = ReadVec3Prop(ini, "max", userProps, 0, 0, 1.5);
                        spec.AngVelXMin = wx0; spec.AngVelXMax = wx1;
                        spec.AngVelYMin = wy0; spec.AngVelYMax = wy1;
                        spec.AngVelMin = w0; spec.AngVelMax = w1;
                    }
                    else if (!string.IsNullOrWhiteSpace(name))
                    {
                        ParityLog.RecordImport("WARN", "PARTICLE", "PARTICLE_INIT_UNSUPPORTED", $"Nicht unterstützter Partikel-Initializer '{name}' wird ignoriert.", ReadStringProp(sceneObj, "name", userProps), name);
                    }
                }
            }

            // Operators (Gravity, Drag, Fade, AlphaChange, ColorChange, SizeChange, Oscillate*, Turbulence, Vortex, ControlPointAttract, AngularMovement)
            if (root.TryGetProperty("operator", out var ops) && ops.ValueKind == JsonValueKind.Array)
            {
                foreach (var op in ops.EnumerateArray())
                {
                    if (op.ValueKind != JsonValueKind.Object) continue;
                    var name = (ReadRawStringProp(op, "name") ?? "").ToLowerInvariant();
                    if (name.Contains("movement") && !name.Contains("angular"))
                    {
                        var (gx, gy, _) = ReadVec3Prop(op, "gravity", userProps, 0, 0, 0);
                        spec.GravityX = gx;
                        spec.GravityY = gy;
                        spec.Drag = Math.Clamp(ReadNumberProp(op, "drag", userProps, 0), 0, 10);
                    }
                    else if (name.Contains("angularmovement"))
                    {
                        spec.AngDrag = Math.Clamp(ReadNumberProp(op, "drag", userProps, 0), 0, 10);
                        var (_, _, fz) = ReadVec3Prop(op, "force", userProps, 0, 0, 0);
                        if (Math.Abs(fz) > 0.01 && Math.Abs(spec.AngVelMin) < 0.01 && Math.Abs(spec.AngVelMax) < 0.01)
                        {
                            spec.AngVelMin = -Math.Abs(fz);
                            spec.AngVelMax = Math.Abs(fz);
                        }
                    }
                    else if (name.Contains("alphafade"))
                    {
                        spec.FadeIn = Math.Clamp(ReadNumberProp(op, "fadeintime", userProps, 0.15), 0, 0.95);
                        spec.FadeOut = Math.Clamp(ReadNumberProp(op, "fadeouttime", userProps, 0.75), 0.05, 1.0);
                    }
                    else if (name.Contains("alphachange"))
                    {
                        spec.AlphaStart = Math.Clamp(ReadNumberProp(op, "startvalue", userProps, 1.0), 0, 2);
                        spec.AlphaEnd = Math.Clamp(ReadNumberProp(op, "endvalue", userProps, 0.0), 0, 2);
                        spec.AlphaChangeStart = Math.Clamp(ReadNumberProp(op, "starttime", userProps, 0.0), 0, 1);
                        spec.AlphaChangeEnd = Math.Clamp(ReadNumberProp(op, "endtime", userProps, 1.0), spec.AlphaChangeStart + 0.01, 1.0);
                    }
                    else if (name.Contains("colorchange"))
                    {
                        if (op.TryGetProperty("startvalue", out var sv) && TryParseColorVec(ResolvePropString(sv, userProps), out var h0))
                            spec.ColorStart = h0;
                        if (op.TryGetProperty("endvalue", out var ev) && TryParseColorVec(ResolvePropString(ev, userProps), out var h1))
                            spec.ColorEnd = h1;
                        spec.ColorChangeStart = Math.Clamp(ReadNumberProp(op, "starttime", userProps, 0.0), 0, 1);
                        spec.ColorChangeEnd = Math.Clamp(ReadNumberProp(op, "endtime", userProps, 1.0), spec.ColorChangeStart + 0.01, 1.0);
                    }
                    else if (name.Contains("sizechange"))
                    {
                        spec.SizeStart = Math.Clamp(ReadNumberProp(op, "startvalue", userProps, 1.0), 0.01, 6.0);
                        spec.SizeEnd = Math.Clamp(ReadNumberProp(op, "endvalue", userProps, 1.0), 0.01, 6.0);
                        spec.SizeChangeStart = Math.Clamp(ReadNumberProp(op, "starttime", userProps, 0.0), 0, 1);
                        spec.SizeChangeEnd = Math.Clamp(ReadNumberProp(op, "endtime", userProps, 1.0), spec.SizeChangeStart + 0.01, 1.0);
                    }
                    else if (name.Contains("oscillatealpha"))
                    {
                        double fMin = ReadNumberProp(op, "frequencymin", userProps, 2.0);
                        double fMax = ReadNumberProp(op, "frequencymax", userProps, fMin);
                        double sMin = ReadNumberProp(op, "scalemin", userProps, 0.5);
                        double sMax = ReadNumberProp(op, "scalemax", userProps, sMin);
                        spec.OscAlphaFreq = Math.Clamp((fMin + fMax) * 0.5, 0.1, 20);
                        spec.OscAlphaScale = Math.Clamp((sMin + sMax) * 0.5, 0.05, 2.0);
                    }
                    else if (name.Contains("oscillatesize"))
                    {
                        double fMin = ReadNumberProp(op, "frequencymin", userProps, 2.0);
                        double fMax = ReadNumberProp(op, "frequencymax", userProps, fMin);
                        double sMin = ReadNumberProp(op, "scalemin", userProps, 0.35);
                        double sMax = ReadNumberProp(op, "scalemax", userProps, sMin);
                        spec.OscSizeFreq = Math.Clamp((fMin + fMax) * 0.5, 0.1, 20);
                        spec.OscSizeScale = Math.Clamp((sMin + sMax) * 0.5, 0.05, 2.0);
                    }
                    else if (name.Contains("oscillateposition"))
                    {
                        double fMin = ReadNumberProp(op, "frequencymin", userProps, 1.5);
                        double fMax = ReadNumberProp(op, "frequencymax", userProps, fMin);
                        double sMin = ReadNumberProp(op, "scalemin", userProps, 25.0);
                        double sMax = ReadNumberProp(op, "scalemax", userProps, sMin);
                        spec.OscPosFreq = Math.Clamp((fMin + fMax) * 0.5, 0.1, 20);
                        spec.OscPosScale = Math.Clamp((sMin + sMax) * 0.5, 1.0, 300.0);
                    }
                    else if (name.Contains("vortex"))
                    {
                        spec.VortexSpeed = Math.Clamp(ReadNumberProp(op, "speedinner", userProps, ReadNumberProp(op, "speedouter", userProps, 60)), -600, 600);
                        spec.VortexDistInner = Math.Max(0, ReadNumberProp(op, "distanceinner", userProps, 20));
                        spec.VortexDistOuter = Math.Max(spec.VortexDistInner + 10, ReadNumberProp(op, "distanceouter", userProps, 500));
                        var (vox, voy, _) = ReadVec3Prop(op, "offset", userProps, 0, 0, 0);
                        spec.VortexOffX = vox; spec.VortexOffY = voy;
                    }
                    else if (name.Contains("controlpointattract"))
                    {
                        spec.AttractStrength = Math.Clamp(ReadNumberProp(op, "scale", userProps, 120), -1000, 1000);
                        spec.AttractThreshold = Math.Clamp(ReadNumberProp(op, "threshold", userProps, ReadNumberProp(op, "threadhold", userProps, 400)), 20, 2000);
                        int cpIdx = (int)Math.Round(ReadNumberProp(op, "controlpoint", userProps, 0));
                        spec.AttractMouse = mouseControlPoints.Contains(cpIdx) || cpIdx == 0;
                    }
                    else if (name.Contains("turbulence"))
                    {
                        double spMin = ReadNumberProp(op, "speedmin", userProps, 25);
                        double spMax = ReadNumberProp(op, "speedmax", userProps, 65);
                        double ts = ReadNumberProp(op, "timescale", userProps, ReadNumberProp(op, "speed", userProps, 1.5));
                        spec.TurbSpeed = Math.Clamp(ts, 0.1, 12);
                        spec.TurbScale = Math.Clamp((spMin + spMax) * 0.5 * Math.Clamp(ReadNumberProp(op, "scale", userProps, 1.0), 0.25, 3.0), 2, 320);
                    }
                    else if (name.Contains("capvelocity"))
                    {
                        spec.CapVelocity = Math.Clamp(ReadNumberProp(op, "maxspeed", userProps, 500), 1, 10000);
                    }
                    else if (name.Contains("collisionbounds"))
                    {
                        spec.CollisionBounds = true;
                        spec.CollisionBounce = Math.Clamp(ReadNumberProp(op, "bounce", userProps, 0.6), 0, 1.2);
                    }
                    else if (name.Contains("collisionplane"))
                    {
                        spec.CollisionPlaneY = ReadNumberProp(op, "distance", userProps, 0);
                        spec.CollisionBounce = Math.Clamp(ReadNumberProp(op, "bounce", userProps, 0.6), 0, 1.2);
                    }
                    else if (name.Contains("maintaindistance") || name.Contains("boids"))
                    {
                        spec.BoidsRadius = Math.Clamp(ReadNumberProp(op, "distance", userProps, 60), 5, 500);
                        spec.BoidsStrength = Math.Clamp(ReadNumberProp(op, "strength", userProps, 40), 1, 500);
                    }
                    else if (name.Contains("controlpointforce"))
                    {
                        int cpIdx = (int)Math.Round(ReadNumberProp(op, "controlpoint", userProps, 0));
                        spec.ForceStrength = ReadNumberProp(op, "scale", userProps, 100);
                        var (fdx, fdy, _) = ReadVec3Prop(op, "direction", userProps, 0, 1, 0);
                        spec.ForceDirX = fdx; spec.ForceDirY = fdy;
                        spec.ForceMouse = mouseControlPoints.Contains(cpIdx);
                    }
                    else if (!string.IsNullOrWhiteSpace(name))
                    {
                        ParityLog.RecordImport("WARN", "PARTICLE", "PARTICLE_OP_UNSUPPORTED", $"Nicht unterstützter Partikel-Operator '{name}' wird ignoriert.", ReadStringProp(sceneObj, "name", userProps), name);
                    }
                }
            }

            // Child Particle Systems (Feuerwerk, Regen-Splashes, Funken-Trails: static / eventfollow / eventspawn / eventdeath)
            if (depth < 2 && root.TryGetProperty("children", out var childrenEl) && childrenEl.ValueKind == JsonValueKind.Array)
            {
                var childList = new List<SceneParticleChildSpec>();
                foreach (var ch in childrenEl.EnumerateArray())
                {
                    if (ch.ValueKind != JsonValueKind.Object) continue;
                    var chName = ReadRawStringProp(ch, "name");
                    if (string.IsNullOrWhiteSpace(chName)) continue;
                    var chType = (ReadRawStringProp(ch, "type") ?? "static").ToLowerInvariant();
                    double chProb = Math.Clamp(ReadNumberProp(ch, "probability", userProps, 1.0), 0.01, 1.0);
                    var chBytes = vfs.TryReadAny(BuildAssetPathCandidates(chName, "particles", [".json"]));
                    if (chBytes == null) continue;
                    try
                    {
                        using var chDoc = JsonDocument.Parse(chBytes, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
                        var chSpec = ParseParticleJson(chDoc.RootElement, sceneObj, vfs, userProps, extractTex, assetsDir, objId * 31 + childList.Count + 1, parentId, zOrder, ox, oy, sx, sy, rz, orthoW, orthoH, alpha, tint, px, py, depth + 1);
                        if (chSpec != null)
                        {
                            childList.Add(new SceneParticleChildSpec { Type = chType, Probability = chProb, Particle = chSpec });
                        }
                    }
                    catch { }
                    if (childList.Count >= 6) break;
                }
                if (childList.Count > 0) spec.Children = childList;
            }

            // Falls absolut keine Bewegung, Anziehung oder Oszillation definiert war, dezentes Abwärtstreiben statt komplettem Stillstand
            if (!hasVel && Math.Abs(spec.GravityX) < 0.1 && Math.Abs(spec.GravityY) < 0.1 &&
                spec.TurbScale <= 0.1 && Math.Abs(spec.VortexSpeed) < 0.1 && spec.OscPosScale <= 0.1 &&
                Math.Abs(spec.AttractStrength) < 0.1 && spec.OscAlphaScale <= 0.01 && spec.OscSizeScale <= 0.01)
            {
                spec.VxMin = -12; spec.VxMax = 12;
                spec.VyMin = -35; spec.VyMax = -10;
            }

            // instanceoverride aus scene.json anwenden (Größe, Geschwindigkeit, Anzahl, Lebensdauer, Alpha, Helligkeit, Farbe)
            if (sceneObj.TryGetProperty("instanceoverride", out var ov) && ov.ValueKind == JsonValueKind.Object)
            {
                double sizeMul = Math.Clamp(ReadNumberProp(ov, "size", userProps, 1.0), 0.05, 10.0);
                double countMul = Math.Clamp(ReadNumberProp(ov, "count", userProps, 1.0), 0.05, 10.0);
                double rateMul = Math.Clamp(ReadNumberProp(ov, "rate", userProps, 1.0), 0.05, 10.0);
                double speedMul = Math.Clamp(ReadNumberProp(ov, "speed", userProps, 1.0), 0.05, 10.0);
                double lifeMul = Math.Clamp(ReadNumberProp(ov, "lifetime", userProps, 1.0), 0.1, 10.0);
                double alphaMul = Math.Clamp(ReadNumberProp(ov, "alpha", userProps, 1.0), 0.0, 2.0);
                double brightMul = Math.Clamp(ReadNumberProp(ov, "brightness", userProps, 1.0), 0.1, 4.0);

                spec.SizeMin *= sizeMul;
                spec.SizeMax *= sizeMul;
                spec.Count = (int)Math.Clamp(Math.Round(spec.Count * countMul), 1, 4096);
                spec.Rate *= rateMul;
                spec.SpeedMult = speedMul;
                spec.LifeMin *= lifeMul;
                spec.LifeMax *= lifeMul;
                spec.LayerAlpha = Math.Clamp(spec.LayerAlpha * alphaMul, 0, 1);
                spec.Brightness = brightMul;

                if (ov.TryGetProperty("colorn", out var cn) && TryParseColorVec(ResolvePropString(cn, userProps), out var cnh))
                {
                    spec.ColorMin = cnh;
                    spec.ColorMax = cnh;
                }
                else if (ov.TryGetProperty("color", out var co) && TryParseColorVec(ResolvePropString(co, userProps), out var coh))
                {
                    spec.ColorMin = coh;
                    spec.ColorMax = coh;
                }
            }

            return spec;
        }
        catch { return null; }
    }

    // ---------- Keyframe Timeline Parser (c0 / c1 / c2 + options) ----------
    static AnimTrack? ReadAnimTrack(JsonElement obj, string propName)
    {
        if (!obj.TryGetProperty(propName, out var prop) || prop.ValueKind != JsonValueKind.Object)
            return null;
        if (!prop.TryGetProperty("animation", out var anim) || anim.ValueKind != JsonValueKind.Object)
            return null;

        var track = new AnimTrack();
        if (anim.TryGetProperty("options", out var opts) && opts.ValueKind == JsonValueKind.Object)
        {
            if (opts.TryGetProperty("fps", out var fEl) && fEl.TryGetDouble(out var fps) && fps > 0)
                track.Fps = fps;
            if (opts.TryGetProperty("length", out var lEl) && lEl.TryGetDouble(out var len) && len > 0)
                track.Length = len;
            if (opts.TryGetProperty("mode", out var mEl) && mEl.ValueKind == JsonValueKind.String)
                track.Mode = (mEl.GetString() ?? "loop").ToLowerInvariant();
        }

        track.C0 = ReadAnimChannel(anim, "c0");
        track.C1 = ReadAnimChannel(anim, "c1");
        track.C2 = ReadAnimChannel(anim, "c2");

        if (track.C0 == null && track.C1 == null && track.C2 == null)
            return null;

        if (track.Length <= 0)
        {
            double maxF = 0;
            foreach (var ch in new[] { track.C0, track.C1, track.C2 })
                if (ch != null && ch.Count > 0) maxF = Math.Max(maxF, ch[^1].F);
            track.Length = Math.Max(1, maxF);
        }
        return track;
    }

    static List<AnimKeyframe>? ReadAnimChannel(JsonElement anim, string chName)
    {
        if (!anim.TryGetProperty(chName, out var arr) || arr.ValueKind != JsonValueKind.Array || arr.GetArrayLength() < 2)
            return null;
        var list = new List<AnimKeyframe>();
        foreach (var k in arr.EnumerateArray())
        {
            if (k.ValueKind != JsonValueKind.Object) continue;
            double f = k.TryGetProperty("frame", out var fe) && fe.TryGetDouble(out var fv) ? fv : 0;
            double v = k.TryGetProperty("value", out var ve) && ve.TryGetDouble(out var vv) ? vv : 0;
            double bx = 0, by = 0, fx = 0, fy = 0;
            if (k.TryGetProperty("back", out var b) && b.ValueKind == JsonValueKind.Object)
            {
                if (b.TryGetProperty("x", out var bxe) && bxe.TryGetDouble(out var bxv)) bx = bxv;
                if (b.TryGetProperty("y", out var bye) && bye.TryGetDouble(out var byv)) by = byv;
            }
            if (k.TryGetProperty("front", out var fr) && fr.ValueKind == JsonValueKind.Object)
            {
                if (fr.TryGetProperty("x", out var fxe) && fxe.TryGetDouble(out var fxv)) fx = fxv;
                if (fr.TryGetProperty("y", out var fye) && fye.TryGetDouble(out var fyv)) fy = fyv;
            }
            list.Add(new AnimKeyframe { F = f, V = v, Bx = bx, By = by, Fx = fx, Fy = fy });
        }
        if (list.Count < 2) return null;
        list.Sort((a, b) => a.F.CompareTo(b.F));
        return list;
    }

    // ---------- Hardware-Accelerated WebGL2 + Canvas2D Scene Renderer ----------
    static string BuildMultiLayerSceneHtml(SceneRenderData data)
    {
        var opts = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull
        };
        string dataJson = JsonSerializer.Serialize(data, opts);
        string safeTitle = System.Net.WebUtility.HtmlEncode(data.Title);

        var fontCss = new StringBuilder();
        foreach (var f in data.Fonts)
        {
            fontCss.Append("@font-face{font-family:'").Append(f.Family).Append("';src:url('").Append(f.Src).Append("');font-display:swap;}\n");
        }

        const string template = """
<!DOCTYPE html>
<html lang="de">
<head>
<meta charset="utf-8"/>
<title>__TITLE__</title>
<style>
  __FONT_FACES__
  * { margin: 0; padding: 0; box-sizing: border-box; }
  html, body { width: 100%; height: 100%; overflow: hidden; background: __CLEAR__; }
  #videos { position: fixed; inset: 0; overflow: hidden; }
  #videos video { position: absolute; inset: -3%; width: 106%; height: 106%; object-fit: cover; pointer-events: none; }
  #gl, #ui { position: fixed; inset: 0; width: 100%; height: 100%; display: block; pointer-events: none; }
</style>
</head>
<body>
<div id="videos"></div>
<canvas id="gl"></canvas>
<canvas id="ui"></canvas>
<script>
(() => {
  const scene = __SCENE_JSON__;
  __WE_SHADER_TRANSPILER__
  __MODEL_RENDERER__
  let drawModels = null;
  const glCanvas = document.getElementById('gl');
  const uiCanvas = document.getElementById('ui');
  const uiCtx = uiCanvas.getContext('2d');
  const videoHost = document.getElementById('videos');

  let cw = window.innerWidth || 1920, ch = window.innerHeight || 1080, dpr = 1;
  function resize() {
    dpr = Math.min(window.devicePixelRatio || 1, 2);
    cw = window.innerWidth || 1920;
    ch = window.innerHeight || 1080;
    glCanvas.width = Math.round(cw * dpr);
    glCanvas.height = Math.round(ch * dpr);
    uiCanvas.width = Math.round(cw * dpr);
    uiCanvas.height = Math.round(ch * dpr);
  }
  window.addEventListener('resize', resize);
  resize();

  // ---- Audio-Reaktivität aus FancyEngine WASAPI Loopback ----
  let audioBass = 0, audioMid = 0, audioHigh = 0;
  let audioSpectrum128 = new Float32Array(128);
  const audioBufferSubs = [];
  if (window.wallpaperRegisterAudioListener) {
    window.wallpaperRegisterAudioListener(arr => {
      if (!arr || arr.length < 16) return;
      for (let i = 0; i < Math.min(128, arr.length); i++) audioSpectrum128[i] = arr[i] || 0;
      let b = 0, m = 0, hi = 0;
      for (let i = 0; i < 8; i++) b += (arr[i] || 0);
      for (let i = 8; i < 28; i++) m += (arr[i] || 0);
      for (let i = 28; i < 56; i++) hi += (arr[i] || 0);
      audioBass = audioBass * 0.72 + Math.min(1, b / 4) * 0.28;
      audioMid = audioMid * 0.72 + Math.min(1, m / 12) * 0.28;
      audioHigh = audioHigh * 0.72 + Math.min(1, hi / 16) * 0.28;
      for (const sub of audioBufferSubs) {
        const res = sub.res, step = Math.max(1, Math.floor(64 / res));
        for (let k = 0; k < res; k++) {
          let l = 0, r = 0;
          for (let j = 0; j < step; j++) { l += audioSpectrum128[k * step + j] || 0; r += audioSpectrum128[64 + k * step + j] || 0; }
          l /= step; r /= step;
          sub.left[k] = l; sub.right[k] = r; sub.average[k] = (l + r) * 0.5;
        }
      }
    });
  }

  // ---- Audio-Playlist-Manager (keine Überlappung innerhalb derselben Playlist, sofortiges Unmute & Resume!) ----
  const soundGroups = (scene.soundGroups || []).map(g => {
    const a = document.createElement('audio');
    a.preload = 'auto';
    a.dataset.feManual = '1';
    a.dataset.baseVolume = String(g.volume ?? 0.85);
    document.body.appendChild(a);
    const state = {
      spec: g,
      el: a,
      idx: g.mode === 'random' && g.tracks.length > 1 ? Math.floor(Math.random() * g.tracks.length) : 0,
      timer: null,
      started: false
    };
    function applyVol() {
      const m = !!window.__feMuted;
      const v = Math.max(0, Math.min(1, Number(window.__feVolume ?? 0.65) * (g.volume ?? 0.85)));
      a.muted = m;
      a.volume = v;
    }
    function playCurrent() {
      if (!g.tracks || g.tracks.length === 0) return;
      clearTimeout(state.timer);
      const src = g.tracks[state.idx % g.tracks.length];
      if (!a.getAttribute('src') || a.getAttribute('src') !== src) a.src = src;
      else a.currentTime = 0;
      a.loop = (g.tracks.length === 1 && g.mode !== 'single' && !(g.maxTime > 0));
      applyVol();
      state.started = true;
      if (!a.muted) a.play().catch(() => {});
    }
    const ctrl = {
      state, applyVol, playCurrent,
      play() { playCurrent(); },
      pause() { clearTimeout(state.timer); try { a.pause(); } catch {} },
      stop() { clearTimeout(state.timer); try { a.pause(); a.currentTime = 0; } catch {} },
      isPlaying() { return !a.paused && !a.ended; },
      get volume() { return g.volume ?? 0.85; },
      set volume(v) { g.volume = Math.max(0, Math.min(1, Number(v) || 0)); applyVol(); }
    };
    a.addEventListener('ended', () => {
      if (g.mode === 'single') return;
      if (g.tracks.length > 1) {
        if (g.mode === 'random') {
          let next = Math.floor(Math.random() * g.tracks.length);
          if (next === state.idx) next = (next + 1) % g.tracks.length;
          state.idx = next;
        } else {
          state.idx = (state.idx + 1) % g.tracks.length;
        }
      }
      const wait = (g.minTime || 0) + Math.random() * Math.max(0, (g.maxTime || 0) - (g.minTime || 0));
      if (wait > 0.05) state.timer = setTimeout(playCurrent, wait * 1000);
      else playCurrent();
    });
    if (g.startSilent && g.maxTime > 0) {
      const wait = (g.minTime || 0) + Math.random() * Math.max(0, g.maxTime - (g.minTime || 0));
      state.timer = setTimeout(playCurrent, wait * 1000);
    } else if (!g.startSilent) {
      playCurrent();
    }
    return ctrl;
  });

  function syncAllMediaAudio() {
    for (const sg of soundGroups) {
      sg.applyVol();
      if (!window.__feMuted && sg.state.started && sg.state.el.paused && !sg.state.el.ended) {
        sg.playCurrent();
      }
    }
    for (const l of runtimeLayers) {
      const v = l.domVideo || l.video;
      if (!v) continue;
      v.muted = !!window.__feMuted;
      v.volume = Math.max(0, Math.min(1, Number(window.__feVolume ?? 0.65)));
      if (v.paused) v.play().catch(() => { v.muted = true; v.play().catch(() => {}); });
    }
  }
  window.__feOnVolumeChange = syncAllMediaAudio;
  window.__feOnResume = syncAllMediaAudio;

  // ---- Wallpaper Engine SceneScript Runtime (Uhren, Datum, Audio-Skripte, dynamische Eigenschaften) ----
  class Vec2 {
    constructor(x = 0, y = 0) {
      if (typeof x === 'string') { const p = x.trim().split(/\s+/); this.x = +p[0] || 0; this.y = +p[1] || 0; }
      else if (x && typeof x === 'object') { this.x = +x.x || 0; this.y = +x.y || 0; }
      else { this.x = +x || 0; this.y = +y || 0; }
    }
    copy() { return new Vec2(this.x, this.y); }
    add(o) { return typeof o === 'number' ? new Vec2(this.x + o, this.y + o) : new Vec2(this.x + (o.x || 0), this.y + (o.y || 0)); }
    subtract(o) { return typeof o === 'number' ? new Vec2(this.x - o, this.y - o) : new Vec2(this.x - (o.x || 0), this.y - (o.y || 0)); }
    multiply(o) { return typeof o === 'number' ? new Vec2(this.x * o, this.y * o) : new Vec2(this.x * (o.x || 0), this.y * (o.y || 0)); }
    divide(o) { return typeof o === 'number' ? new Vec2(this.x / (o || 1), this.y / (o || 1)) : new Vec2(this.x / (o.x || 1), this.y / (o.y || 1)); }
    dot(o) { return this.x * (o.x || 0) + this.y * (o.y || 0); }
    distance(o) { return Math.hypot(this.x - (o.x || 0), this.y - (o.y || 0)); }
    mix(o, t) { return new Vec2(this.x + ((o.x || 0) - this.x) * t, this.y + ((o.y || 0) - this.y) * t); }
    lerp(o, t) { return this.mix(o, t); }
    rotate(rad) { const c = Math.cos(rad), s = Math.sin(rad); return new Vec2(this.x * c - this.y * s, this.x * s + this.y * c); }
    length() { return Math.hypot(this.x, this.y); }
    normalize() { const l = this.length() || 1; return new Vec2(this.x / l, this.y / l); }
    equals(o) { return !!o && Math.abs(this.x - (+o.x || 0)) < 1e-5 && Math.abs(this.y - (+o.y || 0)) < 1e-5; }
    toString() { return `${this.x} ${this.y}`; }
  }
  class Vec3 {
    constructor(x = 0, y = 0, z = 0) {
      if (typeof x === 'string') { const p = x.trim().split(/\s+/); this.x = +p[0] || 0; this.y = +p[1] || 0; this.z = +p[2] || 0; }
      else if (x && typeof x === 'object') { this.x = +x.x || 0; this.y = +x.y || 0; this.z = +x.z || 0; }
      else { this.x = +x || 0; this.y = +y || 0; this.z = +z || 0; }
    }
    copy() { return new Vec3(this.x, this.y, this.z); }
    add(o) { return typeof o === 'number' ? new Vec3(this.x + o, this.y + o, this.z + o) : new Vec3(this.x + (o.x || 0), this.y + (o.y || 0), this.z + (o.z || 0)); }
    subtract(o) { return typeof o === 'number' ? new Vec3(this.x - o, this.y - o, this.z - o) : new Vec3(this.x - (o.x || 0), this.y - (o.y || 0), this.z - (o.z || 0)); }
    multiply(o) { return typeof o === 'number' ? new Vec3(this.x * o, this.y * o, this.z * o) : new Vec3(this.x * (o.x || 0), this.y * (o.y || 0), this.z * (o.z || 0)); }
    divide(o) { return typeof o === 'number' ? new Vec3(this.x / (o || 1), this.y / (o || 1), this.z / (o || 1)) : new Vec3(this.x / (o.x || 1), this.y / (o.y || 1), this.z / (o.z || 1)); }
    dot(o) { return this.x * (o.x || 0) + this.y * (o.y || 0) + this.z * (o.z || 0); }
    cross(o) { return new Vec3(this.y * (o.z || 0) - this.z * (o.y || 0), this.z * (o.x || 0) - this.x * (o.z || 0), this.x * (o.y || 0) - this.y * (o.x || 0)); }
    distance(o) { return Math.hypot(this.x - (o.x || 0), this.y - (o.y || 0), this.z - (o.z || 0)); }
    mix(o, t) { return new Vec3(this.x + ((o.x || 0) - this.x) * t, this.y + ((o.y || 0) - this.y) * t, this.z + ((o.z || 0) - this.z) * t); }
    lerp(o, t) { return this.mix(o, t); }
    length() { return Math.hypot(this.x, this.y, this.z); }
    normalize() { const l = this.length() || 1; return new Vec3(this.x / l, this.y / l, this.z / l); }
    equals(o) { return !!o && Math.abs(this.x - (+o.x || 0)) < 1e-5 && Math.abs(this.y - (+o.y || 0)) < 1e-5 && Math.abs(this.z - (+o.z || 0)) < 1e-5; }
    toString() { return `${this.x} ${this.y} ${this.z}`; }
  }
  class Vec4 {
    constructor(x = 0, y = 0, z = 0, w = 1) {
      if (typeof x === 'string') { const p = x.trim().split(/\s+/); this.x = +p[0]||0; this.y = +p[1]||0; this.z = +p[2]||0; this.w = p[3]!=null?+p[3]:1; }
      else if (x && typeof x === 'object') { this.x = +x.x||0; this.y = +x.y||0; this.z = +x.z||0; this.w = x.w!=null?+x.w:1; }
      else { this.x = +x||0; this.y = +y||0; this.z = +z||0; this.w = +w; }
    }
    copy() { return new Vec4(this.x, this.y, this.z, this.w); }
    toString() { return `${this.x} ${this.y} ${this.z} ${this.w}`; }
  }
  const WEMath = {
    deg2rad: Math.PI / 180,
    rad2deg: 180 / Math.PI,
    mix: (a, b, t) => a + (b - a) * t,
    clamp: (v, lo, hi) => Math.max(lo, Math.min(hi, v)),
    smoothStep: (e0, e1, x) => { const t = Math.max(0, Math.min(1, (x - e0) / ((e1 - e0) || 1))); return t * t * (3 - 2 * t); },
    fract: x => x - Math.floor(x)
  };
  const WEColor = {
    rgb2hsv: c => {
      const r = c.x ?? c.r ?? 0, g = c.y ?? c.g ?? 0, b = c.z ?? c.b ?? 0;
      const max = Math.max(r, g, b), min = Math.min(r, g, b), d = max - min;
      let h = 0;
      if (d > 1e-6) {
        if (max === r) h = ((g - b) / d + (g < b ? 6 : 0)) / 6;
        else if (max === g) h = ((b - r) / d + 2) / 6;
        else h = ((r - g) / d + 4) / 6;
      }
      return new Vec3(h, max > 1e-6 ? d / max : 0, max);
    },
    hsv2rgb: c => {
      const h = (c.x ?? 0) * 6, s = c.y ?? 0, v = c.z ?? 0;
      const i = Math.floor(h), f = h - i, p = v * (1 - s), q = v * (1 - f * s), t = v * (1 - (1 - f) * s);
      const m = ((i % 6) + 6) % 6;
      const rgb = [[v,t,p],[q,v,p],[p,v,t],[p,q,v],[t,p,v],[v,p,q]][m];
      return new Vec3(rgb[0], rgb[1], rgb[2]);
    },
    normalizeColor: (r, g, b) => new Vec3(r / 255, g / 255, b / 255)
  };
  const scriptShared = {};
  const allCompiledScripts = [];
  const scriptUserProps = Object.assign({}, scene.userProps || {});
  const scriptStorage = {
    get(k, def) { try { const v = localStorage.getItem('fe_sc_' + k); return v != null ? JSON.parse(v) : def; } catch { return def; } },
    set(k, v) { try { localStorage.setItem('fe_sc_' + k, JSON.stringify(v)); } catch {} },
    delete(k) { try { localStorage.removeItem('fe_sc_' + k); } catch {} }
  };
  const scriptEngine = {
    frametime: 0.016,
    runtime: 0,
    timeOfDay: 0,
    canvasSize: new Vec2(scene.orthoW || 1920, scene.orthoH || 1080),
    screenResolution: new Vec2(window.innerWidth || 1920, window.innerHeight || 1080),
    userProperties: scriptUserProps,
    AUDIO_RESOLUTION_16: 16,
    AUDIO_RESOLUTION_32: 32,
    AUDIO_RESOLUTION_64: 64,
    registerAudioBuffers(res) {
      const r = res === 64 ? 64 : (res === 32 ? 32 : 16);
      const buf = { res: r, left: new Float32Array(r), right: new Float32Array(r), average: new Float32Array(r) };
      audioBufferSubs.push(buf);
      return buf;
    },
    setTimeout: (cb, ms) => window.setTimeout(cb, ms),
    setInterval: (cb, ms) => window.setInterval(cb, ms),
    clearTimeout: id => window.clearTimeout(id),
    clearInterval: id => window.clearInterval(id),
    isWallpaper: () => true,
    isRunningInEditor: () => false
  };
  const scriptInput = { cursorScreenPosition: new Vec2(0.5, 0.5), cursorWorldPosition: new Vec3(960, 540, 0), cursorLeftDown: false };
  const nodeNameMap = new Map();
  const nodeIdLayerMap = new Map();
  const scriptScene = {
    getLayer: nameOrId => {
      if (typeof nameOrId === 'number') return nodeIdLayerMap.get(nameOrId) || null;
      const n = nodeNameMap.get(nameOrId);
      return n ? (n._layerObj || n) : null;
    },
    enumerateLayers: () => Array.from(nodeIdLayerMap.values()),
    getLayerCount: () => nodeIdLayerMap.size,
    get bloom() { return !!scene.bloom; },
    set bloom(v) { scene.bloom = !!v; },
    get bloomstrength() { return scene.bloomStrength ?? 1.5; },
    set bloomstrength(v) { scene.bloomStrength = Number(v) || 0; },
    get bloomthreshold() { return scene.bloomThreshold ?? 0.65; },
    set bloomthreshold(v) { scene.bloomThreshold = Number(v) || 0; },
    get clearcolor() { return scene.clearColor || '#000000'; },
    set clearcolor(v) { if (typeof v === 'string') scene.clearColor = v; }
  };
  function createScriptProperties() {
    const props = {};
    const builder = {
      addCheckbox: (o, _l, v) => {
        const cfg = (typeof o === 'object' && o) ? o : { name: o, value: v };
        if (cfg.name) props[cfg.name] = Boolean(cfg.name in scriptUserProps ? scriptUserProps[cfg.name] : (cfg.value ?? false));
        return builder;
      },
      addSlider: (o, _l, v) => {
        const cfg = (typeof o === 'object' && o) ? o : { name: o, value: v };
        if (cfg.name) props[cfg.name] = Number(cfg.name in scriptUserProps ? scriptUserProps[cfg.name] : (cfg.value ?? cfg.min ?? 0));
        return builder;
      },
      addText: (o, _l, v) => {
        const cfg = (typeof o === 'object' && o) ? o : { name: o, value: v };
        if (cfg.name) props[cfg.name] = String(cfg.name in scriptUserProps ? scriptUserProps[cfg.name] : (cfg.value ?? ''));
        return builder;
      },
      addCombo: (o, _l, v) => {
        const cfg = (typeof o === 'object' && o) ? o : { name: o, value: v };
        if (cfg.name) {
          let val = cfg.name in scriptUserProps ? scriptUserProps[cfg.name] : cfg.value;
          if (val === undefined && Array.isArray(cfg.options) && cfg.options.length) val = cfg.options[0].value ?? cfg.options[0];
          props[cfg.name] = val ?? 0;
        }
        return builder;
      },
      addColor: (o, _l, v) => {
        const cfg = (typeof o === 'object' && o) ? o : { name: o, value: v };
        if (cfg.name) {
          const raw = cfg.name in scriptUserProps ? scriptUserProps[cfg.name] : (cfg.value ?? new Vec3(1, 1, 1));
          if (typeof raw === 'string') {
            const parts = raw.trim().split(/[ ,]+/).map(Number);
            props[cfg.name] = (parts.length >= 3 && parts.every(Number.isFinite))
              ? new Vec3(parts[0], parts[1], parts[2])
              : new Vec3(...parseHexRgb(raw));
          } else {
            props[cfg.name] = raw;
          }
        }
        return builder;
      },
      addFile: (o, _l, v) => {
        const cfg = (typeof o === 'object' && o) ? o : { name: o, value: v };
        if (cfg.name) props[cfg.name] = cfg.name in scriptUserProps ? scriptUserProps[cfg.name] : (cfg.value ?? '');
        return builder;
      },
      finish: () => props
    };
    return builder;
  }
  function compileSceneScript(src, layerObj) {
    if (!src || typeof src !== 'string') return null;
    try {
      const cleaned = src
        .replace(/^\s*['"]use strict['"];?/gm, '')
        .replace(/^\s*import\s+[\s\S]*?\s+from\s+['"][^'"]+['"];?/gm, '')
        .replace(/^\s*import\s+['"][^'"]+['"];?/gm, '')
        .replace(/\bexport\s+(async\s+)?function\b/g, '$1function')
        .replace(/\bexport\s+(let|var|const|class)\b/g, '$1')
        .replace(/\bexport\s+default\b/g, '');
      const fn = new Function('engine', 'input', 'thisLayer', 'thisScene', 'thisObject', 'shared', 'storage', 'localStorage', 'Vec2', 'Vec3', 'Vec4', 'WEColor', 'WEMath', 'createScriptProperties',
        `${cleaned}\nreturn {
          init: typeof init === 'function' ? init : null,
          update: typeof update === 'function' ? update : null,
          cursorEnter: typeof cursorEnter === 'function' ? cursorEnter : null,
          cursorLeave: typeof cursorLeave === 'function' ? cursorLeave : null,
          cursorMove: typeof cursorMove === 'function' ? cursorMove : null,
          cursorDown: typeof cursorDown === 'function' ? cursorDown : null,
          cursorUp: typeof cursorUp === 'function' ? cursorUp : null,
          cursorClick: typeof cursorClick === 'function' ? cursorClick : null,
          applyUserProperties: typeof applyUserProperties === 'function' ? applyUserProperties : null,
          mediaStatusChanged: typeof mediaStatusChanged === 'function' ? mediaStatusChanged : null,
          mediaPropertiesChanged: typeof mediaPropertiesChanged === 'function' ? mediaPropertiesChanged : null,
          mediaPlaybackChanged: typeof mediaPlaybackChanged === 'function' ? mediaPlaybackChanged : null,
          mediaTimelineChanged: typeof mediaTimelineChanged === 'function' ? mediaTimelineChanged : null,
          mediaThumbnailChanged: typeof mediaThumbnailChanged === 'function' ? mediaThumbnailChanged : null
        };`);
      const inst = fn(scriptEngine, scriptInput, layerObj, scriptScene, layerObj, scriptShared, scriptStorage, scriptStorage, Vec2, Vec3, Vec4, WEColor, WEMath, createScriptProperties);
      if (!inst) return null;
      const hasAny = Object.values(inst).some(v => typeof v === 'function');
      if (!hasAny) return null;
      const sc = Object.assign({ layerObj, inited: false, dead: false }, inst);
      allCompiledScripts.push(sc);
      return sc;
    } catch (e) {
      if (window.__feReportParity) window.__feReportParity('SCRIPT', 'ERROR', 'SCENESCRIPT_COMPILE_ERROR', 'SceneScript konnte nicht kompiliert werden.', e && e.message ? e.message : String(e), layerObj && layerObj.name ? layerObj.name : null);
      return null;
    }
  }
  function runSceneScript(sc, val) {
    if (!sc || sc.dead) return val;
    try {
      if (!sc.inited) { sc.inited = true; if (sc.init) { const iv = sc.init(val); if (iv !== undefined) val = iv; } }
      if (sc.update) { const uv = sc.update(val); if (uv !== undefined) val = uv; }
      return val;
    } catch (e) {
      sc.dead = true;
      if (window.__feReportParity) window.__feReportParity('SCRIPT', 'ERROR', 'SCENESCRIPT_RUNTIME_ERROR', 'SceneScript zur Laufzeit abgestürzt (deaktiviert).', e && e.message ? e.message : String(e), sc.layerObj && sc.layerObj.name ? sc.layerObj.name : null);
      return val;
    }
  }
  function broadcastScriptEvent(hook, payload) {
    for (const sc of allCompiledScripts) {
      if (sc.dead || !sc[hook]) continue;
      try { sc[hook](payload); } catch (e) {
        if (window.__feReportParity) window.__feReportParity('SCRIPT', 'WARN', 'SCENESCRIPT_HOOK_ERROR', 'SceneScript-Hook "' + hook + '" fehlgeschlagen.', e && e.message ? e.message : String(e), sc.layerObj && sc.layerObj.name ? sc.layerObj.name : null);
      }
    }
  }
  // Wire live WE property & media events into SceneScript!
  window.wallpaperPropertyListener = {
    applyUserProperties(props) {
      if (!props) return;
      const flat = {};
      for (const [k, v] of Object.entries(props)) {
        const val = (v && typeof v === 'object' && 'value' in v) ? v.value : v;
        scriptUserProps[k] = val;
        flat[k] = val;
      }
      broadcastScriptEvent('applyUserProperties', flat);
    },
    applyGeneralProperties() {}
  };
  if (window.wallpaperRegisterMediaStatusListener) window.wallpaperRegisterMediaStatusListener(e => broadcastScriptEvent('mediaStatusChanged', e));
  if (window.wallpaperRegisterMediaPropertiesListener) window.wallpaperRegisterMediaPropertiesListener(e => broadcastScriptEvent('mediaPropertiesChanged', e));
  if (window.wallpaperRegisterMediaPlaybackListener) window.wallpaperRegisterMediaPlaybackListener(e => broadcastScriptEvent('mediaPlaybackChanged', e));
  if (window.wallpaperRegisterMediaTimelineListener) window.wallpaperRegisterMediaTimelineListener(e => broadcastScriptEvent('mediaTimelineChanged', e));
  if (window.wallpaperRegisterMediaThumbnailListener) window.wallpaperRegisterMediaThumbnailListener(e => broadcastScriptEvent('mediaThumbnailChanged', e));

  // ---- Keyframe-Timeline-Auswertung (exakte 2D kubische Bezier-Kurve mit Newton-Raphson für fx/bx!) ----
  function evalChannel(keys, frame) {
    if (!keys || keys.length === 0) return null;
    if (frame <= keys[0].f) return keys[0].v;
    const last = keys[keys.length - 1];
    if (frame >= last.f) return last.v;
    let lo = 0, hi = keys.length - 1;
    while (lo + 1 < hi) {
      const mid = (lo + hi) >> 1;
      if (keys[mid].f <= frame) lo = mid; else hi = mid;
    }
    const k0 = keys[lo], k1 = keys[hi];
    const span = Math.max(0.0001, k1.f - k0.f);
    let u = (frame - k0.f) / span;
    if (k0.fx === 0 && k0.fy === 0 && k1.bx === 0 && k1.by === 0) {
      return k0.v + (k1.v - k0.v) * u;
    }
    const x0 = k0.f, x1 = k0.f + k0.fx, x2 = k1.f + k1.bx, x3 = k1.f;
    for (let it = 0; it < 5; it++) {
      const omt = 1 - u;
      const bx = omt * omt * omt * x0 + 3 * omt * omt * u * x1 + 3 * omt * u * u * x2 + u * u * u * x3;
      const dx = 3 * omt * omt * (x1 - x0) + 6 * omt * u * (x2 - x1) + 3 * u * u * (x3 - x2);
      if (Math.abs(dx) < 1e-6) break;
      u = Math.max(0, Math.min(1, u - (bx - frame) / dx));
    }
    const p0 = k0.v, p1 = k0.v + k0.fy, p2 = k1.v + k1.by, p3 = k1.v;
    const omt = 1 - u;
    return omt * omt * omt * p0 + 3 * omt * omt * u * p1 + 3 * omt * u * u * p2 + u * u * u * p3;
  }

  function evalTrack(track, tSec, def0, def1, def2) {
    if (!track) return [def0, def1, def2];
    const fps = track.fps || 30;
    const len = Math.max(1, track.length || 30);
    let f = tSec * fps;
    if (track.mode === 'single') {
      f = Math.min(len, f);
    } else if (track.mode === 'mirror') {
      const cyc = f % (len * 2);
      f = cyc <= len ? cyc : (len * 2 - cyc);
    } else {
      f = f % len;
    }
    const v0 = track.c0 ? evalChannel(track.c0, f) : null;
    const v1 = track.c1 ? evalChannel(track.c1, f) : null;
    const v2 = track.c2 ? evalChannel(track.c2, f) : null;
    return [v0 ?? def0, v1 ?? def1, v2 ?? def2];
  }

  function parseHexRgb(hex) {
    if (!hex || hex.length < 7) return [1, 1, 1];
    return [
      parseInt(hex.slice(1, 3), 16) / 255,
      parseInt(hex.slice(3, 5), 16) / 255,
      parseInt(hex.slice(5, 7), 16) / 255
    ];
  }

  // ---- Hierarchie-Knoten (Parent-Child-Transformationen 2D & 3D + SceneScript + Sound-Layer) ----
  const nodeMap = new Map();
  const soundById = new Map();
  for (const sg of soundGroups) {
    if (sg.state?.spec?.id != null) soundById.set(sg.state.spec.id, sg);
  }
  for (const n of (scene.nodes || [])) {
    const sg = soundById.get(n.id);
    const lo = {
      id: n.id,
      name: n.name || '',
      origin: new Vec3(n.x, n.y, n.z || 0),
      scale: new Vec3(n.scaleX, n.scaleY, n.scaleZ ?? 1),
      angles: new Vec3(n.angleX || 0, n.angleY || 0, n.angleRad || 0),
      alpha: n.alpha,
      visible: n.visible,
      color: n.color ? new Vec3(...parseHexRgb(n.color)) : new Vec3(1, 1, 1),
      size: new Vec2(0, 0),
      getParent: () => n.parentId != null ? (nodeIdLayerMap.get(n.parentId) || null) : null,
      getChildren: () => Array.from(nodeMap.values()).filter(c => c.parentId === n.id).map(c => c._layerObj),
      play: () => sg && sg.play(),
      pause: () => sg && sg.pause(),
      stop: () => sg && sg.stop(),
      isPlaying: () => sg ? sg.isPlaying() : false,
      get volume() { return sg ? sg.volume : 1; },
      set volume(v) { if (sg) sg.volume = v; }
    };
    n._layerObj = lo;
    n._baseOrigin = new Vec3(n.x, n.y, n.z || 0);
    n._baseScale = new Vec3(n.scaleX, n.scaleY, n.scaleZ ?? 1);
    n._baseAngles = new Vec3(n.angleX || 0, n.angleY || 0, n.angleRad || 0);
    n._baseAlpha = n.alpha;
    n._baseVisible = n.visible;
    n._originSc = compileSceneScript(n.originScript, lo);
    n._scaleSc = compileSceneScript(n.scaleScript, lo);
    n._angleSc = compileSceneScript(n.angleScript, lo);
    n._alphaSc = compileSceneScript(n.alphaScript, lo);
    n._colorSc = compileSceneScript(n.colorScript, lo);
    n._visSc = compileSceneScript(n.visibleScript, lo);
    nodeMap.set(n.id, n);
    nodeIdLayerMap.set(n.id, lo);
    if (n.name) nodeNameMap.set(n.name, n);
  }
  const worldCache = new Map();

  function getWorldTransform(nodeId, tSec, depth) {
    if (nodeId == null) return { x: 0, y: 0, z: 0, sx: 1, sy: 1, sz: 1, ax: 0, ay: 0, ang: 0, alpha: 1, vis: true };
    const cached = worldCache.get(nodeId);
    if (cached) return cached;
    if ((depth || 0) > 32) return { x: 0, y: 0, z: 0, sx: 1, sy: 1, sz: 1, ax: 0, ay: 0, ang: 0, alpha: 1, vis: true };
    const n = nodeMap.get(nodeId);
    if (!n) return { x: 0, y: 0, z: 0, sx: 1, sy: 1, sz: 1, ax: 0, ay: 0, ang: 0, alpha: 1, vis: true };

    const lo = n._layerObj;
    const vecDiff = (v, b) => !!v && typeof v === 'object' &&
      (Math.abs((+v.x || 0) - b.x) > 1e-5 || Math.abs((+v.y || 0) - b.y) > 1e-5 || Math.abs((+v.z || 0) - b.z) > 1e-5);
    const originChanged = vecDiff(lo.origin, n._baseOrigin);
    const scaleChanged = vecDiff(lo.scale, n._baseScale);
    const angChanged = vecDiff(lo.angles, n._baseAngles);
    const numOr = (v, fb) => { const n = +v; return Number.isFinite(n) ? n : fb; };
    const baseOx = originChanged ? numOr(lo.origin.x, 0) : n.x;
    const baseOy = originChanged ? numOr(lo.origin.y, 0) : n.y;
    const baseOz = originChanged ? numOr(lo.origin.z, 0) : (n.z || 0);
    const baseSx = scaleChanged ? numOr(lo.scale.x, 1) : n.scaleX;
    const baseSy = scaleChanged ? numOr(lo.scale.y, 1) : n.scaleY;
    const baseSz = scaleChanged ? numOr(lo.scale.z, 1) : (n.scaleZ ?? 1);
    const baseAx = angChanged ? numOr(lo.angles.x, 0) : (n.angleX || 0);
    const baseAy = angChanged ? numOr(lo.angles.y, 0) : (n.angleY || 0);
    const baseAng = angChanged ? numOr(lo.angles.z, 0) : (n.angleRad || 0);
    const baseAl = lo.alpha !== n._baseAlpha ? Math.max(0, Math.min(1, numOr(lo.alpha, 0))) : n.alpha;
    const baseVis = lo.visible !== n._baseVisible ? !!lo.visible : n.visible;

    let [lx, ly, lz] = evalTrack(n.originAnim, tSec, baseOx, baseOy, baseOz);
    let [lsx, lsy, lsz] = evalTrack(n.scaleAnim, tSec, baseSx, baseSy, baseSz);
    let [lax, lay, lang] = evalTrack(n.angleAnim, tSec, baseAx, baseAy, baseAng);
    let [la] = evalTrack(n.alphaAnim, tSec, baseAl, 1, 1);
    let lvis = baseVis;

    if (n._originSc) { const r = runSceneScript(n._originSc, new Vec3(lx, ly, lz)); if (r && typeof r === 'object') { lx = numOr(r.x, 0); ly = numOr(r.y, 0); lz = numOr(r.z, 0); } }
    if (n._scaleSc) { const r = runSceneScript(n._scaleSc, new Vec3(lsx, lsy, lsz)); if (r && typeof r === 'object') { lsx = numOr(r.x, 1); lsy = numOr(r.y, 1); lsz = numOr(r.z, 1); } }
    if (n._angleSc) { const r = runSceneScript(n._angleSc, new Vec3(lax, lay, lang)); if (r && typeof r === 'object') { lax = numOr(r.x, 0); lay = numOr(r.y, 0); lang = numOr(r.z, 0); } else if (typeof r === 'number' && Number.isFinite(r)) lang = r; }
    if (n._alphaSc) { const r = runSceneScript(n._alphaSc, la); if (typeof r === 'number' && isFinite(r)) la = Math.max(0, Math.min(1, r)); }
    if (n._colorSc) { const r = runSceneScript(n._colorSc, lo.color); if (r && typeof r === 'object') lo.color = new Vec3(+r.x || 0, +r.y || 0, +r.z || 0); }
    if (n._visSc) { const r = runSceneScript(n._visSc, lvis); lvis = !!r; }

    if (lo.origin instanceof Vec3) { lo.origin.x = lx; lo.origin.y = ly; lo.origin.z = lz; } else lo.origin = new Vec3(lx, ly, lz);
    n._baseOrigin.x = lx; n._baseOrigin.y = ly; n._baseOrigin.z = lz;
    if (lo.scale instanceof Vec3) { lo.scale.x = lsx; lo.scale.y = lsy; lo.scale.z = lsz; } else lo.scale = new Vec3(lsx, lsy, lsz);
    n._baseScale.x = lsx; n._baseScale.y = lsy; n._baseScale.z = lsz;
    if (lo.angles instanceof Vec3) { lo.angles.x = lax; lo.angles.y = lay; lo.angles.z = lang; } else lo.angles = new Vec3(lax, lay, lang);
    n._baseAngles.x = lax; n._baseAngles.y = lay; n._baseAngles.z = lang;
    lo.alpha = la; n._baseAlpha = la;
    lo.visible = lvis; n._baseVisible = lvis;

    let res;
    if (n.parentId != null && n.parentId !== nodeId && nodeMap.has(n.parentId)) {
      const p = getWorldTransform(n.parentId, tSec, (depth || 0) + 1);
      const ca = Math.cos(p.ang), sa = Math.sin(p.ang);
      const rx = lx * p.sx, ry = ly * p.sy;
      res = {
        x: p.x + rx * ca - ry * sa,
        y: p.y + rx * sa + ry * ca,
        z: p.z + lz * p.sz,
        sx: p.sx * lsx,
        sy: p.sy * lsy,
        sz: p.sz * lsz,
        ax: p.ax + lax,
        ay: p.ay + lay,
        ang: p.ang + lang,
        alpha: p.alpha * la,
        vis: p.vis && lvis
      };
    } else {
      res = { x: lx, y: ly, z: lz, sx: lsx, sy: lsy, sz: lsz, ax: lax, ay: lay, ang: lang, alpha: la, vis: lvis };
    }
    worldCache.set(nodeId, res);
    return res;
  }

  function getNodeTransform3D(nodeId, tSec) {
    if (!nodeMap.has(nodeId)) return null;
    const w = getWorldTransform(nodeId, tSec);
    return { origin: [w.x, w.y, w.z], scale: [w.sx, w.sy, w.sz], angles: [w.ax, w.ay, w.ang], alpha: w.alpha, vis: w.vis };
  }
  try { if (scene.meshes && scene.meshes.length) drawModels = renderModels(scene, getNodeTransform3D); } catch (error) {
    console.warn(error);
    if (window.__feReportParity) window.__feReportParity('MODEL_3D', 'ERROR', 'MODEL_INIT_ERROR', '3D-Modell-Renderer konnte nicht initialisiert werden.', error && error.message ? error.message : String(error));
  }

  // ---- 1:1 Wallpaper Engine Puppet (.mdl) Skelett-Animator & Matrix-Mathematik ----
  function mat4Mul(a, b, out) {
    const r = out || new Float32Array(16);
    for (let c = 0; c < 4; c++) {
      const b0 = b[c * 4], b1 = b[c * 4 + 1], b2 = b[c * 4 + 2], b3 = b[c * 4 + 3];
      r[c * 4]     = a[0] * b0 + a[4] * b1 + a[8]  * b2 + a[12] * b3;
      r[c * 4 + 1] = a[1] * b0 + a[5] * b1 + a[9]  * b2 + a[13] * b3;
      r[c * 4 + 2] = a[2] * b0 + a[6] * b1 + a[10] * b2 + a[14] * b3;
      r[c * 4 + 3] = a[3] * b0 + a[7] * b1 + a[11] * b2 + a[15] * b3;
    }
    return r;
  }
  function mat4Invert(m) {
    const inv = new Float32Array(16);
    inv[0]  =  m[5]*m[10]*m[15] - m[5]*m[11]*m[14] - m[9]*m[6]*m[15] + m[9]*m[7]*m[14] + m[13]*m[6]*m[11] - m[13]*m[7]*m[10];
    inv[4]  = -m[4]*m[10]*m[15] + m[4]*m[11]*m[14] + m[8]*m[6]*m[15] - m[8]*m[7]*m[14] - m[12]*m[6]*m[11] + m[12]*m[7]*m[10];
    inv[8]  =  m[4]*m[9]*m[15]  - m[4]*m[11]*m[13] - m[8]*m[5]*m[15] + m[8]*m[7]*m[13] + m[12]*m[5]*m[11] - m[12]*m[7]*m[9];
    inv[12] = -m[4]*m[9]*m[14]  + m[4]*m[10]*m[13] + m[8]*m[5]*m[14] - m[8]*m[6]*m[13] - m[12]*m[5]*m[10] + m[12]*m[6]*m[9];
    inv[1]  = -m[1]*m[10]*m[15] + m[1]*m[11]*m[14] + m[9]*m[2]*m[15] - m[9]*m[3]*m[14] - m[13]*m[2]*m[11] + m[13]*m[3]*m[10];
    inv[5]  =  m[0]*m[10]*m[15] - m[0]*m[11]*m[14] - m[8]*m[2]*m[15] + m[8]*m[3]*m[14] + m[12]*m[2]*m[11] - m[12]*m[3]*m[10];
    inv[9]  = -m[0]*m[9]*m[15]  + m[0]*m[11]*m[13] + m[8]*m[1]*m[15] - m[8]*m[3]*m[13] - m[12]*m[1]*m[11] + m[12]*m[3]*m[9];
    inv[13] =  m[0]*m[9]*m[14]  - m[0]*m[10]*m[13] - m[8]*m[1]*m[14] + m[8]*m[2]*m[13] + m[12]*m[1]*m[10] - m[12]*m[2]*m[9];
    inv[2]  =  m[1]*m[6]*m[15]  - m[1]*m[7]*m[14]  - m[5]*m[2]*m[15] + m[5]*m[3]*m[14] + m[13]*m[2]*m[7]  - m[13]*m[3]*m[6];
    inv[6]  = -m[0]*m[6]*m[15]  + m[0]*m[7]*m[14]  + m[4]*m[2]*m[15] - m[4]*m[3]*m[14] - m[12]*m[2]*m[7]  + m[12]*m[3]*m[6];
    inv[10] =  m[0]*m[5]*m[15]  - m[0]*m[7]*m[13]  - m[4]*m[1]*m[15] + m[4]*m[3]*m[13] + m[12]*m[1]*m[7]  - m[12]*m[3]*m[5];
    inv[14] = -m[0]*m[5]*m[14]  + m[0]*m[6]*m[13]  + m[4]*m[1]*m[14] - m[4]*m[2]*m[13] - m[12]*m[1]*m[6]  + m[12]*m[2]*m[5];
    inv[3]  = -m[1]*m[6]*m[11]  + m[1]*m[7]*m[10]  + m[5]*m[2]*m[11] - m[5]*m[3]*m[10] - m[9]*m[2]*m[7]   + m[9]*m[3]*m[6];
    inv[7]  =  m[0]*m[6]*m[11]  - m[0]*m[7]*m[10]  - m[4]*m[2]*m[11] + m[4]*m[3]*m[10] + m[8]*m[2]*m[7]   - m[8]*m[3]*m[6];
    inv[11] = -m[0]*m[5]*m[11]  + m[0]*m[7]*m[9]   + m[4]*m[1]*m[11] - m[4]*m[3]*m[9]  - m[8]*m[1]*m[7]   + m[8]*m[3]*m[5];
    inv[15] =  m[0]*m[5]*m[10]  - m[0]*m[6]*m[9]   - m[4]*m[1]*m[10] + m[4]*m[2]*m[9]  + m[8]*m[1]*m[6]   - m[8]*m[2]*m[5];
    let det = m[0]*inv[0] + m[1]*inv[4] + m[2]*inv[8] + m[3]*inv[12];
    if (Math.abs(det) < 1e-8) return new Float32Array([1,0,0,0, 0,1,0,0, 0,0,1,0, 0,0,0,1]);
    det = 1 / det;
    for (let i = 0; i < 16; i++) inv[i] *= det;
    return inv;
  }
  function eulerToQuat(ex, ey, ez) {
    const cx = Math.cos(ex * 0.5), sx = Math.sin(ex * 0.5);
    const cy = Math.cos(ey * 0.5), sy = Math.sin(ey * 0.5);
    const cz = Math.cos(ez * 0.5), sz = Math.sin(ez * 0.5);
    return [
      sx * cy * cz - cx * sy * sz,
      cx * sy * cz + sx * cy * sz,
      cx * cy * sz - sx * sy * cz,
      cx * cy * cz + sx * sy * sz
    ];
  }
  function qMul(a, b) {
    return [
      a[3]*b[0] + a[0]*b[3] + a[1]*b[2] - a[2]*b[1],
      a[3]*b[1] - a[0]*b[2] + a[1]*b[3] + a[2]*b[0],
      a[3]*b[2] + a[0]*b[1] - a[1]*b[0] + a[2]*b[3],
      a[3]*b[3] - a[0]*b[0] - a[1]*b[1] - a[2]*b[2]
    ];
  }
  function qConj(q) { return [-q[0], -q[1], -q[2], q[3]]; }
  function qSlerp(a, b, t) {
    let bx = b[0], by = b[1], bz = b[2], bw = b[3];
    let dot = a[0]*bx + a[1]*by + a[2]*bz + a[3]*bw;
    if (dot < 0) { dot = -dot; bx = -bx; by = -by; bz = -bz; bw = -bw; }
    if (dot > 0.9995) {
      const rx = a[0] + (bx - a[0]) * t, ry = a[1] + (by - a[1]) * t, rz = a[2] + (bz - a[2]) * t, rw = a[3] + (bw - a[3]) * t;
      const l = Math.hypot(rx, ry, rz, rw) || 1;
      return [rx/l, ry/l, rz/l, rw/l];
    }
    const th0 = Math.acos(Math.max(-1, Math.min(1, dot)));
    const s0 = Math.sin((1 - t) * th0) / Math.sin(th0);
    const s1 = Math.sin(t * th0) / Math.sin(th0);
    return [a[0]*s0 + bx*s1, a[1]*s0 + by*s1, a[2]*s0 + bz*s1, a[3]*s0 + bw*s1];
  }
  function mat4FromTRS(tx, ty, tz, q, sx, sy, sz) {
    const x = q[0], y = q[1], z = q[2], w = q[3];
    const x2 = x + x, y2 = y + y, z2 = z + z;
    const xx = x * x2, xy = x * y2, xz = x * z2;
    const yy = y * y2, yz = y * z2, zz = z * z2;
    const wx = w * x2, wy = w * y2, wz = w * z2;
    return new Float32Array([
      (1 - (yy + zz)) * sx, (xy + wz) * sx, (xz - wy) * sx, 0,
      (xy - wz) * sy, (1 - (xx + zz)) * sy, (yz + wx) * sy, 0,
      (xz + wy) * sz, (yz - wx) * sz, (1 - (xx + yy)) * sz, 0,
      tx, ty, tz, 1
    ]);
  }
  function initPuppetRuntime(pup) {
    if (!pup || !pup.bones || !pup.bones.length || !pup.pos || !pup.idx) return null;
    const bones = pup.bones;
    const combined = [];
    const invBind = [];
    for (let i = 0; i < bones.length; i++) {
      const bm = new Float32Array(bones[i].mat);
      const p = bones[i].parent;
      combined[i] = (p >= 0 && p < i) ? mat4Mul(combined[p], bm) : bm;
      invBind[i] = mat4Invert(combined[i]);
    }
    const animMap = new Map();
    for (const a of (pup.anims || [])) {
      const qFrames = a.boneFrames.map(bf => {
        const cnt = Math.floor(bf.length / 9);
        const qList = [];
        for (let f = 0; f < cnt; f++) qList.push(eulerToQuat(bf[f*9+3], bf[f*9+4], bf[f*9+5]));
        return qList;
      });
      animMap.set(a.id, { spec: a, qFrames });
    }
    let totalBlend = 0;
    for (const al of (pup.animLayers || [])) if (al.visible) totalBlend += al.blend;
    let remBlend = 1.0;
    const layers = new Array((pup.animLayers || []).length);
    for (let i = layers.length - 1; i >= 0; i--) {
      const al = pup.animLayers[i];
      const anim = animMap.get(al.animId) || null;
      let lb = 0;
      if (anim && al.visible) {
        if (totalBlend > 1.0) { lb = al.blend / totalBlend; remBlend = 0; }
        else { lb = remBlend * al.blend; remBlend = Math.max(0, remBlend * (1 - al.blend)); }
      }
      layers[i] = { al, anim, blend: lb, curTime: 0 };
    }
    const vCount = Math.floor(pup.pos.length / 3);
    const skinnedPos = new Float32Array(vCount * 2);
    let posBuf = null, uvBuf = null, idxBuf = null;
    if (useGl) {
      posBuf = gl.createBuffer();
      gl.bindBuffer(gl.ARRAY_BUFFER, posBuf);
      gl.bufferData(gl.ARRAY_BUFFER, skinnedPos, gl.DYNAMIC_DRAW);
      uvBuf = gl.createBuffer();
      gl.bindBuffer(gl.ARRAY_BUFFER, uvBuf);
      gl.bufferData(gl.ARRAY_BUFFER, new Float32Array(pup.uv), gl.STATIC_DRAW);
      idxBuf = gl.createBuffer();
      gl.bindBuffer(gl.ELEMENT_ARRAY_BUFFER, idxBuf);
      gl.bufferData(gl.ELEMENT_ARRAY_BUFFER, new Uint16Array(pup.idx), gl.STATIC_DRAW);
    }
    return {
      pup, bones, invBind, layers, globalBlend: remBlend, vCount,
      idxCount: pup.idx.length, skinnedPos, posBuf, uvBuf, idxBuf,
      worldMats: bones.map(() => new Float32Array(16)),
      skinMats: bones.map(() => new Float32Array(16)),
      simState: bones.map(() => ({ ang: 0, vel: 0 })),
      lastMx: 0.5, lastMy: 0.5
    };
  }
  function updatePuppetSkin(pr, dt, curMx, curMy, tNow) {
    const identQ = [0, 0, 0, 1];
    const dmx = ((curMx ?? 0.5) - pr.lastMx) / Math.max(0.008, dt);
    const dmy = ((curMy ?? 0.5) - pr.lastMy) / Math.max(0.008, dt);
    pr.lastMx = curMx ?? 0.5; pr.lastMy = curMy ?? 0.5;
    const mouseImpulse = Math.max(-2.5, Math.min(2.5, (dmx + dmy * 0.4) * 0.12));
    for (const l of pr.layers) {
      if (!l.anim) continue;
      const a = l.anim.spec;
      const fps = a.fps || 30, len = Math.max(1, a.length || 1);
      const maxT = len / fps;
      l.curTime += dt * (l.al.rate ?? 1);
      if (a.mode === 'mirror') {
        const cyc = ((l.curTime % (maxT * 2)) + maxT * 2) % (maxT * 2);
        const r = cyc * fps;
        let fa = Math.floor(r) % (len * 2), fb = (fa + 1) % (len * 2);
        const mapF = f => f >= len ? (len - 1) - (f - len) : f;
        l.fa = Math.max(0, Math.min(len - 1, mapF(fa)));
        l.fb = Math.max(0, Math.min(len - 1, mapF(fb)));
        l.ft = r - Math.floor(r);
      } else if (a.mode === 'single') {
        const c = Math.min(maxT - 1e-4, Math.max(0, l.curTime));
        const r = c * fps;
        l.fa = Math.min(len - 1, Math.floor(r));
        l.fb = Math.min(len - 1, l.fa + 1);
        l.ft = r - Math.floor(r);
      } else {
        const c = ((l.curTime % maxT) + maxT) % maxT;
        const r = c * fps;
        l.fa = Math.floor(r) % len;
        l.fb = (l.fa + 1) % len;
        l.ft = r - Math.floor(r);
      }
    }
    const gb = pr.globalBlend;
    for (let i = 0; i < pr.bones.length; i++) {
      const b = pr.bones[i];
      let tx = b.mat[12] * gb, ty = b.mat[13] * gb, tz = b.mat[14] * gb;
      let sx = gb, sy = gb, sz = gb;
      let q = [0, 0, 0, 1];
      for (const l of pr.layers) {
        if (!l.anim || !l.al.visible) continue;
        const bf = l.anim.spec.boneFrames[i];
        const qf = l.anim.qFrames[i];
        if (!bf || !qf || qf.length === 0) continue;
        const maxIdx = qf.length - 1;
        const ia = Math.min(l.fa, maxIdx), ib = Math.min(l.fb, maxIdx);
        const t = l.ft, omt = 1 - t;
        const lb = l.blend, ab = l.al.blend;
        const q0 = qf[0], qa = qf[ia], qb = qf[ib], q0c = qConj(q0);
        const dqa = qMul(qa, q0c), dqb = qMul(qb, q0c);
        const dq = qSlerp(qSlerp(dqa, dqb, t), identQ, 1 - ab);
        const bq = qSlerp(q0, identQ, 1 - lb);
        q = qMul(q, qMul(dq, bq));
        const b0 = 0, a0 = ia * 9, c0 = ib * 9;
        tx += lb * bf[b0]   + ab * ((bf[a0]   - bf[b0])   * omt + (bf[c0]   - bf[b0])   * t);
        ty += lb * bf[b0+1] + ab * ((bf[a0+1] - bf[b0+1]) * omt + (bf[c0+1] - bf[b0+1]) * t);
        tz += lb * bf[b0+2] + ab * ((bf[a0+2] - bf[b0+2]) * omt + (bf[c0+2] - bf[b0+2]) * t);
        sx += lb * bf[b0+6] + ab * ((bf[a0+6] - bf[b0+6]) * omt + (bf[c0+6] - bf[b0+6]) * t);
        sy += lb * bf[b0+7] + ab * ((bf[a0+7] - bf[b0+7]) * omt + (bf[c0+7] - bf[b0+7]) * t);
        sz += lb * bf[b0+8] + ab * ((bf[a0+8] - bf[b0+8]) * omt + (bf[c0+8] - bf[b0+8]) * t);
      }
      let qFinal = qSlerp(q, identQ, gb);
      // Bone Spring Physics (Haare / Kleidung / Bänder mit b.sim!)
      if (b.sim) {
        const st = pr.simState[i];
        const stiff = b.sim.stiffness ?? 25;
        const damp = Math.max(0.1, Math.min(0.99, b.sim.damping ?? 0.85));
        const grav = (b.sim.gravity ?? 0) * 0.004;
        const breeze = Math.sin((tNow || 0) * 1.7 + i * 0.65) * 0.04;
        const force = -stiff * st.ang + mouseImpulse / Math.max(0.2, b.sim.mass ?? 1) + grav + breeze;
        st.vel = (st.vel + force * dt) * Math.pow(damp, dt * 60);
        st.ang = Math.max(b.sim.minAngle ?? -0.6, Math.min(b.sim.maxAngle ?? 0.6, st.ang + st.vel * dt));
        qFinal = qMul(qFinal, eulerToQuat(0, 0, st.ang));
      }
      const localM = mat4FromTRS(tx, ty, tz, qFinal, sx, sy, sz);
      if (b.parent >= 0 && b.parent < i) mat4Mul(pr.worldMats[b.parent], localM, pr.worldMats[i]);
      else pr.worldMats[i].set(localM);
      mat4Mul(pr.worldMats[i], pr.invBind[i], pr.skinMats[i]);
    }
    const pos = pr.pup.pos, bi = pr.pup.bi, bw = pr.pup.bw, out = pr.skinnedPos, sm = pr.skinMats;
    const bLen = sm.length;
    for (let v = 0; v < pr.vCount; v++) {
      const px = pos[v*3], py = pos[v*3+1], pz = pos[v*3+2];
      let ox = 0, oy = 0, wSum = 0;
      for (let k = 0; k < 4; k++) {
        const w = bw[v*4+k];
        if (w <= 1e-5) continue;
        const idx = bi[v*4+k];
        if (idx < 0 || idx >= bLen) continue;
        const m = sm[idx];
        ox += (m[0]*px + m[4]*py + m[8]*pz + m[12]) * w;
        oy += (m[1]*px + m[5]*py + m[9]*pz + m[13]) * w;
        wSum += w;
      }
      if (wSum > 1e-5) { out[v*2] = ox / wSum; out[v*2+1] = oy / wSum; }
      else { out[v*2] = px; out[v*2+1] = py; }
    }
    if (useGl && pr.posBuf) {
      gl.bindBuffer(gl.ARRAY_BUFFER, pr.posBuf);
      gl.bufferSubData(gl.ARRAY_BUFFER, 0, out);
    }
  }

  // ---- WebGL2 GPU Shader Engine ----
  const gl = glCanvas.getContext('webgl2', { alpha: true, premultipliedAlpha: true, antialias: true, powerPreference: 'high-performance' });
  const weShaderRt = gl ? createWeShaderRuntime(gl) : null;
  let glProg = null, glUniforms = null, glQuadBuf = null, glUvBuf = null, whiteTex = null, neutralFlowTex = null;

  function createGlTex(imgOrCanvas, wrapRepeat, nearest) {
    if (!gl) return null;
    const tex = gl.createTexture();
    gl.bindTexture(gl.TEXTURE_2D, tex);
    const wrap = wrapRepeat ? gl.REPEAT : gl.CLAMP_TO_EDGE;
    const filt = nearest ? gl.NEAREST : gl.LINEAR;
    gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_WRAP_S, wrap);
    gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_WRAP_T, wrap);
    gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_MIN_FILTER, filt);
    gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_MAG_FILTER, filt);
    if (imgOrCanvas) {
      gl.texImage2D(gl.TEXTURE_2D, 0, gl.RGBA, gl.RGBA, gl.UNSIGNED_BYTE, imgOrCanvas);
    } else {
      gl.texImage2D(gl.TEXTURE_2D, 0, gl.RGBA, 1, 1, 0, gl.RGBA, gl.UNSIGNED_BYTE, new Uint8Array([255, 255, 255, 255]));
    }
    return tex;
  }

  function initWebGL() {
    if (!gl) {
      if (window.__feReportParity) window.__feReportParity('WEBGL', 'ERROR', 'WEBGL2_UNAVAILABLE', 'WebGL2-Kontext nicht verfügbar — Szene fällt auf eingeschränkten 2D-Renderer zurück.');
      return false;
    }
    try {
      const dbg = gl.getExtension('WEBGL_debug_renderer_info');
      if (window.__feReportEnv) window.__feReportEnv({
        webgl2: 'true',
        renderer: dbg ? String(gl.getParameter(dbg.UNMASKED_RENDERER_WEBGL)) : String(gl.getParameter(gl.RENDERER)),
        vendor: dbg ? String(gl.getParameter(dbg.UNMASKED_VENDOR_WEBGL)) : String(gl.getParameter(gl.VENDOR)),
        maxTextureSize: String(gl.getParameter(gl.MAX_TEXTURE_SIZE)),
        viewport: window.innerWidth + 'x' + window.innerHeight + '@' + (window.devicePixelRatio || 1)
      });
    } catch {}
    const vsSrc = `#version 300 es
      in vec2 aPos;
      in vec2 aUv;
      uniform vec2 uRes;
      uniform vec2 uCenter;
      uniform vec2 uSize;
      uniform vec2 uBaseSize;
      uniform int uIsMesh;
      uniform float uAngle;
      uniform float uFlipY;
      out vec2 vUv;
      out vec2 vLocal;
      void main() {
        vec2 p;
        if (uIsMesh > 0) {
          vec2 sc = uSize / max(uBaseSize, vec2(1.0));
          p = vec2(aPos.x * sc.x, -aPos.y * sc.y);
          vLocal = vec2(aPos.x / max(uBaseSize.x, 1.0) + 0.5, 0.5 - aPos.y / max(uBaseSize.y, 1.0));
        } else {
          p = aPos * uSize;
          vLocal = aPos + 0.5;
        }
        float c = cos(uAngle), s = sin(uAngle);
        vec2 rp = vec2(p.x * c - p.y * s, p.x * s + p.y * c) + uCenter;
        vec2 clip = vec2((rp.x / uRes.x) * 2.0 - 1.0, 1.0 - (rp.y / uRes.y) * 2.0);
        if (uFlipY > 0.5) clip.y = -clip.y;
        gl_Position = vec4(clip, 0.0, 1.0);
        vUv = aUv;
      }
    `;
    const fsSrc = `#version 300 es
      precision highp float;
      in vec2 vUv;
      in vec2 vLocal;
      uniform sampler2D uTex;
      uniform sampler2D uMask;
      uniform sampler2D uFlow;
      uniform sampler2D uBlendTex;
      uniform int uHasMask;
      uniform int uHasFlow;
      uniform int uHasBlendTex;
      uniform int uIsSolid;
      uniform int uPremul;
      uniform vec3 uTint;
      uniform float uAlpha;
      uniform float uTime;
      uniform float uAudio;
      uniform vec2 uUvMin;
      uniform vec2 uUvSize;
      uniform vec4 uWaterWaves;   // x=strength, y=speed, z=scale, w=angle
      uniform vec4 uWaterRipple;  // x=strength, y=speed, z=scale, w=active
      uniform vec4 uWaterFlow;    // x=strength, y=speed, z=phase, w=active
      uniform vec4 uShake;        // x=strength, y=speed, z=scale, w=phase
      uniform vec4 uSway;         // x=strength, y=speed, z=scale, w=power
      uniform vec4 uSwayDir;      // x=dirX, y=dirY, z=phase, w=friction
      uniform vec4 uScroll;       // x=speedX, y=speedY, z=active, w=isBaseLayer
      uniform vec4 uPulseGlow;    // x=pulseAmt, y=pulseSpd, z=glowStr, w=godrayStr
      uniform vec4 uPulseExtra;   // x=min, y=max, z=phase, w=flags(bit0=alpha,bit1=color)
      uniform vec4 uColorFx;      // x=hueShift, y=chromatic, z=glitchStr, w=vignetteStr
      uniform vec4 uExtraFx;      // x=fireStr, y=cloudStr, z=blurStr, w=audioStr
      uniform vec4 uOpacityFx;    // x=active, y=amount, z=invert, w=0
      uniform vec4 uBlendFx;      // x=active, y=amount, z=modeId, w=0
      uniform vec4 uTintFx;       // xyz=color, w=amount(>0 active)
      uniform vec4 uColorAdj;     // x=bright, y=contrast, z=sat, w=hue
      uniform vec4 uColorKey;     // xyz=keyColor, w=tolerance(<0 inactive)
      uniform vec4 uReflRefr;     // x=reflAmt, y=reflOffY, z=reflAxis(0=Y,1=X), w=refrStr
      uniform vec4 uUvXform;      // x=offX, y=offY, z=scaleX, w=scaleY
      uniform vec4 uMouseFx;      // x=mx, y=my, z=rippleStr, w=rippleSpd
      uniform vec4 uBloomPass;    // x=active, y=threshold, z=strength, w=uvRot
      uniform vec4 uNewFx;        // x=depthParallax, y=edgeGlow, z=fisheye, w=swirl
      uniform vec4 uNewFx2;       // x=scanlines, y=filmGrain, z=pixelate, w=radialBlur
      uniform vec4 uGlint;        // x=glintStr, y=glintSpd, z=spinInsideMask, w=0
      uniform vec4 uExtraFx2;     // x=colorMode(1=inv,2=gray,3=sepia,4=xray), y=posterize/emboss/sharpen, z=kaleidoscope/halftone, w=caustics/iris
      uniform vec3 uFxColor;
      uniform vec2 uRes;
      out vec4 outColor;

      float hash21(vec2 p) {
        p = fract(p * vec2(123.34, 456.21));
        p += dot(p, p + 45.32);
        return fract(p.x * p.y);
      }

      float noise2(vec2 p) {
        vec2 i = floor(p);
        vec2 f = fract(p);
        f = f * f * (3.0 - 2.0 * f);
        float a = hash21(i);
        float b = hash21(i + vec2(1.0, 0.0));
        float c = hash21(i + vec2(0.0, 1.0));
        float d = hash21(i + vec2(1.0, 1.0));
        return mix(mix(a, b, f.x), mix(c, d, f.x), f.y);
      }

      float fbm(vec2 p) {
        float v = 0.0, a = 0.5;
        for (int i = 0; i < 3; i++) {
          v += a * noise2(p);
          p = p * 2.03 + vec2(17.1, 31.7);
          a *= 0.5;
        }
        return v;
      }

      vec3 hueRotate(vec3 col, float angle) {
        const vec3 k = vec3(0.57735, 0.57735, 0.57735);
        float cosA = cos(angle);
        return col * cosA + cross(k, col) * sin(angle) + k * dot(k, col) * (1.0 - cosA);
      }

      vec3 applyBlendMode(vec3 base, vec3 top, int mode) {
        if (mode == 1) return min(base, top); // darken
        if (mode == 2) return base * top;     // multiply
        if (mode == 3) return max(base, top); // lighten
        if (mode == 4) return 1.0 - (1.0 - base) * (1.0 - top); // screen
        if (mode == 5) return min(vec3(1.0), base / max(vec3(0.001), 1.0 - top)); // colordodge
        if (mode == 6) return min(vec3(1.0), base + top); // add
        if (mode == 7) return mix(2.0 * base * top, 1.0 - 2.0 * (1.0 - base) * (1.0 - top), step(0.5, base)); // overlay
        if (mode == 8) return (1.0 - 2.0 * top) * base * base + 2.0 * top * base; // softlight
        if (mode == 9) return max(vec3(0.0), base - top); // subtract
        return top; // normal
      }

      void main() {
        vec2 uv = vUv;
        vec4 maskSample = uHasMask > 0 ? texture(uMask, clamp(vLocal, 0.0, 1.0)) : vec4(1.0);
        float mask = maskSample.r * maskSample.a;

        // 0) UV Transform (offset, scale, rotation + masked UV spin)
        float uvRotAngle = uBloomPass.w + uGlint.z * uTime;
        if (abs(uUvXform.x) > 0.0001 || abs(uUvXform.y) > 0.0001 || abs(uUvXform.z - 1.0) > 0.0001 || abs(uUvXform.w - 1.0) > 0.0001 || abs(uvRotAngle) > 0.0001) {
          vec2 rel = (uv - uUvMin) / max(uUvSize, vec2(0.0001)) - 0.5;
          float ca = cos(uvRotAngle), sa = sin(uvRotAngle);
          rel = vec2(rel.x * ca - rel.y * sa, rel.x * sa + rel.y * ca);
          rel = rel / max(vec2(abs(uUvXform.z), abs(uUvXform.w)), vec2(0.001));
          rel += 0.5 - vec2(uUvXform.x, -uUvXform.y);
          uv = uUvMin + clamp(rel, 0.0, 1.0) * uUvSize;
        }

        // 0b) Pixelate / Fisheye / Swirl / DepthParallax
        if (uNewFx2.z > 1.5 && uIsSolid == 0) {
          float pxCount = clamp(uNewFx2.z, 4.0, 512.0);
          vec2 rel = (uv - uUvMin) / max(uUvSize, vec2(0.0001));
          vec2 qRel = (floor(rel * pxCount) + 0.5) / pxCount;
          uv = mix(uv, uUvMin + qRel * uUvSize, mask);
        }
        if (abs(uNewFx.z) > 0.001 && uIsSolid == 0) {
          vec2 d = (uv - uUvMin) / max(uUvSize, vec2(0.0001)) - 0.5;
          float r = length(d);
          float bind = 0.7071;
          float fStr = clamp(uNewFx.z, -1.5, 1.5);
          vec2 fd = d;
          if (fStr > 0.001 && r > 0.0001) fd = normalize(d) * tan(r * fStr * 1.6) / max(0.001, tan(bind * fStr * 1.6)) * bind;
          else if (fStr < -0.001 && r > 0.0001) fd = normalize(d) * atan(r * -fStr * 4.0) / max(0.001, atan(bind * -fStr * 4.0)) * bind;
          uv = mix(uv, uUvMin + clamp(fd + 0.5, 0.0, 1.0) * uUvSize, mask);
        }
        if (abs(uNewFx.w) > 0.001 && uIsSolid == 0) {
          vec2 rel = (uv - uUvMin) / max(uUvSize, vec2(0.0001)) - 0.5;
          float dist = length(rel);
          float rad = 0.5;
          if (dist < rad) {
            float pct = (rad - dist) / rad;
            float ang = pct * pct * uNewFx.w * 4.0 * mask;
            float cs = cos(ang), sn = sin(ang);
            rel = vec2(rel.x * cs - rel.y * sn, rel.x * sn + rel.y * cs);
            uv = uUvMin + clamp(rel + 0.5, 0.0, 1.0) * uUvSize;
          }
        }
        if (abs(uNewFx.x) > 0.0001 && uHasFlow > 0 && uIsSolid == 0) {
          float depthVal = texture(uFlow, clamp(vLocal, 0.0, 1.0)).r;
          vec2 tilt = (uMouseFx.xy - 0.5) * 2.0;
          vec2 dOff = tilt * (depthVal - 0.5) * uNewFx.x * 0.085 * mask;
          uv += vec2(-dOff.x, -dOff.y);
        }

        // 0c) Kaleidoscope / Iris
        if (uExtraFx2.z > 1.5 && uExtraFx2.z < 50.0 && uIsSolid == 0) {
          vec2 kRel = (uv - uUvMin) / max(uUvSize, vec2(0.0001)) - 0.5;
          float kR = length(kRel);
          float kSeg = max(2.0, floor(uExtraFx2.z));
          float kAng = mod(atan(kRel.y, kRel.x) + 6.2831853, 6.2831853 / kSeg);
          kAng = abs(kAng - 3.1415926 / kSeg);
          vec2 kUv = uUvMin + clamp(vec2(cos(kAng), sin(kAng)) * kR + 0.5, 0.0, 1.0) * uUvSize;
          uv = mix(uv, kUv, mask);
        }
        if (uExtraFx2.w < -0.001 && uIsSolid == 0) {
          // Iris / Eye tracking towards cursor
          vec2 look = (uMouseFx.xy - 0.5) * abs(uExtraFx2.w) * 0.06 * mask;
          uv -= look;
        }

        // 1) Scroll (nie auf maskiertem Hintergrundfoto: sonst fliegt das ganze Bild durch den Himmel/Maske!)
        vec2 scrollUv = uv;
        if (uScroll.z > 0.5 && (uHasMask == 0 || uScroll.w < 0.5)) {
          vec2 delta = vec2(-uScroll.x, uScroll.y) * uTime;
          scrollUv = uUvMin + fract((uv - uUvMin) / max(uUvSize, vec2(0.0001)) + delta) * uUvSize;
          if (uHasMask == 0) uv = scrollUv;
        }

        // 2) Shake (sanfte organische Bewegung mit Flowmap & Maske)
        if (uShake.x > 0.0001) {
          float st = uTime * uShake.y + uShake.w;
          float mCurve = pow(clamp(mask, 0.0, 1.0), 1.15);
          vec2 dir = normalize(vec2(uSwayDir.x, -uSwayDir.y) + vec2(0.0001));
          bool usedFlow = false;
          if (uHasFlow > 0) {
            vec2 fv = texture(uFlow, clamp(vLocal, 0.0, 1.0)).rg * 2.0 - 1.0;
            fv.y = -fv.y;
            dir = fv;
            usedFlow = true;
          }
          float freq = clamp(uShake.z, 0.4, 6.0);
          float w1 = sin(st + vLocal.x * freq * 1.1 + vLocal.y * freq * 0.9);
          float w2 = sin(st * 1.47 + 1.2 + vLocal.y * freq * 1.3 - vLocal.x * freq * 0.8) * 0.35;
          float wave = (w1 + w2) / 1.35;
          float str = min(uShake.x, 1.8) * 0.0055 * mCurve;
          if (usedFlow) {
            uv -= dir * wave * str;
          } else {
            float perp = cos(st * 0.85 + vLocal.x * freq * 0.8) * 0.18;
            vec2 perpDir = vec2(-dir.y, dir.x);
            uv -= (dir * wave + perpDir * perp) * str;
          }
        }

        // 3) Foliage Sway (dezentes, natürliches Blatt- & Ast-Wiegen ohne Gummiband-Verzerrung)
        if (uSway.x > 0.0001) {
          float wt = uTime * uSway.y + uSwayDir.z;
          float mCurve = pow(clamp(mask, 0.0, 1.0), max(0.8, uSway.w));
          float freq = clamp(uSway.z, 0.5, 12.0) * 1.1;
          float gust = sin(wt + vLocal.x * freq + vLocal.y * freq * 0.65) * 0.72
                     + sin(wt * 1.53 + 1.3 + vLocal.y * freq * 0.85) * 0.28;
          float arc = cos(wt * 0.9 + vLocal.x * freq * 0.7) * 0.14;
          vec2 windDir = normalize(vec2(uSwayDir.x, -uSwayDir.y) + vec2(0.0001));
          vec2 windPerp = vec2(-windDir.y, windDir.x);
          uv -= (windDir * gust + windPerp * arc) * min(uSway.x, 1.8) * 0.0065 * mCurve;
        }

        // 4) Water Waves (inkl. Richtungsrotation uWaterWaves.w!)
        if (uWaterWaves.x > 0.0001) {
          float wt = uTime * uWaterWaves.y;
          float sc = clamp(uWaterWaves.z, 1.0, 28.0);
          float ca = cos(uWaterWaves.w), sa = sin(uWaterWaves.w);
          vec2 rLocal = vec2(vLocal.x * ca - vLocal.y * sa, vLocal.x * sa + vLocal.y * ca);
          float w1 = sin(rLocal.y * sc + wt) + cos(rLocal.x * sc * 0.7 + wt * 0.8) * 0.5;
          float w2 = cos(rLocal.x * sc * 0.9 - wt * 1.15) + sin(rLocal.y * sc * 0.6 + wt * 0.7) * 0.5;
          vec2 disp = vec2(w1 * ca + w2 * sa, -w1 * sa + w2 * ca);
          uv += disp * min(uWaterWaves.x, 1.5) * 0.016 * mask;
        }

        // 5) Water Ripple & Cursor Ripple
        if (uWaterRipple.w > 0.5) {
          float rt = uTime * uWaterRipple.y;
          float rsc = clamp(uWaterRipple.z, 1.0, 24.0);
          vec2 d = vLocal - 0.5;
          float dist = length(d) * rsc;
          float r1 = sin(dist * 3.0 - rt * 2.0);
          float r2 = cos(vLocal.x * rsc * 2.1 + rt * 1.3) * sin(vLocal.y * rsc * 2.1 - rt * 1.1);
          uv += (normalize(d + vec2(0.0001)) * r1 * 0.5 + vec2(r2, -r2) * 0.5) * min(uWaterRipple.x, 1.5) * 0.018 * mask;
        }
        if (uMouseFx.z > 0.0001) {
          vec2 md = vLocal - uMouseFx.xy;
          float mdist = length(md);
          float ring = sin(mdist * 32.0 - uTime * uMouseFx.w * 4.0) * exp(-mdist * 7.0);
          uv += normalize(md + vec2(0.0001)) * ring * uMouseFx.z * 0.025 * mask;
        }

        // 6) Refraction (Normalmap UV-Verzerrung)
        if (uReflRefr.w > 0.0001 && uHasFlow > 0) {
          vec2 nrm = texture(uFlow, clamp(vLocal, 0.0, 1.0)).rg * 2.0 - 1.0;
          nrm.y = -nrm.y;
          uv += nrm * min(uReflRefr.w, 1.5) * 0.06 * mask;
        }

        // 7) Glitch / VHS
        if (uColorFx.z > 0.0001) {
          float gt = floor(uTime * 14.0);
          float band = hash21(vec2(floor(vLocal.y * 28.0), gt));
          if (band > 0.88) {
            uv.x += (band - 0.94) * uColorFx.z * 0.25 * mask;
          }
        }

        vec2 uvClampLo = uUvMin + vec2(0.0005);
        vec2 uvClampHi = uUvMin + uUvSize - vec2(0.0005);
        if (uScroll.z < 0.5 && (uUvSize.x < 0.999 || uUvSize.y < 0.999)) {
          uv = clamp(uv, uvClampLo, uvClampHi);
        }

        // 8) Sampling: Solid / WaterFlow / 13-Tap Blur / RadialBlur / Masked Scroll / Bloom / Standard
        vec4 col;
        if (uIsSolid > 0) {
          col = vec4(1.0);
        } else if (uBloomPass.x > 0.5) {
          vec4 baseC = texture(uTex, uv);
          vec3 acc = vec3(0.0);
          float r = 0.0045;
          float aspect = uRes.y / max(1.0, uRes.x);
          for (int k = 0; k < 12; k++) {
            float a = float(k) * 0.52359877;
            vec2 off = vec2(cos(a) * aspect, sin(a));
            vec3 s1 = texture(uTex, clamp(uv + off * r, uvClampLo, uvClampHi)).rgb;
            vec3 s2 = texture(uTex, clamp(uv + off * r * 2.6, uvClampLo, uvClampHi)).rgb;
            float l1 = max(max(s1.r, s1.g), s1.b);
            float l2 = max(max(s2.r, s2.g), s2.b);
            acc += s1 * smoothstep(uBloomPass.y * 0.85, uBloomPass.y + 0.35, l1) * 0.062;
            acc += s2 * smoothstep(uBloomPass.y * 0.85, uBloomPass.y + 0.35, l2) * 0.042;
          }
          col = vec4(baseC.rgb + acc * uBloomPass.z * 0.18, baseC.a);
        } else if (uWaterFlow.w > 0.5 && uHasFlow > 0) {
          vec2 fRaw = texture(uFlow, clamp(vLocal, 0.0, 1.0)).rg * 2.0 - 1.0;
          fRaw.y = -fRaw.y;
          vec2 flow = fRaw * min(uWaterFlow.x, 1.5) * 0.055 * mask;
          float p0 = fract(uTime * uWaterFlow.y);
          float p1 = fract(uTime * uWaterFlow.y + 0.5);
          float blend = abs(2.0 * p0 - 1.0);
          vec2 uvLo = uUvMin + vec2(0.001);
          vec2 uvHi = uUvMin + uUvSize - vec2(0.001);
          vec4 c0 = texture(uTex, clamp(uv - flow * p0, uvLo, uvHi));
          vec4 c1 = texture(uTex, clamp(uv - flow * p1, uvLo, uvHi));
          col = mix(c0, c1, blend);
        } else if (uNewFx2.w > 0.001) {
          vec2 dir = (uv - (uUvMin + uUvSize * 0.5)) * uNewFx2.w * 0.025 * mask;
          col = vec4(0.0);
          for (int k = 0; k < 8; k++) {
            float fk = float(k) / 7.0;
            col += texture(uTex, clamp(uv - dir * fk, uvClampLo, uvClampHi)) * 0.125;
          }
        } else if (uExtraFx.z > 0.001) {
          float b = clamp(uExtraFx.z, 0.05, 4.0) * 0.009 * mask;
          float bx = b * (uRes.y / max(1.0, uRes.x));
          col = texture(uTex, uv) * 0.20
              + texture(uTex, clamp(uv + vec2( bx,  0.0), uvClampLo, uvClampHi)) * 0.11
              + texture(uTex, clamp(uv + vec2(-bx,  0.0), uvClampLo, uvClampHi)) * 0.11
              + texture(uTex, clamp(uv + vec2( 0.0,   b), uvClampLo, uvClampHi)) * 0.11
              + texture(uTex, clamp(uv + vec2( 0.0,  -b), uvClampLo, uvClampHi)) * 0.11
              + texture(uTex, clamp(uv + vec2( bx,    b), uvClampLo, uvClampHi)) * 0.06
              + texture(uTex, clamp(uv + vec2(-bx,    b), uvClampLo, uvClampHi)) * 0.06
              + texture(uTex, clamp(uv + vec2( bx,   -b), uvClampLo, uvClampHi)) * 0.06
              + texture(uTex, clamp(uv + vec2(-bx,   -b), uvClampLo, uvClampHi)) * 0.06
              + texture(uTex, clamp(uv + vec2( bx*2.0,  0.0), uvClampLo, uvClampHi)) * 0.03
              + texture(uTex, clamp(uv + vec2(-bx*2.0,  0.0), uvClampLo, uvClampHi)) * 0.03
              + texture(uTex, clamp(uv + vec2( 0.0,  b*2.0), uvClampLo, uvClampHi)) * 0.03
              + texture(uTex, clamp(uv + vec2( 0.0, -b*2.0), uvClampLo, uvClampHi)) * 0.03;
        } else if (uScroll.z > 0.5 && uHasMask > 0 && uScroll.w < 0.5) {
          col = mix(texture(uTex, uv), texture(uTex, scrollUv), mask);
        } else {
          col = texture(uTex, uv);
        }

        // 9) Reflection (planare Spiegelung)
        if (uReflRefr.x > 0.001 && uIsSolid == 0) {
          vec2 rUv = uv;
          if (uReflRefr.z < 0.5) rUv.y = clamp(2.0 * (uUvMin.y + uReflRefr.y * uUvSize.y) - uv.y, uvClampLo.y, uvClampHi.y);
          else rUv.x = clamp(2.0 * (uUvMin.x + uReflRefr.y * uUvSize.x) - uv.x, uvClampLo.x, uvClampHi.x);
          vec4 rc = texture(uTex, rUv);
          col.rgb = mix(col.rgb, rc.rgb, clamp(uReflRefr.x * mask, 0.0, 1.0));
        }

        // 10) Blend Effect (zweite Textur mit WE-Blend-Modus + Maske!)
        if (uBlendFx.x > 0.5 && uHasBlendTex > 0) {
          vec4 bt = texture(uBlendTex, clamp(vLocal, 0.0, 1.0));
          vec3 blended = applyBlendMode(col.rgb, bt.rgb, int(uBlendFx.z + 0.5));
          float bAmt = clamp(uBlendFx.y * bt.a * mask, 0.0, 1.0);
          col.rgb = mix(col.rgb, blended, bAmt);
        }

        // 11) Chromatic Aberration & EdgeGlow
        if (uColorFx.y > 0.0001 && uIsSolid == 0) {
          float ca = uColorFx.y * mask * (1.0 + uAudio * 0.6);
          col.r = texture(uTex, clamp(uv + vec2(ca, 0.0), uvClampLo, uvClampHi)).r;
          col.b = texture(uTex, clamp(uv - vec2(ca, 0.0), uvClampLo, uvClampHi)).b;
        }
        if (uNewFx.y > 0.001 && uIsSolid == 0) {
          vec2 eOff = vec2(0.0025 * (uRes.y / max(1.0, uRes.x)), 0.0025);
          vec3 cL = texture(uTex, clamp(uv - vec2(eOff.x, 0.0), uvClampLo, uvClampHi)).rgb;
          vec3 cR = texture(uTex, clamp(uv + vec2(eOff.x, 0.0), uvClampLo, uvClampHi)).rgb;
          vec3 cT = texture(uTex, clamp(uv - vec2(0.0, eOff.y), uvClampLo, uvClampHi)).rgb;
          vec3 cB = texture(uTex, clamp(uv + vec2(0.0, eOff.y), uvClampLo, uvClampHi)).rgb;
          float edge = length(cR - cL) + length(cB - cT);
          col.rgb += uFxColor * smoothstep(0.18, 0.75, edge) * uNewFx.y * mask;
        }

        // 12) Tint, Effect-Tint, Color Adjustment & HueShift
        col.rgb *= uTint;
        if (uTintFx.w > 0.001) {
          col.rgb = mix(col.rgb, col.rgb * uTintFx.rgb, clamp(uTintFx.w * mask, 0.0, 1.0));
        }
        if (abs(uColorAdj.x - 1.0) > 0.001 || abs(uColorAdj.y - 1.0) > 0.001 || abs(uColorAdj.z - 1.0) > 0.001 || abs(uColorAdj.w) > 0.001) {
          vec3 adj = col.rgb * uColorAdj.x;
          adj = (adj - 0.5) * uColorAdj.y + 0.5;
          float lum = dot(adj, vec3(0.299, 0.587, 0.114));
          adj = mix(vec3(lum), adj, uColorAdj.z);
          if (abs(uColorAdj.w) > 0.001) adj = hueRotate(adj, uColorAdj.w * 6.28318);
          col.rgb = mix(col.rgb, max(vec3(0.0), adj), mask);
        }
        if (abs(uColorFx.x) > 0.0001) {
          col.rgb = hueRotate(col.rgb, uTime * uColorFx.x * 3.14159 * mask);
        }

        // 13) Opacity Mask & ColorKey
        float alphaOut = col.a * uAlpha;
        if (uOpacityFx.x > 0.5) {
          float om = uOpacityFx.z > 0.5 ? (1.0 - mask) : mask;
          alphaOut *= clamp(om * uOpacityFx.y, 0.0, 1.0);
        }
        if (uColorKey.w >= 0.0) {
          float kd = distance(col.rgb, uColorKey.rgb);
          float ka = smoothstep(uColorKey.w, uColorKey.w + max(0.01, uMouseFx.w), kd);
          alphaOut *= mix(1.0, ka, mask);
        }

        // 14) Pulse (mit min/max/phase/alpha/color!) / Glow / GodRays / Fire / Clouds / Audio / Vignette
        if (uPulseGlow.x > 0.001) {
          float p = 0.5 + 0.5 * sin(uTime * uPulseGlow.y + uPulseExtra.z);
          float lo = uPulseExtra.x, hi = uPulseExtra.y;
          float pv = mix(lo, hi, p);
          int pFlags = int(uPulseExtra.w + 0.5);
          if ((pFlags & 2) != 0) {
            float cf = mix(1.0 - uPulseGlow.x * (1.0 - lo), 1.0 + uPulseGlow.x * 0.35 * hi, p);
            col.rgb *= mix(1.0, cf, mask);
          }
          if ((pFlags & 1) != 0 && uScroll.w < 0.5) {
            alphaOut *= mix(1.0, mix(1.0 - uPulseGlow.x * (1.0 - pv), 1.0, pv), mask);
          }
        }
        if (uPulseGlow.z > 0.001) {
          float g = (0.7 + 0.3 * sin(uTime * 2.2)) * uPulseGlow.z * mask;
          col.rgb += col.rgb * g * 0.65;
        }
        if (uPulseGlow.w > 0.001) {
          vec2 rayOrigin = vec2(0.5, 0.15);
          vec2 rd = vLocal - rayOrigin;
          float ang = atan(rd.y, rd.x);
          float dist = length(rd);
          float rays = pow(max(0.0, sin(ang * 14.0 + uTime * 0.55) * 0.5 + 0.5), 2.5) * 0.65
                     + pow(max(0.0, sin(ang * 23.0 - uTime * 0.35 + 1.4) * 0.5 + 0.5), 3.0) * 0.35;
          float falloff = smoothstep(1.2, 0.05, dist);
          col.rgb += uFxColor * rays * falloff * uPulseGlow.w * 0.38 * mask;
        }
        if (uExtraFx.x > 0.001) {
          float fn = fbm(vec2(vLocal.x * 5.5, vLocal.y * 5.5 + uTime * 2.4));
          float heat = smoothstep(0.32, 0.85, fn);
          col.rgb += mix(vec3(1.0, 0.25, 0.04), vec3(1.0, 0.78, 0.22), heat) * heat * uExtraFx.x * 0.45 * mask;
        }
        if (uExtraFx.y > 0.001) {
          float cn = fbm(vec2(vLocal.x * 3.5 + uTime * 0.18, vLocal.y * 3.5 + uTime * 0.06));
          col.rgb = mix(col.rgb, col.rgb + uFxColor * 0.30, smoothstep(0.28, 0.82, cn) * uExtraFx.y * mask);
        }
        if (uGlint.x > 0.001) {
          float gPos = fract(uTime * max(0.1, uGlint.y)) * 2.4 - 0.7;
          float gDist = abs((vLocal.x * 0.75 + vLocal.y * 0.55) - gPos);
          float glintBand = smoothstep(0.14, 0.0, gDist);
          col.rgb += uFxColor * glintBand * uGlint.x * 0.65 * mask;
        }
        if (uNewFx2.x > 0.001) {
          float sl = 0.5 + 0.5 * sin(vLocal.y * max(40.0, uRes.y * 0.45) * 3.14159);
          col.rgb *= mix(1.0, 0.55 + 0.45 * sl, clamp(uNewFx2.x * mask, 0.0, 1.0));
        }
        if (uNewFx2.y > 0.001) {
          float gr = hash21(vLocal * 512.0 + fract(uTime * 17.3) * 100.0) - 0.5;
          col.rgb += gr * uNewFx2.y * 0.45 * mask;
        }
        if (uExtraFx.w > 0.001) {
          col.rgb *= (1.0 + uAudio * uExtraFx.w * 0.85 * mask);
        }
        if (uColorFx.w > 0.001) {
          float vd = length(vLocal - 0.5) * 1.414;
          col.rgb *= 1.0 - smoothstep(0.45, 1.15, vd) * uColorFx.w;
        }
        // 15) Extended built-in effects: Invert, Grayscale, Sepia, X-Ray, Posterize, Emboss, Sharpen, Halftone, Caustics
        if (uExtraFx2.x > 0.5) {
          int cm = int(uExtraFx2.x + 0.5);
          float lum = dot(col.rgb, vec3(0.299, 0.587, 0.114));
          vec3 targetCol = col.rgb;
          if (cm == 1) targetCol = 1.0 - col.rgb; // invert
          else if (cm == 2) targetCol = vec3(lum); // grayscale
          else if (cm == 3) targetCol = vec3(dot(col.rgb, vec3(0.393,0.769,0.189)), dot(col.rgb, vec3(0.349,0.686,0.168)), dot(col.rgb, vec3(0.272,0.534,0.131))); // sepia
          else if (cm == 4) targetCol = mix(vec3(0.05, 0.25, 0.45), vec3(0.75, 0.95, 1.0), 1.0 - lum); // xray
          col.rgb = mix(col.rgb, clamp(targetCol, 0.0, 1.0), mask);
        }
        if (uExtraFx2.y > 1.5) {
          float lv = clamp(uExtraFx2.y, 2.0, 32.0);
          col.rgb = mix(col.rgb, floor(col.rgb * lv + 0.5) / lv, mask);
        } else if (uExtraFx2.y < -0.001 && uIsSolid == 0) {
          // Sharpen / Emboss kernel
          vec2 kOff = vec2(0.002 * (uRes.y / max(1.0, uRes.x)), 0.002);
          vec3 kA = texture(uTex, clamp(uv - kOff, uvClampLo, uvClampHi)).rgb;
          vec3 kB = texture(uTex, clamp(uv + kOff, uvClampLo, uvClampHi)).rgb;
          float kStr = abs(uExtraFx2.y);
          vec3 kOut = uExtraFx2.y < -2.0 ? vec3(0.5) + (kB - kA) * (kStr - 2.0) * 2.0 : col.rgb + (col.rgb * 2.0 - kA - kB) * kStr;
          col.rgb = mix(col.rgb, clamp(kOut, 0.0, 1.0), mask);
        }
        if (uExtraFx2.z >= 50.0) {
          // Halftone dot screen
          float freq = uExtraFx2.z;
          vec2 cell = fract(vLocal * freq) - 0.5;
          float lum = dot(col.rgb, vec3(0.299, 0.587, 0.114));
          float dotMask = smoothstep(0.52 * sqrt(lum), 0.48 * sqrt(lum), length(cell));
          col.rgb = mix(col.rgb, col.rgb * (0.35 + 0.65 * dotMask), mask);
        }
        if (uExtraFx2.w > 0.001) {
          // Water Caustics shimmer
          float c1 = fbm(vLocal * 7.0 + vec2(uTime * 0.35, uTime * 0.22));
          float c2 = fbm(vLocal * 7.0 - vec2(uTime * 0.28, -uTime * 0.31) + 4.2);
          float caus = pow(clamp(1.0 - abs(c1 - c2) * 3.5, 0.0, 1.0), 3.0);
          col.rgb += uFxColor * caus * uExtraFx2.w * 0.55 * mask;
        }

        float aFinal = clamp(alphaOut, 0.0, 1.0);
        vec3 rgbOut = uPremul > 0 ? col.rgb * aFinal : col.rgb;
        outColor = vec4(rgbOut, aFinal);
      }
    `;

    function compile(type, src) {
      const sh = gl.createShader(type);
      gl.shaderSource(sh, src);
      gl.compileShader(sh);
      if (!gl.getShaderParameter(sh, gl.COMPILE_STATUS)) {
        const log = gl.getShaderInfoLog(sh) || '';
        console.error('Shader compile error:', log);
        if (window.__feReportParity) window.__feReportParity('SHADER', 'ERROR', 'CORE_SHADER_COMPILE_ERROR', 'Basis-Szenen-Shader konnte nicht kompiliert werden.', log);
        return null;
      }
      return sh;
    }
    const vs = compile(gl.VERTEX_SHADER, vsSrc);
    const fs = compile(gl.FRAGMENT_SHADER, fsSrc);
    if (!vs || !fs) return false;
    glProg = gl.createProgram();
    gl.attachShader(glProg, vs);
    gl.attachShader(glProg, fs);
    gl.linkProgram(glProg);
    if (!gl.getProgramParameter(glProg, gl.LINK_STATUS)) {
      const log = gl.getProgramInfoLog(glProg) || '';
      console.error('Program link error:', log);
      if (window.__feReportParity) window.__feReportParity('SHADER', 'ERROR', 'CORE_SHADER_LINK_ERROR', 'Basis-Szenen-Shader-Programm konnte nicht gelinkt werden.', log);
      return false;
    }

    gl.useProgram(glProg);
    glQuadBuf = gl.createBuffer();
    gl.bindBuffer(gl.ARRAY_BUFFER, glQuadBuf);
    gl.bufferData(gl.ARRAY_BUFFER, new Float32Array([-0.5,-0.5, 0.5,-0.5, -0.5,0.5, 0.5,0.5]), gl.STATIC_DRAW);

    glUvBuf = gl.createBuffer();
    gl.bindBuffer(gl.ARRAY_BUFFER, glUvBuf);
    gl.bufferData(gl.ARRAY_BUFFER, new Float32Array([0,0, 1,0, 0,1, 1,1]), gl.DYNAMIC_DRAW);

    whiteTex = createGlTex(null, false);
    neutralFlowTex = gl.createTexture();
    gl.bindTexture(gl.TEXTURE_2D, neutralFlowTex);
    gl.texImage2D(gl.TEXTURE_2D, 0, gl.RGBA, 1, 1, 0, gl.RGBA, gl.UNSIGNED_BYTE, new Uint8Array([128, 128, 128, 255]));

    const names = [
      'uRes','uCenter','uSize','uBaseSize','uIsMesh','uAngle','uFlipY',
      'uTex','uMask','uFlow','uBlendTex','uHasMask','uHasFlow','uHasBlendTex','uIsSolid','uPremul',
      'uTint','uAlpha','uTime','uAudio','uUvMin','uUvSize',
      'uWaterWaves','uWaterRipple','uWaterFlow','uShake','uSway','uSwayDir','uScroll',
      'uPulseGlow','uPulseExtra','uColorFx','uExtraFx','uOpacityFx','uBlendFx','uTintFx',
      'uColorAdj','uColorKey','uReflRefr','uUvXform','uMouseFx','uBloomPass','uNewFx','uNewFx2','uGlint','uExtraFx2','uFxColor'
    ];
    glUniforms = {};
    for (const n of names) glUniforms[n] = gl.getUniformLocation(glProg, n);
    return true;
  }

  const useGl = initWebGL();

  // Gepoolte Ping-Pong-FBOs (kein 120x/s Neuanlegen von GPU-Texturen mehr!) + Scene-FBO für Postprocess/Bloom
  const fboPool = new Map();
  function createFboPair(fw, fh) {
    const slots = [0, 1].map(() => {
      const tex = gl.createTexture();
      gl.bindTexture(gl.TEXTURE_2D, tex);
      gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_WRAP_S, gl.CLAMP_TO_EDGE);
      gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_WRAP_T, gl.CLAMP_TO_EDGE);
      gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_MIN_FILTER, gl.LINEAR);
      gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_MAG_FILTER, gl.LINEAR);
      gl.texImage2D(gl.TEXTURE_2D, 0, gl.RGBA, fw, fh, 0, gl.RGBA, gl.UNSIGNED_BYTE, null);
      const fbo = gl.createFramebuffer();
      gl.bindFramebuffer(gl.FRAMEBUFFER, fbo);
      gl.framebufferTexture2D(gl.FRAMEBUFFER, gl.COLOR_ATTACHMENT0, gl.TEXTURE_2D, tex, 0);
      gl.bindFramebuffer(gl.FRAMEBUFFER, null);
      return { fbo, tex };
    });
    return { w: fw, h: fh, slots };
  }
  function ensureFbos(w, h) {
    if (!useGl) return null;
    const sw = Number.isFinite(w) && w > 0 ? w : 64;
    const sh = Number.isFinite(h) && h > 0 ? h : 64;
    const fw = Math.max(64, Math.min(1920, Math.ceil(sw / 64) * 64));
    const fh = Math.max(64, Math.min(1080, Math.ceil(sh / 64) * 64));
    const key = `${fw}x${fh}`;
    if (fboPool.has(key)) return fboPool.get(key);
    if (fboPool.size >= 6) {
      const oldestKey = fboPool.keys().next().value;
      const old = fboPool.get(oldestKey);
      for (const s of old.slots) { gl.deleteFramebuffer(s.fbo); gl.deleteTexture(s.tex); }
      fboPool.delete(oldestKey);
    }
    const pair = createFboPair(fw, fh);
    fboPool.set(key, pair);
    return pair;
  }
  let sceneFbo = null;
  function ensureSceneFbo(w, h) {
    if (!useGl) return null;
    const fw = Math.max(64, Math.round(w)), fh = Math.max(64, Math.round(h));
    if (sceneFbo && sceneFbo.w === fw && sceneFbo.h === fh) return sceneFbo;
    if (sceneFbo) { for (const s of sceneFbo.slots) { gl.deleteFramebuffer(s.fbo); gl.deleteTexture(s.tex); } }
    sceneFbo = createFboPair(fw, fh);
    return sceneFbo;
  }

  function loadTexObj(src, wrapRepeat, nearest) {
    const obj = { img: null, glTex: null, ready: false, wrapRepeat: !!wrapRepeat, nearest: !!nearest };
    if (!src) return obj;
    const img = new Image();
    img.onload = () => {
      obj.ready = true;
      if (useGl) obj.glTex = createGlTex(img, obj.wrapRepeat, obj.nearest);
    };
    img.src = src;
    obj.img = img;
    return obj;
  }

  // ---- 1:1 Custom WE Multi-Pass Shader Effect Compiler & Runner ----
  let customQuadVao = null;
  function ensureCustomQuadVao() {
    if (!useGl || customQuadVao) return customQuadVao;
    customQuadVao = gl.createVertexArray();
    gl.bindVertexArray(customQuadVao);
    const vb = gl.createBuffer();
    gl.bindBuffer(gl.ARRAY_BUFFER, vb);
    // interleaved pos3 (0) + uv2 (1) + uv4 (4) fullscreen clip quad (stride = 36 bytes)
    gl.bufferData(gl.ARRAY_BUFFER, new Float32Array([
      -1, -1, 0,  0, 0,  0, 0, 0, 0,
       1, -1, 0,  1, 0,  1, 0, 1, 0,
      -1,  1, 0,  0, 1,  0, 1, 0, 1,
       1,  1, 0,  1, 1,  1, 1, 1, 1
    ]), gl.STATIC_DRAW);
    gl.enableVertexAttribArray(0);
    gl.vertexAttribPointer(0, 3, gl.FLOAT, false, 36, 0);
    gl.enableVertexAttribArray(1);
    gl.vertexAttribPointer(1, 2, gl.FLOAT, false, 36, 12);
    gl.enableVertexAttribArray(4);
    gl.vertexAttribPointer(4, 4, gl.FLOAT, false, 36, 20);
    gl.bindVertexArray(null);
    return customQuadVao;
  }

  function compileCustomPipeline(cp) {
    if (!useGl || !weShaderRt || !cp || !cp.passes || !cp.passes.length) return null;
    try {
      const compiledPasses = cp.passes.map(ps => {
        const prog = weShaderRt.compileProgram(ps.vertex, ps.fragment, ps, false);
        const cache = new Map();
        const loc = k => { if (!cache.has(k)) cache.set(k, gl.getUniformLocation(prog, k)); return cache.get(k); };
        gl.useProgram(prog);
        for (let i = 0; i < 8; i++) gl.uniform1i(loc('g_Texture' + i), i);
        weShaderRt.applyAnnotatedUniforms(prog, loc, ps.vertex, ps.fragment, ps.values, ps);
        const textures = (ps.textures || []).map((src, slot) => {
          if (!src || src.startsWith('_rt_')) return src;
          const sl = src.toLowerCase();
          const wrapRep = slot >= 1 && !sl.includes('mask') && !sl.includes('opacity');
          return loadTexObj(src, wrapRep, false);
        });
        return { ps, prog, loc, textures };
      });
      return { spec: cp, passes: compiledPasses, namedFbos: new Map(), scratchFbos: null };
    } catch (e) {
      console.warn('Custom WE effect shader fallback:', cp.name, e.message);
      if (window.__feReportParity) window.__feReportParity('SHADER', 'ERROR', 'CUSTOM_EFFECT_SHADER_FAILED', 'Original-WE-Effekt-Shader fehlgeschlagen — Fallback auf Built-in-Effekt.', e && e.message ? e.message : String(e), cp && cp.name ? cp.name : null);
      return null;
    }
  }

  const identMat4 = new Float32Array([1,0,0,0, 0,1,0,0, 0,0,1,0, 0,0,0,1]);
  const uvProjMat4 = new Float32Array([0.5,0,0,0, 0,0.5,0,0, 0,0,1,0, 0.5,0.5,0,1]);
  const uvProjInvMat4 = new Float32Array([2,0,0,0, 0,2,0,0, 0,0,1,0, -1,-1,0,1]);
  let lastMouseNx = 0.5, lastMouseNy = 0.5;
  function runCustomPipeline(rt, inputTex, outFbo, outW, outH, t, dt, sceneBgTex) {
    ensureCustomQuadVao();
    const nowD = new Date();
    const daytime = (nowD.getHours() * 3600 + nowD.getMinutes() * 60 + nowD.getSeconds()) / 86400;
    // Ensure named FBOs
    for (const fSpec of (rt.spec.fbos || [])) {
      const fw = Math.max(16, Math.round(outW / Math.max(1, fSpec.scale || 1)));
      const fh = Math.max(16, Math.round(outH / Math.max(1, fSpec.scale || 1)));
      const cur = rt.namedFbos.get(fSpec.name);
      if (!cur || cur.w !== fw || cur.h !== fh) {
        if (cur) { gl.deleteFramebuffer(cur.fbo); gl.deleteTexture(cur.tex); }
        const tex = gl.createTexture();
        gl.bindTexture(gl.TEXTURE_2D, tex);
        gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_WRAP_S, gl.CLAMP_TO_EDGE);
        gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_WRAP_T, gl.CLAMP_TO_EDGE);
        gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_MIN_FILTER, gl.LINEAR);
        gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_MAG_FILTER, gl.LINEAR);
        gl.texImage2D(gl.TEXTURE_2D, 0, gl.RGBA, fw, fh, 0, gl.RGBA, gl.UNSIGNED_BYTE, null);
        const fbo = gl.createFramebuffer();
        gl.bindFramebuffer(gl.FRAMEBUFFER, fbo);
        gl.framebufferTexture2D(gl.FRAMEBUFFER, gl.COLOR_ATTACHMENT0, gl.TEXTURE_2D, tex, 0);
        rt.namedFbos.set(fSpec.name, { fbo, tex, w: fw, h: fh });
      }
    }

    let prevTex = inputTex;
    let prevW = outW, prevH = outH;
    gl.bindVertexArray(customQuadVao);
    for (let pi = 0; pi < rt.passes.length; pi++) {
      const cp = rt.passes[pi];
      const ps = cp.ps;
      const isLast = pi === rt.passes.length - 1;
      const targetNamed = ps.target ? rt.namedFbos.get(ps.target) : null;
      const dstW = targetNamed ? targetNamed.w : outW;
      const dstH = targetNamed ? targetNamed.h : outH;
      let scratchFbo = null;
      if (!targetNamed && !isLast) {
        if (!rt.scratchFbos || rt.scratchFbos.w !== dstW || rt.scratchFbos.h !== dstH) {
          if (rt.scratchFbos) { for (const s of rt.scratchFbos.slots) { gl.deleteFramebuffer(s.fbo); gl.deleteTexture(s.tex); } }
          rt.scratchFbos = createFboPair(dstW, dstH);
        }
        scratchFbo = rt.scratchFbos.slots[(pi + 1) % 2];
      }
      const dstFbo = targetNamed ? targetNamed.fbo : (scratchFbo ? scratchFbo.fbo : outFbo);

      gl.bindFramebuffer(gl.FRAMEBUFFER, dstFbo);
      gl.viewport(0, 0, dstW, dstH);
      gl.disable(gl.DEPTH_TEST);
      gl.disable(gl.CULL_FACE);
      setGlBlend(isLast ? 'opaque' : 'opaque');
      gl.useProgram(cp.prog);

      const bindSlot = (slot, texObj, tw, th) => {
        gl.activeTexture(gl.TEXTURE0 + slot);
        gl.bindTexture(gl.TEXTURE_2D, texObj || whiteTex);
        gl.uniform4f(cp.loc('g_Texture' + slot + 'Resolution'), tw, th, tw, th);
        gl.uniform4f(cp.loc('g_Texture' + slot + 'Rotation'), 1, 0, 0, 1);
        gl.uniform2f(cp.loc('g_Texture' + slot + 'Translation'), 0, 0);
      };

      bindSlot(0, prevTex, prevW, prevH);
      for (let slot = 1; slot < 8; slot++) {
        const entry = cp.textures[slot];
        if (typeof entry === 'string') {
          if (entry === '_rt_FullFrameBuffer' || entry === '_rt_MipMappedFrameBuffer')
            bindSlot(slot, sceneBgTex || prevTex, outW, outH);
          else if (rt.namedFbos.has(entry)) {
            const nf = rt.namedFbos.get(entry);
            bindSlot(slot, nf.tex, nf.w, nf.h);
          } else bindSlot(slot, whiteTex, 1, 1);
        } else if (entry && entry.ready && entry.glTex) {
          bindSlot(slot, entry.glTex, entry.img?.naturalWidth || 1, entry.img?.naturalHeight || 1);
        } else {
          bindSlot(slot, whiteTex, 1, 1);
        }
      }
      for (const b of (ps.binds || [])) {
        if (b.name === 'previous') bindSlot(b.index, prevTex, prevW, prevH);
        else if (b.name === '_rt_FullFrameBuffer' || b.name === '_rt_MipMappedFrameBuffer') bindSlot(b.index, sceneBgTex || prevTex, outW, outH);
        else if (rt.namedFbos.has(b.name)) {
          const nf = rt.namedFbos.get(b.name);
          bindSlot(b.index, nf.tex, nf.w, nf.h);
        }
      }

      gl.uniformMatrix4fv(cp.loc('g_ModelViewProjectionMatrix'), false, identMat4);
      gl.uniformMatrix4fv(cp.loc('g_EffectTextureProjectionMatrix'), false, uvProjMat4);
      gl.uniformMatrix4fv(cp.loc('g_EffectTextureProjectionMatrixInverse'), false, uvProjInvMat4);
      gl.uniformMatrix4fv(cp.loc('g_EffectModelViewProjectionMatrix'), false, identMat4);
      gl.uniform1f(cp.loc('g_Time'), t);
      gl.uniform1f(cp.loc('g_Frametime'), dt);
      gl.uniform1f(cp.loc('g_Daytime'), daytime);
      gl.uniform3f(cp.loc('g_Screen'), dstW, dstH, dstW / Math.max(1, dstH));
      gl.uniform2f(cp.loc('g_PointerPosition'), mouseNx, 1 - mouseNy);
      gl.uniform2f(cp.loc('g_PointerPositionLast'), lastMouseNx, 1 - lastMouseNy);
      gl.uniform2f(cp.loc('g_ParallaxPosition'), cx * 0.5 + 0.5, cy * 0.5 + 0.5);
      weShaderRt.bindAudioUniforms(cp.loc, audioSpectrum128);
      gl.vertexAttrib4f(7, 1, 1, 1, 1);
      gl.vertexAttrib4f(2, 0, 0, 1, 0);
      gl.drawArrays(gl.TRIANGLE_STRIP, 0, 4);

      if (targetNamed) { prevTex = targetNamed.tex; prevW = targetNamed.w; prevH = targetNamed.h; }
      else if (scratchFbo) { prevTex = scratchFbo.tex; prevW = dstW; prevH = dstH; }
    }
    gl.bindVertexArray(null);
  }

  // ---- Ebenen laden (Bilder, Videos, Puppet-.mdl, Custom-Shader, Multi-Atlas-Spritesheets, Effekt-Masken/Flowmaps/Blend-Texturen) ----
  const runtimeLayers = (scene.layers || []).map((l, idx) => {
    const effects = l.effects || [];
    const hasScroll = effects.some(e => e.kind === 'scroll');
    const hasShaderFx = effects.length > 0;
    const isBaseLayer = !!(l.fullCover || l.blend === 'opaque');
    const fxPasses = effects.map(ef => ({
      spec: ef,
      pack: packEffects([ef], isBaseLayer),
      customRt: ef.customPipeline ? compileCustomPipeline(ef.customPipeline) : null,
      maskTex: ef.maskSrc ? loadTexObj(ef.maskSrc, false, false) : null,
      flowTex: ef.flowSrc ? loadTexObj(ef.flowSrc, false, false) : null,
      blendTex: ef.blendSrc ? loadTexObj(ef.blendSrc, false, false) : null
    }));
    const puppetRt = l.puppet ? initPuppetRuntime(l.puppet) : null;
    const item = {
      kind: 'layer',
      zOrder: l.zOrder ?? idx,
      spec: l,
      tint: parseHexRgb(l.tint),
      tex: null,
      atlases: null,
      video: null,
      domVideo: null,
      videoGlTex: null,
      puppetRt,
      fxPasses,
      ready: !!(l.isSolid || l.isEffectLayer),
      frameIdx: 0,
      frameAcc: 0,
      seed: idx * 1.73,
      spinSpeed: fxPasses.reduce((a, p) => a + (p.maskTex ? 0 : (p.pack.spinSpeed || 0)), 0),
      audioScale: fxPasses.reduce((a, p) => Math.max(a, p.pack.audioScale || 0), 0)
    };

    if (l.isVideo) {
      const v = document.createElement('video');
      v.dataset.baseVolume = '1';
      v.src = l.src;
      v.autoplay = true;
      v.loop = true;
      v.playsInline = true;
      v.preload = 'auto';
      v.muted = !!window.__feMuted;
      v.volume = Math.max(0, Math.min(1, Number(window.__feVolume ?? 0.65)));
      v.addEventListener('loadeddata', () => { item.ready = true; });
      if (l.fullCover && idx === 0 && !hasShaderFx && !puppetRt && !l.originAnim && !l.scaleAnim && !l.angleAnim && !l.alphaAnim && !l.tint && (l.alpha ?? 1) >= 0.99 && l.parentId == null && (l.blend === 'normal' || l.blend === 'opaque') && !(scene.layers || []).some(x => x.isEffectLayer) && !scene.bloom) {
        videoHost.appendChild(v);
        item.domVideo = v;
      } else {
        v.style.cssText = 'position:fixed;left:-9999px;top:-9999px;width:1px;height:1px;opacity:0.001;pointer-events:none;';
        document.body.appendChild(v);
        item.video = v;
        if (useGl) item.videoGlTex = createGlTex(null, false);
      }
      v.play().catch(() => { v.muted = true; v.play().catch(() => {}); });
    } else if (!l.isSolid && !l.isEffectLayer) {
      const wrapRep = hasScroll && !l.clampUVs;
      if (l.atlasFiles && l.atlasFiles.length > 1) {
        item.atlases = l.atlasFiles.map(src => loadTexObj(src, false, l.nearest));
        item.tex = item.atlases[0];
      } else if (l.src) {
        item.tex = loadTexObj(l.src, wrapRep, l.nearest);
      }
    }
    const lo = nodeIdLayerMap.get(l.id);
    if (lo) {
      lo.size = new Vec2(l.width || 0, l.height || 0);
      lo.getEffectCount = () => fxPasses.length;
      lo.getEffect = k => typeof k === 'number' ? fxPasses[k]?.spec : fxPasses.find(p => p.spec.kind === k)?.spec || null;
      if (item.video || item.domVideo) {
        const vid = item.video || item.domVideo;
        lo.play = () => vid.play().catch(() => {});
        lo.pause = () => vid.pause();
        lo.stop = () => { vid.pause(); vid.currentTime = 0; };
        lo.isPlaying = () => !vid.paused && !vid.ended;
      }
    }
    return item;
  });

  function blendModeToId(m) {
    switch (m) {
      case 'darken': return 1;
      case 'multiply': return 2;
      case 'lighten': return 3;
      case 'screen': return 4;
      case 'colordodge': return 5;
      case 'add': case 'additive': return 6;
      case 'overlay': return 7;
      case 'softlight': return 8;
      case 'subtract': return 9;
      default: return 0;
    }
  }

  function packEffects(effects, isBaseLayer) {
    const p = {
      waterWaves: [0, 3, 20, 0],
      waterRipple: [0, 2, 12, 0],
      waterFlow: [0, 0.35, 0, 0],
      shake: [0, 2.5, 2.2, 0],
      sway: [0, 1.5, 2.0, 1.4],
      swayDir: [1.0, 0.25, 0, 0],
      scroll: [0, 0, 0, isBaseLayer ? 1 : 0],
      pulseGlow: [0, 2, 0, 0],
      pulseExtra: [0, 1, 0, 3],
      colorFx: [0, 0, 0, 0],
      extraFx: [0, 0, 0, 0],
      opacityFx: [0, 1, 0, 0],
      blendFx: [0, 1, 0, 0],
      tintFx: [1, 1, 1, 0],
      colorAdj: [1, 1, 1, 0],
      colorKey: [0, 0, 0, -1],
      reflRefr: [0, 0.5, 0, 0],
      uvXform: [0, 0, 1, 1],
      uvRot: 0,
      mouseFx: [0.5, 0.5, 0, 2],
      newFx: [0, 0, 0, 0],
      newFx2: [0, 0, 0, 0],
      glint: [0, 0.65, 0, 0],
      extraFx2: [0, 0, 0, 0],
      fxColor: [1, 1, 1],
      spinSpeed: 0,
      audioScale: 0
    };
    for (const e of effects) {
      if (e.color) p.fxColor = parseHexRgb(e.color);
      switch (e.kind) {
        case 'opacity':
          p.opacityFx = [1, Math.max(0, Math.min(2, e.amount ?? 1)), e.invert ? 1 : 0, 0];
          break;
        case 'blend':
          p.blendFx = [1, Math.max(0, Math.min(2, e.amount ?? 1)), blendModeToId(e.blendMode), 0];
          break;
        case 'tint': {
          const tc = parseHexRgb(e.color || '#ffffff');
          p.tintFx = [tc[0], tc[1], tc[2], Math.max(0, Math.min(1, e.amount ?? 1))];
          break;
        }
        case 'color':
          p.colorAdj = [e.brightness ?? 1, e.contrast ?? 1, e.saturation ?? 1, e.hue ?? 0];
          break;
        case 'colorkey': {
          const kc = parseHexRgb(e.color || '#000000');
          p.colorKey = [kc[0], kc[1], kc[2], Math.max(0, e.tolerance ?? 0.12)];
          p.mouseFx[3] = Math.max(0.01, e.fuzziness ?? 0.08);
          break;
        }
        case 'reflection':
          p.reflRefr[0] = Math.max(p.reflRefr[0], Math.max(0, Math.min(1, e.amount ?? 0.7)));
          p.reflRefr[1] = e.offsetY ?? 0.5;
          p.reflRefr[2] = Math.abs(e.dirX ?? 0) > Math.abs(e.dirY ?? 1) ? 1 : 0;
          break;
        case 'refraction':
          p.reflRefr[3] = Math.max(p.reflRefr[3], Math.abs(e.strength ?? 0.08));
          break;
        case 'transform':
          p.uvXform = [e.offsetX ?? 0, e.offsetY ?? 0, e.scaleX ?? 1, e.scaleY ?? 1];
          p.uvRot = e.angle ?? 0;
          break;
        case 'cursorripple':
        case 'fluidsimulation':
          p.mouseFx[2] = Math.max(p.mouseFx[2], Math.abs(e.strength ?? 0.08));
          p.mouseFx[3] = e.speed ?? 2.2;
          break;
        case 'invert': p.extraFx2[0] = 1; break;
        case 'grayscale': p.extraFx2[0] = 2; break;
        case 'sepia': p.extraFx2[0] = 3; break;
        case 'xray': p.extraFx2[0] = 4; break;
        case 'posterize': p.extraFx2[1] = Math.max(2, e.scale ?? 6); break;
        case 'sharpen': p.extraFx2[1] = -Math.max(0.2, Math.min(1.8, e.strength ?? 0.6)); break;
        case 'emboss': p.extraFx2[1] = -(2.0 + Math.max(0.2, Math.min(2.0, e.strength ?? 0.8))); break;
        case 'kaleidoscope': p.extraFx2[2] = Math.max(3, Math.min(24, e.scale ?? 6)); break;
        case 'halftone': p.extraFx2[2] = Math.max(50, Math.min(240, e.scale ?? 90)); break;
        case 'caustics': p.extraFx2[3] = Math.max(p.extraFx2[3], Math.abs(e.strength ?? 0.45)); break;
        case 'iris': p.extraFx2[3] = -Math.max(0.2, Math.abs(e.strength ?? 0.6)); break;
        case 'waterwaves':
          p.waterWaves = [Math.max(p.waterWaves[0], Math.abs(e.strength ?? 0.04)), e.speed ?? 3, e.scale ?? 20, e.angle ?? Math.atan2(e.dirY ?? 1, e.dirX ?? 0)];
          break;
        case 'waterripple':
          p.waterRipple = [Math.max(p.waterRipple[0], Math.abs(e.strength ?? 0.03)), e.speed ?? 2, e.scale ?? 12, 1];
          break;
        case 'waterflow':
          p.waterFlow = [Math.max(p.waterFlow[0], Math.abs(e.strength ?? 0.08)), e.speed ?? 0.35, e.phase ?? 0, 1];
          break;
        case 'shake':
          p.shake = [Math.max(p.shake[0], Math.abs(e.strength ?? 0.06)), e.speed ?? 2.2, e.scale ?? 2.2, e.phase ?? 0];
          p.swayDir = [e.dirX ?? 1.0, e.dirY ?? 0.35, e.phase ?? 0, e.friction ?? 0];
          break;
        case 'foliagesway':
          p.sway = [Math.max(p.sway[0], Math.abs(e.strength ?? 0.06)), e.speed ?? 1.5, e.scale ?? 2.0, e.power ?? 1.4];
          p.swayDir = [e.dirX ?? 1.0, e.dirY ?? 0.25, e.phase ?? 0, e.friction ?? 0];
          break;
        case 'scroll': {
          let sx = e.speedX ?? 0, sy = e.speedY ?? 0;
          if (!e.hasExplicitScroll && sx === 0 && sy === 0 && (e.speed ?? 0) !== 0) sx = e.speed * 0.06;
          p.scroll = [sx, sy, (sx !== 0 || sy !== 0) ? 1 : 0, isBaseLayer ? 1 : 0];
          break;
        }
        case 'pulse': {
          const flags = (e.pulseAlpha !== false ? 1 : 0) | (e.pulseColor !== false ? 2 : 0);
          p.pulseGlow[0] = Math.max(p.pulseGlow[0], Math.min(0.95, Math.abs(e.amount ?? 0.4)));
          p.pulseGlow[1] = e.speed ?? 2.0;
          p.pulseExtra = [e.min ?? 0, e.max ?? 1, e.phase ?? 0, flags];
          break;
        }
        case 'glow':
          p.pulseGlow[2] = Math.max(p.pulseGlow[2], Math.abs(e.strength ?? 0.45));
          break;
        case 'godrays':
          p.pulseGlow[3] = Math.max(p.pulseGlow[3], Math.abs(e.strength ?? 0.45));
          break;
        case 'fire':
          p.extraFx[0] = Math.max(p.extraFx[0], Math.abs(e.strength ?? 0.45));
          break;
        case 'clouds':
          p.extraFx[1] = Math.max(p.extraFx[1], Math.abs(e.strength ?? 0.35));
          break;
        case 'blur':
          p.extraFx[2] = Math.max(p.extraFx[2], Math.abs(e.strength ?? 0.5));
          break;
        case 'radialblur':
          p.newFx2[3] = Math.max(p.newFx2[3], Math.abs(e.strength ?? 0.35));
          break;
        case 'depthparallax':
          p.newFx[0] = Math.max(p.newFx[0], Math.abs(e.strength ?? 0.04) * Math.max(0.2, Math.abs(e.scale ?? 1)));
          break;
        case 'edgeglow':
          p.newFx[1] = Math.max(p.newFx[1], Math.abs(e.strength ?? 0.7));
          break;
        case 'fisheye':
          p.newFx[2] = e.strength ?? 0.35;
          break;
        case 'swirl':
          p.newFx[3] = e.strength ?? 1.2;
          break;
        case 'scanlines':
          p.newFx2[0] = Math.max(p.newFx2[0], Math.abs(e.strength ?? 0.35));
          break;
        case 'filmgrain':
          p.newFx2[1] = Math.max(p.newFx2[1], Math.abs(e.strength ?? 0.14));
          break;
        case 'pixelate':
          p.newFx2[2] = Math.max(p.newFx2[2], Math.max(4, e.scale ?? 96));
          break;
        case 'glint':
          p.glint[0] = Math.max(p.glint[0], Math.abs(e.strength ?? 0.55));
          p.glint[1] = e.speed ?? 0.65;
          break;
        case 'audio':
          p.extraFx[3] = Math.max(p.extraFx[3], Math.abs(e.strength ?? 0.35));
          p.audioScale = Math.max(p.audioScale, 0.08);
          break;
        case 'hueshift':
          p.colorFx[0] = e.speed ?? 0.25;
          break;
        case 'chromatic': {
          const cs = Math.abs(e.strength ?? 0.008);
          p.colorFx[1] = Math.max(p.colorFx[1], Math.min(0.014, cs > 0.03 ? cs * 0.008 : cs));
          break;
        }
        case 'glitch':
          p.colorFx[2] = Math.max(p.colorFx[2], Math.abs(e.strength ?? 0.25));
          break;
        case 'vignette':
          p.colorFx[3] = Math.max(p.colorFx[3], Math.abs(e.strength ?? 0.45));
          break;
        case 'spin':
          p.spinSpeed += (e.speed ?? 0.5);
          if (e.maskSrc) p.glint[2] += (e.speed ?? 0.5);
          break;
      }
    }
    return p;
  }

  // ---- Vollwertige 1:1 Partikel-Emitter (Rate, DistMin, Color/Alpha/SizeChange, Oscillate, Vortex, MouseAttract, Trails, 3D-Flutter) ----
  function lerpColor(c0, c1, t) {
    return [c0[0] + (c1[0] - c0[0]) * t, c0[1] + (c1[1] - c0[1]) * t, c0[2] + (c1[2] - c0[2]) * t];
  }
  function createParticleEmitter(p, idx) {
    let tex = null, atlases = null;
    if (p.atlasFiles && p.atlasFiles.length > 1) {
      atlases = p.atlasFiles.map(src => loadTexObj(src, false, false));
      tex = atlases[0];
    } else if (p.src) {
      tex = loadTexObj(p.src, false, false);
    }
    const c0 = parseHexRgb(p.colorMin), c1 = parseHexRgb(p.colorMax);
    const palette = p.colorList && p.colorList.length ? p.colorList.map(parseHexRgb) : null;
    const colStart = p.colorStart ? parseHexRgb(p.colorStart) : null;
    const colEnd = p.colorEnd ? parseHexRgb(p.colorEnd) : null;
    const maxCount = Math.min(p.count ?? 48, 4096);
    const speedMul = p.speedMult ?? 1;
    const frameCount = p.frames ? p.frames.length : 0;
    const avgLife = ((p.lifeMin ?? 2) + (p.lifeMax ?? 6)) * 0.5;
    const rate = p.rate ?? 12;
    const targetInitial = p.emitFollowMouse ? 0 : Math.min(maxCount, Math.max(p.instantaneous || 0, rate > 0 ? Math.ceil(rate * avgLife) : maxCount));
    const emitZones = (p.emitZones && p.emitZones.length)
      ? p.emitZones
      : [{ originX: p.emitOriginX ?? 0, originY: p.emitOriginY ?? 0, emitW: p.emitW ?? 0, emitH: p.emitH ?? 0, distMinX: p.distMinX ?? 0, distMinY: p.distMinY ?? 0, sphere: !!p.sphereEmitter, weight: 1 }];
    const totalZoneW = emitZones.reduce((a, z) => a + (z.weight || 1), 0) || 1;
    function pickZone() {
      if (emitZones.length === 1) return emitZones[0];
      let r = Math.random() * totalZoneW;
      for (const z of emitZones) { r -= (z.weight || 1); if (r <= 0) return z; }
      return emitZones[0];
    }

    function spawnDot(prewarm, overrideX, overrideY) {
      const z = pickZone();
      let sx, sy, radDirX = 0, radDirY = 0;
      if (overrideX != null && overrideY != null) {
        sx = overrideX; sy = overrideY;
      } else if (z.sphere) {
        const a = Math.random() * Math.PI * 2;
        radDirX = Math.cos(a); radDirY = Math.sin(a);
        const rxMax = (z.emitW ?? 0) * 0.5, ryMax = (z.emitH ?? 0) * 0.5;
        const rxMin = Math.min(rxMax, z.distMinX ?? 0), ryMin = Math.min(ryMax, z.distMinY ?? 0);
        const rf = Math.sqrt(Math.random());
        sx = (z.originX ?? 0) + radDirX * (rxMin + rf * (rxMax - rxMin));
        sy = (z.originY ?? 0) + radDirY * (ryMin + rf * (ryMax - ryMin));
      } else {
        let bx = (Math.random() - 0.5) * (z.emitW ?? 0);
        let by = (Math.random() - 0.5) * (z.emitH ?? 0);
        if ((z.distMinX ?? 0) > 0 && Math.abs(bx) < z.distMinX) bx = (bx < 0 ? -1 : 1) * (z.distMinX + Math.random() * Math.max(0, (z.emitW ?? 0) * 0.5 - z.distMinX));
        if ((z.distMinY ?? 0) > 0 && Math.abs(by) < z.distMinY) by = (by < 0 ? -1 : 1) * (z.distMinY + Math.random() * Math.max(0, (z.emitH ?? 0) * 0.5 - z.distMinY));
        sx = (z.originX ?? 0) + bx;
        sy = (z.originY ?? 0) + by;
      }
      const lifeMin = p.lifeMin ?? 2;
      const lifeMax = Math.max(lifeMin + 0.1, p.lifeMax ?? 6);
      const life = lifeMin + Math.random() * (lifeMax - lifeMin);
      const age = prewarm ? Math.random() * life : 0;

      // Lokale Geschwindigkeit (+ optional Radial-Geschwindigkeit für Sphere-Emitter!)
      let vx = ((p.vxMin ?? 0) + Math.random() * ((p.vxMax ?? 0) - (p.vxMin ?? 0))) * speedMul;
      let vy = ((p.vyMin ?? 0) + Math.random() * ((p.vyMax ?? 0) - (p.vyMin ?? 0))) * speedMul;
      if (Math.abs(p.radialSpeedMax ?? 0) > 0.01 || Math.abs(p.radialSpeedMin ?? 0) > 0.01) {
        const ra = (radDirX === 0 && radDirY === 0) ? Math.random() * Math.PI * 2 : Math.atan2(radDirY, radDirX);
        const rs = ((p.radialSpeedMin ?? 0) + Math.random() * ((p.radialSpeedMax ?? 0) - (p.radialSpeedMin ?? 0))) * speedMul;
        vx += Math.cos(ra) * rs;
        vy += Math.sin(ra) * rs;
      }
      const gxW = (p.gravityX ?? 0) * speedMul, gyW = (p.gravityY ?? 0) * speedMul;
      const ca0 = Math.cos(p.angleRad ?? 0), sa0 = Math.sin(p.angleRad ?? 0);
      const sx0 = Math.abs(p.scaleX ?? 1) > 1e-4 ? (p.scaleX ?? 1) : 1;
      const sy0 = Math.abs(p.scaleY ?? 1) > 1e-4 ? (p.scaleY ?? 1) : 1;
      const gx = (gxW * ca0 + gyW * sa0) / sx0;
      const gy = (-gxW * sa0 + gyW * ca0) / sy0;
      const drag = p.drag ?? 0;
      const hasDrag = drag > 0.05;
      const effT = hasDrag ? (1 - Math.exp(-drag * age)) / drag : age;
      const gravTerm = hasDrag ? (age - effT) / drag : 0.5 * effT * effT;
      const decay = hasDrag ? Math.exp(-drag * age) : 1;
      const curVx = vx * decay + gx * effT;
      const curVy = vy * decay + gy * effT;

      const sizeMin = p.sizeMin ?? 10;
      const sizeMax = Math.max(sizeMin, p.sizeMax ?? 28);
      const alphaMin = p.alphaMin ?? 1.0;
      const alphaMax = Math.max(alphaMin, p.alphaMax ?? 1.0);
      const rotMin = p.rotMin ?? 0, rotMax = p.rotMax ?? 0;
      const angMin = p.angVelMin ?? 0, angMax = p.angVelMax ?? 0;
      const col = palette ? palette[Math.floor(Math.random() * palette.length)] : lerpColor(c0, c1, Math.random());

      return {
        x: sx + vx * effT + gx * gravTerm,
        y: sy + vy * effT + gy * gravTerm,
        vx: curVx,
        vy: curVy,
        life, age,
        sz: sizeMin + Math.random() * (sizeMax - sizeMin),
        alpha: alphaMin + Math.random() * (alphaMax - alphaMin),
        rot: rotMin + Math.random() * (rotMax - rotMin),
        rotX: (p.rotXMin ?? 0) + Math.random() * ((p.rotXMax ?? 0) - (p.rotXMin ?? 0)),
        rotY: (p.rotYMin ?? 0) + Math.random() * ((p.rotYMax ?? 0) - (p.rotYMin ?? 0)),
        angVel: (angMin + Math.random() * (angMax - angMin)) * speedMul,
        angVelX: ((p.angVelXMin ?? 0) + Math.random() * ((p.angVelXMax ?? 0) - (p.angVelXMin ?? 0))) * speedMul,
        angVelY: ((p.angVelYMin ?? 0) + Math.random() * ((p.angVelYMax ?? 0) - (p.angVelYMin ?? 0))) * speedMul,
        col,
        framePick: frameCount > 1 ? Math.floor(Math.random() * frameCount) : 0,
        ph: Math.random() * Math.PI * 2
      };
    }
    const dots = Array.from({ length: targetInitial }, () => spawnDot(true));
    const childEmitters = (p.children || []).filter(c => c && c.particle).map((c, ci) => ({
      type: c.type || 'static',
      probability: c.probability ?? 1,
      emitter: createParticleEmitter(c.particle, idx * 10 + ci + 1)
    }));
    for (const ce of childEmitters) {
      if (ce.type !== 'static') ce.emitter.dots.length = 0;
    }
    return { kind: 'particle', zOrder: p.zOrder ?? (10000 + idx), spec: p, tex, atlases, colStart, colEnd, maxCount, rate, spawnAcc: 0, dots, spawnDot, childEmitters };
  }
  const emitters = (scene.particles || []).map((p, idx) => createParticleEmitter(p, idx));

  // Text-Objekte (mit SceneScript & exakter Z-Reihenfolge!)
  const runtimeTexts = (scene.texts || []).map((txt, idx) => {
    const item = {
      kind: 'text',
      zOrder: txt.zOrder ?? (20000 + idx),
      spec: txt,
      script: null,
      curText: txt.text || ''
    };
    const lo = nodeIdLayerMap.get(txt.id) || { id: txt.id, name: txt.name || '' };
    if (!Object.getOwnPropertyDescriptor(lo, 'text')) {
      Object.defineProperty(lo, 'text', {
        get: () => item.curText,
        set: v => { item.curText = String(v ?? ''); },
        configurable: true
      });
    }
    item.script = compileSceneScript(txt.textScript, lo);
    return item;
  });
  for (const sc of allCompiledScripts) {
    if (!sc.dead && sc.applyUserProperties) {
      try { sc.applyUserProperties(scriptUserProps); } catch {}
    }
  }

  // Exakte Z-Reihenfolge aus scene.json (Ebenen, Partikel & Texte gemischt in Original-Reihenfolge!)
  const renderQueue = [...runtimeLayers, ...emitters, ...runtimeTexts].sort((a, b) => a.zOrder - b.zOrder);
  const needsSceneFbo = useGl && (runtimeLayers.some(l => l.spec.isEffectLayer) || !!scene.bloom);

  // Maus-Parallax & SceneScript Interaktive Cursor-Events (Hit-Testing auf Ebenen!)
  let tx = 0, ty = 0, cx = 0, cy = 0, mouseNx = 0.5, mouseNy = 0.5;
  const hoveredLayers = new Set();
  function hitTestScriptLayers(sx, sy) {
    const hits = new Set();
    for (const item of runtimeLayers) {
      const b = item._lastBounds;
      if (!b) continue;
      if (sx >= b.x - b.w * 0.5 && sx <= b.x + b.w * 0.5 && sy >= b.y - b.h * 0.5 && sy <= b.y + b.h * 0.5)
        hits.add(item.spec.id);
    }
    return hits;
  }
  function dispatchLayerCursor(hook, sx, sy, hits) {
    const ev = { screenPosition: new Vec2(sx / Math.max(1, cw), 1 - sy / Math.max(1, ch)), worldPosition: scriptInput.cursorWorldPosition.copy() };
    for (const sc of allCompiledScripts) {
      if (sc.dead || !sc[hook]) continue;
      if (!hits || !sc.layerObj || sc.layerObj.id == null || hits.has(sc.layerObj.id)) {
        try { sc[hook](ev); } catch {}
      }
    }
  }
  window.addEventListener('mousemove', e => {
    mouseNx = e.clientX / Math.max(1, cw);
    mouseNy = e.clientY / Math.max(1, ch);
    tx = (mouseNx - 0.5) * 2;
    ty = (mouseNy - 0.5) * 2;
    if (allCompiledScripts.length > 0) {
      const hits = hitTestScriptLayers(e.clientX, e.clientY);
      const enterSet = new Set(), leaveSet = new Set();
      for (const id of hits) if (!hoveredLayers.has(id)) { hoveredLayers.add(id); enterSet.add(id); }
      for (const id of hoveredLayers) if (!hits.has(id)) { hoveredLayers.delete(id); leaveSet.add(id); }
      if (enterSet.size) dispatchLayerCursor('cursorEnter', e.clientX, e.clientY, enterSet);
      if (leaveSet.size) dispatchLayerCursor('cursorLeave', e.clientX, e.clientY, leaveSet);
      dispatchLayerCursor('cursorMove', e.clientX, e.clientY, hits);
    }
  });
  window.addEventListener('mousedown', e => {
    if (e.button === 0) scriptInput.cursorLeftDown = true;
    if (allCompiledScripts.length > 0) dispatchLayerCursor('cursorDown', e.clientX, e.clientY, hitTestScriptLayers(e.clientX, e.clientY));
  });
  window.addEventListener('mouseup', e => {
    if (e.button === 0) scriptInput.cursorLeftDown = false;
    if (allCompiledScripts.length > 0) dispatchLayerCursor('cursorUp', e.clientX, e.clientY, hitTestScriptLayers(e.clientX, e.clientY));
  });
  window.addEventListener('click', e => {
    if (allCompiledScripts.length > 0) dispatchLayerCursor('cursorClick', e.clientX, e.clientY, hitTestScriptLayers(e.clientX, e.clientY));
  });

  function setGlBlend(mode) {
    gl.enable(gl.BLEND);
    gl.blendEquation(gl.FUNC_ADD);
    if (mode === 'lighter') gl.blendFuncSeparate(gl.SRC_ALPHA, gl.ONE, gl.ONE, gl.ONE_MINUS_SRC_ALPHA);
    else if (mode === 'screen') gl.blendFuncSeparate(gl.ONE, gl.ONE_MINUS_SRC_COLOR, gl.ONE, gl.ONE_MINUS_SRC_ALPHA);
    else if (mode === 'multiply') gl.blendFuncSeparate(gl.DST_COLOR, gl.ONE_MINUS_SRC_ALPHA, gl.ONE, gl.ONE_MINUS_SRC_ALPHA);
    else if (mode === 'darken') { gl.blendEquation(gl.MIN); gl.blendFunc(gl.ONE, gl.ONE); }
    else if (mode === 'lighten') { gl.blendEquation(gl.MAX); gl.blendFunc(gl.ONE, gl.ONE); }
    else if (mode === 'subtract') { gl.blendEquation(gl.FUNC_REVERSE_SUBTRACT); gl.blendFuncSeparate(gl.SRC_ALPHA, gl.ONE, gl.ONE, gl.ONE_MINUS_SRC_ALPHA); }
    else if (mode === 'opaque') gl.disable(gl.BLEND);
    else gl.blendFuncSeparate(gl.SRC_ALPHA, gl.ONE_MINUS_SRC_ALPHA, gl.ONE, gl.ONE_MINUS_SRC_ALPHA);
  }

  function frameUvs(frame, atlasW, atlasH) {
    if (!frame || atlasW <= 0 || atlasH <= 0) {
      return { arr: [0, 0, 1, 0, 0, 1, 1, 1], min: [0, 0], size: [1, 1] };
    }
    const x0 = frame.x / atlasW, y0 = frame.y / atlasH;
    const ux = frame.w / atlasW, uy = frame.wy / atlasH;
    const vx = frame.hx / atlasW, vy = frame.h / atlasH;
    const tl = [x0, y0];
    const tr = [x0 + ux, y0 + uy];
    const bl = [x0 + vx, y0 + vy];
    const br = [x0 + ux + vx, y0 + uy + vy];
    const minX = Math.min(tl[0], tr[0], bl[0], br[0]);
    const minY = Math.min(tl[1], tr[1], bl[1], br[1]);
    const maxX = Math.max(tl[0], tr[0], bl[0], br[0]);
    const maxY = Math.max(tl[1], tr[1], bl[1], br[1]);
    return {
      arr: [tl[0], tl[1], tr[0], tr[1], bl[0], bl[1], br[0], br[1]],
      min: [minX, minY],
      size: [Math.max(0.0001, maxX - minX), Math.max(0.0001, maxY - minY)]
    };
  }

  const tmpUvArr = new Float32Array(8);
  function drawGlGeom(tex, maskTex, flowTex, blendTex, isSolid, centerX, centerY, drawW, drawH, angleRad, tint, alpha, blend, uvInfo, fxPack, t, resW, resH, flipY, puppetRt, baseW, baseH, bloomCfg) {
    setGlBlend(blend);
    gl.useProgram(glProg);

    const aPos = gl.getAttribLocation(glProg, 'aPos');
    const aUv = gl.getAttribLocation(glProg, 'aUv');
    if (puppetRt && puppetRt.posBuf && puppetRt.uvBuf && puppetRt.idxBuf) {
      gl.bindBuffer(gl.ARRAY_BUFFER, puppetRt.posBuf);
      gl.enableVertexAttribArray(aPos);
      gl.vertexAttribPointer(aPos, 2, gl.FLOAT, false, 0, 0);
      gl.bindBuffer(gl.ARRAY_BUFFER, puppetRt.uvBuf);
      gl.enableVertexAttribArray(aUv);
      gl.vertexAttribPointer(aUv, 2, gl.FLOAT, false, 0, 0);
      gl.bindBuffer(gl.ELEMENT_ARRAY_BUFFER, puppetRt.idxBuf);
      gl.uniform1i(glUniforms.uIsMesh, 1);
      gl.uniform2f(glUniforms.uBaseSize, baseW || drawW || 1, baseH || drawH || 1);
    } else {
      gl.bindBuffer(gl.ARRAY_BUFFER, glQuadBuf);
      gl.enableVertexAttribArray(aPos);
      gl.vertexAttribPointer(aPos, 2, gl.FLOAT, false, 0, 0);
      gl.bindBuffer(gl.ARRAY_BUFFER, glUvBuf);
      tmpUvArr.set(uvInfo.arr);
      gl.bufferSubData(gl.ARRAY_BUFFER, 0, tmpUvArr);
      gl.enableVertexAttribArray(aUv);
      gl.vertexAttribPointer(aUv, 2, gl.FLOAT, false, 0, 0);
      gl.uniform1i(glUniforms.uIsMesh, 0);
      gl.uniform2f(glUniforms.uBaseSize, 1, 1);
    }

    gl.activeTexture(gl.TEXTURE0);
    gl.bindTexture(gl.TEXTURE_2D, tex || whiteTex);
    gl.uniform1i(glUniforms.uTex, 0);

    gl.activeTexture(gl.TEXTURE1);
    const hasMask = maskTex && maskTex.ready && maskTex.glTex;
    gl.bindTexture(gl.TEXTURE_2D, hasMask ? maskTex.glTex : whiteTex);
    gl.uniform1i(glUniforms.uMask, 1);
    gl.uniform1i(glUniforms.uHasMask, hasMask ? 1 : 0);

    gl.activeTexture(gl.TEXTURE2);
    const hasFlow = flowTex && flowTex.ready && flowTex.glTex;
    gl.bindTexture(gl.TEXTURE_2D, hasFlow ? flowTex.glTex : neutralFlowTex);
    gl.uniform1i(glUniforms.uFlow, 2);
    gl.uniform1i(glUniforms.uHasFlow, hasFlow ? 1 : 0);

    gl.activeTexture(gl.TEXTURE3);
    const hasBlendTex = blendTex && blendTex.ready && blendTex.glTex;
    gl.bindTexture(gl.TEXTURE_2D, hasBlendTex ? blendTex.glTex : whiteTex);
    gl.uniform1i(glUniforms.uBlendTex, 3);
    gl.uniform1i(glUniforms.uHasBlendTex, hasBlendTex ? 1 : 0);

    gl.uniform1i(glUniforms.uIsSolid, isSolid ? 1 : 0);
    gl.uniform1i(glUniforms.uPremul, (blend === 'screen' || blend === 'multiply') ? 1 : 0);
    gl.uniform2f(glUniforms.uRes, resW ?? cw, resH ?? ch);
    gl.uniform2f(glUniforms.uCenter, centerX, centerY);
    gl.uniform2f(glUniforms.uSize, drawW, drawH);
    gl.uniform1f(glUniforms.uAngle, angleRad);
    gl.uniform1f(glUniforms.uFlipY, flipY ? 1.0 : 0.0);
    gl.uniform3f(glUniforms.uTint, tint[0], tint[1], tint[2]);
    gl.uniform1f(glUniforms.uAlpha, Math.max(0, Math.min(1, alpha)));
    gl.uniform1f(glUniforms.uTime, t);
    gl.uniform1f(glUniforms.uAudio, audioBass);
    gl.uniform2f(glUniforms.uUvMin, uvInfo.min[0], uvInfo.min[1]);
    gl.uniform2f(glUniforms.uUvSize, uvInfo.size[0], uvInfo.size[1]);

    if (fxPack) {
      gl.uniform4fv(glUniforms.uWaterWaves, fxPack.waterWaves);
      gl.uniform4fv(glUniforms.uWaterRipple, fxPack.waterRipple);
      gl.uniform4fv(glUniforms.uWaterFlow, fxPack.waterFlow);
      gl.uniform4fv(glUniforms.uShake, fxPack.shake);
      gl.uniform4fv(glUniforms.uSway, fxPack.sway);
      gl.uniform4fv(glUniforms.uSwayDir, fxPack.swayDir);
      gl.uniform4fv(glUniforms.uScroll, fxPack.scroll);
      gl.uniform4fv(glUniforms.uPulseGlow, fxPack.pulseGlow);
      gl.uniform4fv(glUniforms.uPulseExtra, fxPack.pulseExtra);
      gl.uniform4fv(glUniforms.uColorFx, fxPack.colorFx);
      gl.uniform4fv(glUniforms.uExtraFx, fxPack.extraFx);
      gl.uniform4fv(glUniforms.uOpacityFx, fxPack.opacityFx);
      gl.uniform4fv(glUniforms.uBlendFx, fxPack.blendFx);
      gl.uniform4fv(glUniforms.uTintFx, fxPack.tintFx);
      gl.uniform4fv(glUniforms.uColorAdj, fxPack.colorAdj);
      gl.uniform4fv(glUniforms.uColorKey, fxPack.colorKey);
      gl.uniform4fv(glUniforms.uReflRefr, fxPack.reflRefr);
      gl.uniform4fv(glUniforms.uUvXform, fxPack.uvXform);
      gl.uniform4f(glUniforms.uMouseFx, mouseNx, mouseNy, fxPack.mouseFx[2], fxPack.mouseFx[3]);
      gl.uniform4f(glUniforms.uBloomPass, bloomCfg ? 1 : 0, bloomCfg ? bloomCfg.th : 0.7, bloomCfg ? bloomCfg.str : 1.0, fxPack.uvRot || 0);
      gl.uniform4fv(glUniforms.uNewFx, fxPack.newFx);
      gl.uniform4fv(glUniforms.uNewFx2, fxPack.newFx2);
      gl.uniform4fv(glUniforms.uGlint, fxPack.glint);
      gl.uniform4fv(glUniforms.uExtraFx2, fxPack.extraFx2 || [0,0,0,0]);
      gl.uniform3fv(glUniforms.uFxColor, fxPack.fxColor);
    } else {
      gl.uniform4f(glUniforms.uWaterWaves, 0,0,1,0);
      gl.uniform4f(glUniforms.uWaterRipple, 0,0,1,0);
      gl.uniform4f(glUniforms.uWaterFlow, 0,0,0,0);
      gl.uniform4f(glUniforms.uShake, 0,0,1,0);
      gl.uniform4f(glUniforms.uSway, 0,0,1,1);
      gl.uniform4f(glUniforms.uSwayDir, 1,0,0,0);
      gl.uniform4f(glUniforms.uScroll, 0,0,0,0);
      gl.uniform4f(glUniforms.uPulseGlow, 0,0,0,0);
      gl.uniform4f(glUniforms.uPulseExtra, 0,1,0,3);
      gl.uniform4f(glUniforms.uColorFx, 0,0,0,0);
      gl.uniform4f(glUniforms.uExtraFx, 0,0,0,0);
      gl.uniform4f(glUniforms.uOpacityFx, 0,1,0,0);
      gl.uniform4f(glUniforms.uBlendFx, 0,1,0,0);
      gl.uniform4f(glUniforms.uTintFx, 1,1,1,0);
      gl.uniform4f(glUniforms.uColorAdj, 1,1,1,0);
      gl.uniform4f(glUniforms.uColorKey, 0,0,0,-1);
      gl.uniform4f(glUniforms.uReflRefr, 0,0.5,0,0);
      gl.uniform4f(glUniforms.uUvXform, 0,0,1,1);
      gl.uniform4f(glUniforms.uMouseFx, mouseNx, mouseNy, 0, 2);
      gl.uniform4f(glUniforms.uBloomPass, bloomCfg ? 1 : 0, bloomCfg ? bloomCfg.th : 0.7, bloomCfg ? bloomCfg.str : 1.0, 0);
      gl.uniform4f(glUniforms.uNewFx, 0,0,0,0);
      gl.uniform4f(glUniforms.uNewFx2, 0,0,0,0);
      gl.uniform4f(glUniforms.uGlint, 0,0.65,0,0);
      gl.uniform4f(glUniforms.uExtraFx2, 0,0,0,0);
      gl.uniform3f(glUniforms.uFxColor, 1,1,1);
    }

    if (puppetRt && puppetRt.idxBuf) {
      gl.drawElements(gl.TRIANGLES, puppetRt.idxCount, gl.UNSIGNED_SHORT, 0);
    } else {
      gl.drawArrays(gl.TRIANGLE_STRIP, 0, 4);
    }
  }

  function renderLayerGl(item, activeTex, uvInfo, screenX, screenY, drawW, drawH, rot, alpha, t, dt, targetFbo, targetW, targetH, targetFlipY, sceneBgTex) {
    const l = item.spec;
    const passes = item.fxPasses || [];
    const baseW = l.width || 1920, baseH = l.height || 1080;
    const pup = item.puppetRt;
    const hasAnyCustom = passes.some(p => !!p.customRt);
    const bindTarget = () => {
      gl.bindFramebuffer(gl.FRAMEBUFFER, targetFbo);
      gl.viewport(0, 0, targetW, targetH);
    };

    if (passes.length === 0) {
      bindTarget();
      drawGlGeom(activeTex, null, null, null, l.isSolid, screenX, screenY, drawW, drawH, rot, item.tint, alpha, l.blend, uvInfo, null, t, cw, ch, targetFlipY, pup, baseW, baseH, null);
      return;
    }
    if (passes.length === 1 && !pup && !hasAnyCustom) {
      const p0 = passes[0];
      bindTarget();
      drawGlGeom(activeTex, p0.maskTex, p0.flowTex, p0.blendTex, l.isSolid, screenX, screenY, drawW, drawH, rot, item.tint, alpha, l.blend, uvInfo, p0.pack, t, cw, ch, targetFlipY, null, baseW, baseH, null);
      return;
    }

    // Multi-Pass Ping-Pong FBO (unterstützt Puppet-Skinning, 1:1 Custom WE Shader Pipelines UND Built-in Fallback Passes!)
    const fbos = ensureFbos(Math.abs(drawW) * dpr, Math.abs(drawH) * dpr);
    let curTex = activeTex;
    let curUv = uvInfo;
    let curSolid = l.isSolid;
    const unitUv = { arr: [0, 0, 1, 0, 0, 1, 1, 1], min: [0, 0], size: [1, 1] };
    let slotIdx = 0;

    if (pup || (hasAnyCustom && (curSolid || curUv !== unitUvFull))) {
      const dst = fbos.slots[slotIdx++ % 2];
      gl.bindFramebuffer(gl.FRAMEBUFFER, dst.fbo);
      gl.viewport(0, 0, fbos.w, fbos.h);
      gl.clearColor(0, 0, 0, 0);
      gl.clear(gl.COLOR_BUFFER_BIT);
      drawGlGeom(curTex, null, null, null, curSolid, fbos.w * 0.5, fbos.h * 0.5, fbos.w, fbos.h, 0, [1, 1, 1], 1.0, 'opaque', curUv, null, t, fbos.w, fbos.h, true, pup, baseW, baseH, null);
      curTex = dst.tex;
      curUv = unitUv;
      curSolid = false;
    }

    for (let pi = 0; pi < passes.length; pi++) {
      const pass = passes[pi];
      const isLast = pi === passes.length - 1;
      if (pass.customRt) {
        const dst = fbos.slots[slotIdx++ % 2];
        runCustomPipeline(pass.customRt, curTex, dst.fbo, fbos.w, fbos.h, t, dt, sceneBgTex);
        curTex = dst.tex;
        curUv = unitUv;
        curSolid = false;
        if (isLast) {
          bindTarget();
          drawGlGeom(curTex, null, null, null, false, screenX, screenY, drawW, drawH, rot, item.tint, alpha, l.blend, unitUv, null, t, cw, ch, targetFlipY, null, baseW, baseH, null);
        }
        continue;
      }
      if (!isLast) {
        const dst = fbos.slots[slotIdx++ % 2];
        gl.bindFramebuffer(gl.FRAMEBUFFER, dst.fbo);
        gl.viewport(0, 0, fbos.w, fbos.h);
        gl.clearColor(0, 0, 0, 0);
        gl.clear(gl.COLOR_BUFFER_BIT);
        drawGlGeom(curTex, pass.maskTex, pass.flowTex, pass.blendTex, curSolid, fbos.w * 0.5, fbos.h * 0.5, fbos.w, fbos.h, 0, [1, 1, 1], 1.0, 'opaque', curUv, pass.pack, t, fbos.w, fbos.h, true, null, baseW, baseH, null);
        curTex = dst.tex;
        curUv = unitUv;
        curSolid = false;
      } else {
        bindTarget();
        drawGlGeom(curTex, pass.maskTex, pass.flowTex, pass.blendTex, curSolid, screenX, screenY, drawW, drawH, rot, item.tint, alpha, l.blend, curUv, pass.pack, t, cw, ch, targetFlipY, null, baseW, baseH, null);
      }
    }
  }

  let lastTs = performance.now();
  const unitUvFull = { arr: [0, 0, 1, 0, 0, 1, 1, 1], min: [0, 0], size: [1, 1] };
  function updateAndDrawParticleEmitter(em, isChildEvent, t, dt, ow, oh, offX, offY, coverScale, pAmt, curTargetFbo, curTargetW, curTargetH, curFlipY, parentPw) {
    const p = em.spec;
    const hasOwnNode = p.id != null && nodeMap.has(p.id);
    const pw = hasOwnNode
      ? getWorldTransform(p.id, t)
      : (parentPw || (p.parentId != null ? getWorldTransform(p.parentId, t) : { x: p.x, y: p.y, sx: 1, sy: 1, ang: 0, alpha: 1, vis: true }));
    if (!pw.vis || pw.alpha <= 0.005) return;
    const parAlpha = p.parentId != null ? getWorldTransform(p.parentId, t).alpha : 1;
    const effLayerAlpha = hasOwnNode ? pw.alpha : (parentPw ? parentPw.alpha : (p.layerAlpha ?? 1) * parAlpha);
    const baseX = (hasOwnNode || parentPw) ? pw.x : (p.parentId != null ? pw.x + p.x : p.x);
    const baseY = (hasOwnNode || parentPw) ? pw.y : (p.parentId != null ? pw.y + p.y : p.y);
    const speedMul = p.speedMult ?? 1;
    const pCa = Math.cos(pw.ang || 0), pSa = Math.sin(pw.ang || 0);
    const psx = Math.abs(pw.sx ?? 1) > 1e-4 ? (pw.sx ?? 1) : 1;
    const psy = Math.abs(pw.sy ?? 1) > 1e-4 ? (pw.sy ?? 1) : 1;
    const pScale = ((Math.abs(psx) + Math.abs(psy)) * 0.5) || 1;
    const gxW = (p.gravityX ?? 0) * speedMul;
    const gyW = (p.gravityY ?? 0) * speedMul;
    const gx = (gxW * pCa + gyW * pSa) / psx;
    const gy = (-gxW * pSa + gyW * pCa) / psy;
    const mouseWorldX = mouseNx * ow - baseX;
    const mouseWorldY = (1 - mouseNy) * oh - baseY;

    // Rate-gesteuertes Nachspawnen bis maxCount (+ Audio-Emission & Maus-ControlPoint!)
    if (!isChildEvent && em.rate > 0 && em.dots.length < em.maxCount) {
      const audioMul = (p.audioEmitMult ?? 0) > 0 ? (0.15 + Math.pow(audioBass, p.audioEmitMult) * 4.0) : 1.0;
      em.spawnAcc += em.rate * audioMul * dt;
      while (em.spawnAcc >= 1 && em.dots.length < em.maxCount) {
        em.spawnAcc -= 1;
        const dot = p.emitFollowMouse ? em.spawnDot(false, mouseWorldX, mouseWorldY) : em.spawnDot(false);
        em.dots.push(dot);
        for (const ce of (em.childEmitters || [])) {
          if (ce.type === 'eventspawn' && Math.random() <= ce.probability && ce.emitter.dots.length < ce.emitter.maxCount)
            ce.emitter.dots.push(ce.emitter.spawnDot(false, dot.x, dot.y));
        }
      }
    }

    if (useGl) {
      gl.bindFramebuffer(gl.FRAMEBUFFER, curTargetFbo);
      gl.viewport(0, 0, curTargetW, curTargetH);
    }

    const ropePts = p.ropeMode ? [] : null;
    for (let i = em.dots.length - 1; i >= 0; i--) {
      const d = em.dots[i];
      d.age += dt;
      if (d.age >= d.life) {
        for (const ce of (em.childEmitters || [])) {
          if (ce.type === 'eventdeath' && Math.random() <= ce.probability) {
            for (let k = 0; k < Math.min(8, Math.max(1, ce.emitter.spec.instantaneous || 3)); k++)
              if (ce.emitter.dots.length < ce.emitter.maxCount) ce.emitter.dots.push(ce.emitter.spawnDot(false, d.x, d.y));
          }
        }
        if (isChildEvent || em.rate > 0) em.dots.splice(i, 1);
        else em.dots[i] = p.emitFollowMouse ? em.spawnDot(false, mouseWorldX, mouseWorldY) : em.spawnDot(false);
        continue;
      }
      const dragMul = (p.drag ?? 0) > 0 ? Math.exp(-p.drag * dt) : 1;
      d.vx = (d.vx + gx * dt) * dragMul;
      d.vy = (d.vy + gy * dt) * dragMul;
      if ((p.turbScale ?? 0) > 0) {
        d.vx += Math.sin(t * (p.turbSpeed ?? 1.5) + d.ph + d.y * 0.01) * p.turbScale * dt;
        d.vy += Math.cos(t * (p.turbSpeed ?? 1.5) * 0.8 + d.ph + d.x * 0.01) * p.turbScale * dt;
      }
      if ((p.oscPosScale ?? 0) > 0) {
        d.vx += Math.sin(t * (p.oscPosFreq ?? 1.5) + d.ph) * p.oscPosScale * dt;
        d.vy += Math.cos(t * (p.oscPosFreq ?? 1.5) + d.ph) * p.oscPosScale * dt;
      }
      if (Math.abs(p.vortexSpeed ?? 0) > 0.1) {
        const vdx = d.x - (p.vortexOffX ?? 0), vdy = d.y - (p.vortexOffY ?? 0);
        const vd = Math.hypot(vdx, vdy) || 1;
        if (vd < (p.vortexDistOuter ?? 500)) {
          const vf = 1 - Math.max(0, (vd - (p.vortexDistInner ?? 0)) / Math.max(1, (p.vortexDistOuter ?? 500) - (p.vortexDistInner ?? 0)));
          d.vx += (-vdy / vd) * p.vortexSpeed * vf * dt;
          d.vy += (vdx / vd) * p.vortexSpeed * vf * dt;
        }
      }
      if (Math.abs(p.attractStrength ?? 0) > 0.1) {
        const txA = p.attractMouse ? mouseWorldX : 0;
        const tyA = p.attractMouse ? mouseWorldY : 0;
        const adx = txA - d.x, ady = tyA - d.y;
        const ad = Math.hypot(adx, ady) || 1;
        if (ad < (p.attractThreshold ?? 400)) {
          const af = 1 - ad / (p.attractThreshold ?? 400);
          d.vx += (adx / ad) * p.attractStrength * af * dt;
          d.vy += (ady / ad) * p.attractStrength * af * dt;
        }
      }
      if (Math.abs(p.forceStrength ?? 0) > 0.1) {
        if (p.forceMouse) {
          const fdx = d.x - mouseWorldX, fdy = d.y - mouseWorldY, fd = Math.hypot(fdx, fdy) || 1;
          if (fd < 380) { d.vx += (fdx / fd) * p.forceStrength * (1 - fd / 380) * dt; d.vy += (fdy / fd) * p.forceStrength * (1 - fd / 380) * dt; }
        } else {
          d.vx += (p.forceDirX ?? 0) * p.forceStrength * dt;
          d.vy += (p.forceDirY ?? 1) * p.forceStrength * dt;
        }
      }
      if ((p.boidsStrength ?? 0) > 0 && em.dots.length < 180) {
        const br2 = (p.boidsRadius ?? 60) ** 2;
        for (let j = Math.max(0, i - 12); j < Math.min(em.dots.length, i + 12); j++) {
          if (j === i) continue;
          const o = em.dots[j], bdx = d.x - o.x, bdy = d.y - o.y, d2 = bdx * bdx + bdy * bdy;
          if (d2 > 1 && d2 < br2) { const inv = 1 / Math.sqrt(d2); d.vx += bdx * inv * p.boidsStrength * dt; d.vy += bdy * inv * p.boidsStrength * dt; }
        }
      }
      if ((p.capVelocity ?? 0) > 0) {
        const sp = Math.hypot(d.vx, d.vy);
        if (sp > p.capVelocity) { const s = p.capVelocity / sp; d.vx *= s; d.vy *= s; }
      }
      d.x += d.vx * dt;
      d.y += d.vy * dt;
      if (p.collisionPlaneY != null && baseY + d.y < p.collisionPlaneY) {
        d.y = p.collisionPlaneY - baseY;
        d.vy = Math.abs(d.vy) * (p.collisionBounce ?? 0.6);
      }
      if (p.collisionBounds) {
        const bnc = p.collisionBounce ?? 0.6;
        if (baseX + d.x < 0) { d.x = -baseX; d.vx = Math.abs(d.vx) * bnc; }
        else if (baseX + d.x > ow) { d.x = ow - baseX; d.vx = -Math.abs(d.vx) * bnc; }
        if (baseY + d.y < 0) { d.y = -baseY; d.vy = Math.abs(d.vy) * bnc; }
        else if (baseY + d.y > oh) { d.y = oh - baseY; d.vy = -Math.abs(d.vy) * bnc; }
      }
      for (const ce of (em.childEmitters || [])) {
        if (ce.type === 'eventfollow' && Math.random() < Math.min(1, (ce.emitter.rate || 8) * dt * ce.probability) && ce.emitter.dots.length < ce.emitter.maxCount)
          ce.emitter.dots.push(ce.emitter.spawnDot(false, d.x, d.y));
      }
      const angDragMul = (p.angDrag ?? 0) > 0 ? Math.exp(-p.angDrag * dt) : 1;
      d.angVel *= angDragMul; d.angVelX *= angDragMul; d.angVelY *= angDragMul;
      d.rot += d.angVel * dt;
      d.rotX += d.angVelX * dt;
      d.rotY += d.angVelY * dt;

      const u = d.age / d.life;
      let fade = 1;
      if ((p.fadeIn ?? 0) > 0 && u < p.fadeIn) fade = u / p.fadeIn;
      else if ((p.fadeOut ?? 1) < 1 && u > p.fadeOut) fade = Math.max(0, 1 - (u - p.fadeOut) / Math.max(0.01, 1 - p.fadeOut));
      if (p.alphaStart != null && p.alphaEnd != null) {
        const au = Math.max(0, Math.min(1, (u - (p.alphaChangeStart ?? 0)) / Math.max(0.01, (p.alphaChangeEnd ?? 1) - (p.alphaChangeStart ?? 0))));
        fade *= p.alphaStart + (p.alphaEnd - p.alphaStart) * au;
      }
      if ((p.oscAlphaScale ?? 0) > 0) {
        fade *= Math.max(0.05, 1 - p.oscAlphaScale * (0.5 + 0.5 * Math.sin(t * (p.oscAlphaFreq ?? 2) + d.ph)));
      }

      const su = Math.max(0, Math.min(1, (u - (p.sizeChangeStart ?? 0)) / Math.max(0.01, (p.sizeChangeEnd ?? 1) - (p.sizeChangeStart ?? 0))));
      let szScale = (p.sizeStart ?? 1) + ((p.sizeEnd ?? 1) - (p.sizeStart ?? 1)) * su;
      if ((p.oscSizeScale ?? 0) > 0) {
        szScale *= 1 + p.oscSizeScale * Math.sin(t * (p.oscSizeFreq ?? 2) + d.ph);
      }

      let drawW = d.sz * szScale * pScale * coverScale;
      let drawH = drawW;
      let drawRot = -d.rot;
      if (p.trailMode) {
        const wvx = d.vx * psx * pCa - d.vy * psy * pSa;
        const wvy = d.vx * psx * pSa + d.vy * psy * pCa;
        const spd = Math.hypot(wvx, wvy);
        drawH = Math.max(drawW, spd * (p.trailLength ?? 0.08) * coverScale);
        drawRot = Math.atan2(wvx, wvy);
      } else if (Math.abs(d.rotX) > 0.001 || Math.abs(d.rotY) > 0.001) {
        drawW *= (0.25 + 0.75 * Math.abs(Math.cos(d.rotY)));
        drawH *= (0.25 + 0.75 * Math.abs(Math.cos(d.rotX)));
      }

      const pxLoc = d.x * (pw.sx ?? 1), pyLoc = d.y * (pw.sy ?? 1);
      const wxPos = baseX + (pxLoc * pCa - pyLoc * pSa);
      const wyPos = baseY + (pxLoc * pSa + pyLoc * pCa);
      const sxPos = offX + wxPos * coverScale - cx * pAmt * (p.parallaxX ?? 0.8);
      const syPos = offY + (oh - wyPos) * coverScale - cy * pAmt * (p.parallaxY ?? 0.8);
      const a = Math.max(0, Math.min(1, d.alpha * fade * effLayerAlpha));
      if (a <= 0.005) continue;

      let col = d.col;
      if (em.colStart && em.colEnd) {
        const cu = Math.max(0, Math.min(1, (u - (p.colorChangeStart ?? 0)) / Math.max(0.01, (p.colorChangeEnd ?? 1) - (p.colorChangeStart ?? 0))));
        col = lerpColor(em.colStart, em.colEnd, cu);
      }
      const br = p.brightness ?? 1;
      const tintCol = br !== 1 ? [col[0] * br, col[1] * br, col[2] * br] : col;

      if (ropePts) {
        ropePts.push({ x: sxPos, y: syPos, w: drawW, a, col: tintCol });
        continue;
      }

      const bound = Math.max(drawW, drawH) * 2;
      if (sxPos < -bound || sxPos > cw + bound || syPos < -bound || syPos > ch + bound) continue;

      let pTex = em.tex;
      let pUv = unitUvFull;
      if (p.frames && p.frames.length > 1) {
        const fi = p.animationMode === 'randomframe'
          ? d.framePick
          : (p.animationMode === 'once'
            ? Math.min(p.frames.length - 1, Math.floor(u * p.frames.length * (p.sequenceMult || 1)))
            : Math.floor(u * p.frames.length * (p.sequenceMult || 1)) % p.frames.length);
        const fr = p.frames[fi];
        pTex = em.atlases ? em.atlases[Math.max(0, Math.min(fr.imageId || 0, em.atlases.length - 1))] : em.tex;
        if (pTex && pTex.ready) pUv = frameUvs(fr, pTex.img.naturalWidth || p.atlasWidth, pTex.img.naturalHeight || p.atlasHeight);
      }

      if (useGl && pTex && pTex.ready && pTex.glTex) {
        drawGlGeom(pTex.glTex, null, null, null, false, sxPos, syPos, drawW, drawH, drawRot, tintCol, a, p.blend, pUv, null, t, cw, ch, curFlipY, null, 1, 1, null);
      } else {
        uiCtx.save();
        uiCtx.globalAlpha = a;
        uiCtx.globalCompositeOperation = p.blend === 'screen' ? 'screen' : (p.blend === 'normal' ? 'source-over' : 'lighter');
        if (pTex && pTex.ready && pTex.img) {
          uiCtx.translate(sxPos, syPos);
          if (drawRot) uiCtx.rotate(drawRot);
          uiCtx.drawImage(pTex.img, -drawW / 2, -drawH / 2, drawW, drawH);
        } else {
          uiCtx.beginPath();
          uiCtx.arc(sxPos, syPos, Math.max(1.2, drawW * 0.28), 0, Math.PI * 2);
          uiCtx.fillStyle = `rgb(${Math.min(255, Math.round(tintCol[0]*255))},${Math.min(255, Math.round(tintCol[1]*255))},${Math.min(255, Math.round(tintCol[2]*255))})`;
          uiCtx.fill();
        }
        uiCtx.restore();
      }
    }
    if (ropePts && ropePts.length >= 2) {
      uiCtx.save();
      uiCtx.globalCompositeOperation = p.blend === 'normal' ? 'source-over' : 'lighter';
      uiCtx.lineCap = 'round'; uiCtx.lineJoin = 'round';
      for (let ri = 1; ri < ropePts.length; ri++) {
        const r0 = ropePts[ri - 1], r1 = ropePts[ri];
        uiCtx.globalAlpha = (r0.a + r1.a) * 0.5;
        uiCtx.lineWidth = Math.max(1, (r0.w + r1.w) * 0.25);
        uiCtx.strokeStyle = `rgb(${Math.min(255, Math.round(r1.col[0]*255))},${Math.min(255, Math.round(r1.col[1]*255))},${Math.min(255, Math.round(r1.col[2]*255))})`;
        uiCtx.beginPath(); uiCtx.moveTo(r0.x, r0.y); uiCtx.lineTo(r1.x, r1.y); uiCtx.stroke();
      }
      uiCtx.restore();
    }
    for (const ce of (em.childEmitters || [])) {
      updateAndDrawParticleEmitter(ce.emitter, ce.type !== 'static', t, dt, ow, oh, offX, offY, coverScale, pAmt, curTargetFbo, curTargetW, curTargetH, curFlipY, pw);
    }
  }
  function frame(ts) {
    try {
    const dt = Math.min(0.05, Math.max(0.001, (ts - lastTs) / 1000));
    lastTs = ts;
    const t = ts * 0.001;
    worldCache.clear();
    if (drawModels) { try { drawModels(t, mouseNx, mouseNy, audioSpectrum128); } catch (error) {
      console.warn(error);
      if (window.__feReportParity) window.__feReportParity('MODEL_3D', 'ERROR', 'MODEL_RENDER_ERROR', '3D-Modell-Rendering zur Laufzeit abgestürzt (deaktiviert).', error && error.message ? error.message : String(error));
      drawModels = null;
    } }

    const nowDate = new Date();
    scriptEngine.frametime = dt;
    scriptEngine.runtime = t;
    scriptEngine.timeOfDay = (nowDate.getHours() * 3600 + nowDate.getMinutes() * 60 + nowDate.getSeconds()) / 86400;

    if (window.__feCursor) {
      mouseNx = window.__feCursor.nx;
      mouseNy = window.__feCursor.ny;
      tx = (mouseNx - 0.5) * 2;
      ty = (mouseNy - 0.5) * 2;
    }
    const pDelay = Math.max(0.02, Math.min(1.0, 1 - Math.exp(-dt / Math.max(0.02, scene.parallaxDelay || 0.1))));
    const pInfl = scene.parallaxMouseInfluence ?? 1.0;
    cx += (tx * pInfl - cx) * pDelay;
    cy += (ty * pInfl - cy) * pDelay;

    const ow = scene.orthoW || 1920, oh = scene.orthoH || 1080;
    scriptInput.cursorScreenPosition.x = mouseNx;
    scriptInput.cursorScreenPosition.y = 1 - mouseNy;
    scriptInput.cursorWorldPosition.x = mouseNx * ow;
    scriptInput.cursorWorldPosition.y = (1 - mouseNy) * oh;

    let shakeX = 0, shakeY = 0;
    if (scene.cameraShake) {
      const spd = scene.cameraShakeSpeed ?? 1.0;
      const amp = (scene.cameraShakeAmplitude ?? 0.5) * 14;
      const rgh = scene.cameraShakeRoughness ?? 1.0;
      shakeX = (Math.sin(t * spd * 1.1) + Math.sin(t * spd * 2.3 * rgh) * 0.4) * amp;
      shakeY = (Math.cos(t * spd * 0.9) + Math.cos(t * spd * 1.9 * rgh) * 0.4) * amp;
    }

    const coverScale = Math.max(cw / ow, ch / oh) * ((scene.parallax || scene.cameraShake) ? 1.04 : 1.0);
    const offX = (cw - ow * coverScale) * 0.5 + shakeX;
    const offY = (ch - oh * coverScale) * 0.5 + shakeY;
    const pAmt = scene.parallax ? (scene.parallaxAmount || 0.5) * 34 : 0;

    let curSceneFbo = null, sceneSlot = 0;
    let curTargetFbo = null, curTargetW = glCanvas.width, curTargetH = glCanvas.height, curFlipY = false;
    const clearRgb = parseHexRgb(scene.clearColor || '#000000');
    if (useGl) {
      if (needsSceneFbo) {
        curSceneFbo = ensureSceneFbo(glCanvas.width, glCanvas.height);
        curTargetFbo = curSceneFbo.slots[0].fbo;
        curTargetW = curSceneFbo.w;
        curTargetH = curSceneFbo.h;
        curFlipY = true;
      }
      gl.bindFramebuffer(gl.FRAMEBUFFER, curTargetFbo);
      gl.viewport(0, 0, curTargetW, curTargetH);
      if (needsSceneFbo && !scene.meshes.length) gl.clearColor(clearRgb[0], clearRgb[1], clearRgb[2], 1);
      else gl.clearColor(0, 0, 0, 0);
      gl.clear(gl.COLOR_BUFFER_BIT);
    }
    uiCtx.setTransform(dpr, 0, 0, dpr, 0, 0);
    uiCtx.clearRect(0, 0, cw, ch);

    // 1) Alle Ebenen, Puppet-Meshes, Postprocess-Effekt-Ebenen, Partikel & Texte in exakter Z-Reihenfolge
    for (const node of renderQueue) {
      if (node.kind === 'layer') {
        const item = node;
        const l = item.spec;
        if (item.domVideo) {
          if (scene.parallax || scene.cameraShake) {
            const dx = (-cx * pAmt * (l.parallaxX ?? 0.5) + shakeX).toFixed(1);
            const dy = (-cy * pAmt * (l.parallaxY ?? 0.5) + shakeY).toFixed(1);
            item.domVideo.style.transform = `translate3d(${dx}px, ${dy}px, 0)`;
          }
          continue;
        }

        const wt = nodeMap.has(l.id) ? getWorldTransform(l.id, t) : { x: l.x, y: l.y, sx: l.scaleX, sy: l.scaleY, ang: l.angleRad, alpha: l.alpha, vis: true };
        if (!wt.vis || wt.alpha <= 0.005) continue;

        // Postprocess / Compose / Fullscreen Effect Layer (util/effect, composelayer, copybackground)
        if (l.isEffectLayer && useGl && curSceneFbo) {
          const srcTex = curSceneFbo.slots[sceneSlot].tex;
          const nextSlot = 1 - sceneSlot;
          const dstFbo = curSceneFbo.slots[nextSlot].fbo;
          gl.bindFramebuffer(gl.FRAMEBUFFER, dstFbo);
          gl.viewport(0, 0, curSceneFbo.w, curSceneFbo.h);
          gl.clearColor(0, 0, 0, 0);
          gl.clear(gl.COLOR_BUFFER_BIT);
          // Erst bisherigen Hintergrund übernehmen, dann Effekt-Passes drauf anwenden
          drawGlGeom(srcTex, null, null, null, false, cw * 0.5, ch * 0.5, cw, ch, 0, [1, 1, 1], 1.0, 'opaque', unitUvFull, null, t, cw, ch, true, null, cw, ch, null);
          renderLayerGl(item, srcTex, unitUvFull, cw * 0.5, ch * 0.5, cw, ch, 0, wt.alpha, t, dt, dstFbo, curSceneFbo.w, curSceneFbo.h, true, srcTex);
          sceneSlot = nextSlot;
          curTargetFbo = curSceneFbo.slots[sceneSlot].fbo;
          continue;
        }

        if (item.puppetRt) updatePuppetSkin(item.puppetRt, dt, mouseNx, mouseNy, t);

        let activeTex = null;
        let activeImg = null;
        let uvInfo = unitUvFull;

        if (l.isVideo) {
          if (!item.video || item.video.readyState < 2) continue;
          if (useGl && item.videoGlTex) {
            gl.bindTexture(gl.TEXTURE_2D, item.videoGlTex);
            gl.texImage2D(gl.TEXTURE_2D, 0, gl.RGBA, gl.RGBA, gl.UNSIGNED_BYTE, item.video);
            activeTex = item.videoGlTex;
          }
          activeImg = item.video;
        } else if (!l.isSolid) {
          let curFrame = null;
          if (l.frames && l.frames.length > 1) {
            item.frameAcc += dt;
            const f = l.frames[item.frameIdx % l.frames.length];
            if (item.frameAcc >= Math.max(0.016, f.duration || 0.05)) {
              item.frameAcc -= Math.max(0.016, f.duration || 0.05);
              item.frameIdx = (item.frameIdx + 1) % l.frames.length;
            }
            curFrame = l.frames[item.frameIdx];
            const texSlot = item.atlases ? item.atlases[Math.max(0, Math.min(curFrame.imageId || 0, item.atlases.length - 1))] : item.tex;
            if (!texSlot || !texSlot.ready) continue;
            activeTex = texSlot.glTex;
            activeImg = texSlot.img;
            uvInfo = frameUvs(curFrame, activeImg.naturalWidth || l.atlasWidth, activeImg.naturalHeight || l.atlasHeight);
          } else {
            if (!item.tex || !item.tex.ready) continue;
            activeTex = item.tex.glTex;
            activeImg = item.tex.img;
          }
        }

        const audioBoost = 1 + audioBass * (item.audioScale || 0);
        const drawW = (l.width || (activeImg && (activeImg.naturalWidth || activeImg.videoWidth)) || ow) * wt.sx * audioBoost * coverScale;
        const drawH = (l.height || (activeImg && (activeImg.naturalHeight || activeImg.videoHeight)) || oh) * wt.sy * audioBoost * coverScale;
        const dx = -cx * pAmt * (l.parallaxX ?? 0.5);
        const dy = -cy * pAmt * (l.parallaxY ?? 0.5);
        const rot = -wt.ang + (item.spinSpeed ? t * item.spinSpeed : 0);
        let ax = 0, ay = 0;
        const al = l.alignment || 'center';
        if (al.includes('left')) ax = Math.abs(drawW) * 0.5;
        else if (al.includes('right')) ax = -Math.abs(drawW) * 0.5;
        if (al.includes('top')) ay = Math.abs(drawH) * 0.5;
        else if (al.includes('bottom')) ay = -Math.abs(drawH) * 0.5;
        const rcos = Math.cos(rot), rsin = Math.sin(rot);
        const alignX = ax * rcos - ay * rsin;
        const alignY = ax * rsin + ay * rcos;
        const screenX = offX + wt.x * coverScale + dx + alignX;
        const screenY = offY + (oh - wt.y) * coverScale + dy + alignY;
        item._lastBounds = { x: screenX, y: screenY, w: Math.abs(drawW), h: Math.abs(drawH) };
        const loRef = nodeIdLayerMap.get(l.id);
        if (loRef && loRef.color) item.tint = [loRef.color.x, loRef.color.y, loRef.color.z];

        if (useGl) {
          const bgTex = curSceneFbo ? curSceneFbo.slots[sceneSlot].tex : null;
          renderLayerGl(item, activeTex, uvInfo, screenX, screenY, drawW, drawH, rot, wt.alpha, t, dt, curTargetFbo, curTargetW, curTargetH, curFlipY, bgTex);
        } else if (activeImg) {
          uiCtx.save();
          uiCtx.globalAlpha = Math.max(0, Math.min(1, wt.alpha));
          uiCtx.globalCompositeOperation = l.blend === 'lighter' ? 'lighter' : (l.blend === 'screen' ? 'screen' : (l.blend === 'multiply' ? 'multiply' : 'source-over'));
          uiCtx.translate(screenX, screenY);
          if (rot) uiCtx.rotate(rot);
          uiCtx.drawImage(activeImg, -drawW / 2, -drawH / 2, drawW, drawH);
          uiCtx.restore();
        }
      } else if (node.kind === 'particle') {
        updateAndDrawParticleEmitter(node, false, t, dt, ow, oh, offX, offY, coverScale, pAmt, curTargetFbo, curTargetW, curTargetH, curFlipY, null);
      } else if (node.kind === 'text') {
        const txt = node.spec;
        const wt = nodeMap.has(txt.id) ? getWorldTransform(txt.id, t) : { x: txt.x, y: txt.y, sx: 1, sy: 1, ang: 0, alpha: txt.alpha ?? 1, vis: true };
        if (!wt.vis || wt.alpha <= 0.005) continue;
        if (node.script) {
          const out = runSceneScript(node.script, node.curText);
          if (out != null) node.curText = String(out);
        }
        if (!node.curText) continue;
        uiCtx.save();
        uiCtx.globalAlpha = Math.max(0, Math.min(1, wt.alpha));
        const pxScale = Math.max(0.1, (Math.abs(wt.sx || 1) + Math.abs(wt.sy || 1)) * 0.5);
        const fz = Math.round((txt.fontSize || 42) * pxScale * coverScale);
        const fam = txt.fontFamily ? `'${txt.fontFamily}', "Segoe UI", sans-serif` : '"Segoe UI", sans-serif';
        uiCtx.font = `600 ${fz}px ${fam}`;
        uiCtx.textAlign = txt.alignment === 'left' ? 'left' : (txt.alignment === 'right' ? 'right' : 'center');
        uiCtx.textBaseline = 'middle';
        const dx = -cx * pAmt * (txt.parallaxX ?? 1.0);
        const dy = -cy * pAmt * (txt.parallaxY ?? 1.0);
        uiCtx.translate(offX + wt.x * coverScale + dx, offY + (oh - wt.y) * coverScale + dy);
        if (wt.ang) uiCtx.rotate(-wt.ang);
        let lines = String(node.curText).replace(/\r\n/g, '\n').split('\n');
        if (txt.maxWidth > 20) {
          const wrapped = [];
          const mw = txt.maxWidth * coverScale;
          for (const rawLine of lines) {
            const words = rawLine.split(' ');
            let cur = '';
            for (const w of words) {
              const cand = cur ? cur + ' ' + w : w;
              if (uiCtx.measureText(cand).width > mw && cur) { wrapped.push(cur); cur = w; }
              else cur = cand;
            }
            wrapped.push(cur);
          }
          lines = wrapped;
        }
        const lh = fz * 1.18;
        const totalH = lines.length * lh;
        const pad = (txt.padding || 0) * coverScale;
        const vOff = txt.verticalAlignment === 'top' ? totalH * 0.5 + pad
          : (txt.verticalAlignment === 'bottom' ? -(totalH * 0.5 + pad) : 0);
        if (txt.backgroundColor) {
          let maxLineW = 0;
          for (const l of lines) maxLineW = Math.max(maxLineW, uiCtx.measureText(l).width);
          const boxW = maxLineW + pad * 2 + 12;
          const boxH = totalH + pad * 2;
          const bx = txt.alignment === 'left' ? -pad : (txt.alignment === 'right' ? -boxW + pad : -boxW * 0.5);
          uiCtx.fillStyle = txt.backgroundColor;
          uiCtx.fillRect(bx, vOff - boxH * 0.5, boxW, boxH);
        }
        if (txt.dropShadow) {
          uiCtx.shadowColor = 'rgba(0,0,0,0.65)';
          uiCtx.shadowBlur = Math.max(3, fz * 0.12);
          uiCtx.shadowOffsetX = Math.max(1, fz * 0.04);
          uiCtx.shadowOffsetY = Math.max(1, fz * 0.06);
        }
        uiCtx.fillStyle = txt.color || '#ffffff';
        const yStart = vOff - ((lines.length - 1) * lh) * 0.5;
        for (let li = 0; li < lines.length; li++) {
          if (txt.outlineColor && (txt.outlineSize || 0) > 0) {
            uiCtx.strokeStyle = txt.outlineColor;
            uiCtx.lineWidth = txt.outlineSize * coverScale * 2;
            uiCtx.lineJoin = 'round';
            uiCtx.strokeText(lines[li], 0, yStart + li * lh);
          }
          uiCtx.fillText(lines[li], 0, yStart + li * lh);
        }
        uiCtx.restore();
      }
    }
    lastMouseNx = mouseNx; lastMouseNy = mouseNy;

    // Scene-FBO final auf den Bildschirm blitten (inkl. optionalem globalem Bloom!)
    if (useGl && curSceneFbo) {
      gl.bindFramebuffer(gl.FRAMEBUFFER, null);
      gl.viewport(0, 0, glCanvas.width, glCanvas.height);
      gl.clearColor(0, 0, 0, 0);
      gl.clear(gl.COLOR_BUFFER_BIT);
      const bloomCfg = scene.bloom ? { th: scene.bloomThreshold ?? 0.65, str: scene.bloomStrength ?? 1.2 } : null;
      drawGlGeom(curSceneFbo.slots[sceneSlot].tex, null, null, null, false, cw * 0.5, ch * 0.5, cw, ch, 0, [1, 1, 1], 1.0, 'opaque', unitUvFull, null, t, cw, ch, false, null, cw, ch, bloomCfg);
    }
    } catch (err) {
      console.error('Scene frame error:', err);
    } finally {
      requestAnimationFrame(frame);
    }
  }
  requestAnimationFrame(frame);
})();
</script>
</body>
</html>
""";
        return template
            .Replace("__FONT_FACES__", fontCss.ToString())
            .Replace("__WE_SHADER_TRANSPILER__", WeShaderTranspilerJs)
            .Replace("__MODEL_RENDERER__", ModelRenderer)
            .Replace("__TITLE__", safeTitle)
            .Replace("__CLEAR__", data.ClearColor)
            .Replace("__SCENE_JSON__", dataJson);
    }

    // ---------- Virtual File System (Shared WE assets/ + .pkg/.mpkg + loose project files) ----------
    static readonly object SharedAssetsLock = new();
    static Dictionary<string, (string? FilePath, string? PkgPath, long Offset, int Length)>? _sharedWeAssets;

    static Dictionary<string, (string? FilePath, string? PkgPath, long Offset, int Length)> GetSharedWeAssets(IReadOnlyList<string>? steamLibraries, string? sourceFolder = null)
    {
        lock (SharedAssetsLock)
        {
            if (_sharedWeAssets != null && _sharedWeAssets.Count > 0) return _sharedWeAssets;
            var map = new Dictionary<string, (string? FilePath, string? PkgPath, long Offset, int Length)>(StringComparer.OrdinalIgnoreCase);

            var globalRoots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (steamLibraries != null)
            {
                foreach (var lib in steamLibraries)
                    globalRoots.Add(Path.Combine(lib, "steamapps", "common", "wallpaper_engine", "assets"));
            }
            if (!string.IsNullOrWhiteSpace(sourceFolder))
            {
                try
                {
                    var cur = new DirectoryInfo(sourceFolder);
                    for (int i = 0; i < 6 && cur != null; i++, cur = cur.Parent)
                    {
                        globalRoots.Add(Path.Combine(cur.FullName, "common", "wallpaper_engine", "assets"));
                        globalRoots.Add(Path.Combine(cur.FullName, "steamapps", "common", "wallpaper_engine", "assets"));
                    }
                }
                catch { }
            }

            foreach (var assetsRoot in globalRoots)
            {
                if (!Directory.Exists(assetsRoot)) continue;
                try
                {
                    foreach (var pkg in Directory.EnumerateFiles(assetsRoot, "*.pkg", SearchOption.AllDirectories)
                                 .Concat(Directory.EnumerateFiles(assetsRoot, "*.mpkg", SearchOption.AllDirectories)))
                    {
                        foreach (var e in ReadPkgEntries(pkg))
                            map.TryAdd(NormalizeVfsKey(e.Name), (null, pkg, e.Offset, e.Length));
                    }
                }
                catch { }

                foreach (var sub in new[] { "materials", "textures", "particles", "effects", "models", "sounds", "fonts", "shaders", "presets" })
                {
                    var dir = Path.Combine(assetsRoot, sub);
                    if (!Directory.Exists(dir)) continue;
                    try
                    {
                        foreach (var f in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
                        {
                            var rel = NormalizeVfsKey(Path.GetRelativePath(assetsRoot, f));
                            map[rel] = (f, null, 0, 0);
                        }
                    }
                    catch { }
                }
                if (map.Count > 0) break;
            }
            if (map.Count > 0) _sharedWeAssets = map;
            return map;
        }
    }

    static string NormalizeVfsKey(string p) => p.Replace('\\', '/').TrimStart('/');

    sealed class SceneVfs : IDisposable
    {
        readonly List<FileStream> _streams = new();
        readonly Dictionary<string, Func<byte[]?>> _projectMap = new(StringComparer.OrdinalIgnoreCase);
        Dictionary<string, (string? FilePath, string? PkgPath, long Offset, int Length)> _shared = new(StringComparer.OrdinalIgnoreCase);

        public IEnumerable<string> ProjectPaths => _projectMap.Keys;

        public static SceneVfs Build(string sourceFolder, string? pkgRelative, IReadOnlyList<string>? steamLibraries)
        {
            var vfs = new SceneVfs
            {
                _shared = GetSharedWeAssets(steamLibraries, sourceFolder)
            };

            // 1) Alle .pkg / .mpkg / .wepkg Archive im Projektordner
            bool singlePkgOnly = !string.IsNullOrWhiteSpace(pkgRelative) &&
                                 (pkgRelative.EndsWith(".pkg", StringComparison.OrdinalIgnoreCase) || pkgRelative.EndsWith(".mpkg", StringComparison.OrdinalIgnoreCase) || pkgRelative.EndsWith(".wepkg", StringComparison.OrdinalIgnoreCase)) &&
                                 !File.Exists(Path.Combine(sourceFolder, "project.json"));

            var pkgs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (!string.IsNullOrWhiteSpace(pkgRelative))
            {
                var cand = Path.Combine(sourceFolder, pkgRelative.Replace('/', '\\').TrimStart('\\'));
                if (File.Exists(cand) && (cand.EndsWith(".pkg", StringComparison.OrdinalIgnoreCase) || cand.EndsWith(".mpkg", StringComparison.OrdinalIgnoreCase) || cand.EndsWith(".wepkg", StringComparison.OrdinalIgnoreCase)))
                    pkgs.Add(cand);
            }
            if (!singlePkgOnly)
            {
                try
                {
                    foreach (var f in Directory.EnumerateFiles(sourceFolder, "*.pkg", SearchOption.AllDirectories)) pkgs.Add(f);
                    foreach (var f in Directory.EnumerateFiles(sourceFolder, "*.mpkg", SearchOption.AllDirectories)) pkgs.Add(f);
                    foreach (var f in Directory.EnumerateFiles(sourceFolder, "*.wepkg", SearchOption.AllDirectories)) pkgs.Add(f);
                }
                catch { }
            }

            foreach (var pkgPath in pkgs)
            {
                try
                {
                    var entries = ReadPkgEntries(pkgPath);
                    if (entries.Count == 0) continue;
                    var fs = new FileStream(pkgPath, FileMode.Open, FileAccess.Read, FileShare.Read);
                    vfs._streams.Add(fs);
                    foreach (var e in entries)
                    {
                        var norm = NormalizeVfsKey(e.Name);
                        var captured = e;
                        vfs._projectMap[norm] = () => ReadSlice(fs, captured.Offset, captured.Length);
                    }
                }
                catch (Exception ex) { Config.Log(ex); }
            }

            // 2) Alle losen Dateien im Ordner (höchste Priorität)
            if (!singlePkgOnly)
            {
                try
                {
                    foreach (var f in Directory.EnumerateFiles(sourceFolder, "*", SearchOption.AllDirectories))
                    {
                        var ext = Path.GetExtension(f).ToLowerInvariant();
                        if (ext is ".pkg" or ".mpkg" or ".wepkg") continue;
                        var rel = NormalizeVfsKey(Path.GetRelativePath(sourceFolder, f));
                        var captured = f;
                        vfs._projectMap[rel] = () =>
                        {
                            try { return File.ReadAllBytes(captured); } catch { return null; }
                        };
                    }
                }
                catch { }
            }

            return vfs;
        }

        public byte[]? TryRead(string path)
        {
            var key = NormalizeVfsKey(path);
            if (_projectMap.TryGetValue(key, out var fn)) return fn();
            if (_shared.TryGetValue(key, out var sh))
            {
                try
                {
                    if (!string.IsNullOrEmpty(sh.FilePath)) return File.ReadAllBytes(sh.FilePath);
                    if (!string.IsNullOrEmpty(sh.PkgPath))
                    {
                        using var fs = new FileStream(sh.PkgPath, FileMode.Open, FileAccess.Read, FileShare.Read);
                        return ReadSlice(fs, sh.Offset, sh.Length);
                    }
                }
                catch { }
            }
            return null;
        }

        public byte[]? TryReadAny(IEnumerable<string> candidates)
        {
            foreach (var c in candidates)
            {
                var b = TryRead(c);
                if (b != null) return b;
            }
            return null;
        }

        public (string Path, byte[] Bytes)? TryReadAnyWithPath(IEnumerable<string> candidates)
        {
            foreach (var c in candidates)
            {
                var b = TryRead(c);
                if (b != null) return (c, b);
            }
            return null;
        }

        public byte[]? TryReadByFileName(string fileName)
        {
            foreach (var kv in _projectMap)
            {
                if (Path.GetFileName(kv.Key).Equals(fileName, StringComparison.OrdinalIgnoreCase))
                    return kv.Value();
            }
            return null;
        }

        public void Dispose()
        {
            foreach (var s in _streams) { try { s.Dispose(); } catch { } }
            _streams.Clear();
        }
    }

    static List<string> BuildAssetPathCandidates(string raw, string defaultDir, string[] exts)
    {
        var list = new List<string>();
        var norm = raw.Replace('\\', '/').Trim().TrimStart('/');
        if (string.IsNullOrEmpty(norm)) return list;

        var dirs = defaultDir.Equals("materials", StringComparison.OrdinalIgnoreCase)
            ? new[] { "materials", "textures" }
            : new[] { defaultDir };

        void AddWithDirs(string p)
        {
            list.Add(p);
            foreach (var d in dirs)
            {
                if (!p.StartsWith(d + "/", StringComparison.OrdinalIgnoreCase))
                    list.Add(d + "/" + p);
            }
        }

        AddWithDirs(norm);

        // Nur als "hat bereits Erweiterung" werten, wenn es wirklich eine bekannte Asset-Endung ist!
        var currentExt = Path.GetExtension(norm);
        bool hasKnownExt = !string.IsNullOrEmpty(currentExt) && KnownAssetExts.Contains(currentExt);
        if (!hasKnownExt)
        {
            foreach (var ext in exts) AddWithDirs(norm + ext);
        }
        else if (currentExt.Equals(".png", StringComparison.OrdinalIgnoreCase) ||
                 currentExt.Equals(".jpg", StringComparison.OrdinalIgnoreCase) ||
                 currentExt.Equals(".jpeg", StringComparison.OrdinalIgnoreCase) ||
                 currentExt.Equals(".tga", StringComparison.OrdinalIgnoreCase) ||
                 currentExt.Equals(".bmp", StringComparison.OrdinalIgnoreCase) ||
                 currentExt.Equals(".psd", StringComparison.OrdinalIgnoreCase))
        {
            // Kompilierte WE-PKGs speichern .png/.jpg/.tga/.psd als .tex!
            var withoutExt = norm[..^currentExt.Length];
            AddWithDirs(withoutExt + ".tex");
        }
        return list.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    // ---------- PKG Reader (PKGV0001..PKGV0099) ----------
    sealed record PkgEntry(string Name, long Offset, int Length);

    static List<PkgEntry> ReadPkgEntries(string pkgPath)
    {
        var entries = new List<PkgEntry>();
        using var fs = new FileStream(pkgPath, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var br = new BinaryReader(fs, Encoding.UTF8, leaveOpen: true);

        if (fs.Length < 16) return entries;
        int verLen = br.ReadInt32();
        if (verLen < 4 || verLen > 32) return entries;
        var ver = Encoding.ASCII.GetString(br.ReadBytes(verLen));
        if (!ver.StartsWith("PKGV", StringComparison.Ordinal)) return entries;

        int count = br.ReadInt32();
        if (count <= 0 || count > 100000) return entries;

        var raw = new List<(string Name, uint Offset, uint Length)>(count);
        for (int i = 0; i < count; i++)
        {
            if (fs.Position + 12 > fs.Length) break;
            int nameLen = br.ReadInt32();
            if (nameLen <= 0 || nameLen > 2048 || fs.Position + nameLen + 8 > fs.Length) break;
            var name = Encoding.UTF8.GetString(br.ReadBytes(nameLen));
            uint offset = br.ReadUInt32();
            uint length = br.ReadUInt32();
            raw.Add((name, offset, length));
        }

        long dataStart = fs.Position;
        foreach (var (name, offset, length) in raw)
        {
            if (length > 0 && length <= int.MaxValue && dataStart + offset + length <= fs.Length)
                entries.Add(new PkgEntry(name, dataStart + offset, (int)length));
        }
        return entries;
    }

    static byte[] ReadSlice(FileStream fs, long offset, int length)
    {
        fs.Position = offset;
        var buf = new byte[length];
        int read = 0;
        while (read < length)
        {
            int n = fs.Read(buf, read, length - read);
            if (n <= 0) break;
            read += n;
        }
        return buf;
    }

    // ---------- Universeller TEX-Decoder (exakte RePKG-Spec inkl. TEXB0004-MP4, Multi-Atlas & TEXS0001-0003) ----------
    static DecodedTex? TryDecodeTex(byte[] data, string outDir, string stem, Rg88Mode rg88Mode = Rg88Mode.Sprite)
    {
        try
        {
            using var ms = new MemoryStream(data);
            using var br = new BinaryReader(ms, Encoding.ASCII);

            var magic1 = ReadNullTermString(br, 16);
            if (!magic1.StartsWith("TEXV", StringComparison.Ordinal))
            {
                ParityLog.RecordImport("ERROR", "TEXTURE", "TEX_UNKNOWN_MAGIC", $"Unbekannter TEX-Header '{magic1}' (erwartet TEXV*).", sourceRef: stem);
                return null;
            }
            var magic2 = ReadNullTermString(br, 16);
            if (!magic2.StartsWith("TEXI", StringComparison.Ordinal))
            {
                ParityLog.RecordImport("ERROR", "TEXTURE", "TEX_UNKNOWN_TEXI", $"Unbekannter TEXI-Block '{magic2}'.", sourceRef: stem);
                return null;
            }

            int format = br.ReadInt32(); // 0=RGBA8888, 4=DXT5, 6=DXT3, 7=DXT1, 8=RG88, 9=R8
            int flags = br.ReadInt32();  // Bit2=IsGif(4), Bit5=IsVideoTexture(32)
            int texWidth = br.ReadInt32();
            int texHeight = br.ReadInt32();
            int imgWidth = br.ReadInt32();
            int imgHeight = br.ReadInt32();
            _ = br.ReadInt32();          // unk

            var texb = ReadNullTermString(br, 16);
            if (!texb.StartsWith("TEXB", StringComparison.Ordinal)) return null;
            int texbVer = int.TryParse(texb[4..], out var v) ? v : 1;

            int imageCount = br.ReadInt32();
            if (imageCount <= 0 || imageCount > 128) return null;

            int freeImgFmt = -1;
            int isVideoMp4 = 0;
            if (texbVer >= 3) freeImgFmt = br.ReadInt32();
            if (texbVer >= 4) isVideoMp4 = br.ReadInt32();

            // Exakt wie RePKG: TEXB0004 nutzt das V4-Mipmap-Format (param1, param2, conditionJson, param3)
            // NUR wenn freeImgFmt == -1 (FIF_UNKNOWN) UND isVideoMp4 == 1!
            bool useV4MipLayout = texbVer >= 4 && freeImgFmt == -1 && isVideoMp4 == 1;

            var topMips = new List<(byte[] Payload, int MipW, int MipH)>(imageCount);

            for (int img = 0; img < imageCount; img++)
            {
                if (ms.Position + 4 > ms.Length) break;
                int mipCount = br.ReadInt32();
                if (mipCount <= 0 || mipCount > 32) break;

                for (int m = 0; m < mipCount; m++)
                {
                    if (useV4MipLayout && ms.Position + 12 <= ms.Length)
                    {
                        long saved = ms.Position;
                        int p1 = br.ReadInt32();
                        int p2 = br.ReadInt32();
                        if (p1 == 1 && p2 == 2)
                        {
                            _ = ReadNullTermString(br, 65536); // conditionJson (kann >16 Bytes sein!)
                            if (ms.Position + 4 <= ms.Length) _ = br.ReadInt32(); // param3
                        }
                        else
                        {
                            ms.Position = saved;
                        }
                    }

                    if (ms.Position + 8 > ms.Length) break;
                    int mipW = br.ReadInt32();
                    int mipH = br.ReadInt32();
                    bool isLz4 = false;
                    int decompSize = 0;
                    if (texbVer >= 2)
                    {
                        if (ms.Position + 8 > ms.Length) break;
                        isLz4 = br.ReadInt32() == 1;
                        decompSize = br.ReadInt32();
                    }
                    if (ms.Position + 4 > ms.Length) break;
                    int byteCount = br.ReadInt32();
                    if (byteCount <= 0 || ms.Position + byteCount > ms.Length)
                    {
                        ms.Position = ms.Length;
                        break;
                    }

                    if (m == 0)
                    {
                        var payload = br.ReadBytes(byteCount);
                        if (isLz4 && decompSize > 0 && decompSize <= 256 * 1024 * 1024)
                            payload = DecompressLz4Block(payload, decompSize);
                        topMips.Add((payload, mipW, mipH));
                    }
                    else
                    {
                        ms.Position += byteCount;
                    }
                }
            }

            // Fallback-Scanner für eingebettete MP4-Videos in TEXB0004, falls Header-Variante abweicht
            if ((topMips.Count == 0 || topMips[0].Payload.Length < 16) && (isVideoMp4 == 1 || (flags & 32) != 0 || freeImgFmt == 35))
            {
                int mp4Start = FindMp4StartOffset(data);
                if (mp4Start >= 0 && data.Length - mp4Start > 256)
                {
                    var name = stem + ".mp4";
                    var mp4 = new byte[data.Length - mp4Start];
                    Buffer.BlockCopy(data, mp4Start, mp4, 0, mp4.Length);
                    File.WriteAllBytes(Path.Combine(outDir, name), mp4);
                    return new DecodedTex(name, Math.Max(imgWidth, texWidth), Math.Max(imgHeight, texHeight), Math.Max(imgWidth, texWidth), Math.Max(imgHeight, texHeight), IsVideo: true, null, null);
                }
            }

            if (topMips.Count == 0 || topMips[0].Payload.Length < 8) return null;

            // Optionales TEXS (Spritesheet-Frames für animierte Texturen/GIFs) am Ende der Datei lesen
            List<TexSpriteFrame>? frames = null;
            int gifW = 0, gifH = 0;
            if (ms.Position + 12 < ms.Length)
            {
                long texsPos = ms.Position;
                frames = TryReadTexs(br, ms, out gifW, out gifH);
                if (frames == null) ms.Position = texsPos;
            }

            bool hasSprites = frames != null && frames.Count > 1;
            var first = topMips[0];
            int outW = gifW > 0 ? gifW : (imgWidth > 0 ? imgWidth : (first.MipW > 0 ? first.MipW : texWidth));
            int outH = gifH > 0 ? gifH : (imgHeight > 0 ? imgHeight : (first.MipH > 0 ? first.MipH : texHeight));

            // 1) Eingebettetes Video (MP4 / WebM)
            if (isVideoMp4 == 1 || (flags & 32) != 0 || freeImgFmt == 35 || IsMp4(first.Payload))
            {
                var name = stem + ".mp4";
                File.WriteAllBytes(Path.Combine(outDir, name), first.Payload);
                int vw = Math.Max(outW, first.MipW), vh = Math.Max(outH, first.MipH);
                return new DecodedTex(name, vw, vh, vw, vh, IsVideo: true, null, null);
            }
            if (IsWebm(first.Payload))
            {
                var name = stem + ".webm";
                File.WriteAllBytes(Path.Combine(outDir, name), first.Payload);
                int vw = Math.Max(outW, first.MipW), vh = Math.Max(outH, first.MipH);
                return new DecodedTex(name, vw, vh, vw, vh, IsVideo: true, null, null);
            }

            // 2) Alle Atlas-Seiten (1 oder mehr bei Multi-Page-GIF-Spritesheets!) dekodieren
            var atlasFiles = new List<string>(topMips.Count);
            int atlasW = first.MipW > 0 ? first.MipW : texWidth;
            int atlasH = first.MipH > 0 ? first.MipH : texHeight;

            for (int i = 0; i < topMips.Count; i++)
            {
                var (payload, mw, mh) = topMips[i];
                var pageStem = topMips.Count > 1 ? $"{stem}_{i}" : stem;
                var saved = SaveDecodedMipPayload(payload, format, freeImgFmt, mw > 0 ? mw : texWidth, mh > 0 ? mh : texHeight,
                    hasSprites ? 0 : imgWidth, hasSprites ? 0 : imgHeight, rg88Mode, outDir, pageStem, out int savedW, out int savedH);
                if (saved == null) continue;
                if (i == 0 && savedW > 0 && savedH > 0) { atlasW = savedW; atlasH = savedH; }
                atlasFiles.Add(saved);
            }

            if (atlasFiles.Count == 0) return null;
            int finalW = hasSprites ? (outW > 0 ? outW : atlasW) : (imgWidth > 0 && imgWidth <= atlasW ? imgWidth : atlasW);
            int finalH = hasSprites ? (outH > 0 ? outH : atlasH) : (imgHeight > 0 && imgHeight <= atlasH ? imgHeight : atlasH);

            bool clampUvs = (flags & TexFlagClampUVs) != 0;
            bool nearest = (flags & TexFlagNoInterpolation) != 0;
            return new DecodedTex(atlasFiles[0], finalW, finalH, atlasW, atlasH, IsVideo: false, frames, atlasFiles.Count > 1 ? atlasFiles : null, clampUvs, nearest);
        }
        catch
        {
            return null;
        }
    }

    static string? SaveDecodedMipPayload(
        byte[] payload, int format, int freeImgFmt, int mipW, int mipH, int cropW, int cropH,
        Rg88Mode rg88Mode, string outDir, string stem, out int savedW, out int savedH)
    {
        savedW = mipW;
        savedH = mipH;

        string? directExt = IsPng(payload) ? ".png"
            : IsJpeg(payload) ? ".jpg"
            : IsGif(payload) ? ".gif"
            : IsWebp(payload) ? ".webp"
            : IsBmp(payload) ? ".bmp"
            : null;

        if (directExt != null)
        {
            var fn = stem + directExt;
            var full = Path.Combine(outDir, fn);
            File.WriteAllBytes(full, payload);
            bool gotDims = directExt == ".webp"
                ? TryReadWebpDimensions(payload, out int iw, out int ih)
                : TryReadImageDimensions(full, out iw, out ih);
            if (gotDims && iw > 0 && ih > 0)
            {
                savedW = iw; savedH = ih;
                // Power-of-Two-Padding in WE-TEX-Bildern sauber auf echte Bildgröße (imgWidth x imgHeight) zuschneiden!
                if (cropW > 0 && cropH > 0 && (cropW < iw || cropH < ih))
                {
                    int cw = Math.Min(cropW, iw), ch = Math.Min(cropH, ih);
                    var croppedName = stem + "_c.png";
                    var croppedFull = Path.Combine(outDir, croppedName);
                    if (directExt is ".png" or ".jpg" or ".bmp")
                    {
                        try
                        {
                            using (var srcBmp = new Bitmap(full))
                            using (var dstBmp = new Bitmap(cw, ch, PixelFormat.Format32bppArgb))
                            using (var g = Graphics.FromImage(dstBmp))
                            {
                                g.DrawImage(srcBmp, new Rectangle(0, 0, cw, ch), new Rectangle(0, 0, cw, ch), GraphicsUnit.Pixel);
                                dstBmp.Save(croppedFull, ImageFormat.Png);
                            }
                            try { File.Delete(full); } catch { }
                            savedW = cw; savedH = ch;
                            return croppedName;
                        }
                        catch { }
                    }
                    else if (directExt == ".webp")
                    {
                        try
                        {
                            using var wms = new MemoryStream(payload);
                            var dec = System.Windows.Media.Imaging.BitmapDecoder.Create(
                                wms, System.Windows.Media.Imaging.BitmapCreateOptions.PreservePixelFormat,
                                System.Windows.Media.Imaging.BitmapCacheOption.OnLoad);
                            if (dec.Frames.Count > 0)
                            {
                                var cropped = new System.Windows.Media.Imaging.CroppedBitmap(dec.Frames[0], new System.Windows.Int32Rect(0, 0, cw, ch));
                                var enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
                                enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(cropped));
                                using (var ofs = File.Create(croppedFull)) enc.Save(ofs);
                                try { File.Delete(full); } catch { }
                                savedW = cw; savedH = ch;
                                return croppedName;
                            }
                        }
                        catch { }
                    }
                }
            }
            return fn;
        }

        if (IsDds(payload))
        {
            var dds = TryDecodeDds(payload, outDir, stem, null, cropW, cropH, rg88Mode);
            if (dds != null) { savedW = dds.AtlasWidth; savedH = dds.AtlasHeight; return dds.FileName; }
        }
        if (freeImgFmt == 17)
        {
            var tga = TryDecodeTga(payload, outDir, stem, null, cropW, cropH);
            if (tga != null) { savedW = tga.AtlasWidth; savedH = tga.AtlasHeight; return tga.FileName; }
        }

        if (mipW <= 0 || mipH <= 0 || mipW > 8192 || mipH > 8192) return null;
        byte[]? rgba = format switch
        {
            0 when payload.Length >= mipW * mipH * 4 => payload,
            4 => DecodeDxt5(payload, mipW, mipH),
            6 => DecodeDxt3(payload, mipW, mipH),
            7 => DecodeDxt1(payload, mipW, mipH),
            8 => DecodeRg88(payload, mipW, mipH, rg88Mode),
            9 => DecodeR8(payload, mipW, mipH, rg88Mode),
            10 => DecodeRgba16F(payload, mipW, mipH),
            11 => DecodeR16F(payload, mipW, mipH, rg88Mode),
            12 => DecodeRg16F(payload, mipW, mipH, rg88Mode),
            13 => DecodeRgba32F(payload, mipW, mipH),
            14 => DecodeBc7(payload, mipW, mipH),
            15 => DecodeBc4(payload, mipW, mipH, rg88Mode),
            16 => DecodeBc5(payload, mipW, mipH, rg88Mode),
            _ => null
        };
        if (rgba == null) return null;

        int outW = cropW > 0 && cropW <= mipW ? cropW : mipW;
        int outH = cropH > 0 && cropH <= mipH ? cropH : mipH;
        var pngName = stem + ".png";
        SaveRgbaAsPng(rgba, mipW, mipH, outW, outH, Path.Combine(outDir, pngName));
        savedW = outW;
        savedH = outH;
        return pngName;
    }

    static int FindMp4StartOffset(byte[] data)
    {
        for (int i = 4; i < Math.Min(data.Length - 8, 65536); i++)
        {
            if (data[i] == 'f' && data[i + 1] == 't' && data[i + 2] == 'y' && data[i + 3] == 'p')
                return i - 4;
        }
        return -1;
    }

    static List<TexSpriteFrame>? TryReadTexs(BinaryReader br, MemoryStream ms, out int gifW, out int gifH)
    {
        gifW = gifH = 0;
        try
        {
            var magic = ReadNullTermString(br, 16);
            if (!magic.StartsWith("TEXS", StringComparison.Ordinal)) return null;
            int ver = int.TryParse(magic[4..], out var v) ? v : 1;
            int frameCount = br.ReadInt32();
            if (frameCount <= 0 || frameCount > 4096) return null;
            if (ver >= 3)
            {
                gifW = br.ReadInt32();
                gifH = br.ReadInt32();
            }
            var frames = new List<TexSpriteFrame>(frameCount);
            for (int i = 0; i < frameCount; i++)
            {
                if (ms.Position + 32 > ms.Length) break;
                int imgId = br.ReadInt32();
                float dur = br.ReadSingle();
                float x, y, w, wy, hx, h;
                if (ver == 1)
                {
                    // TEXS0001 speichert Koordinaten als Int32 (nicht float!)
                    x = br.ReadInt32();
                    y = br.ReadInt32();
                    w = br.ReadInt32();
                    wy = br.ReadInt32();
                    hx = br.ReadInt32();
                    h = br.ReadInt32();
                }
                else
                {
                    x = br.ReadSingle();
                    y = br.ReadSingle();
                    w = br.ReadSingle();
                    wy = br.ReadSingle();
                    hx = br.ReadSingle();
                    h = br.ReadSingle();
                }
                float spanW = MathF.Sqrt(w * w + wy * wy);
                float spanH = MathF.Sqrt(hx * hx + h * h);
                if (spanW > 1 && spanH > 1)
                    frames.Add(new TexSpriteFrame(imgId, Math.Clamp(dur, 0.016f, 5f), x, y, w, wy, hx, h));
            }
            if ((gifW <= 0 || gifH <= 0) && frames.Count > 0)
            {
                var f0 = frames[0];
                gifW = (int)Math.Round(MathF.Sqrt(f0.W * f0.W + f0.Wy * f0.Wy));
                gifH = (int)Math.Round(MathF.Sqrt(f0.Hx * f0.Hx + f0.H * f0.H));
            }
            return frames.Count > 1 ? frames : null;
        }
        catch { return null; }
    }

    static bool IsPng(byte[] b) => b.Length > 8 && b[0] == 0x89 && b[1] == 0x50 && b[2] == 0x4E && b[3] == 0x47;
    static bool IsJpeg(byte[] b) => b.Length > 4 && b[0] == 0xFF && b[1] == 0xD8 && b[2] == 0xFF;
    static bool IsGif(byte[] b) => b.Length > 6 && b[0] == 0x47 && b[1] == 0x49 && b[2] == 0x46 && b[3] == 0x38;
    static bool IsWebp(byte[] b) => b.Length > 12 && b[0] == 'R' && b[1] == 'I' && b[2] == 'F' && b[3] == 'F' && b[8] == 'W' && b[9] == 'E' && b[10] == 'B' && b[11] == 'P';
    static bool IsBmp(byte[] b) => b.Length > 14 && b[0] == 0x42 && b[1] == 0x4D;
    static bool IsMp4(byte[] b) => b.Length > 12 && b[4] == 'f' && b[5] == 't' && b[6] == 'y' && b[7] == 'p';
    static bool IsWebm(byte[] b) => b.Length > 4 && b[0] == 0x1A && b[1] == 0x45 && b[2] == 0xDF && b[3] == 0xA3;
    static bool IsDds(byte[] b) => b.Length > 128 && b[0] == 'D' && b[1] == 'D' && b[2] == 'S' && b[3] == ' ';

    static DecodedTex? TryDecodeDds(byte[] dds, string outDir, string stem, List<TexSpriteFrame>? frames, int cropW = 0, int cropH = 0, Rg88Mode rg88Mode = Rg88Mode.Sprite)
    {
        try
        {
            int h = BitConverter.ToInt32(dds, 12);
            int w = BitConverter.ToInt32(dds, 16);
            if (w <= 0 || h <= 0 || w > 8192 || h > 8192) return null;
            string fourCc = Encoding.ASCII.GetString(dds, 84, 4);
            int rgbBits = BitConverter.ToInt32(dds, 88);
            uint rMask = BitConverter.ToUInt32(dds, 92);

            byte[]? rgba = null;
            if (fourCc == "DX10" && dds.Length >= 148)
            {
                uint dxgi = BitConverter.ToUInt32(dds, 128);
                var body = new byte[dds.Length - 148];
                Buffer.BlockCopy(dds, 148, body, 0, body.Length);
                rgba = dxgi switch
                {
                    2 or 3 => DecodeRgba32F(body, w, h),
                    10 => DecodeRgba16F(body, w, h),
                    34 => DecodeRg16F(body, w, h, rg88Mode),
                    49 or 50 => DecodeRg88(body, w, h, rg88Mode),
                    54 => DecodeR16F(body, w, h, rg88Mode),
                    61 or 62 => DecodeR8(body, w, h, rg88Mode),
                    70 or 71 or 72 => DecodeDxt1(body, w, h),
                    73 or 74 or 75 => DecodeDxt3(body, w, h),
                    76 or 77 or 78 => DecodeDxt5(body, w, h),
                    79 or 80 or 81 => DecodeBc4(body, w, h, rg88Mode),
                    82 or 83 or 84 => DecodeBc5(body, w, h, rg88Mode),
                    87 or 88 => SwapBgraToRgba(body, w, h),
                    94 or 95 => DecodeBc6h(body, w, h, signed: false),
                    96 => DecodeBc6h(body, w, h, signed: true),
                    97 or 98 or 99 => DecodeBc7(body, w, h),
                    27 or 28 or 29 when body.Length >= w * h * 4 => body,
                    _ => null
                };
            }
            else
            {
                var body = new byte[dds.Length - 128];
                Buffer.BlockCopy(dds, 128, body, 0, body.Length);
                rgba = fourCc switch
                {
                    "DXT1" => DecodeDxt1(body, w, h),
                    "DXT3" => DecodeDxt3(body, w, h),
                    "DXT5" => DecodeDxt5(body, w, h),
                    "ATI1" or "BC4U" or "BC4S" => DecodeBc4(body, w, h, rg88Mode),
                    "ATI2" or "BC5U" or "BC5S" => DecodeBc5(body, w, h, rg88Mode),
                    _ when rgbBits == 24 && body.Length >= w * h * 3 => DecodeRgb24(body, w, h, bgr: rMask == 0x00FF0000 || rMask == 0),
                    _ when body.Length >= w * h * 4 => rMask == 0x00FF0000 ? SwapBgraToRgba(body, w, h) : body,
                    _ => null
                };
            }
            if (rgba == null) return null;
            int outW = cropW > 0 && cropW <= w ? cropW : w;
            int outH = cropH > 0 && cropH <= h ? cropH : h;
            var name = stem + ".png";
            SaveRgbaAsPng(rgba, w, h, outW, outH, Path.Combine(outDir, name));
            return new DecodedTex(name, outW, outH, outW, outH, IsVideo: false, frames, null);
        }
        catch { return null; }
    }

    static DecodedTex? TryDecodeTga(byte[] tga, string outDir, string stem, List<TexSpriteFrame>? frames, int cropW = 0, int cropH = 0)
    {
        try
        {
            if (tga.Length < 18) return null;
            int idLen = tga[0];
            int imgType = tga[2];
            if (imgType != 2 && imgType != 3 && imgType != 10 && imgType != 11) return null;
            int w = BitConverter.ToUInt16(tga, 12);
            int h = BitConverter.ToUInt16(tga, 14);
            int bpp = tga[16];
            bool topOrigin = (tga[17] & 0x20) != 0;
            bool isGray = imgType is 3 or 11;
            if (w <= 0 || h <= 0 || w > 8192 || h > 8192) return null;
            if (isGray ? (bpp != 8) : (bpp != 24 && bpp != 32)) return null;

            int bytesPerPx = bpp / 8;
            var rgba = new byte[w * h * 4];
            int src = 18 + idLen;
            int totalPx = w * h;
            int pxIdx = 0;

            void WritePixel(int idx, byte b, byte g, byte r, byte a)
            {
                int x = idx % w;
                int y = topOrigin ? (idx / w) : (h - 1 - idx / w);
                int dst = (y * w + x) * 4;
                rgba[dst] = r; rgba[dst + 1] = g; rgba[dst + 2] = b; rgba[dst + 3] = a;
            }

            if (imgType is 2 or 3)
            {
                for (; pxIdx < totalPx && src + bytesPerPx <= tga.Length; pxIdx++, src += bytesPerPx)
                {
                    if (isGray) WritePixel(pxIdx, tga[src], tga[src], tga[src], 255);
                    else WritePixel(pxIdx, tga[src], tga[src + 1], tga[src + 2], bytesPerPx == 4 ? tga[src + 3] : (byte)255);
                }
            }
            else
            {
                while (pxIdx < totalPx && src < tga.Length)
                {
                    byte hdr = tga[src++];
                    int count = (hdr & 0x7F) + 1;
                    if ((hdr & 0x80) != 0)
                    {
                        if (src + bytesPerPx > tga.Length) break;
                        byte b = tga[src], g = isGray ? b : tga[src + 1], r = isGray ? b : tga[src + 2], a = (!isGray && bytesPerPx == 4) ? tga[src + 3] : (byte)255;
                        src += bytesPerPx;
                        for (int k = 0; k < count && pxIdx < totalPx; k++, pxIdx++) WritePixel(pxIdx, b, g, r, a);
                    }
                    else
                    {
                        for (int k = 0; k < count && pxIdx < totalPx && src + bytesPerPx <= tga.Length; k++, pxIdx++, src += bytesPerPx)
                        {
                            if (isGray) WritePixel(pxIdx, tga[src], tga[src], tga[src], 255);
                            else WritePixel(pxIdx, tga[src], tga[src + 1], tga[src + 2], bytesPerPx == 4 ? tga[src + 3] : (byte)255);
                        }
                    }
                }
            }

            int outW = cropW > 0 && cropW <= w ? cropW : w;
            int outH = cropH > 0 && cropH <= h ? cropH : h;
            var name = stem + ".png";
            SaveRgbaAsPng(rgba, w, h, outW, outH, Path.Combine(outDir, name));
            return new DecodedTex(name, outW, outH, outW, outH, IsVideo: false, frames, null);
        }
        catch { return null; }
    }

    static string ReadNullTermString(BinaryReader br, int maxLen)
    {
        var bytes = new List<byte>(Math.Min(maxLen, 64));
        for (int i = 0; i < maxLen; i++)
        {
            if (br.BaseStream.Position >= br.BaseStream.Length) break;
            byte b = br.ReadByte();
            if (b == 0) break;
            bytes.Add(b);
        }
        return Encoding.UTF8.GetString(bytes.ToArray());
    }

    static byte[] DecompressLz4Block(byte[] src, int dstLen)
    {
        var dst = new byte[dstLen];
        int s = 0, d = 0;
        while (s < src.Length && d < dstLen)
        {
            int token = src[s++];
            int litLen = token >> 4;
            if (litLen == 15)
            {
                byte add;
                do { if (s >= src.Length) break; add = src[s++]; litLen += add; } while (add == 255);
            }
            if (litLen > 0)
            {
                int copy = Math.Min(litLen, Math.Min(src.Length - s, dstLen - d));
                Buffer.BlockCopy(src, s, dst, d, copy);
                s += copy;
                d += copy;
            }
            if (s + 2 > src.Length || d >= dstLen) break;

            int offset = src[s] | (src[s + 1] << 8);
            s += 2;
            if (offset <= 0 || offset > d) break;

            int matchLen = (token & 0x0F) + 4;
            if ((token & 0x0F) == 15)
            {
                byte add;
                do { if (s >= src.Length) break; add = src[s++]; matchLen += add; } while (add == 255);
            }
            int matchPos = d - offset;
            for (int i = 0; i < matchLen && d < dstLen; i++)
                dst[d++] = dst[matchPos++];
        }
        return dst;
    }

    static byte[] DecodeRg88(byte[] src, int w, int h, Rg88Mode mode)
    {
        var rgba = new byte[w * h * 4];
        int pxCount = Math.Min(w * h, src.Length / 2);
        for (int i = 0; i < pxCount; i++)
        {
            byte c0 = src[i * 2];
            byte c1 = src[i * 2 + 1];
            int d = i * 4;
            switch (mode)
            {
                case Rg88Mode.FlowMap:
                    // Flowmap / Normalmap: R=X, G=Y, B=128, A=255
                    rgba[d] = c0; rgba[d + 1] = c1; rgba[d + 2] = 128; rgba[d + 3] = 255;
                    break;
                case Rg88Mode.Mask:
                    // Effektmaske: .r direkt behalten und A=255 setzen, damit maskSample.r * maskSample.a nicht quadriert/ausnullt
                    rgba[d] = c0; rgba[d + 1] = c0; rgba[d + 2] = c0; rgba[d + 3] = 255;
                    break;
                default:
                    // Bild-/Partikel-/Rauch-Sprite (RA88): Graustufe (c0) + Alpha (c1)
                    rgba[d] = c0; rgba[d + 1] = c0; rgba[d + 2] = c0; rgba[d + 3] = c1;
                    break;
            }
        }
        return rgba;
    }

    static byte[] SwapBgraToRgba(byte[] src, int w, int h)
    {
        int n = Math.Min(w * h * 4, src.Length - (src.Length % 4));
        var rgba = new byte[w * h * 4];
        for (int i = 0; i < n; i += 4)
        {
            rgba[i] = src[i + 2];
            rgba[i + 1] = src[i + 1];
            rgba[i + 2] = src[i];
            rgba[i + 3] = src[i + 3];
        }
        return rgba;
    }

    static byte[] DecodeRgb24(byte[] src, int w, int h, bool bgr)
    {
        int pxCount = Math.Min(w * h, src.Length / 3);
        var rgba = new byte[w * h * 4];
        for (int i = 0; i < pxCount; i++)
        {
            int s = i * 3, d = i * 4;
            rgba[d] = bgr ? src[s + 2] : src[s];
            rgba[d + 1] = src[s + 1];
            rgba[d + 2] = bgr ? src[s] : src[s + 2];
            rgba[d + 3] = 255;
        }
        return rgba;
    }

    static byte[] DecodeRgba16F(byte[] src, int w, int h)
    {
        int pxCount = Math.Min(w * h, src.Length / 8);
        var rgba = new byte[w * h * 4];
        for (int i = 0; i < pxCount; i++)
        {
            int s = i * 8, d = i * 4;
            for (int c = 0; c < 4; c++)
            {
                float f = (float)BitConverter.ToHalf(src, s + c * 2);
                if (!float.IsFinite(f)) f = 0;
                rgba[d + c] = (byte)Math.Clamp(Math.Round(f * 255f), 0, 255);
            }
        }
        return rgba;
    }

    static bool TryReadWebpDimensions(byte[] b, out int w, out int h)
    {
        w = h = 0;
        if (!IsWebp(b) || b.Length < 30) return false;
        string chunk = Encoding.ASCII.GetString(b, 12, 4);
        if (chunk == "VP8X" && b.Length >= 30)
        {
            w = 1 + (b[24] | (b[25] << 8) | (b[26] << 16));
            h = 1 + (b[27] | (b[28] << 8) | (b[29] << 16));
            return w > 0 && h > 0;
        }
        if (chunk == "VP8 " && b.Length >= 30 && b[23] == 0x9D && b[24] == 0x01 && b[25] == 0x2A)
        {
            w = (b[26] | (b[27] << 8)) & 0x3FFF;
            h = (b[28] | (b[29] << 8)) & 0x3FFF;
            return w > 0 && h > 0;
        }
        if (chunk == "VP8L" && b.Length >= 25 && b[20] == 0x2F)
        {
            uint bits = BitConverter.ToUInt32(b, 21);
            w = (int)(bits & 0x3FFF) + 1;
            h = (int)((bits >> 14) & 0x3FFF) + 1;
            return w > 0 && h > 0;
        }
        return false;
    }

    static byte[] DecodeR8(byte[] src, int w, int h, Rg88Mode mode = Rg88Mode.Sprite)
    {
        var rgba = new byte[w * h * 4];
        int pxCount = Math.Min(w * h, src.Length);
        for (int i = 0; i < pxCount; i++)
        {
            byte v = src[i];
            int d = i * 4;
            rgba[d] = v; rgba[d + 1] = v; rgba[d + 2] = v; rgba[d + 3] = mode == Rg88Mode.Sprite ? v : (byte)255;
        }
        return rgba;
    }

    static string? TryStripOpaqueBlackParticleBg(string assetsDir, string assetRelSrc)
    {
        try
        {
            var relName = assetRelSrc.StartsWith("assets/", StringComparison.OrdinalIgnoreCase)
                ? assetRelSrc["assets/".Length..]
                : assetRelSrc;
            var full = Path.Combine(assetsDir, relName);
            if (!File.Exists(full)) return null;

            var ext = Path.GetExtension(full).ToLowerInvariant();
            if (ext is not (".png" or ".jpg" or ".jpeg" or ".bmp")) return null;

            var bytes = File.ReadAllBytes(full);
            using var ms = new MemoryStream(bytes);
            using var src = new Bitmap(ms);
            int w = src.Width, h = src.Height;
            if (w < 4 || h < 4 || w > 4096 || h > 4096) return null;

            using var bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(bmp))
                g.DrawImage(src, 0, 0, w, h);

            var bd = bmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadWrite, PixelFormat.Format32bppArgb);
            try
            {
                int stride = bd.Stride;
                var buf = new byte[stride * h];
                Marshal.Copy(bd.Scan0, buf, 0, buf.Length);

                int stepX = Math.Max(1, w / 64);
                int stepY = Math.Max(1, h / 64);
                int minA = 255, maxRgb = 0;
                for (int y = 0; y < h; y += stepY)
                for (int x = 0; x < w; x += stepX)
                {
                    int i = y * stride + x * 4;
                    byte b = buf[i], g = buf[i + 1], r = buf[i + 2], a = buf[i + 3];
                    if (a < minA) minA = a;
                    int m = Math.Max(r, Math.Max(g, b));
                    if (m > maxRgb) maxRgb = m;
                    if (minA < 245) return null;
                }
                if (maxRgb < 35) return null;

                int borderTotal = 0, borderBlack = 0;
                for (int x = 0; x < w; x += stepX)
                {
                    foreach (int y in new[] { 0, h - 1 })
                    {
                        int i = y * stride + x * 4;
                        borderTotal++;
                        if (Math.Max(buf[i + 2], Math.Max(buf[i + 1], buf[i])) <= 20) borderBlack++;
                    }
                }
                for (int y = 0; y < h; y += stepY)
                {
                    foreach (int x in new[] { 0, w - 1 })
                    {
                        int i = y * stride + x * 4;
                        borderTotal++;
                        if (Math.Max(buf[i + 2], Math.Max(buf[i + 1], buf[i])) <= 20) borderBlack++;
                    }
                }
                if (borderTotal == 0 || borderBlack * 4 < borderTotal * 3) return null;

                for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    int i = y * stride + x * 4;
                    byte b = buf[i], g = buf[i + 1], r = buf[i + 2];
                    int lum = Math.Max(r, Math.Max(g, b));
                    if (lum <= 4)
                    {
                        buf[i] = buf[i + 1] = buf[i + 2] = buf[i + 3] = 0;
                    }
                    else
                    {
                        buf[i] = (byte)Math.Min(255, b * 255 / lum);
                        buf[i + 1] = (byte)Math.Min(255, g * 255 / lum);
                        buf[i + 2] = (byte)Math.Min(255, r * 255 / lum);
                        buf[i + 3] = (byte)lum;
                    }
                }
                Marshal.Copy(buf, 0, bd.Scan0, buf.Length);
            }
            finally { bmp.UnlockBits(bd); }

            var newRel = Path.GetFileNameWithoutExtension(relName) + "_p.png";
            bmp.Save(Path.Combine(assetsDir, newRel), ImageFormat.Png);
            return "assets/" + newRel;
        }
        catch { return null; }
    }

    static byte[] DecodeDxt1(byte[] src, int w, int h)
    {
        var rgba = new byte[w * h * 4];
        int bxCount = (w + 3) / 4, byCount = (h + 3) / 4;
        int pos = 0;
        Span<byte> c = stackalloc byte[16];
        for (int by = 0; by < byCount; by++)
        for (int bx = 0; bx < bxCount; bx++)
        {
            if (pos + 8 > src.Length) return rgba;
            ushort c0 = (ushort)(src[pos] | (src[pos + 1] << 8));
            ushort c1 = (ushort)(src[pos + 2] | (src[pos + 3] << 8));
            uint bits = BitConverter.ToUInt32(src, pos + 4);
            pos += 8;

            UnpackRgb565(c0, out c[0], out c[1], out c[2]); c[3] = 255;
            UnpackRgb565(c1, out c[4], out c[5], out c[6]); c[7] = 255;
            if (c0 > c1)
            {
                c[8] = (byte)((2 * c[0] + c[4]) / 3); c[9] = (byte)((2 * c[1] + c[5]) / 3); c[10] = (byte)((2 * c[2] + c[6]) / 3); c[11] = 255;
                c[12] = (byte)((c[0] + 2 * c[4]) / 3); c[13] = (byte)((c[1] + 2 * c[5]) / 3); c[14] = (byte)((c[2] + 2 * c[6]) / 3); c[15] = 255;
            }
            else
            {
                c[8] = (byte)((c[0] + c[4]) / 2); c[9] = (byte)((c[1] + c[5]) / 2); c[10] = (byte)((c[2] + c[6]) / 2); c[11] = 255;
                c[12] = c[13] = c[14] = c[15] = 0;
            }

            for (int py = 0; py < 4; py++)
            for (int px = 0; px < 4; px++)
            {
                int idx = (int)((bits >> (2 * (py * 4 + px))) & 3) * 4;
                int x = bx * 4 + px, y = by * 4 + py;
                if (x >= w || y >= h) continue;
                int dst = (y * w + x) * 4;
                rgba[dst] = c[idx]; rgba[dst + 1] = c[idx + 1]; rgba[dst + 2] = c[idx + 2]; rgba[dst + 3] = c[idx + 3];
            }
        }
        return rgba;
    }

    static byte[] DecodeDxt3(byte[] src, int w, int h)
    {
        var rgba = new byte[w * h * 4];
        int bxCount = (w + 3) / 4, byCount = (h + 3) / 4;
        int pos = 0;
        Span<byte> c = stackalloc byte[16];
        for (int by = 0; by < byCount; by++)
        for (int bx = 0; bx < bxCount; bx++)
        {
            if (pos + 16 > src.Length) return rgba;
            ulong alphaRow = BitConverter.ToUInt64(src, pos);
            ushort c0 = (ushort)(src[pos + 8] | (src[pos + 9] << 8));
            ushort c1 = (ushort)(src[pos + 10] | (src[pos + 11] << 8));
            uint bits = BitConverter.ToUInt32(src, pos + 12);
            pos += 16;

            UnpackRgb565(c0, out c[0], out c[1], out c[2]);
            UnpackRgb565(c1, out c[4], out c[5], out c[6]);
            c[8] = (byte)((2 * c[0] + c[4]) / 3); c[9] = (byte)((2 * c[1] + c[5]) / 3); c[10] = (byte)((2 * c[2] + c[6]) / 3);
            c[12] = (byte)((c[0] + 2 * c[4]) / 3); c[13] = (byte)((c[1] + 2 * c[5]) / 3); c[14] = (byte)((c[2] + 2 * c[6]) / 3);

            for (int py = 0; py < 4; py++)
            for (int px = 0; px < 4; px++)
            {
                int pi = py * 4 + px;
                int cIdx = (int)((bits >> (2 * pi)) & 3) * 4;
                int a4 = (int)((alphaRow >> (4 * pi)) & 0xF);
                byte a8 = (byte)((a4 << 4) | a4);
                int x = bx * 4 + px, y = by * 4 + py;
                if (x >= w || y >= h) continue;
                int dst = (y * w + x) * 4;
                rgba[dst] = c[cIdx]; rgba[dst + 1] = c[cIdx + 1]; rgba[dst + 2] = c[cIdx + 2]; rgba[dst + 3] = a8;
            }
        }
        return rgba;
    }

    static byte[] DecodeDxt5(byte[] src, int w, int h)
    {
        var rgba = new byte[w * h * 4];
        int bxCount = (w + 3) / 4, byCount = (h + 3) / 4;
        int pos = 0;
        Span<byte> a = stackalloc byte[8];
        Span<byte> c = stackalloc byte[16];
        for (int by = 0; by < byCount; by++)
        for (int bx = 0; bx < bxCount; bx++)
        {
            if (pos + 16 > src.Length) return rgba;
            a[0] = src[pos]; a[1] = src[pos + 1];
            ulong aBits = 0;
            for (int i = 0; i < 6; i++) aBits |= (ulong)src[pos + 2 + i] << (8 * i);

            if (a[0] > a[1])
            {
                for (int i = 1; i <= 6; i++) a[i + 1] = (byte)(((7 - i) * a[0] + i * a[1]) / 7);
            }
            else
            {
                for (int i = 1; i <= 4; i++) a[i + 1] = (byte)(((5 - i) * a[0] + i * a[1]) / 5);
                a[6] = 0; a[7] = 255;
            }

            ushort c0 = (ushort)(src[pos + 8] | (src[pos + 9] << 8));
            ushort c1 = (ushort)(src[pos + 10] | (src[pos + 11] << 8));
            uint bits = BitConverter.ToUInt32(src, pos + 12);
            pos += 16;

            UnpackRgb565(c0, out c[0], out c[1], out c[2]);
            UnpackRgb565(c1, out c[4], out c[5], out c[6]);
            c[8] = (byte)((2 * c[0] + c[4]) / 3); c[9] = (byte)((2 * c[1] + c[5]) / 3); c[10] = (byte)((2 * c[2] + c[6]) / 3);
            c[12] = (byte)((c[0] + 2 * c[4]) / 3); c[13] = (byte)((c[1] + 2 * c[5]) / 3); c[14] = (byte)((c[2] + 2 * c[6]) / 3);

            for (int py = 0; py < 4; py++)
            for (int px = 0; px < 4; px++)
            {
                int pi = py * 4 + px;
                int cIdx = (int)((bits >> (2 * pi)) & 3) * 4;
                int aIdx = (int)((aBits >> (3 * pi)) & 7);
                int x = bx * 4 + px, y = by * 4 + py;
                if (x >= w || y >= h) continue;
                int dst = (y * w + x) * 4;
                rgba[dst] = c[cIdx]; rgba[dst + 1] = c[cIdx + 1]; rgba[dst + 2] = c[cIdx + 2]; rgba[dst + 3] = a[aIdx];
            }
        }
        return rgba;
    }

    static void UnpackRgb565(ushort v, out byte r, out byte g, out byte b)
    {
        int r5 = (v >> 11) & 31, g6 = (v >> 5) & 63, b5 = v & 31;
        r = (byte)((r5 << 3) | (r5 >> 2));
        g = (byte)((g6 << 2) | (g6 >> 4));
        b = (byte)((b5 << 3) | (b5 >> 2));
    }

    static void SaveRgbaAsPng(byte[] rgba, int srcW, int srcH, int outW, int outH, string path)
    {
        using var bmp = new Bitmap(outW, outH, PixelFormat.Format32bppArgb);
        var bd = bmp.LockBits(new Rectangle(0, 0, outW, outH), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
        try
        {
            var row = new byte[outW * 4];
            for (int y = 0; y < outH; y++)
            {
                int sOff = y * srcW * 4;
                for (int x = 0; x < outW; x++)
                {
                    int si = sOff + x * 4;
                    int di = x * 4;
                    row[di] = rgba[si + 2];
                    row[di + 1] = rgba[si + 1];
                    row[di + 2] = rgba[si];
                    row[di + 3] = rgba[si + 3];
                }
                Marshal.Copy(row, 0, bd.Scan0 + y * bd.Stride, row.Length);
            }
        }
        finally { bmp.UnlockBits(bd); }
        bmp.Save(path, ImageFormat.Png);
    }

    static bool TryReadImageDimensions(string path, out int w, out int h)
    {
        w = h = 0;
        try
        {
            using var img = Image.FromFile(path);
            w = img.Width; h = img.Height;
            return true;
        }
        catch { return false; }
    }

    // ---------- JSON Helfer (mit User-Property-Auflösung!) ----------
    static JsonElement ResolveUserElement(JsonElement el, Dictionary<string, JsonElement> userProps)
    {
        if (el.ValueKind == JsonValueKind.Object)
        {
            bool hasUnmatchedCond = false;
            if (el.TryGetProperty("user", out var u))
            {
                if (u.ValueKind == JsonValueKind.String)
                {
                    var key = u.GetString();
                    if (!string.IsNullOrEmpty(key) && userProps.TryGetValue(key, out var hit))
                        return hit;
                }
                else if (u.ValueKind == JsonValueKind.Object &&
                         u.TryGetProperty("name", out var un) && un.ValueKind == JsonValueKind.String)
                {
                    var key = un.GetString();
                    if (!string.IsNullOrEmpty(key) && userProps.TryGetValue(key, out var hit))
                    {
                        if (u.TryGetProperty("condition", out var cond) && cond.ValueKind == JsonValueKind.String)
                        {
                            var condStr = (cond.GetString() ?? "").Trim();
                            var actualStr = (hit.ValueKind == JsonValueKind.String ? hit.GetString() : hit.ToString())?.Trim() ?? "";
                            bool matched = string.Equals(actualStr, condStr, StringComparison.OrdinalIgnoreCase) ||
                                (actualStr.Equals("true", StringComparison.OrdinalIgnoreCase) && condStr == "1") ||
                                (actualStr.Equals("false", StringComparison.OrdinalIgnoreCase) && condStr == "0") ||
                                (actualStr == "1" && condStr.Equals("true", StringComparison.OrdinalIgnoreCase)) ||
                                (actualStr == "0" && condStr.Equals("false", StringComparison.OrdinalIgnoreCase));
                            using var tmp = JsonDocument.Parse(matched ? "true" : "false");
                            return tmp.RootElement.Clone();
                        }
                        return hit;
                    }
                    hasUnmatchedCond = u.TryGetProperty("condition", out _);
                }
            }
            if (el.TryGetProperty("value", out var v))
                return v;
            if (hasUnmatchedCond)
            {
                using var tmpFalse = JsonDocument.Parse("false");
                return tmpFalse.RootElement.Clone();
            }
        }
        return el;
    }

    static string? ReadScriptProp(JsonElement obj, string name)
    {
        if (!obj.TryGetProperty(name, out var el) || el.ValueKind != JsonValueKind.Object) return null;
        if (el.TryGetProperty("script", out var sc) && sc.ValueKind == JsonValueKind.String)
        {
            var s = sc.GetString();
            if (!string.IsNullOrWhiteSpace(s)) return s;
        }
        return null;
    }

    static string? ReadRawStringProp(JsonElement obj, string name)
    {
        if (!obj.TryGetProperty(name, out var el)) return null;
        if (el.ValueKind == JsonValueKind.String) return el.GetString();
        if (el.ValueKind == JsonValueKind.Object && el.TryGetProperty("value", out var v) && v.ValueKind == JsonValueKind.String)
            return v.GetString();
        return null;
    }

    static string? ReadStringProp(JsonElement obj, string name, Dictionary<string, JsonElement> userProps)
    {
        if (!obj.TryGetProperty(name, out var el)) return null;
        return ResolvePropString(el, userProps);
    }

    static string? ResolvePropString(JsonElement el, Dictionary<string, JsonElement> userProps)
    {
        var r = ResolveUserElement(el, userProps);
        return r.ValueKind == JsonValueKind.String ? r.GetString() : null;
    }

    static bool ReadBoolProp(JsonElement obj, string name, Dictionary<string, JsonElement> userProps, bool fallback)
    {
        if (!obj.TryGetProperty(name, out var el)) return fallback;
        var r = ResolveUserElement(el, userProps);
        if (r.ValueKind == JsonValueKind.True) return true;
        if (r.ValueKind == JsonValueKind.False) return false;
        if (r.ValueKind == JsonValueKind.Number && r.TryGetInt32(out var iv)) return iv != 0;
        if (r.ValueKind == JsonValueKind.String && bool.TryParse(r.GetString(), out var bv)) return bv;
        return fallback;
    }

    static bool TryResolvePropNumber(JsonElement el, Dictionary<string, JsonElement> userProps, out double value)
    {
        value = 0;
        var r = ResolveUserElement(el, userProps);
        if (r.ValueKind == JsonValueKind.Number && r.TryGetDouble(out value)) return true;
        if (r.ValueKind == JsonValueKind.String && double.TryParse(r.GetString(), CultureInfo.InvariantCulture, out value)) return true;
        if (r.ValueKind == JsonValueKind.True) { value = 1; return true; }
        if (r.ValueKind == JsonValueKind.False) { value = 0; return true; }
        return false;
    }

    static double ReadNumberProp(JsonElement obj, string name, Dictionary<string, JsonElement> userProps, double fallback)
    {
        if (!obj.TryGetProperty(name, out var el)) return fallback;
        return TryResolvePropNumber(el, userProps, out var n) ? n : fallback;
    }

    static (double X, double Y, double Z) ReadVec3Prop(JsonElement obj, string name, Dictionary<string, JsonElement> userProps, double dx, double dy, double dz)
    {
        if (!obj.TryGetProperty(name, out var el)) return (dx, dy, dz);
        var r = ResolveUserElement(el, userProps);
        if (r.ValueKind == JsonValueKind.Number && r.TryGetDouble(out var sn)) return (sn, sn, sn);
        if (r.ValueKind == JsonValueKind.Array)
        {
            double ax = dx, ay = dy, az = dz;
            int idx = 0;
            foreach (var item in r.EnumerateArray())
            {
                if (item.TryGetDouble(out var v))
                {
                    if (idx == 0) ax = v;
                    else if (idx == 1) ay = v;
                    else if (idx == 2) az = v;
                }
                idx++;
            }
            return (ax, ay, az);
        }
        var raw = r.ValueKind == JsonValueKind.String ? r.GetString() : null;
        if (string.IsNullOrWhiteSpace(raw)) return (dx, dy, dz);
        var parts = raw.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 1 && double.TryParse(parts[0], CultureInfo.InvariantCulture, out var single))
            return (single, single, single);
        double x = parts.Length >= 1 && double.TryParse(parts[0], CultureInfo.InvariantCulture, out var vx) ? vx : dx;
        double y = parts.Length >= 2 && double.TryParse(parts[1], CultureInfo.InvariantCulture, out var vy) ? vy : dy;
        double z = parts.Length >= 3 && double.TryParse(parts[2], CultureInfo.InvariantCulture, out var vz) ? vz : dz;
        return (x, y, z);
    }

    static (double X, double Y) ReadVec2Prop(JsonElement obj, string name, Dictionary<string, JsonElement> userProps, double dx, double dy)
    {
        if (!obj.TryGetProperty(name, out var el)) return (dx, dy);
        var r = ResolveUserElement(el, userProps);
        if (r.ValueKind == JsonValueKind.Number && r.TryGetDouble(out var sn)) return (sn, sn);
        if (r.ValueKind == JsonValueKind.Array)
        {
            double ax = dx, ay = dy;
            int idx = 0;
            foreach (var item in r.EnumerateArray())
            {
                if (item.TryGetDouble(out var v))
                {
                    if (idx == 0) ax = v;
                    else if (idx == 1) ay = v;
                }
                idx++;
            }
            return (ax, ay);
        }
        var raw = r.ValueKind == JsonValueKind.String ? r.GetString() : null;
        if (string.IsNullOrWhiteSpace(raw)) return (dx, dy);
        var parts = raw.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 1 && double.TryParse(parts[0], CultureInfo.InvariantCulture, out var single))
            return (single, single);
        double x = parts.Length >= 1 && double.TryParse(parts[0], CultureInfo.InvariantCulture, out var vx) ? vx : dx;
        double y = parts.Length >= 2 && double.TryParse(parts[1], CultureInfo.InvariantCulture, out var vy) ? vy : dy;
        return (x, y);
    }

    static bool TryParseColorVec(string? raw, out string hex)
    {
        hex = "#ffffff";
        if (string.IsNullOrWhiteSpace(raw)) return false;
        var parts = raw.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 3) return false;
        if (double.TryParse(parts[0], CultureInfo.InvariantCulture, out var r) &&
            double.TryParse(parts[1], CultureInfo.InvariantCulture, out var g) &&
            double.TryParse(parts[2], CultureInfo.InvariantCulture, out var b))
        {
            if (r > 1.0 || g > 1.0 || b > 1.0) { r /= 255.0; g /= 255.0; b /= 255.0; }
            hex = $"#{(int)Math.Clamp(r * 255, 0, 255):X2}{(int)Math.Clamp(g * 255, 0, 255):X2}{(int)Math.Clamp(b * 255, 0, 255):X2}";
            return true;
        }
        return false;
    }

    // ---------- Datei-Helfer ----------
    static string AllocateTargetDir(string rawName, string? sourceId)
    {
        var baseName = SanitizeDirName(rawName);
        var path = Path.Combine(Config.WallpaperDir, baseName);
        if (!string.IsNullOrWhiteSpace(sourceId) && Directory.Exists(path))
        {
            var mf = Path.Combine(path, ManifestFileName);
            var existing = WebWallpaperWindow.TryReadManifest(mf);
            if (existing != null && !string.Equals(existing.SourceId, sourceId, StringComparison.OrdinalIgnoreCase))
                return Path.Combine(Config.WallpaperDir, SanitizeDirName($"{baseName} [{sourceId}]"));
        }
        return path;
    }

    static string? CopyPreviewIfNeeded(string? previewFile, string targetDir)
    {
        if (string.IsNullOrWhiteSpace(previewFile) || !File.Exists(previewFile)) return null;
        var ext = Path.GetExtension(previewFile).ToLowerInvariant();
        if (string.IsNullOrEmpty(ext)) ext = ".jpg";
        var destName = "preview" + ext;
        var dest = Path.Combine(targetDir, destName);
        try
        {
            if (!string.Equals(Path.GetFullPath(previewFile), Path.GetFullPath(dest), StringComparison.OrdinalIgnoreCase))
                File.Copy(previewFile, dest, true);
            return destName;
        }
        catch { return null; }
    }

    static async Task CopyFileAsync(string srcFile, string destFile, CancellationToken ct)
    {
        await using var src = new FileStream(srcFile, FileMode.Open, FileAccess.Read, FileShare.Read, 262144, useAsync: true);
        await using var dst = new FileStream(destFile, FileMode.Create, FileAccess.Write, FileShare.None, 262144, useAsync: true);
        await src.CopyToAsync(dst, 262144, ct);
    }

    static async Task CopyDirectoryAsync(string sourceDir, string targetDir, CancellationToken ct)
    {
        var targetBase = Path.GetFullPath(targetDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        foreach (var file in Directory.EnumerateFiles(sourceDir, "*", SearchOption.AllDirectories))
        {
            ct.ThrowIfCancellationRequested();
            var rel = Path.GetRelativePath(sourceDir, file);
            var dest = Path.GetFullPath(Path.Combine(targetDir, rel));
            if (!dest.StartsWith(targetBase, StringComparison.OrdinalIgnoreCase)) continue;
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            await CopyFileAsync(file, dest, ct);
        }
    }

    public static string SanitizeDirName(string raw)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var cleaned = new string(raw.Select(c => invalid.Contains(c) || c == '#' || c == '%' ? '_' : c).ToArray()).Trim().TrimEnd('.');
        if (cleaned.Length > 72) cleaned = cleaned[..72].Trim();
        return string.IsNullOrWhiteSpace(cleaned) ? "Wallpaper" : cleaned;
    }
}
