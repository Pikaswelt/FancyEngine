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
public static class SceneWallpaper
{
    public const string ManifestFileName = "fancy.wallpaper.json";
    public const int CurrentConverterVersion = 3;

    static readonly HashSet<string> KnownAssetExts = new(StringComparer.OrdinalIgnoreCase)
    {
        ".tex", ".json", ".png", ".jpg", ".jpeg", ".webp", ".gif", ".bmp", ".tga", ".dds",
        ".mp4", ".webm", ".ogv", ".mov", ".mkv", ".mp3", ".ogg", ".wav", ".flac", ".m4a", ".aac",
        ".mdl", ".frag", ".vert", ".html", ".htm", ".pkg", ".mpkg"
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
        try
        {
            var dbg = new
            {
                converterVersion = CurrentConverterVersion,
                orthoW = sceneData.OrthoW,
                orthoH = sceneData.OrthoH,
                layers = sceneData.Layers.Select(l => new
                {
                    l.Id, l.ZOrder, l.Src, l.IsVideo, l.Width, l.Height, l.HasPuppetMdl,
                    frames = l.Frames?.Count ?? 0,
                    effects = l.Effects.Select(e => new { e.Kind, e.Strength, e.Speed, e.Scale, e.MaskSrc, e.FlowSrc })
                }),
                particles = sceneData.Particles.Select(p => new
                {
                    p.ZOrder, p.Src, p.Count, p.AnimationMode, p.X, p.Y, p.EmitW, p.EmitH,
                    p.VxMin, p.VxMax, p.VyMin, p.VyMax, p.GravityX, p.GravityY, p.LifeMin, p.LifeMax,
                    frames = p.Frames?.Count ?? 0
                }),
                soundGroups = sceneData.SoundGroups.Select(g => new { g.Mode, g.Volume, tracks = g.Tracks.Count })
            };
            await File.WriteAllTextAsync(Path.Combine(targetDir, "scene-debug.json"),
                JsonSerializer.Serialize(dbg, new JsonSerializerOptions { WriteIndented = true }), ct);
        }
        catch { }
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
        try
        {
            var dbg = new
            {
                converterVersion = CurrentConverterVersion,
                orthoW = sceneData.OrthoW,
                orthoH = sceneData.OrthoH,
                layers = sceneData.Layers.Select(l => new
                {
                    l.Id, l.ZOrder, l.Src, l.IsVideo, l.Width, l.Height, l.HasPuppetMdl,
                    frames = l.Frames?.Count ?? 0,
                    effects = l.Effects.Select(e => new { e.Kind, e.Strength, e.Speed, e.Scale, e.MaskSrc, e.FlowSrc })
                }),
                particles = sceneData.Particles.Select(p => new
                {
                    p.ZOrder, p.Src, p.Count, p.AnimationMode, p.X, p.Y, p.EmitW, p.EmitH,
                    p.VxMin, p.VxMax, p.VyMin, p.VyMax, p.GravityX, p.GravityY, p.LifeMin, p.LifeMax,
                    frames = p.Frames?.Count ?? 0
                }),
                soundGroups = sceneData.SoundGroups.Select(g => new { g.Mode, g.Volume, tracks = g.Tracks.Count })
            };
            await File.WriteAllTextAsync(Path.Combine(targetDir, "scene-debug.json"),
                JsonSerializer.Serialize(dbg, new JsonSerializerOptions { WriteIndented = true }), ct);
        }
        catch { }
        return manifestPath;
    }

