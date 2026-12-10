using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace FancyEngine;

/// <summary>Status eines KI-Clients (Claude Desktop, Claude Code, Antigravity CLI, Antigravity IDE).</summary>
public sealed record AiClientStatus(
    string Id,
    string Name,
    string Description,
    bool ClientDetected,
    bool McpRegistered,
    bool SkillAndCommandInstalled,
    string ConfigPath,
    string CommandNote);

/// <summary>
/// Installiert &amp; aktualisiert den FancyEngine MCP-Server, den Agent-Skill (<c>SKILL.md</c>)
/// sowie den <c>/fancyengine</c>-Befehl mit 1 Klick für Claude Desktop, Claude Code, Antigravity CLI &amp; Antigravity IDE.
/// Bestehende MCP-Einträge anderer Server bleiben zu 100 % unberührt.
/// </summary>
public static class McpClientInstaller
{
    static readonly JsonSerializerOptions PrettyJson = new() { WriteIndented = true };
    static readonly JsonDocumentOptions LenientJson = new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };

    static string HomeDir => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    static string AppDataDir => Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
    static string ExePath => Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "FancyEngine.exe");

    // Zielpfade der 4 KI-Clients auf Windows
    static string ClaudeDesktopConfig => Path.Combine(AppDataDir, "Claude", "claude_desktop_config.json");
    static string ClaudeCodeConfig => Path.Combine(HomeDir, ".claude.json");
    static string ClaudeCodeCmd => Path.Combine(HomeDir, ".claude", "commands", "fancyengine.md");
    static string ClaudeCodeSkill => Path.Combine(HomeDir, ".claude", "skills", "fancyengine", "SKILL.md");

    static string AgyCliConfig => Path.Combine(HomeDir, ".gemini", "config", "mcp_config.json");
    static string AgyCliSkill => Path.Combine(HomeDir, ".gemini", "config", "skills", "fancyengine", "SKILL.md");
    static string AgyCliCmd => Path.Combine(HomeDir, ".gemini", "config", "commands", "fancyengine.md");
    static string SharedAgentsSkill => Path.Combine(HomeDir, ".agents", "skills", "fancyengine", "SKILL.md");

    static string AgyIdeConfig => Path.Combine(HomeDir, ".gemini", "antigravity", "mcp_config.json");
    static string AgyIdeWorkflow => Path.Combine(HomeDir, ".gemini", "antigravity", "global_workflows", "fancyengine.md");
    static string AgyIdeSkill => Path.Combine(HomeDir, ".gemini", "antigravity", "skills", "fancyengine", "SKILL.md");

    static string CodexConfigToml => Path.Combine(HomeDir, ".codex", "config.toml");
    static string CodexSkill => Path.Combine(HomeDir, ".codex", "skills", "fancyengine", "SKILL.md");

    static string GeminiCliConfig => Path.Combine(HomeDir, ".gemini", "settings.json");
    static string GeminiCliSkill => Path.Combine(HomeDir, ".gemini", "skills", "fancyengine", "SKILL.md");
    static string GeminiCliCmd => Path.Combine(HomeDir, ".gemini", "commands", "fancyengine.md");

    static string OpenCodeConfig => Path.Combine(HomeDir, ".config", "opencode", "opencode.json");
    static string OpenCodeSkill => Path.Combine(HomeDir, ".config", "opencode", "skills", "fancyengine", "SKILL.md");

    static string CursorConfig => Path.Combine(HomeDir, ".cursor", "mcp.json");
    static string CursorSkill => Path.Combine(HomeDir, ".cursor", "skills", "fancyengine", "SKILL.md");
    static string CursorCmd => Path.Combine(HomeDir, ".cursor", "commands", "fancyengine.md");

    public static List<AiClientStatus> InspectAll() =>
    [
        new(
            "claude_desktop",
            "Claude Desktop",
            "Registriert MCP-Server + /fancyengine Slash-Prompt automatisch in Claude Desktop",
            Directory.Exists(Path.Combine(AppDataDir, "Claude")),
            HasMcpEntry(ClaudeDesktopConfig),
            HasMcpEntry(ClaudeDesktopConfig), // /fancyengine kommt in Claude Desktop direkt als MCP-Prompt
            ClaudeDesktopConfig,
            "/fancyengine (MCP-Prompt)"),

        new(
            "claude_code",
            "Claude Code",
            "Registriert MCP in .claude.json + /fancyengine Befehl + Agent-Skill",
            File.Exists(ClaudeCodeConfig) || Directory.Exists(Path.Combine(HomeDir, ".claude")),
            HasMcpEntry(ClaudeCodeConfig),
            File.Exists(ClaudeCodeCmd) && File.Exists(ClaudeCodeSkill),
            ClaudeCodeConfig,
            "/fancyengine + SKILL.md"),

        new(
            "antigravity_cli",
            "Antigravity CLI",
            "Registriert MCP in ~/.gemini/config/mcp_config.json + Agent-Skill + /fancyengine",
            Directory.Exists(Path.Combine(HomeDir, ".gemini", "config")) || Directory.Exists(Path.Combine(HomeDir, ".agents")),
            HasMcpEntry(AgyCliConfig),
            File.Exists(AgyCliSkill) && File.Exists(SharedAgentsSkill),
            AgyCliConfig,
            "/fancyengine + SKILL.md"),

        new(
            "antigravity_ide",
            "Antigravity IDE",
            "Registriert MCP in ~/.gemini/antigravity/mcp_config.json + Global-Workflow /fancyengine + Skill",
            Directory.Exists(Path.Combine(HomeDir, ".gemini", "antigravity")),
            HasMcpEntry(AgyIdeConfig),
            File.Exists(AgyIdeWorkflow) && File.Exists(AgyIdeSkill),
            AgyIdeConfig,
            "/fancyengine (Workflow) + SKILL.md"),

        new(
            "codex",
            "OpenAI Codex CLI",
            "Registriert MCP in ~/.codex/config.toml + Agent-Skill (SKILL.md) für Headless-Agent",
            File.Exists(CodexConfigToml) || Directory.Exists(Path.Combine(HomeDir, ".codex")) || AiEasySetup.FindCliExecutable("codex") != null,
            HasTomlMcpEntry(CodexConfigToml),
            File.Exists(CodexSkill),
            CodexConfigToml,
            "SKILL.md + MCP"),

        new(
            "gemini_cli",
            "Gemini CLI",
            "Registriert MCP in ~/.gemini/settings.json + /fancyengine + Agent-Skill",
            File.Exists(GeminiCliConfig) || AiEasySetup.FindCliExecutable("gemini") != null,
            HasMcpEntry(GeminiCliConfig),
            File.Exists(GeminiCliSkill),
            GeminiCliConfig,
            "/fancyengine + SKILL.md"),

        new(
            "opencode",
            "OpenCode",
            "Registriert MCP in ~/.config/opencode/opencode.json + Agent-Skill + Live-Modelle",
            File.Exists(OpenCodeConfig) || Directory.Exists(Path.Combine(HomeDir, ".config", "opencode")) || AiEasySetup.FindCliExecutable("opencode") != null,
            HasOpenCodeMcpEntry(OpenCodeConfig),
            File.Exists(OpenCodeSkill),
            OpenCodeConfig,
            "SKILL.md + MCP"),

        new(
            "cursor",
            "Cursor / Cursor Agent",
            "Registriert MCP in ~/.cursor/mcp.json + /fancyengine + Agent-Skill",
            Directory.Exists(Path.Combine(HomeDir, ".cursor")) || AiEasySetup.FindCliExecutable("cursor-agent") != null,
            HasMcpEntry(CursorConfig),
            File.Exists(CursorSkill),
            CursorConfig,
            "/fancyengine + SKILL.md"),
    ];

    public static (bool Ok, string Summary) InstallForClient(string clientId)
    {
        try
        {
            switch (clientId)
            {
                case "claude_desktop":
                    UpsertMcpServerEntry(ClaudeDesktopConfig);
                    return (true, "Claude Desktop eingerichtet (MCP + /fancyengine Prompt). Claude Desktop ggf. neu starten.");

                case "claude_code":
                    UpsertMcpServerEntry(ClaudeCodeConfig);
                    WriteUtf8(ClaudeCodeCmd, SlashCommandMarkdown);
                    WriteUtf8(ClaudeCodeSkill, AgentSkillMarkdown);
                    return (true, "Claude Code eingerichtet (MCP, /fancyengine & SKILL.md).");

                case "antigravity_cli":
                    UpsertMcpServerEntry(AgyCliConfig);
                    WriteUtf8(AgyCliSkill, AgentSkillMarkdown);
                    WriteUtf8(SharedAgentsSkill, AgentSkillMarkdown);
                    WriteUtf8(AgyCliCmd, SlashCommandMarkdown);
                    return (true, "Antigravity CLI eingerichtet (MCP, SKILL.md & /fancyengine).");

                case "antigravity_ide":
                    UpsertMcpServerEntry(AgyIdeConfig);
                    WriteUtf8(AgyIdeWorkflow, AntigravityWorkflowMarkdown);
                    WriteUtf8(AgyIdeSkill, AgentSkillMarkdown);
                    return (true, "Antigravity IDE eingerichtet (MCP, /fancyengine Workflow & SKILL.md).");

                case "codex":
                    UpsertCodexTomlEntry(CodexConfigToml);
                    WriteUtf8(CodexSkill, AgentSkillMarkdown);
                    WriteUtf8(SharedAgentsSkill, AgentSkillMarkdown);
                    return (true, "OpenAI Codex CLI eingerichtet (MCP in config.toml & SKILL.md).");

                case "gemini_cli":
                    UpsertMcpServerEntry(GeminiCliConfig);
                    WriteUtf8(GeminiCliSkill, AgentSkillMarkdown);
                    WriteUtf8(GeminiCliCmd, SlashCommandMarkdown);
                    WriteUtf8(SharedAgentsSkill, AgentSkillMarkdown);
                    return (true, "Gemini CLI eingerichtet (MCP, /fancyengine & SKILL.md).");

                case "opencode":
                    UpsertOpenCodeMcpEntry(OpenCodeConfig);
                    WriteUtf8(OpenCodeSkill, AgentSkillMarkdown);
                    WriteUtf8(SharedAgentsSkill, AgentSkillMarkdown);
                    return (true, "OpenCode eingerichtet (MCP in opencode.json & SKILL.md).");

                case "cursor":
                    UpsertMcpServerEntry(CursorConfig);
                    WriteUtf8(CursorSkill, AgentSkillMarkdown);
                    WriteUtf8(CursorCmd, SlashCommandMarkdown);
                    WriteUtf8(SharedAgentsSkill, AgentSkillMarkdown);
                    return (true, "Cursor / Cursor Agent eingerichtet (MCP, /fancyengine & SKILL.md).");

                default:
                    return (false, $"Unbekannter Client: {clientId}");
            }
        }
        catch (Exception ex)
        {
            Config.Log(ex);
            return (false, $"Fehler bei {clientId}: {ex.Message}");
        }
    }

    public static (bool Ok, string Summary) InstallForAllClients()
    {
        var ok = new List<string>();
        var err = new List<string>();
        string[] allIds = ["claude_desktop", "claude_code", "antigravity_cli", "antigravity_ide", "codex", "gemini_cli", "opencode", "cursor"];
        foreach (var id in allIds)
        {
            var r = InstallForClient(id);
            if (r.Ok) ok.Add(id);
            else err.Add(r.Summary);
        }
        return err.Count == 0
            ? (true, $"✓ Alle {allIds.Length} KI-Clients eingerichtet (Claude, Antigravity, Codex, Gemini CLI, OpenCode & Cursor). Nutze überall /fancyengine!")
            : (ok.Count > 0, $"Eingerichtet: {ok.Count}/{allIds.Length} · Fehler: {string.Join(" | ", err)}");
    }

    public static (bool Ok, string Summary) UninstallForClient(string clientId)
    {
        try
        {
            switch (clientId)
            {
                case "claude_desktop":
                    RemoveMcpServerEntry(ClaudeDesktopConfig);
                    break;
                case "claude_code":
                    RemoveMcpServerEntry(ClaudeCodeConfig);
                    TryDelete(ClaudeCodeCmd);
                    TryDelete(ClaudeCodeSkill);
                    break;
                case "antigravity_cli":
                    RemoveMcpServerEntry(AgyCliConfig);
                    TryDelete(AgyCliSkill);
                    if (!File.Exists(CodexSkill) && !File.Exists(GeminiCliSkill) && !File.Exists(OpenCodeSkill) && !File.Exists(CursorSkill))
                        TryDelete(SharedAgentsSkill);
                    TryDelete(AgyCliCmd);
                    break;
                case "antigravity_ide":
                    RemoveMcpServerEntry(AgyIdeConfig);
                    TryDelete(AgyIdeWorkflow);
                    TryDelete(AgyIdeSkill);
                    break;
                case "codex":
                    RemoveCodexTomlEntry(CodexConfigToml);
                    TryDelete(CodexSkill);
                    break;
                case "gemini_cli":
                    RemoveMcpServerEntry(GeminiCliConfig);
                    TryDelete(GeminiCliSkill);
                    TryDelete(GeminiCliCmd);
                    break;
                case "opencode":
                    RemoveOpenCodeMcpEntry(OpenCodeConfig);
                    TryDelete(OpenCodeSkill);
                    break;
                case "cursor":
                    RemoveMcpServerEntry(CursorConfig);
                    TryDelete(CursorSkill);
                    TryDelete(CursorCmd);
                    break;
            }
            return (true, $"FancyEngine MCP & /fancyengine aus {clientId} entfernt.");
        }
        catch (Exception ex)
        {
            Config.Log(ex);
            return (false, ex.Message);
        }
    }

    static JsonObject ParseExistingJsonObject(string jsonPath)
    {
        if (!File.Exists(jsonPath)) return new JsonObject();
        string raw = File.ReadAllText(jsonPath, Encoding.UTF8);
        if (string.IsNullOrWhiteSpace(raw)) return new JsonObject();
        var node = JsonNode.Parse(raw, documentOptions: LenientJson);
        if (node is not JsonObject obj)
            throw new InvalidOperationException($"Bestehende Konfiguration '{Path.GetFileName(jsonPath)}' ist kein gültiges JSON-Objekt und wurde zum Schutz nicht überschrieben.");
        return obj;
    }

    static bool HasMcpEntry(string jsonPath)
    {
        try
        {
            if (!File.Exists(jsonPath)) return false;
            var root = JsonNode.Parse(File.ReadAllText(jsonPath, Encoding.UTF8), documentOptions: LenientJson) as JsonObject;
            return root?["mcpServers"] is JsonObject servers && servers.ContainsKey("fancyengine");
        }
        catch { return false; }
    }

    static void UpsertMcpServerEntry(string jsonPath)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(jsonPath)!);
        var root = ParseExistingJsonObject(jsonPath);
        if (root["mcpServers"] is not JsonObject servers)
        {
            servers = new JsonObject();
            root["mcpServers"] = servers;
        }
        servers["fancyengine"] = new JsonObject
        {
            ["command"] = ExePath,
            ["args"] = new JsonArray("--mcp")
        };
        WriteUtf8(jsonPath, root.ToJsonString(PrettyJson));
    }

    static void RemoveMcpServerEntry(string jsonPath)
    {
        if (!File.Exists(jsonPath)) return;
        string raw = File.ReadAllText(jsonPath, Encoding.UTF8);
        if (string.IsNullOrWhiteSpace(raw)) return;
        if (JsonNode.Parse(raw, documentOptions: LenientJson) is JsonObject root &&
            root["mcpServers"] is JsonObject servers &&
            servers.Remove("fancyengine"))
        {
            WriteUtf8(jsonPath, root.ToJsonString(PrettyJson));
        }
    }

    static bool HasTomlMcpEntry(string tomlPath)
    {
        try { return File.Exists(tomlPath) && File.ReadAllText(tomlPath, Encoding.UTF8).Contains("[mcp_servers.fancyengine]", StringComparison.OrdinalIgnoreCase); }
        catch { return false; }
    }

    static void UpsertCodexTomlEntry(string tomlPath)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(tomlPath)!);
        string existing = File.Exists(tomlPath) ? File.ReadAllText(tomlPath, Encoding.UTF8) : "";
        existing = StripTomlSection(existing, "[mcp_servers.fancyengine]");
        string escapedExe = ExePath.Replace("\\", "\\\\");
        string block = $"\n[mcp_servers.fancyengine]\ncommand = \"{escapedExe}\"\nargs = [\"--mcp\"]\n";
        WriteUtf8(tomlPath, existing.TrimEnd() + "\n" + block);
    }

    static void RemoveCodexTomlEntry(string tomlPath)
    {
        if (!File.Exists(tomlPath)) return;
        string cleaned = StripTomlSection(File.ReadAllText(tomlPath, Encoding.UTF8), "[mcp_servers.fancyengine]");
        WriteUtf8(tomlPath, cleaned);
    }

    static string StripTomlSection(string text, string header)
    {
        var lines = text.Replace("\r\n", "\n").Split('\n').ToList();
        var outLines = new List<string>();
        bool skipping = false;
        string subPrefix = header.TrimEnd(']') + ".";
        foreach (var line in lines)
        {
            string trimmed = line.Trim();
            if (trimmed.StartsWith('['))
                skipping = trimmed.Equals(header, StringComparison.OrdinalIgnoreCase)
                           || trimmed.StartsWith(subPrefix, StringComparison.OrdinalIgnoreCase);
            if (!skipping) outLines.Add(line);
        }
        return string.Join("\n", outLines).TrimEnd() + "\n";
    }

    static bool HasOpenCodeMcpEntry(string jsonPath)
    {
        try
        {
            if (!File.Exists(jsonPath)) return false;
            var root = JsonNode.Parse(File.ReadAllText(jsonPath, Encoding.UTF8), documentOptions: LenientJson) as JsonObject;
            return root?["mcp"] is JsonObject mcp && mcp.ContainsKey("fancyengine");
        }
        catch { return false; }
    }

    static void UpsertOpenCodeMcpEntry(string jsonPath)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(jsonPath)!);
        var root = ParseExistingJsonObject(jsonPath);
        if (root["mcp"] is not JsonObject mcp)
        {
            mcp = new JsonObject();
            root["mcp"] = mcp;
        }
        mcp["fancyengine"] = new JsonObject
        {
            ["type"] = "local",
            ["command"] = new JsonArray(ExePath, "--mcp"),
            ["enabled"] = true
        };
        WriteUtf8(jsonPath, root.ToJsonString(PrettyJson));
    }

    static void RemoveOpenCodeMcpEntry(string jsonPath)
    {
        if (!File.Exists(jsonPath)) return;
        string raw = File.ReadAllText(jsonPath, Encoding.UTF8);
        if (string.IsNullOrWhiteSpace(raw)) return;
        if (JsonNode.Parse(raw, documentOptions: LenientJson) is JsonObject root &&
            root["mcp"] is JsonObject mcp &&
            mcp.Remove("fancyengine"))
        {
            WriteUtf8(jsonPath, root.ToJsonString(PrettyJson));
        }
    }

    static void WriteUtf8(string path, string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, content, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        File.Move(tmp, path, overwrite: true);
    }

    static void TryDelete(string path) { try { if (File.Exists(path)) File.Delete(path); } catch { } }

    /// <summary>Baut den Prompt-Text für den /fancyengine MCP-Prompt (Claude Desktop u. a.).</summary>
    public static string BuildSlashCommandPrompt(string userRequest)
    {
        var sb = new StringBuilder();
        sb.AppendLine("Aktiviere deinen FancyEngine-OS-Modus und steuere/konfiguriere den Windows-Desktop des Nutzers über die `fancyengine_*` MCP-Tools.");
        sb.AppendLine();
        sb.AppendLine("Pflicht-Ablauf:");
        sb.AppendLine("1. Rufe ZUERST `fancyengine_overview` auf, um den kompletten Ist-Zustand (Monitore, OS-Module, Widgets, Wallpaper, Dock, RGB, FUN68-Tastatur, Task-Manager) zu sehen.");
        sb.AppendLine("2. Rufe bei visuellen, Layout- oder Einrichtungs-Aufgaben `fancyengine_screenshot` auf, um den Desktop selbst zu sehen.");
        sb.AppendLine("3. Wenn FancyEngine noch nicht eingerichtet ist (`isFreshSetup: true`) oder der Nutzer keinen konkreten Wunsch genannt hat: nutze `fancyengine_ask` oder `fancyengine_form` (interaktive Glas-Popups direkt auf dem Desktop!), um Stil, Widgets, Apps und RGB-Wünsche abzufragen, und richte danach ALLES komplett ein.");
        sb.AppendLine("4. Wenn der Nutzer Apps/Fenster verteilen will: prüfe `fancyengine_list_windows`, starte fehlende Apps per `fancyengine_launch_app` und ordne alles sauber per `fancyengine_arrange_windows`.");
        sb.AppendLine("5. Prüfe visuelle Änderungen am Ende kurz mit `fancyengine_screenshot` und melde den Abschluss mit einem kurzen `fancyengine_popup` (`kind: \"success\"`).");
        if (!string.IsNullOrWhiteSpace(userRequest))
        {
            sb.AppendLine();
            sb.AppendLine($"Konkreter Wunsch des Nutzers: {userRequest}");
        }
        return sb.ToString();
    }

    /// <summary>AI-optimierter Agent-Skill (SKILL.md) für Claude Code, Antigravity CLI &amp; Antigravity IDE.</summary>
    public const string AgentSkillMarkdown = """
---
name: fancyengine
description: >-
  Steuert und konfiguriert das komplette FancyEngine Windows-Desktop-OS über die fancyengine_* MCP-Tools:
  Desktop visuell per Screenshot sehen, Ersteinrichtung im Dialog (Popups/Buttons/Formulare), Widgets & Homescreen-Presets
  anordnen, Wallpaper & Akzentfarben setzen, offene Apps & Fenster intelligent auf Monitoren verteilen,
  PC-RGB & FUN68 ISO HE Tastatur-RGB (inkl. Per-Key & Live-Gaming) steuern, Audio/Sound-Booster und Task-Manager verwalten.
  Aktivieren bei /fancyengine oder jeder Anfrage zu Desktop-Design, Widgets, Apps verteilen, Popups, Wallpaper, RGB oder FancyEngine.
---

# FancyEngine OS – KI-Agent-Steuerung (`fancyengine_*` MCP)

Du hast direkten Vollzugriff auf FancyEngine OS über den lokalen MCP-Server (`fancyengine_*`).

## Goldene Regeln (AI-optimiert)

1. **Erst sehen, dann handeln:** Starte jede Aufgabe mit `fancyengine_overview` (schnell, kompakt, zeigt alles).
   Bei Design-, Widget-, Wallpaper- oder Fenster-Aufgaben zusätzlich `fancyengine_screenshot` aufrufen – du kannst den Desktop wirklich sehen!
2. **Kein Rate-Spiel bei Ersteinrichtung:** Wenn `isFreshSetup: true` oder der Nutzer „richte mir alles ein“ sagt, nutze `fancyengine_ask` (2–5 Buttons) oder `fancyengine_form` (kompaktes Setup-Formular), um Stil, Lieblings-Apps fürs Dock, Wallpaper & RGB abzufragen.
3. **Sichtbare Rückmeldung per Glas-Popup:**
   - Bei mehrschrittigen Umbauten: kurzes Start-Popup `fancyengine_popup` (`kind: "info"`).
   - Nach Abschluss: genau ein `fancyengine_popup` (`kind: "success"`) mit 1-Satz-Ergebnis.
4. **Visuelle Endkontrolle:** Nach Widget-Positionierungen, Presets oder Fenster-Verteilung einmal `fancyengine_screenshot` prüfen, damit nichts überlappt oder abgeschnitten ist.
5. **Sicherheit:** Niemals ungefragt kritische Systemprozesse beenden. Bei `fancyengine_manage_process(action="kill")` nur Prozesse schließen, die der Nutzer nennt.

## Werkzeug-Landkarte

### 1. Sehen & Einsehen
- `fancyengine_overview` — Kompletter Zustand (Monitore, OS-Module, Widgets, Dock, Wallpaper, Audio, PC-RGB, FUN68-Tastatur, Task-Manager).
- `fancyengine_screenshot` — Live-Bild (`primary`, `all`, `monitor`, `foreground`) zur visuellen Prüfung.
- `fancyengine_get_config` — Gesamte Konfiguration (ohne PIN-Hash).
- `fancyengine_list_windows` — Alle offenen Fenster inkl. HWND, Titel, Prozess, Monitor & Koordinaten.
- `fancyengine_list_installed_apps` — Installierte Windows-Apps durchsuchen.
- `fancyengine_list_wallpapers` / `fancyengine_list_presets` / `fancyengine_system_stats`.

### 2. Desktop, Homescreen & OS-Module einrichten
- `fancyengine_apply_preset` — Komplettes Homescreen-Preset (`sakura`, `minimal`, … oder `restore`).
- `fancyengine_configure_widgets` — Widgets ein/aus, positionieren (`x/y` in px oder `0..1`), skalieren, Opacity oder `autoLayout` (`clean_corners`, `minimal`, `gaming_hud`, `left_rail`).
- `fancyengine_configure_look` — Akzentfarbe, Schrift, Label, Titelleisten, Taskleiste, Custom-Cursor, Fenster-Swipe, Desktop-Symbole.
- `fancyengine_manage_dock` / `fancyengine_manage_desktop_apps` — Apps im Dock & auf dem Desktop verwalten.
- `fancyengine_set_wallpaper` — Hintergrundbild/Video/Szene wechseln, Ton & Zufallsmodus.
- `fancyengine_manage_wallpaper_schedules` — Datumsbasierte Wallpaper-Zeitpläne verwalten (`list`, `add`, `update`, `remove`, `set_enabled`, `clear` für `MM-dd`, `dd.MM.yyyy`, `yyyy-MM-dd`).
- `fancyengine_os_modules` — Einzelne OS-Module oder `os_mode_on` / `windows_default`.

### 3. Apps & Fenster verteilen
- `fancyengine_launch_app` — Installierte App, Datei oder URL starten.
- `fancyengine_arrange_windows` — Fenster intelligent verteilen (`split_left_right`, `split_thirds`, `grid_2x2`, `focus_main_side`, `cascade`, `distribute_monitors`) oder einzelnes Fenster verschieben/fokussieren/minimieren/schließen.

### 4. Interaktive Glas-Popups auf dem Desktop
- `fancyengine_popup` — Dezentes Glas-Popup oben rechts (optional mit Button zu Einstellungs-Tab).
- `fancyengine_ask` — Rückfrage mit 2–6 klickbaren Buttons (liefert geklickte Option zurück).
- `fancyengine_form` — Kompaktes Glas-Formular für mehrere Einstellungen auf einmal.

### 5. Hardware, RGB, Audio & Task-Manager
- `fancyengine_set_pc_rgb` — PC-Gehäuse-/Mainboard-LEDs (Modi, Verläufe, Live-Gaming).
- `fancyengine_set_keyboard_rgb` — **MonsGeek FUN68 ISO HE** & OpenRGB-Tastaturen (Per-Key `perKeyColors`, 20 Hardware-Effekte, Live-Gaming-Mode, Audio-Reaktiv).
- `fancyengine_set_audio` — System-/App-Lautstärke & Sound-Booster.
- `fancyengine_manage_process` — FancyEngine Task-Manager / Einstellungen öffnen, Prozesse verwalten.

## Ablauf für `/fancyengine` (Ersteinrichtung oder Schnellsteuerung)
1. `fancyengine_overview` aufrufen.
2. Falls MCP offline ist: Nutzer kurz erklären → *FancyEngine öffnen → Tab „KI & MCP“ → „MCP-Server aktivieren“ einschalten*.
3. Falls der Nutzer ein komplettes Setup möchte: `fancyengine_list_presets` + `fancyengine_list_wallpapers` + `fancyengine_list_installed_apps` prüfen, per `fancyengine_form` oder `fancyengine_ask` Vorlieben abholen, alles in 2–4 gezielten Tool-Aufrufen anwenden, mit `fancyengine_screenshot` kontrollieren und mit `fancyengine_popup(kind="success")` abschließen.
""";

    /// <summary>Slash-Command-Datei für Claude Code (~/.claude/commands/fancyengine.md) &amp; Antigravity CLI.</summary>
    public const string SlashCommandMarkdown = """
---
description: FancyEngine Windows-Desktop-OS steuern, einrichten, sehen (Screenshots), Apps verteilen, Popups zeigen, Widgets/Wallpaper/RGB/Audio/Task-Manager verwalten.
---

Nutze den **FancyEngine MCP-Server** (`fancyengine_*` Werkzeuge) und den Skill `fancyengine`, um den Wunsch des Nutzers direkt auf seinem Windows-Desktop umzusetzen.

Anfrage des Nutzers: $ARGUMENTS

Vorgehen:
1. Rufe zuerst `fancyengine_overview` auf (und bei Optik/Layout zusätzlich `fancyengine_screenshot`).
2. Wenn noch nichts eingerichtet ist oder keine konkrete Anfrage mitgegeben wurde, biete über `fancyengine_ask` oder `fancyengine_form` eine interaktive 1-Klick-Einrichtung an (Design/Preset, Widgets, Dock-Apps, Wallpaper & Zeitpläne, FUN68-Tastatur- & PC-RGB, Custom Task-Manager).
3. Führe gewünschte Änderungen direkt über die `fancyengine_*` Tools aus (Desktop konfigurieren, Apps starten & per `fancyengine_arrange_windows` verteilen, Wallpaper-Zeitpläne, RGB/Audio/Widgets setzen).
4. Kontrolliere visuelle Änderungen per `fancyengine_screenshot` und zeige zum Abschluss ein kurzes `fancyengine_popup` (`kind: "success"`).
""";

    /// <summary>Antigravity IDE Global Workflow (~/.gemini/antigravity/global_workflows/fancyengine.md).</summary>
    public const string AntigravityWorkflowMarkdown = """
---
description: FancyEngine Desktop-OS steuern, einrichten, visuell prüfen, Apps verteilen, Popups zeigen & Hardware/RGB verwalten
---

1. Rufe `fancyengine_overview` auf, um den kompletten aktuellen Zustand von FancyEngine OS (Monitore, Widgets, OS-Module, Wallpaper, Dock, RGB, FUN68-Tastatur, Task-Manager) einzusehen.
2. Wenn es um Desktop-Optik, Widgets, Wallpaper oder Fenster geht, mache zuerst mit `fancyengine_screenshot` ein Live-Bild.
3. Wenn der Nutzer FancyEngine einrichten möchte oder keinen konkreten Befehl angegeben hat, frage seine Wünsche kompakt per `fancyengine_ask` oder `fancyengine_form` ab und konfiguriere alles komplett.
4. Nutze `fancyengine_configure_widgets`, `fancyengine_configure_look`, `fancyengine_apply_preset`, `fancyengine_set_wallpaper`, `fancyengine_manage_wallpaper_schedules`, `fancyengine_manage_dock`, `fancyengine_launch_app`, `fancyengine_arrange_windows`, `fancyengine_set_pc_rgb`, `fancyengine_set_keyboard_rgb`, `fancyengine_set_audio` und `fancyengine_manage_process` gezielt für alle gewünschten Änderungen.
5. Prüfe visuelle Änderungen per `fancyengine_screenshot` und melde den Erfolg mit `fancyengine_popup` (`kind: "success"`).
""";
}
