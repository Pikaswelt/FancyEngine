using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;

namespace FancyEngine;

public sealed class ParityIssue
{
    public string Severity { get; set; } = "WARN"; // ERROR, WARN, INFO
    public string Phase { get; set; } = "IMPORT";  // IMPORT, RUNTIME, AUDIT
    public string Category { get; set; } = "SCENE";
    public string Code { get; set; } = "";
    public string Message { get; set; } = "";
    public string? ObjectName { get; set; }
    public string? SourceRef { get; set; }
    public string? Details { get; set; }
    public int Count { get; set; } = 1;
    public DateTime FirstSeenUtc { get; set; } = DateTime.UtcNow;
    public DateTime LastSeenUtc { get; set; } = DateTime.UtcNow;
}

public sealed class ParityStats
{
    public int LayersCount { get; set; }
    public int MeshesCount { get; set; }
    public int ParticlesCount { get; set; }
    public int EffectsCount { get; set; }
    public int CustomShaderEffectsCount { get; set; }
    public int BuiltinFallbackEffectsCount { get; set; }
    public int TextsCount { get; set; }
    public int SoundGroupsCount { get; set; }
    public int ScriptsCount { get; set; }
    public int TexturesDecoded { get; set; }
    public int TexturesFailed { get; set; }
    public string FallbackMode { get; set; } = "none";
}

public sealed class WallpaperParityReport
{
    public int SchemaVersion { get; set; } = 1;
    public string WallpaperTitle { get; set; } = "";
    public string WallpaperPath { get; set; } = "";
    public string? SourceFolder { get; set; }
    public string? SourceId { get; set; }
    public string Kind { get; set; } = "";
    public int ConverterVersion { get; set; }
    public string FancyEngineVersion { get; set; } = AutoUpdater.CurrentVersion.ToString();
    public DateTime ImportedAtUtc { get; set; } = DateTime.UtcNow;
    public DateTime LastUpdatedUtc { get; set; } = DateTime.UtcNow;
    public ParityStats Stats { get; set; } = new();
    public Dictionary<string, string> RuntimeEnv { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public List<ParityIssue> ImportIssues { get; set; } = new();
    public List<ParityIssue> RuntimeIssues { get; set; } = new();
}

/// <summary>
/// Sammelt genaue Abweichungen zwischen Wallpaper Engine (1:1) und FancyEngine
/// pro Wallpaper (beim Import/Konvertieren sowie zur Laufzeit in WebView2/Media/App)
/// und exportiert sie als lesbare log.txt für einzelne Wallpaper.
/// </summary>
public static class ParityLog
{
    public const string ReportFileName = "parity-report.json";
    const int MaxIssuesPerPhase = 300;

    static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    static readonly object Sync = new();
    static readonly Dictionary<string, WallpaperParityReport> Cache = new(StringComparer.OrdinalIgnoreCase);
    static readonly Dictionary<string, DateTime> LastSaveUtc = new(StringComparer.OrdinalIgnoreCase);
    static readonly AsyncLocal<ImportContext?> ActiveImport = new();

    sealed class ImportContext : IDisposable
    {
        public readonly WallpaperParityReport Report;
        public readonly string TargetDir;
        readonly ImportContext? _prev;
        bool _disposed;

        public ImportContext(WallpaperParityReport report, string targetDir, ImportContext? prev)
        {
            Report = report;
            TargetDir = targetDir;
            _prev = prev;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            ActiveImport.Value = _prev;
        }
    }

    public static IDisposable BeginImportScope(
        string targetDir,
        string title,
        string kind,
        string? sourceFolder = null,
        string? sourceId = null)
    {
        var report = new WallpaperParityReport
        {
            WallpaperTitle = title,
            WallpaperPath = Path.Combine(targetDir, SceneWallpaper.ManifestFileName),
            SourceFolder = sourceFolder,
            SourceId = sourceId,
            Kind = kind,
            ConverterVersion = SceneWallpaper.CurrentConverterVersion,
            FancyEngineVersion = AutoUpdater.CurrentVersion.ToString(),
            ImportedAtUtc = DateTime.UtcNow,
            LastUpdatedUtc = DateTime.UtcNow
        };
        var ctx = new ImportContext(report, targetDir, ActiveImport.Value);
        ActiveImport.Value = ctx;
        return ctx;
    }

