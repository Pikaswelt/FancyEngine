using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Xml.Linq;

namespace FancyEngine;

/// <summary>
/// Prüft 20 Sekunden nach dem Start und danach alle sechs Stunden automatisch auf neue GitHub-Releases
/// (Pikaswelt/FancyEngine) und fragt einmalig pro Sitzung per Popup, ob aktualisiert werden soll.
/// 3-stufige Erkennung: GitHub-Redirect (/releases/latest) + Releases-Atom-Feed (ohne API-Rate-Limit) + REST-API-Fallback.
/// </summary>
public static class AutoUpdater
{
    const string RepoSlug = "Pikaswelt/FancyEngine";
    const string LatestRedirectUrl = $"https://github.com/{RepoSlug}/releases/latest";
    const string ReleasesAtomUrl = $"https://github.com/{RepoSlug}/releases.atom";
    const string ReleasesListApi = $"https://api.github.com/repos/{RepoSlug}/releases?per_page=15";
    const string DefaultZipAsset = "FancyEngine-win-x64.zip";

    static readonly Regex TagFromUrlRx = new(@"/releases/tag/([^/?#""'<>\s]+)", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    // Getrennte Clients mit sauberen Accept-Headern (GitHub-Web / Atom / REST-API / CDN-Download)
    static readonly HttpClient WebNoRedirectHttp = CreateClient(allowAutoRedirect: false, accept: "text/html,application/xhtml+xml,*/*;q=0.8", timeoutMinutes: 1);
    static readonly HttpClient WebHttp = CreateClient(allowAutoRedirect: true, accept: "application/atom+xml,application/xml,text/html,*/*;q=0.8", timeoutMinutes: 1);
    static readonly HttpClient ApiHttp = CreateClient(allowAutoRedirect: true, accept: "application/vnd.github+json", timeoutMinutes: 1);
    static readonly HttpClient DownloadHttp = CreateClient(allowAutoRedirect: true, accept: "*/*", timeoutMinutes: 5);

    static int _busy;
    static bool _scheduled;
    static bool _promptedThisSession;
    static UpdatePromptWindow? _promptWindow;
    static CancellationTokenSource? _bgCts;

    public static Version CurrentVersion { get; } = ReadAssemblyVersion();
    public static string CurrentVersionText => FormatVersion(CurrentVersion);

    public static string Status { get; private set; } = "Bereit (prüft alle sechs Stunden automatisch)";
    public static bool LastCheckFailed { get; private set; }
    public static bool IsBusy => Volatile.Read(ref _busy) != 0;
    public static string? LatestFoundTag { get; private set; }
    public static Version? LatestFoundVersion { get; private set; }
    public static bool UpdateAvailable => LatestFoundVersion != null && CompareVersions(LatestFoundVersion, CurrentVersion) > 0;
    public static string LatestReleasePageUrl => !string.IsNullOrWhiteSpace(LatestFoundTag)
        ? $"https://github.com/{RepoSlug}/releases/tag/{Uri.EscapeDataString(LatestFoundTag)}"
        : $"https://github.com/{RepoSlug}/releases";

    public static event Action? StatusChanged;

    static Version ReadAssemblyVersion()
    {
        try
        {
            var asm = typeof(AutoUpdater).Assembly;
            var info = asm.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
            if (!string.IsNullOrWhiteSpace(info))
            {
                var plus = info.IndexOf('+');
                var clean = plus > 0 ? info[..plus] : info;
                if (TryParseTagVersion(clean, out var iv)) return iv;
            }
            if (asm.GetName().Version is { } v)
                return NormalizeVersion(v);
        }
        catch { }
        return new Version(0, 6, 21, 0);
    }

    static Version NormalizeVersion(Version v) =>
        new(Math.Max(0, v.Major), Math.Max(0, v.Minor), Math.Max(0, v.Build), Math.Max(0, v.Revision));

    static int CompareVersions(Version a, Version b) =>
        NormalizeVersion(a).CompareTo(NormalizeVersion(b));

    static string FormatVersion(Version v) =>
        v.Revision > 0 ? $"{v.Major}.{v.Minor}.{v.Build}.{v.Revision}" : $"{v.Major}.{v.Minor}.{Math.Max(0, v.Build)}";

    static HttpClient CreateClient(bool allowAutoRedirect, string accept, int timeoutMinutes)
    {
        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = allowAutoRedirect,
            AutomaticDecompression = DecompressionMethods.All,
            UseProxy = true,
            PooledConnectionLifetime = TimeSpan.FromMinutes(2),
            ConnectTimeout = TimeSpan.FromSeconds(15)
        };
        var c = new HttpClient(handler) { Timeout = TimeSpan.FromMinutes(timeoutMinutes) };
        c.DefaultRequestHeaders.UserAgent.ParseAdd("FancyEngine-Updater/1.0");
        c.DefaultRequestHeaders.Accept.ParseAdd(accept);
        c.DefaultRequestHeaders.CacheControl = new CacheControlHeaderValue { NoCache = true, NoStore = true };
        return c;
    }

