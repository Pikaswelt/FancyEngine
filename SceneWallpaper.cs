using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace FancyEngine;

/// <summary>
/// Entpackt Wallpaper-Engine-Szenen (scene.pkg / .tex mit LZ4 + DXT1/DXT5/RGBA + Audio) sowie Web-Wallpaper
/// in die FancyEngine-Bibliothek und erzeugt für Szenen einen GPU-beschleunigten, animierten HTML5-Szenen-Renderer.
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
        var safe = SanitizeDirName("Web - " + title);
        var dir = Path.Combine(Config.WallpaperDir, safe);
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
        CancellationToken ct)
    {
        Directory.CreateDirectory(Config.WallpaperDir);
        var targetDir = Path.Combine(Config.WallpaperDir, SanitizeDirName("WE - " + title));
        Directory.CreateDirectory(targetDir);

        string entryName;
        if (File.Exists(sourceFolderOrHtml))
        {
            var srcDir = Path.GetDirectoryName(sourceFolderOrHtml)!;
            entryName = Path.GetFileName(sourceFolderOrHtml);
            // Wenn es in einem eigenen Projektordner (mit project.json) liegt, ganzen Ordner kopieren; sonst nur die HTML-Datei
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
                var anyHtml = Directory.EnumerateFiles(targetDir, "*.htm*", SearchOption.TopDirectoryOnly).FirstOrDefault();
                if (anyHtml != null) entryName = Path.GetFileName(anyHtml);
            }
        }

        string? relPreview = CopyPreviewIfNeeded(previewFile, targetDir);
        var manifest = new WebWallpaperManifest
        {
            Type = "web",
            Title = title,
            Entry = entryName,
            Preview = relPreview
        };
        var manifestPath = Path.Combine(targetDir, ManifestFileName);
        await File.WriteAllTextAsync(manifestPath, JsonSerializer.Serialize(manifest, new JsonSerializerOptions { WriteIndented = true }), ct);
        return manifestPath;
    }

    /// <summary>
    /// Importiert eine Wallpaper-Engine-Szene (Ordner mit scene.pkg / project.json) in die Bibliothek:
    /// entpackt Texturen, Videos &amp; Sound aus scene.pkg und erzeugt eine animierte Parallax-/Partikel-Szene.
    /// </summary>
    public static async Task<string> ImportSceneAsync(
        string sourceFolder,
        string title,
        string? pkgRelative,
        string? previewFile,
        CancellationToken ct)
    {
        Directory.CreateDirectory(Config.WallpaperDir);
        var targetDir = Path.Combine(Config.WallpaperDir, SanitizeDirName("WE - " + title));
        Directory.CreateDirectory(targetDir);
        var assetsDir = Path.Combine(targetDir, "assets");
        Directory.CreateDirectory(assetsDir);

        string? pkgPath = null;
        if (!string.IsNullOrWhiteSpace(pkgRelative))
        {
            var candidate = Path.Combine(sourceFolder, pkgRelative.Replace('/', '\\').TrimStart('\\'));
            if (File.Exists(candidate)) pkgPath = candidate;
        }
        pkgPath ??= Directory.EnumerateFiles(sourceFolder, "*.pkg", SearchOption.TopDirectoryOnly).FirstOrDefault();

        var extractedImages = new List<(string RelPath, int Width, int Height, long Area)>();
        string? extractedVideoRel = null;
        string? extractedAudioRel = null;
        string clearColor = "#0b0d14";
        bool parallax = true;
        bool bloom = true;

        if (pkgPath != null && File.Exists(pkgPath))
        {
            await Task.Run(() =>
            {
                try
                {
                    var entries = ReadPkgEntries(pkgPath);
                    using var fs = new FileStream(pkgPath, FileMode.Open, FileAccess.Read, FileShare.Read);

                    // 1) scene.json auslesen (Farben, Parallax, Bloom)
                    var sceneJsonEntry = entries.FirstOrDefault(e => e.Name.Equals("scene.json", StringComparison.OrdinalIgnoreCase));
                    if (sceneJsonEntry != null)
                    {
                        var bytes = ReadSlice(fs, sceneJsonEntry.Offset, sceneJsonEntry.Length);
                        ParseSceneMeta(bytes, ref clearColor, ref parallax, ref bloom);
                    }

                    // 2) Eingebettete Audio-/Video-/Bild- & .tex-Dateien extrahieren
                    int imgIdx = 0;
                    foreach (var entry in entries)
                    {
                        if (ct.IsCancellationRequested) break;
                        var ext = Path.GetExtension(entry.Name).ToLowerInvariant();

                        if (ext is ".mp3" or ".ogg" or ".wav" && extractedAudioRel == null && entry.Length < 40 * 1024 * 1024)
                        {
                            var audioName = "ambient" + ext;
                            File.WriteAllBytes(Path.Combine(assetsDir, audioName), ReadSlice(fs, entry.Offset, entry.Length));
                            extractedAudioRel = "assets/" + audioName;
                        }
                        else if (ext == ".mp4" && extractedVideoRel == null && entry.Length < 250 * 1024 * 1024)
                        {
                            File.WriteAllBytes(Path.Combine(assetsDir, "scene_video.mp4"), ReadSlice(fs, entry.Offset, entry.Length));
                            extractedVideoRel = "assets/scene_video.mp4";
                        }
                        else if (ext is ".png" or ".jpg" or ".jpeg" or ".webp" && entry.Length > 2048 && extractedImages.Count < 8)
                        {
                            var raw = ReadSlice(fs, entry.Offset, entry.Length);
                            var outName = $"img_{++imgIdx}{ext}";
                            var outPath = Path.Combine(assetsDir, outName);
                            File.WriteAllBytes(outPath, raw);
                            if (TryReadImageDimensions(outPath, out int w, out int h) && w >= 256 && h >= 144)
                                extractedImages.Add(("assets/" + outName, w, h, (long)w * h));
                        }
                        else if (ext == ".tex" && entry.Length > 64 && entry.Length < 60 * 1024 * 1024 && extractedImages.Count < 8)
                        {
                            // Partikel-/Masken-Texturen überspringen, echte Layer-Texturen bevorzugen
                            if (entry.Name.Contains("particle", StringComparison.OrdinalIgnoreCase) ||
                                entry.Name.Contains("mask", StringComparison.OrdinalIgnoreCase) ||
                                entry.Name.Contains("noise", StringComparison.OrdinalIgnoreCase))
                                continue;

                            var texBytes = ReadSlice(fs, entry.Offset, entry.Length);
                            var decoded = TryDecodeTex(texBytes, assetsDir, $"tex_{++imgIdx}");
                            if (decoded != null)
                            {
                                if (decoded.IsVideo && extractedVideoRel == null)
                                    extractedVideoRel = "assets/" + decoded.FileName;
                                else if (!decoded.IsVideo && decoded.Width >= 320 && decoded.Height >= 180)
                                    extractedImages.Add(("assets/" + decoded.FileName, decoded.Width, decoded.Height, (long)decoded.Width * decoded.Height));
                            }
                        }
                    }
                }
                catch (Exception ex)
                {
                    Config.Log(ex);
                }
            }, ct);
        }

        // Auch nach Preview / animiertem GIF im Projektordner suchen
        string? relPreview = CopyPreviewIfNeeded(previewFile, targetDir);
        string? animGifRel = null;
        var gifPath = Path.Combine(sourceFolder, "preview.gif");
        if (File.Exists(gifPath))
        {
            File.Copy(gifPath, Path.Combine(assetsDir, "preview.gif"), true);
            animGifRel = "assets/preview.gif";
        }

        // Beste Haupt-Hintergrundebene + optionale Vordergrundebene auswählen
        var orderedLayers = extractedImages
            .OrderByDescending(i => i.Area)
            .Select(i => i.RelPath)
            .Distinct()
            .ToList();

        if (orderedLayers.Count == 0 && animGifRel != null)
            orderedLayers.Add(animGifRel);
        else if (orderedLayers.Count == 0 && relPreview != null)
            orderedLayers.Add(relPreview);

        // Falls noch kein Preview vorhanden war, das größte extrahierte Bild als Preview nehmen
        if (relPreview == null && orderedLayers.Count > 0)
            relPreview = orderedLayers[0];

        // Animierte HTML5-Szene (GPU-Parallax + Partikel + Bloom + Audio) generieren
        var html = BuildSceneHtml(title, clearColor, orderedLayers, extractedVideoRel, extractedAudioRel, parallax, bloom);
        await File.WriteAllTextAsync(Path.Combine(targetDir, "index.html"), html, Encoding.UTF8, ct);

        // project.json für Metadaten optional mitkopieren
        var srcProj = Path.Combine(sourceFolder, "project.json");
        if (File.Exists(srcProj))
            try { File.Copy(srcProj, Path.Combine(targetDir, "project.json"), true); } catch { }

        var manifest = new WebWallpaperManifest
        {
            Type = "scene",
            Title = title,
            Entry = "index.html",
            Preview = relPreview
        };
        var manifestPath = Path.Combine(targetDir, ManifestFileName);
        await File.WriteAllTextAsync(manifestPath, JsonSerializer.Serialize(manifest, new JsonSerializerOptions { WriteIndented = true }), ct);
        return manifestPath;
    }

    // ---------- HTML5 Scene Renderer ----------
    static string BuildSceneHtml(
        string title,
        string clearColor,
        List<string> layers,
        string? videoRel,
        string? audioRel,
        bool parallax,
        bool bloom)
    {
        var bgJson = JsonSerializer.Serialize(layers);
        var vidJson = JsonSerializer.Serialize(videoRel ?? "");
        var audJson = JsonSerializer.Serialize(audioRel ?? "");
        string safeTitle = System.Net.WebUtility.HtmlEncode(title);

        return $$"""
            <!DOCTYPE html>
            <html lang="de">
            <head>
            <meta charset="utf-8"/>
            <title>{{safeTitle}}</title>
            <style>
              * { margin: 0; padding: 0; box-sizing: border-box; }
              html, body { width: 100%; height: 100%; overflow: hidden; background: {{clearColor}}; }
              #stage { position: fixed; inset: 0; overflow: hidden; }
              .layer {
                position: absolute; inset: -4%; width: 108%; height: 108%;
                object-fit: cover; object-position: center;
                will-change: transform; user-select: none; pointer-events: none;
              }
              .layer.bg { animation: breathe 18s ease-in-out infinite alternate; }
              .layer.fg { opacity: 0.92; mix-blend-mode: screen; filter: {{(bloom ? "brightness(1.08) saturate(1.12)" : "none")}}; }
              @keyframes breathe {
                0%   { transform: scale(1.03) translate3d(-0.6%, -0.4%, 0); }
                100% { transform: scale(1.08) translate3d(0.6%, 0.4%, 0); }
              }
              #fx { position: fixed; inset: 0; width: 100%; height: 100%; pointer-events: none; }
              #vignette {
                position: fixed; inset: 0; pointer-events: none;
                background: radial-gradient(circle at 50% 50%, transparent 55%, rgba(0,0,0,0.38) 100%);
              }
            </style>
            </head>
            <body>
            <div id="stage"></div>
            <canvas id="fx"></canvas>
            <div id="vignette"></div>
            <script>
            (() => {
              const layers = {{bgJson}};
              const videoSrc = {{vidJson}};
              const audioSrc = {{audJson}};
              const useParallax = {{(parallax ? "true" : "false")}};
              const stage = document.getElementById('stage');
              const els = [];

              if (videoSrc) {
                const v = document.createElement('video');
                v.src = videoSrc; v.autoplay = true; v.loop = true; v.muted = window.__feMuted ?? true;
                v.playsInline = true; v.className = 'layer bg';
                stage.appendChild(v);
                els.push({ el: v, depth: 10 });
              } else if (layers.length > 0) {
                const bg = document.createElement('img');
                bg.src = layers[0]; bg.className = 'layer bg';
                stage.appendChild(bg);
                els.push({ el: bg, depth: 12 });
              }

              if (audioSrc) {
                const a = document.createElement('audio');
                a.src = audioSrc; a.autoplay = true; a.loop = true;
                a.muted = window.__feMuted ?? true;
                a.volume = window.__feVolume ?? 0.65;
                document.body.appendChild(a);
                a.play().catch(() => {});
              }

              // Sanftes Parallax
              let tx = 0, ty = 0, cx = 0, cy = 0;
              if (useParallax) {
                window.addEventListener('mousemove', e => {
                  tx = (e.clientX / window.innerWidth - 0.5) * 2;
                  ty = (e.clientY / window.innerHeight - 0.5) * 2;
                });
              }

              // GPU-Partikel (subtiler Szenen-Glow)
              const canvas = document.getElementById('fx');
              const ctx = canvas.getContext('2d');
              let w = 0, h = 0;
              const resize = () => { w = canvas.width = window.innerWidth; h = canvas.height = window.innerHeight; };
              window.addEventListener('resize', resize);
              resize();

              const particles = Array.from({ length: 34 }, () => ({
                x: Math.random() * w, y: Math.random() * h,
                r: 1.0 + Math.random() * 2.4,
                vx: (Math.random() - 0.5) * 0.25,
                vy: -0.15 - Math.random() * 0.35,
                a: 0.12 + Math.random() * 0.32,
                p: Math.random() * Math.PI * 2
              }));

              function tick(t) {
                cx += (tx - cx) * 0.04;
                cy += (ty - cy) * 0.04;
                if (useParallax && els.length > 0 && (Math.abs(cx) > 0.001 || Math.abs(cy) > 0.001)) {
                  const e = els[0];
                  e.el.style.marginLeft = (-cx * e.depth).toFixed(1) + 'px';
                  e.el.style.marginTop = (-cy * e.depth).toFixed(1) + 'px';
                }

                ctx.clearRect(0, 0, w, h);
                for (const p of particles) {
                  p.x += p.vx + Math.sin(t * 0.0007 + p.p) * 0.14;
                  p.y += p.vy;
                  if (p.y < -10) { p.y = h + 10; p.x = Math.random() * w; }
                  if (p.x < -10) p.x = w + 10;
                  if (p.x > w + 10) p.x = -10;
                  const pulse = 0.65 + 0.35 * Math.sin(t * 0.002 + p.p);
                  ctx.beginPath();
                  ctx.arc(p.x, p.y, p.r, 0, Math.PI * 2);
                  ctx.fillStyle = `rgba(255,255,255,${(p.a * pulse).toFixed(3)})`;
                  ctx.fill();
                }
                requestAnimationFrame(tick);
              }
              requestAnimationFrame(tick);
            })();
            </script>
            </body>
            </html>
            """;
    }

    // ---------- PKG Reader (PKGV0001..PKGV0022) ----------
    sealed record PkgEntry(string Name, long Offset, int Length);

    static List<PkgEntry> ReadPkgEntries(string pkgPath)
    {
        var entries = new List<PkgEntry>();
        using var fs = new FileStream(pkgPath, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var br = new BinaryReader(fs, Encoding.UTF8, leaveOpen: true);

        int verLen = br.ReadInt32();
        if (verLen < 4 || verLen > 32) return entries;
        var ver = Encoding.ASCII.GetString(br.ReadBytes(verLen));
        if (!ver.StartsWith("PKGV", StringComparison.Ordinal)) return entries;

        int count = br.ReadInt32();
        if (count <= 0 || count > 20000) return entries;

        var raw = new List<(string Name, int Offset, int Length)>(count);
        for (int i = 0; i < count; i++)
        {
            int nameLen = br.ReadInt32();
            if (nameLen <= 0 || nameLen > 1024) break;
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

    static void ParseSceneMeta(byte[] jsonBytes, ref string clearColor, ref bool parallax, ref bool bloom)
    {
        try
        {
            using var doc = JsonDocument.Parse(jsonBytes);
            if (!doc.RootElement.TryGetProperty("general", out var gen) || gen.ValueKind != JsonValueKind.Object) return;
            if (gen.TryGetProperty("clearcolor", out var cc) && cc.ValueKind == JsonValueKind.String)
            {
                var parts = (cc.GetString() ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length >= 3 &&
                    double.TryParse(parts[0], System.Globalization.CultureInfo.InvariantCulture, out var r) &&
                    double.TryParse(parts[1], System.Globalization.CultureInfo.InvariantCulture, out var g) &&
                    double.TryParse(parts[2], System.Globalization.CultureInfo.InvariantCulture, out var b))
                {
                    clearColor = $"#{(int)Math.Clamp(r * 255, 0, 255):X2}{(int)Math.Clamp(g * 255, 0, 255):X2}{(int)Math.Clamp(b * 255, 0, 255):X2}";
                }
            }
            if (gen.TryGetProperty("cameraparallax", out var cp) && cp.ValueKind is JsonValueKind.True or JsonValueKind.False)
                parallax = cp.GetBoolean();
            if (gen.TryGetProperty("bloom", out var bl) && bl.ValueKind is JsonValueKind.True or JsonValueKind.False)
                bloom = bl.GetBoolean();
        }
        catch { }
    }

    // ---------- TEX Decoder (TEXV/TEXI/TEXB + LZ4 + DXT1/DXT5/RGBA8888 + PNG/JPG/MP4) ----------
    sealed record DecodedTex(string FileName, int Width, int Height, bool IsVideo);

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
            _ = br.ReadInt32();          // flags
            int texWidth = br.ReadInt32();
            int texHeight = br.ReadInt32();
            int imgWidth = br.ReadInt32();
            int imgHeight = br.ReadInt32();
            _ = br.ReadInt32();          // unk

            var texb = ReadNullTermMagic(br);
            if (!texb.StartsWith("TEXB", StringComparison.Ordinal)) return null;
            int texbVer = int.TryParse(texb[4..], out var v) ? v : 1;

            int imageCount = br.ReadInt32();
            if (imageCount <= 0) return null;

            int freeImgFmt = -1;
            int isVideoMp4 = 0;
            if (texbVer >= 3) freeImgFmt = br.ReadInt32();
            if (texbVer >= 4) isVideoMp4 = br.ReadInt32();

            int mipCount = br.ReadInt32();
            if (mipCount <= 0) return null;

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
            if (byteCount <= 0 || ms.Position + byteCount > ms.Length) return null;
            var payload = br.ReadBytes(byteCount);

            if (isLz4 && decompSize > 0 && decompSize <= 64 * 1024 * 1024)
                payload = DecompressLz4Block(payload, decompSize);

            // Direkte Bild-/Video-Container erkennen (PNG, JPEG, WebP, MP4)
            if (isVideoMp4 == 1 || (payload.Length > 12 && payload[4] == 'f' && payload[5] == 't' && payload[6] == 'y' && payload[7] == 'p'))
            {
                var name = stem + ".mp4";
                File.WriteAllBytes(Path.Combine(outDir, name), payload);
                return new DecodedTex(name, Math.Max(imgWidth, mipW), Math.Max(imgHeight, mipH), IsVideo: true);
            }
            if (payload.Length > 8 && payload[0] == 0x89 && payload[1] == 0x50 && payload[2] == 0x4E && payload[3] == 0x47)
            {
                var name = stem + ".png";
                File.WriteAllBytes(Path.Combine(outDir, name), payload);
                return new DecodedTex(name, Math.Max(imgWidth, mipW), Math.Max(imgHeight, mipH), IsVideo: false);
            }
            if (payload.Length > 4 && payload[0] == 0xFF && payload[1] == 0xD8 && payload[2] == 0xFF)
            {
                var name = stem + ".jpg";
                File.WriteAllBytes(Path.Combine(outDir, name), payload);
                return new DecodedTex(name, Math.Max(imgWidth, mipW), Math.Max(imgHeight, mipH), IsVideo: false);
            }

            if (freeImgFmt != -1) return null;

            int w = mipW > 0 ? mipW : texWidth;
            int h = mipH > 0 ? mipH : texHeight;
            if (w <= 0 || h <= 0 || w > 8192 || h > 8192) return null;

            byte[]? rgba = format switch
            {
                0 when payload.Length >= w * h * 4 => payload,
                7 => DecodeDxt1(payload, w, h),
                4 => DecodeDxt5(payload, w, h),
                _ => null
            };
            if (rgba == null) return null;

            int outW = imgWidth > 0 && imgWidth <= w ? imgWidth : w;
            int outH = imgHeight > 0 && imgHeight <= h ? imgHeight : h;
            var pngName = stem + ".png";
            SaveRgbaAsPng(rgba, w, h, outW, outH, Path.Combine(outDir, pngName));
            return new DecodedTex(pngName, outW, outH, IsVideo: false);
        }
        catch
        {
            return null;
        }
    }

    static string ReadNullTermMagic(BinaryReader br)
    {
        var sb = new StringBuilder(8);
        for (int i = 0; i < 16; i++)
        {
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
                do { add = src[s++]; litLen += add; } while (add == 255 && s < src.Length);
            }
            if (litLen > 0)
            {
                int copy = Math.Min(litLen, Math.Min(src.Length - s, dstLen - d));
                Buffer.BlockCopy(src, s, dst, d, copy);
                s += copy;
                d += copy;
            }
            if (s >= src.Length || d >= dstLen) break;

            int offset = src[s] | (src[s + 1] << 8);
            s += 2;
            if (offset <= 0 || offset > d) break;

            int matchLen = (token & 0x0F) + 4;
            if ((token & 0x0F) == 15)
            {
                byte add;
                do { add = src[s++]; matchLen += add; } while (add == 255 && s < src.Length);
            }
            int matchPos = d - offset;
            for (int i = 0; i < matchLen && d < dstLen; i++)
                dst[d++] = dst[matchPos++];
        }
        return dst;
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
                    row[di] = rgba[si + 2];     // B
                    row[di + 1] = rgba[si + 1]; // G
                    row[di + 2] = rgba[si];     // R
                    row[di + 3] = rgba[si + 3]; // A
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

    static string? CopyPreviewIfNeeded(string? previewFile, string targetDir)
    {
        if (string.IsNullOrWhiteSpace(previewFile) || !File.Exists(previewFile)) return null;
        var ext = Path.GetExtension(previewFile).ToLowerInvariant();
        if (string.IsNullOrEmpty(ext)) ext = ".jpg";
        var destName = "preview" + ext;
        var dest = Path.Combine(targetDir, destName);
        if (!string.Equals(Path.GetFullPath(previewFile), Path.GetFullPath(dest), StringComparison.OrdinalIgnoreCase))
            File.Copy(previewFile, dest, true);
        return destName;
    }

    static async Task CopyDirectoryAsync(string sourceDir, string targetDir, CancellationToken ct)
    {
        foreach (var file in Directory.EnumerateFiles(sourceDir, "*", SearchOption.AllDirectories))
        {
            ct.ThrowIfCancellationRequested();
            var rel = Path.GetRelativePath(sourceDir, file);
            var dest = Path.Combine(targetDir, rel);
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            await using var src = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read, 131072, useAsync: true);
            await using var dst = new FileStream(dest, FileMode.Create, FileAccess.Write, FileShare.None, 131072, useAsync: true);
            await src.CopyToAsync(dst, 131072, ct);
        }
    }

    static string SanitizeDirName(string raw)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var cleaned = new string(raw.Select(c => invalid.Contains(c) ? '_' : c).ToArray()).Trim().TrimEnd('.');
        if (cleaned.Length > 72) cleaned = cleaned[..72].Trim();
        return string.IsNullOrWhiteSpace(cleaned) ? "Wallpaper" : cleaned;
    }
}