    public static void RecordImport(
        string severity,
        string category,
        string code,
        string message,
        string? objectName = null,
        string? sourceRef = null,
        string? details = null)
    {
        var ctx = ActiveImport.Value;
        if (ctx == null) return;
        lock (Sync)
        {
            AddOrIncrement(ctx.Report.ImportIssues, severity, "IMPORT", category, code, message, objectName, sourceRef, details);
            ctx.Report.LastUpdatedUtc = DateTime.UtcNow;
        }
    }

    public static void UpdateImportStats(Action<ParityStats> update)
    {
        var ctx = ActiveImport.Value;
        if (ctx == null) return;
        lock (Sync)
        {
            update(ctx.Report.Stats);
            ctx.Report.LastUpdatedUtc = DateTime.UtcNow;
        }
    }

    public static void FinishImportScope(string wallpaperPath, int converterVersion = SceneWallpaper.CurrentConverterVersion)
    {
        var ctx = ActiveImport.Value;
        if (ctx == null) return;
        lock (Sync)
        {
            ctx.Report.WallpaperPath = wallpaperPath;
            ctx.Report.ConverterVersion = converterVersion;
            ctx.Report.LastUpdatedUtc = DateTime.UtcNow;
            var key = NormalizeKey(wallpaperPath);
            Cache[key] = ctx.Report;
            SaveReportLocked(wallpaperPath, ctx.Report);
        }
    }

    public static void ResetRuntimeSession(string? wallpaperPath)
    {
        if (string.IsNullOrWhiteSpace(wallpaperPath)) return;
        lock (Sync)
        {
            var report = GetOrLoadLocked(wallpaperPath);
            report.RuntimeIssues.Clear();
            report.RuntimeEnv.Clear();
            report.LastUpdatedUtc = DateTime.UtcNow;
            SaveReportLocked(wallpaperPath, report);
        }
    }

    public static void RecordRuntime(
        string? wallpaperPath,
        string severity,
        string category,
        string code,
        string message,
        string? objectName = null,
        string? sourceRef = null,
        string? details = null)
    {
        if (string.IsNullOrWhiteSpace(wallpaperPath)) return;
        lock (Sync)
        {
            var report = GetOrLoadLocked(wallpaperPath);
            bool addedNew = AddOrIncrement(report.RuntimeIssues, severity, "RUNTIME", category, code, message, objectName, sourceRef, details);
            report.LastUpdatedUtc = DateTime.UtcNow;

            var key = NormalizeKey(wallpaperPath);
            var now = DateTime.UtcNow;
            bool shouldSave = addedNew && report.RuntimeIssues.Count <= 15
                || !LastSaveUtc.TryGetValue(key, out var prev)
                || (now - prev).TotalSeconds >= 2.0;

            if (shouldSave)
            {
                SaveReportLocked(wallpaperPath, report);
                LastSaveUtc[key] = now;
            }
        }
    }

    public static void RecordRuntimeEnv(string? wallpaperPath, IReadOnlyDictionary<string, string> env)
    {
        if (string.IsNullOrWhiteSpace(wallpaperPath) || env.Count == 0) return;
        lock (Sync)
        {
            var report = GetOrLoadLocked(wallpaperPath);
            foreach (var kv in env)
            {
                if (!string.IsNullOrWhiteSpace(kv.Key) && kv.Value != null)
                    report.RuntimeEnv[kv.Key] = kv.Value;
            }
            report.LastUpdatedUtc = DateTime.UtcNow;
            SaveReportLocked(wallpaperPath, report);
            LastSaveUtc[NormalizeKey(wallpaperPath)] = DateTime.UtcNow;
        }
    }

