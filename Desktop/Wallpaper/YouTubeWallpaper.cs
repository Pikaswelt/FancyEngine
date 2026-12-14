using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace FancyEngine;

/// <summary>
/// Lädt YouTube-Videos per yt-dlp + ffmpeg lokal als flüssiges H.264/AAC-MP4 in die Wallpaper-Bibliothek.
/// Unterstützt automatischen yt-dlp-Download, Player-Client-Fallbacks, volle Tonspur und Fortschrittsanzeige.
/// </summary>
public static partial class YouTubeWallpaper
{
    const string YtDlpReleaseUrl = "https://github.com/yt-dlp/yt-dlp/releases/latest/download/yt-dlp.exe";

    static readonly Regex ProgressRx = new(@"\[download\]\s+(\d+(?:\.\d+)?)%", RegexOptions.Compiled);
    static readonly Regex YouTubeRx = new(
        @"^https?://(?:www\.|m\.|music\.)?(?:youtube(?:-nocookie)?\.com/(?:watch\?[^\s]*v=|shorts/|live/|embed/)|youtu\.be/)([A-Za-z0-9_-]{6,})",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    static readonly HttpClient ToolHttp = CreateToolHttp();

    static HttpClient CreateToolHttp()
    {
        var c = new HttpClient { Timeout = TimeSpan.FromMinutes(3) };
        c.DefaultRequestHeaders.UserAgent.ParseAdd("FancyEngine/1.0");
        return c;
    }

    static string ToolsDir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "FancyEngine", "tools");

    public static string NormalizeUrl(string? url)
    {
        var s = (url ?? "").Trim();
        if (string.IsNullOrEmpty(s)) return "";
        if (!s.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
            !s.StartsWith("https://", StringComparison.OrdinalIgnoreCase) &&
            (s.StartsWith("youtube.", StringComparison.OrdinalIgnoreCase) ||
             s.StartsWith("www.youtube", StringComparison.OrdinalIgnoreCase) ||
             s.StartsWith("m.youtube", StringComparison.OrdinalIgnoreCase) ||
             s.StartsWith("music.youtube", StringComparison.OrdinalIgnoreCase) ||
             s.StartsWith("youtu.be/", StringComparison.OrdinalIgnoreCase)))
        {
            s = "https://" + s;
        }
        return s;
    }

    public static bool IsValidUrl(string? url)
    {
        var norm = NormalizeUrl(url);
        return !string.IsNullOrEmpty(norm) && YouTubeRx.IsMatch(norm);
    }

    public static string? ExtractVideoId(string? url)
    {
        var norm = NormalizeUrl(url);
        if (string.IsNullOrEmpty(norm)) return null;
        var m = YouTubeRx.Match(norm);
        return m.Success ? m.Groups[1].Value : null;
    }

    public static string? FindYtDlp() => FindExecutableInCommonLocations("yt-dlp.exe");

    public static string? FindFfmpegDir()
    {
        var ff = FindExecutableInCommonLocations("ffmpeg.exe");
        return ff != null ? Path.GetDirectoryName(ff) : null;
    }

    static string? FindExecutableInCommonLocations(string name)
    {
        var localApp = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var userProf = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var progData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);

        var hit = FindExecutable(name,
            Path.Combine(ToolsDir, name),
            Path.Combine(AppContext.BaseDirectory, name),
            Path.Combine(localApp, @"Microsoft\WinGet\Links", name),
            Path.Combine(userProf, @"scoop\shims", name),
            Path.Combine(progData, @"chocolatey\bin", name));
        if (hit != null) return hit;

