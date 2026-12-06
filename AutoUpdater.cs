using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;

namespace FancyEngine;

/// <summary>
/// Prüft 30 Sekunden nach dem Start von FancyEngine automatisch auf neue GitHub-Releases
/// (Pikaswelt/FancyEngine) und aktualisiert die App im Hintergrund samt sauberem Neustart.
/// Nutzt primär den GitHub-Redirect (/releases/latest, ohne API-Rate-Limit) mit API-Fallback.
/// </summary>
public static class AutoUpdater
{
    const string RepoSlug = "Pikaswelt/FancyEngine";
    const string LatestRedirectUrl = $"https://github.com/{RepoSlug}/releases/latest";
    const string LatestReleaseApi = $"https://api.github.com/repos/{RepoSlug}/releases/latest";
    const string DefaultZipAsset = "FancyEngine-win-x64.zip";

    static readonly Regex TagFromUrlRx = new(@"/releases/tag/([^/?#]+)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    static readonly HttpClient Http = CreateClient(allowAutoRedirect: true);
    static readonly HttpClient NoRedirectHttp = CreateClient(allowAutoRedirect: false);

    static int _busy;
    static bool _scheduled;

    public static Version CurrentVersion =>
        typeof(AutoUpdater).Assembly.GetName().Version is { } v
            ? new Version(v.Major, v.Minor, Math.Max(0, v.Build))
            : new Version(0, 5, 4);

    public static string CurrentVersionText => $"{CurrentVersion.Major}.{CurrentVersion.Minor}.{CurrentVersion.Build}";
    public static string Status { get; private set; } = "Bereit (prüft automatisch 30 s nach Start)";
    public static bool LastCheckFailed { get; private set; }
    public static bool IsBusy => Volatile.Read(ref _busy) != 0;

    public static event Action? StatusChanged;

    static HttpClient CreateClient(bool allowAutoRedirect)
    {
        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = allowAutoRedirect,
            AutomaticDecompression = DecompressionMethods.All,
            UseProxy = true,
            PooledConnectionLifetime = TimeSpan.FromMinutes(2)
        };
        var c = new HttpClient(handler) { Timeout = TimeSpan.FromMinutes(3) };
        c.DefaultRequestHeaders.UserAgent.ParseAdd($"FancyEngine/{CurrentVersionText}");
        c.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        return c;
    }

    static void NotifyStatus(string text, bool isError = false)
    {
        Status = text;
        LastCheckFailed = isError;
        Application.Current?.Dispatcher.BeginInvoke(() => StatusChanged?.Invoke());
    }

    static void NotifyStateChanged()
    {
        Application.Current?.Dispatcher.BeginInvoke(() => StatusChanged?.Invoke());
    }

    /// <summary>Plant die automatische Update-Prüfung genau 30 Sekunden nach dem Start von FancyEngine.</summary>
    public static void ScheduleAutoCheck()
    {
        if (_scheduled || Preview.Active) return;
        _scheduled = true;

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(30));
                if (App.Exiting || !Config.Current.AutoUpdateEnabled) return;

                for (int i = 0; i < 60 && !App.Exiting; i++)
                {
                    bool locked = false;
                    Application.Current?.Dispatcher.Invoke(() => locked = App.Current.IsLocked);
                    if (!locked) break;
                    await Task.Delay(TimeSpan.FromSeconds(5));
                }
                if (App.Exiting || !Config.Current.AutoUpdateEnabled) return;