    public static void FlushAll()
    {
        lock (Sync)
        {
            foreach (var kv in Cache)
            {
                try { SaveReportLocked(kv.Value.WallpaperPath, kv.Value); } catch { }
            }
        }
    }

    public static (int Errors, int Warnings) GetIssueCounts(string? wallpaperPath)
    {
        if (string.IsNullOrWhiteSpace(wallpaperPath)) return (0, 0);
        lock (Sync)
        {
            var report = TryLoadLocked(wallpaperPath);
            if (report == null) return (0, 0);
            int err = report.ImportIssues.Count(i => i.Severity == "ERROR")
                    + report.RuntimeIssues.Count(i => i.Severity == "ERROR");
            int warn = report.ImportIssues.Count(i => i.Severity == "WARN")
                     + report.RuntimeIssues.Count(i => i.Severity == "WARN");
            return (err, warn);
        }
    }

    public static string SuggestedFileName(string wallpaperPath)
    {
        string title = WallpaperEngine.GetDisplayName(wallpaperPath);
        if (string.IsNullOrWhiteSpace(title)) title = "wallpaper";
        var invalid = Path.GetInvalidFileNameChars();
        var sb = new StringBuilder(title.Length + 12);
        foreach (var ch in title.Trim())
            sb.Append(invalid.Contains(ch) ? '_' : ch);
        var clean = Regex.Replace(sb.ToString(), @"\s+", "_").Trim('_');
        if (clean.Length > 60) clean = clean[..60];
        if (string.IsNullOrEmpty(clean)) clean = "wallpaper";
        return $"{clean}_log.txt";
    }

