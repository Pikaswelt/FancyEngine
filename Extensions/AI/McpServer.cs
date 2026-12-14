using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using SD = System.Drawing;
using SDI = System.Drawing.Imaging;
using WF = System.Windows.Forms;

namespace FancyEngine;

/// <summary>
/// Lokaler FancyEngine MCP-Server (Model Context Protocol, 2025-03-26 / 2024-11-05):
/// - Läuft nur, wenn vom Nutzer explizit aktiviert (<c>Config.Current.McpEnabled</c>), strikt auf Loopback <c>127.0.0.1</c>.
/// - Bietet Streamable-HTTP (<c>POST http://127.0.0.1:47391/mcp</c>) + Stdio-Bridge (<c>FancyEngine.exe --mcp</c>)
///   für Claude Desktop, Claude Code, Antigravity CLI &amp; Antigravity IDE.
/// - Ermöglicht KI-Agenten, den Desktop zu sehen (Screenshots), alles einzusehen, komplett einzurichten,
///   Apps/Fenster zu verteilen, Glas-Popups/Fragen/Formulare anzuzeigen, RGB/Tastatur-RGB/Audio/Task-Manager zu steuern.
/// </summary>
public static class FancyMcpServer
{
    public const string ProtocolVersion = "2025-03-26";
    public const string ServerName = "fancyengine";