    static void NotifyStatus(string text, bool isError = false)
    {
        Status = text;
        LastCheckFailed = isError;
        NotifyStateChanged();
    }

    static void NotifyStateChanged()
    {
        try
        {
            var app = Application.Current;
            if (app != null && !App.Exiting)
                app.Dispatcher.BeginInvoke(() => StatusChanged?.Invoke());
        }
        catch { }
    }

    /// <summary>Plant automatische Update-Prüfungen: 20 s nach Start und danach alle sechs Stunden (Popup einmalig pro Sitzung).</summary>
    public static void ScheduleAutoCheck()
    {
        if (_scheduled || Preview.Active) return;
        _scheduled = true;
        _bgCts = new CancellationTokenSource();
        var ct = _bgCts.Token;

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(20), ct);
                while (!App.Exiting && !ct.IsCancellationRequested)
                {
                    if (_promptedThisSession) break;

                    if (Config.Current.AutoUpdateEnabled)
                    {
                        for (int i = 0; i < 60 && !App.Exiting && !ct.IsCancellationRequested; i++)
                        {
                            bool locked = false;
                            try
                            {
                                var app = Application.Current;
                                if (app != null && !App.Exiting)
                                    await app.Dispatcher.InvokeAsync(() => locked = App.Current.IsLocked);
                            }
                            catch { break; }
                            if (!locked) break;
                            await Task.Delay(TimeSpan.FromSeconds(2), ct);
                        }

                        if (!App.Exiting && !ct.IsCancellationRequested && Config.Current.AutoUpdateEnabled && !_promptedThisSession)
                        {
                            await CheckAndUpdateAsync(autoInstall: false);
                            if (!App.Exiting && !ct.IsCancellationRequested && UpdateAvailable && !_promptedThisSession)
                            {
                                ShowUpdatePrompt();
                                break;
                            }
                        }
                    }

                    await Task.Delay(TimeSpan.FromHours(6), ct);
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { Config.Log(ex); }
        }, ct);
    }

    static void ShowUpdatePrompt()
    {
        try
        {
            var app = Application.Current;
            if (app == null || App.Exiting) return;
            app.Dispatcher.BeginInvoke(() =>
            {
                if (App.Exiting || _promptedThisSession || !UpdateAvailable) return;
                _promptedThisSession = true;
                if (_promptWindow != null) return;

                var win = new UpdatePromptWindow();
                _promptWindow = win;
                win.Closed += (_, _) => { if (ReferenceEquals(_promptWindow, win)) _promptWindow = null; };
                win.Show();
                win.Activate();
            });
        }
        catch (Exception ex) { Config.Log(ex); }
    }

    public static void Stop()
    {
        try { _bgCts?.Cancel(); _bgCts?.Dispose(); _bgCts = null; } catch { }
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
            if (!ok || remoteVersion == null || string.IsNullOrWhiteSpace(tag))
            {
                var msg = errMsg ?? "GitHub ist gerade nicht erreichbar.";
                NotifyStatus(msg, isError: true);
                return (false, msg);
            }

            LatestFoundTag = tag;
            LatestFoundVersion = remoteVersion;
            string remoteLabel = $"v{FormatVersion(remoteVersion)}";

            if (CompareVersions(remoteVersion, CurrentVersion) <= 0)
            {
                var msg = $"✓ Aktuell (Installiert: v{CurrentVersionText} · GitHub: {remoteLabel}) · Geprüft {DateTime.Now:HH:mm}";
                NotifyStatus(msg, isError: false);
                return (false, msg);
            }

            if (string.IsNullOrWhiteSpace(zipUrl))
                zipUrl = $"https://github.com/{RepoSlug}/releases/download/{Uri.EscapeDataString(tag)}/{DefaultZipAsset}";

            if (!autoInstall)
            {
                var msg = $"⬆ Neue Version {remoteLabel} verfügbar (installiert: v{CurrentVersionText})!";
                NotifyStatus(msg, isError: false);
                return (false, msg);
            }

            var workDir = Path.Combine(Path.GetTempPath(), $"FancyEngine-Update-{Guid.NewGuid():N}"[..28]);
            Directory.CreateDirectory(workDir);

            var zipPath = Path.Combine(workDir, "update.zip");
            var stageDir = Path.Combine(workDir, "stage");

            if (!IsAllowedUpdateUrl(zipUrl))
            {
                var msg = "Update-URL abgelehnt (nur HTTPS von GitHub erlaubt).";
                NotifyStatus(msg, isError: true);
                return (false, msg);
            }

            NotifyStatus($"⬇ Lade Update {remoteLabel} herunter …");
            HttpResponseMessage dlResp = await DownloadWithRetryAsync(zipUrl);
            if (!dlResp.IsSuccessStatusCode)
            {
                // Fallback: exakte ZIP-Asset-URL per Release-Tag-API auflösen (falls Dateiname abweicht)
                var apiAssetUrl = await TryResolveZipAssetFromApiAsync(tag);
                if (!string.IsNullOrWhiteSpace(apiAssetUrl) && IsAllowedUpdateUrl(apiAssetUrl) && !string.Equals(apiAssetUrl, zipUrl, StringComparison.OrdinalIgnoreCase))
                {
                    dlResp.Dispose();
                    zipUrl = apiAssetUrl;
                    dlResp = await DownloadWithRetryAsync(zipUrl);
                }
            }

            using (dlResp)
            {
                if (!dlResp.IsSuccessStatusCode)
                {
                    var hint = dlResp.StatusCode == HttpStatusCode.NotFound
                        ? " – Release-Paket wird evtl. noch gebaut"
                        : "";
                    var msg = $"Download von {remoteLabel} fehlgeschlagen (HTTP {(int)dlResp.StatusCode}{hint}).";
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
            ExtractZipSafely(zipPath, stageDir);

            // Falls das ZIP einen Unterordner enthält, automatisch den Ordner mit FancyEngine.exe finden
            var payloadDir = stageDir;
            if (!File.Exists(Path.Combine(payloadDir, "FancyEngine.exe")))
            {
                var foundExe = Directory.EnumerateFiles(stageDir, "FancyEngine.exe", SearchOption.AllDirectories).FirstOrDefault();
                if (foundExe != null)
                    payloadDir = Path.GetDirectoryName(foundExe)!;
            }

            if (!File.Exists(Path.Combine(payloadDir, "FancyEngine.exe")))
            {
                var msg = $"Update {remoteLabel} abgebrochen: FancyEngine.exe fehlt im Paket.";
                NotifyStatus(msg, isError: true);
                return (false, msg);
            }

            var targetDir = AppContext.BaseDirectory.TrimEnd('\\', '/');
            var targetExe = Path.Combine(targetDir, "FancyEngine.exe");
            var batPath = Path.Combine(workDir, "apply_update.bat");
            var logPath = Path.Combine(workDir, "update.log");
            int pid = Environment.ProcessId;

            // chcp 65001 garantiert korrekte Pfade bei Umlauten im Windows-Benutzernamen (ä/ö/ü/ß)
            var script = $"""
                @echo off
                chcp 65001 >NUL
                setlocal
                set "PID={pid}"
                set "SRC={payloadDir}"
                set "DST={targetDir}"
                set "LOG={logPath}"
                echo [%date% %time%] Starte Update auf {remoteLabel} > "%LOG%"
                for /L %%i in (1,1,45) do (
                  tasklist /FI "PID eq %PID%" 2>NUL | find /I "%PID%" >NUL
                  if errorlevel 1 goto :apply
                  ping -n 2 127.0.0.1 >NUL
                )
                taskkill /F /PID %PID% >NUL 2>&1
                :apply
                ping -n 2 127.0.0.1 >NUL
                if exist "%DST%\StarterWallpapers" rmdir /S /Q "%DST%\StarterWallpapers" >NUL 2>&1
                robocopy "%SRC%" "%DST%" /E /IS /IT /R:15 /W:1 /NFL /NDL /NJH /NJS /NC /NS >> "%LOG%" 2>&1
                if errorlevel 8 (
                  echo Robocopy Fehler %errorlevel%, versuche xcopy Fallback >> "%LOG%"
                  xcopy "%SRC%\*" "%DST%\" /E /Y /Q >> "%LOG%" 2>&1
                )
                echo [%date% %time%] Starte neue FancyEngine.exe >> "%LOG%"
                start "" "{targetExe}" --no-boot
                ping -n 4 127.0.0.1 >NUL
                rmdir /S /Q "{workDir}" >NUL 2>&1
                """;
            await File.WriteAllTextAsync(batPath, script, new UTF8Encoding(false));

            NotifyStatus($"✓ Installiere {remoteLabel} und starte neu …");
            Process.Start(new ProcessStartInfo("cmd.exe", $"/c \"\"{batPath}\"\"")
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
            NotifyStateChanged();
        }
    }

    sealed record ReleaseCandidate(string Tag, Version Version, string? ZipUrl);

    static async Task<(bool Ok, string? Tag, Version? Version, string? ZipUrl, string? Error)> ResolveLatestReleaseAsync()
    {
        var candidates = new List<ReleaseCandidate>();
        string? lastErr = null;
        long bust = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

        // 1) GitHub /releases/latest Redirect (KEIN API-Rate-Limit, liefert nur veröffentlichte Releases)
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, $"{LatestRedirectUrl}?_={bust}");
            using var resp = await WebNoRedirectHttp.SendAsync(req, HttpCompletionOption.ResponseHeadersRead);
            var loc = resp.Headers.Location?.ToString();
            if (!string.IsNullOrWhiteSpace(loc))
            {
                var m = TagFromUrlRx.Match(loc);
                if (m.Success)
                {
                    var tag = Uri.UnescapeDataString(m.Groups[1].Value);
                    if (TryParseTagVersion(tag, out var ver))
                        candidates.Add(new ReleaseCandidate(tag, ver, BuildDefaultZipUrl(tag)));
                }
            }
            else if (!resp.IsSuccessStatusCode && (int)resp.StatusCode is not (301 or 302 or 303 or 307 or 308))
            {
                lastErr = $"GitHub antwortet mit HTTP {(int)resp.StatusCode}.";
            }
        }
        catch (Exception ex)
        {
            lastErr = ex.Message;
            Config.Log(ex);
        }

        // 2) GitHub releases.atom Feed nur als Fallback, falls /releases/latest nichts geliefert hat
        //    (verhindert unnötige Requests bei jeder Update-Prüfung und bevorzugt veröffentlichte Releases gegenüber reinen Tags)
        if (candidates.Count == 0)
        {
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, $"{ReleasesAtomUrl}?_={bust}");
                using var resp = await WebHttp.SendAsync(req);
                if (resp.IsSuccessStatusCode)
                {
                    var xml = await resp.Content.ReadAsStringAsync();
                    foreach (var c in ParseAtomFeed(xml))
                        candidates.Add(c);
                }
                else
                {
                    lastErr ??= $"GitHub antwortet mit HTTP {(int)resp.StatusCode}.";
                }
            }
            catch (Exception ex)
            {
                lastErr ??= ex.Message;
                Config.Log(ex);
            }
        }

        // 3) GitHub REST API (/releases?per_page=15) – liefert exakte Asset-URLs als letzter Fallback
        if (candidates.Count == 0)
        {
            try
            {
                using var resp = await ApiHttp.GetAsync(ReleasesListApi);
                if (resp.IsSuccessStatusCode)
                {
                    var json = await resp.Content.ReadAsStringAsync();
                    using var doc = JsonDocument.Parse(json);
                    if (doc.RootElement.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var rel in doc.RootElement.EnumerateArray())
                        {
                            if (rel.TryGetProperty("draft", out var dr) && dr.ValueKind == JsonValueKind.True) continue;
                            if (rel.TryGetProperty("prerelease", out var pre) && pre.ValueKind == JsonValueKind.True) continue;
                            var tag = rel.TryGetProperty("tag_name", out var te) ? te.GetString() : null;
                            if (!TryParseTagVersion(tag, out var ver)) continue;
                            string? zipUrl = FindZipUrlInRelease(rel);
                            candidates.Add(new ReleaseCandidate(tag!, ver, zipUrl));
                        }
                    }
                }
                else
                {
                    lastErr = $"GitHub antwortet mit HTTP {(int)resp.StatusCode} ({resp.ReasonPhrase}).";
                    Config.Log(new Exception("AutoUpdater API: " + lastErr));
                }
            }
            catch (Exception ex)
            {
                lastErr = $"Keine Verbindung zu GitHub: {ex.Message}";
                Config.Log(ex);
            }
        }

        if (candidates.Count == 0)
            return (false, null, null, null, lastErr ?? "Konnte kein Release auf GitHub finden.");

        var ordered = candidates
            .OrderByDescending(c => NormalizeVersion(c.Version))
            .ThenByDescending(c => !string.IsNullOrWhiteSpace(c.ZipUrl))
            .GroupBy(c => c.Tag, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.First())
            .ToList();

        foreach (var cand in ordered)
        {
            if (CompareVersions(cand.Version, CurrentVersion) <= 0)
                return (true, cand.Tag, cand.Version, cand.ZipUrl, null);

            // Verhindert HTTP 404 auf reine Git-Tags, deren CI-Build/ZIP-Upload noch läuft
            var (ready, verifiedUrl) = await VerifyReleaseAssetAsync(cand.Tag, cand.ZipUrl);
            if (ready)
                return (true, cand.Tag, cand.Version, verifiedUrl, null);
        }

        // Alle neueren Tags hatten noch kein fertiges ZIP-Asset (Build läuft noch) -> als aktuell behandeln
        return (true, $"v{CurrentVersionText}", CurrentVersion, null, null);
    }

    static bool IsAllowedUpdateUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url, UriKind.Absolute, out var uri))
            return false;
        if (!uri.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase))
            return false;
        return uri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase)
               || uri.Host.EndsWith(".githubusercontent.com", StringComparison.OrdinalIgnoreCase);
    }

    static void ExtractZipSafely(string zipPath, string destDir)
    {
        const long maxExtractedBytes = 512L * 1024 * 1024;
        Directory.CreateDirectory(destDir);
        string fullRoot = Path.GetFullPath(destDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                          + Path.DirectorySeparatorChar;
        long totalExtracted = 0;

        using var archive = ZipFile.OpenRead(zipPath);
        foreach (var entry in archive.Entries)
        {
            string dest = Path.GetFullPath(Path.Combine(destDir, entry.FullName));
            if (!dest.StartsWith(fullRoot, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"Unsicherer ZIP-Pfad abgelehnt: {entry.FullName}");
            if (string.IsNullOrEmpty(entry.Name))
            {
                Directory.CreateDirectory(dest);
                continue;
            }
            totalExtracted += Math.Max(0, entry.Length);
            if (totalExtracted > maxExtractedBytes)
                throw new InvalidDataException("Update-Paket überschreitet das Größenlimit.");
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            entry.ExtractToFile(dest, overwrite: true);
        }
    }

    static string BuildDefaultZipUrl(string tag) =>
        $"https://github.com/{RepoSlug}/releases/download/{Uri.EscapeDataString(tag)}/{DefaultZipAsset}";

    static async Task<HttpResponseMessage> DownloadWithRetryAsync(string url)
    {
        for (int attempt = 0; attempt < 2; attempt++)
        {
            try
            {
                var resp = await DownloadHttp.GetAsync(url, HttpCompletionOption.ResponseHeadersRead);
                int code = (int)resp.StatusCode;
                if (resp.IsSuccessStatusCode || (code != 429 && code < 500) || attempt == 1)
                    return resp;
                resp.Dispose();
            }
            catch when (attempt == 0)
            {
            }
            await Task.Delay(1500);
        }
        return await DownloadHttp.GetAsync(url, HttpCompletionOption.ResponseHeadersRead);
    }

    static async Task<(bool Ready, string? ZipUrl)> VerifyReleaseAssetAsync(string tag, string? zipUrl)
    {
        var candidateUrl = string.IsNullOrWhiteSpace(zipUrl) ? BuildDefaultZipUrl(tag) : zipUrl;
        var probe = await ProbeAssetUrlAsync(candidateUrl);
        if (probe == AssetProbeResult.Ready)
            return (true, candidateUrl);
        if (probe == AssetProbeResult.TransientError)
            return (true, candidateUrl);

        var apiUrl = await TryResolveZipAssetFromApiAsync(tag);
        if (!string.IsNullOrWhiteSpace(apiUrl))
        {
            var apiProbe = await ProbeAssetUrlAsync(apiUrl);
            if (apiProbe != AssetProbeResult.Missing)
                return (true, apiUrl);
        }
        return (false, null);
    }

    enum AssetProbeResult { Ready, Missing, TransientError }

    static async Task<AssetProbeResult> ProbeAssetUrlAsync(string url)
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Head, url);
            using var resp = await WebNoRedirectHttp.SendAsync(req, HttpCompletionOption.ResponseHeadersRead);
            int code = (int)resp.StatusCode;
            if (resp.IsSuccessStatusCode || code is 301 or 302 or 303 or 307 or 308)
                return AssetProbeResult.Ready;
            if (resp.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Gone)
                return AssetProbeResult.Missing;
            return AssetProbeResult.TransientError;
        }
        catch
        {
            return AssetProbeResult.TransientError;
        }
    }

    static IEnumerable<ReleaseCandidate> ParseAtomFeed(string xml)
    {
        var list = new List<ReleaseCandidate>();
        try
        {
            var doc = XDocument.Parse(xml);
            foreach (var entry in doc.Descendants().Where(e => e.Name.LocalName == "entry"))
            {
                var href = entry.Elements().FirstOrDefault(e => e.Name.LocalName == "link")?.Attribute("href")?.Value;
                var id = entry.Elements().FirstOrDefault(e => e.Name.LocalName == "id")?.Value;
                var probe = href ?? id ?? "";
                var m = TagFromUrlRx.Match(probe);
                if (!m.Success && !string.IsNullOrWhiteSpace(id))
                {
                    var slash = id.LastIndexOf('/');
                    if (slash > 0 && slash + 1 < id.Length)
                    {
                        var tail = id[(slash + 1)..];
                        if (TryParseTagVersion(tail, out var vTail))
                        {
                            list.Add(new ReleaseCandidate(tail, vTail, $"https://github.com/{RepoSlug}/releases/download/{Uri.EscapeDataString(tail)}/{DefaultZipAsset}"));
                            continue;
                        }
                    }
                }
                if (m.Success)
                {
                    var tag = Uri.UnescapeDataString(m.Groups[1].Value);
                    if (IsPrereleaseTag(tag)) continue;
                    if (TryParseTagVersion(tag, out var ver))
                        list.Add(new ReleaseCandidate(tag, ver, $"https://github.com/{RepoSlug}/releases/download/{Uri.EscapeDataString(tag)}/{DefaultZipAsset}"));
                }
            }
        }
        catch (Exception ex) { Config.Log(ex); }
        return list;
    }

    static async Task<string?> TryResolveZipAssetFromApiAsync(string tag)
    {
        try
        {
            using var resp = await ApiHttp.GetAsync($"https://api.github.com/repos/{RepoSlug}/releases/tags/{Uri.EscapeDataString(tag)}");
            if (!resp.IsSuccessStatusCode) return null;
            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
            return FindZipUrlInRelease(doc.RootElement);
        }
        catch { return null; }
    }

    static string? FindZipUrlInRelease(JsonElement rel)
    {
        if (!rel.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array)
            return null;
        string? fallbackZip = null;
        foreach (var a in assets.EnumerateArray())
        {
            var name = a.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "";
            var dl = a.TryGetProperty("browser_download_url", out var u) ? u.GetString() : null;
            if (string.IsNullOrWhiteSpace(dl) || !IsAllowedUpdateUrl(dl) || !name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)) continue;
            if (name.Equals(DefaultZipAsset, StringComparison.OrdinalIgnoreCase)) return dl;
            fallbackZip ??= dl;
        }
        return fallbackZip;
    }

    static bool IsPrereleaseTag(string tag)
    {
        var lower = tag.Trim().ToLowerInvariant();
        return lower == "dev" || lower.Contains("-alpha") || lower.Contains("-beta") || lower.Contains("-rc") || lower.Contains("-dev");
    }

    public static bool TryParseTagVersion(string? tag, out Version version)
    {
        version = new Version(0, 0, 0, 0);
        if (string.IsNullOrWhiteSpace(tag)) return false;
        var clean = tag.Trim().TrimStart('v', 'V');
        var dash = clean.IndexOf('-');
        if (dash > 0) clean = clean[..dash];
        var parts = clean.Split('.');
        if (parts.Length < 2) return false;
        if (!int.TryParse(parts[0], out int maj) || !int.TryParse(parts[1], out int min)) return false;
        int patch = parts.Length >= 3 && int.TryParse(parts[2], out int p) ? p : 0;
        int rev = parts.Length >= 4 && int.TryParse(parts[3], out int r) ? r : 0;
        if (maj < 0 || min < 0 || patch < 0 || rev < 0) return false;
        version = new Version(maj, min, patch, rev);
        return true;
    }
}