    public static string ExportLogText(string wallpaperPath)
    {
        WallpaperParityReport report;
        bool exists = File.Exists(wallpaperPath);
        lock (Sync)
        {
            if (exists)
            {
                report = GetOrLoadLocked(wallpaperPath);
                // Persist any throttled runtime issues before exporting
                try { SaveReportLocked(wallpaperPath, report); } catch { }
            }
            else
            {
                report = TryLoadLocked(wallpaperPath) ?? new WallpaperParityReport
                {
                    WallpaperTitle = WallpaperEngine.GetDisplayName(wallpaperPath),
                    WallpaperPath = wallpaperPath,
                    Kind = WallpaperEngine.GetKindBadge(wallpaperPath) ?? Path.GetExtension(wallpaperPath).TrimStart('.'),
                    FancyEngineVersion = AutoUpdater.CurrentVersion.ToString()
                };
            }
        }

        var auditIssues = RunStaticAudit(wallpaperPath, report, out var manifestInfo, out var projectSummary);
        var allIssues = new List<ParityIssue>(report.ImportIssues.Count + report.RuntimeIssues.Count + auditIssues.Count);
        allIssues.AddRange(report.ImportIssues);
        allIssues.AddRange(report.RuntimeIssues);
        allIssues.AddRange(auditIssues);

        int errCount = allIssues.Count(i => i.Severity == "ERROR");
        int warnCount = allIssues.Count(i => i.Severity == "WARN");
        int infoCount = allIssues.Count(i => i.Severity == "INFO");

        var title = !string.IsNullOrWhiteSpace(report.WallpaperTitle)
            ? report.WallpaperTitle
            : WallpaperEngine.GetDisplayName(wallpaperPath);
        var kind = !string.IsNullOrWhiteSpace(report.Kind)
            ? report.Kind
            : (manifestInfo?.Type ?? WallpaperEngine.GetKindBadge(wallpaperPath) ?? Path.GetExtension(wallpaperPath).TrimStart('.'));

        string verdict = errCount > 0
            ? $"KRITISCHE 1:1-ABWEICHUNGEN ({errCount} Fehler, {warnCount} Warnungen)"
            : warnCount > 0
                ? $"TEILWEISE 1:1 / FALLBACKS AKTIV ({warnCount} Warnungen)"
                : "KEINE BEKANNTEN 1:1-ABWEICHUNGEN ERKANNT";

        var sb = new StringBuilder(4096);
        sb.AppendLine("================================================================================");
        sb.AppendLine("  FANCYENGINE - WALLPAPER ENGINE 1:1 PARITAETS- & DIAGNOSE-LOG");
        sb.AppendLine("================================================================================");
        sb.AppendLine($"Exportiert (UTC):      {DateTime.UtcNow:yyyy-MM-dd HH:mm:ss} UTC");
        sb.AppendLine($"FancyEngine Version:   {AutoUpdater.CurrentVersion}");
        sb.AppendLine($"Wallpaper Titel:       {title}");
        sb.AppendLine($"Typ:                   {kind}");
        sb.AppendLine($"Wallpaper Pfad:        {wallpaperPath}");
        if (!string.IsNullOrWhiteSpace(report.SourceFolder))
            sb.AppendLine($"Quell-Ordner (WE):     {report.SourceFolder}");
        if (!string.IsNullOrWhiteSpace(report.SourceId))
            sb.AppendLine($"Workshop / Source ID:  {report.SourceId}");
        if (manifestInfo != null)
            sb.AppendLine($"Converter-Version:     v{manifestInfo.ConverterVersion} (aktuell: v{SceneWallpaper.CurrentConverterVersion})");
        else if (report.ConverterVersion > 0)
            sb.AppendLine($"Converter-Version:     v{report.ConverterVersion} (aktuell: v{SceneWallpaper.CurrentConverterVersion})");
        sb.AppendLine($"Status-Urteil:         {verdict}");
        sb.AppendLine();

        // 1) Zusammenfassung nach Kategorie
        sb.AppendLine("--------------------------------------------------------------------------------");
        sb.AppendLine("1. ZUSAMMENFASSUNG (NICHT 1:1 WIE IN WALLPAPER ENGINE)");
        sb.AppendLine("--------------------------------------------------------------------------------");
        sb.AppendLine($"Gesamt: {errCount} ERROR | {warnCount} WARN | {infoCount} INFO");
        var byCat = allIssues
            .GroupBy(i => i.Category, StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(g => g.Count(x => x.Severity == "ERROR"))
            .ThenByDescending(g => g.Count(x => x.Severity == "WARN"))
            .ThenBy(g => g.Key);
        foreach (var g in byCat)
        {
            int ce = g.Count(x => x.Severity == "ERROR");
            int cw = g.Count(x => x.Severity == "WARN");
            int ci = g.Count(x => x.Severity == "INFO");
            sb.AppendLine($"  - {g.Key,-14}: {ce} ERROR, {cw} WARN, {ci} INFO");
        }
        sb.AppendLine();

        // 2) Szenen-Inventar
        sb.AppendLine("--------------------------------------------------------------------------------");
        sb.AppendLine("2. SZENEN- & ASSET-INVENTAR");
        sb.AppendLine("--------------------------------------------------------------------------------");
        var st = report.Stats;
        sb.AppendLine($"  Ebenen (Layers):          {st.LayersCount}");
        sb.AppendLine($"  3D-Meshes (Models):       {st.MeshesCount}");
        sb.AppendLine($"  Partikel-Emitter:         {st.ParticlesCount}");
        sb.AppendLine($"  Effekte gesamt:           {st.EffectsCount} (Custom-Shader: {st.CustomShaderEffectsCount}, Builtin/Fallback: {st.BuiltinFallbackEffectsCount})");
        sb.AppendLine($"  Text-Objekte:             {st.TextsCount}");
        sb.AppendLine($"  Sound-Gruppen:            {st.SoundGroupsCount}");
        sb.AppendLine($"  SceneScripts:             {st.ScriptsCount}");
        sb.AppendLine($"  Texturen decodiert/fail:  {st.TexturesDecoded} OK / {st.TexturesFailed} FEHLGESCHLAGEN");
        sb.AppendLine($"  Fallback-Modus:           {st.FallbackMode}");
        if (!string.IsNullOrWhiteSpace(projectSummary))
        {
            sb.AppendLine();
            sb.AppendLine("  project.json / Manifest:");
            foreach (var line in projectSummary.Split('\n'))
                if (!string.IsNullOrWhiteSpace(line))
                    sb.AppendLine("    " + line.TrimEnd());
        }
        sb.AppendLine();

        // 3) Laufzeit-Umgebung
        if (report.RuntimeEnv.Count > 0)
        {
            sb.AppendLine("--------------------------------------------------------------------------------");
            sb.AppendLine("3. LAUFZEIT-UMGEBUNG (WEBVIEW2 / WEBGL2)");
            sb.AppendLine("--------------------------------------------------------------------------------");
            foreach (var kv in report.RuntimeEnv.OrderBy(k => k.Key, StringComparer.OrdinalIgnoreCase))
                sb.AppendLine($"  {kv.Key,-24}: {kv.Value}");
            sb.AppendLine();
        }

        // 4) Import- & Konvertierungs-Abweichungen
        sb.AppendLine("--------------------------------------------------------------------------------");
        sb.AppendLine($"4. IMPORT- & KONVERTIERUNGS-ABWEICHUNGEN ({report.ImportIssues.Count})");
        sb.AppendLine("--------------------------------------------------------------------------------");
        if (report.ImportIssues.Count == 0)
        {
            sb.AppendLine("  (Keine Import-Abweichungen protokolliert.)");
        }
        else
        {
            AppendIssueList(sb, report.ImportIssues);
        }
        sb.AppendLine();

        // 5) Laufzeit-Abweichungen
        sb.AppendLine("--------------------------------------------------------------------------------");
        sb.AppendLine($"5. LAUFZEIT-ABWEICHUNGEN ({report.RuntimeIssues.Count})");
        sb.AppendLine("--------------------------------------------------------------------------------");
        if (report.RuntimeIssues.Count == 0)
        {
            sb.AppendLine("  (Keine Laufzeit-Abweichungen protokolliert.)");
        }
        else
        {
            AppendIssueList(sb, report.RuntimeIssues);
        }
        sb.AppendLine();

        // 6) Statischer Audit & Hinweise
        sb.AppendLine("--------------------------------------------------------------------------------");
        sb.AppendLine($"6. STATISCHER AUDIT & HINWEISE ({auditIssues.Count})");
        sb.AppendLine("--------------------------------------------------------------------------------");
        if (auditIssues.Count == 0)
        {
            sb.AppendLine("  (Keine Auffälligkeiten im statischen Check.)");
        }
        else
        {
            AppendIssueList(sb, auditIssues);
        }

        sb.AppendLine("================================================================================");
        return sb.ToString();
    }

    static void AppendIssueList(StringBuilder sb, List<ParityIssue> list)
    {
        var ordered = list
            .OrderBy(i => SeverityRank(i.Severity))
            .ThenBy(i => i.Category, StringComparer.OrdinalIgnoreCase)
            .ThenBy(i => i.Code, StringComparer.OrdinalIgnoreCase);

        int idx = 1;
        foreach (var i in ordered)
        {
            var countTag = i.Count > 1 ? $" (x{i.Count})" : "";
            var objTag = !string.IsNullOrWhiteSpace(i.ObjectName) ? $" [Obj: {i.ObjectName}]" : "";
            var refTag = !string.IsNullOrWhiteSpace(i.SourceRef) ? $" [Ref: {i.SourceRef}]" : "";
            sb.AppendLine($"{idx,3}. [{i.Severity,-5}] [{i.Category}] [{i.Code}]{countTag}{objTag}{refTag}");
            sb.AppendLine($"     {i.Message}");
            if (!string.IsNullOrWhiteSpace(i.Details))
            {
                foreach (var dline in i.Details.Replace("\r", "").Split('\n').Take(12))
                {
                    if (dline.Length > 0)
                        sb.AppendLine($"     > {dline}");
                }
            }
            idx++;
        }
    }

    static int SeverityRank(string s) => s switch
    {
        "ERROR" => 0,
        "WARN" => 1,
        _ => 2
    };

    static List<ParityIssue> RunStaticAudit(
        string wallpaperPath,
        WallpaperParityReport report,
        out WebWallpaperManifest? manifest,
        out string projectSummary)
    {
        var issues = new List<ParityIssue>();
        manifest = null;
        var summarySb = new StringBuilder();

        if (!File.Exists(wallpaperPath))
        {
            issues.Add(new ParityIssue
            {
                Severity = "ERROR",
                Phase = "AUDIT",
                Category = "ASSETS",
                Code = "WALLPAPER_FILE_MISSING",
                Message = "Wallpaper-Datei existiert nicht mehr auf der Festplatte.",
                SourceRef = wallpaperPath
            });
            projectSummary = "";
            return issues;
        }

        bool isManifest = Path.GetFileName(wallpaperPath)
            .Equals(SceneWallpaper.ManifestFileName, StringComparison.OrdinalIgnoreCase);

        if (isManifest)
        {
            manifest = WebWallpaperWindow.TryReadManifest(wallpaperPath);
            var dir = Path.GetDirectoryName(wallpaperPath) ?? "";

            if (manifest == null)
            {
                issues.Add(new ParityIssue
                {
                    Severity = "ERROR",
                    Phase = "AUDIT",
                    Category = "SCENE",
                    Code = "MANIFEST_UNREADABLE",
                    Message = "fancy.wallpaper.json konnte nicht gelesen werden.",
                    SourceRef = wallpaperPath
                });
            }
            else
            {
                summarySb.AppendLine($"manifest.type={manifest.Type}, entry={manifest.Entry}, converterVersion={manifest.ConverterVersion}");
                if (manifest.ConverterVersion > 0 && manifest.ConverterVersion < SceneWallpaper.CurrentConverterVersion)
                {
                    issues.Add(new ParityIssue
                    {
                        Severity = "WARN",
                        Phase = "AUDIT",
                        Category = "SCENE",
                        Code = "OUTDATED_CONVERTER",
                        Message = $"Mit älterem Converter v{manifest.ConverterVersion} importiert (aktuell: v{SceneWallpaper.CurrentConverterVersion}). Neuimport behebt oft fehlende Shader/Partikel/3D-Features."
                    });
                }

                if (!string.IsNullOrWhiteSpace(manifest.Entry) && !manifest.Type.Equals("url", StringComparison.OrdinalIgnoreCase))
                {
                    var entryPath = Path.Combine(dir, manifest.Entry);
                    if (!File.Exists(entryPath))
                    {
                        issues.Add(new ParityIssue
                        {
                            Severity = "ERROR",
                            Phase = "AUDIT",
                            Category = "ASSETS",
                            Code = "ENTRY_MISSING",
                            Message = "Entry-Datei fehlt im Wallpaper-Ordner.",
                            SourceRef = manifest.Entry
                        });
                    }
                    else if (manifest.Type.Equals("scene", StringComparison.OrdinalIgnoreCase) &&
                             entryPath.EndsWith(".html", StringComparison.OrdinalIgnoreCase))
                    {
                        AuditSceneHtml(entryPath, dir, issues);
                    }
                }
            }

            // project.json prüfen
            var projPath = Path.Combine(dir, "project.json");
            if (File.Exists(projPath))
            {
                try
                {
                    var jopts = new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };
                    using var doc = JsonDocument.Parse(File.ReadAllText(projPath), jopts);
                    var r = doc.RootElement;
                    string? pType = r.TryGetProperty("type", out var tEl) && tEl.ValueKind == JsonValueKind.String ? tEl.GetString() : null;
                    string? pFile = r.TryGetProperty("file", out var fEl) && fEl.ValueKind == JsonValueKind.String ? fEl.GetString() : null;
                    int propCount = 0;
                    if (r.TryGetProperty("general", out var gen) && gen.ValueKind == JsonValueKind.Object &&
                        gen.TryGetProperty("properties", out var props) && props.ValueKind == JsonValueKind.Object)
                    {
                        propCount = props.EnumerateObject().Count();
                    }
                    summarySb.AppendLine($"project.json: type={pType ?? "?"}, file={pFile ?? "?"}, userProperties={propCount}");
                }
                catch (Exception ex)
                {
                    issues.Add(new ParityIssue
                    {
                        Severity = "WARN",
                        Phase = "AUDIT",
                        Category = "PROPERTIES",
                        Code = "PROJECT_JSON_INVALID",
                        Message = "project.json konnte nicht geparst werden.",
                        Details = ex.Message
                    });
                }
            }

            // Hinweis wenn noch kein Import-Report existiert (vor diesem Update importiert)
            if (!File.Exists(GetReportPath(wallpaperPath)) && report.ImportIssues.Count == 0 &&
                manifest?.Type.Equals("scene", StringComparison.OrdinalIgnoreCase) == true)
            {
                issues.Add(new ParityIssue
                {
                    Severity = "INFO",
                    Phase = "AUDIT",
                    Category = "SCENE",
                    Code = "NO_IMPORT_LOG_YET",
                    Message = "Dieses Wallpaper wurde vor Einführung des 1:1-Diagnose-Logs importiert. Für vollständige Import-Details (Texturen/Shader/Partikel/MDL) bitte einmal neu aus Wallpaper Engine importieren."
                });
            }
        }

        if (report.RuntimeIssues.Count == 0 && report.RuntimeEnv.Count == 0)
        {
            issues.Add(new ParityIssue
            {
                Severity = "INFO",
                Phase = "AUDIT",
                Category = "RUNTIME",
                Code = "NO_RUNTIME_CAPTURE_YET",
                Message = "Noch keine Laufzeit-Daten erfasst. Tipp: Wallpaper kurz aktivieren, 3–5 Sekunden laufen lassen und Log erneut herunterladen, um auch WebGL/Shader/SceneScript-Laufzeitfehler zu sehen."
            });
        }

        projectSummary = summarySb.ToString().TrimEnd();
        return issues;
    }

