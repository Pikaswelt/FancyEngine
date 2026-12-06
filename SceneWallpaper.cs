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
/// Universeller Wallpaper-Engine-Konverter für Szenen (scene.pkg/.mpkg UND entpackte defaultprojects/myprojects),
/// alle .tex-Formate (RGBA8888, DXT1, DXT3, DXT5, RG88, R8, LZ4, PNG/JPG/GIF/WebP/BMP/TGA/DDS/MP4/WebM + TEXS-Spritesheets),
/// Web-Wallpaper, WebM/GIF-Videos (GPU-WebView2) sowie Anwendungs-Wallpaper (.exe).
/// </summary>
public static class SceneWallpaper
{
    public const string ManifestFileName = "fancy.wallpaper.json";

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
            Url = url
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
            UserPropertiesJson = userPropertiesOverrideJson
        };
        var manifestPath = Path.Combine(targetDir, ManifestFileName);
        await File.WriteAllTextAsync(manifestPath, JsonSerializer.Serialize(manifest, new JsonSerializerOptions { WriteIndented = true }), ct);
        return manifestPath;
    }

    /// <summary>
    /// Verpackt WebM-, MKV-, OGV-, MOV-, MP4- (z. B. AV1/HEVC/VP9) oder animierte GIF-/WebP-Wallpaper
    /// als GPU-beschleunigtes WebView2-Video-Wallpaper (läuft 100 % ohne ffmpeg oder externe Codecs!).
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
            ? $$"""
                <!DOCTYPE html>
                <html lang="de"><head><meta charset="utf-8"/><title>{{safeTitle}}</title>
                <style>*{margin:0;padding:0}html,body{width:100%;height:100%;overflow:hidden;background:#000}img{position:fixed;inset:0;width:100%;height:100%;object-fit:cover;user-select:none;pointer-events:none}</style>
                </head><body><img src={{mediaJson}} alt=""/></body></html>
                """
            : $$"""
                <!DOCTYPE html>
                <html lang="de"><head><meta charset="utf-8"/><title>{{safeTitle}}</title>
                <style>*{margin:0;padding:0}html,body{width:100%;height:100%;overflow:hidden;background:#000}video{position:fixed;inset:0;width:100%;height:100%;object-fit:cover;user-select:none;pointer-events:none}</style>
                </head><body>
                <video id="v" autoplay loop playsinline muted></video>
                <script>
                (() => {
                  const v = document.getElementById('v');
                  v.src = {{mediaJson}};
                  v.muted = window.__feMuted ?? true;
                  v.volume = window.__feVolume ?? 0.65;
                  v.play().catch(() => { v.muted = true; v.play().catch(() => {}); });
                })();
                </script>
                </body></html>
                """;

        await File.WriteAllTextAsync(Path.Combine(targetDir, "index.html"), html, Encoding.UTF8, ct);

        var manifest = new WebWallpaperManifest
        {
            Type = isAnimatedImage ? "gif" : "video-web",
            Title = title,
            Entry = "index.html",
            Media = mediaName,
            Preview = relPreview,
            SourceId = sourceId
        };
        var manifestPath = Path.Combine(targetDir, ManifestFileName);
        await File.WriteAllTextAsync(manifestPath, JsonSerializer.Serialize(manifest, new JsonSerializerOptions { WriteIndented = true }), ct);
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

        // Kleine App-Ordner (< 250 MB) direkt in die Bibliothek kopieren; sehr große Apps direkt verlinken (spart GB!)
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
            SourceId = sourceId
        };
        var manifestPath = Path.Combine(targetDir, ManifestFileName);
        await File.WriteAllTextAsync(manifestPath, JsonSerializer.Serialize(manifest, new JsonSerializerOptions { WriteIndented = true }), ct);
        return manifestPath;
    }

    /// <summary>
    /// Importiert eine Wallpaper-Engine-Szene (sowohl .pkg/.mpkg als auch entpackte Ordner wie defaultprojects/myprojects):
    /// entpackt alle Texturen (.tex mit allen Formaten + TEXS-Spritesheets), Videos, Sounds, Partikel &amp; Effekte
    /// aus scene.json und erzeugt einen echten Multi-Layer-HTML5-Szenen-Renderer.
    /// </summary>
    public static async Task<string> ImportSceneAsync(
        string sourceFolder,
        string title,
        string? pkgRelative,
        string? previewFile,
        CancellationToken ct,
        string? sourceId = null,
        string? userPropertiesOverrideJson = null)
    {
        Directory.CreateDirectory(Config.WallpaperDir);
        var targetDir = AllocateTargetDir("WE - " + title, sourceId);
        Directory.CreateDirectory(targetDir);
        var assetsDir = Path.Combine(targetDir, "assets");
        Directory.CreateDirectory(assetsDir);

        var sceneData = new SceneRenderData { Title = title };

        await Task.Run(() =>
        {
            try
            {
                // 1) Virtuelles Dateisystem aus ALLEN .pkg/.mpkg-Archiven + losen Dateien im Ordner aufbauen
                using var vfs = SceneVfs.Build(sourceFolder, pkgRelative);
                var decodedCache = new Dictionary<string, DecodedTex?>(StringComparer.OrdinalIgnoreCase);
                int assetCounter = 0;

                DecodedTex? ExtractTextureAsset(string? rawRef)
                {
                    if (string.IsNullOrWhiteSpace(rawRef)) return null;
                    var candidates = BuildAssetPathCandidates(rawRef, "materials", [".tex", ".png", ".jpg", ".jpeg", ".webp", ".gif", ".mp4", ".webm"]);
                    foreach (var cand in candidates)
                    {
                        if (decodedCache.TryGetValue(cand, out var hit)) return hit;
                        var bytes = vfs.TryRead(cand);
                        if (bytes == null || bytes.Length < 16) continue;

                        var ext = Path.GetExtension(cand).ToLowerInvariant();
                        DecodedTex? dec = null;
                        var stem = $"tex_{++assetCounter}";

                        if (ext == ".tex")
                            dec = TryDecodeTex(bytes, assetsDir, stem);
                        else if (ext is ".mp4" or ".webm")
                        {
                            var fn = stem + ext;
                            File.WriteAllBytes(Path.Combine(assetsDir, fn), bytes);
                            dec = new DecodedTex(fn, 1920, 1080, IsVideo: true, Frames: null);
                        }
                        else if (ext is ".png" or ".jpg" or ".jpeg" or ".webp" or ".gif" or ".bmp")
                        {
                            var fn = stem + ext;
                            var p = Path.Combine(assetsDir, fn);
                            File.WriteAllBytes(p, bytes);
                            TryReadImageDimensions(p, out int w, out int h);
                            dec = new DecodedTex(fn, w > 0 ? w : 512, h > 0 ? h : 512, IsVideo: false, Frames: null);
                        }

                        decodedCache[cand] = dec;
                        if (dec != null) return dec;
                    }
                    return null;
                }

                // 2) scene.json parsen (falls vorhanden)
                var sceneBytes = vfs.TryRead("scene.json") ?? vfs.TryReadByFileName("scene.json");
                if (sceneBytes != null)
                {
                    ParseFullSceneJson(sceneBytes, vfs, assetsDir, ExtractTextureAsset, ref assetCounter, sceneData, ct);
                }

                // 3) Fallback / Ergänzung: Falls scene.json keine oder kaum Ebenen aufgelöst hat, alle Medien direkt extrahieren
                if (sceneData.Layers.Count == 0)
                {
                    var fallbackVisuals = new List<(DecodedTex Dec, string Name, long Area)>();
                    foreach (var path in vfs.AllPaths)
                    {
                        if (ct.IsCancellationRequested) break;
                        var ext = Path.GetExtension(path).ToLowerInvariant();

                        if (ext is ".mp3" or ".ogg" or ".wav" && sceneData.Sounds.Count < 4)
                        {
                            var data = vfs.TryRead(path);
                            if (data != null && data.Length > 512 && data.Length < 45 * 1024 * 1024)
                            {
                                var fn = $"sound_{++assetCounter}{ext}";
                                File.WriteAllBytes(Path.Combine(assetsDir, fn), data);
                                sceneData.Sounds.Add(new SceneSoundSpec { Src = "assets/" + fn, Volume = 0.85, Loop = true });
                            }
                        }
                        else if (ext is ".mp4" or ".webm" && fallbackVisuals.Count < 16)
                        {
                            var data = vfs.TryRead(path);
                            if (data != null && data.Length > 2048 && data.Length < 300 * 1024 * 1024)
                            {
                                var fn = $"vid_{++assetCounter}{ext}";
                                File.WriteAllBytes(Path.Combine(assetsDir, fn), data);
                                fallbackVisuals.Add((new DecodedTex(fn, 1920, 1080, IsVideo: true, Frames: null), path, 1920L * 1080 * 4));
                            }
                        }
                        else if ((ext == ".tex" || ext is ".png" or ".jpg" or ".jpeg" or ".webp" or ".gif") && fallbackVisuals.Count < 32)
                        {
                            if (path.EndsWith("preview.jpg", StringComparison.OrdinalIgnoreCase) ||
                                path.EndsWith("preview.png", StringComparison.OrdinalIgnoreCase)) continue;
                            var dec = ExtractTextureAsset(path);
                            if (dec != null && (dec.IsVideo || (dec.Width >= 128 && dec.Height >= 128)))
                                fallbackVisuals.Add((dec, path, dec.IsVideo ? 4_000_000L : (long)dec.Width * dec.Height));
                        }
                    }

                    // Größte Textur/Video als Hauptebene, kleinere dekorative Ebenen davor
                    var ordered = fallbackVisuals
                        .OrderByDescending(x => x.Dec.IsVideo)
                        .ThenByDescending(x => x.Area)
                        .Take(6)
                        .ToList();

                    for (int i = 0; i < ordered.Count; i++)
                    {
                        var (dec, name, _) = ordered[i];
                        bool isMaskLike = name.Contains("mask", StringComparison.OrdinalIgnoreCase) ||
                                          name.Contains("noise", StringComparison.OrdinalIgnoreCase);
                        if (i > 0 && isMaskLike) continue;

                        sceneData.Layers.Add(new SceneLayerSpec
                        {
                            Src = "assets/" + dec.FileName,
                            IsVideo = dec.IsVideo,
                            Width = dec.Width,
                            Height = dec.Height,
                            FullCover = i == 0,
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
            var firstImg = sceneData.Layers.FirstOrDefault(l => !l.IsVideo);
            if (firstImg != null) relPreview = firstImg.Src;
        }

        // Multi-Layer HTML5 Canvas2D/CSS Szenen-Renderer schreiben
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
            UserPropertiesJson = userPropertiesOverrideJson
        };
        var manifestPath = Path.Combine(targetDir, ManifestFileName);
        await File.WriteAllTextAsync(manifestPath, JsonSerializer.Serialize(manifest, new JsonSerializerOptions { WriteIndented = true }), ct);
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
        public List<SceneLayerSpec> Layers { get; } = new();
        public List<SceneParticleSpec> Particles { get; } = new();
        public List<SceneSoundSpec> Sounds { get; } = new();
        public List<SceneTextSpec> Texts { get; } = new();
    }

    sealed class SceneLayerSpec
    {
        public string Src { get; set; } = "";
        public bool IsVideo { get; set; }
        public bool FullCover { get; set; }
        public double Width { get; set; }
        public double Height { get; set; }
        public double X { get; set; }
        public double Y { get; set; }
        public double ScaleX { get; set; } = 1;
        public double ScaleY { get; set; } = 1;
        public double RotationDeg { get; set; }
        public double Alpha { get; set; } = 1;
        public string Blend { get; set; } = "normal";
        public string? Tint { get; set; }
        public double ParallaxX { get; set; } = 0.5;
        public double ParallaxY { get; set; } = 0.5;
        public List<string> Effects { get; set; } = new();
        public double ScrollX { get; set; }
        public double ScrollY { get; set; }
        public List<TexSpriteFrame>? Frames { get; set; }
    }

    sealed class SceneParticleSpec
    {
        public string? Src { get; set; }
        public double X { get; set; }
        public double Y { get; set; }
        public double SpreadX { get; set; } = 1920;
        public double SpreadY { get; set; } = 1080;
        public int Count { get; set; } = 36;
        public double SizeMin { get; set; } = 6;
        public double SizeMax { get; set; } = 22;
        public double Vx { get; set; }
        public double Vy { get; set; } = -0.35;
        public double Alpha { get; set; } = 0.6;
        public string Color { get; set; } = "#ffffff";
        public string Blend { get; set; } = "lighter";
    }

    sealed class SceneSoundSpec
    {
        public string Src { get; set; } = "";
        public double Volume { get; set; } = 0.85;
        public bool Loop { get; set; } = true;
    }

    sealed class SceneTextSpec
    {
        public string Text { get; set; } = "";
        public double X { get; set; }
        public double Y { get; set; }
        public double FontSize { get; set; } = 42;
        public string Color { get; set; } = "#ffffff";
        public double Alpha { get; set; } = 1;
    }

    sealed record TexSpriteFrame(int ImageId, float Duration, float X, float Y, float W, float H);
    sealed record DecodedTex(string FileName, int Width, int Height, bool IsVideo, List<TexSpriteFrame>? Frames);

    // ---------- Full scene.json Parser ----------
    static void ParseFullSceneJson(
        byte[] jsonBytes,
        SceneVfs vfs,
        string assetsDir,
        Func<string?, DecodedTex?> extractTex,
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
                if (gen.TryGetProperty("clearcolor", out var cc) && cc.ValueKind == JsonValueKind.String)
                {
                    if (TryParseColorVec(cc.GetString(), out var hex)) data.ClearColor = hex;
                }
                if (gen.TryGetProperty("cameraparallax", out var cp) && cp.ValueKind is JsonValueKind.True or JsonValueKind.False)
                    data.Parallax = cp.GetBoolean();
                if (gen.TryGetProperty("cameraparallaxamount", out var cpa) && cpa.TryGetDouble(out var pa))
                    data.ParallaxAmount = Math.Clamp(pa, 0, 2);
                if (gen.TryGetProperty("bloom", out var bl) && bl.ValueKind is JsonValueKind.True or JsonValueKind.False)
                    data.Bloom = bl.GetBoolean();
            }

            if (!root.TryGetProperty("objects", out var objects) || objects.ValueKind != JsonValueKind.Array)
                return;

            foreach (var obj in objects.EnumerateArray())
            {
                if (ct.IsCancellationRequested) break;
                if (obj.ValueKind != JsonValueKind.Object) continue;
                if (obj.TryGetProperty("visible", out var vis) && vis.ValueKind == JsonValueKind.False) continue;

                // 1) Sound-Objekt
                if (obj.TryGetProperty("sound", out var soundArr) && soundArr.ValueKind == JsonValueKind.Array)
                {
                    double vol = ReadNumberProp(obj, "volume", 0.85);
                    string mode = ReadStringProp(obj, "playbackmode") ?? "loop";
                    foreach (var sEl in soundArr.EnumerateArray())
                    {
                        var sRef = sEl.ValueKind == JsonValueKind.String ? sEl.GetString() : null;
                        if (string.IsNullOrWhiteSpace(sRef)) continue;
                        var sBytes = vfs.TryReadAny(BuildAssetPathCandidates(sRef, "sounds", [".mp3", ".ogg", ".wav"]));
                        if (sBytes == null || sBytes.Length < 256 || sBytes.Length > 45 * 1024 * 1024) continue;
                        var ext = Path.GetExtension(sRef).ToLowerInvariant();
                        if (string.IsNullOrEmpty(ext)) ext = ".mp3";
                        var fn = $"sound_{++assetCounter}{ext}";
                        File.WriteAllBytes(Path.Combine(assetsDir, fn), sBytes);
                        data.Sounds.Add(new SceneSoundSpec { Src = "assets/" + fn, Volume = Math.Clamp(vol, 0, 1), Loop = !mode.Equals("single", StringComparison.OrdinalIgnoreCase) });
                    }
                    continue;
                }

                var (ox, oy, _) = ReadVec3Prop(obj, "origin", data.OrthoW / 2.0, data.OrthoH / 2.0, 0);
                var (sx, sy, _) = ReadVec3Prop(obj, "scale", 1, 1, 1);
                var (_, _, rz) = ReadVec3Prop(obj, "angles", 0, 0, 0);
                var (px, py) = ReadVec2Prop(obj, "parallaxDepth", 1, 1);
                double alpha = ReadNumberProp(obj, "alpha", 1.0);
                if (alpha <= 0.01) continue;
                string? tintHex = null;
                if (obj.TryGetProperty("color", out var colProp) && TryParseColorVec(ReadScalarOrValueString(colProp), out var ch))
                {
                    if (!ch.Equals("#FFFFFF", StringComparison.OrdinalIgnoreCase)) tintHex = ch;
                }

                // 2) Partikel-System
                var particleRef = ReadStringProp(obj, "particle");
                if (!string.IsNullOrWhiteSpace(particleRef) && data.Particles.Count < 10)
                {
                    var spec = TryParseParticle(particleRef, vfs, extractTex, ox, oy, data.OrthoW, data.OrthoH, alpha, tintHex);
                    if (spec != null) data.Particles.Add(spec);
                    continue;
                }

                // 3) Text-Objekt
                var textProp = ReadStringProp(obj, "text");
                if (!string.IsNullOrWhiteSpace(textProp) && !textProp.StartsWith("models/", StringComparison.OrdinalIgnoreCase))
                {
                    data.Texts.Add(new SceneTextSpec
                    {
                        Text = textProp,
                        X = ox,
                        Y = data.OrthoH - oy,
                        FontSize = Math.Clamp(ReadNumberProp(obj, "pointsize", 40) * Math.Max(0.4, sy), 12, 220),
                        Color = tintHex ?? "#ffffff",
                        Alpha = Math.Clamp(alpha, 0, 1)
                    });
                    continue;
                }

                // 4) Bild- / Video- / Effekt-Ebene (image -> models/*.json -> materials/*.json -> textures)
                var imageRef = ReadStringProp(obj, "image");
                if (string.IsNullOrWhiteSpace(imageRef)) continue;

                var resolved = ResolveModelToTexture(imageRef, vfs, extractTex);
                if (resolved == null) continue;

                var (sizeW, sizeH) = ReadVec2Prop(obj, "size", resolved.Tex.Width, resolved.Tex.Height);
                if (sizeW <= 0) sizeW = resolved.Tex.Width;
                if (sizeH <= 0) sizeH = resolved.Tex.Height;

                var effects = new List<string>();
                double scrollX = 0, scrollY = 0;
                if (obj.TryGetProperty("effects", out var effArr) && effArr.ValueKind == JsonValueKind.Array)
                {
                    foreach (var ef in effArr.EnumerateArray())
                    {
                        if (ef.ValueKind != JsonValueKind.Object) continue;
                        if (ef.TryGetProperty("visible", out var ev) && ev.ValueKind == JsonValueKind.False) continue;
                        var f = (ReadStringProp(ef, "file") ?? ReadStringProp(ef, "name") ?? "").ToLowerInvariant();
                        if (f.Contains("waterripple") || f.Contains("waterwaves") || f.Contains("waterflow")) effects.Add("water");
                        else if (f.Contains("shake")) effects.Add("shake");
                        else if (f.Contains("foliagesway") || f.Contains("sway")) effects.Add("sway");
                        else if (f.Contains("scroll"))
                        {
                            effects.Add("scroll");
                            scrollX = 0.04;
                        }
                        else if (f.Contains("pulse") || f.Contains("glow") || f.Contains("godray")) effects.Add("pulse");
                        else if (f.Contains("spin") || f.Contains("rotate")) effects.Add("spin");
                        else if (f.Contains("blur")) effects.Add("blur");
                        else if (f.Contains("audio")) effects.Add("audio");
                    }
                }

                bool fullCover = (sizeW * Math.Abs(sx) >= data.OrthoW * 0.9 && sizeH * Math.Abs(sy) >= data.OrthoH * 0.9) && data.Layers.Count == 0;
                data.Layers.Add(new SceneLayerSpec
                {
                    Src = "assets/" + resolved.Tex.FileName,
                    IsVideo = resolved.Tex.IsVideo,
                    FullCover = fullCover,
                    Width = sizeW,
                    Height = sizeH,
                    X = ox,
                    Y = data.OrthoH - oy, // Scene.json Y=0 ist unten -> Canvas Y=0 ist oben
                    ScaleX = sx,
                    ScaleY = sy,
                    RotationDeg = -rz * (180.0 / Math.PI),
                    Alpha = Math.Clamp(alpha, 0, 1),
                    Blend = resolved.Blend,
                    Tint = tintHex,
                    ParallaxX = px,
                    ParallaxY = py,
                    Effects = effects.Distinct().ToList(),
                    ScrollX = scrollX,
                    ScrollY = scrollY,
                    Frames = resolved.Tex.Frames
                });
            }
        }
        catch (Exception ex)
        {
            Config.Log(ex);
        }
    }

    sealed record ResolvedModel(DecodedTex Tex, string Blend);

    static ResolvedModel? ResolveModelToTexture(string modelOrMatRef, SceneVfs vfs, Func<string?, DecodedTex?> extractTex)
    {
        string blend = "normal";
        string? materialRef = null;
        string? texRef = null;

        // 1) model.json lesen
        var modelBytes = vfs.TryReadAny(BuildAssetPathCandidates(modelOrMatRef, "models", [".json"]));
        if (modelBytes != null)
        {
            try
            {
                using var doc = JsonDocument.Parse(modelBytes, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
                materialRef = ReadStringProp(doc.RootElement, "material");
            }
            catch { }
        }
        materialRef ??= modelOrMatRef;

        // 2) material.json lesen
        var matBytes = vfs.TryReadAny(BuildAssetPathCandidates(materialRef, "materials", [".json"]));
        if (matBytes != null)
        {
            try
            {
                using var doc = JsonDocument.Parse(matBytes, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
                if (doc.RootElement.TryGetProperty("passes", out var passes) && passes.ValueKind == JsonValueKind.Array && passes.GetArrayLength() > 0)
                {
                    var pass = passes[0];
                    var b = (ReadStringProp(pass, "blending") ?? "normal").ToLowerInvariant();
                    blend = b switch
                    {
                        "additive" => "lighter",
                        "screen" => "screen",
                        "multiply" => "multiply",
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

        // 3) Textur extrahieren (entweder aus material.passes.textures oder direkt über den Namen)
        var dec = extractTex(texRef) ?? extractTex(materialRef) ?? extractTex(modelOrMatRef);
        return dec != null ? new ResolvedModel(dec, blend) : null;
    }

    static SceneParticleSpec? TryParseParticle(
        string particleRef,
        SceneVfs vfs,
        Func<string?, DecodedTex?> extractTex,
        double ox, double oy, double orthoW, double orthoH, double alpha, string? tint)
    {
        var bytes = vfs.TryReadAny(BuildAssetPathCandidates(particleRef, "particles", [".json"]));
        if (bytes == null) return null;
        try
        {
            using var doc = JsonDocument.Parse(bytes, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
            var root = doc.RootElement;
            string? matRef = ReadStringProp(root, "material");
            ResolvedModel? rm = !string.IsNullOrWhiteSpace(matRef) ? ResolveModelToTexture(matRef, vfs, extractTex) : null;

            int maxCount = (int)Math.Clamp(ReadNumberProp(root, "maxcount", 40), 12, 120);
            double vy = -0.35;
            double vx = 0.05;
            double sizeMin = 8, sizeMax = 24;

            if (root.TryGetProperty("initializer", out var inits) && inits.ValueKind == JsonValueKind.Array)
            {
                foreach (var ini in inits.EnumerateArray())
                {
                    var name = (ReadStringProp(ini, "name") ?? "").ToLowerInvariant();
                    if (name.Contains("sizerandom"))
                    {
                        sizeMin = Math.Clamp(ReadNumberProp(ini, "min", 8), 2, 90);
                        sizeMax = Math.Clamp(ReadNumberProp(ini, "max", 24), sizeMin, 140);
                    }
                    else if (name.Contains("velocityrandom"))
                    {
                        var (minX, minY, _) = ReadVec3Prop(ini, "min", -20, -20, 0);
                        var (maxX, maxY, _) = ReadVec3Prop(ini, "max", 20, 20, 0);
                        vx = ((minX + maxX) * 0.5) / 60.0;
                        vy = -((minY + maxY) * 0.5) / 60.0;
                    }
                }
            }

            return new SceneParticleSpec
            {
                Src = rm != null ? "assets/" + rm.Tex.FileName : null,
                X = ox,
                Y = orthoH - oy,
                SpreadX = orthoW,
                SpreadY = orthoH,
                Count = maxCount,
                SizeMin = sizeMin,
                SizeMax = sizeMax,
                Vx = Math.Clamp(vx, -2.5, 2.5),
                Vy = Math.Clamp(vy, -2.5, 2.5),
                Alpha = Math.Clamp(alpha * 0.85, 0.15, 0.95),
                Color = tint ?? "#ffffff",
                Blend = rm?.Blend ?? "lighter"
            };
        }
        catch { return null; }
    }

    // ---------- Multi-Layer HTML5 Canvas2D/CSS Scene Renderer ----------
    static string BuildMultiLayerSceneHtml(SceneRenderData data)
    {
        var opts = new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
        string dataJson = JsonSerializer.Serialize(data, opts);
        string safeTitle = System.Net.WebUtility.HtmlEncode(data.Title);

        return $$"""
            <!DOCTYPE html>
            <html lang="de">
            <head>
            <meta charset="utf-8"/>
            <title>{{safeTitle}}</title>
            <style>
              * { margin: 0; padding: 0; box-sizing: border-box; }
              html, body { width: 100%; height: 100%; overflow: hidden; background: {{data.ClearColor}}; }
              #videos { position: fixed; inset: 0; overflow: hidden; }
              #videos video { position: absolute; inset: -3%; width: 106%; height: 106%; object-fit: cover; pointer-events: none; }
              #stage { position: fixed; inset: 0; width: 100%; height: 100%; display: block; pointer-events: none; }
            </style>
            </head>
            <body>
            <div id="videos"></div>
            <canvas id="stage"></canvas>
            <script>
            (() => {
              const scene = {{dataJson}};
              const canvas = document.getElementById('stage');
              const ctx = canvas.getContext('2d');
              const videoHost = document.getElementById('videos');

              let cw = 1920, ch = 1080, dpr = 1;
              function resize() {
                dpr = Math.min(window.devicePixelRatio || 1, 2);
                cw = window.innerWidth || 1920;
                ch = window.innerHeight || 1080;
                canvas.width = Math.round(cw * dpr);
                canvas.height = Math.round(ch * dpr);
              }
              window.addEventListener('resize', resize);
              resize();

              // Audio-Reaktivität aus FancyEngine WASAPI Loopback
              let audioBass = 0, audioMid = 0;
              if (window.wallpaperRegisterAudioListener) {
                window.wallpaperRegisterAudioListener(arr => {
                  if (!arr || arr.length < 16) return;
                  let b = 0, m = 0;
                  for (let i = 0; i < 8; i++) b += (arr[i] || 0);
                  for (let i = 8; i < 28; i++) m += (arr[i] || 0);
                  audioBass = audioBass * 0.72 + Math.min(1, b / 4) * 0.28;
                  audioMid = audioMid * 0.72 + Math.min(1, m / 12) * 0.28;
                });
              }

              // Sounds laden
              for (const s of scene.sounds || []) {
                const a = document.createElement('audio');
                a.src = s.src; a.autoplay = true; a.loop = !!s.loop;
                a.muted = window.__feMuted ?? true;
                a.volume = Math.max(0, Math.min(1, (window.__feVolume ?? 0.65) * (s.volume ?? 1)));
                document.body.appendChild(a);
                a.play().catch(() => {});
              }

              // Ebenen laden (Bilder + Videos)
              const runtimeLayers = (scene.layers || []).map((l, idx) => {
                const item = { spec: l, img: null, video: null, ready: false, frameIdx: 0, frameAcc: 0, seed: idx * 1.73 };
                if (l.isVideo) {
                  const v = document.createElement('video');
                  v.src = l.src; v.autoplay = true; v.loop = true; v.playsInline = true;
                  v.muted = window.__feMuted ?? true;
                  v.volume = window.__feVolume ?? 0.65;
                  v.addEventListener('loadeddata', () => { item.ready = true; });
                  if (l.fullCover && idx === 0) {
                    videoHost.appendChild(v);
                    item.domVideo = v;
                  } else {
                    v.style.display = 'none';
                    document.body.appendChild(v);
                    item.video = v;
                  }
                  v.play().catch(() => { v.muted = true; v.play().catch(() => {}); });
                } else {
                  const img = new Image();
                  img.onload = () => { item.ready = true; };
                  img.src = l.src;
                  item.img = img;
                }
                return item;
              });

              // Partikel-Emitter aufbauen
              const emitters = (scene.particles || []).map(p => {
                let pImg = null;
                if (p.src) { pImg = new Image(); pImg.src = p.src; }
                const dots = Array.from({ length: Math.min(p.count || 32, 90) }, () => ({
                  x: Math.random() * scene.orthoW,
                  y: Math.random() * scene.orthoH,
                  sz: (p.sizeMin || 6) + Math.random() * Math.max(2, (p.sizeMax || 20) - (p.sizeMin || 6)),
                  vx: (p.vx || 0) + (Math.random() - 0.5) * 0.45,
                  vy: (p.vy || -0.35) + (Math.random() - 0.5) * 0.35,
                  ph: Math.random() * Math.PI * 2,
                  a: 0.35 + Math.random() * 0.65
                }));
                return { spec: p, img: pImg, dots };
              });

              // Fallback-Umgebungsglanz, falls Szene keine eigenen Partikel hat und statisch wirkt
              const hasNativeMotion = emitters.length > 0 || runtimeLayers.some(l => l.spec.isVideo || (l.spec.effects && l.spec.effects.length > 0) || (l.spec.frames && l.spec.frames.length > 1));
              const ambientDots = hasNativeMotion ? [] : Array.from({ length: 26 }, () => ({
                x: Math.random() * scene.orthoW,
                y: Math.random() * scene.orthoH,
                r: 1.2 + Math.random() * 2.2,
                vx: (Math.random() - 0.5) * 0.25,
                vy: -0.18 - Math.random() * 0.32,
                ph: Math.random() * Math.PI * 2,
                a: 0.14 + Math.random() * 0.28
              }));

              // Maus-Parallax (funktioniert sowohl per mousemove als auch über C# __feCursor!)
              let tx = 0, ty = 0, cx = 0, cy = 0;
              window.addEventListener('mousemove', e => {
                tx = (e.clientX / Math.max(1, cw) - 0.5) * 2;
                ty = (e.clientY / Math.max(1, ch) - 0.5) * 2;
              });

              let lastTs = performance.now();
              function frame(ts) {
                const dt = Math.min(0.05, (ts - lastTs) / 1000);
                lastTs = ts;
                const t = ts * 0.001;

                if (window.__feCursor) {
                  tx = (window.__feCursor.nx - 0.5) * 2;
                  ty = (window.__feCursor.ny - 0.5) * 2;
                }
                cx += (tx - cx) * 0.06;
                cy += (ty - cy) * 0.06;

                ctx.setTransform(dpr, 0, 0, dpr, 0, 0);
                ctx.clearRect(0, 0, cw, ch);

                const ow = scene.orthoW || 1920, oh = scene.orthoH || 1080;
                const coverScale = Math.max(cw / ow, ch / oh) * (scene.parallax ? 1.04 : 1.0);
                const offX = (cw - ow * coverScale) * 0.5;
                const offY = (ch - oh * coverScale) * 0.5;
                const pAmt = scene.parallax ? (scene.parallaxAmount || 0.5) * 34 : 0;

                // 1) Alle Szenen-Ebenen in exakter Z-Reihenfolge zeichnen
                for (const item of runtimeLayers) {
                  if (item.domVideo) {
                    if (scene.parallax) {
                      const dx = (-cx * pAmt * (item.spec.parallaxX ?? 0.5)).toFixed(1);
                      const dy = (-cy * pAmt * (item.spec.parallaxY ?? 0.5)).toFixed(1);
                      item.domVideo.style.transform = `translate3d(${dx}px, ${dy}px, 0)`;
                    }
                    continue;
                  }
                  const media = item.video || item.img;
                  if (!media || !item.ready) continue;
                  const l = item.spec;
                  const fx = l.effects || [];

                  let dx = -cx * pAmt * (l.parallaxX ?? 0.5);
                  let dy = -cy * pAmt * (l.parallaxY ?? 0.5);
                  let rot = (l.rotationDeg || 0) * Math.PI / 180;
                  let sx = l.scaleX || 1, sy = l.scaleY || 1;
                  let alpha = l.alpha ?? 1;

                  if (fx.includes('shake') || fx.includes('sway')) {
                    dx += Math.sin(t * 1.4 + item.seed) * 6;
                    dy += Math.cos(t * 1.1 + item.seed) * 4;
                    rot += Math.sin(t * 0.9 + item.seed) * 0.012;
                  }
                  if (fx.includes('water')) {
                    dy += Math.sin(t * 1.8 + item.seed) * 3.5;
                    sx *= 1 + Math.sin(t * 1.5 + item.seed) * 0.008;
                  }
                  if (fx.includes('pulse')) {
                    alpha *= 0.72 + 0.28 * Math.sin(t * 2.0 + item.seed);
                  }
                  if (fx.includes('spin')) {
                    rot += t * 0.35;
                  }
                  if (fx.includes('audio')) {
                    const boost = 1 + audioBass * 0.08;
                    sx *= boost; sy *= boost;
                  }
                  if (!hasNativeMotion && l.fullCover) {
                    const breathe = 1.02 + Math.sin(t * 0.25) * 0.015;
                    sx *= breathe; sy *= breathe;
                  }

                  ctx.save();
                  ctx.globalAlpha = Math.max(0, Math.min(1, alpha));
                  ctx.globalCompositeOperation = l.blend === 'lighter' ? 'lighter' : (l.blend === 'screen' ? 'screen' : (l.blend === 'multiply' ? 'multiply' : 'source-over'));

                  const cxPos = offX + l.x * coverScale + dx;
                  const cyPos = offY + l.y * coverScale + dy;
                  ctx.translate(cxPos, cyPos);
                  if (rot) ctx.rotate(rot);

                  const drawW = (l.width || media.naturalWidth || media.videoWidth || ow) * sx * coverScale;
                  const drawH = (l.height || media.naturalHeight || media.videoHeight || oh) * sy * coverScale;

                  if (l.frames && l.frames.length > 1 && item.img) {
                    item.frameAcc += dt;
                    const f = l.frames[item.frameIdx % l.frames.length];
                    if (item.frameAcc >= Math.max(0.02, f.duration || 0.05)) {
                      item.frameAcc = 0;
                      item.frameIdx = (item.frameIdx + 1) % l.frames.length;
                    }
                    const cur = l.frames[item.frameIdx];
                    ctx.drawImage(item.img, cur.x, cur.y, cur.w, cur.h, -drawW / 2, -drawH / 2, drawW, drawH);
                  } else if (fx.includes('scroll') && l.scrollX) {
                    const shift = ((t * l.scrollX * drawW) % drawW);
                    ctx.drawImage(media, -drawW / 2 + shift, -drawH / 2, drawW, drawH);
                    ctx.drawImage(media, -drawW / 2 + shift - drawW, -drawH / 2, drawW, drawH);
                  } else {
                    ctx.drawImage(media, -drawW / 2, -drawH / 2, drawW, drawH);
                  }
                  ctx.restore();
                }

                // 2) Echte Szenen-Partikel
                for (const em of emitters) {
                  ctx.save();
                  ctx.globalCompositeOperation = em.spec.blend === 'screen' ? 'screen' : (em.spec.blend === 'normal' ? 'source-over' : 'lighter');
                  const hasTex = em.img && em.img.complete && em.img.naturalWidth > 0;
                  for (const d of em.dots) {
                    d.x += (d.vx + Math.sin(t * 0.9 + d.ph) * 0.25) * (1 + audioBass * 0.6);
                    d.y += d.vy * (1 + audioBass * 0.6);
                    if (d.y < -40) { d.y = oh + 30; d.x = Math.random() * ow; }
                    if (d.y > oh + 40) { d.y = -30; d.x = Math.random() * ow; }
                    if (d.x < -40) d.x = ow + 30;
                    if (d.x > ow + 40) d.x = -30;

                    const px = offX + d.x * coverScale - cx * pAmt * 0.8;
                    const py = offY + d.y * coverScale - cy * pAmt * 0.8;
                    const sz = d.sz * coverScale;
                    const pulse = 0.6 + 0.4 * Math.sin(t * 2.1 + d.ph);
                    ctx.globalAlpha = Math.max(0, Math.min(1, (em.spec.alpha || 0.6) * d.a * pulse));
                    if (hasTex) {
                      ctx.drawImage(em.img, px - sz / 2, py - sz / 2, sz, sz);
                    } else {
                      ctx.beginPath();
                      ctx.arc(px, py, Math.max(1.2, sz * 0.22), 0, Math.PI * 2);
                      ctx.fillStyle = em.spec.color || '#ffffff';
                      ctx.fill();
                    }
                  }
                  ctx.restore();
                }

                // 3) Subtile Umgebungs-Partikel nur bei rein statischen Szenen
                if (ambientDots.length > 0) {
                  ctx.save();
                  for (const d of ambientDots) {
                    d.x += d.vx + Math.sin(t * 0.7 + d.ph) * 0.14;
                    d.y += d.vy;
                    if (d.y < -10) { d.y = oh + 10; d.x = Math.random() * ow; }
                    if (d.x < -10) d.x = ow + 10;
                    if (d.x > ow + 10) d.x = -10;
                    const px = offX + d.x * coverScale;
                    const py = offY + d.y * coverScale;
                    const pulse = 0.65 + 0.35 * Math.sin(t * 1.8 + d.ph);
                    ctx.beginPath();
                    ctx.arc(px, py, d.r, 0, Math.PI * 2);
                    ctx.fillStyle = `rgba(255,255,255,${(d.a * pulse).toFixed(3)})`;
                    ctx.fill();
                  }
                  ctx.restore();
                }

                // 4) Text-Ebenen
                for (const txt of scene.texts || []) {
                  ctx.save();
                  ctx.globalAlpha = txt.alpha ?? 1;
                  ctx.fillStyle = txt.color || '#ffffff';
                  ctx.font = `600 ${Math.round((txt.fontSize || 42) * coverScale)}px "Segoe UI", sans-serif`;
                  ctx.textAlign = 'center';
                  ctx.textBaseline = 'middle';
                  ctx.fillText(txt.text, offX + txt.x * coverScale, offY + txt.y * coverScale);
                  ctx.restore();
                }

                requestAnimationFrame(frame);
              }
              requestAnimationFrame(frame);
            })();
            </script>
            </body>
            </html>
            """;
    }

    // ---------- Virtual File System (.pkg + .mpkg + loose folder files) ----------
    sealed class SceneVfs : IDisposable
    {
        readonly List<FileStream> _streams = new();
        readonly Dictionary<string, Func<byte[]?>> _map = new(StringComparer.OrdinalIgnoreCase);

        public IEnumerable<string> AllPaths => _map.Keys;

        public static SceneVfs Build(string sourceFolder, string? pkgRelative)
        {
            var vfs = new SceneVfs();

            // 1) Alle .pkg / .mpkg Dateien im Projektordner einbinden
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
                        var norm = NormalizeKey(e.Name);
                        var captured = e;
                        vfs._map[norm] = () => ReadSlice(fs, captured.Offset, captured.Length);
                    }
                }
                catch (Exception ex) { Config.Log(ex); }
            }

            // 2) Alle losen Dateien im Ordner einbinden (überschreiben PKG-Einträge genau wie in Wallpaper Engine!)
            try
            {
                foreach (var f in Directory.EnumerateFiles(sourceFolder, "*", SearchOption.AllDirectories))
                {
                    var ext = Path.GetExtension(f).ToLowerInvariant();
                    if (ext is ".pkg" or ".mpkg") continue;
                    var rel = NormalizeKey(Path.GetRelativePath(sourceFolder, f));
                    var captured = f;
                    vfs._map[rel] = () =>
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
            var key = NormalizeKey(path);
            return _map.TryGetValue(key, out var fn) ? fn() : null;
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

        public byte[]? TryReadByFileName(string fileName)
        {
            foreach (var kv in _map)
            {
                if (Path.GetFileName(kv.Key).Equals(fileName, StringComparison.OrdinalIgnoreCase))
                    return kv.Value();
            }
            return null;
        }

        static string NormalizeKey(string p) => p.Replace('\\', '/').TrimStart('/');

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
        var hasExt = Path.HasExtension(norm);
        if (!hasExt)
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
        if (count <= 0 || count > 50000) return entries;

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

    // ---------- Universeller TEX-Decoder (ALLE Formate: RGBA8888, DXT1/3/5, RG88, R8, LZ4, PNG/JPG/GIF/WebP/BMP/TGA/DDS/MP4/WebM + TEXS) ----------
    static DecodedTex? TryDecodeTex(byte[] data, string outDir, string stem)
    {
        try
        {
            using var ms = new MemoryStream(data);
            using var br = new BinaryReader(ms, Encoding.ASCII);

            var magic1 = ReadNullTermMagic(br);
            if (!magic1.StartsWith("TEXV", StringComparison.Ordinal)) return null;
            var magic2 = ReadNullTermMagic(br);
            if (!magic2.StartsWith("TEXI", StringComparison.Ordinal)) return null;

            int format = br.ReadInt32(); // 0=RGBA8888, 4=DXT5, 6=DXT3, 7=DXT1, 8=RG88, 9=R8
            int flags = br.ReadInt32();  // Bit2=IsGif, Bit5=IsVideoTexture
            int texWidth = br.ReadInt32();
            int texHeight = br.ReadInt32();
            int imgWidth = br.ReadInt32();
            int imgHeight = br.ReadInt32();
            _ = br.ReadInt32();          // unk

            var texb = ReadNullTermMagic(br);
            if (!texb.StartsWith("TEXB", StringComparison.Ordinal)) return null;
            int texbVer = int.TryParse(texb[4..], out var v) ? v : 1;

            int imageCount = br.ReadInt32();
            if (imageCount <= 0 || imageCount > 64) return null;

            int freeImgFmt = -1;
            int isVideoMp4 = 0;
            if (texbVer >= 3) freeImgFmt = br.ReadInt32();
            if (texbVer >= 4) isVideoMp4 = br.ReadInt32();

            // Erstes Bild (Mipmap 0) lesen + alle restlichen Mipmaps/Bilder sauber überspringen, damit wir TEXS lesen können!
            byte[]? firstPayload = null;
            int firstMipW = 0, firstMipH = 0;

            for (int img = 0; img < imageCount; img++)
            {
                if (ms.Position + 4 > ms.Length) break;
                int mipCount = br.ReadInt32();
                if (mipCount <= 0 || mipCount > 32) break;

                for (int m = 0; m < mipCount; m++)
                {
                    if (ms.Position + 8 > ms.Length) break;
                    int mipW = br.ReadInt32();
                    int mipH = br.ReadInt32();
                    bool isLz4 = false;
                    int decompSize = 0;
                    if (texbVer >= 2)
                    {
                        isLz4 = br.ReadInt32() == 1;
                        decompSize = br.ReadInt32();
                    }
                    int byteCount = br.ReadInt32();
                    if (byteCount <= 0 || ms.Position + byteCount > ms.Length)
                    {
                        ms.Position = ms.Length;
                        break;
                    }

                    if (img == 0 && m == 0)
                    {
                        var payload = br.ReadBytes(byteCount);
                        if (isLz4 && decompSize > 0 && decompSize <= 128 * 1024 * 1024)
                            payload = DecompressLz4Block(payload, decompSize);
                        firstPayload = payload;
                        firstMipW = mipW;
                        firstMipH = mipH;
                    }
                    else
                    {
                        ms.Position += byteCount;
                    }
                }
            }

            if (firstPayload == null || firstPayload.Length < 8) return null;

            // Optionales TEXS (Spritesheet-Frames für animierte Texturen/GIFs) am Ende der Datei lesen
            List<TexSpriteFrame>? frames = null;
            if ((flags & 4) != 0 && ms.Position + 12 < ms.Length)
                frames = TryReadTexs(br, ms);

            int outW = imgWidth > 0 ? imgWidth : (firstMipW > 0 ? firstMipW : texWidth);
            int outH = imgHeight > 0 ? imgHeight : (firstMipH > 0 ? firstMipH : texHeight);

            // 1) Container-Erkennung per Magic Bytes (funktioniert für PNG, JPG, GIF, WebP, BMP, MP4, WebM, DDS, TGA!)
            if (isVideoMp4 == 1 || (flags & 32) != 0 || IsMp4(firstPayload))
            {
                var name = stem + ".mp4";
                File.WriteAllBytes(Path.Combine(outDir, name), firstPayload);
                return new DecodedTex(name, Math.Max(outW, firstMipW), Math.Max(outH, firstMipH), IsVideo: true, frames);
            }
            if (IsWebm(firstPayload))
            {
                var name = stem + ".webm";
                File.WriteAllBytes(Path.Combine(outDir, name), firstPayload);
                return new DecodedTex(name, Math.Max(outW, firstMipW), Math.Max(outH, firstMipH), IsVideo: true, frames);
            }
            if (IsPng(firstPayload))
            {
                var name = stem + ".png";
                File.WriteAllBytes(Path.Combine(outDir, name), firstPayload);
                return new DecodedTex(name, Math.Max(outW, firstMipW), Math.Max(outH, firstMipH), IsVideo: false, frames);
            }
            if (IsJpeg(firstPayload))
            {
                var name = stem + ".jpg";
                File.WriteAllBytes(Path.Combine(outDir, name), firstPayload);
                return new DecodedTex(name, Math.Max(outW, firstMipW), Math.Max(outH, firstMipH), IsVideo: false, frames);
            }
            if (IsGif(firstPayload))
            {
                var name = stem + ".gif";
                File.WriteAllBytes(Path.Combine(outDir, name), firstPayload);
                return new DecodedTex(name, Math.Max(outW, firstMipW), Math.Max(outH, firstMipH), IsVideo: false, frames);
            }
            if (IsWebp(firstPayload))
            {
                var name = stem + ".webp";
                File.WriteAllBytes(Path.Combine(outDir, name), firstPayload);
                return new DecodedTex(name, Math.Max(outW, firstMipW), Math.Max(outH, firstMipH), IsVideo: false, frames);
            }
            if (IsBmp(firstPayload))
            {
                var name = stem + ".bmp";
                File.WriteAllBytes(Path.Combine(outDir, name), firstPayload);
                return new DecodedTex(name, Math.Max(outW, firstMipW), Math.Max(outH, firstMipH), IsVideo: false, frames);
            }
            if (IsDds(firstPayload))
            {
                var dds = TryDecodeDds(firstPayload, outDir, stem, frames);
                if (dds != null) return dds;
            }
            if (freeImgFmt == 17) // FreeImage FIF_TARGA (.tga)
            {
                var tga = TryDecodeTga(firstPayload, outDir, stem, frames);
                if (tga != null) return tga;
            }

            // 2) Roh- & Block-komprimierte GPU-Formate (RGBA8888, DXT5, DXT3, DXT1, RG88, R8)
            int w = firstMipW > 0 ? firstMipW : texWidth;
            int h = firstMipH > 0 ? firstMipH : texHeight;
            if (w <= 0 || h <= 0 || w > 8192 || h > 8192) return null;

            byte[]? rgba = format switch
            {
                0 when firstPayload.Length >= w * h * 4 => firstPayload,
                4 => DecodeDxt5(firstPayload, w, h),
                6 => DecodeDxt3(firstPayload, w, h),
                7 => DecodeDxt1(firstPayload, w, h),
                8 => DecodeRg88(firstPayload, w, h),
                9 => DecodeR8(firstPayload, w, h),
                _ => null
            };
            if (rgba == null) return null;

            int finalW = imgWidth > 0 && imgWidth <= w ? imgWidth : w;
            int finalH = imgHeight > 0 && imgHeight <= h ? imgHeight : h;
            var pngName = stem + ".png";
            SaveRgbaAsPng(rgba, w, h, finalW, finalH, Path.Combine(outDir, pngName));
            return new DecodedTex(pngName, finalW, finalH, IsVideo: false, frames);
        }
        catch
        {
            return null;
        }
    }

    static List<TexSpriteFrame>? TryReadTexs(BinaryReader br, MemoryStream ms)
    {
        try
        {
            var magic = ReadNullTermMagic(br);
            if (!magic.StartsWith("TEXS", StringComparison.Ordinal)) return null;
            int ver = int.TryParse(magic[4..], out var v) ? v : 1;
            int frameCount = br.ReadInt32();
            if (frameCount <= 0 || frameCount > 4096) return null;
            if (ver >= 3)
            {
                _ = br.ReadInt32(); // gifWidth
                _ = br.ReadInt32(); // gifHeight
            }
            var frames = new List<TexSpriteFrame>(frameCount);
            for (int i = 0; i < frameCount; i++)
            {
                if (ms.Position + 32 > ms.Length) break;
                int imgId = br.ReadInt32();
                float dur = br.ReadSingle();
                float x = br.ReadSingle();
                float y = br.ReadSingle();
                float w = br.ReadSingle();
                float wy = br.ReadSingle();
                float hx = br.ReadSingle();
                float h = br.ReadSingle();
                float fw = Math.Abs(w) > 0.5f ? Math.Abs(w) : Math.Abs(wy);
                float fh = Math.Abs(h) > 0.5f ? Math.Abs(h) : Math.Abs(hx);
                if (fw > 1 && fh > 1)
                    frames.Add(new TexSpriteFrame(imgId, Math.Clamp(dur, 0.016f, 5f), Math.Max(0, x), Math.Max(0, y), fw, fh));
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
            return new DecodedTex(name, w, h, IsVideo: false, frames);
        }
        catch { return null; }
    }

    static DecodedTex? TryDecodeTga(byte[] tga, string outDir, string stem, List<TexSpriteFrame>? frames)
    {
        try
        {
            if (tga.Length < 18) return null;
            int idLen = tga[0];
            int imgType = tga[2]; // 2=uncompressed RGB/RGBA, 10=RLE RGB/RGBA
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
            return new DecodedTex(name, w, h, IsVideo: false, frames);
        }
        catch { return null; }
    }

    static string ReadNullTermMagic(BinaryReader br)
    {
        var sb = new StringBuilder(8);
        for (int i = 0; i < 16; i++)
        {
            if (br.BaseStream.Position >= br.BaseStream.Length) break;
            byte b = br.ReadByte();
            if (b == 0) break;
            sb.Append((char)b);
        }
        return sb.ToString();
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

    static byte[] DecodeRg88(byte[] src, int w, int h)
    {
        var rgba = new byte[w * h * 4];
        int pxCount = Math.Min(w * h, src.Length / 2);
        for (int i = 0; i < pxCount; i++)
        {
            byte lum = src[i * 2];
            byte a = src[i * 2 + 1];
            int d = i * 4;
            rgba[d] = lum; rgba[d + 1] = lum; rgba[d + 2] = lum; rgba[d + 3] = a;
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

    // ---------- JSON Helfer für scene.json ----------
    static string? ReadStringProp(JsonElement obj, string name)
    {
        if (!obj.TryGetProperty(name, out var el)) return null;
        return ReadScalarOrValueString(el);
    }

    static string? ReadScalarOrValueString(JsonElement el)
    {
        if (el.ValueKind == JsonValueKind.String) return el.GetString();
        if (el.ValueKind == JsonValueKind.Object && el.TryGetProperty("value", out var v) && v.ValueKind == JsonValueKind.String)
            return v.GetString();
        return null;
    }

    static double ReadNumberProp(JsonElement obj, string name, double fallback)
    {
        if (!obj.TryGetProperty(name, out var el)) return fallback;
        if (el.ValueKind == JsonValueKind.Number && el.TryGetDouble(out var n)) return n;
        if (el.ValueKind == JsonValueKind.Object && el.TryGetProperty("value", out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out var vn))
            return vn;
        return fallback;
    }

    static (double X, double Y, double Z) ReadVec3Prop(JsonElement obj, string name, double dx, double dy, double dz)
    {
        var raw = ReadStringProp(obj, name);
        if (string.IsNullOrWhiteSpace(raw)) return (dx, dy, dz);
        var parts = raw.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        double x = parts.Length >= 1 && double.TryParse(parts[0], CultureInfo.InvariantCulture, out var vx) ? vx : dx;
        double y = parts.Length >= 2 && double.TryParse(parts[1], CultureInfo.InvariantCulture, out var vy) ? vy : dy;
        double z = parts.Length >= 3 && double.TryParse(parts[2], CultureInfo.InvariantCulture, out var vz) ? vz : dz;
        return (x, y, z);
    }

    static (double X, double Y) ReadVec2Prop(JsonElement obj, string name, double dx, double dy)
    {
        var raw = ReadStringProp(obj, name);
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
        // Auch # und % ersetzen, damit WPF-URIs und WebView2-VirtualHost-URLs niemals abgeschnitten werden
        var cleaned = new string(raw.Select(c => invalid.Contains(c) || c == '#' || c == '%' ? '_' : c).ToArray()).Trim().TrimEnd('.');
        if (cleaned.Length > 72) cleaned = cleaned[..72].Trim();
        return string.IsNullOrWhiteSpace(cleaned) ? "Wallpaper" : cleaned;
    }
}