    static readonly JsonSerializerOptions JsonOut = new() { WriteIndented = false };
    static readonly HashSet<string> ProtectedSystemProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "System", "Idle", "Registry", "Memory Compression",
        "smss", "csrss", "wininit", "services", "lsass", "lsm",
        "winlogon", "dwm", "fontdrvhost"
    };
    const int MaxRequestBodyBytes = 4 * 1024 * 1024;
    static HttpListener? _listener;
    static CancellationTokenSource? _cts;
    static readonly object LockObj = new();
    static int _totalRequestsHandled;

    public static bool IsRunning { get; private set; }
    public static int ActivePort { get; private set; }
    public static string? LastError { get; private set; }
    public static int TotalRequestsHandled => Volatile.Read(ref _totalRequestsHandled);
    public static string? LastToolCalled { get; private set; }
    public static DateTime? LastCallTime { get; private set; }

    public static event Action? StateChanged;

    public static string EndpointUrl => $"http://127.0.0.1:{(ActivePort > 0 ? ActivePort : Math.Clamp(Config.Current.McpPort, 1024, 65000))}/mcp";
    public static int ToolCount => ToolDefinitions.Length;

    public static void Apply()
    {
        var s = Config.Current;
        int wantPort = Math.Clamp(s.McpPort, 1024, 65000);
        lock (LockObj)
        {
            if (!s.McpEnabled)
            {
                StopLocked();
                NotifyState();
                return;
            }
            if (IsRunning && ActivePort == wantPort) return;
            StopLocked();
            StartLocked(wantPort);
        }
        NotifyState();
    }

    public static void Shutdown()
    {
        lock (LockObj) StopLocked();
    }

    static void StartLocked(int port)
    {
        try
        {
            var l = new HttpListener();
            l.Prefixes.Add($"http://127.0.0.1:{port}/");
            l.Start();
            _listener = l;
            ActivePort = port;
            IsRunning = true;
            LastError = null;
            _cts = new CancellationTokenSource();
            var ct = _cts.Token;
            _ = Task.Run(() => AcceptLoopAsync(l, ct), ct);
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
            IsRunning = false;
            Config.Log(ex);
        }
    }

    static void StopLocked()
    {
        try { _cts?.Cancel(); } catch { }
        try { _cts?.Dispose(); } catch { }
        try { _listener?.Stop(); _listener?.Close(); } catch { }
        _listener = null;
        _cts = null;
        IsRunning = false;
    }

    static void NotifyState()
    {
        var app = Application.Current;
        if (app == null || App.Exiting) return;
        app.Dispatcher.BeginInvoke(() => StateChanged?.Invoke());
    }

    static async Task AcceptLoopAsync(HttpListener listener, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && listener.IsListening)
        {
            HttpListenerContext? ctx = null;
            try { ctx = await listener.GetContextAsync(); }
            catch { break; }
            _ = Task.Run(() => HandleHttpContextAsync(ctx));
        }
    }

    static bool IsAllowedLocalHostHeader(string? hostHeader)
    {
        if (string.IsNullOrWhiteSpace(hostHeader)) return true;
        string h = hostHeader.Trim();
        if (h.StartsWith('['))
        {
            int end = h.IndexOf(']');
            if (end < 0) return false;
            h = h[..(end + 1)];
            return h.Equals("[::1]", StringComparison.OrdinalIgnoreCase);
        }
        int colon = h.LastIndexOf(':');
        if (colon > 0) h = h[..colon];
        return h.Equals("127.0.0.1", StringComparison.OrdinalIgnoreCase)
               || h.Equals("localhost", StringComparison.OrdinalIgnoreCase);
    }

    static bool IsAllowedOriginHeader(string? origin)
    {
        if (string.IsNullOrWhiteSpace(origin)) return true;
        if (!Uri.TryCreate(origin.Trim(), UriKind.Absolute, out var uri)) return false;
        if (!uri.Scheme.Equals("http", StringComparison.OrdinalIgnoreCase)) return false;
        return uri.Host.Equals("127.0.0.1", StringComparison.OrdinalIgnoreCase)
               || uri.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase);
    }

    static bool IsJsonContentType(string? contentType)
    {
        if (string.IsNullOrWhiteSpace(contentType)) return false;
        var mediaType = contentType.Split(';', 2)[0].Trim();
        return mediaType.Equals("application/json", StringComparison.OrdinalIgnoreCase);
    }

    static async Task HandleHttpContextAsync(HttpListenerContext ctx)
    {
        try
        {
            var req = ctx.Request;
            var resp = ctx.Response;
            resp.Headers["Cache-Control"] = "no-store";

            // Sicherheitscheck: strikt nur lokaler Loopback + Schutz vor DNS-Rebinding & Browser-CSRF
            if (req.RemoteEndPoint?.Address is not { } ip || !IPAddress.IsLoopback(ip)
                || !IsAllowedLocalHostHeader(req.Headers["Host"])
                || !IsAllowedOriginHeader(req.Headers["Origin"])
                || string.Equals(req.Headers["Sec-Fetch-Site"], "cross-site", StringComparison.OrdinalIgnoreCase))
            {
                resp.StatusCode = 403;
                resp.Close();
                return;
            }

            if (req.HttpMethod == "GET" && (req.Url?.AbsolutePath == "/" || req.Url?.AbsolutePath == "/health"))
            {
                await WriteJsonAsync(resp, 200, JsonSerializer.Serialize(new
                {
                    ok = true,
                    server = ServerName,
                    version = AutoUpdater.CurrentVersionText,
                    mcpEnabled = Config.Current.McpEnabled,
                    endpoint = EndpointUrl,
                    tools = ToolDefinitions.Length
                }));
                return;
            }

            if (req.HttpMethod != "POST")
            {
                resp.StatusCode = 405;
                resp.Close();
                return;
            }

            if (!IsJsonContentType(req.ContentType))
            {
                resp.StatusCode = 415;
                resp.Close();
                return;
            }

            if (req.ContentLength64 > MaxRequestBodyBytes)
            {
                resp.StatusCode = 413;
                resp.Close();
                return;
            }

            string body;
            using (var ms = new MemoryStream())
            {
                var buf = new byte[16384];
                int total = 0;
                int n;
                while ((n = await req.InputStream.ReadAsync(buf)) > 0)
                {
                    total += n;
                    if (total > MaxRequestBodyBytes)
                    {
                        resp.StatusCode = 413;
                        resp.Close();
                        return;
                    }
                    ms.Write(buf, 0, n);
                }
                body = Encoding.UTF8.GetString(ms.ToArray());
            }

            var reply = await HandleJsonRpcAsync(body);
            if (reply == null)
            {
                resp.StatusCode = 202;
                resp.Close();
                return;
            }
            await WriteJsonAsync(resp, 200, reply);
        }
        catch (Exception ex)
        {
            Config.Log(ex);
            try { ctx.Response.StatusCode = 500; ctx.Response.Close(); } catch { }
        }
    }

    static async Task WriteJsonAsync(HttpListenerResponse resp, int code, string json)
    {
        resp.StatusCode = code;
        resp.ContentType = "application/json; charset=utf-8";
        var bytes = Encoding.UTF8.GetBytes(json);
        resp.ContentLength64 = bytes.Length;
        await resp.OutputStream.WriteAsync(bytes);
        resp.Close();
    }

    // =========================================================================
    //  STDIO-BRIDGE: `FancyEngine.exe --mcp` (für Claude Desktop / Code / Antigravity)
    // =========================================================================
    public static int RunStdioBridge()
    {
        Console.InputEncoding = Encoding.UTF8;
        Console.OutputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        Config.Load();

        int port = Math.Clamp(Config.Current.McpPort, 1024, 65000);
        string url = $"http://127.0.0.1:{port}/mcp";
        using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };

        string? line;
        while ((line = Console.ReadLine()) != null)
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            string? response = ProcessStdioLine(line, url, http);
            if (response != null)
            {
                Console.WriteLine(response);
                Console.Out.Flush();
            }
        }
        return 0;
    }

    static string? ProcessStdioLine(string line, string httpUrl, HttpClient http)
    {
        try
        {
            // Erst versuchen, direkt an die laufende FancyEngine-GUI weiterzuleiten
            using var content = new StringContent(line, Encoding.UTF8, "application/json");
            using var res = http.PostAsync(httpUrl, content).GetAwaiter().GetResult();
            if (res.StatusCode == HttpStatusCode.Accepted) return null;
            if (res.IsSuccessStatusCode)
            {
                var body = res.Content.ReadAsStringAsync().GetAwaiter().GetResult();
                return string.IsNullOrWhiteSpace(body) ? null : body;
            }
        }
        catch
        {
            // FancyEngine läuft nicht oder MCP ist deaktiviert -> Offline-Handshake & klare Anleitung!
        }

        return HandleOfflineJsonRpc(line);
    }

    static string? HandleOfflineJsonRpc(string rawJson)
    {
        try
        {
            var node = JsonNode.Parse(rawJson);
            if (node is not JsonObject req) return null;
            var id = req["id"]?.DeepClone();
            string method = AsString(req["method"]) ?? "";
            if (id == null && method.StartsWith("notifications/", StringComparison.Ordinal)) return null;
            if (string.IsNullOrWhiteSpace(method)) return MakeError(id, -32600, "Invalid Request");

            return method switch
            {
                "initialize" => MakeResult(id, BuildInitializeResult()),
                "ping" => MakeResult(id, new JsonObject()),
                "tools/list" => MakeResult(id, BuildToolsListResult()),
                "resources/list" => MakeResult(id, BuildResourcesListResult()),
                "prompts/list" => MakeResult(id, BuildPromptsListResult()),
                "prompts/get" => MakeResult(id, BuildPromptGetResult(req["params"] as JsonObject)),
                "tools/call" => MakeResult(id, MakeToolTextResult(
                    "FancyEngine MCP ist derzeit nicht erreichbar (entweder läuft FancyEngine nicht oder der MCP-Server ist noch deaktiviert). " +
                    "Bitte starte FancyEngine und aktiviere unter Einstellungen → „KI & MCP“ den Schalter „MCP-Server aktivieren“.",
                    isError: true)),
                _ => MakeError(id, -32601, $"Methode nicht verfügbar (FancyEngine MCP ist deaktiviert): {method}")
            };
        }
        catch (Exception ex)
        {
            return MakeError(null, -32700, $"Ungültiges JSON-RPC: {ex.Message}");
        }
    }

    // =========================================================================
    //  JSON-RPC 2.0 Dispatcher (läuft in der aktiven FancyEngine-GUI)
    // =========================================================================
    public static async Task<string?> HandleJsonRpcAsync(string rawJson)
    {
        JsonObject? req;
        try { req = JsonNode.Parse(rawJson) as JsonObject; }
        catch (Exception ex) { return MakeError(null, -32700, $"JSON Parse Error: {ex.Message}"); }
        if (req == null) return MakeError(null, -32600, "Invalid Request");

        var id = req["id"]?.DeepClone();
        string method = AsString(req["method"]) ?? "";
        var p = req["params"] as JsonObject;
        if (string.IsNullOrWhiteSpace(method)) return MakeError(id, -32600, "Invalid Request");

        // JSON-RPC Notifications ohne ID bekommen keine Antwort
        if (id == null && method.StartsWith("notifications/", StringComparison.Ordinal))
            return null;

        Interlocked.Increment(ref _totalRequestsHandled);

        try
        {
            return method switch
            {
                "initialize" => MakeResult(id, BuildInitializeResult()),
                "ping" => MakeResult(id, new JsonObject()),
                "tools/list" => MakeResult(id, BuildToolsListResult()),
                "resources/list" => MakeResult(id, BuildResourcesListResult()),
                "resources/read" => MakeResult(id, await HandleResourceReadAsync(p)),
                "prompts/list" => MakeResult(id, BuildPromptsListResult()),
                "prompts/get" => MakeResult(id, BuildPromptGetResult(p)),
                "tools/call" => MakeResult(id, await HandleToolCallAsync(p)),
                _ => MakeError(id, -32601, $"Unbekannte MCP-Methode: {method}")
            };
        }
        catch (Exception ex)
        {
            Config.Log(ex);
            return MakeError(id, -32603, ex.Message);
        }
    }

    static JsonObject BuildInitializeResult() => new()
    {
        ["protocolVersion"] = ProtocolVersion,
        ["capabilities"] = new JsonObject
        {
            ["tools"] = new JsonObject { ["listChanged"] = false },
            ["resources"] = new JsonObject { ["subscribe"] = false, ["listChanged"] = false },
            ["prompts"] = new JsonObject { ["listChanged"] = false },
        },
        ["serverInfo"] = new JsonObject
        {
            ["name"] = ServerName,
            ["version"] = AutoUpdater.CurrentVersionText
        },
        ["instructions"] =
            "Du bist mit FancyEngine OS verbunden. Rufe zuerst fancyengine_overview (und bei Layout/Optik fancyengine_screenshot) auf, " +
            "um den aktuellen Desktop-Zustand zu sehen. Wenn der Nutzer Einrichtung wünscht oder FancyEngine neu ist, nutze fancyengine_ask / fancyengine_form " +
            "für kurze Rückfragen und konfiguriere Desktop, Widgets, Apps, Fenster-Verteilung, Wallpaper, RGB & Tastatur-RGB komplett. " +
            "Prüfe visuelle Änderungen danach per fancyengine_screenshot und gib bei Start/Ende kurzer Aktionen gern ein dezentes fancyengine_popup."
    };

    static JsonObject BuildPromptsListResult() => new()
    {
        ["prompts"] = new JsonArray
        {
            new JsonObject
            {
                ["name"] = "fancyengine",
                ["description"] = "FancyEngine Desktop-OS steuern, einrichten, sehen (Screenshots), Apps/Fenster verteilen, Popups zeigen, Widgets, Wallpaper, PC-RGB, FUN68-Tastatur-RGB, Audio & Task-Manager verwalten.",
                ["arguments"] = new JsonArray
                {
                    new JsonObject
                    {
                        ["name"] = "request",
                        ["description"] = "Optionaler Wunsch (z. B. 'richte meinen Desktop minimalistisch ein', 'verteile Chrome links und VS Code rechts', 'FUN68 Gaming-Farben')",
                        ["required"] = false
                    }
                }
            }
        }
    };

    static JsonObject BuildPromptGetResult(JsonObject? p)
    {
        var argsObj = p?["arguments"] as JsonObject;
        string userReq = argsObj != null ? (AsString(argsObj["request"]) ?? "") : "";
        string promptText = McpClientInstaller.BuildSlashCommandPrompt(userReq);
        return new JsonObject
        {
            ["description"] = "FancyEngine OS Steuerung & Einrichtung",
            ["messages"] = new JsonArray
            {
                new JsonObject
                {
                    ["role"] = "user",
                    ["content"] = new JsonObject { ["type"] = "text", ["text"] = promptText }
                }
            }
        };
    }

    static JsonObject BuildResourcesListResult() => new()
    {
        ["resources"] = new JsonArray
        {
            MakeResource("fancyengine://overview", "FancyEngine Übersicht", "Kompletter Live-Zustand von Desktop, Monitoren, Widgets, OS-Modulen, RGB & Tastaturen"),
            MakeResource("fancyengine://config", "FancyEngine Konfiguration", "Aktuelle ShellSettings als JSON (ohne PIN-Hash)"),
            MakeResource("fancyengine://windows", "Offene Windows-Fenster", "Liste aller sichtbaren Anwendungsfenster inkl. Position, Größe & Monitor"),
            MakeResource("fancyengine://system", "System & Prozesse", "Live CPU, RAM, Laufwerke, Top-Prozesse und erkannte Tastaturen")
        }
    };

    static JsonObject MakeResource(string uri, string name, string desc) => new()
    {
        ["uri"] = uri, ["name"] = name, ["description"] = desc, ["mimeType"] = "application/json"
    };

    static async Task<JsonObject> HandleResourceReadAsync(JsonObject? p)
    {
        string uri = AsString(p?["uri"]) ?? "";
        if (Application.Current is App app && app.IsLocked)
        {
            return new JsonObject
            {
                ["contents"] = new JsonArray
                {
                    new JsonObject { ["uri"] = uri, ["mimeType"] = "application/json", ["text"] = """{"error":"FancyEngine ist aktuell gesperrt."}""" }
                }
            };
        }
        string json = uri switch
        {
            "fancyengine://overview" => await RunOnUiAsync(BuildOverviewJson),
            "fancyengine://config" => await RunOnUiAsync(BuildSanitizedConfigJson),
            "fancyengine://windows" => JsonSerializer.Serialize(EnumerateTopWindows(), JsonOut),
            "fancyengine://system" => BuildSystemStatsJson(),
            _ => JsonSerializer.Serialize(new { error = $"Unbekannte Resource: {uri}" })
        };
        return new JsonObject
        {
            ["contents"] = new JsonArray
            {
                new JsonObject { ["uri"] = uri, ["mimeType"] = "application/json", ["text"] = json }
            }
        };
    }

    // =========================================================================
    //  25 AI-optimierte MCP-Tool-Definitionen
    // =========================================================================
    record ToolDef(string Name, string Desc, string SchemaJson);

    static readonly ToolDef[] ToolDefinitions =
    [
        new("fancyengine_overview",
            "Liefert den kompletten Live-Überblick über FancyEngine OS: Monitore, OS-Module, aktive Widgets + Positionen, Dock, Desktop-Apps, Wallpaper, Theme, Audio, PC-RGB, Tastatur-RGB (inkl. FUN68 ISO HE), Task-Manager & Einrichtungsstatus. Immer zuerst aufrufen!",
            """{"type":"object","properties":{}}"""),

        new("fancyengine_screenshot",
            "Macht einen Live-Screenshot vom Desktop, einem bestimmten Monitor oder dem aktiven Fenster und gibt ihn als Bild zurück, damit du visuell prüfen kannst, wie Widgets, Wallpaper und Fenster wirklich aussehen.",
            """{"type":"object","properties":{"target":{"type":"string","enum":["primary","all","monitor","foreground"],"description":"primary (Standard), all (alle Monitore), monitor (per monitorIndex), foreground (aktives Fenster)"},"monitorIndex":{"type":"integer","description":"Monitor-Index (0-basiert) bei target=monitor"},"maxWidth":{"type":"integer","description":"Maximale Bildbreite in Pixeln (Standard 1280, Bereich 640..1920)"},"quality":{"type":"integer","description":"JPEG-Qualität 40..95 (Standard 75)"}}}"""),

        new("fancyengine_get_config",
            "Liest alle aktuellen FancyEngine-Einstellungen als JSON (PIN-Daten werden aus Sicherheitsgründen ausgeblendet).",
            """{"type":"object","properties":{}}"""),

        new("fancyengine_list_windows",
            "Listet alle aktuell offenen, sichtbaren Anwendungsfenster mit HWND, Titel, Prozessname, PID, Monitor-Index, Position/Größe und Zustand (minimiert/maximiert/aktiv).",
            """{"type":"object","properties":{"includeMinimized":{"type":"boolean","description":"Auch minimierte Fenster einschließen (Standard true)"}}}"""),

        new("fancyengine_list_installed_apps",
            "Sucht oder listet installierte Windows-Apps (Name & Start-Pfad), um sie ins Dock, auf den Desktop oder per fancyengine_launch_app zu starten.",
            """{"type":"object","properties":{"query":{"type":"string","description":"Optionaler Suchbegriff (z. B. 'Spotify', 'Chrome', 'Discord')"},"limit":{"type":"integer","description":"Maximale Anzahl Ergebnisse (Standard 40)"}}}"""),

        new("fancyengine_list_wallpapers",
            "Listet alle verfügbaren Hintergründe in der FancyEngine-Bibliothek + aktuelles aktives Wallpaper.",
            """{"type":"object","properties":{}}"""),

        new("fancyengine_list_presets",
            "Listet alle vorgefertigten Homescreen-Presets (ID, Name, Beschreibung, Akzentfarbe, aktive Widgets).",
            """{"type":"object","properties":{}}"""),

        new("fancyengine_system_stats",
            "Liefert Live-Systemdaten: CPU %, RAM GB/%, Laufwerke, Top-Prozesse nach CPU/RAM sowie erkannte RGB-Tastaturen & PC-RGB-Controller.",
            """{"type":"object","properties":{"topProcesses":{"type":"integer","description":"Anzahl Top-Prozesse (Standard 15)"}}}"""),

        new("fancyengine_apply_preset",
            "Wendet ein komplettes Homescreen-Preset an (setzt Widgets, Positionen, Akzentfarbe, Schrift & Taskleiste) oder stellt das vorherige Layout wieder her.",
            """{"type":"object","properties":{"presetId":{"type":"string","description":"Preset-ID aus fancyengine_list_presets (oder 'restore' zum Zurücksetzen)"}},"required":["presetId"]}"""),

        new("fancyengine_configure_widgets",
            "Aktiviert, deaktiviert, positioniert, skaliert, färbt (Schrift- & Hintergrundfarbe) oder ordnet Desktop-Widgets automatisch an (label, clock, calendar, visualizer, media, weather, system, countdown, discord, dock).",
            """{"type":"object","properties":{"autoLayout":{"type":"string","enum":["clean_corners","minimal","gaming_hud","left_rail"],"description":"Optionales automatisches Komplett-Layout für alle aktivierten Widgets"},"widgetTextColor":{"type":"string","description":"Globale Standard-Schriftfarbe für alle Widgets (Hex #RRGGBB oder leer zum Zurücksetzen)"},"widgetBackgroundColor":{"type":"string","description":"Globale Standard-Hintergrundfarbe für alle Widgets (Hex #RRGGBB, 'transparent' oder leer zum Zurücksetzen)"},"widgetBackgroundOpacity":{"type":"number","description":"Deckkraft für eigene Widget-Hintergrundfarben (0.0..1.0)"},"widgets":{"type":"array","description":"Einzelne Widget-Änderungen","items":{"type":"object","properties":{"key":{"type":"string","description":"label|clock|calendar|visualizer|media|weather|system|countdown|discord|dock"},"enabled":{"type":"boolean"},"x":{"type":"number","description":"X in Pixeln ODER normalisiert 0.0..1.0 (wenn <= 1.0)"},"y":{"type":"number","description":"Y in Pixeln ODER normalisiert 0.0..1.0 (wenn <= 1.0)"},"scale":{"type":"number","description":"Skalierung 0.5..2.0"},"opacity":{"type":"number","description":"Transparenz 0.15..1.0"},"textColor":{"type":"string","description":"Eigene Schriftfarbe (#RRGGBB oder leer für Standard)"},"backgroundColor":{"type":"string","description":"Eigene Hintergrundfarbe (#RRGGBB, 'transparent' oder leer für Standard)"}},"required":["key"]}}}}"""),

        new("fancyengine_configure_look",
            "Passt Design & Desktop-Optik an: Akzentfarbe, Schriftart, Label-Text, Titelleisten, Taskleiste, Custom-Mauszeiger, Fenster-Swipe, Desktop-Symbole, Verankerung & Uhr-Optionen.",
            """{"type":"object","properties":{"accent":{"type":"string","description":"Hex-Farbe z. B. #38C6F4"},"font":{"type":"string"},"labelText":{"type":"string"},"titlebarEnabled":{"type":"boolean"},"titlebarColor":{"type":"string"},"taskbarEnabled":{"type":"boolean"},"taskbarHideOnDesktop":{"type":"boolean"},"taskbarCompletelyHidden":{"type":"boolean"},"hideDesktopIcons":{"type":"boolean"},"embedInDesktop":{"type":"boolean"},"customCursorEnabled":{"type":"boolean"},"customCursorStyle":{"type":"string"},"customCursorSize":{"type":"integer"},"windowSwipeOwnEnabled":{"type":"boolean"},"windowSwipeExternalEnabled":{"type":"boolean"},"windowSwipeDirection":{"type":"string"},"clock24h":{"type":"boolean"},"clockShowSeconds":{"type":"boolean"},"weatherCity":{"type":"string"}}}"""),

        new("fancyengine_manage_dock",
            "Verwaltet angeheftete Apps im FancyEngine-Dock: Apps hinzufügen, entfernen oder komplett neu setzen.",
            """{"type":"object","properties":{"action":{"type":"string","enum":["add","remove","replace","clear"],"description":"Aktion auf dem Dock"},"items":{"type":"array","items":{"type":"object","properties":{"name":{"type":"string"},"path":{"type":"string","description":"Optionaler Pfad; wenn leer, wird automatisch in installierten Apps gesucht"},"args":{"type":"string"}}}}},"required":["action"]}"""),

        new("fancyengine_manage_desktop_apps",
            "Verwaltet Desktop-App-Symbole auf dem FancyEngine-Desktop (hinzufügen, entfernen, leeren).",
            """{"type":"object","properties":{"action":{"type":"string","enum":["add","remove","clear"]},"name":{"type":"string"},"path":{"type":"string"}},"required":["action"]}"""),

        new("fancyengine_set_wallpaper",
            "Setzt das aktive Hintergrundbild/Video/Szene, schaltet Custom-Wallpaper ein/aus oder ändert Ton & Zufallsmodus.",
            """{"type":"object","properties":{"enabled":{"type":"boolean"},"file":{"type":"string","description":"Dateiname aus fancyengine_list_wallpapers oder voller Pfad"},"muted":{"type":"boolean"},"volume":{"type":"number","description":"0.0..1.0"},"randomEnabled":{"type":"boolean"}}}"""),

        new("fancyengine_manage_wallpaper_schedules",
            "Verwaltet datumsbasierte Wallpaper-Zeitpläne (list, add, update, remove, set_enabled, clear), z. B. Winter- oder Event-Wallpaper für bestimmte Zeiträume (MM-dd, dd.MM.yyyy oder yyyy-MM-dd).",
            """{"type":"object","properties":{"action":{"type":"string","enum":["list","add","update","remove","set_enabled","clear"],"description":"Aktion auf den Wallpaper-Zeitplänen"},"id":{"type":"string","description":"Eintrags-ID für update/remove"},"index":{"type":"integer","description":"0-basierter Index für update/remove (alternativ zu id)"},"name":{"type":"string","description":"Optionaler Name (z. B. 'Weihnachten')"},"startDate":{"type":"string","description":"Startdatum: MM-dd, dd.MM., dd.MM.yyyy oder yyyy-MM-dd"},"endDate":{"type":"string","description":"Enddatum: MM-dd, dd.MM., dd.MM.yyyy oder yyyy-MM-dd"},"repeatYearly":{"type":"boolean","description":"Jährlich wiederholen (Standard true bei MM-dd/dd.MM., false bei Datum mit Jahr)"},"file":{"type":"string","description":"Dateiname aus fancyengine_list_wallpapers oder lokaler Pfad"},"wallpaper":{"type":"string","description":"Alias für file"},"importToLibrary":{"type":"boolean","description":"Externe Bild-/Video-Datei automatisch in die FancyEngine-Bibliothek kopieren (Standard true)"},"enabled":{"type":"boolean","description":"Bei set_enabled: globaler Zeitplan-Schalter; bei add/update: Eintrag aktiv"}},"required":["action"]}"""),

        new("fancyengine_os_modules",
            "Schaltet einzelne FancyEngine-OS-Module oder den kompletten OS-Modus ein/aus.",
            """{"type":"object","properties":{"preset":{"type":"string","enum":["os_mode_on","windows_default"],"description":"Optionaler Komplett-Schalter"},"modules":{"type":"object","description":"Schlüssel: taskbar, startmenu, wallpaper, dock, widgets, titlebar, cursor, swipe, desktop_icons, notifications, boot, sound_boost, rgb, keyboard_rgb, taskmgr -> true/false"}}}"""),

        new("fancyengine_launch_app",
            "Startet eine installierte App, Datei oder URL (sucht bei Bedarf automatisch nach dem App-Namen).",
            """{"type":"object","properties":{"target":{"type":"string","description":"App-Name (z. B. 'Spotify', 'Discord'), EXE-Pfad oder URL"},"args":{"type":"string"}},"required":["target"]}"""),

        new("fancyengine_arrange_windows",
            "Verteilt und arrangiert offene App-Fenster intelligent auf Monitoren (Splitscreen, Drittel, 2x2-Grid, Haupt+Seitenleiste, Multi-Monitor-Verteilung) oder steuert ein einzelnes Fenster (move/focus/minimize/maximize/restore/close).",
            """{"type":"object","properties":{"layout":{"type":"string","enum":["split_left_right","split_thirds","grid_2x2","focus_main_side","cascade","distribute_monitors"],"description":"Automatisches Multi-Fenster-Layout"},"monitorIndex":{"type":"integer","description":"Ziel-Monitor (0-basiert, Standard 0)"},"gapPx":{"type":"integer","description":"Abstand zwischen Fenstern in Pixeln (Standard 12)"},"filter":{"type":"array","items":{"type":"string"},"description":"Optionale Liste von Prozessnamen/Titeln, die verteilt werden sollen"},"action":{"type":"string","enum":["move","focus","minimize","maximize","restore","close"],"description":"Einzel-Fenster-Aktion (mit hwnd oder processName)"},"hwnd":{"type":"integer"},"processName":{"type":"string"},"x":{"type":"integer"},"y":{"type":"integer"},"width":{"type":"integer"},"height":{"type":"integer"}}}"""),

        new("fancyengine_popup",
            "Zeigt ein minimalistisches FancyEngine-Glas-Popup oben rechts auf dem Desktop (klaut keinen Fokus) – ideal für Statusmeldungen, Fertig-Hinweise oder Warnungen.",
            """{"type":"object","properties":{"title":{"type":"string"},"message":{"type":"string"},"kind":{"type":"string","enum":["info","success","warning","error"]},"durationSec":{"type":"number","description":"Anzeigedauer in Sekunden (Standard 6)"},"actionLabel":{"type":"string","description":"Optionaler Button-Text im Popup"},"actionPage":{"type":"string","description":"Optionaler Einstellungs-Tab beim Klick (home, os, desktop, wallpaper, rgb, keyboard, taskmgr, mcp)"}},"required":["title","message"]}"""),

        new("fancyengine_ask",
            "Zeigt dem Nutzer ein interaktives Glas-Popup mit 2–6 klickbaren Entscheidungs-Buttons direkt auf dem Desktop und liefert die geklickte Antwort zurück.",
            """{"type":"object","properties":{"title":{"type":"string"},"question":{"type":"string"},"options":{"type":"array","items":{"type":"string"},"minItems":2,"maxItems":6},"timeoutSec":{"type":"integer","description":"Timeout in Sekunden (Standard 90)"}},"required":["title","question","options"]}"""),

        new("fancyengine_form",
            "Zeigt ein interaktives Glas-Formular auf dem Desktop (für mehrere Einstellungen auf einmal bei Ersteinrichtung/Konfiguration) und gibt die ausgefüllten Werte zurück.",
            """{"type":"object","properties":{"title":{"type":"string"},"subtitle":{"type":"string"},"fields":{"type":"array","items":{"type":"object","properties":{"name":{"type":"string"},"label":{"type":"string"},"type":{"type":"string","enum":["text","textarea","number","select","checkbox"]},"defaultValue":{"type":"string"},"options":{"type":"array","items":{"type":"string"}},"required":{"type":"boolean"}},"required":["name","label"]}},"timeoutSec":{"type":"integer"}},"required":["title","fields"]}"""),

        new("fancyengine_set_pc_rgb",
            "Steuert die PC-Beleuchtung (MSI Mystic Light HID): Modus, Farben, Verlauf-Preset, Helligkeit, Tempo, Live-Gaming-Auto-Switch.",
            """{"type":"object","properties":{"enabled":{"type":"boolean"},"mode":{"type":"string","enum":["static","accent","gradient","breathing","rainbow","gaming","off"]},"color1":{"type":"string"},"color2":{"type":"string"},"preset":{"type":"string"},"brightness":{"type":"number"},"speed":{"type":"number"},"gamingAutoSwitch":{"type":"boolean"}}}"""),

        new("fancyengine_set_keyboard_rgb",
            "Steuert Tastatur-RGB (MonsGeek FUN68 ISO HE nativ + OpenRGB-Tastaturen): Modus, 20 Hardware-Effekte, Live-Gaming-Mode, Farben, Helligkeit, Tempo & individuelle Per-Key-Farben (z. B. {'w':'#00E5FF','a':'#00E5FF'}).",
            """{"type":"object","properties":{"enabled":{"type":"boolean"},"mode":{"type":"string","enum":["perkey","gaming","static","gradient","hw_effect","breathing","rainbow","audio","accent","sync_pc","off"]},"hwEffect":{"type":"integer","description":"Hardware-Effekt-ID 1..24 (z. B. 4=Welle, 5=Ripple, 8=Reaktiv, 17=Aurora, 24=Feuerwerk)"},"hwDazzle":{"type":"boolean"},"color1":{"type":"string"},"color2":{"type":"string"},"preset":{"type":"string"},"brightness":{"type":"number"},"speed":{"type":"number"},"gamingAutoSwitch":{"type":"boolean"},"layout":{"type":"string","enum":["iso_de","iso_uk","ansi"]},"perKeyColors":{"type":"object","description":"KeyId -> #RRGGBB Map (esc, 1..0, q..p, a..l, w, s, d, space, enter_iso, up, down, left, right, ...)"},"uploadPerKey":{"type":"boolean","description":"Per-Key-Profil direkt auf die Tastatur übertragen"},"reprobe":{"type":"boolean","description":"Tastaturen neu scannen"}}}"""),

        new("fancyengine_set_audio",
            "Steuert Lautstärke, Stummschaltung, einzelne App-Lautstärken und den Sound-Booster.",
            """{"type":"object","properties":{"volumePercent":{"type":"number","description":"System-Ausgabelautstärke 0..100"},"appName":{"type":"string","description":"Optional: Lautstärke einer bestimmten App setzen (z. B. 'Spotify')"},"appVolumePercent":{"type":"number"},"appMute":{"type":"boolean"},"soundBoostEnabled":{"type":"boolean"},"soundBoostPercent":{"type":"number","description":"100..250"},"bassBoostDb":{"type":"number","description":"0..12"}}}"""),

        new("fancyengine_manage_process",
            "Steuert den FancyEngine Task-Manager und Windows-Prozesse: Task-Manager öffnen, Einstellungs-Seite öffnen, Prozess per PID/Name beenden oder Priorität ändern.",
            """{"type":"object","properties":{"action":{"type":"string","enum":["open_taskmgr","open_settings","kill","kill_tree","set_priority"]},"page":{"type":"string","description":"Für open_settings: home, os, desktop, presets, dock, startmenu, wallpaper, look, cursor, rgb, keyboard, taskbar, taskmgr, volume, notify, mcp, system"},"pid":{"type":"integer"},"processName":{"type":"string"},"priority":{"type":"string","enum":["realtime","high","above_normal","normal","below_normal","idle"]}},"required":["action"]}"""),
    ];

    static JsonObject BuildToolsListResult()
    {
        var arr = new JsonArray();
        foreach (var t in ToolDefinitions)
        {
            arr.Add(new JsonObject
            {
                ["name"] = t.Name,
                ["description"] = t.Desc,
                ["inputSchema"] = JsonNode.Parse(t.SchemaJson)
            });
        }
        return new JsonObject { ["tools"] = arr };
    }

    // =========================================================================
    //  Tool Execution Dispatcher
    // =========================================================================
    static async Task<JsonObject> HandleToolCallAsync(JsonObject? p)
    {
        string name = AsString(p?["name"]) ?? "";
        var args = p?["arguments"] as JsonObject ?? new JsonObject();

        LastToolCalled = name;
        LastCallTime = DateTime.Now;
        NotifyState();

        var s = Config.Current;
        if (!s.McpEnabled)
            return MakeToolTextResult("FancyEngine MCP ist deaktiviert. Bitte in FancyEngine → KI & MCP aktivieren.", isError: true);
        if (Application.Current is App app && app.IsLocked)
            return MakeToolTextResult("FancyEngine ist aktuell gesperrt (PIN-Sperrbildschirm aktiv).", isError: true);

        try
        {
            return name switch
            {
                "fancyengine_overview" => MakeToolTextResult(await RunOnUiAsync(BuildOverviewJson)),
                "fancyengine_screenshot" => HandleScreenshot(args),
                "fancyengine_get_config" => MakeToolTextResult(await RunOnUiAsync(BuildSanitizedConfigJson)),
                "fancyengine_list_windows" => MakeToolTextResult(JsonSerializer.Serialize(EnumerateTopWindows(GetBool(args, "includeMinimized") ?? true), JsonOut)),
                "fancyengine_list_installed_apps" => await HandleListAppsAsync(args),
                "fancyengine_list_wallpapers" => MakeToolTextResult(BuildWallpapersJson()),
                "fancyengine_list_presets" => MakeToolTextResult(BuildPresetsJson()),
                "fancyengine_system_stats" => MakeToolTextResult(BuildSystemStatsJson(GetInt(args, "topProcesses") ?? 15)),

                "fancyengine_apply_preset" => await RunOnUiAsync(() => HandleApplyPreset(args)),
                "fancyengine_configure_widgets" => await RunOnUiAsync(() => HandleConfigureWidgets(args)),
                "fancyengine_configure_look" => await RunOnUiAsync(() => HandleConfigureLook(args)),
                "fancyengine_manage_dock" => await HandleManageDockAsync(args),
                "fancyengine_manage_desktop_apps" => await RunOnUiAsync(() => HandleManageDesktopApps(args)),
                "fancyengine_set_wallpaper" => await RunOnUiAsync(() => HandleSetWallpaper(args)),
                "fancyengine_manage_wallpaper_schedules" => await RunOnUiAsync(() => HandleManageWallpaperSchedules(args)),
                "fancyengine_os_modules" => await RunOnUiAsync(() => HandleOsModules(args)),

                "fancyengine_launch_app" => await HandleLaunchAppAsync(args),
                "fancyengine_arrange_windows" => HandleArrangeWindows(args),

                "fancyengine_popup" => HandlePopup(args),
                "fancyengine_ask" => await HandleAskAsync(args),
                "fancyengine_form" => await HandleFormAsync(args),

                "fancyengine_set_pc_rgb" => await RunOnUiAsync(() => HandleSetPcRgb(args)),
                "fancyengine_set_keyboard_rgb" => await RunOnUiAsync(() => HandleSetKeyboardRgb(args)),
                "fancyengine_set_audio" => await RunOnUiAsync(() => HandleSetAudio(args)),
                "fancyengine_manage_process" => await RunOnUiAsync(() => HandleManageProcess(args)),

                _ => MakeToolTextResult($"Unbekanntes Tool: {name}", isError: true)
            };
        }
        catch (Exception ex)
        {
            Config.Log(ex);
            return MakeToolTextResult($"Fehler bei {name}: {ex.Message}", isError: true);
        }
    }

    // ---- Implementierungen der Tools ----

    static string BuildOverviewJson()
    {
        var s = Config.Current;
        var screens = WF.Screen.AllScreens.Select((sc, i) => new
        {
            index = i,
            primary = sc.Primary,
            bounds = new { x = sc.Bounds.X, y = sc.Bounds.Y, w = sc.Bounds.Width, h = sc.Bounds.Height },
            workArea = new { x = sc.WorkingArea.X, y = sc.WorkingArea.Y, w = sc.WorkingArea.Width, h = sc.WorkingArea.Height }
        }).ToArray();

        var widgets = App.WidgetTypes.Select(w =>
        {
            var cfg = s.Widget(w.Key);
            return new { key = w.Key, name = w.Name, enabled = cfg.Enabled, x = cfg.X, y = cfg.Y, scale = cfg.Scale, opacity = cfg.Opacity, textColor = cfg.TextColor, backgroundColor = cfg.BackgroundColor };
        }).ToArray();

        var curSched = s.WallpaperEnabled ? WallpaperEngine.ActiveScheduleEntry() : null;

        return JsonSerializer.Serialize(new
        {
            version = AutoUpdater.CurrentVersionText,
            isFreshSetup = string.IsNullOrWhiteSpace(s.ActivePreset) && string.IsNullOrWhiteSpace(s.WallpaperFile),
            screens,
            theme = new { s.Accent, s.Font, s.LabelText, s.ActivePreset, s.AppBackdrop, s.TitlebarEnabled, s.TitlebarColor },
            osModules = new
            {
                taskbar = s.TaskbarEnabled,
                taskbarHideOnDesktop = s.TaskbarHideOnDesktop,
                taskbarCompletelyHidden = s.TaskbarCompletelyHidden,
                startMenu = s.Launcher.WinKeyMode != "off" || s.Launcher.ExtraMenuKeyEnabled,
                customWallpaper = s.WallpaperEnabled,
                dock = s.Widget("dock").Enabled,
                customCursor = s.CustomCursorEnabled,
                windowSwipe = s.WindowSwipeOwnEnabled || s.WindowSwipeExternalEnabled,
                hideDesktopIcons = s.HideDesktopIcons,
                embedInDesktop = s.EmbedInDesktop,
                notifications = s.NotificationsEnabled,
                bootAnimation = s.BootAnimation,
                soundBoost = s.SoundBoostEnabled,
                pcRgb = s.RgbEnabled,
                keyboardRgb = s.KeyboardRgbEnabled,
                customTaskManager = s.TaskManagerEnabled,
                mcp = s.McpEnabled
            },
            wallpaper = new
            {
                s.WallpaperEnabled,
                activeFile = WallpaperEngine.ActiveFile ?? s.WallpaperFile,
                activeSource = WallpaperEngine.ActiveSourceLabel,
                libraryCount = WallpaperEngine.Library().Length,
                s.WallpaperMuted,
                s.WallpaperVolume,
                s.WallpaperRandomEnabled,
                wallpaperScheduleEnabled = s.WallpaperScheduleEnabled,
                activeSchedule = curSched != null ? FormatScheduleDto(curSched, true) : null,
                wallpaperSchedules = (s.WallpaperSchedules ?? []).Select(e =>
                    FormatScheduleDto(e, curSched != null && ReferenceEquals(e, curSched))).ToArray()
            },
            widgets,
            dockItems = s.DockItems.Select(d => new { d.Name, d.Path }).ToArray(),
            desktopApps = s.DesktopApps.Select(a => new { a.Name, a.Path }).ToArray(),
            audio = new { output = VolumeEngine.OutputName(), volumePercent = Math.Round(VolumeEngine.GetOutput() * 100), s.SoundBoostEnabled, s.SoundBoostPercent, s.SoundBassBoostDb },
            pcRgb = new { s.RgbEnabled, s.RgbMode, RgbEngine.HardwareFound, RgbEngine.DeviceLabel, RgbEngine.GamingActiveNow },
            keyboardRgb = new
            {
                s.KeyboardRgbEnabled,
                s.KeyboardRgbMode,
                KeyboardRgbEngine.ActiveControllerReady,
                KeyboardRgbEngine.PrimaryDeviceLabel,
                KeyboardRgbEngine.NeedsResourcesToControl,
                resourcesInstalled = KeyboardResourceManager.AllResourcesInstalled,
                detectedKeyboards = KeyboardRgbEngine.DetectedKeyboards.Select(k => new { k.ProductName, k.Brand, k.ConnectionType, status = k.Status.ToString(), k.StatusNote, vid = $"0x{k.VendorId:X4}", pid = $"0x{k.ProductId:X4}", k.DeviceId }).ToArray()
            },
            openWindowCount = EnumerateTopWindows(includeMinimized: false).Count
        }, JsonOut);
    }

    static string BuildSanitizedConfigJson()
    {
        var raw = JsonSerializer.SerializeToNode(Config.Current) as JsonObject ?? new JsonObject();
        raw.Remove("PinHash");
        raw.Remove("PinSalt");
        return raw.ToJsonString(JsonOut);
    }

    static JsonObject HandleScreenshot(JsonObject args)
    {
        if (!Config.Current.McpAllowScreenshots)
            return MakeToolTextResult("Screenshots sind in den MCP-Einstellungen deaktiviert.", isError: true);

        string target = GetStr(args, "target") ?? "primary";
        int monitorIdx = GetInt(args, "monitorIndex") ?? 0;
        int maxW = Math.Clamp(GetInt(args, "maxWidth") ?? 1280, 640, 1920);
        long quality = Math.Clamp(GetInt(args, "quality") ?? 75, 40, 95);

        SD.Rectangle rect;
        var all = WF.Screen.AllScreens;
        if (all.Length == 0)
            return MakeToolTextResult("Kein Bildschirm erkannt.", isError: true);
        var primaryScreen = WF.Screen.PrimaryScreen ?? all[0];

        if (target == "all")
        {
            int l = all.Min(s => s.Bounds.Left), t = all.Min(s => s.Bounds.Top);
            int r = all.Max(s => s.Bounds.Right), b = all.Max(s => s.Bounds.Bottom);
            rect = new SD.Rectangle(l, t, r - l, b - t);
        }
        else if (target == "monitor" && monitorIdx >= 0 && monitorIdx < all.Length)
        {
            rect = all[monitorIdx].Bounds;
        }
        else if (target == "foreground")
        {
            var fg = Native.GetForegroundWindow();
            if (fg != IntPtr.Zero && Native.GetWindowRect(fg, out var wr) && wr.right > wr.left && wr.bottom > wr.top)
                rect = new SD.Rectangle(wr.left, wr.top, wr.right - wr.left, wr.bottom - wr.top);
            else
                rect = primaryScreen.Bounds;
        }
        else
        {
            rect = primaryScreen.Bounds;
        }

        using var full = new SD.Bitmap(Math.Max(1, rect.Width), Math.Max(1, rect.Height), SDI.PixelFormat.Format24bppRgb);
        using (var g = SD.Graphics.FromImage(full))
            g.CopyFromScreen(rect.Left, rect.Top, 0, 0, rect.Size, SD.CopyPixelOperation.SourceCopy);

        int outW = full.Width > maxW ? maxW : full.Width;
        int outH = Math.Max(1, (int)Math.Round(full.Height * (outW / (double)full.Width)));

        using var scaled = outW == full.Width ? (SD.Bitmap)full.Clone() : new SD.Bitmap(outW, outH, SDI.PixelFormat.Format24bppRgb);
        if (outW != full.Width)
        {
            using var g = SD.Graphics.FromImage(scaled);
            g.InterpolationMode = SD.Drawing2D.InterpolationMode.HighQualityBicubic;
            g.DrawImage(full, 0, 0, outW, outH);
        }

        using var ms = new MemoryStream();
        var jpgCodec = SDI.ImageCodecInfo.GetImageEncoders().First(c => c.MimeType == "image/jpeg");
        using var ep = new SDI.EncoderParameters(1);
        ep.Param[0] = new SDI.EncoderParameter(SDI.Encoder.Quality, quality);
        scaled.Save(ms, jpgCodec, ep);

        string b64 = Convert.ToBase64String(ms.ToArray());
        return new JsonObject
        {
            ["content"] = new JsonArray
            {
                new JsonObject { ["type"] = "text", ["text"] = $"Screenshot ({target}, original {rect.Width}x{rect.Height}, skaliert {outW}x{outH}, {ms.Length / 1024} KB)" },
                new JsonObject { ["type"] = "image", ["data"] = b64, ["mimeType"] = "image/jpeg" }
            }
        };
    }

    static async Task<JsonObject> HandleListAppsAsync(JsonObject args)
    {
        string q = (GetStr(args, "query") ?? "").Trim();
        int limit = Math.Clamp(GetInt(args, "limit") ?? 40, 1, 200);
        var all = await AppIndex.GetAsync();
        var hits = all
            .Where(a => string.IsNullOrEmpty(q) || a.Name.Contains(q, StringComparison.OrdinalIgnoreCase) || a.Target.Contains(q, StringComparison.OrdinalIgnoreCase))
            .Take(limit)
            .Select(a => new { a.Name, a.Target })
            .ToArray();
        return MakeToolTextResult(JsonSerializer.Serialize(new { totalInstalled = all.Count, returned = hits.Length, apps = hits }, JsonOut));
    }

    static string BuildWallpapersJson()
    {
        var lib = WallpaperEngine.Library();
        return JsonSerializer.Serialize(new
        {
            enabled = Config.Current.WallpaperEnabled,
            active = WallpaperEngine.ActiveFile ?? Config.Current.WallpaperFile,
            items = lib.Select(f => new { name = WallpaperEngine.GetDisplayName(f), file = f }).ToArray()
        }, JsonOut);
    }

    static string BuildPresetsJson() => JsonSerializer.Serialize(
        HomescreenPresets.All.Select(p => new { p.Id, p.Name, p.Description, p.Accent, p.Font, p.LabelText, p.EnabledWidgets }).ToArray(),
        JsonOut);

    static string BuildSystemStatsJson(int topN = 15)
    {
        var mem = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
        GlobalMemoryStatusEx(ref mem);
        double ramTotal = mem.ullTotalPhys / 1073741824.0;
        double ramAvail = mem.ullAvailPhys / 1073741824.0;

        var top = new List<object>();
        var procs = Process.GetProcesses();
        try
        {
            var sorted = procs
                .Select(p =>
                {
                    long ws = 0; string name = ""; int pid = 0;
                    try { ws = p.WorkingSet64; name = p.ProcessName; pid = p.Id; } catch { }
                    return (pid, name, ramMb: Math.Round(ws / 1048576.0, 1));
                })
                .Where(x => x.pid > 0)
                .OrderByDescending(x => x.ramMb)
                .Take(Math.Clamp(topN, 1, 50));
            foreach (var x in sorted) top.Add(new { x.pid, x.name, x.ramMb });
        }
        finally { foreach (var p in procs) p.Dispose(); }

        var drives = DriveInfo.GetDrives().Where(d => d.IsReady && d.DriveType == DriveType.Fixed)
            .Select(d => new { name = d.Name, label = d.VolumeLabel, freeGb = Math.Round(d.AvailableFreeSpace / 1073741824.0, 1), totalGb = Math.Round(d.TotalSize / 1073741824.0, 1) }).ToArray();

        return JsonSerializer.Serialize(new
        {
            ramUsedGb = Math.Round(ramTotal - ramAvail, 2),
            ramTotalGb = Math.Round(ramTotal, 2),
            ramPercent = mem.dwMemoryLoad,
            processCount = procs.Length,
            drives,
            topByRam = top,
            pcRgb = new { RgbEngine.HardwareFound, RgbEngine.DeviceLabel },
            keyboards = KeyboardRgbEngine.DetectedKeyboards.Select(k => new { k.ProductName, status = k.Status.ToString(), k.StatusNote }).ToArray()
        }, JsonOut);
    }

    static JsonObject HandleApplyPreset(JsonObject args)
    {
        string id = GetStr(args, "presetId") ?? "";
        if (string.Equals(id, "restore", StringComparison.OrdinalIgnoreCase))
        {
            bool ok = HomescreenPresets.RestoreSnapshot();
            if (ok) App.Current.ApplySettings();
            return MakeToolTextResult(ok ? "Vorheriges Layout wiederhergestellt." : "Kein Backup-Snapshot vorhanden.", !ok);
        }
        var preset = HomescreenPresets.All.FirstOrDefault(p =>
            p.Id.Equals(id, StringComparison.OrdinalIgnoreCase) || p.Name.Equals(id, StringComparison.OrdinalIgnoreCase));
        if (preset == null)
            return MakeToolTextResult($"Preset '{id}' nicht gefunden. Verfügbar: {string.Join(", ", HomescreenPresets.All.Select(x => x.Id))}", isError: true);

        HomescreenPresets.Apply(preset);
        App.Current.ApplySettings();
        return MakeToolTextResult($"Preset '{preset.Name}' ({preset.Id}) angewendet.");
    }

    static JsonObject HandleConfigureWidgets(JsonObject args)
    {
        var s = Config.Current;
        var wa = SystemParameters.WorkArea;

        string? auto = GetStr(args, "autoLayout");
        if (!string.IsNullOrWhiteSpace(auto))
        {
            ApplyAutoWidgetLayout(s, wa, auto);
        }

        if (args.ContainsKey("widgetTextColor"))
        {
            var tc = GetStr(args, "widgetTextColor")?.Trim();
            s.WidgetTextColor = string.IsNullOrEmpty(tc) ? null : (Theme.TryParse(tc, out _) ? tc : s.WidgetTextColor);
        }
        if (args.ContainsKey("widgetBackgroundColor"))
        {
            var bc = GetStr(args, "widgetBackgroundColor")?.Trim();
            s.WidgetBackgroundColor = string.IsNullOrEmpty(bc)
                ? null
                : (bc.Equals("transparent", StringComparison.OrdinalIgnoreCase) || Theme.TryParse(bc, out _) ? bc : s.WidgetBackgroundColor);
        }
        if (GetDouble(args, "widgetBackgroundOpacity") is double bOp)
            s.WidgetBackgroundOpacity = Math.Clamp(bOp, 0.0, 1.0);

        if (args["widgets"] is JsonArray arr)
        {
            foreach (var item in arr.OfType<JsonObject>())
            {
                string key = GetStr(item, "key") ?? "";
                if (string.IsNullOrWhiteSpace(key)) continue;
                var w = s.Widget(key);
                if (GetBool(item, "enabled") is bool en) w.Enabled = en;
                if (GetDouble(item, "x") is double x) w.X = x <= 1.0 && x >= 0 ? wa.Left + wa.Width * x : Math.Clamp(x, wa.Left, wa.Right - 80);
                if (GetDouble(item, "y") is double y) w.Y = y <= 1.0 && y >= 0 ? wa.Top + wa.Height * y : Math.Clamp(y, wa.Top, wa.Bottom - 60);
                if (GetDouble(item, "scale") is double sc) w.Scale = Math.Clamp(sc, 0.5, 2.0);
                if (GetDouble(item, "opacity") is double op) w.Opacity = Math.Clamp(op, 0.15, 1.0);
                if (item.ContainsKey("textColor"))
                {
                    var tc = GetStr(item, "textColor")?.Trim();
                    w.TextColor = string.IsNullOrEmpty(tc) ? null : (Theme.TryParse(tc, out _) ? tc : w.TextColor);
                }
                if (item.ContainsKey("backgroundColor"))
                {
                    var bc = GetStr(item, "backgroundColor")?.Trim();
                    w.BackgroundColor = string.IsNullOrEmpty(bc)
                        ? null
                        : (bc.Equals("transparent", StringComparison.OrdinalIgnoreCase) || Theme.TryParse(bc, out _) ? bc : w.BackgroundColor);
                }
            }
        }

        Config.Save();
        App.Current.ApplySettings();
        return MakeToolTextResult("Widgets aktualisiert und gespeichert.");
    }

    static void ApplyAutoWidgetLayout(ShellSettings s, Rect wa, string layout)
    {
        void Place(string key, bool on, double nx, double ny, double scale = 1.0, double op = 1.0)
        {
            var w = s.Widget(key);
            w.Enabled = on;
            w.X = Math.Round(wa.Left + wa.Width * nx);
            w.Y = Math.Round(wa.Top + wa.Height * ny);
            w.Scale = scale;
            w.Opacity = op;
        }

        switch (layout.ToLowerInvariant())
        {
            case "minimal":
                Place("label", true, 0.03, 0.04, 1.0, 0.92);
                Place("clock", true, 0.78, 0.04, 1.05, 0.96);
                Place("dock", true, 0.35, 0.88, 1.0, 0.95);
                foreach (var k in new[] { "calendar", "visualizer", "media", "weather", "system", "countdown", "discord" })
                    s.Widget(k).Enabled = false;
                break;
            case "gaming_hud":
                Place("label", true, 0.025, 0.03);
                Place("system", true, 0.025, 0.12);
                Place("media", true, 0.025, 0.72);
                Place("clock", true, 0.78, 0.03);
                Place("visualizer", true, 0.36, 0.78);
                Place("dock", true, 0.34, 0.89);
                s.Widget("calendar").Enabled = false;
                break;
            case "left_rail":
                Place("label", true, 0.025, 0.03);
                Place("clock", true, 0.025, 0.11);
                Place("calendar", true, 0.025, 0.30);
                Place("system", true, 0.025, 0.56);
                Place("media", true, 0.025, 0.75);
                Place("dock", true, 0.35, 0.89);
                break;
            default: // clean_corners
                Place("label", true, 0.03, 0.04);
                Place("media", true, 0.03, 0.74);
                Place("clock", true, 0.78, 0.04);
                Place("calendar", true, 0.79, 0.24);
                Place("visualizer", true, 0.38, 0.78);
                Place("dock", true, 0.34, 0.89);
                break;
        }
    }

    static JsonObject HandleConfigureLook(JsonObject args)
    {
        var s = Config.Current;
        if (GetStr(args, "accent") is string acc && Theme.TryParse(acc, out _)) { s.Accent = acc; Theme.Apply(acc); }
        if (GetStr(args, "font") is string f && !string.IsNullOrWhiteSpace(f)) s.Font = f;
        if (GetStr(args, "labelText") is string lt) s.LabelText = lt;
        if (GetBool(args, "titlebarEnabled") is bool tb) s.TitlebarEnabled = tb;
        if (GetStr(args, "titlebarColor") is string tbc && Theme.TryParse(tbc, out _)) s.TitlebarColor = tbc;
        if (GetBool(args, "taskbarEnabled") is bool tbe) s.TaskbarEnabled = tbe;
        if (GetBool(args, "taskbarHideOnDesktop") is bool tbh) s.TaskbarHideOnDesktop = tbh;
        if (GetBool(args, "taskbarCompletelyHidden") is bool tbch) s.TaskbarCompletelyHidden = tbch;
        if (GetBool(args, "hideDesktopIcons") is bool hdi) s.HideDesktopIcons = hdi;
        if (GetBool(args, "embedInDesktop") is bool emb) s.EmbedInDesktop = emb;
        if (GetBool(args, "customCursorEnabled") is bool cc) s.CustomCursorEnabled = cc;
        if (GetStr(args, "customCursorStyle") is string ccs) s.CustomCursorStyle = ccs;
        if (GetInt(args, "customCursorSize") is int ccz) s.CustomCursorSize = Math.Clamp(ccz, 24, 96);
        if (GetBool(args, "windowSwipeOwnEnabled") is bool wso) s.WindowSwipeOwnEnabled = wso;
        if (GetBool(args, "windowSwipeExternalEnabled") is bool wse) s.WindowSwipeExternalEnabled = wse;
        if (GetStr(args, "windowSwipeDirection") is string wsd) s.WindowSwipeDirection = wsd;
        if (GetBool(args, "clock24h") is bool c24) s.Clock24h = c24;
        if (GetBool(args, "clockShowSeconds") is bool cs) s.ClockShowSeconds = cs;
        if (GetStr(args, "weatherCity") is string wc) s.WeatherCity = wc;

        Config.Save();
        App.Current.ApplySettings();
        return MakeToolTextResult("Aussehen & Desktop-Optionen übernommen.");
    }

    static async Task<JsonObject> HandleManageDockAsync(JsonObject args)
    {
        string action = (GetStr(args, "action") ?? "").ToLowerInvariant();
        var installed = await AppIndex.GetAsync();

        return await RunOnUiAsync(() =>
        {
            var s = Config.Current;
            if (action == "clear") { s.DockItems.Clear(); }
            else if (action == "replace") { s.DockItems.Clear(); AddItems(); }
            else if (action == "add") { AddItems(); }
            else if (action == "remove" && args["items"] is JsonArray remArr)
            {
                var names = remArr.OfType<JsonObject>().Select(x => GetStr(x, "name") ?? "").Where(x => x.Length > 0).ToHashSet(StringComparer.OrdinalIgnoreCase);
                s.DockItems.RemoveAll(d => names.Contains(d.Name));
            }

            void AddItems()
            {
                if (args["items"] is not JsonArray arr) return;
                foreach (var it in arr.OfType<JsonObject>())
                {
                    string name = GetStr(it, "name") ?? "";
                    string path = GetStr(it, "path") ?? "";
                    if (string.IsNullOrWhiteSpace(path) && !string.IsNullOrWhiteSpace(name))
                    {
                        var found = installed.FirstOrDefault(a => a.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
                                    ?? installed.FirstOrDefault(a => a.Name.Contains(name, StringComparison.OrdinalIgnoreCase));
                        if (found != null) { path = found.Target; if (string.IsNullOrWhiteSpace(name)) name = found.Name; }
                    }
                    if (!string.IsNullOrWhiteSpace(path))
                        s.DockItems.Add(new DockItem { Name = string.IsNullOrWhiteSpace(name) ? Path.GetFileNameWithoutExtension(path) : name, Path = path, Args = GetStr(it, "args") });
                }
            }

            s.Widget("dock").Enabled = s.DockItems.Count > 0;
            Config.Save();
            App.Current.ApplySettings();
            return MakeToolTextResult($"Dock aktualisiert ({s.DockItems.Count} Apps angeheftet).");
        });
    }

    static JsonObject HandleManageDesktopApps(JsonObject args)
    {
        var s = Config.Current;
        string action = (GetStr(args, "action") ?? "").ToLowerInvariant();
        string name = GetStr(args, "name") ?? "";
        string path = GetStr(args, "path") ?? "";

        if (action == "clear") s.DesktopApps.Clear();
        else if (action == "add" && !string.IsNullOrWhiteSpace(path))
            s.DesktopApps.Add(new DesktopApp { Name = string.IsNullOrWhiteSpace(name) ? Path.GetFileNameWithoutExtension(path) : name, Path = path });
        else if (action == "remove" && !string.IsNullOrWhiteSpace(name))
            s.DesktopApps.RemoveAll(a => a.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

        Config.Save();
        App.Current.ApplySettings();
        return MakeToolTextResult($"Desktop-Apps aktualisiert ({s.DesktopApps.Count} aktiv).");
    }

    static JsonObject HandleSetWallpaper(JsonObject args)
    {
        var s = Config.Current;
        if (GetBool(args, "enabled") is bool en) s.WallpaperEnabled = en;
        if (GetBool(args, "muted") is bool mu) s.WallpaperMuted = mu;
        if (GetDouble(args, "volume") is double vol) s.WallpaperVolume = Math.Clamp(vol, 0, 1);
        if (GetBool(args, "randomEnabled") is bool rnd) s.WallpaperRandomEnabled = rnd;
        if (GetStr(args, "file") is string file && !string.IsNullOrWhiteSpace(file))
        {
            string trimmed = file.Trim();
            if (trimmed.StartsWith(@"\\", StringComparison.Ordinal) || trimmed.StartsWith("//", StringComparison.Ordinal))
                return MakeToolTextResult("Netzwerk-/UNC-Pfade sind aus Sicherheitsgründen nicht erlaubt.", isError: true);
            string resolved = trimmed;
            if (!File.Exists(resolved))
            {
                var hit = WallpaperEngine.Library().FirstOrDefault(f =>
                    Path.GetFileName(f).Equals(trimmed, StringComparison.OrdinalIgnoreCase) ||
                    WallpaperEngine.GetDisplayName(f).Contains(trimmed, StringComparison.OrdinalIgnoreCase));
                if (hit != null) resolved = hit;
            }
            if (!File.Exists(resolved))
                return MakeToolTextResult($"Wallpaper-Datei nicht gefunden: {file}", isError: true);
            s.WallpaperFile = resolved;
            s.WallpaperEnabled = true;
        }
        Config.Save();
        App.Current.ApplySettings();
        return MakeToolTextResult($"Wallpaper aktualisiert (Aktiv: {s.WallpaperEnabled}, Datei: {s.WallpaperFile ?? "Windows-Standard"}).");
    }

    static object FormatScheduleDto(WallpaperScheduleEntry e, bool activeNow) => new
    {
        id = e.Id,
        name = e.Name,
        startDate = e.RepeatYearly ? e.StartDate.ToString("MM-dd") : e.StartDate.ToString("yyyy-MM-dd"),
        endDate = e.RepeatYearly ? e.EndDate.ToString("MM-dd") : e.EndDate.ToString("yyyy-MM-dd"),
        repeatYearly = e.RepeatYearly,
        dateRange = e.DateRangeLabel(),
        file = e.File,
        fileExists = File.Exists(e.File),
        enabled = e.Enabled,
        activeNow
    };

    static JsonObject HandleManageWallpaperSchedules(JsonObject args)
    {
        if (Application.Current is App app && app.IsLocked)
            return MakeToolTextResult("FancyEngine ist aktuell gesperrt (PIN-Sperrbildschirm aktiv).", isError: true);

        var s = Config.Current;
        s.WallpaperSchedules ??= new();
        string action = (GetStr(args, "action") ?? "").Trim().ToLowerInvariant();

        if (action == "list")
        {
            var cur = WallpaperEngine.ActiveScheduleEntry();
            return MakeToolTextResult(JsonSerializer.Serialize(new
            {
                wallpaperScheduleEnabled = s.WallpaperScheduleEnabled,
                activeScheduleId = cur?.Id,
                schedules = s.WallpaperSchedules.Select((e, idx) => new
                {
                    index = idx,
                    e.Id,
                    e.Name,
                    startDate = e.RepeatYearly ? e.StartDate.ToString("MM-dd") : e.StartDate.ToString("yyyy-MM-dd"),
                    endDate = e.RepeatYearly ? e.EndDate.ToString("MM-dd") : e.EndDate.ToString("yyyy-MM-dd"),
                    e.RepeatYearly,
                    dateRange = e.DateRangeLabel(),
                    e.File,
                    fileExists = File.Exists(e.File),
                    e.Enabled,
                    activeNow = cur != null && ReferenceEquals(e, cur)
                }).ToArray()
            }, JsonOut));
        }

        if (action == "set_enabled")
        {
            if (GetBool(args, "enabled") is not bool en)
                return MakeToolTextResult("Parameter 'enabled' (true/false) fehlt für action='set_enabled'.", isError: true);
            s.WallpaperScheduleEnabled = en;
            if (en) s.WallpaperEnabled = true;
            Config.Save();
            WallpaperEngine.Apply();
            return MakeToolTextResult($"Wallpaper-Zeitpläne {(en ? "aktiviert" : "deaktiviert")}.");
        }

        if (action == "clear")
        {
            int count = s.WallpaperSchedules.Count;
            s.WallpaperSchedules.Clear();
            Config.Save();
            WallpaperEngine.Apply();
            return MakeToolTextResult($"{count} Wallpaper-Zeitplan/-Pläne entfernt.");
        }

        if (action == "remove")
        {
            var target = FindScheduleEntry(s.WallpaperSchedules, args, out string? findErr);
            if (target == null) return MakeToolTextResult(findErr ?? "Zeitplan-Eintrag nicht gefunden.", isError: true);
            string label = string.IsNullOrWhiteSpace(target.Name) ? target.DateRangeLabel() : target.Name;
            s.WallpaperSchedules.Remove(target);
            Config.Save();
            WallpaperEngine.Apply();
            return MakeToolTextResult($"Zeitplan '{label}' ({target.Id}) entfernt.");
        }

        if (action == "add")
        {
            string? rawStart = GetStr(args, "startDate");
            string? rawEnd = GetStr(args, "endDate");
            string? rawFile = GetStr(args, "file") ?? GetStr(args, "wallpaper");
            if (string.IsNullOrWhiteSpace(rawStart) || string.IsNullOrWhiteSpace(rawEnd))
                return MakeToolTextResult("'startDate' und 'endDate' sind erforderlich (z. B. '12-01', '01.12.2026' oder '2026-12-01').", isError: true);
            if (!TryParseMcpScheduleDate(rawStart, out var startDate, out bool startHasYear))
                return MakeToolTextResult($"Ungültiges startDate: '{rawStart}'. Erlaubt: MM-dd, dd.MM., dd.MM.yyyy oder yyyy-MM-dd.", isError: true);
            if (!TryParseMcpScheduleDate(rawEnd, out var endDate, out bool endHasYear))
                return MakeToolTextResult($"Ungültiges endDate: '{rawEnd}'. Erlaubt: MM-dd, dd.MM., dd.MM.yyyy oder yyyy-MM-dd.", isError: true);
            if (string.IsNullOrWhiteSpace(rawFile))
                return MakeToolTextResult("'file' (oder 'wallpaper') ist erforderlich.", isError: true);

            bool importToLib = GetBool(args, "importToLibrary") ?? true;
            if (!ResolveSafeScheduleWallpaper(rawFile, importToLib, out var resolvedFile, out var fileErr) || resolvedFile == null)
                return MakeToolTextResult(fileErr ?? "Ungültige Wallpaper-Datei.", isError: true);

            bool repeatYearly = GetBool(args, "repeatYearly") ?? !(startHasYear && endHasYear);
            if (!repeatYearly && endDate < startDate)
                (startDate, endDate) = (endDate, startDate);

            var entry = new WallpaperScheduleEntry
            {
                Name = (GetStr(args, "name") ?? "").Trim(),
                StartDate = startDate,
                EndDate = endDate,
                RepeatYearly = repeatYearly,
                File = resolvedFile,
                Enabled = GetBool(args, "enabled") ?? true
            };
            s.WallpaperSchedules.Add(entry);
            s.WallpaperScheduleEnabled = true;
            s.WallpaperEnabled = true;
            Config.Save();
            WallpaperEngine.Apply();
            var cur = WallpaperEngine.ActiveScheduleEntry();
            return MakeToolTextResult(JsonSerializer.Serialize(new
            {
                added = FormatScheduleDto(entry, cur != null && ReferenceEquals(entry, cur))
            }, JsonOut));
        }

        if (action == "update")
        {
            var target = FindScheduleEntry(s.WallpaperSchedules, args, out string? findErr);
            if (target == null) return MakeToolTextResult(findErr ?? "Zeitplan-Eintrag nicht gefunden.", isError: true);

            if (GetStr(args, "name") is string newName)
                target.Name = newName.Trim();

            if (GetStr(args, "startDate") is string rawStart)
            {
                if (!TryParseMcpScheduleDate(rawStart, out var sd, out _))
                    return MakeToolTextResult($"Ungültiges startDate: '{rawStart}'.", isError: true);
                target.StartDate = sd;
            }
            if (GetStr(args, "endDate") is string rawEnd)
            {
                if (!TryParseMcpScheduleDate(rawEnd, out var ed, out _))
                    return MakeToolTextResult($"Ungültiges endDate: '{rawEnd}'.", isError: true);
                target.EndDate = ed;
            }
            if (GetBool(args, "repeatYearly") is bool ry)
                target.RepeatYearly = ry;
            if (!target.RepeatYearly && target.EndDate < target.StartDate)
                (target.StartDate, target.EndDate) = (target.EndDate, target.StartDate);

            if ((GetStr(args, "file") ?? GetStr(args, "wallpaper")) is string rawFile && !string.IsNullOrWhiteSpace(rawFile))
            {
                bool importToLib = GetBool(args, "importToLibrary") ?? true;
                if (!ResolveSafeScheduleWallpaper(rawFile, importToLib, out var resolvedFile, out var fileErr) || resolvedFile == null)
                    return MakeToolTextResult(fileErr ?? "Ungültige Wallpaper-Datei.", isError: true);
                target.File = resolvedFile;
            }
            if (GetBool(args, "enabled") is bool en)
                target.Enabled = en;

            Config.Save();
            WallpaperEngine.Apply();
            var cur = WallpaperEngine.ActiveScheduleEntry();
            return MakeToolTextResult(JsonSerializer.Serialize(new
            {
                updated = FormatScheduleDto(target, cur != null && ReferenceEquals(target, cur))
            }, JsonOut));
        }

        return MakeToolTextResult($"Unbekannte Aktion '{action}'. Erlaubt: list, add, update, remove, set_enabled, clear.", isError: true);
    }

    static WallpaperScheduleEntry? FindScheduleEntry(List<WallpaperScheduleEntry> list, JsonObject args, out string? error)
    {
        error = null;
        string? id = GetStr(args, "id");
        if (!string.IsNullOrWhiteSpace(id))
        {
            var byId = list.FirstOrDefault(e => e.Id.Equals(id.Trim(), StringComparison.OrdinalIgnoreCase));
            if (byId != null) return byId;
            error = $"Kein Zeitplan mit id '{id}' gefunden.";
            return null;
        }
        if (GetInt(args, "index") is int idx)
        {
            if (idx >= 0 && idx < list.Count) return list[idx];
            error = $"Index {idx} außerhalb des gültigen Bereichs (0..{Math.Max(0, list.Count - 1)}).";
            return null;
        }
        string? name = GetStr(args, "name");
        if (!string.IsNullOrWhiteSpace(name))
        {
            var byName = list.FirstOrDefault(e => e.Name.Equals(name.Trim(), StringComparison.OrdinalIgnoreCase));
            if (byName != null) return byName;
            error = $"Kein Zeitplan mit Name '{name}' gefunden.";
            return null;
        }
        error = "Bitte 'id', 'index' oder 'name' angeben.";
        return null;
    }

    static bool TryParseMcpScheduleDate(string? raw, out DateTime date, out bool hasYear)
    {
        date = default;
        hasYear = false;
        var v = (raw ?? "").Trim();
        if (v.Length == 0) return false;

        var inv = System.Globalization.CultureInfo.InvariantCulture;
        var de = System.Globalization.CultureInfo.GetCultureInfo("de-DE");

        string[] isoFull = ["yyyy-MM-dd", "yyyy-M-d"];
        if (DateTime.TryParseExact(v, isoFull, inv, System.Globalization.DateTimeStyles.None, out date))
        {
            hasYear = true;
            return true;
        }

        string[] deFull = ["dd.MM.yyyy", "d.M.yyyy", "dd.MM.yy", "d.M.yy"];
        if (DateTime.TryParseExact(v, deFull, de, System.Globalization.DateTimeStyles.None, out date))
        {
            hasYear = true;
            return true;
        }

        // Jahr-lose Formate (MM-dd / M-d / dd.MM. / d.M) -> Schaltjahr-sicher auf aktuelles Jahr abbilden
        string[] isoShort = ["MM-dd", "M-d"];
        if (DateTime.TryParseExact(v, isoShort, inv, System.Globalization.DateTimeStyles.None, out var mdIso))
        {
            int yr = (mdIso.Month == 2 && mdIso.Day == 29 && !DateTime.IsLeapYear(DateTime.Today.Year)) ? 2024 : DateTime.Today.Year;
            date = new DateTime(yr, mdIso.Month, mdIso.Day);
            return true;
        }

        var trimmed = v.TrimEnd('.');
        string[] deShort = ["dd.MM", "d.M"];
        if (DateTime.TryParseExact(trimmed, deShort, de, System.Globalization.DateTimeStyles.None, out var mdDe))
        {
            int yr = (mdDe.Month == 2 && mdDe.Day == 29 && !DateTime.IsLeapYear(DateTime.Today.Year)) ? 2024 : DateTime.Today.Year;
            date = new DateTime(yr, mdDe.Month, mdDe.Day);
            return true;
        }

        return false;
    }

    static bool ResolveSafeScheduleWallpaper(string input, bool importToLibrary, out string? resolvedPath, out string? error)
    {
        resolvedPath = null;
        error = null;
        string trimmed = input.Trim();
        if (string.IsNullOrWhiteSpace(trimmed))
        {
            error = "Wallpaper-Pfad fehlt.";
            return false;
        }

        if (trimmed.StartsWith(@"\\", StringComparison.Ordinal) || trimmed.StartsWith("//", StringComparison.Ordinal))
        {
            error = "Netzwerk-/UNC-Pfade sind aus Sicherheitsgründen nicht erlaubt.";
            return false;
        }

        if (trimmed.Contains("://", StringComparison.Ordinal) ||
            (trimmed.Contains(':', StringComparison.Ordinal) && !(trimmed.Length >= 3 && char.IsLetter(trimmed[0]) && trimmed[1] == ':' && (trimmed[2] == '\\' || trimmed[2] == '/'))))
        {
            error = "Zeitpläne unterstützen nur lokale Wallpaper-Dateien (keine URLs/URI-Schemas).";
            return false;
        }

        string? candidate = null;
        if (File.Exists(trimmed))
        {
            candidate = Path.GetFullPath(trimmed);
        }
        else
        {
            var lib = WallpaperEngine.Library();
            candidate = lib.FirstOrDefault(f => Path.GetFileName(f).Equals(trimmed, StringComparison.OrdinalIgnoreCase))
                        ?? lib.FirstOrDefault(f => WallpaperEngine.GetDisplayName(f).Equals(trimmed, StringComparison.OrdinalIgnoreCase))
                        ?? lib.FirstOrDefault(f => WallpaperEngine.GetDisplayName(f).Contains(trimmed, StringComparison.OrdinalIgnoreCase));
            if (candidate != null) candidate = Path.GetFullPath(candidate);
        }

        if (string.IsNullOrWhiteSpace(candidate) || !File.Exists(candidate))
        {
            error = $"Wallpaper-Datei nicht gefunden: {input}";
            return false;
        }

        if (!WallpaperEngine.IsImage(candidate) && !WallpaperEngine.IsVideo(candidate) &&
            !WallpaperEngine.IsWebOrScene(candidate) && !WallpaperEngine.IsApplicationWallpaper(candidate))
        {
            error = $"Dateiformat wird als Wallpaper nicht unterstützt: {Path.GetFileName(candidate)}";
            return false;
        }

        if (importToLibrary && (WallpaperEngine.IsImage(candidate) || WallpaperEngine.IsVideo(candidate)))
        {
            string libRoot = Path.GetFullPath(Config.WallpaperDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                             + Path.DirectorySeparatorChar;
            if (!candidate.StartsWith(libRoot, StringComparison.OrdinalIgnoreCase))
                candidate = WallpaperEngine.Import(candidate);
        }

        resolvedPath = candidate;
        return true;
    }

    static JsonObject HandleOsModules(JsonObject args)
    {
        var s = Config.Current;
        string? preset = GetStr(args, "preset");
        if (preset == "os_mode_on")
        {
            s.TaskbarEnabled = true; s.WallpaperEnabled = true; s.Widget("dock").Enabled = true;
            s.TitlebarEnabled = true; s.CustomCursorEnabled = true; s.WindowSwipeOwnEnabled = true;
            s.HideDesktopIcons = true; s.NotificationsEnabled = true; s.BootAnimation = true;
        }
        else if (preset == "windows_default")
        {
            s.TaskbarEnabled = false; s.TaskbarCompletelyHidden = false; s.WallpaperEnabled = false;
            s.Widget("dock").Enabled = false; s.TitlebarEnabled = false; s.CustomCursorEnabled = false;
            s.WindowSwipeOwnEnabled = false; s.WindowSwipeExternalEnabled = false; s.HideDesktopIcons = false;
            s.NotificationsEnabled = false; s.BootAnimation = false; s.RgbEnabled = false;
            s.KeyboardRgbEnabled = false; s.TaskManagerEnabled = false;
        }

        if (args["modules"] is JsonObject mods)
        {
            foreach (var kv in mods)
            {
                if (AsBool(kv.Value) is not bool v) continue;
                switch (kv.Key.ToLowerInvariant())
                {
                    case "taskbar": s.TaskbarEnabled = v; break;
                    case "startmenu": s.Launcher.WinKeyMode = v ? "both" : "off"; s.WinKeyOpensLauncher = v; break;
                    case "wallpaper": s.WallpaperEnabled = v; break;
                    case "dock": s.Widget("dock").Enabled = v; break;
                    case "widgets": foreach (var w in App.WidgetTypes) if (w.Key != "dock") s.Widget(w.Key).Enabled = v; break;
                    case "titlebar": s.TitlebarEnabled = v; break;
                    case "cursor": s.CustomCursorEnabled = v; break;
                    case "swipe": s.WindowSwipeOwnEnabled = v; s.WindowSwipeExternalEnabled = v; break;
                    case "desktop_icons": s.HideDesktopIcons = v; break;
                    case "notifications": s.NotificationsEnabled = v; break;
                    case "boot": s.BootAnimation = v; break;
                    case "sound_boost": s.SoundBoostEnabled = v; break;
                    case "rgb": s.RgbEnabled = v; break;
                    case "keyboard_rgb": s.KeyboardRgbEnabled = v; break;
                    case "taskmgr": s.TaskManagerEnabled = v; break;
                }
            }
        }

        Config.Save();
        App.Current.ApplySettings();
        return MakeToolTextResult("OS-Module aktualisiert.");
    }

    static async Task<JsonObject> HandleLaunchAppAsync(JsonObject args)
    {
        if (!Config.Current.McpAllowWindowControl)
            return MakeToolTextResult("App-/Fenstersteuerung ist in den MCP-Einstellungen deaktiviert.", isError: true);

        string target = (GetStr(args, "target") ?? "").Trim();
        string? launchArgs = GetStr(args, "args");
        if (string.IsNullOrWhiteSpace(target)) return MakeToolTextResult("target fehlt.", isError: true);

        if (target.StartsWith(@"\\", StringComparison.Ordinal) || target.StartsWith("//", StringComparison.Ordinal))
            return MakeToolTextResult("Netzwerk-/UNC-Pfade sind aus Sicherheitsgründen blockiert.", isError: true);

        bool isAllowedUri = target.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
                            || target.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
                            || target.Equals("ms-settings:", StringComparison.OrdinalIgnoreCase)
                            || target.StartsWith("ms-settings:", StringComparison.OrdinalIgnoreCase)
                            || target.StartsWith(@"shell:AppsFolder\", StringComparison.OrdinalIgnoreCase);

        if (!isAllowedUri)
        {
            // Gefährliche URI-Schemas (javascript:, file:, ms-msdt:, search-ms:, vbscript:, data:) blockieren
            if (target.Contains("://", StringComparison.Ordinal) ||
                (target.Contains(':', StringComparison.Ordinal) && !(target.Length >= 3 && char.IsLetter(target[0]) && target[1] == ':' && (target[2] == '\\' || target[2] == '/'))))
            {
                return MakeToolTextResult($"URI-Schema nicht erlaubt: {target}", isError: true);
            }

            if (!File.Exists(target) && !Directory.Exists(target))
            {
                var installed = await AppIndex.GetAsync();
                var match = installed.FirstOrDefault(a => a.Name.Equals(target, StringComparison.OrdinalIgnoreCase))
                            ?? installed.FirstOrDefault(a => a.Name.Contains(target, StringComparison.OrdinalIgnoreCase));
                if (match == null)
                    return MakeToolTextResult($"App oder Pfad nicht gefunden: {target}", isError: true);
                target = match.Target;
            }
        }

        Launch.Start(target, launchArgs);
        return MakeToolTextResult($"Gestartet: {target}");
    }

    static JsonObject HandleArrangeWindows(JsonObject args)
    {
        if (!Config.Current.McpAllowWindowControl)
            return MakeToolTextResult("Fenstersteuerung ist in den MCP-Einstellungen deaktiviert.", isError: true);

        string? action = GetStr(args, "action");
        if (!string.IsNullOrWhiteSpace(action))
        {
            var all = EnumerateTopWindows(includeMinimized: true);
            long? hwndNum = GetLong(args, "hwnd");
            string? procFilter = GetStr(args, "processName");
            var win = hwndNum.HasValue
                ? all.FirstOrDefault(w => w.Hwnd == hwndNum.Value)
                : (!string.IsNullOrWhiteSpace(procFilter)
                    ? all.FirstOrDefault(w => w.ProcessName.Contains(procFilter, StringComparison.OrdinalIgnoreCase) || w.Title.Contains(procFilter, StringComparison.OrdinalIgnoreCase))
                    : null);
            if (win == null) return MakeToolTextResult("Passendes Fenster nicht gefunden.", isError: true);

            IntPtr h = new(win.Hwnd);
            switch (action.ToLowerInvariant())
            {
                case "minimize": ShowWindow(h, 6); break;
                case "maximize": ShowWindow(h, 3); break;
                case "restore": ShowWindow(h, 9); break;
                case "focus": ShowWindow(h, 9); SetForegroundWindow(h); break;
                case "close": PostMessage(h, 0x0010 /* WM_CLOSE */, IntPtr.Zero, IntPtr.Zero); break;
                case "move":
                    ShowWindow(h, 9);
                    MoveWindow(
                        h,
                        GetInt(args, "x") ?? win.X,
                        GetInt(args, "y") ?? win.Y,
                        Math.Max(120, GetInt(args, "width") ?? win.Width),
                        Math.Max(100, GetInt(args, "height") ?? win.Height),
                        true);
                    break;
            }
            return MakeToolTextResult($"Fenster-Aktion '{action}' ausgeführt für: {win.Title} ({win.ProcessName})");
        }

        string layout = (GetStr(args, "layout") ?? "split_left_right").ToLowerInvariant();
        int gap = Math.Clamp(GetInt(args, "gapPx") ?? 12, 0, 40);
        int monIdx = GetInt(args, "monitorIndex") ?? 0;
        var screens = WF.Screen.AllScreens;
        if (screens.Length == 0) return MakeToolTextResult("Kein Bildschirm erkannt.", isError: true);
        var screen = monIdx >= 0 && monIdx < screens.Length ? screens[monIdx] : (WF.Screen.PrimaryScreen ?? screens[0]);
        var wa = screen.WorkingArea;

        var filterList = (args["filter"] as JsonArray)?.Select(x => AsString(x) ?? "").Where(x => x.Length > 0).ToList();
        var targets = EnumerateTopWindows(includeMinimized: false)
            .Where(w => !w.ProcessName.Equals("FancyEngine", StringComparison.OrdinalIgnoreCase))
            .Where(w => filterList == null || filterList.Count == 0 || filterList.Any(f => w.ProcessName.Contains(f, StringComparison.OrdinalIgnoreCase) || w.Title.Contains(f, StringComparison.OrdinalIgnoreCase)))
            .ToList();

        if (targets.Count == 0) return MakeToolTextResult("Keine offenen App-Fenster zum Verteilen gefunden.");

        void PlaceWin(WinInfo w, int x, int y, int width, int height)
        {
            IntPtr h = new(w.Hwnd);
            ShowWindow(h, 9 /* SW_RESTORE */);
            MoveWindow(h, x, y, Math.Max(200, width), Math.Max(150, height), true);
        }

        int placed = 0;
        if (layout == "distribute_monitors" && screens.Length > 1)
        {
            for (int i = 0; i < targets.Count; i++)
            {
                var swa = screens[i % screens.Length].WorkingArea;
                PlaceWin(targets[i], swa.Left + gap, swa.Top + gap, swa.Width - gap * 2, swa.Height - gap * 2);
                placed++;
            }
        }
        else if (layout == "split_thirds")
        {
            int n = Math.Min(3, targets.Count);
            int cellW = (wa.Width - gap * (n + 1)) / n;
            for (int i = 0; i < n; i++)
            {
                PlaceWin(targets[i], wa.Left + gap + i * (cellW + gap), wa.Top + gap, cellW, wa.Height - gap * 2);
                placed++;
            }
        }
        else if (layout == "grid_2x2")
        {
            int n = Math.Min(4, targets.Count);
            int cw = (wa.Width - gap * 3) / 2;
            int ch = (wa.Height - gap * 3) / 2;
            for (int i = 0; i < n; i++)
            {
                int col = i % 2, row = i / 2;
                PlaceWin(targets[i], wa.Left + gap + col * (cw + gap), wa.Top + gap + row * (ch + gap), cw, ch);
                placed++;
            }
        }
        else if (layout == "focus_main_side")
        {
            int mainW = (int)((wa.Width - gap * 3) * 0.65);
            int sideW = wa.Width - gap * 3 - mainW;
            PlaceWin(targets[0], wa.Left + gap, wa.Top + gap, mainW, wa.Height - gap * 2);
            placed++;
            int sideCount = Math.Min(2, targets.Count - 1);
            if (sideCount > 0)
            {
                int sh = (wa.Height - gap * (sideCount + 1)) / sideCount;
                for (int i = 0; i < sideCount; i++)
                {
                    PlaceWin(targets[1 + i], wa.Left + gap * 2 + mainW, wa.Top + gap + i * (sh + gap), sideW, sh);
                    placed++;
                }
            }
        }
        else if (layout == "cascade")
        {
            int cw = (int)(wa.Width * 0.68), ch = (int)(wa.Height * 0.72);
            for (int i = 0; i < Math.Min(6, targets.Count); i++)
            {
                PlaceWin(targets[i], wa.Left + 32 + i * 36, wa.Top + 32 + i * 32, cw, ch);
                placed++;
            }
        }
        else // split_left_right
        {
            int n = Math.Min(2, targets.Count);
            int cw = (wa.Width - gap * (n + 1)) / n;
            for (int i = 0; i < n; i++)
            {
                PlaceWin(targets[i], wa.Left + gap + i * (cw + gap), wa.Top + gap, cw, wa.Height - gap * 2);
                placed++;
            }
        }

        return MakeToolTextResult($"{placed} Fenster im Layout '{layout}' verteilt.");
    }

    static JsonObject HandlePopup(JsonObject args)
    {
        if (!Config.Current.McpAllowPopups)
            return MakeToolTextResult("Popups sind in den MCP-Einstellungen deaktiviert.", isError: true);

        string title = GetStr(args, "title") ?? "FancyEngine";
        string msg = GetStr(args, "message") ?? "";
        string kind = GetStr(args, "kind") ?? "info";
        double dur = GetDouble(args, "durationSec") ?? 6.0;
        string? actLabel = GetStr(args, "actionLabel");
        string? actPage = GetStr(args, "actionPage");

        Action? onAct = !string.IsNullOrWhiteSpace(actPage)
            ? () => App.Current.OpenSettings(page: actPage)
            : null;

        McpPopups.ShowToast(title, msg, kind, dur, actLabel, onAct);
        return MakeToolTextResult($"Popup angezeigt: {title}");
    }

    static async Task<JsonObject> HandleAskAsync(JsonObject args)
    {
        if (!Config.Current.McpAllowPopups)
            return MakeToolTextResult("Popups/Rückfragen sind in den MCP-Einstellungen deaktiviert.", isError: true);

        string title = GetStr(args, "title") ?? "Entscheidung";
        string q = GetStr(args, "question") ?? "";
        var opts = (args["options"] as JsonArray)?.Select(x => AsString(x) ?? "").Where(x => x.Length > 0).ToArray() ?? ["Ja", "Nein"];
        int timeout = GetInt(args, "timeoutSec") ?? 90;

        var (answered, choice) = await McpPopups.AskAsync(title, q, opts, timeout);
        return MakeToolTextResult(JsonSerializer.Serialize(new { answered, choice }, JsonOut));
    }

    static async Task<JsonObject> HandleFormAsync(JsonObject args)
    {
        if (!Config.Current.McpAllowPopups)
            return MakeToolTextResult("Popups/Formulare sind in den MCP-Einstellungen deaktiviert.", isError: true);

        string title = GetStr(args, "title") ?? "Konfiguration";
        string? sub = GetStr(args, "subtitle");
        int timeout = GetInt(args, "timeoutSec") ?? 180;
        var fields = new List<McpFormField>();
        if (args["fields"] is JsonArray arr)
        {
            foreach (var f in arr.OfType<JsonObject>())
            {
                fields.Add(new McpFormField
                {
                    Name = GetStr(f, "name") ?? "",
                    Label = GetStr(f, "label") ?? "",
                    Type = GetStr(f, "type") ?? "text",
                    DefaultValue = GetStr(f, "defaultValue"),
                    Required = GetBool(f, "required") ?? false,
                    Options = (f["options"] as JsonArray)?.Select(x => AsString(x) ?? "").Where(x => x.Length > 0).ToList()
                });
            }
        }

        var (submitted, values) = await McpPopups.ShowFormAsync(title, sub, fields, timeout);
        return MakeToolTextResult(JsonSerializer.Serialize(new { submitted, values }, JsonOut));
    }

    static JsonObject HandleSetPcRgb(JsonObject args)
    {
        if (!Config.Current.McpAllowSystemActions) return MakeToolTextResult("Systemaktionen per MCP sind deaktiviert.", isError: true);
        var s = Config.Current;
        if (GetBool(args, "enabled") is bool en) s.RgbEnabled = en;
        if (GetStr(args, "mode") is string m) s.RgbMode = m;
        if (GetStr(args, "color1") is string c1 && Theme.TryParse(c1, out _)) s.RgbColor1 = c1;
        if (GetStr(args, "color2") is string c2 && Theme.TryParse(c2, out _)) s.RgbColor2 = c2;
        if (GetStr(args, "preset") is string pr) s.RgbGradientPreset = pr;
        if (GetDouble(args, "brightness") is double br) s.RgbBrightness = Math.Clamp(br, 0.05, 1.0);
        if (GetDouble(args, "speed") is double sp) s.RgbSpeed = Math.Clamp(sp, 0.2, 3.0);
        if (GetBool(args, "gamingAutoSwitch") is bool ga) s.RgbGamingAutoSwitch = ga;

        Config.Save();
        RgbEngine.Apply();
        return MakeToolTextResult($"PC-RGB aktualisiert (Aktiv: {s.RgbEnabled}, Modus: {s.RgbMode}).");
    }

    static JsonObject HandleSetKeyboardRgb(JsonObject args)
    {
        if (!Config.Current.McpAllowSystemActions) return MakeToolTextResult("Systemaktionen per MCP sind deaktiviert.", isError: true);
        var s = Config.Current;
        if (GetBool(args, "reprobe") == true) KeyboardRgbEngine.Reprobe(true);
        if (GetBool(args, "enabled") is bool en) s.KeyboardRgbEnabled = en;
        if (GetStr(args, "mode") is string m) s.KeyboardRgbMode = m;
        if (GetInt(args, "hwEffect") is int fx) s.KeyboardRgbHwEffect = Math.Clamp(fx, 1, 24);
        if (GetBool(args, "hwDazzle") is bool dz) s.KeyboardRgbHwDazzle = dz;
        if (GetStr(args, "color1") is string c1 && Theme.TryParse(c1, out _)) s.KeyboardRgbColor1 = c1;
        if (GetStr(args, "color2") is string c2 && Theme.TryParse(c2, out _)) s.KeyboardRgbColor2 = c2;
        if (GetStr(args, "preset") is string pr) s.KeyboardRgbGradientPreset = pr;
        if (GetDouble(args, "brightness") is double br) s.KeyboardRgbBrightness = Math.Clamp(br, 0.05, 1.0);
        if (GetDouble(args, "speed") is double sp) s.KeyboardRgbSpeed = Math.Clamp(sp, 0.2, 3.0);
        if (GetBool(args, "gamingAutoSwitch") is bool ga) s.KeyboardRgbGamingAutoSwitch = ga;
        if (GetStr(args, "layout") is string lay) s.KeyboardRgbLayout = lay;

        bool hasPerKey = false;
        if (args["perKeyColors"] is JsonObject pkObj)
        {
            s.KeyboardRgbPerKeyColors ??= new();
            foreach (var kv in pkObj)
            {
                string hex = AsString(kv.Value) ?? "";
                if (Theme.TryParse(hex, out _)) { s.KeyboardRgbPerKeyColors[kv.Key] = hex; hasPerKey = true; }
            }
        }

        Config.Save();
        if (hasPerKey || GetBool(args, "uploadPerKey") == true)
            KeyboardRgbEngine.UploadPerKeyNow();
        else
            KeyboardRgbEngine.Apply();

        return MakeToolTextResult($"Tastatur-RGB aktualisiert ({KeyboardRgbEngine.PrimaryDeviceLabel} · Modus: {s.KeyboardRgbMode}).");
    }

    static JsonObject HandleSetAudio(JsonObject args)
    {
        if (!Config.Current.McpAllowSystemActions) return MakeToolTextResult("Systemaktionen per MCP sind deaktiviert.", isError: true);
        var s = Config.Current;
        if (GetDouble(args, "volumePercent") is double vp) VolumeEngine.SetOutput((float)Math.Clamp(vp / 100.0, 0, 1));
        if (GetStr(args, "appName") is string appName && !string.IsNullOrWhiteSpace(appName))
        {
            float? av = GetDouble(args, "appVolumePercent") is double avp ? (float)Math.Clamp(avp / 100.0, 0, 1) : null;
            bool? am = GetBool(args, "appMute");
            VolumeEngine.SetPlayerVolume(appName, av, am);
        }
        bool boostChanged = false;
        if (GetBool(args, "soundBoostEnabled") is bool sb) { s.SoundBoostEnabled = sb; boostChanged = true; }
        if (GetDouble(args, "soundBoostPercent") is double sbp) { s.SoundBoostPercent = Math.Clamp(sbp, 100, 250); boostChanged = true; }
        if (GetDouble(args, "bassBoostDb") is double bb) { s.SoundBassBoostDb = Math.Clamp(bb, 0, 12); boostChanged = true; }
        if (boostChanged) { Config.Save(); VolumeEngine.Apply(); }
        return MakeToolTextResult($"Audio aktualisiert (Ausgabe: {Math.Round(VolumeEngine.GetOutput() * 100)} %).");
    }

    static JsonObject HandleManageProcess(JsonObject args)
    {
        if (!Config.Current.McpAllowSystemActions) return MakeToolTextResult("Systemaktionen per MCP sind deaktiviert.", isError: true);
        string action = (GetStr(args, "action") ?? "").ToLowerInvariant();
        if (action == "open_taskmgr") { App.Current.OpenTaskManager(force: true); return MakeToolTextResult("FancyEngine Task-Manager geöffnet."); }
        if (action == "open_settings") { App.Current.OpenSettings(page: GetStr(args, "page")); return MakeToolTextResult("FancyEngine Einstellungen geöffnet."); }

        int? pid = GetInt(args, "pid");
        string? pname = GetStr(args, "processName");
        Process? proc = null;
        try
        {
            if (pid.HasValue) proc = Process.GetProcessById(pid.Value);
            else if (!string.IsNullOrWhiteSpace(pname)) proc = Process.GetProcessesByName(Path.GetFileNameWithoutExtension(pname)).FirstOrDefault();
            if (proc == null) return MakeToolTextResult("Prozess nicht gefunden.", isError: true);
            if (proc.Id == Environment.ProcessId) return MakeToolTextResult("FancyEngine beendet sich nicht selbst per MCP.", isError: true);
            if (proc.Id <= 4 || ProtectedSystemProcesses.Contains(proc.ProcessName))
                return MakeToolTextResult($"Systemprozess '{proc.ProcessName}' (PID {proc.Id}) ist geschützt.", isError: true);

            if (action is "kill" or "kill_tree")
            {
                string label = $"{proc.ProcessName} (PID {proc.Id})";
                proc.Kill(entireProcessTree: action == "kill_tree");
                return MakeToolTextResult($"Prozess beendet: {label}");
            }
            if (action == "set_priority")
            {
                proc.PriorityClass = (GetStr(args, "priority") ?? "normal").ToLowerInvariant() switch
                {
                    "realtime" => ProcessPriorityClass.RealTime,
                    "high" => ProcessPriorityClass.High,
                    "above_normal" => ProcessPriorityClass.AboveNormal,
                    "below_normal" => ProcessPriorityClass.BelowNormal,
                    "idle" => ProcessPriorityClass.Idle,
                    _ => ProcessPriorityClass.Normal
                };
                return MakeToolTextResult($"Priorität für {proc.ProcessName} geändert.");
            }
            return MakeToolTextResult($"Unbekannte Aktion: {action}", isError: true);
        }
        finally { proc?.Dispose(); }
    }

    // ---- Helfer ----

    static Task<T> RunOnUiAsync<T>(Func<T> fn)
    {
        var app = Application.Current;
        if (app == null) return Task.FromResult(fn());
        return app.Dispatcher.InvokeAsync(fn).Task;
    }

    static string? AsString(JsonNode? n) => n?.GetValueKind() == JsonValueKind.String ? n.GetValue<string>() : null;
    static bool? AsBool(JsonNode? n) => n?.GetValueKind() is JsonValueKind.True or JsonValueKind.False ? n.GetValue<bool>() : null;
    static string? GetStr(JsonObject o, string key) => AsString(o[key]);
    static bool? GetBool(JsonObject o, string key) => AsBool(o[key]);
    static int? GetInt(JsonObject o, string key) => o[key]?.GetValueKind() == JsonValueKind.Number ? (int)Math.Round(o[key]!.GetValue<double>()) : null;
    static long? GetLong(JsonObject o, string key) => o[key]?.GetValueKind() == JsonValueKind.Number ? (long)Math.Round(o[key]!.GetValue<double>()) : null;
    static double? GetDouble(JsonObject o, string key) => o[key]?.GetValueKind() == JsonValueKind.Number ? o[key]!.GetValue<double>() : null;

    static JsonObject MakeToolTextResult(string text, bool isError = false) => new()
    {
        ["content"] = new JsonArray { new JsonObject { ["type"] = "text", ["text"] = text } },
        ["isError"] = isError
    };

    static string MakeResult(JsonNode? id, JsonNode result) => new JsonObject
    {
        ["jsonrpc"] = "2.0",
        ["id"] = id,
        ["result"] = result
    }.ToJsonString(JsonOut);

    static string MakeError(JsonNode? id, int code, string msg) => new JsonObject
    {
        ["jsonrpc"] = "2.0",
        ["id"] = id,
        ["error"] = new JsonObject { ["code"] = code, ["message"] = msg }
    }.ToJsonString(JsonOut);

    // ---- Fenster-Enumeration ----
    internal sealed record WinInfo(long Hwnd, string Title, string ProcessName, int Pid, int X, int Y, int Width, int Height, int MonitorIndex, bool IsMinimized, bool IsMaximized, bool IsForeground);

    static List<WinInfo> EnumerateTopWindows(bool includeMinimized = true)
    {
        var list = new List<WinInfo>();
        var fg = Native.GetForegroundWindow();
        var screens = WF.Screen.AllScreens;

        EnumWindows((h, _) =>
        {
            if (!IsWindowVisible(h)) return true;
            int len = GetWindowTextLength(h);
            if (len <= 0) return true;
            var sb = new StringBuilder(len + 1);
            GetWindowText(h, sb, sb.Capacity);
            string title = sb.ToString().Trim();
            if (string.IsNullOrEmpty(title)) return true;

            bool min = IsIconic(h);
            if (min && !includeMinimized) return true;

            // Toolwindows ohne Taskbar-Präsenz überspringen
            int exStyle = GetWindowLong(h, -20 /* GWL_EXSTYLE */);
            if ((exStyle & 0x00000080 /* WS_EX_TOOLWINDOW */) != 0) return true;

            Native.GetWindowThreadProcessId(h, out uint pid);
            string procName = "";
            try { using var pr = Process.GetProcessById((int)pid); procName = pr.ProcessName; } catch { }
            if (procName is "TextInputHost" or "ApplicationFrameHost" && title == "Program Manager") return true;

            Native.GetWindowRect(h, out var r);
            int w = Math.Max(0, r.right - r.left), ht = Math.Max(0, r.bottom - r.top);
            if (w < 60 || ht < 40) return true;

            int monIdx = 0;
            var sc = WF.Screen.FromHandle(h);
            for (int i = 0; i < screens.Length; i++) if (screens[i].DeviceName == sc.DeviceName) { monIdx = i; break; }

            list.Add(new WinInfo(h.ToInt64(), title, procName, (int)pid, r.left, r.top, w, ht, monIdx, min, IsZoomed(h), h == fg));
            return true;
        }, IntPtr.Zero);

        return list;
    }

    delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);
    [StructLayout(LayoutKind.Sequential)] struct MEMORYSTATUSEX { public uint dwLength, dwMemoryLoad; public ulong ullTotalPhys, ullAvailPhys, ullTotalPageFile, ullAvailPageFile, ullTotalVirtual, ullAvailVirtual, ullAvailExtendedVirtual; }

    [DllImport("user32.dll")] static extern bool EnumWindows(EnumWindowsProc cb, IntPtr lParam);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr hWnd);
    [DllImport("user32.dll")] static extern bool IsIconic(IntPtr hWnd);
    [DllImport("user32.dll")] static extern bool IsZoomed(IntPtr hWnd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount);
    [DllImport("user32.dll")] static extern int GetWindowTextLength(IntPtr hWnd);
    [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr hWnd, int nIndex);
    [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr hWnd);
    [DllImport("user32.dll")] static extern bool MoveWindow(IntPtr hWnd, int X, int Y, int nWidth, int nHeight, bool bRepaint);
    [DllImport("user32.dll")] static extern bool PostMessage(IntPtr hWnd, uint Msg, IntPtr wParam, IntPtr lParam);
    [DllImport("kernel32.dll")] static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX lpBuffer);
}