    static void AuditSceneHtml(string htmlPath, string dir, List<ParityIssue> issues)
    {
        try
        {
            var html = File.ReadAllText(htmlPath);
            // Prüfe auf referenzierte assets/... die auf der Platte fehlen
            var missing = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (Match m in Regex.Matches(html, @"""(assets/[^""\\]+)"""))
            {
                var rel = m.Groups[1].Value;
                if (rel.Contains("..")) continue;
                var full = Path.Combine(dir, rel.Replace('/', Path.DirectorySeparatorChar));
                if (!File.Exists(full))
                    missing.Add(rel);
            }
            foreach (var miss in missing.Take(30))
            {
                issues.Add(new ParityIssue
                {
                    Severity = "ERROR",
                    Phase = "AUDIT",
                    Category = "ASSETS",
                    Code = "ASSET_FILE_MISSING",
                    Message = "In index.html referenziertes Asset fehlt im assets-Ordner.",
                    SourceRef = miss
                });
            }
            if (missing.Count > 30)
            {
                issues.Add(new ParityIssue
                {
                    Severity = "WARN",
                    Phase = "AUDIT",
                    Category = "ASSETS",
                    Code = "ASSET_MISSING_TRUNCATED",
                    Message = $"Weitere {missing.Count - 30} fehlende Asset-Dateien (abgeschnitten)."
                });
            }
        }
        catch { }
    }