    /// <summary>Importiert ein Wallpaper-Engine-Anwendungs-Wallpaper (type="application", .exe) in die Bibliothek.</summary>
    public static async Task<string> ImportApplicationAsync(
        string sourceFolder,
        string title,
        string? exeRelative,
        string? previewFile,
        CancellationToken ct,
        string? sourceId = null)
    {
        Directory.CreateDirectory(Config.WallpaperDir);
        var targetDir = AllocateTargetDir("WE - " + title, sourceId);
        Directory.CreateDirectory(targetDir);

        string exeFull = "";
        if (!string.IsNullOrWhiteSpace(exeRelative))
        {
            var cand = Path.Combine(sourceFolder, exeRelative.Replace('/', '\\').TrimStart('\\'));
            if (File.Exists(cand)) exeFull = cand;
        }
        if (string.IsNullOrEmpty(exeFull))
            exeFull = Directory.EnumerateFiles(sourceFolder, "*.exe", SearchOption.AllDirectories).FirstOrDefault() ?? "";

        long totalBytes = 0;
        try
        {
            foreach (var f in Directory.EnumerateFiles(sourceFolder, "*", SearchOption.AllDirectories))
            {
                totalBytes += new FileInfo(f).Length;
                if (totalBytes > 250L * 1024 * 1024) break;
            }
        }
        catch { }

        string exeEntry;
        if (totalBytes <= 250L * 1024 * 1024 && !string.IsNullOrEmpty(exeFull))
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
            Preview = relPreview,
            SourceId = sourceId,
            ConverterVersion = CurrentConverterVersion
        };
        var manifestPath = Path.Combine(targetDir, ManifestFileName);
        await File.WriteAllTextAsync(manifestPath, JsonSerializer.Serialize(manifest, new JsonSerializerOptions { WriteIndented = true }), ct);
        try
        {
            var dbg = new
            {
                converterVersion = CurrentConverterVersion,
                orthoW = sceneData.OrthoW,
                orthoH = sceneData.OrthoH,
                layers = sceneData.Layers.Select(l => new
                {
                    l.Id, l.ZOrder, l.Src, l.IsVideo, l.Width, l.Height, l.HasPuppetMdl,
                    frames = l.Frames?.Count ?? 0,
                    effects = l.Effects.Select(e => new { e.Kind, e.Strength, e.Speed, e.Scale, e.MaskSrc, e.FlowSrc })
                }),
                particles = sceneData.Particles.Select(p => new
                {
                    p.ZOrder, p.Src, p.Count, p.AnimationMode, p.X, p.Y, p.EmitW, p.EmitH,
                    p.VxMin, p.VxMax, p.VyMin, p.VyMax, p.GravityX, p.GravityY, p.LifeMin, p.LifeMax,
                    frames = p.Frames?.Count ?? 0
                }),
                soundGroups = sceneData.SoundGroups.Select(g => new { g.Mode, g.Volume, tracks = g.Tracks.Count })
            };
            await File.WriteAllTextAsync(Path.Combine(targetDir, "scene-debug.json"),
                JsonSerializer.Serialize(dbg, new JsonSerializerOptions { WriteIndented = true }), ct);
        }
        catch { }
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
        IReadOnlyList<string>? steamLibraries = null)
    {
        Directory.CreateDirectory(Config.WallpaperDir);
        var targetDir = AllocateTargetDir("WE - " + title, sourceId);
        Directory.CreateDirectory(targetDir);
        var assetsDir = Path.Combine(targetDir, "assets");
        // Alte Assets beim Neu-Konvertieren sauber entfernen
        try { if (Directory.Exists(assetsDir)) Directory.Delete(assetsDir, true); } catch { }
        Directory.CreateDirectory(assetsDir);

        var sceneData = new SceneRenderData { Title = title };

        await Task.Run(() =>
        {
            try
            {
                var libs = steamLibraries ?? WallpaperEngineImporter.DiscoverSteamLibraries();
                using var vfs = SceneVfs.Build(sourceFolder, pkgRelative, libs);
                var userProps = LoadUserProperties(sourceFolder, userPropertiesOverrideJson);
                var decodedCache = new Dictionary<string, DecodedTex?>(StringComparer.OrdinalIgnoreCase);
                int assetCounter = 0;

                DecodedTex? ExtractTextureAsset(string? rawRef, bool isFlowMap = false)
                {
                    if (string.IsNullOrWhiteSpace(rawRef)) return null;
                    var candidates = BuildAssetPathCandidates(rawRef, "materials", [".tex", ".png", ".jpg", ".jpeg", ".webp", ".gif", ".mp4", ".webm", ".bmp", ".tga", ".dds"]);
                    string cachePrefix = isFlowMap ? "flow|" : "tex|";
                    foreach (var cand in candidates)
                    {
                        var cacheKey = cachePrefix + cand;
                        if (decodedCache.TryGetValue(cacheKey, out var hit)) return hit;
                        var bytes = vfs.TryRead(cand);
                        if (bytes == null || bytes.Length < 12) continue;

                        var ext = Path.GetExtension(cand).ToLowerInvariant();
                        DecodedTex? dec = null;
                        var stem = $"tex_{++assetCounter}";

                        if (ext == ".tex")
                            dec = TryDecodeTex(bytes, assetsDir, stem, isFlowMap);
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
                            dec = TryDecodeDds(bytes, assetsDir, stem, null);
                        else if (ext == ".tga")
                            dec = TryDecodeTga(bytes, assetsDir, stem, null);

                        decodedCache[cacheKey] = dec;
                        if (dec != null) return dec;
                    }
                    return null;
                }

                // 1) scene.json parsen (falls vorhanden)
                var sceneBytes = vfs.TryRead("scene.json") ?? vfs.TryReadByFileName("scene.json");
                if (sceneBytes != null)
                {
                    ParseFullSceneJson(sceneBytes, vfs, userProps, assetsDir, ExtractTextureAsset, ref assetCounter, sceneData, ct);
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
                        sceneData.SoundGroups.Add(new SceneSoundGroupSpec
                        {
                            Tracks = fallbackTracks,
                            Volume = 0.85,
                            Mode = "loop"
                        });
                    }
                }

                // 3) Visueller Fallback: Falls scene.json keine Ebenen aufgelöst hat, alle Projekt-Medien direkt extrahieren
                if (sceneData.Layers.Count == 0)
                {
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
                            var dec = ExtractTextureAsset(path, false);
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

        if (sceneData.Layers.Count == 0)
        {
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
            Title = title,
            Entry = "index.html",
            Preview = relPreview,
            SourceId = sourceId,
            UserPropertiesJson = userPropertiesOverrideJson,
            ConverterVersion = CurrentConverterVersion
        };
        var manifestPath = Path.Combine(targetDir, ManifestFileName);
        await File.WriteAllTextAsync(manifestPath, JsonSerializer.Serialize(manifest, new JsonSerializerOptions { WriteIndented = true }), ct);
        try
        {
            var dbg = new
            {
                converterVersion = CurrentConverterVersion,
                orthoW = sceneData.OrthoW,
                orthoH = sceneData.OrthoH,
                layers = sceneData.Layers.Select(l => new
                {
                    l.Id, l.ZOrder, l.Src, l.IsVideo, l.Width, l.Height, l.HasPuppetMdl,
                    frames = l.Frames?.Count ?? 0,
                    effects = l.Effects.Select(e => new { e.Kind, e.Strength, e.Speed, e.Scale, e.MaskSrc, e.FlowSrc })
                }),
                particles = sceneData.Particles.Select(p => new
                {
                    p.ZOrder, p.Src, p.Count, p.AnimationMode, p.X, p.Y, p.EmitW, p.EmitH,
                    p.VxMin, p.VxMax, p.VyMin, p.VyMax, p.GravityX, p.GravityY, p.LifeMin, p.LifeMax,
                    frames = p.Frames?.Count ?? 0
                }),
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
        public bool Bloom { get; set; } = true;
        public List<SceneNodeSpec> Nodes { get; } = new();
        public List<SceneLayerSpec> Layers { get; } = new();
        public List<SceneParticleSpec> Particles { get; } = new();
        public List<SceneSoundGroupSpec> SoundGroups { get; } = new();
        public List<SceneTextSpec> Texts { get; } = new();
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
        public double X { get; set; }
        public double Y { get; set; } // WE Y-up Koordinaten!
        public double ScaleX { get; set; } = 1;
        public double ScaleY { get; set; } = 1;
        public double AngleRad { get; set; }
        public double Alpha { get; set; } = 1;
        public bool Visible { get; set; } = true;
        public AnimTrack? OriginAnim { get; set; }
        public AnimTrack? ScaleAnim { get; set; }
        public AnimTrack? AngleAnim { get; set; }
        public AnimTrack? AlphaAnim { get; set; }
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
        public double DirX { get; set; } = 1.0;
        public double DirY { get; set; } = 0.25;
        public double Min { get; set; }
        public double Max { get; set; } = 1.0;
        public string? MaskSrc { get; set; }
        public string? FlowSrc { get; set; }
        public string? Color { get; set; }
    }

    sealed class SceneLayerSpec
    {
        public int Id { get; set; }
        public int ZOrder { get; set; }
        public int? ParentId { get; set; }
        public bool HasPuppetMdl { get; set; }
        public string Src { get; set; } = "";
        public List<string>? AtlasFiles { get; set; }
        public int AtlasWidth { get; set; }
        public int AtlasHeight { get; set; }
        public bool IsVideo { get; set; }
        public bool IsSolid { get; set; }
        public bool FullCover { get; set; }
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

    sealed class SceneParticleSpec
    {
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
        public bool SphereEmitter { get; set; }
        public int Count { get; set; } = 48;
        public double Rate { get; set; } = 12;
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
        public double TurbSpeed { get; set; }
        public double TurbScale { get; set; }
        public double FadeIn { get; set; } = 0.15;
        public double FadeOut { get; set; } = 0.75;
        public double SizeStart { get; set; } = 1.0;
        public double SizeEnd { get; set; } = 1.0;
        public double AlphaMin { get; set; } = 0.4;
        public double AlphaMax { get; set; } = 0.9;
        public double RotMin { get; set; }
        public double RotMax { get; set; }
        public double AngVelMin { get; set; }
        public double AngVelMax { get; set; }
        public string ColorMin { get; set; } = "#ffffff";
        public string ColorMax { get; set; } = "#ffffff";
        public double LayerAlpha { get; set; } = 1.0;
        public string Blend { get; set; } = "lighter";
        public double ParallaxX { get; set; } = 0.8;
        public double ParallaxY { get; set; } = 0.8;
    }

    sealed class SceneSoundGroupSpec
    {
        public List<string> Tracks { get; set; } = new();
        public double Volume { get; set; } = 0.85;
        public string Mode { get; set; } = "loop"; // "loop", "random", "single"
        public double MinTime { get; set; }
        public double MaxTime { get; set; }
        public bool StartSilent { get; set; }
    }

    sealed class SceneTextSpec
    {
        public int? ParentId { get; set; }
        public string Text { get; set; } = "";
        public double X { get; set; } // WE Y-up
        public double Y { get; set; }
        public double FontSize { get; set; } = 42;
        public string Color { get; set; } = "#ffffff";
        public double Alpha { get; set; } = 1;
    }

    sealed record TexSpriteFrame(int ImageId, float Duration, float X, float Y, float W, float Wy, float Hx, float H);
    sealed record DecodedTex(string FileName, int Width, int Height, int AtlasWidth, int AtlasHeight, bool IsVideo, List<TexSpriteFrame>? Frames, List<string>? AtlasFiles);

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
        Func<string?, bool, DecodedTex?> extractTex,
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
                data.Bloom = ReadBoolProp(gen, "bloom", userProps, true);
            }

            if (!root.TryGetProperty("objects", out var objects) || objects.ValueKind != JsonValueKind.Array)
                return;

            int autoId = 100000;
            int zOrder = 0;
            foreach (var obj in objects.EnumerateArray())
            {
                if (ct.IsCancellationRequested) break;
                if (obj.ValueKind != JsonValueKind.Object) continue;
                int myZ = ++zOrder;

                int objId = obj.TryGetProperty("id", out var idEl) && idEl.ValueKind == JsonValueKind.Number && idEl.TryGetInt32(out var parsedId)
                    ? parsedId : ++autoId;
                int? parentId = obj.TryGetProperty("parent", out var parEl) && parEl.ValueKind == JsonValueKind.Number && parEl.TryGetInt32(out var parsedPar)
                    ? parsedPar : null;

                bool visible = ReadBoolProp(obj, "visible", userProps, true);
                double defX = parentId.HasValue ? 0 : data.OrthoW / 2.0;
                double defY = parentId.HasValue ? 0 : data.OrthoH / 2.0;
                var (ox, oy, _) = ReadVec3Prop(obj, "origin", userProps, defX, defY, 0);
                var (sx, sy, _) = ReadVec3Prop(obj, "scale", userProps, 1, 1, 1);
                var (_, _, rz) = ReadVec3Prop(obj, "angles", userProps, 0, 0, 0);
                double alpha = ReadNumberProp(obj, "alpha", userProps, 1.0);

                var originAnim = ReadAnimTrack(obj, "origin");
                var scaleAnim = ReadAnimTrack(obj, "scale");
                var angleAnim = ReadAnimTrack(obj, "angles");
                var alphaAnim = ReadAnimTrack(obj, "alpha");

                // Jedes Objekt (auch reine Parent-Container!) in die Knotenliste aufnehmen
                data.Nodes.Add(new SceneNodeSpec
                {
                    Id = objId,
                    ParentId = parentId,
                    X = ox,
                    Y = oy,
                    ScaleX = sx,
                    ScaleY = sy,
                    AngleRad = rz,
                    Alpha = Math.Clamp(alpha, 0, 1),
                    Visible = visible,
                    OriginAnim = originAnim,
                    ScaleAnim = scaleAnim,
                    AngleAnim = angleAnim,
                    AlphaAnim = alphaAnim
                });

                if (!visible) continue;

                // 1) Sound-Objekt (Array, Einzelstring oder User-Property-Objekt)
                if (obj.TryGetProperty("sound", out var soundProp))
                {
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
                            if (found == null || found.Value.Bytes.Length < 256 || found.Value.Bytes.Length > 60 * 1024 * 1024) continue;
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

                if (alpha <= 0.005 && alphaAnim == null) continue;

                var (px, py) = ReadVec2Prop(obj, "parallaxDepth", userProps, 1, 1);
                string? tintHex = null;
                if (obj.TryGetProperty("color", out var colProp) && TryParseColorVec(ResolvePropString(colProp, userProps), out var ch))
                {
                    if (!ch.Equals("#FFFFFF", StringComparison.OrdinalIgnoreCase)) tintHex = ch;
                }

                // 2) Partikel-System (Pfad ODER inline JSON-Objekt, bis zu 32 Emitter)
                if (obj.TryGetProperty("particle", out var partProp) && data.Particles.Count < 32)
                {
                    SceneParticleSpec? pSpec = null;
                    if (partProp.ValueKind == JsonValueKind.Object)
                    {
                        pSpec = ParseParticleJson(partProp, obj, vfs, userProps, extractTex, parentId, myZ, ox, oy, sx, sy, rz, data.OrthoW, data.OrthoH, alpha, tintHex, px, py);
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
                                    pSpec = ParseParticleJson(pDoc.RootElement, obj, vfs, userProps, extractTex, parentId, myZ, ox, oy, sx, sy, rz, data.OrthoW, data.OrthoH, alpha, tintHex, px, py);
                                }
                                catch { }
                            }
                        }
                    }
                    if (pSpec != null)
                    {
                        data.Particles.Add(pSpec);
                        continue;
                    }
                }

                // 3) Text-Objekt
                var textProp = ReadStringProp(obj, "text", userProps);
                if (!string.IsNullOrWhiteSpace(textProp) && !textProp.StartsWith("models/", StringComparison.OrdinalIgnoreCase))
                {
                    data.Texts.Add(new SceneTextSpec
                    {
                        ParentId = parentId,
                        Text = textProp,
                        X = ox,
                        Y = oy,
                        FontSize = Math.Clamp(ReadNumberProp(obj, "pointsize", userProps, 40) * Math.Max(0.4, Math.Abs(sy)), 12, 240),
                        Color = tintHex ?? "#ffffff",
                        Alpha = Math.Clamp(alpha, 0, 1)
                    });
                    continue;
                }

                // 4) Bild- / Video- / Solid- / Effekt-Ebene
                var imageRef = ReadStringProp(obj, "image", userProps);
                if (string.IsNullOrWhiteSpace(imageRef)) continue;

                var resolved = ResolveModelToTexture(imageRef, vfs, extractTex);
                bool isSolid = resolved == null &&
                    (imageRef.Contains("fullscreen", StringComparison.OrdinalIgnoreCase) ||
                     imageRef.Contains("solidlayer", StringComparison.OrdinalIgnoreCase) ||
                     imageRef.Contains("util/quad", StringComparison.OrdinalIgnoreCase));
                if (resolved == null && !isSolid) continue;

                double defaultW = resolved?.Tex.Width ?? data.OrthoW;
                double defaultH = resolved?.Tex.Height ?? data.OrthoH;
                var (sizeW, sizeH) = ReadVec2Prop(obj, "size", userProps, defaultW, defaultH);
                if (sizeW <= 0) sizeW = defaultW;
                if (sizeH <= 0) sizeH = defaultH;

                var effects = ParseLayerEffects(obj, vfs, userProps, extractTex);
                bool hasPuppet = obj.TryGetProperty("animationlayers", out var animLayers) &&
                                 animLayers.ValueKind == JsonValueKind.Array && animLayers.GetArrayLength() > 0;
                if (hasPuppet && effects.Count == 0)
                {
                    // Sanfte organische Wind-/Atembewegung als Fallback für Puppet-Warp-Ebenen (.mdl)
                    effects.Add(new SceneEffectSpec { Kind = "foliagesway", Speed = 1.25, Strength = 0.045, Scale = 1.8, Power = 1.2 });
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
                    HasPuppetMdl = hasPuppet,
                    Src = resolved != null ? "assets/" + resolved.Tex.FileName : "",
                    AtlasFiles = resolved?.Tex.AtlasFiles?.Select(f => "assets/" + f).ToList(),
                    AtlasWidth = resolved?.Tex.AtlasWidth ?? 0,
                    AtlasHeight = resolved?.Tex.AtlasHeight ?? 0,
                    IsVideo = resolved?.Tex.IsVideo ?? false,
                    IsSolid = isSolid,
                    FullCover = fullCover,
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
                    Frames = resolved?.Tex.Frames,
                    OriginAnim = originAnim,
                    ScaleAnim = scaleAnim,
                    AngleAnim = angleAnim,
                    AlphaAnim = alphaAnim
                });
            }
        }
        catch (Exception ex)
        {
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

    // ---------- Effect Parser (Uniforms + Masken + Flowmaps!) ----------
    static List<SceneEffectSpec> ParseLayerEffects(
        JsonElement obj,
        SceneVfs vfs,
        Dictionary<string, JsonElement> userProps,
        Func<string?, bool, DecodedTex?> extractTex)
    {
        var list = new List<SceneEffectSpec>();
        if (!obj.TryGetProperty("effects", out var effArr) || effArr.ValueKind != JsonValueKind.Array)
            return list;

        foreach (var ef in effArr.EnumerateArray())
        {
            if (ef.ValueKind != JsonValueKind.Object) continue;
            if (!ReadBoolProp(ef, "visible", userProps, true)) continue;

            var file = (ReadStringProp(ef, "file", userProps) ?? "").ToLowerInvariant();
            var name = (ReadStringProp(ef, "name", userProps) ?? "").ToLowerInvariant();
            var combined = file + " " + name;

            string kind = ClassifyEffectKind(combined);
            if (string.IsNullOrEmpty(kind)) continue;

            var spec = new SceneEffectSpec { Kind = kind };

            // Default-Werte nach Effekttyp
            switch (kind)
            {
                case "waterwaves": spec.Speed = 3.0; spec.Scale = 20.0; spec.Strength = 0.04; break;
                case "waterripple": spec.Speed = 2.0; spec.Scale = 12.0; spec.Strength = 0.03; break;
                case "waterflow": spec.Speed = 0.35; spec.Strength = 0.08; break;
                case "shake": spec.Speed = 2.5; spec.Strength = 0.06; spec.Scale = 3.0; break;
                case "foliagesway": spec.Speed = 1.6; spec.Strength = 0.05; spec.Scale = 3.0; break;
                case "scroll": spec.SpeedX = 0.06; spec.SpeedY = 0.0; break;
                case "pulse": spec.Speed = 2.0; spec.Amount = 0.4; spec.Min = 0.5; spec.Max = 1.0; break;
                case "glow": spec.Speed = 1.5; spec.Strength = 0.45; break;
                case "godrays": spec.Speed = 1.0; spec.Strength = 0.45; break;
                case "fire": spec.Speed = 2.5; spec.Strength = 0.45; break;
                case "clouds": spec.Speed = 0.6; spec.Strength = 0.35; break;
                case "spin": spec.Speed = 0.5; break;
                case "hueshift": spec.Speed = 0.25; spec.Strength = 1.0; break;
                case "chromatic": spec.Strength = 0.008; break;
                case "glitch": spec.Speed = 3.0; spec.Strength = 0.25; break;
                case "vignette": spec.Strength = 0.45; break;
                case "blur": spec.Strength = 0.35; break;
                case "audio": spec.Strength = 0.35; break;
            }

            // Passes auslesen (constantshadervalues + Masken/Flowmaps in textures[])
            bool hasFlowCombo = false;
            var texturesFound = new List<(int Idx, string Ref)>();

            void AbsorbConstantValues(JsonElement cv)
            {
                if (cv.ValueKind != JsonValueKind.Object) return;
                foreach (var prop in cv.EnumerateObject())
                {
                    var k = prop.Name.ToLowerInvariant();
                    var strVal = ResolvePropString(prop.Value, userProps);
                    bool hasNum = TryResolvePropNumber(prop.Value, userProps, out double numVal);

                    if (k is "speed" or "animationspeed" or "pulsespeed" or "scrollspeed" or "timescale" or "rate")
                    {
                        if (hasNum) spec.Speed = numVal;
                    }
                    else if (k is "speedx" or "scrollspeedx" or "u_scrollx" or "xspeed")
                    {
                        if (hasNum) spec.SpeedX = numVal;
                    }
                    else if (k is "speedy" or "scrollspeedy" or "u_scrolly" or "yspeed")
                    {
                        if (hasNum) spec.SpeedY = numVal;
                    }
                    else if (k is "strength" or "power" or "intensity" or "amplitude" or "magnitude" or "distortion" or "u_strength" or "u_amount")
                    {
                        if (hasNum)
                        {
                            if (k == "power" && kind == "foliagesway") spec.Power = Math.Clamp(numVal, 0.3, 6.0);
                            else spec.Strength = numVal;
                        }
                    }
                    else if (k is "friction" or "u_friction")
                    {
                        if (hasNum) spec.Friction = Math.Clamp(numVal, 0, 2);
                    }
                    else if (k is "amount" or "pulseamount" or "multiply" or "opacity" or "alpha")
                    {
                        if (hasNum) spec.Amount = numVal;
                    }
                    else if (k is "scale" or "frequency" or "noise" or "noisescale" or "u_scale" or "ratio")
                    {
                        if (hasNum) spec.Scale = numVal;
                    }
                    else if (k is "phase" or "timeoffset" or "offset" or "u_phase")
                    {
                        if (hasNum) spec.Phase = numVal;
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
                                if (kind == "scroll") { spec.SpeedX = vx; spec.SpeedY = vy; }
                                else { spec.DirX = vx; spec.DirY = vy; }
                            }
                            else if (hasNum)
                            {
                                double rad = numVal;
                                spec.DirX = Math.Cos(rad);
                                spec.DirY = Math.Sin(rad);
                            }
                        }
                        else if (hasNum)
                        {
                            spec.DirX = Math.Cos(numVal);
                            spec.DirY = Math.Sin(numVal);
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
                    else if (k is "color" or "tint" or "glowcolor" or "raycolor" or "u_color")
                    {
                        if (TryParseColorVec(strVal, out var hex)) spec.Color = hex;
                    }
                }
            }

            if (ef.TryGetProperty("constantshadervalues", out var topCv))
                AbsorbConstantValues(topCv);

            if (ef.TryGetProperty("passes", out var passes) && passes.ValueKind == JsonValueKind.Array)
            {
                foreach (var pass in passes.EnumerateArray())
                {
                    if (pass.ValueKind != JsonValueKind.Object) continue;
                    if (pass.TryGetProperty("constantshadervalues", out var cv))
                        AbsorbConstantValues(cv);

                    if (pass.TryGetProperty("combos", out var combos) && combos.ValueKind == JsonValueKind.Object)
                    {
                        foreach (var c in combos.EnumerateObject())
                        {
                            if (c.Name.Contains("FLOW", StringComparison.OrdinalIgnoreCase) &&
                                TryResolvePropNumber(c.Value, userProps, out var fv) && fv > 0)
                                hasFlowCombo = true;
                        }
                    }

                    if (pass.TryGetProperty("textures", out var texArr) && texArr.ValueKind == JsonValueKind.Array)
                    {
                        int ti = 0;
                        foreach (var tEl in texArr.EnumerateArray())
                        {
                            var tRef = ResolvePropString(tEl, userProps);
                            if (ti >= 1 && !string.IsNullOrWhiteSpace(tRef) && !tRef.StartsWith("_rt_", StringComparison.OrdinalIgnoreCase))
                                texturesFound.Add((ti, tRef));
                            ti++;
                        }
                    }
                }
            }

            // Masken- & Flowmap-Texturen aus den Effekt-Passes extrahieren!
            foreach (var (ti, tRef) in texturesFound)
            {
                bool looksFlow = hasFlowCombo ||
                                 kind == "waterflow" ||
                                 tRef.Contains("flow", StringComparison.OrdinalIgnoreCase) ||
                                 (kind == "shake" && ti == 2);
                if (looksFlow && spec.FlowSrc == null)
                {
                    var dec = extractTex(tRef, true);
                    if (dec != null) spec.FlowSrc = "assets/" + dec.FileName;
                }
                else if (spec.MaskSrc == null)
                {
                    var dec = extractTex(tRef, false);
                    if (dec != null) spec.MaskSrc = "assets/" + dec.FileName;
                }
            }

            list.Add(spec);
        }
        return list;
    }

    static string ClassifyEffectKind(string combined)
    {
        if (combined.Contains("waterflow") || combined.Contains("flowmap")) return "waterflow";
        if (combined.Contains("waterwaves") || combined.Contains("water_waves")) return "waterwaves";
        if (combined.Contains("waterripple") || combined.Contains("ripple")) return "waterripple";
        if (combined.Contains("foliagesway") || combined.Contains("sway")) return "foliagesway";
        if (combined.Contains("shake")) return "shake";
        if (combined.Contains("scroll") || combined.Contains("pan")) return "scroll";
        if (combined.Contains("pulse") || combined.Contains("blink") || combined.Contains("flicker") || combined.Contains("opacity")) return "pulse";
        if (combined.Contains("godray") || combined.Contains("lightshaft") || combined.Contains("sunbeam")) return "godrays";
        if (combined.Contains("fire") || combined.Contains("flame") || combined.Contains("nitro")) return "fire";
        if (combined.Contains("cloud") || combined.Contains("fog") || combined.Contains("mist") || combined.Contains("smoke")) return "clouds";
        if (combined.Contains("glow") || combined.Contains("bloom") || combined.Contains("shine") || combined.Contains("aura")) return "glow";
        if (combined.Contains("spin") || combined.Contains("rotate")) return "spin";
        if (combined.Contains("hueshift") || combined.Contains("rainbow") || combined.Contains("colorcycle")) return "hueshift";
        if (combined.Contains("tint") || combined.Contains("colorize")) return "tint";
        if (combined.Contains("chromatic") || combined.Contains("aberration")) return "chromatic";
        if (combined.Contains("glitch") || combined.Contains("vhs") || combined.Contains("scanline")) return "glitch";
        if (combined.Contains("vignette")) return "vignette";
        if (combined.Contains("blur")) return "blur";
        if (combined.Contains("audio") || combined.Contains("visualizer") || combined.Contains("spectrum")) return "audio";
        if (combined.Contains("reflection") || combined.Contains("refraction") || combined.Contains("wave") || combined.Contains("distort")) return "waterwaves";
        return "";
    }

    sealed record ResolvedModel(DecodedTex Tex, string Blend);

    static ResolvedModel? ResolveModelToTexture(string modelOrMatRef, SceneVfs vfs, Func<string?, bool, DecodedTex?> extractTex)
    {
        string blend = "normal";
        string? materialRef = null;
        string? texRef = null;

        var modelBytes = vfs.TryReadAny(BuildAssetPathCandidates(modelOrMatRef, "models", [".json"]));
        if (modelBytes != null)
        {
            try
            {
                using var doc = JsonDocument.Parse(modelBytes, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
                materialRef = ReadRawStringProp(doc.RootElement, "material");
            }
            catch { }
        }
        materialRef ??= modelOrMatRef;

        var matBytes = vfs.TryReadAny(BuildAssetPathCandidates(materialRef, "materials", [".json"]));
        if (matBytes != null)
        {
            try
            {
                using var doc = JsonDocument.Parse(matBytes, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
                if (doc.RootElement.TryGetProperty("passes", out var passes) && passes.ValueKind == JsonValueKind.Array && passes.GetArrayLength() > 0)
                {
                    var pass = passes[0];
                    var b = (ReadRawStringProp(pass, "blending") ?? "normal").ToLowerInvariant();
                    blend = b switch
                    {
                        "additive" => "lighter",
                        "screen" => "screen",
                        "multiply" => "multiply",
                        "opaque" => "opaque",
                        _ => "normal"
                    };
                    if (pass.TryGetProperty("textures", out var texArr) && texArr.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var t in texArr.EnumerateArray())
                        {
                            if (t.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(t.GetString()))
                            {
                                texRef = t.GetString();
                                break;
                            }
                        }
                    }
                }
            }
            catch { }
        }

        var dec = extractTex(texRef, false) ?? extractTex(materialRef, false) ?? extractTex(modelOrMatRef, false);
        return dec != null ? new ResolvedModel(dec, blend) : null;
    }

    // ---------- Full Particle System Parser ----------
    static SceneParticleSpec? ParseParticleJson(
        JsonElement root,
        JsonElement sceneObj,
        SceneVfs vfs,
        Dictionary<string, JsonElement> userProps,
        Func<string?, bool, DecodedTex?> extractTex,
        int? parentId,
        int zOrder,
        double ox, double oy, double sx, double sy, double rz,
        double orthoW, double orthoH, double alpha, string? tint,
        double px, double py)
    {
        try
        {
            string? matRef = ReadRawStringProp(root, "material");
            ResolvedModel? rm = !string.IsNullOrWhiteSpace(matRef) ? ResolveModelToTexture(matRef, vfs, extractTex) : null;

            string animMode = (ReadRawStringProp(root, "animationmode") ?? "sequence").ToLowerInvariant();
            var spec = new SceneParticleSpec
            {
                ZOrder = zOrder,
                ParentId = parentId,
                Src = rm != null ? "assets/" + rm.Tex.FileName : null,
                AtlasFiles = rm?.Tex.AtlasFiles?.Select(f => "assets/" + f).ToList(),
                AtlasWidth = rm?.Tex.AtlasWidth ?? 0,
                AtlasHeight = rm?.Tex.AtlasHeight ?? 0,
                Frames = rm?.Tex.Frames,
                AnimationMode = animMode,
                SequenceMult = ReadNumberProp(root, "sequencemultiplier", userProps, 1.0),
                X = ox,
                Y = oy,
                ScaleX = sx,
                ScaleY = sy,
                AngleRad = rz,
                EmitW = orthoW * 0.8,
                EmitH = orthoH * 0.4,
                Count = (int)Math.Clamp(ReadNumberProp(root, "maxcount", userProps, 48), 8, 220),
                LayerAlpha = Math.Clamp(alpha, 0, 1),
                Blend = rm?.Blend ?? "normal",
                ColorMin = tint ?? "#ffffff",
                ColorMax = tint ?? "#ffffff",
                ParallaxX = px,
                ParallaxY = py
            };

            // Emitter-Bereich & Rate
            if (root.TryGetProperty("emitter", out var emitters) && emitters.ValueKind == JsonValueKind.Array)
            {
                foreach (var em in emitters.EnumerateArray())
                {
                    if (em.ValueKind != JsonValueKind.Object) continue;
                    var en = (ReadRawStringProp(em, "name") ?? "").ToLowerInvariant();
                    spec.Rate = Math.Clamp(ReadNumberProp(em, "rate", userProps, spec.Rate), 0.5, 160);
                    var (eox, eoy, _) = ReadVec3Prop(em, "origin", userProps, 0, 0, 0);
                    spec.EmitOriginX = eox * sx;
                    spec.EmitOriginY = eoy * sy;
                    var (dirX, dirY, _) = ReadVec3Prop(em, "directions", userProps, 1, 1, 0);
                    double dirScaleX = Math.Abs(dirX) > 0.001 ? Math.Abs(dirX) : 1.0;
                    double dirScaleY = Math.Abs(dirY) > 0.001 ? Math.Abs(dirY) : 1.0;

                    if (en.Contains("sphere"))
                    {
                        spec.SphereEmitter = true;
                        var (dmx, dmy, _) = ReadVec3Prop(em, "distancemax", userProps, 250, 250, 0);
                        spec.EmitW = Math.Max(30, Math.Abs(dmx) * 2 * dirScaleX * Math.Abs(sx));
                        spec.EmitH = Math.Max(30, Math.Abs(dmy) * 2 * dirScaleY * Math.Abs(sy));
                    }
                    else if (en.Contains("box"))
                    {
                        var (dx, dy, _) = ReadVec3Prop(em, "distancemax", userProps, 400, 400, 0);
                        spec.EmitW = Math.Max(30, Math.Abs(dx) * 2 * dirScaleX * Math.Abs(sx));
                        spec.EmitH = Math.Max(30, Math.Abs(dy) * 2 * dirScaleY * Math.Abs(sy));
                    }
                    break;
                }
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
                        spec.LifeMin = Math.Clamp(ReadNumberProp(ini, "min", userProps, 1.5), 0.2, 30);
                        spec.LifeMax = Math.Clamp(ReadNumberProp(ini, "max", userProps, 6.0), spec.LifeMin, 45);
                    }
                    else if (name.Contains("sizerandom"))
                    {
                        spec.SizeMin = Math.Clamp(ReadNumberProp(ini, "min", userProps, 10), 2, 260);
                        spec.SizeMax = Math.Clamp(ReadNumberProp(ini, "max", userProps, 28), spec.SizeMin, 360);
                    }
                    else if (name.Contains("velocityrandom") && !name.Contains("angular"))
                    {
                        var (minX, minY, _) = ReadVec3Prop(ini, "min", userProps, 0, 0, 0);
                        var (maxX, maxY, _) = ReadVec3Prop(ini, "max", userProps, 0, 0, 0);
                        spec.VxMin = Math.Min(minX, maxX);
                        spec.VxMax = Math.Max(minX, maxX);
                        spec.VyMin = Math.Min(minY, maxY);
                        spec.VyMax = Math.Max(minY, maxY);
                        hasVel = true;
                    }
                    else if (name.Contains("turbulentvelocity"))
                    {
                        double spdMin = ReadNumberProp(ini, "speedmin", userProps, 20);
                        double spdMax = ReadNumberProp(ini, "speedmax", userProps, 80);
                        double avg = (spdMin + spdMax) * 0.5;
                        spec.VxMin = -avg; spec.VxMax = avg;
                        spec.VyMin = -avg; spec.VyMax = avg;
                        hasVel = true;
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
                        spec.AlphaMin = Math.Clamp(ReadNumberProp(ini, "min", userProps, 0.35), 0.05, 1.0);
                        spec.AlphaMax = Math.Clamp(ReadNumberProp(ini, "max", userProps, 0.9), spec.AlphaMin, 1.0);
                    }
                    else if (name.Contains("rotationrandom"))
                    {
                        var (_, _, r0) = ReadVec3Prop(ini, "min", userProps, 0, 0, 0);
                        var (_, _, r1) = ReadVec3Prop(ini, "max", userProps, 0, 0, 6.28);
                        spec.RotMin = r0;
                        spec.RotMax = r1;
                    }
                    else if (name.Contains("angularvelocity"))
                    {
                        var (_, _, w0) = ReadVec3Prop(ini, "min", userProps, 0, 0, -1.5);
                        var (_, _, w1) = ReadVec3Prop(ini, "max", userProps, 0, 0, 1.5);
                        spec.AngVelMin = w0;
                        spec.AngVelMax = w1;
                    }
                }
            }

            // Operators (Gravity, Drag, Fade, SizeChange, Turbulence, AngularMovement)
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
                        var (_, _, fz) = ReadVec3Prop(op, "force", userProps, 0, 0, 0);
                        if (Math.Abs(fz) > 0.01 && Math.Abs(spec.AngVelMin) < 0.01 && Math.Abs(spec.AngVelMax) < 0.01)
                        {
                            spec.AngVelMin = -Math.Abs(fz);
                            spec.AngVelMax = Math.Abs(fz);
                        }
                    }
                    else if (name.Contains("alphafade"))
                    {
                        spec.FadeIn = Math.Clamp(ReadNumberProp(op, "fadeintime", userProps, 0.15), 0, 0.9);
                        spec.FadeOut = Math.Clamp(ReadNumberProp(op, "fadeouttime", userProps, 0.75), 0.1, 1.0);
                    }
                    else if (name.Contains("sizechange"))
                    {
                        spec.SizeStart = Math.Clamp(ReadNumberProp(op, "startvalue", userProps, 1.0), 0.05, 5.0);
                        spec.SizeEnd = Math.Clamp(ReadNumberProp(op, "endvalue", userProps, 1.0), 0.05, 5.0);
                    }
                    else if (name.Contains("turbulence") || name.Contains("oscillate") || name.Contains("vortex"))
                    {
                        spec.TurbSpeed = Math.Clamp(ReadNumberProp(op, "speed", userProps, ReadNumberProp(op, "frequencymin", userProps, 1.5)), 0.1, 12);
                        spec.TurbScale = Math.Clamp(ReadNumberProp(op, "scale", userProps, ReadNumberProp(op, "scalemin", userProps, 35)), 2, 260);
                    }
                }
            }

            // Falls weder Velocity noch Gravity definiert waren, dezentes Abwärtstreiben statt Stillstand
            if (!hasVel && Math.Abs(spec.GravityX) < 0.1 && Math.Abs(spec.GravityY) < 0.1)
            {
                spec.VxMin = -12; spec.VxMax = 12;
                spec.VyMin = -35; spec.VyMax = -10;
            }

            // instanceoverride aus scene.json anwenden (Größe, Geschwindigkeit, Anzahl, Lebensdauer, Alpha, Farbe)
            if (sceneObj.TryGetProperty("instanceoverride", out var ov) && ov.ValueKind == JsonValueKind.Object)
            {
                double sizeMul = Math.Clamp(ReadNumberProp(ov, "size", userProps, 1.0), 0.05, 10.0);
                double countMul = Math.Clamp(ReadNumberProp(ov, "count", userProps, 1.0), 0.05, 10.0);
                double rateMul = Math.Clamp(ReadNumberProp(ov, "rate", userProps, 1.0), 0.05, 10.0);
                double speedMul = Math.Clamp(ReadNumberProp(ov, "speed", userProps, 1.0), 0.05, 10.0);
                double lifeMul = Math.Clamp(ReadNumberProp(ov, "lifetime", userProps, 1.0), 0.1, 10.0);
                double alphaMul = Math.Clamp(ReadNumberProp(ov, "alpha", userProps, 1.0), 0.0, 2.0);

                spec.SizeMin *= sizeMul;
                spec.SizeMax *= sizeMul;
                spec.Count = (int)Math.Clamp(Math.Round(spec.Count * countMul), 4, 240);
                spec.Rate *= rateMul;
                spec.SpeedMult = speedMul;
                spec.LifeMin *= lifeMul;
                spec.LifeMax *= lifeMul;
                spec.LayerAlpha = Math.Clamp(spec.LayerAlpha * alphaMul, 0, 1);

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

        const string template = """
<!DOCTYPE html>
<html lang="de">
<head>
<meta charset="utf-8"/>
<title>__TITLE__</title>
<style>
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
  if (window.wallpaperRegisterAudioListener) {
    window.wallpaperRegisterAudioListener(arr => {
      if (!arr || arr.length < 16) return;
      let b = 0, m = 0, hi = 0;
      for (let i = 0; i < 8; i++) b += (arr[i] || 0);
      for (let i = 8; i < 28; i++) m += (arr[i] || 0);
      for (let i = 28; i < 56; i++) hi += (arr[i] || 0);
      audioBass = audioBass * 0.72 + Math.min(1, b / 4) * 0.28;
      audioMid = audioMid * 0.72 + Math.min(1, m / 12) * 0.28;
      audioHigh = audioHigh * 0.72 + Math.min(1, hi / 16) * 0.28;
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
      a.loop = (g.tracks.length === 1 && g.mode !== 'single' && !(g.maxTime > 0));
      applyVol();
      state.started = true;
      if (!a.muted) a.play().catch(() => {});
    }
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
    } else {
      playCurrent();
    }
    return { state, applyVol, playCurrent };
  });

  function syncAllMediaAudio() {
    for (const sg of soundGroups) {
      sg.applyVol();
      if (!window.__feMuted && sg.state.el.paused && !sg.state.el.ended) {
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

  // ---- Keyframe-Timeline-Auswertung (c0/c1/c2 mit kubischer Hermite/Bezier-Kurve) ----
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
    const u = (frame - k0.f) / span;
    if (k0.fx === 0 && k0.fy === 0 && k1.bx === 0 && k1.by === 0) {
      return k0.v + (k1.v - k0.v) * u;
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

  // ---- Hierarchie-Knoten (Parent-Child-Transformationen) ----
  const nodeMap = new Map();
  for (const n of (scene.nodes || [])) nodeMap.set(n.id, n);
  const worldCache = new Map();

  function getWorldTransform(nodeId, tSec) {
    if (nodeId == null) return { x: 0, y: 0, sx: 1, sy: 1, ang: 0, alpha: 1, vis: true };
    const cached = worldCache.get(nodeId);
    if (cached) return cached;
    const n = nodeMap.get(nodeId);
    if (!n) return { x: 0, y: 0, sx: 1, sy: 1, ang: 0, alpha: 1, vis: true };

    const [lx, ly] = evalTrack(n.originAnim, tSec, n.x, n.y, 0);
    const [lsx, lsy] = evalTrack(n.scaleAnim, tSec, n.scaleX, n.scaleY, 1);
    const [, , lang] = evalTrack(n.angleAnim, tSec, 0, 0, n.angleRad);
    const [la] = evalTrack(n.alphaAnim, tSec, n.alpha, 1, 1);

    let res;
    if (n.parentId != null && nodeMap.has(n.parentId)) {
      const p = getWorldTransform(n.parentId, tSec);
      const ca = Math.cos(p.ang), sa = Math.sin(p.ang);
      const rx = lx * p.sx, ry = ly * p.sy;
      res = {
        x: p.x + rx * ca - ry * sa,
        y: p.y + rx * sa + ry * ca,
        sx: p.sx * lsx,
        sy: p.sy * lsy,
        ang: p.ang + lang,
        alpha: p.alpha * la,
        vis: p.vis && n.visible
      };
    } else {
      res = { x: lx, y: ly, sx: lsx, sy: lsy, ang: lang, alpha: la, vis: n.visible };
    }
    worldCache.set(nodeId, res);
    return res;
  }

  // ---- WebGL2 GPU Shader Engine ----
  const gl = glCanvas.getContext('webgl2', { alpha: true, premultipliedAlpha: false, antialias: true, powerPreference: 'high-performance' });
  let glProg = null, glUniforms = null, glQuadBuf = null, glUvBuf = null, whiteTex = null, neutralFlowTex = null;

  function createGlTex(imgOrCanvas, wrapRepeat) {
    if (!gl) return null;
    const tex = gl.createTexture();
    gl.bindTexture(gl.TEXTURE_2D, tex);
    const wrap = wrapRepeat ? gl.REPEAT : gl.CLAMP_TO_EDGE;
    gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_WRAP_S, wrap);
    gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_WRAP_T, wrap);
    gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_MIN_FILTER, gl.LINEAR);
    gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_MAG_FILTER, gl.LINEAR);
    if (imgOrCanvas) {
      gl.texImage2D(gl.TEXTURE_2D, 0, gl.RGBA, gl.RGBA, gl.UNSIGNED_BYTE, imgOrCanvas);
    } else {
      gl.texImage2D(gl.TEXTURE_2D, 0, gl.RGBA, 1, 1, 0, gl.RGBA, gl.UNSIGNED_BYTE, new Uint8Array([255, 255, 255, 255]));
    }
    return tex;
  }

  function initWebGL() {
    if (!gl) return false;
    const vsSrc = `#version 300 es
      in vec2 aPos;
      in vec2 aUv;
      uniform vec2 uRes;
      uniform vec2 uCenter;
      uniform vec2 uSize;
      uniform float uAngle;
      uniform float uFlipY;
      out vec2 vUv;
      out vec2 vLocal;
      void main() {
        vec2 p = aPos * uSize;
        float c = cos(uAngle), s = sin(uAngle);
        vec2 rp = vec2(p.x * c - p.y * s, p.x * s + p.y * c) + uCenter;
        vec2 clip = vec2((rp.x / uRes.x) * 2.0 - 1.0, 1.0 - (rp.y / uRes.y) * 2.0);
        if (uFlipY > 0.5) clip.y = -clip.y;
        gl_Position = vec4(clip, 0.0, 1.0);
        vUv = aUv;
        vLocal = aPos + 0.5;
      }
    `;
    const fsSrc = `#version 300 es
      precision highp float;
      in vec2 vUv;
      in vec2 vLocal;
      uniform sampler2D uTex;
      uniform sampler2D uMask;
      uniform sampler2D uFlow;
      uniform int uHasMask;
      uniform int uHasFlow;
      uniform int uIsSolid;
      uniform vec3 uTint;
      uniform float uAlpha;
      uniform float uTime;
      uniform float uAudio;
      uniform vec2 uUvMin;
      uniform vec2 uUvSize;
      // Effekt-Flags & Parameter (kombiniert pro Ebene)
      uniform vec4 uWaterWaves;  // x=strength, y=speed, z=scale, w=angle
      uniform vec4 uWaterRipple; // x=strength, y=speed, z=scale, w=active
      uniform vec4 uWaterFlow;   // x=strength, y=speed, z=phase, w=active
      uniform vec4 uShake;       // x=strength, y=speed, z=scale, w=phase
      uniform vec4 uSway;        // x=strength, y=speed, z=scale, w=power
      uniform vec4 uSwayDir;     // x=dirX, y=dirY, z=phase, w=friction
      uniform vec4 uScroll;      // x=speedX, y=speedY, z=active, w=0
      uniform vec4 uPulseGlow;   // x=pulseAmt, y=pulseSpd, z=glowStr, w=godrayStr
      uniform vec4 uColorFx;     // x=hueShift, y=chromatic, z=glitchStr, w=vignetteStr
      uniform vec4 uExtraFx;     // x=fireStr, y=cloudStr, z=blurStr, w=audioStr
      uniform vec3 uFxColor;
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

      vec3 hueRotate(vec3 col, float angle) {
        const vec3 k = vec3(0.57735, 0.57735, 0.57735);
        float cosA = cos(angle);
        return col * cosA + cross(k, col) * sin(angle) + k * dot(k, col) * (1.0 - cosA);
      }

      void main() {
        vec2 uv = vUv;
        vec4 maskSample = uHasMask > 0 ? texture(uMask, vLocal) : vec4(1.0);
        float mask = maskSample.r * maskSample.a;

        // 1) Scroll
        if (uScroll.z > 0.5) {
          vec2 delta = vec2(uScroll.x, uScroll.y) * uTime * mask;
          uv = uUvMin + fract((uv - uUvMin) / max(uUvSize, vec2(0.0001)) + delta) * uUvSize;
        }

        // 2) Shake (sanfte organische Bewegung für Haare/Kleidung/Äste/Blätter mit Flowmap & Maske)
        if (uShake.x > 0.0001) {
          float st = uTime * uShake.y + uShake.w;
          float mCurve = pow(clamp(mask, 0.0, 1.0), 1.15);
          vec2 dir = normalize(vec2(uSwayDir.x, uSwayDir.y) + vec2(0.0001));
          if (uHasFlow > 0) {
            vec2 fv = texture(uFlow, vLocal).rg * 2.0 - 1.0;
            if (length(fv) > 0.01) dir = fv;
          }
          float freq = clamp(uShake.z, 0.4, 4.5);
          float w1 = sin(st + vLocal.x * freq * 1.1 + vLocal.y * freq * 0.9);
          float w2 = sin(st * 1.618 + 1.4 + vLocal.y * freq * 1.3 - vLocal.x * freq * 0.7) * 0.45;
          float wave = (w1 + w2) / 1.45;
          float perp = cos(st * 0.85 + vLocal.x * freq) * 0.35;
          vec2 perpDir = vec2(-dir.y, dir.x);
          uv += (dir * wave + perpDir * perp) * uShake.x * 0.12 * mCurve;
        }

        // 3) Foliage Sway (natürliches Biegen von Ästen & Laub – Stamm fix, Spitzen biegen weich im Wind)
        if (uSway.x > 0.0001) {
          float wt = uTime * uSway.y + uSwayDir.z;
          float mCurve = pow(clamp(mask, 0.0, 1.0), max(0.6, uSway.w));
          float freq = clamp(uSway.z, 0.4, 4.0);
          float gust = sin(wt + vLocal.x * freq * 0.9 + vLocal.y * freq * 0.5) * 0.62
                     + sin(wt * 1.618 + 1.3 + vLocal.y * freq * 1.1) * 0.26
                     + sin(wt * 0.53 + 2.7 + vLocal.x * freq * 0.4) * 0.18;
          float arc = cos(wt * 0.95 + vLocal.x * freq * 0.7) * 0.32;
          vec2 windDir = normalize(vec2(uSwayDir.x, uSwayDir.y) + vec2(0.0001));
          vec2 windPerp = vec2(-windDir.y, windDir.x);
          uv += (windDir * gust + windPerp * arc) * uSway.x * 0.15 * mCurve;
        }

        // 4) Water Waves
        if (uWaterWaves.x > 0.0001) {
          float wt = uTime * uWaterWaves.y;
          float sc = max(1.0, uWaterWaves.z);
          float w1 = sin(vLocal.y * sc + wt) + cos(vLocal.x * sc * 0.7 + wt * 0.8) * 0.5;
          float w2 = cos(vLocal.x * sc * 0.9 - wt * 1.15) + sin(vLocal.y * sc * 0.6 + wt * 0.7) * 0.5;
          uv += vec2(w1, w2) * uWaterWaves.x * 0.08 * mask;
        }

        // 5) Water Ripple
        if (uWaterRipple.w > 0.5) {
          float rt = uTime * uWaterRipple.y;
          float rsc = max(1.0, uWaterRipple.z);
          vec2 d = vLocal - 0.5;
          float dist = length(d) * rsc;
          float r1 = sin(dist * 3.0 - rt * 2.0);
          float r2 = cos(vLocal.x * rsc * 2.1 + rt * 1.3) * sin(vLocal.y * rsc * 2.1 - rt * 1.1);
          uv += (normalize(d + vec2(0.0001)) * r1 * 0.5 + vec2(r2, -r2) * 0.5) * uWaterRipple.x * 0.09 * mask;
        }

        // 6) Glitch / VHS
        if (uColorFx.z > 0.0001) {
          float gt = floor(uTime * 14.0);
          float band = hash21(vec2(floor(vLocal.y * 28.0), gt));
          if (band > 0.88) {
            uv.x += (band - 0.94) * uColorFx.z * 0.25 * mask;
          }
        }

        // 7) WaterFlow (echte Dual-Phase Flowmap-Advektion wie in Wallpaper Engine!)
        vec4 col;
        if (uIsSolid > 0) {
          col = vec4(1.0);
        } else if (uWaterFlow.w > 0.5 && uHasFlow > 0) {
          vec2 flow = (texture(uFlow, vLocal).rg * 2.0 - 1.0) * uWaterFlow.x * 0.45 * mask;
          float p0 = fract(uTime * uWaterFlow.y);
          float p1 = fract(uTime * uWaterFlow.y + 0.5);
          float blend = abs(2.0 * p0 - 1.0);
          vec4 c0 = texture(uTex, clamp(uv - flow * p0, vec2(0.001), vec2(0.999)));
          vec4 c1 = texture(uTex, clamp(uv - flow * p1, vec2(0.001), vec2(0.999)));
          col = mix(c0, c1, blend);
        } else if (uExtraFx.z > 0.001) {
          // 9-Tap Soft Blur
          float b = uExtraFx.z * 0.006 * mask;
          col = texture(uTex, uv) * 0.24
              + texture(uTex, uv + vec2( b,  0.0)) * 0.12
              + texture(uTex, uv + vec2(-b,  0.0)) * 0.12
              + texture(uTex, uv + vec2( 0.0,  b)) * 0.12
              + texture(uTex, uv + vec2( 0.0, -b)) * 0.12
              + texture(uTex, uv + vec2( b,  b)) * 0.07
              + texture(uTex, uv + vec2(-b,  b)) * 0.07
              + texture(uTex, uv + vec2( b, -b)) * 0.07
              + texture(uTex, uv + vec2(-b, -b)) * 0.07;
        } else {
          col = texture(uTex, uv);
        }

        // Chromatic Aberration
        if (uColorFx.y > 0.0001 && uIsSolid == 0) {
          float ca = uColorFx.y * mask * (1.0 + uAudio * 0.6);
          col.r = texture(uTex, uv + vec2(ca, 0.0)).r;
          col.b = texture(uTex, uv - vec2(ca, 0.0)).b;
        }

        // Tint & HueShift
        col.rgb *= uTint;
        if (abs(uColorFx.x) > 0.0001) {
          col.rgb = hueRotate(col.rgb, uTime * uColorFx.x * 3.14159 * mask);
        }

        // Pulse / Glow / GodRays / Fire / Clouds / Audio-Glow
        float alphaOut = col.a * uAlpha;
        if (uPulseGlow.x > 0.001) {
          float p = 0.5 + 0.5 * sin(uTime * uPulseGlow.y);
          float factor = mix(1.0 - uPulseGlow.x, 1.0 + uPulseGlow.x * 0.35, p);
          col.rgb *= mix(1.0, factor, mask);
          alphaOut *= mix(1.0, mix(1.0 - uPulseGlow.x * 0.6, 1.0, p), mask);
        }
        if (uPulseGlow.z > 0.001) {
          float g = (0.7 + 0.3 * sin(uTime * 2.2)) * uPulseGlow.z * mask;
          col.rgb += col.rgb * g * 0.65;
        }
        if (uPulseGlow.w > 0.001) {
          float ray = pow(max(0.0, sin((vLocal.x * 7.0 - vLocal.y * 2.2) + uTime * 0.65) * 0.5 + 0.5), 3.0);
          col.rgb += uFxColor * ray * uPulseGlow.w * 0.32 * mask;
        }
        if (uExtraFx.x > 0.001) {
          float fn = noise2(vec2(vLocal.x * 6.0, vLocal.y * 6.0 + uTime * 2.6));
          col.rgb += vec3(1.0, 0.45, 0.12) * fn * uExtraFx.x * 0.35 * mask;
        }
        if (uExtraFx.y > 0.001) {
          float cn = noise2(vec2(vLocal.x * 4.0 + uTime * 0.25, vLocal.y * 4.0));
          col.rgb = mix(col.rgb, col.rgb + uFxColor * 0.25, cn * uExtraFx.y * mask);
        }
        if (uExtraFx.w > 0.001) {
          col.rgb *= (1.0 + uAudio * uExtraFx.w * 0.85 * mask);
        }
        if (uColorFx.w > 0.001) {
          float vd = length(vLocal - 0.5) * 1.414;
          col.rgb *= 1.0 - smoothstep(0.45, 1.15, vd) * uColorFx.w;
        }

        outColor = vec4(col.rgb, clamp(alphaOut, 0.0, 1.0));
      }
    `;

    function compile(type, src) {
      const sh = gl.createShader(type);
      gl.shaderSource(sh, src);
      gl.compileShader(sh);
      if (!gl.getShaderParameter(sh, gl.COMPILE_STATUS)) return null;
      return sh;
    }
    const vs = compile(gl.VERTEX_SHADER, vsSrc);
    const fs = compile(gl.FRAGMENT_SHADER, fsSrc);
    if (!vs || !fs) return false;
    glProg = gl.createProgram();
    gl.attachShader(glProg, vs);
    gl.attachShader(glProg, fs);
    gl.linkProgram(glProg);
    if (!gl.getProgramParameter(glProg, gl.LINK_STATUS)) return false;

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
      'uRes','uCenter','uSize','uAngle','uFlipY','uTex','uMask','uFlow','uHasMask','uHasFlow','uIsSolid',
      'uTint','uAlpha','uTime','uAudio','uUvMin','uUvSize',
      'uWaterWaves','uWaterRipple','uWaterFlow','uShake','uSway','uSwayDir','uScroll','uPulseGlow','uColorFx','uExtraFx','uFxColor'
    ];
    glUniforms = {};
    for (const n of names) glUniforms[n] = gl.getUniformLocation(glProg, n);
    return true;
  }

  const useGl = initWebGL();

  // Ping-Pong FBOs für Multi-Pass-Effekte (jeder Effekt einer Ebene bekommt seine eigene Maske & Flowmap!)
  let fboPair = null;
  function ensureFbos(w, h) {
    if (!useGl) return null;
    const fw = Math.max(64, Math.min(1920, Math.round(w)));
    const fh = Math.max(64, Math.min(1080, Math.round(h)));
    if (fboPair && fboPair.w === fw && fboPair.h === fh) return fboPair;
    if (fboPair) {
      for (const s of fboPair.slots) { gl.deleteFramebuffer(s.fbo); gl.deleteTexture(s.tex); }
    }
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
    fboPair = { w: fw, h: fh, slots };
    return fboPair;
  }

  function loadTexObj(src, wrapRepeat) {
    const obj = { img: null, glTex: null, ready: false, wrapRepeat: !!wrapRepeat };
    if (!src) return obj;
    const img = new Image();
    img.onload = () => {
      obj.ready = true;
      if (useGl) obj.glTex = createGlTex(img, obj.wrapRepeat);
    };
    img.src = src;
    obj.img = img;
    return obj;
  }

  // ---- Ebenen laden (Bilder, Videos, Multi-Atlas-Spritesheets, individuelle Effekt-Masken & Flowmaps) ----
  const runtimeLayers = (scene.layers || []).map((l, idx) => {
    const effects = l.effects || [];
    const hasScroll = effects.some(e => e.kind === 'scroll');
    const hasShaderFx = effects.length > 0;
    const fxPasses = effects.map(ef => ({
      spec: ef,
      pack: packEffects([ef]),
      maskTex: ef.maskSrc ? loadTexObj(ef.maskSrc, false) : null,
      flowTex: ef.flowSrc ? loadTexObj(ef.flowSrc, false) : null
    }));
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
      fxPasses,
      ready: !!l.isSolid,
      frameIdx: 0,
      frameAcc: 0,
      seed: idx * 1.73,
      spinSpeed: fxPasses.reduce((a, p) => a + (p.pack.spinSpeed || 0), 0),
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
      if (l.fullCover && idx === 0 && !hasShaderFx && !l.originAnim && !l.scaleAnim && !l.angleAnim) {
        videoHost.appendChild(v);
        item.domVideo = v;
      } else {
        v.style.display = 'none';
        document.body.appendChild(v);
        item.video = v;
        if (useGl) item.videoGlTex = createGlTex(null, false);
      }
      v.play().catch(() => { v.muted = true; v.play().catch(() => {}); });
    } else if (!l.isSolid) {
      if (l.atlasFiles && l.atlasFiles.length > 1) {
        item.atlases = l.atlasFiles.map(src => loadTexObj(src, false));
        item.tex = item.atlases[0];
      } else if (l.src) {
        item.tex = loadTexObj(l.src, hasScroll);
      }
    }
    return item;
  });

  function packEffects(effects) {
    const p = {
      waterWaves: [0, 3, 20, 0],
      waterRipple: [0, 2, 12, 0],
      waterFlow: [0, 0.35, 0, 0],
      shake: [0, 2.5, 2.2, 0],
      sway: [0, 1.5, 2.0, 1.4],
      swayDir: [1.0, 0.25, 0, 0],
      scroll: [0, 0, 0, 0],
      pulseGlow: [0, 2, 0, 0],
      colorFx: [0, 0, 0, 0],
      extraFx: [0, 0, 0, 0],
      fxColor: [1, 1, 1],
      spinSpeed: 0,
      audioScale: 0
    };
    for (const e of effects) {
      if (e.color) p.fxColor = parseHexRgb(e.color);
      switch (e.kind) {
        case 'waterwaves':
          p.waterWaves = [Math.max(p.waterWaves[0], Math.abs(e.strength || 0.04)), e.speed || 3, e.scale || 20, Math.atan2(e.dirY || 1, e.dirX || 0)];
          break;
        case 'waterripple':
          p.waterRipple = [Math.max(p.waterRipple[0], Math.abs(e.strength || 0.03)), e.speed || 2, e.scale || 12, 1];
          break;
        case 'waterflow':
          p.waterFlow = [Math.max(p.waterFlow[0], Math.abs(e.strength || 0.08)), e.speed || 0.35, e.phase || 0, 1];
          break;
        case 'shake':
          p.shake = [Math.max(p.shake[0], Math.abs(e.strength || 0.06)), e.speed || 2.2, e.scale || 2.2, e.phase || 0];
          p.swayDir = [e.dirX ?? 1.0, e.dirY ?? 0.35, e.phase || 0, e.friction || 0];
          break;
        case 'foliagesway':
          p.sway = [Math.max(p.sway[0], Math.abs(e.strength || 0.06)), e.speed || 1.5, e.scale || 2.0, e.power || 1.4];
          p.swayDir = [e.dirX ?? 1.0, e.dirY ?? 0.25, e.phase || 0, e.friction || 0];
          break;
        case 'scroll':
          p.scroll = [e.speedX || (e.speed ? e.speed * 0.06 : 0.05), e.speedY || 0, 1, 0];
          break;
        case 'pulse':
          p.pulseGlow[0] = Math.max(p.pulseGlow[0], Math.min(0.9, Math.abs(e.amount || 0.4)));
          p.pulseGlow[1] = e.speed || 2.0;
          break;
        case 'glow':
          p.pulseGlow[2] = Math.max(p.pulseGlow[2], Math.abs(e.strength || 0.45));
          break;
        case 'godrays':
          p.pulseGlow[3] = Math.max(p.pulseGlow[3], Math.abs(e.strength || 0.45));
          break;
        case 'fire':
          p.extraFx[0] = Math.max(p.extraFx[0], Math.abs(e.strength || 0.45));
          break;
        case 'clouds':
          p.extraFx[1] = Math.max(p.extraFx[1], Math.abs(e.strength || 0.35));
          break;
        case 'blur':
          p.extraFx[2] = Math.max(p.extraFx[2], Math.abs(e.strength || 0.35));
          break;
        case 'audio':
          p.extraFx[3] = Math.max(p.extraFx[3], Math.abs(e.strength || 0.35));
          p.audioScale = Math.max(p.audioScale, 0.08);
          break;
        case 'hueshift':
          p.colorFx[0] = e.speed || 0.25;
          break;
        case 'chromatic':
          p.colorFx[1] = Math.max(p.colorFx[1], Math.abs(e.strength || 0.008));
          break;
        case 'glitch':
          p.colorFx[2] = Math.max(p.colorFx[2], Math.abs(e.strength || 0.25));
          break;
        case 'vignette':
          p.colorFx[3] = Math.max(p.colorFx[3], Math.abs(e.strength || 0.45));
          break;
        case 'spin':
          p.spinSpeed += (e.speed || 0.5);
          break;
      }
    }
    return p;
  }

  // ---- Vollwertige Partikel-Emitter ----
  function lerpColor(c0, c1, t) {
    return [c0[0] + (c1[0] - c0[0]) * t, c0[1] + (c1[1] - c0[1]) * t, c0[2] + (c1[2] - c0[2]) * t];
  }
  const emitters = (scene.particles || []).map((p, idx) => {
    let tex = null, atlases = null;
    if (p.atlasFiles && p.atlasFiles.length > 1) {
      atlases = p.atlasFiles.map(src => loadTexObj(src, false));
      tex = atlases[0];
    } else if (p.src) {
      tex = loadTexObj(p.src, false);
    }
    const c0 = parseHexRgb(p.colorMin), c1 = parseHexRgb(p.colorMax);
    const count = Math.min(p.count ?? 40, 220);
    const speedMul = p.speedMult ?? 1;
    const objScale = ((Math.abs(p.scaleX ?? 1) + Math.abs(p.scaleY ?? 1)) * 0.5) || 1;
    const angCos = Math.cos(p.angleRad ?? 0), angSin = Math.sin(p.angleRad ?? 0);
    const frameCount = p.frames ? p.frames.length : 0;

    function spawnDot(prewarm) {
      let sx, sy;
      if (p.sphereEmitter) {
        const a = Math.random() * Math.PI * 2;
        const r = Math.sqrt(Math.random());
        sx = (p.emitOriginX ?? 0) + Math.cos(a) * r * ((p.emitW ?? 400) * 0.5);
        sy = (p.emitOriginY ?? 0) + Math.sin(a) * r * ((p.emitH ?? 400) * 0.5);
      } else {
        sx = (p.emitOriginX ?? 0) + (Math.random() - 0.5) * (p.emitW ?? 800);
        sy = (p.emitOriginY ?? 0) + (Math.random() - 0.5) * (p.emitH ?? 400);
      }
      const lifeMin = p.lifeMin ?? 2;
      const lifeMax = Math.max(lifeMin + 0.1, p.lifeMax ?? 6);
      const life = lifeMin + Math.random() * (lifeMax - lifeMin);
      const age = prewarm ? Math.random() * life : 0;

      const vx0 = ((p.vxMin ?? 0) + Math.random() * ((p.vxMax ?? 0) - (p.vxMin ?? 0))) * speedMul;
      const vy0 = ((p.vyMin ?? 0) + Math.random() * ((p.vyMax ?? 0) - (p.vyMin ?? 0))) * speedMul;
      const vx = vx0 * angCos - vy0 * angSin;
      const vy = vx0 * angSin + vy0 * angCos;
      const gx = (p.gravityX ?? 0) * speedMul;
      const gy = (p.gravityY ?? 0) * speedMul;
      const drag = p.drag ?? 0;
      const effT = drag > 0.05 ? (1 - Math.exp(-drag * age)) / drag : age;
      const curVx = vx + gx * effT;
      const curVy = vy + gy * effT;

      const sizeMin = p.sizeMin ?? 10;
      const sizeMax = Math.max(sizeMin, p.sizeMax ?? 28);
      const alphaMin = p.alphaMin ?? 0.4;
      const alphaMax = Math.max(alphaMin, p.alphaMax ?? 0.9);
      const rotMin = p.rotMin ?? 0, rotMax = p.rotMax ?? 0;
      const angMin = p.angVelMin ?? 0, angMax = p.angVelMax ?? 0;

      return {
        x: sx + vx * effT + 0.5 * gx * effT * effT,
        y: sy + vy * effT + 0.5 * gy * effT * effT,
        vx: curVx,
        vy: curVy,
        life, age,
        sz: (sizeMin + Math.random() * (sizeMax - sizeMin)) * objScale,
        alpha: alphaMin + Math.random() * (alphaMax - alphaMin),
        rot: rotMin + Math.random() * (rotMax - rotMin),
        angVel: (angMin + Math.random() * (angMax - angMin)) * speedMul,
        col: lerpColor(c0, c1, Math.random()),
        framePick: frameCount > 1 ? Math.floor(Math.random() * frameCount) : 0,
        ph: Math.random() * Math.PI * 2
      };
    }
    const dots = Array.from({ length: count }, () => spawnDot(true));
    return { kind: 'particle', zOrder: p.zOrder ?? (10000 + idx), spec: p, tex, atlases, dots, spawnDot };
  });

  // Exakte Z-Reihenfolge aus scene.json (Partikel fallen z. B. ZWISCHEN Hintergrund & Vordergrund-Ästen!)
  const renderQueue = [...runtimeLayers, ...emitters].sort((a, b) => a.zOrder - b.zOrder);

  // Maus-Parallax
  let tx = 0, ty = 0, cx = 0, cy = 0;
  window.addEventListener('mousemove', e => {
    tx = (e.clientX / Math.max(1, cw) - 0.5) * 2;
    ty = (e.clientY / Math.max(1, ch) - 0.5) * 2;
  });

  function setGlBlend(mode) {
    gl.enable(gl.BLEND);
    if (mode === 'lighter') gl.blendFuncSeparate(gl.SRC_ALPHA, gl.ONE, gl.ONE, gl.ONE_MINUS_SRC_ALPHA);
    else if (mode === 'screen') gl.blendFuncSeparate(gl.ONE, gl.ONE_MINUS_SRC_COLOR, gl.ONE, gl.ONE_MINUS_SRC_ALPHA);
    else if (mode === 'multiply') gl.blendFuncSeparate(gl.DST_COLOR, gl.ONE_MINUS_SRC_ALPHA, gl.ONE, gl.ONE_MINUS_SRC_ALPHA);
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

  function drawGlQuad(tex, maskTex, flowTex, isSolid, centerX, centerY, drawW, drawH, angleRad, tint, alpha, blend, uvInfo, fxPack, t, resW, resH, flipY) {
    setGlBlend(blend);
    gl.useProgram(glProg);

    const aPos = gl.getAttribLocation(glProg, 'aPos');
    gl.bindBuffer(gl.ARRAY_BUFFER, glQuadBuf);
    gl.enableVertexAttribArray(aPos);
    gl.vertexAttribPointer(aPos, 2, gl.FLOAT, false, 0, 0);

    const aUv = gl.getAttribLocation(glProg, 'aUv');
    gl.bindBuffer(gl.ARRAY_BUFFER, glUvBuf);
    gl.bufferSubData(gl.ARRAY_BUFFER, 0, new Float32Array(uvInfo.arr));
    gl.enableVertexAttribArray(aUv);
    gl.vertexAttribPointer(aUv, 2, gl.FLOAT, false, 0, 0);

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

    gl.uniform1i(glUniforms.uIsSolid, isSolid ? 1 : 0);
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
      gl.uniform4fv(glUniforms.uColorFx, fxPack.colorFx);
      gl.uniform4fv(glUniforms.uExtraFx, fxPack.extraFx);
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
      gl.uniform4f(glUniforms.uColorFx, 0,0,0,0);
      gl.uniform4f(glUniforms.uExtraFx, 0,0,0,0);
      gl.uniform3f(glUniforms.uFxColor, 1,1,1);
    }

    gl.drawArrays(gl.TRIANGLE_STRIP, 0, 4);
  }

  function renderLayerGl(item, activeTex, uvInfo, screenX, screenY, drawW, drawH, rot, alpha, t) {
    const l = item.spec;
    const passes = item.fxPasses || [];
    if (passes.length === 0) {
      drawGlQuad(activeTex, null, null, l.isSolid, screenX, screenY, drawW, drawH, rot, item.tint, alpha, l.blend, uvInfo, null, t);
      return;
    }
    if (passes.length === 1) {
      const p0 = passes[0];
      drawGlQuad(activeTex, p0.maskTex, p0.flowTex, l.isSolid, screenX, screenY, drawW, drawH, rot, item.tint, alpha, l.blend, uvInfo, p0.pack, t);
      return;
    }

    // Multi-Pass Ping-Pong FBO: jeder Effekt läuft mit SEINER EIGENEN Maske & Flowmap!
    const fbos = ensureFbos(Math.abs(drawW) * dpr, Math.abs(drawH) * dpr);
    let curTex = activeTex;
    let curUv = uvInfo;
    let curSolid = l.isSolid;
    const unitUv = { arr: [0, 0, 1, 0, 0, 1, 1, 1], min: [0, 0], size: [1, 1] };

    for (let pi = 0; pi < passes.length - 1; pi++) {
      const pass = passes[pi];
      const dst = fbos.slots[pi % 2];
      gl.bindFramebuffer(gl.FRAMEBUFFER, dst.fbo);
      gl.viewport(0, 0, fbos.w, fbos.h);
      gl.clearColor(0, 0, 0, 0);
      gl.clear(gl.COLOR_BUFFER_BIT);
      drawGlQuad(curTex, pass.maskTex, pass.flowTex, curSolid, fbos.w * 0.5, fbos.h * 0.5, fbos.w, fbos.h, 0, [1, 1, 1], 1.0, 'opaque', curUv, pass.pack, t, fbos.w, fbos.h, true);
      curTex = dst.tex;
      curUv = unitUv;
      curSolid = false;
    }

    gl.bindFramebuffer(gl.FRAMEBUFFER, null);
    gl.viewport(0, 0, glCanvas.width, glCanvas.height);
    const last = passes[passes.length - 1];
    drawGlQuad(curTex, last.maskTex, last.flowTex, curSolid, screenX, screenY, drawW, drawH, rot, item.tint, alpha, l.blend, curUv, last.pack, t);
  }

  let lastTs = performance.now();
  function frame(ts) {
    const dt = Math.min(0.05, Math.max(0.001, (ts - lastTs) / 1000));
    lastTs = ts;
    const t = ts * 0.001;
    worldCache.clear();

    if (window.__feCursor) {
      tx = (window.__feCursor.nx - 0.5) * 2;
      ty = (window.__feCursor.ny - 0.5) * 2;
    }
    cx += (tx - cx) * 0.07;
    cy += (ty - cy) * 0.07;

    const ow = scene.orthoW || 1920, oh = scene.orthoH || 1080;
    const coverScale = Math.max(cw / ow, ch / oh) * (scene.parallax ? 1.04 : 1.0);
    const offX = (cw - ow * coverScale) * 0.5;
    const offY = (ch - oh * coverScale) * 0.5;
    const pAmt = scene.parallax ? (scene.parallaxAmount || 0.5) * 34 : 0;

    if (useGl) {
      gl.viewport(0, 0, glCanvas.width, glCanvas.height);
      gl.clearColor(0, 0, 0, 0);
      gl.clear(gl.COLOR_BUFFER_BIT);
    }
    uiCtx.setTransform(dpr, 0, 0, dpr, 0, 0);
    uiCtx.clearRect(0, 0, cw, ch);

    // 1) Alle Ebenen & Partikel in exakter Z-Reihenfolge aus scene.json
    for (const node of renderQueue) {
      if (node.kind === 'layer') {
        const item = node;
        const l = item.spec;
        if (item.domVideo) {
          if (scene.parallax) {
            const dx = (-cx * pAmt * (l.parallaxX ?? 0.5)).toFixed(1);
            const dy = (-cy * pAmt * (l.parallaxY ?? 0.5)).toFixed(1);
            item.domVideo.style.transform = `translate3d(${dx}px, ${dy}px, 0)`;
          }
          continue;
        }

        const wt = nodeMap.has(l.id) ? getWorldTransform(l.id, t) : { x: l.x, y: l.y, sx: l.scaleX, sy: l.scaleY, ang: l.angleRad, alpha: l.alpha, vis: true };
        if (!wt.vis || wt.alpha <= 0.005) continue;

        let activeTex = null;
        let activeImg = null;
        let uvInfo = { arr: [0, 0, 1, 0, 0, 1, 1, 1], min: [0, 0], size: [1, 1] };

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
            const texSlot = item.atlases ? item.atlases[Math.min(curFrame.imageId || 0, item.atlases.length - 1)] : item.tex;
            if (!texSlot || !texSlot.ready) continue;
            activeTex = texSlot.glTex;
            activeImg = texSlot.img;
            uvInfo = frameUvs(curFrame, l.atlasWidth || activeImg.naturalWidth, l.atlasHeight || activeImg.naturalHeight);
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
        let alignX = 0, alignY = 0;
        const al = l.alignment || 'center';
        if (al.includes('left')) alignX = drawW * 0.5;
        else if (al.includes('right')) alignX = -drawW * 0.5;
        if (al.includes('top')) alignY = drawH * 0.5;
        else if (al.includes('bottom')) alignY = -drawH * 0.5;
        const screenX = offX + wt.x * coverScale + dx + alignX;
        const screenY = offY + (oh - wt.y) * coverScale + dy + alignY;
        const rot = -wt.ang + (item.spinSpeed ? t * item.spinSpeed : 0);

        if (useGl) {
          renderLayerGl(item, activeTex, uvInfo, screenX, screenY, drawW, drawH, rot, wt.alpha, t);
        } else if (activeImg) {
          uiCtx.save();
          uiCtx.globalAlpha = Math.max(0, Math.min(1, wt.alpha));
          uiCtx.globalCompositeOperation = l.blend === 'lighter' ? 'lighter' : (l.blend === 'screen' ? 'screen' : (l.blend === 'multiply' ? 'multiply' : 'source-over'));
          uiCtx.translate(screenX, screenY);
          if (rot) uiCtx.rotate(rot);
          uiCtx.drawImage(activeImg, -drawW / 2, -drawH / 2, drawW, drawH);
          uiCtx.restore();
        }
      } else {
        // Partikel-Emitter in exakter Z-Reihenfolge
        const em = node;
        const p = em.spec;
        const pw = p.parentId != null ? getWorldTransform(p.parentId, t) : { x: p.x, y: p.y, sx: 1, sy: 1, ang: 0, alpha: 1, vis: true };
        if (!pw.vis) continue;
        const baseX = p.parentId != null ? pw.x + p.x : p.x;
        const baseY = p.parentId != null ? pw.y + p.y : p.y;
        const speedMul = p.speedMult ?? 1;
        const gx = (p.gravityX ?? 0) * speedMul;
        const gy = (p.gravityY ?? 0) * speedMul;

        for (let i = 0; i < em.dots.length; i++) {
          const d = em.dots[i];
          d.age += dt;
          if (d.age >= d.life) {
            em.dots[i] = em.spawnDot(false);
            continue;
          }
          const dragMul = (p.drag ?? 0) > 0 ? Math.max(0.1, 1 - p.drag * dt) : 1;
          d.vx = (d.vx + gx * dt) * dragMul;
          d.vy = (d.vy + gy * dt) * dragMul;
          if ((p.turbScale ?? 0) > 0) {
            d.vx += Math.sin(t * (p.turbSpeed ?? 1.5) + d.ph) * p.turbScale * dt;
            d.vy += Math.cos(t * (p.turbSpeed ?? 1.5) * 0.8 + d.ph) * p.turbScale * dt;
          }
          d.x += d.vx * dt;
          d.y += d.vy * dt;
          d.rot += d.angVel * dt;

          const u = d.age / d.life;
          let fade = 1;
          if ((p.fadeIn ?? 0) > 0 && u < p.fadeIn) fade = u / p.fadeIn;
          else if ((p.fadeOut ?? 1) < 1 && u > p.fadeOut) fade = Math.max(0, 1 - (u - p.fadeOut) / Math.max(0.01, 1 - p.fadeOut));

          const szScale = (p.sizeStart ?? 1) + ((p.sizeEnd ?? 1) - (p.sizeStart ?? 1)) * u;
          const sz = d.sz * szScale * coverScale;
          const sxPos = offX + (baseX + d.x) * coverScale - cx * pAmt * (p.parallaxX ?? 0.8);
          const syPos = offY + (oh - (baseY + d.y)) * coverScale - cy * pAmt * (p.parallaxY ?? 0.8);
          if (sxPos < -sz * 2 || sxPos > cw + sz * 2 || syPos < -sz * 2 || syPos > ch + sz * 2) continue;

          const a = Math.max(0, Math.min(1, d.alpha * fade * (p.layerAlpha ?? 1)));
          if (a <= 0.005) continue;

          let pTex = em.tex;
          let pUv = { arr: [0, 0, 1, 0, 0, 1, 1, 1], min: [0, 0], size: [1, 1] };
          if (p.frames && p.frames.length > 1) {
            const fi = p.animationMode === 'randomframe'
              ? d.framePick
              : (p.animationMode === 'once'
                ? Math.min(p.frames.length - 1, Math.floor(u * p.frames.length * (p.sequenceMult || 1)))
                : Math.floor(u * p.frames.length * (p.sequenceMult || 1)) % p.frames.length);
            const fr = p.frames[fi];
            pTex = em.atlases ? em.atlases[Math.min(fr.imageId || 0, em.atlases.length - 1)] : em.tex;
            if (pTex && pTex.ready) pUv = frameUvs(fr, p.atlasWidth || pTex.img.naturalWidth, p.atlasHeight || pTex.img.naturalHeight);
          }

          if (useGl && pTex && pTex.ready && pTex.glTex) {
            drawGlQuad(pTex.glTex, null, null, false, sxPos, syPos, sz, sz, -d.rot, d.col, a, p.blend, pUv, null, t);
          } else {
            uiCtx.save();
            uiCtx.globalAlpha = a;
            uiCtx.globalCompositeOperation = p.blend === 'screen' ? 'screen' : (p.blend === 'normal' ? 'source-over' : 'lighter');
            if (pTex && pTex.ready && pTex.img) {
              uiCtx.translate(sxPos, syPos);
              if (d.rot) uiCtx.rotate(-d.rot);
              uiCtx.drawImage(pTex.img, -sz / 2, -sz / 2, sz, sz);
            } else {
              uiCtx.beginPath();
              uiCtx.arc(sxPos, syPos, Math.max(1.2, sz * 0.28), 0, Math.PI * 2);
              uiCtx.fillStyle = `rgb(${Math.round(d.col[0]*255)},${Math.round(d.col[1]*255)},${Math.round(d.col[2]*255)})`;
              uiCtx.fill();
            }
            uiCtx.restore();
          }
        }
      }
    }

    // 3) Text-Ebenen
    for (const txt of (scene.texts || [])) {
      const pw = txt.parentId != null ? getWorldTransform(txt.parentId, t) : { x: 0, y: 0, alpha: 1, vis: true };
      if (!pw.vis) continue;
      uiCtx.save();
      uiCtx.globalAlpha = (txt.alpha ?? 1) * pw.alpha;
      uiCtx.fillStyle = txt.color || '#ffffff';
      uiCtx.font = `600 ${Math.round((txt.fontSize || 42) * coverScale)}px "Segoe UI", sans-serif`;
      uiCtx.textAlign = 'center';
      uiCtx.textBaseline = 'middle';
      uiCtx.fillText(txt.text, offX + (pw.x + txt.x) * coverScale, offY + (oh - (pw.y + txt.y)) * coverScale);
      uiCtx.restore();
    }

    requestAnimationFrame(frame);
  }
  requestAnimationFrame(frame);
})();
</script>
</body>
</html>
""";
        return template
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

            var candidateRoots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (steamLibraries != null)
            {
                foreach (var lib in steamLibraries)
                    candidateRoots.Add(Path.Combine(lib, "steamapps", "common", "wallpaper_engine", "assets"));
            }
            if (!string.IsNullOrWhiteSpace(sourceFolder))
            {
                try
                {
                    var cur = new DirectoryInfo(sourceFolder);
                    for (int i = 0; i < 6 && cur != null; i++, cur = cur.Parent)
                    {
                        candidateRoots.Add(Path.Combine(cur.FullName, "assets"));
                        candidateRoots.Add(Path.Combine(cur.FullName, "common", "wallpaper_engine", "assets"));
                        candidateRoots.Add(Path.Combine(cur.FullName, "steamapps", "common", "wallpaper_engine", "assets"));
                    }
                }
                catch { }
            }

            foreach (var assetsRoot in candidateRoots)
            {
                if (!Directory.Exists(assetsRoot)) continue;
                try
                {
                    foreach (var pkg in Directory.EnumerateFiles(assetsRoot, "*.pkg", SearchOption.AllDirectories))
                    {
                        foreach (var e in ReadPkgEntries(pkg))
                            map.TryAdd(NormalizeVfsKey(e.Name), (null, pkg, e.Offset, e.Length));
                    }
                }
                catch { }

                foreach (var sub in new[] { "materials", "particles", "effects", "models" })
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

            // 1) Alle .pkg / .mpkg Archive im Projektordner
            var pkgs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (!string.IsNullOrWhiteSpace(pkgRelative))
            {
                var cand = Path.Combine(sourceFolder, pkgRelative.Replace('/', '\\').TrimStart('\\'));
                if (File.Exists(cand) && (cand.EndsWith(".pkg", StringComparison.OrdinalIgnoreCase) || cand.EndsWith(".mpkg", StringComparison.OrdinalIgnoreCase)))
                    pkgs.Add(cand);
            }
            try
            {
                foreach (var f in Directory.EnumerateFiles(sourceFolder, "*.pkg", SearchOption.AllDirectories)) pkgs.Add(f);
                foreach (var f in Directory.EnumerateFiles(sourceFolder, "*.mpkg", SearchOption.AllDirectories)) pkgs.Add(f);
            }
            catch { }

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
            try
            {
                foreach (var f in Directory.EnumerateFiles(sourceFolder, "*", SearchOption.AllDirectories))
                {
                    var ext = Path.GetExtension(f).ToLowerInvariant();
                    if (ext is ".pkg" or ".mpkg") continue;
                    var rel = NormalizeVfsKey(Path.GetRelativePath(sourceFolder, f));
                    var captured = f;
                    vfs._projectMap[rel] = () =>
                    {
                        try { return File.ReadAllBytes(captured); } catch { return null; }
                    };
                }
            }
            catch { }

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
        list.Add(norm);
        if (!norm.StartsWith(defaultDir + "/", StringComparison.OrdinalIgnoreCase))
            list.Add(defaultDir + "/" + norm);

        // Nur als "hat bereits Erweiterung" werten, wenn es wirklich eine bekannte Asset-Endung ist!
        // (Fixiert Dateinamen mit Punkten wie "bg_1.2" oder "scene.v2"!)
        var currentExt = Path.GetExtension(norm);
        bool hasKnownExt = !string.IsNullOrEmpty(currentExt) && KnownAssetExts.Contains(currentExt);
        if (!hasKnownExt)
        {
            foreach (var ext in exts)
            {
                list.Add(norm + ext);
                if (!norm.StartsWith(defaultDir + "/", StringComparison.OrdinalIgnoreCase))
                    list.Add(defaultDir + "/" + norm + ext);
            }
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

        var raw = new List<(string Name, int Offset, int Length)>(count);
        for (int i = 0; i < count; i++)
        {
            if (fs.Position + 12 > fs.Length) break;
            int nameLen = br.ReadInt32();
            if (nameLen <= 0 || nameLen > 2048 || fs.Position + nameLen + 8 > fs.Length) break;
            var name = Encoding.UTF8.GetString(br.ReadBytes(nameLen));
            int offset = br.ReadInt32();
            int length = br.ReadInt32();
            raw.Add((name, offset, length));
        }

        long dataStart = fs.Position;
        foreach (var (name, offset, length) in raw)
        {
            if (offset >= 0 && length > 0 && dataStart + offset + length <= fs.Length)
                entries.Add(new PkgEntry(name, dataStart + offset, length));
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
    static DecodedTex? TryDecodeTex(byte[] data, string outDir, string stem, bool isFlowMap = false)
    {
        try
        {
            using var ms = new MemoryStream(data);
            using var br = new BinaryReader(ms, Encoding.ASCII);

            var magic1 = ReadNullTermString(br, 16);
            if (!magic1.StartsWith("TEXV", StringComparison.Ordinal)) return null;
            var magic2 = ReadNullTermString(br, 16);
            if (!magic2.StartsWith("TEXI", StringComparison.Ordinal)) return null;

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
            if ((flags & 4) != 0 && ms.Position + 12 < ms.Length)
                frames = TryReadTexs(br, ms, out gifW, out gifH);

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
                    hasSprites ? 0 : imgWidth, hasSprites ? 0 : imgHeight, isFlowMap, outDir, pageStem, out int savedW, out int savedH);
                if (saved == null) continue;
                if (i == 0 && savedW > 0 && savedH > 0) { atlasW = savedW; atlasH = savedH; }
                atlasFiles.Add(saved);
            }

            if (atlasFiles.Count == 0) return null;
            int finalW = hasSprites ? (outW > 0 ? outW : atlasW) : (imgWidth > 0 && imgWidth <= atlasW ? imgWidth : atlasW);
            int finalH = hasSprites ? (outH > 0 ? outH : atlasH) : (imgHeight > 0 && imgHeight <= atlasH ? imgHeight : atlasH);

            return new DecodedTex(atlasFiles[0], finalW, finalH, atlasW, atlasH, IsVideo: false, frames, atlasFiles.Count > 1 ? atlasFiles : null);
        }
        catch
        {
            return null;
        }
    }

    static string? SaveDecodedMipPayload(
        byte[] payload, int format, int freeImgFmt, int mipW, int mipH, int cropW, int cropH,
        bool isFlowMap, string outDir, string stem, out int savedW, out int savedH)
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
            if (TryReadImageDimensions(full, out int iw, out int ih) && iw > 0 && ih > 0) { savedW = iw; savedH = ih; }
            return fn;
        }

        if (IsDds(payload))
        {
            var dds = TryDecodeDds(payload, outDir, stem, null);
            if (dds != null) { savedW = dds.AtlasWidth; savedH = dds.AtlasHeight; return dds.FileName; }
        }
        if (freeImgFmt == 17)
        {
            var tga = TryDecodeTga(payload, outDir, stem, null);
            if (tga != null) { savedW = tga.AtlasWidth; savedH = tga.AtlasHeight; return tga.FileName; }
        }

        if (mipW <= 0 || mipH <= 0 || mipW > 8192 || mipH > 8192) return null;
        byte[]? rgba = format switch
        {
            0 when payload.Length >= mipW * mipH * 4 => payload,
            4 => DecodeDxt5(payload, mipW, mipH),
            6 => DecodeDxt3(payload, mipW, mipH),
            7 => DecodeDxt1(payload, mipW, mipH),
            8 => DecodeRg88(payload, mipW, mipH, isFlowMap),
            9 => DecodeR8(payload, mipW, mipH),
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

    static DecodedTex? TryDecodeDds(byte[] dds, string outDir, string stem, List<TexSpriteFrame>? frames)
    {
        try
        {
            int h = BitConverter.ToInt32(dds, 12);
            int w = BitConverter.ToInt32(dds, 16);
            if (w <= 0 || h <= 0 || w > 8192 || h > 8192) return null;
            string fourCc = Encoding.ASCII.GetString(dds, 84, 4);
            var body = new byte[dds.Length - 128];
            Buffer.BlockCopy(dds, 128, body, 0, body.Length);
            byte[]? rgba = fourCc switch
            {
                "DXT1" => DecodeDxt1(body, w, h),
                "DXT3" => DecodeDxt3(body, w, h),
                "DXT5" => DecodeDxt5(body, w, h),
                _ when body.Length >= w * h * 4 => body,
                _ => null
            };
            if (rgba == null) return null;
            var name = stem + ".png";
            SaveRgbaAsPng(rgba, w, h, w, h, Path.Combine(outDir, name));
            return new DecodedTex(name, w, h, w, h, IsVideo: false, frames, null);
        }
        catch { return null; }
    }

    static DecodedTex? TryDecodeTga(byte[] tga, string outDir, string stem, List<TexSpriteFrame>? frames)
    {
        try
        {
            if (tga.Length < 18) return null;
            int idLen = tga[0];
            int imgType = tga[2];
            if (imgType != 2 && imgType != 10) return null;
            int w = BitConverter.ToUInt16(tga, 12);
            int h = BitConverter.ToUInt16(tga, 14);
            int bpp = tga[16];
            bool topOrigin = (tga[17] & 0x20) != 0;
            if (w <= 0 || h <= 0 || w > 8192 || h > 8192 || (bpp != 24 && bpp != 32)) return null;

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

            if (imgType == 2)
            {
                for (; pxIdx < totalPx && src + bytesPerPx <= tga.Length; pxIdx++, src += bytesPerPx)
                    WritePixel(pxIdx, tga[src], tga[src + 1], tga[src + 2], bytesPerPx == 4 ? tga[src + 3] : (byte)255);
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
                        byte b = tga[src], g = tga[src + 1], r = tga[src + 2], a = bytesPerPx == 4 ? tga[src + 3] : (byte)255;
                        src += bytesPerPx;
                        for (int k = 0; k < count && pxIdx < totalPx; k++, pxIdx++) WritePixel(pxIdx, b, g, r, a);
                    }
                    else
                    {
                        for (int k = 0; k < count && pxIdx < totalPx && src + bytesPerPx <= tga.Length; k++, pxIdx++, src += bytesPerPx)
                            WritePixel(pxIdx, tga[src], tga[src + 1], tga[src + 2], bytesPerPx == 4 ? tga[src + 3] : (byte)255);
                    }
                }
            }

            var name = stem + ".png";
            SaveRgbaAsPng(rgba, w, h, w, h, Path.Combine(outDir, name));
            return new DecodedTex(name, w, h, w, h, IsVideo: false, frames, null);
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

    static byte[] DecodeRg88(byte[] src, int w, int h, bool isFlowMap)
    {
        var rgba = new byte[w * h * 4];
        int pxCount = Math.Min(w * h, src.Length / 2);
        for (int i = 0; i < pxCount; i++)
        {
            byte c0 = src[i * 2];
            byte c1 = src[i * 2 + 1];
            int d = i * 4;
            if (isFlowMap)
            {
                rgba[d] = c0; rgba[d + 1] = c1; rgba[d + 2] = 128; rgba[d + 3] = 255;
            }
            else
            {
                rgba[d] = c0; rgba[d + 1] = c0; rgba[d + 2] = c0; rgba[d + 3] = c1;
            }
        }
        return rgba;
    }

    static byte[] DecodeR8(byte[] src, int w, int h)
    {
        var rgba = new byte[w * h * 4];
        int pxCount = Math.Min(w * h, src.Length);
        for (int i = 0; i < pxCount; i++)
        {
            byte v = src[i];
            int d = i * 4;
            rgba[d] = v; rgba[d + 1] = v; rgba[d + 2] = v; rgba[d + 3] = 255;
        }
        return rgba;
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
                            var condStr = cond.GetString() ?? "";
                            var actualStr = hit.ValueKind == JsonValueKind.String ? hit.GetString() : hit.ToString();
                            bool matched = string.Equals(actualStr, condStr, StringComparison.OrdinalIgnoreCase);
                            using var tmp = JsonDocument.Parse(matched ? "true" : "false");
                            return tmp.RootElement.Clone();
                        }
                        return hit;
                    }
                }
            }
            if (el.TryGetProperty("value", out var v))
                return v;
        }
        return el;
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
        foreach (var file in Directory.EnumerateFiles(sourceDir, "*", SearchOption.AllDirectories))
        {
            ct.ThrowIfCancellationRequested();
            var rel = Path.GetRelativePath(sourceDir, file);
            var dest = Path.Combine(targetDir, rel);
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
