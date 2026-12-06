using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace FancyEngine;

/// <summary>
/// Lädt YouTube-Videos per yt-dlp + ffmpeg lokal als flüssiges H.264/AAC-MP4 in die Wallpaper-Bibliothek.
/// Unterstützt volle Tonspur, Fortschrittsanzeige und Offline-Wiedergabe ohne Browser-RAM-Verbrauch.
/// </summary>
public static partial class YouTubeWallpaper
{
    static readonly Regex ProgressRx = new(@"\[download\]\s+(\d+(?:\.\d+)?)%", RegexOptions.Compiled);
    static readonly Regex YouTubeRx = new(
        @"^https?://(?:www\.|m\.|music\.)?(?:youtube\.com/(?:watch\?[^\s]*v=|shorts/|live/|embed/)|youtu\.be/)([A-Za-z0-9_-]{6,})",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public static bool IsValidUrl(string? url) =>
        !string.IsNullOrWhiteSpace(url) && YouTubeRx.IsMatch(url.Trim());

    public static string? ExtractVideoId(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return null;
        var m = YouTubeRx.Match(url.Trim());
        return m.Success ? m.Groups[1].Value : null;
    }

    public static string? FindYtDlp() => FindExecutable("yt-dlp.exe",
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Microsoft\WinGet\Links\yt-dlp.exe"),
        Path.Combine(AppContext.BaseDirectory, "yt-dlp.exe"));

    public static string? FindFfmpegDir()
    {
        var ff = FindExecutable("ffmpeg.exe",
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Microsoft\WinGet\Links\ffmpeg.exe"),
            Path.Combine(AppContext.BaseDirectory, "ffmpeg.exe"));
        if (ff != null) return Path.GetDirectoryName(ff);

        // WinGet-Paketordner durchsuchen
        try
        {
            var pkgRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Microsoft\WinGet\Packages");
            if (Directory.Exists(pkgRoot))
            {
                var hit = Directory.EnumerateFiles(pkgRoot, "ffmpeg.exe", SearchOption.AllDirectories).FirstOrDefault();
                if (hit != null) return Path.GetDirectoryName(hit);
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

    public static async Task<(bool Ok, string? FilePath, string Message)> DownloadAsync(
        string url,
        string quality,
        IProgress<(double Percent, string Status)>? progress,
        CancellationToken ct)
    {
        url = url.Trim();
        if (!IsValidUrl(url))
            return (false, null, "Bitte einen gültigen YouTube-Link einfügen (youtube.com oder youtu.be).");

        var ytdlp = FindYtDlp();
        if (ytdlp == null)
            return (false, null, "yt-dlp wurde nicht gefunden. Installiere es kurz per „winget install yt-dlp.yt-dlp“.");

        var ffmpegDir = FindFfmpegDir();
        Directory.CreateDirectory(Config.WallpaperDir);

        int maxHeight = quality switch
        {
            "2160" => 2160,
            "1440" => 1440,
            _ => 1080
        };

        progress?.Report((2, "Video-Infos werden abgerufen …"));
        string? title = await FetchTitleAsync(ytdlp, url, ct);
        string videoId = ExtractVideoId(url) ?? Guid.NewGuid().ToString("N")[..8];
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

        // H.264 + AAC bevorzugt -> WPF MediaElement spielt direkt hardwarebeschleunigt mit Ton ab
        string fmt =
            $"bestvideo[height<={maxHeight}][vcodec^=avc1]+bestaudio[acodec^=mp4a]/" +
            $"best[height<={maxHeight}][ext=mp4]/" +
            $"bestvideo[height<={maxHeight}]+bestaudio/best";

        var args = new StringBuilder();
        args.Append("--no-playlist --newline --progress --no-warnings ");
        args.Append($"-f \"{fmt}\" ");
        args.Append("--merge-output-format mp4 ");
        if (!string.IsNullOrEmpty(ffmpegDir))
            args.Append($"--ffmpeg-location \"{ffmpegDir}\" ");
        args.Append($"-o \"{template}\" ");
        args.Append($"\"{url}\"");

        progress?.Report((5, $"Lade „{safeTitle}“ ({maxHeight}p) …"));

        var psi = new ProcessStartInfo(ytdlp, args.ToString())
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };

        var errBuf = new StringBuilder();
        using var proc = Process.Start(psi);
        if (proc == null)
            return (false, null, "yt-dlp konnte nicht gestartet werden.");

        using var reg = ct.Register(() => { try { if (!proc.HasExited) proc.Kill(true); } catch { } });

        var errTask = Task.Run(async () =>
        {
            while (await proc.StandardError.ReadLineAsync() is { } line)
                errBuf.AppendLine(line);
        }, CancellationToken.None);

        int phase = 0; // 0 = Video, 1 = Audio
        while (await proc.StandardOutput.ReadLineAsync() is { } line)
        {
            if (line.Contains("[Merger]", StringComparison.OrdinalIgnoreCase) ||
                line.Contains("Merging formats", StringComparison.OrdinalIgnoreCase))
            {
                progress?.Report((95, "Video & Ton werden zusammengefügt …"));
                continue;
            }
            if (line.Contains("Destination:", StringComparison.OrdinalIgnoreCase) && phase == 0)
            {
                // Zweite Destination = Audiospur
                if (line.Contains(".f", StringComparison.OrdinalIgnoreCase) && line.EndsWith(".m4a", StringComparison.OrdinalIgnoreCase))
                    phase = 1;
            }
            var m = ProgressRx.Match(line);
            if (m.Success && double.TryParse(m.Groups[1].Value, CultureInfo.InvariantCulture, out double pct))
            {
                double overall = phase == 0 ? 5 + pct * 0.78 : 83 + pct * 0.12;
                progress?.Report((Math.Clamp(overall, 5, 94),
                    phase == 0 ? $"Video wird geladen ({pct:0} %) …" : $"Tonspur wird geladen ({pct:0} %) …"));
            }
        }

        await proc.WaitForExitAsync(CancellationToken.None);
        await errTask;

        if (ct.IsCancellationRequested)
        {
            CleanupPartials(baseName);
            return (false, null, "Download abgebrochen.");
        }

        if (proc.ExitCode != 0 || !File.Exists(targetMp4))
        {
            // Eventuell anderes Containerformat entstanden -> finden
            var fallback = Directory.EnumerateFiles(Config.WallpaperDir, baseName + ".*")
                .FirstOrDefault(f => WallpaperEngine.IsVideo(f));
            if (proc.ExitCode == 0 && fallback != null)
            {
                progress?.Report((100, "Fertig!"));
                return (true, fallback, $"Geladen: {safeTitle}");
            }

            CleanupPartials(baseName);
            var err = errBuf.ToString().Trim();
            if (err.Length > 220) err = err[^220..];
            return (false, null, string.IsNullOrWhiteSpace(err) ? "Download fehlgeschlagen." : "Fehler: " + err);
        }

        progress?.Report((100, "Fertig! Wird als Hintergrund gesetzt …"));
        return (true, targetMp4, $"Geladen: {safeTitle}");
    }

    static async Task<string?> FetchTitleAsync(string ytdlp, string url, CancellationToken ct)
    {
        try
        {
            var psi = new ProcessStartInfo(ytdlp, $"--no-playlist --no-warnings --print title \"{url}\"")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                StandardOutputEncoding = Encoding.UTF8
            };
            using var p = Process.Start(psi);
            if (p == null) return null;
            using var reg = ct.Register(() => { try { if (!p.HasExited) p.Kill(true); } catch { } });
            var output = await p.StandardOutput.ReadToEndAsync();
            await p.WaitForExitAsync(ct);
            return output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.Trim();
        }
        catch { return null; }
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