    static bool AddOrIncrement(
        List<ParityIssue> list,
        string severity,
        string phase,
        string category,
        string code,
        string message,
        string? objectName,
        string? sourceRef,
        string? details)
    {
        var sev = (severity ?? "WARN").ToUpperInvariant();
        if (sev is not ("ERROR" or "WARN" or "INFO")) sev = "WARN";
        var cat = (category ?? "SCENE").ToUpperInvariant();
        var cd = (code ?? "UNKNOWN").ToUpperInvariant();
        var msg = Truncate(message ?? "", 500);
        var det = string.IsNullOrWhiteSpace(details) ? null : Truncate(details, 1500);

        var existing = list.FirstOrDefault(i =>
            i.Phase == phase &&
            i.Category == cat &&
            i.Code == cd &&
            string.Equals(i.ObjectName, objectName, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(i.SourceRef, sourceRef, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(i.Message, msg, StringComparison.Ordinal));

        if (existing != null)
        {
            existing.Count++;
            existing.LastSeenUtc = DateTime.UtcNow;
            if (string.IsNullOrWhiteSpace(existing.Details) && !string.IsNullOrWhiteSpace(det))
                existing.Details = det;
            return false;
        }

        if (list.Count >= MaxIssuesPerPhase)
            return false;

        list.Add(new ParityIssue
        {
            Severity = sev,
            Phase = phase,
            Category = cat,
            Code = cd,
            Message = msg,
            ObjectName = string.IsNullOrWhiteSpace(objectName) ? null : Truncate(objectName, 120),
            SourceRef = string.IsNullOrWhiteSpace(sourceRef) ? null : Truncate(sourceRef, 220),
            Details = det,
            Count = 1,
            FirstSeenUtc = DateTime.UtcNow,
            LastSeenUtc = DateTime.UtcNow
        });
        return true;
    }

    static string Truncate(string s, int max) => s.Length <= max ? s : s[..max] + " …";

    static string NormalizeKey(string path)
    {
        try { return Path.GetFullPath(path); } catch { return path; }
    }

    static string GetReportPath(string wallpaperPath)
    {
        if (Path.GetFileName(wallpaperPath).Equals(SceneWallpaper.ManifestFileName, StringComparison.OrdinalIgnoreCase))
        {
            var dir = Path.GetDirectoryName(wallpaperPath);
            if (!string.IsNullOrEmpty(dir))
                return Path.Combine(dir, ReportFileName);
        }

        var logsDir = Path.Combine(Config.Dir, "ParityLogs");
        Directory.CreateDirectory(logsDir);
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(NormalizeKey(wallpaperPath).ToLowerInvariant())))[..16];
        return Path.Combine(logsDir, $"{hash}.json");
    }