                await CheckAndUpdateAsync(autoInstall: true);
            }
            catch (Exception ex) { Config.Log(ex); }
        });
    }

    /// <summary>Prüft GitHub auf ein neueres Release und installiert es automatisch (falls vorhanden).</summary>
    public static async Task<(bool Updated, string Message)> CheckAndUpdateAsync(bool autoInstall = true)
    {
        if (Interlocked.Exchange(ref _busy, 1) != 0)
            return (false, Status);

        try
        {
            NotifyStatus("Prüfe GitHub auf neue Version …");

            var (ok, tag, remoteVersion, zipUrl, errMsg) = await ResolveLatestReleaseAsync();
            if (!ok || remoteVersion == null)
            {
                var msg = errMsg ?? "GitHub ist gerade nicht erreichbar.";
                NotifyStatus(msg, isError: true);
                return (false, msg);
            }

            if (remoteVersion <= CurrentVersion)
            {
                var msg = $"✓ Aktuell (v{CurrentVersionText}) · Geprüft {DateTime.Now:HH:mm}";
                NotifyStatus(msg, isError: false);
                return (false, msg);
            }

            string remoteLabel = $"v{remoteVersion.Major}.{remoteVersion.Minor}.{remoteVersion.Build}";
            if (string.IsNullOrWhiteSpace(zipUrl))
                zipUrl = $"https://github.com/{RepoSlug}/releases/download/{Uri.EscapeDataString(tag!)}/{DefaultZipAsset}";

            if (!autoInstall)
            {
                var msg = $"Neue Version {remoteLabel} verfügbar!";
                NotifyStatus(msg, isError: false);
                return (false, msg);
            }

            var workDir = Path.Combine(Path.GetTempPath(), "FancyEngine-Update");
            try { if (Directory.Exists(workDir)) Directory.Delete(workDir, true); } catch { }
            Directory.CreateDirectory(workDir);

            var zipPath = Path.Combine(workDir, "update.zip");
            var stageDir = Path.Combine(workDir, "stage");

            NotifyStatus($"⬇ Lade Update {remoteLabel} herunter …");
            using (var dlResp = await Http.GetAsync(zipUrl, HttpCompletionOption.ResponseHeadersRead))
            {
                if (!dlResp.IsSuccessStatusCode)
                {
                    var msg = $"Download von {remoteLabel} fehlgeschlagen (HTTP {(int)dlResp.StatusCode}).";
                    NotifyStatus(msg, isError: true);
                    return (false, msg);
                }

                var totalBytes = dlResp.Content.Headers.ContentLength ?? -1L;
                await using var src = await dlResp.Content.ReadAsStreamAsync();
                await using var dst = new FileStream(zipPath, FileMode.Create, FileAccess.Write, FileShare.None, 262144, useAsync: true);
                var buf = new byte[262144];
                long readTotal = 0;
                int lastPct = -1;
                int n;
                while ((n = await src.ReadAsync(buf)) > 0)
                {
                    await dst.WriteAsync(buf.AsMemory(0, n));
                    readTotal += n;
                    if (totalBytes > 0)
                    {
                        int pct = (int)Math.Clamp(readTotal * 100 / totalBytes, 0, 100);
                        if (pct != lastPct && pct % 5 == 0)
                        {
                            lastPct = pct;
                            NotifyStatus($"⬇ Lade Update {remoteLabel} ({pct} %) …");
                        }
                    }
                }
            }

            NotifyStatus($"Entpacke Update {remoteLabel} …");
            ZipFile.ExtractToDirectory(zipPath, stageDir, overwriteFiles: true);

            if (!File.Exists(Path.Combine(stageDir, "FancyEngine.exe")))
            {
                var msg = $"Update {remoteLabel} abgebrochen: FancyEngine.exe fehlt im Paket.";
                NotifyStatus(msg, isError: true);
                return (false, msg);
            }

            var targetDir = AppContext.BaseDirectory.TrimEnd('\\', '/');
            var targetExe = Path.Combine(targetDir, "FancyEngine.exe");
            var batPath = Path.Combine(workDir, "apply_update.bat");
            int pid = Environment.ProcessId;

            var script = $"""
                @echo off
                setlocal
                set "PID={pid}"
                set "SRC={stageDir}"
                set "DST={targetDir}"
                for /L %%i in (1,1,40) do (
                  tasklist /FI "PID eq %PID%" 2>NUL | find /I "%PID%" >NUL
                  if errorlevel 1 goto :apply
                  timeout /t 1 /nobreak >NUL
                )
                :apply
                timeout /t 1 /nobreak >NUL
                if exist "%DST%\StarterWallpapers" rmdir /S /Q "%DST%\StarterWallpapers" >NUL 2>&1
                robocopy "%SRC%" "%DST%" /E /IS /IT /R:5 /W:1 /NFL /NDL /NJH /NJS /NC /NS >NUL
                if errorlevel 8 xcopy "%SRC%\*" "%DST%\" /E /Y /Q >NUL
                start "" "{targetExe}" --no-boot
                timeout /t 2 /nobreak >NUL
                rmdir /S /Q "{workDir}" >NUL 2>&1
                """;
            await File.WriteAllTextAsync(batPath, script, new UTF8Encoding(false));

            NotifyStatus($"✓ Installiere {remoteLabel} und starte neu …");
            Process.Start(new ProcessStartInfo("cmd.exe", $"/c \"{batPath}\"")
            {
                CreateNoWindow = true,
                UseShellExecute = false,
                WindowStyle = ProcessWindowStyle.Hidden
            })?.Dispose();

            Application.Current?.Dispatcher.BeginInvoke(() => App.Current.Quit());
            return (true, $"Update {remoteLabel} wird installiert …");
        }
        catch (Exception ex)
        {
            Config.Log(ex);
            var msg = $"Update fehlgeschlagen: {ex.Message}";
            NotifyStatus(msg, isError: true);
            return (false, msg);
        }
        finally
        {
            Interlocked.Exchange(ref _busy, 0);
            NotifyStateChanged(); // Button garantiert wieder aktivieren!
        }
    }

    static async Task<(bool Ok, string? Tag, Version? Version, string? ZipUrl, string? Error)> ResolveLatestReleaseAsync()
    {
        // 1) Primär: GitHub-Redirect /releases/latest -> KEIN API-Rate-Limit!
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, LatestRedirectUrl);
            using var resp = await NoRedirectHttp.SendAsync(req, HttpCompletionOption.ResponseHeadersRead);
            var loc = resp.Headers.Location?.ToString();
            if (!string.IsNullOrWhiteSpace(loc))
            {
                var m = TagFromUrlRx.Match(loc);
                if (m.Success)
                {
                    var tag = Uri.UnescapeDataString(m.Groups[1].Value);
                    if (TryParseTagVersion(tag, out var ver))
                    {
                        var zipUrl = $"https://github.com/{RepoSlug}/releases/download/{Uri.EscapeDataString(tag)}/{DefaultZipAsset}";
                        return (true, tag, ver, zipUrl, null);
                    }
                }
            }
        }
        catch (Exception ex)
        {
            Config.Log(ex);
        }

        // 2) Fallback: GitHub REST API
        try
        {
            using var resp = await Http.GetAsync(LatestReleaseApi);
            if (!resp.IsSuccessStatusCode)
            {
                var msg = $"GitHub antwortet mit HTTP {(int)resp.StatusCode} ({resp.ReasonPhrase}).";
                Config.Log(new Exception("AutoUpdater API: " + msg));
                return (false, null, null, null, msg);
            }

            var json = await resp.Content.ReadAsStringAsync();
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            var tag = root.TryGetProperty("tag_name", out var tagEl) ? tagEl.GetString() : null;
            if (!TryParseTagVersion(tag, out var ver))
                return (false, null, null, null, "Konnte Release-Version auf GitHub nicht lesen.");

            string? zipUrl = null;
            if (root.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
            {
                foreach (var a in assets.EnumerateArray())
                {
                    var name = a.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "";
                    var dl = a.TryGetProperty("browser_download_url", out var u) ? u.GetString() : null;
                    if (!string.IsNullOrWhiteSpace(dl) && name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                    {
                        zipUrl = dl;
                        break;
                    }
                }
            }

            return (true, tag, ver, zipUrl, null);
        }
        catch (Exception ex)
        {
            Config.Log(ex);
            return (false, null, null, null, $"Keine Verbindung zu GitHub: {ex.Message}");
        }
    }

    static bool TryParseTagVersion(string? tag, out Version version)
    {
        version = new Version(0, 0, 0);
        if (string.IsNullOrWhiteSpace(tag)) return false;
        var clean = tag.Trim().TrimStart('v', 'V');
        var dash = clean.IndexOf('-');
        if (dash > 0) clean = clean[..dash];
        var parts = clean.Split('.');
        if (parts.Length < 2) return false;
        if (!int.TryParse(parts[0], out int maj) || !int.TryParse(parts[1], out int min)) return false;
        int patch = parts.Length >= 3 && int.TryParse(parts[2], out int p) ? p : 0;
        version = new Version(maj, min, patch);
        return true;
    }
}