sealed class UpdatePromptWindow : Window
{
    readonly TextBlock _statusText;
    readonly Button _updateBtn;
    readonly Button _laterBtn;
    readonly Button _closeBtn;

    public UpdatePromptWindow()
    {
        Title = "FancyEngine Update";
        Width = 450;
        SizeToContent = SizeToContent.Height;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = true;
        Topmost = true;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Background = new SolidColorBrush(Color.FromRgb(0x14, 0x14, 0x1F));

        SourceInitialized += (_, _) =>
        {
            Native.UseDarkTitleBar(this);
            Native.RoundCorners(this);
        };
        MouseLeftButtonDown += (_, e) =>
        {
            if (e.ButtonState == MouseButtonState.Pressed)
                try { DragMove(); } catch { }
        };

        var remoteVer = AutoUpdater.LatestFoundVersion != null && !string.IsNullOrWhiteSpace(AutoUpdater.LatestFoundTag)
            ? $"v{AutoUpdater.LatestFoundTag.TrimStart('v', 'V')}"
            : (AutoUpdater.LatestFoundVersion != null ? $"v{AutoUpdater.LatestFoundVersion}" : "Neu");

        var badge = new Border
        {
            CornerRadius = new CornerRadius(7),
            Padding = new Thickness(9, 4, 9, 4),
            HorizontalAlignment = HorizontalAlignment.Left,
            Background = new SolidColorBrush(Color.FromArgb(0x30, 0x7C, 0x5C, 0xFF)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x70, 0x7C, 0x5C, 0xFF)),
            BorderThickness = new Thickness(1),
            Child = new TextBlock
            {
                Text = "UPDATE VERFÜGBAR",
                FontSize = 10.5,
                FontWeight = FontWeights.Bold,
                Foreground = new SolidColorBrush(Color.FromRgb(0xC4, 0xA8, 0xFF))
            }
        };