    static WallpaperParityReport? TryLoadLocked(string wallpaperPath)
    {
        var key = NormalizeKey(wallpaperPath);
        if (Cache.TryGetValue(key, out var cached)) return cached;

        var rp = GetReportPath(wallpaperPath);
        if (!File.Exists(rp)) return null;
        try
        {
            var loaded = JsonSerializer.Deserialize<WallpaperParityReport>(File.ReadAllText(rp), JsonOpts);
            if (loaded != null)
            {
                Cache[key] = loaded;
                return loaded;
            }
        }
        catch { }
        return null;
    }

    static WallpaperParityReport GetOrLoadLocked(string wallpaperPath)
    {
        var existing = TryLoadLocked(wallpaperPath);
        if (existing != null) return existing;

        var created = new WallpaperParityReport
        {
            WallpaperTitle = WallpaperEngine.GetDisplayName(wallpaperPath),
            WallpaperPath = wallpaperPath,
            Kind = WallpaperEngine.GetKindBadge(wallpaperPath) ?? Path.GetExtension(wallpaperPath).TrimStart('.'),
            FancyEngineVersion = AutoUpdater.CurrentVersion.ToString()
        };
        Cache[NormalizeKey(wallpaperPath)] = created;
        return created;
    }

    static void SaveReportLocked(string wallpaperPath, WallpaperParityReport report)
    {
        try
        {
            var rp = GetReportPath(wallpaperPath);
            var dir = Path.GetDirectoryName(rp);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            var tmp = rp + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(report, JsonOpts), Encoding.UTF8);
            File.Move(tmp, rp, overwrite: true);
        }
        catch { }
    }
}