        try
        {
            var pkgRoot = Path.Combine(localApp, @"Microsoft\WinGet\Packages");
            if (Directory.Exists(pkgRoot))
            {
                var pkgHit = Directory.EnumerateFiles(pkgRoot, name, SearchOption.AllDirectories).FirstOrDefault();
                if (pkgHit != null) return pkgHit;
            }
        }
        catch { }
        return null;
    }

    static string? FindExecutable(string name, params string[] extras)
    {
        foreach (var e in extras)
            if (!string.IsNullOrWhiteSpace(e) && File.Exists(e)) return e;

        var pathEnv = Environment.GetEnvironmentVariable("PATH") ?? "";
        foreach (var dir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                var candidate = Path.Combine(dir.Trim().Trim('"'), name);
                if (File.Exists(candidate)) return candidate;
            }
            catch { }
        }
        return null;
    }

    static async Task<string?> EnsureYtDlpAsync(IProgress<(double Percent, string Status)>? progress, CancellationToken ct)
    {
        var existing = FindYtDlp();
        if (existing != null) return existing;

        string? tmp = null;
        try
        {
            Directory.CreateDirectory(ToolsDir);
            var target = Path.Combine(ToolsDir, "yt-dlp.exe");
            tmp = target + "." + Guid.NewGuid().ToString("N")[..6] + ".tmp";
            progress?.Report((2, "Lade yt-dlp einmalig herunter …"));

            using var resp = await ToolHttp.GetAsync(YtDlpReleaseUrl, HttpCompletionOption.ResponseHeadersRead, ct);
            if (!resp.IsSuccessStatusCode) return null;

            await using (var src = await resp.Content.ReadAsStreamAsync(ct))
            await using (var dst = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None, 131072, useAsync: true))
            {
                await src.CopyToAsync(dst, 131072, ct);
            }

            if (new FileInfo(tmp).Length < 500_000)
            {
                try { File.Delete(tmp); } catch { }
                return null;
            }
            File.Move(tmp, target, overwrite: true);
            return target;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            Config.Log(ex);
            return null;
        }
        finally
        {
            if (!string.IsNullOrEmpty(tmp))
                try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
        }
    }

    public static async Task<(bool Ok, string? FilePath, string Message)> DownloadAsync(
        string url,
        string quality,
        IProgress<(double Percent, string Status)>? progress,
        CancellationToken ct)
    {
        url = NormalizeUrl(url);
        if (!IsValidUrl(url))
            return (false, null, "Bitte einen gültigen YouTube-Link einfügen (youtube.com oder youtu.be).");

        string? ytdlp;
        try
        {
            ytdlp = await EnsureYtDlpAsync(progress, ct);
        }
        catch (OperationCanceledException)
        {
            return (false, null, "Download abgebrochen.");
        }
        if (ytdlp == null)
            return (false, null, "yt-dlp konnte nicht gefunden oder geladen werden.");

        var ffmpegDir = FindFfmpegDir();
        Directory.CreateDirectory(Config.WallpaperDir);

        int maxHeight = quality switch
        {
            "2160" => 2160,
            "1440" => 1440,
            _ => 1080
        };

        string videoId = ExtractVideoId(url) ?? Guid.NewGuid().ToString("N")[..8];
        progress?.Report((3, "Video-Infos werden abgerufen …"));
        string? title = await FetchTitleAsync(ytdlp, url, videoId, ct);
        string safeTitle = SanitizeFileName(string.IsNullOrWhiteSpace(title) ? "YouTube Video" : title);
        if (safeTitle.Length > 52) safeTitle = safeTitle[..52].Trim();

        string baseName = $"YT - {safeTitle} [{videoId}]";
        string targetMp4 = Path.Combine(Config.WallpaperDir, baseName + ".mp4");
        string template = Path.Combine(Config.WallpaperDir, baseName + ".%(ext)s");

        // Bereits geladen? Sofort verwenden!
        if (File.Exists(targetMp4) && new FileInfo(targetMp4).Length > 100_000)
        {
            progress?.Report((100, "Bereits in deiner Bibliothek – wird aktiviert …"));
            return (true, targetMp4, $"Geladen: {safeTitle}");
        }

        // Ohne ffmpeg keine getrennten bestvideo+bestaudio-Streams anfordern (Merger würde fehlschlagen!)
        string fmt = !string.IsNullOrEmpty(ffmpegDir)
            ? $"bestvideo[height<={maxHeight}][vcodec^=avc1]+bestaudio[acodec^=mp4a]/" +
              $"bestvideo[height<={maxHeight}]+bestaudio/" +
              $"best[height<={maxHeight}][ext=mp4]/best[height<={maxHeight}]/best"
            : $"best[height<={maxHeight}][ext=mp4]/best[height<={maxHeight}]/best[ext=mp4]/best";

        progress?.Report((5, $"Lade „{safeTitle}“ ({maxHeight}p) …"));

        var (exitCode, errText) = await RunYtDlpDownloadAsync(ytdlp, ffmpegDir, fmt, template, url, useFallbackClients: false, progress, ct);
        if (ct.IsCancellationRequested)
        {
            CleanupPartials(baseName);
            return (false, null, "Download abgebrochen.");
        }

        var produced = FindProducedVideo(baseName, targetMp4);
        if (exitCode != 0 || produced == null)
        {
            CleanupPartials(baseName);
            progress?.Report((6, "Versuche alternativen YouTube-Client …"));
            (exitCode, errText) = await RunYtDlpDownloadAsync(ytdlp, ffmpegDir, fmt, template, url, useFallbackClients: true, progress, ct);
            if (ct.IsCancellationRequested)
            {
                CleanupPartials(baseName);
                return (false, null, "Download abgebrochen.");
            }
            produced = FindProducedVideo(baseName, targetMp4);
        }

        if ((exitCode != 0 || produced == null) && !ct.IsCancellationRequested)
        {
            CleanupPartials(baseName);
            if (await TrySelfUpdateYtDlpAsync(ytdlp, progress, ct))
            {
                progress?.Report((6, "Lade Video mit aktualisiertem yt-dlp …"));
                (exitCode, errText) = await RunYtDlpDownloadAsync(ytdlp, ffmpegDir, fmt, template, url, useFallbackClients: true, progress, ct);
                produced = FindProducedVideo(baseName, targetMp4);
            }
        }

        if (ct.IsCancellationRequested)
        {
            CleanupPartials(baseName);
            return (false, null, "Download abgebrochen.");
        }

        if (exitCode == 0 && produced != null)
        {
            progress?.Report((100, "Fertig! Wird als Hintergrund gesetzt …"));
            return (true, produced, $"Geladen: {safeTitle}");
        }

        CleanupPartials(baseName);
        var cleanErr = ExtractBestErrorLine(errText);
        return (false, null, string.IsNullOrWhiteSpace(cleanErr) ? "Download fehlgeschlagen." : "Fehler: " + cleanErr);
    }

    static string? FindProducedVideo(string baseName, string targetMp4)
    {
        if (File.Exists(targetMp4) && new FileInfo(targetMp4).Length > 50_000)
            return targetMp4;
        try
        {
            return Directory.EnumerateFiles(Config.WallpaperDir, baseName + ".*")
                .FirstOrDefault(f => WallpaperEngine.IsVideo(f) && new FileInfo(f).Length > 50_000);
        }
        catch { return null; }
    }

    static async Task<(int ExitCode, string StdErr)> RunYtDlpDownloadAsync(
        string ytdlp,
        string? ffmpegDir,
        string fmt,
        string template,
        string url,
        bool useFallbackClients,
        IProgress<(double Percent, string Status)>? progress,
        CancellationToken ct)
    {
        var psi = new ProcessStartInfo(ytdlp)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        psi.ArgumentList.Add("--no-playlist");
        psi.ArgumentList.Add("--newline");
        psi.ArgumentList.Add("--progress");
        psi.ArgumentList.Add("--no-warnings");
        psi.ArgumentList.Add("--ignore-config");
        if (useFallbackClients)
        {
            psi.ArgumentList.Add("--extractor-args");
            psi.ArgumentList.Add("youtube:player_client=android_vr,android,tv,web");
            psi.ArgumentList.Add("--force-ipv4");
        }
        psi.ArgumentList.Add("-f");
        psi.ArgumentList.Add(fmt);
        if (!string.IsNullOrEmpty(ffmpegDir))
        {
            psi.ArgumentList.Add("--merge-output-format");
            psi.ArgumentList.Add("mp4");
            psi.ArgumentList.Add("--ffmpeg-location");
            psi.ArgumentList.Add(ffmpegDir);
        }
        psi.ArgumentList.Add("-o");
        psi.ArgumentList.Add(template);
        psi.ArgumentList.Add(url);

        var errBuf = new StringBuilder();
        using var proc = Process.Start(psi);
        if (proc == null)
            return (-1, "yt-dlp konnte nicht gestartet werden.");

        using var reg = ct.Register(() => { try { if (!proc.HasExited) proc.Kill(true); } catch { } });

        var errTask = Task.Run(async () =>
        {
            while (await proc.StandardError.ReadLineAsync() is { } line)
                errBuf.AppendLine(line);
        }, CancellationToken.None);

        int destCount = 0;
        while (await proc.StandardOutput.ReadLineAsync() is { } line)
        {
            if (line.Contains("[Merger]", StringComparison.OrdinalIgnoreCase) ||
                line.Contains("Merging formats", StringComparison.OrdinalIgnoreCase))
            {
                progress?.Report((95, "Video & Ton werden zusammengefügt …"));
                continue;
            }
            if (line.Contains("Destination:", StringComparison.OrdinalIgnoreCase))
            {
                destCount++;
                continue;
            }
            var m = ProgressRx.Match(line);
            if (m.Success && double.TryParse(m.Groups[1].Value, CultureInfo.InvariantCulture, out double pct))
            {
                bool isAudio = destCount >= 2;
                double overall = !isAudio ? 5 + pct * 0.78 : 83 + pct * 0.12;
                progress?.Report((Math.Clamp(overall, 5, 94),
                    !isAudio ? $"Video wird geladen ({pct:0} %) …" : $"Tonspur wird geladen ({pct:0} %) …"));
            }
        }

        await proc.WaitForExitAsync(CancellationToken.None);
        await errTask;
        return (proc.ExitCode, errBuf.ToString());
    }

    static async Task<bool> TrySelfUpdateYtDlpAsync(string ytdlp, IProgress<(double Percent, string Status)>? progress, CancellationToken ct)
    {
        try
        {
            progress?.Report((4, "Aktualisiere yt-dlp …"));
            var psi = new ProcessStartInfo(ytdlp)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            psi.ArgumentList.Add("-U");
            using var p = Process.Start(psi);
            if (p == null) return false;
            using var reg = ct.Register(() => { try { if (!p.HasExited) p.Kill(true); } catch { } });
            _ = p.StandardOutput.ReadToEndAsync();
            _ = p.StandardError.ReadToEndAsync();
            await p.WaitForExitAsync(ct);
            return p.ExitCode == 0;
        }
        catch { return false; }
    }

    static async Task<string?> FetchTitleAsync(string ytdlp, string url, string videoId, CancellationToken ct)
    {
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(4));
            var oembedUrl = $"https://www.youtube.com/oembed?url={Uri.EscapeDataString("https://www.youtube.com/watch?v=" + videoId)}&format=json";
            using var resp = await ToolHttp.GetAsync(oembedUrl, cts.Token);
            if (resp.IsSuccessStatusCode)
            {
                using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(cts.Token));
                if (doc.RootElement.TryGetProperty("title", out var te) && te.ValueKind == JsonValueKind.String)
                {
                    var t = te.GetString()?.Trim();
                    if (!string.IsNullOrWhiteSpace(t)) return t;
                }
            }
        }
        catch { }

        try
        {
            using var procCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            procCts.CancelAfter(TimeSpan.FromSeconds(15));
            var psi = new ProcessStartInfo(ytdlp)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                StandardOutputEncoding = Encoding.UTF8
            };
            psi.ArgumentList.Add("--no-playlist");
            psi.ArgumentList.Add("--no-warnings");
            psi.ArgumentList.Add("--print");
            psi.ArgumentList.Add("title");
            psi.ArgumentList.Add(url);
            using var p = Process.Start(psi);
            if (p == null) return null;
            using var reg = procCts.Token.Register(() => { try { if (!p.HasExited) p.Kill(true); } catch { } });
            var output = await p.StandardOutput.ReadToEndAsync(procCts.Token);
            await p.WaitForExitAsync(procCts.Token);
            return output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.Trim();
        }
        catch { return null; }
    }

    static string ExtractBestErrorLine(string errText)
    {
        if (string.IsNullOrWhiteSpace(errText)) return "";
        var lines = errText.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        var errLine = lines.LastOrDefault(l => l.Contains("ERROR:", StringComparison.OrdinalIgnoreCase)) ?? lines.LastOrDefault() ?? "";
        errLine = errLine.Trim();
        return errLine.Length > 220 ? errLine[..220] + "…" : errLine;
    }

    static void CleanupPartials(string baseName)
    {
        try
        {
            foreach (var f in Directory.EnumerateFiles(Config.WallpaperDir, baseName + ".*"))
                try { File.Delete(f); } catch { }
        }
        catch { }
    }

    static string SanitizeFileName(string name)
    {
        var bad = Path.GetInvalidFileNameChars();
        var sb = new StringBuilder(name.Length);
        foreach (var ch in name)
            sb.Append(Array.IndexOf(bad, ch) >= 0 ? '_' : ch);
        return Regex.Replace(sb.ToString().Trim(), @"\s+", " ");
    }
}