        _closeBtn = new Button
        {
            Content = "\uE8BB",
            Width = 30,
            Height = 30,
            FontSize = 11,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top
        };
        _closeBtn.SetResourceReference(StyleProperty, "IconButton");
        _closeBtn.Click += (_, _) => Close();

        var topRow = new Grid { Margin = new Thickness(0, 0, 0, 12) };
        topRow.Children.Add(badge);
        topRow.Children.Add(_closeBtn);

        var title = new TextBlock
        {
            Text = $"FancyEngine {remoteVer} ist verfügbar",
            FontSize = 19,
            FontWeight = FontWeights.SemiBold,
            Foreground = Brushes.White,
            TextWrapping = TextWrapping.Wrap
        };

        var subtitle = new TextBlock
        {
            Text = $"Installiert: v{AutoUpdater.CurrentVersionText} → Neu: {remoteVer}\nMöchtest du das Update jetzt herunterladen und installieren?",
            FontSize = 13,
            Foreground = new SolidColorBrush(Color.FromRgb(0xB4, 0xB9, 0xC6)),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 6, 0, 0)
        };

        _statusText = new TextBlock
        {
            FontSize = 12,
            Foreground = new SolidColorBrush(Color.FromRgb(0x88, 0xEA, 0xB0)),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 10, 0, 0),
            Visibility = Visibility.Collapsed
        };

        _laterBtn = new Button { Content = "Später", Margin = new Thickness(0, 0, 10, 0) };
        _laterBtn.SetResourceReference(StyleProperty, "FlatButton");
        _laterBtn.Click += (_, _) => Close();

        _updateBtn = new Button { Content = "Jetzt aktualisieren" };
        _updateBtn.SetResourceReference(StyleProperty, "AccentButton");
        _updateBtn.Click += (_, _) =>
        {
            _statusText.Visibility = Visibility.Visible;
            _ = AutoUpdater.CheckAndUpdateAsync(autoInstall: true);
            SyncStatus();
        };

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 18, 0, 0),
            Children = { _laterBtn, _updateBtn }
        };

        Content = new Border
        {
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x2A, 255, 255, 255)),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(22, 18, 22, 20),
            Child = new StackPanel
            {
                Children = { topRow, title, subtitle, _statusText, buttons }
            }
        };

        AutoUpdater.StatusChanged += SyncStatus;
        Loaded += (_, _) => WindowSwipeEngine.AnimateWpf(this, centerOnWorkArea: true);
        Closed += (_, _) => AutoUpdater.StatusChanged -= SyncStatus;
    }

    void SyncStatus()
    {
        if (AutoUpdater.IsBusy || AutoUpdater.LastCheckFailed)
        {
            _statusText.Visibility = Visibility.Visible;
            _statusText.Text = AutoUpdater.Status;
            _statusText.Foreground = AutoUpdater.LastCheckFailed
                ? new SolidColorBrush(Color.FromRgb(0xFF, 0x6B, 0x6B))
                : new SolidColorBrush(Color.FromRgb(0x88, 0xEA, 0xB0));
        }
        _updateBtn.IsEnabled = !AutoUpdater.IsBusy;
        _updateBtn.Content = AutoUpdater.IsBusy ? "Aktualisiert …" : "Jetzt aktualisieren";
        _laterBtn.IsEnabled = !AutoUpdater.IsBusy;
        _closeBtn.IsEnabled = !AutoUpdater.IsBusy;
    }
}
