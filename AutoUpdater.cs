using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;

namespace FancyEngine;

/// <summary>
/// Prüft 30 Sekunden nach dem Start von FancyEngine automatisch auf neue GitHub-Releases
/// (Pikaswelt/FancyEngine) und aktualisiert die App im Hintergrund samt sauberem Neustart.
/// </summary>
public static class AutoUpdater
{
    const string LatestReleaseApi = "https://api.github.com/repos/Pikaswelt/FancyEngine/releases/latest";

    static readonly HttpClient Http = CreateClient();
    static int _busy;
    static bool _scheduled;

    public static Version CurrentVersion =>
        typeof(AutoUpdater).Assembly.GetName().Version is { } v
            ? new Version(v.Major, v.Minor, Math.Max(0, v.Build))
            : new Version(0, 5, 2);

    public static string CurrentVersionText => $"{CurrentVersion.Major}.{CurrentVersion.Minor}.{CurrentVersion.Build}";
    public static string Status { get; private set; } = "Bereit (prüft automatisch 30 s nach Start)";
    public static bool IsBusy => Volatile.Read(ref _busy) != 0;

    public static event Action? StatusChanged;

    static HttpClient CreateClient()
    {
        var c = new HttpClient { Timeout = TimeSpan.FromMinutes(3) };
        c.DefaultRequestHeaders.UserAgent.ParseAdd($"FancyEngine/{CurrentVersionText}");
        c.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        return c;
    }

    static void SetStatus(string text)
    {
        Status = text;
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

                // Falls gerade gesperrt: kurz warten, bis entsperrt ist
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
            SetStatus("Prüfe GitHub auf neue Version …");

            using var resp = await Http.GetAsync(LatestReleaseApi);
            if (!resp.IsSuccessStatusCode)
            {
                var msg = $"Update-Prüfung fehlgeschlagen (HTTP {(int)resp.StatusCode}).";
                SetStatus(msg);
                return (false, msg);
            }

            var json = await resp.Content.ReadAsStringAsync();
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            var tag = root.TryGetProperty("tag_name", out var tagEl) ? tagEl.GetString() : null;
            if (!TryParseTagVersion(tag, out var remoteVersion))
            {
                var msg = "Konnte Release-Version auf GitHub nicht lesen.";
                SetStatus(msg);
                return (false, msg);
            }

            if (remoteVersion <= CurrentVersion)
            {
                var msg = $"✓ Aktuell (v{CurrentVersionText}) · Stand {DateTime.Now:HH:mm}";
                SetStatus(msg);
                return (false, msg);
            }

            string remoteLabel = $"v{remoteVersion.Major}.{remoteVersion.Minor}.{remoteVersion.Build}";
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

            if (string.IsNullOrWhiteSpace(zipUrl))
            {
                var msg = $"Neue Version {remoteLabel} gefunden, aber kein .zip-Paket im Release enthalten.";
                SetStatus(msg);
                return (false, msg);
            }

            if (!autoInstall)
            {
                var msg = $"Neue Version {remoteLabel} verfügbar!";
                SetStatus(msg);
                return (false, msg);
            }

            // Herunterladen & entpacken
            var workDir = Path.Combine(Path.GetTempPath(), "FancyEngine-Update");
            try { if (Directory.Exists(workDir)) Directory.Delete(workDir, true); } catch { }
            Directory.CreateDirectory(workDir);

            var zipPath = Path.Combine(workDir, "update.zip");
            var stageDir = Path.Combine(workDir, "stage");

            SetStatus($"⬇ Lade Update {remoteLabel} herunter …");
            using (var dlResp = await Http.GetAsync(zipUrl, HttpCompletionOption.ResponseHeadersRead))
            {
                dlResp.EnsureSuccessStatusCode();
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
                            SetStatus($"⬇ Lade Update {remoteLabel} ({pct} %) …");
                        }
                    }
                }
            }

            SetStatus($"Entpacke Update {remoteLabel} …");
            ZipFile.ExtractToDirectory(zipPath, stageDir, overwriteFiles: true);

            if (!File.Exists(Path.Combine(stageDir, "FancyEngine.exe")))
            {
                var msg = $"Update {remoteLabel} abgebrochen: FancyEngine.exe fehlt im Paket.";
                SetStatus(msg);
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
                if exist "%DST%\StarterWallpapers" rmdir /S /Q "%DST%\StarterWallpapers" >NUL 2>&1
                xcopy "%SRC%\*" "%DST%\" /E /Y /Q >NUL
                start "" "{targetExe}" --no-boot
                timeout /t 2 /nobreak >NUL
                rmdir /S /Q "{workDir}" >NUL 2>&1
                """;
            await File.WriteAllTextAsync(batPath, script, Encoding.Default);

            SetStatus($"✓ Installiere {remoteLabel} und starte neu …");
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
            var msg = $"Update-Prüfung fehlgeschlagen: {ex.Message}";
            SetStatus(msg);
            return (false, msg);
        }
        finally
        {
            Interlocked.Exchange(ref _busy, 0);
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
