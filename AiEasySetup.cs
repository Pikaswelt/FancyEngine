using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace FancyEngine;

/// <summary>Ein abgerufenes Modell für einen KI-CLI-Client.</summary>
public sealed record AiModelOption(string Id, string Label)
{
    public override string ToString() => string.IsNullOrWhiteSpace(Label) || Label == Id ? Id : $"{Label}  ({Id})";
}

/// <summary>Definition eines unterstützten Headless-KI-CLI-Clients.</summary>
public sealed record HeadlessClientSpec(
    string Id,
    string Name,
    string ShortTag,
    string BinaryName,
    string[] FallbackBinaries,
    string InstallPowerShellCmd,
    string LoginTerminalCmd,
    string[] ReasoningLevels,
    AiModelOption[] FallbackModels);

/// <summary>
/// Easy KI-Setup &amp; Headless-Onboarding-Engine für FancyEngine:
/// - Erkennt Antigravity CLI, Claude Code, OpenAI Codex CLI, Gemini CLI, OpenCode &amp; Cursor Agent.
/// - Fragt bei fehlender Installation, ob installiert werden soll; öffnet bei fehlendem Login das Terminal.
/// - Aktiviert MCP &amp; trägt MCP + Skill automatisch ein.
/// - Ruft verfügbare Modelle LIVE vom Client ab, lässt Modell &amp; Reasoning wählen und startet den Agenten
///   per 1 Klick im Headless-Mode fürs komplette Introducing über FancyEngine-Glas-Popups!
/// </summary>
public static class AiEasySetup
{
    public static readonly HeadlessClientSpec[] Clients =
    [
        new(
            "antigravity_cli", "Antigravity CLI", "Google AGY",
            "agy", ["agy.exe", "agy.cmd"],
            "npm install -g @google/antigravity-cli",
            "agy",
            ["", "low", "medium", "high", "xhigh", "max"],
            [
                new("gemini-4-neon-high", "Gemini 4 Neon (High)"),
                new("gemini-4-neon-medium", "Gemini 4 Neon (Medium)"),
                new("gemini-4-carbon-medium", "Gemini 4 Carbon (Medium)"),
                new("claude-opus-5-5-high", "Claude Opus 5.5 (High)"),
                new("claude-sonnet-5-5-medium", "Claude Sonnet 5.5 (Medium)"),
            ]),

        new(
            "claude_code", "Claude Code", "Anthropic",
            "claude", ["claude.exe", "claude.cmd"],
            "irm https://claude.ai/install.ps1 | iex",
            "claude auth login",
            ["", "low", "medium", "high"],
            [
                new("sonnet", "Claude Sonnet (Aktuell)"),
                new("opus", "Claude Opus (Aktuell)"),
                new("haiku", "Claude Haiku (Schnell)"),
            ]),

        new(
            "codex", "OpenAI Codex CLI", "OpenAI",
            "codex", ["codex.exe", "codex.cmd"],
            "npm install -g @openai/codex",
            "codex login",
            ["", "low", "medium", "high", "xhigh"],
            [
                new("gpt-5.4", "GPT-5.4"),
                new("gpt-5.3-codex", "GPT-5.3 Codex"),
                new("o3", "OpenAI o3"),
                new("gpt-5-mini", "GPT-5 Mini"),
            ]),

        new(
            "gemini_cli", "Gemini CLI", "Google",
            "gemini", ["gemini.exe", "gemini.cmd"],
            "npm install -g @google/gemini-cli",
            "gemini",
            [""],
            [
                new("gemini-2.5-pro", "Gemini 2.5 Pro"),
                new("gemini-2.5-flash", "Gemini 2.5 Flash"),
            ]),

        new(
            "opencode", "OpenCode", "Multi-Provider",
            "opencode", ["opencode.exe", "opencode.cmd"],
            "npm install -g opencode-ai",
            "opencode providers",
            [""],
            [
                new("anthropic/claude-sonnet-4-5", "Claude Sonnet 4.5"),
                new("openai/gpt-5", "GPT-5"),
                new("google/gemini-2.5-pro", "Gemini 2.5 Pro"),
            ]),

        new(
            "cursor", "Cursor Agent", "Cursor",
            "cursor-agent", ["cursor-agent.exe", "cursor-agent.cmd", "agent.cmd"],
            "irm https://cursor.com/install.ps1 | iex",
            "cursor-agent login",
            [""],
            [
                new("auto", "Auto (Empfohlen)"),
                new("claude-sonnet-4", "Claude Sonnet"),
                new("gpt-5", "GPT-5"),
                new("gemini-2.5-pro", "Gemini 2.5 Pro"),
            ]),
    ];

    static readonly object RunLock = new();
    static Process? _activeHeadlessProc;
    static int _activeAgentGen;
    static int _wizardRunning;

    public static bool IsAgentRunning => _activeHeadlessProc is { HasExited: false };
    public static string ActiveStatusText { get; private set; } = "";
    public static string LastAgentOutput { get; private set; } = "";
    public static event Action? StateChanged;

    static void Notify()
    {
        var app = Application.Current;
        if (app == null || App.Exiting) return;
        app.Dispatcher.BeginInvoke(() => StateChanged?.Invoke());
    }

    public static HeadlessClientSpec? GetSpec(string clientId) =>
        Clients.FirstOrDefault(c => c.Id.Equals(clientId, StringComparison.OrdinalIgnoreCase));

    /// <summary>Sucht das ausführbare CLI-Binary in PATH und typischen Windows-Installationsordnern.</summary>
    public static string? FindCliExecutable(string binaryName, string[]? fallbacks = null)
    {
        var candidates = new List<string> { binaryName };
        if (fallbacks != null) candidates.AddRange(fallbacks);

        // 1. Typische Benutzer-Installationsordner direkt prüfen (klappt auch ohne Neustart nach npm/install.ps1!)
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        string localApp = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string[] searchDirs =
        [
            Path.Combine(home, ".local", "bin"),
            Path.Combine(home, ".opencode", "bin"),
            Path.Combine(home, ".claude", "bin"),
            Path.Combine(appData, "npm"),
            Path.Combine(localApp, "Microsoft", "WinGet", "Links"),
            Path.Combine(localApp, "Programs", "antigravity"),
            Path.Combine(localApp, "Programs", "cursor-agent"),
            Path.Combine(localApp, "Volta", "bin"),
            Path.Combine(home, ".bun", "bin"),
        ];

        string[] exts = ["", ".exe", ".cmd", ".bat"];
        foreach (var dir in searchDirs)
        {
            if (!Directory.Exists(dir)) continue;
            foreach (var cand in candidates)
            {
                foreach (var ext in exts)
                {
                    string p = Path.Combine(dir, cand.EndsWith(ext, StringComparison.OrdinalIgnoreCase) ? cand : cand + ext);
                    if (File.Exists(p)) return p;
                }
            }
        }

        // 2. PATH durchsuchen
        string pathEnv = Environment.GetEnvironmentVariable("PATH") ?? "";
        foreach (var dir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            var d = dir.Trim();
            if (!Directory.Exists(d)) continue;
            foreach (var cand in candidates)
            {
                foreach (var ext in exts)
                {
                    string p = Path.Combine(d, cand.EndsWith(ext, StringComparison.OrdinalIgnoreCase) ? cand : cand + ext);
                    if (File.Exists(p)) return p;
                }
            }
        }

        return null;
    }

    public static bool IsInstalled(HeadlessClientSpec spec) => FindCliExecutable(spec.BinaryName, spec.FallbackBinaries) != null;

    /// <summary>Prüft, ob der Nutzer im gewählten KI-Client eingeloggt ist.</summary>
    public static async Task<(bool LoggedIn, string Detail)> CheckLoggedInAsync(HeadlessClientSpec spec, string exePath)
    {
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        switch (spec.Id)
        {
            case "antigravity_cli":
            {
                var (code, stdout, stderr) = await RunCliCaptureAsync(exePath, "models", timeoutMs: 12000);
                string combined = (stdout + "\n" + stderr).Trim();
                bool hasModels = ParseAgyModels(stdout).Count > 0;
                bool needsLogin = combined.Contains("login", StringComparison.OrdinalIgnoreCase)
                                  || combined.Contains("not authenticated", StringComparison.OrdinalIgnoreCase)
                                  || combined.Contains("sign in", StringComparison.OrdinalIgnoreCase);
                if (code == 0 && hasModels && !needsLogin)
                    return (true, "Bei Antigravity angemeldet");
                return (false, "Noch nicht bei Antigravity angemeldet");
            }

            case "claude_code":
            {
                if (!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("ANTHROPIC_API_KEY")))
                    return (true, "Über ANTHROPIC_API_KEY angemeldet");
                var (code, stdout, stderr) = await RunCliCaptureAsync(exePath, "auth status", timeoutMs: 8000);
                string all = stdout + "\n" + stderr;
                if (code == 0 && !all.Contains("not logged in", StringComparison.OrdinalIgnoreCase)
                              && !all.Contains("\"loggedIn\": false", StringComparison.OrdinalIgnoreCase)
                              && !all.Contains("\"loggedIn\":false", StringComparison.OrdinalIgnoreCase))
                    return (true, "Bei Claude Code angemeldet");
                if (File.Exists(Path.Combine(home, ".claude", ".credentials.json")))
                    return (true, "Claude-Anmeldedaten gefunden");
                return (false, "Noch nicht bei Claude Code angemeldet");
            }

            case "codex":
            {
                if (!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("OPENAI_API_KEY")))
                    return (true, "Über OPENAI_API_KEY angemeldet");
                var (code, stdout, stderr) = await RunCliCaptureAsync(exePath, "login status", timeoutMs: 8000);
                string all = stdout + "\n" + stderr;
                if (code == 0 && !all.Contains("not logged in", StringComparison.OrdinalIgnoreCase))
                    return (true, "Bei OpenAI Codex angemeldet");
                if (File.Exists(Path.Combine(home, ".codex", "auth.json")))
                    return (true, "Codex-Anmeldedaten gefunden");
                return (false, "Noch nicht bei OpenAI Codex angemeldet");
            }

            case "gemini_cli":
            {
                if (!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("GEMINI_API_KEY")) ||
                    !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("GOOGLE_API_KEY")) ||
                    File.Exists(Path.Combine(home, ".gemini", "oauth_creds.json")))
                    return (true, "Bei Gemini CLI angemeldet");
                return (false, "Noch nicht bei Gemini CLI angemeldet");
            }

            case "opencode":
            {
                var (code, stdout, _) = await RunCliCaptureAsync(exePath, "models", timeoutMs: 12000);
                if (code == 0 && ParseLineModels(stdout).Count > 0)
                    return (true, "OpenCode Provider bereit");
                return (false, "Noch kein Provider in OpenCode angemeldet");
            }

            default:
                return (true, "Bereit");
        }
    }

    /// <summary>Ruft verfügbare Modelle LIVE vom Client ab (mit sauberem Fallback, falls der Client keinen list-Befehl hat).</summary>
    public static async Task<(List<AiModelOption> Models, bool LiveFetched)> FetchModelsAsync(HeadlessClientSpec spec, string exePath)
    {
        try
        {
            if (spec.Id == "antigravity_cli")
            {
                var (code, stdout, _) = await RunCliCaptureAsync(exePath, "models", timeoutMs: 12000);
                if (code == 0)
                {
                    var parsed = ParseAgyModels(stdout);
                    if (parsed.Count > 0) return (parsed, true);
                }
            }
            else if (spec.Id == "opencode")
            {
                var (code, stdout, _) = await RunCliCaptureAsync(exePath, "models", timeoutMs: 12000);
                if (code == 0)
                {
                    var parsed = ParseLineModels(stdout);
                    if (parsed.Count > 0) return (parsed, true);
                }
            }
            else if (spec.Id == "claude_code")
            {
                // Lokale Claude-Konfiguration nach bevorzugtem Modell durchsuchen + Standard-Aliase anbieten
                var list = new List<AiModelOption>(spec.FallbackModels);
                string cfgPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude", "settings.json");
                if (File.Exists(cfgPath))
                {
                    try
                    {
                        using var doc = JsonDocument.Parse(File.ReadAllText(cfgPath));
                        if (doc.RootElement.TryGetProperty("model", out var m) && m.GetString() is string configured && !string.IsNullOrWhiteSpace(configured))
                            if (!list.Any(x => x.Id.Equals(configured, StringComparison.OrdinalIgnoreCase)))
                                list.Insert(0, new AiModelOption(configured, $"{configured} (Konfiguriert)"));
                    }
                    catch { }
                }
                return (list, false);
            }
            else if (spec.Id == "codex")
            {
                var list = new List<AiModelOption>(spec.FallbackModels);
                string toml = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".codex", "config.toml");
                if (File.Exists(toml))
                {
                    foreach (var line in File.ReadAllLines(toml))
                    {
                        var tr = line.Trim();
                        if (tr.StartsWith("model", StringComparison.OrdinalIgnoreCase) && tr.Contains('='))
                        {
                            var val = tr[(tr.IndexOf('=') + 1)..].Trim().Trim('"', '\'');
                            if (!string.IsNullOrWhiteSpace(val) && !list.Any(x => x.Id.Equals(val, StringComparison.OrdinalIgnoreCase)))
                                list.Insert(0, new AiModelOption(val, $"{val} (Konfiguriert)"));
                            break;
                        }
                    }
                }
                return (list, false);
            }
        }
        catch (Exception ex) { Config.Log(ex); }

        return (spec.FallbackModels.ToList(), false);
    }

    static List<AiModelOption> ParseAgyModels(string stdout)
    {
        var list = new List<AiModelOption>();
        foreach (var raw in stdout.Replace("\r", "").Split('\n'))
        {
            var line = raw.Trim();
            if (string.IsNullOrWhiteSpace(line) || line.StartsWith("Fetching", StringComparison.OrdinalIgnoreCase)) continue;
            var parts = line.Split('\t', 2, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 2)
                list.Add(new AiModelOption(parts[0].Trim(), parts[1].Trim()));
            else if (!line.Contains(' ') && line.Contains('-'))
                list.Add(new AiModelOption(line, line));
        }
        return list;
    }

    static List<AiModelOption> ParseLineModels(string stdout)
    {
        var list = new List<AiModelOption>();
        foreach (var raw in stdout.Replace("\r", "").Split('\n'))
        {
            var line = raw.Trim();
            if (string.IsNullOrWhiteSpace(line) || line.Contains(' ') || !line.Contains('/')) continue;
            list.Add(new AiModelOption(line, line));
        }
        return list.Take(60).ToList();
    }

    /// <summary>Öffnet ein sichtbares PowerShell-Terminal für Installation oder Login und wartet auf Abschluss.</summary>
    public static Task<int> RunInVisibleTerminalAsync(string title, string command, string? footerHint = null) => Task.Run(() =>
    {
        try
        {
            string hint = string.IsNullOrWhiteSpace(footerHint)
                ? "Fertig! Du kannst dieses Fenster jetzt schließen – FancyEngine macht automatisch weiter."
                : footerHint;
            string script =
                $"$Host.UI.RawUI.WindowTitle = '{title.Replace("'", "''")}'; " +
                $"Write-Host '=== {title.Replace("'", "''")} ===' -ForegroundColor Cyan; " +
                $"{command}; " +
                $"Write-Host ''; Write-Host '{hint.Replace("'", "''")}' -ForegroundColor Green; " +
                $"Start-Sleep -Seconds 2";

            string encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(script));
            var psi = new ProcessStartInfo("powershell.exe", $"-NoProfile -ExecutionPolicy Bypass -EncodedCommand {encoded}")
            {
                UseShellExecute = true
            };
            using var p = Process.Start(psi);
            p?.WaitForExit();
            return p?.ExitCode ?? -1;
        }
        catch (Exception ex)
        {
            Config.Log(ex);
            return -1;
        }
    });

    /// <summary>Kompletter 1-Klick Easy-Setup-Ablauf beim Anklicken eines Clients (Install → Login → MCP/Skill → Live-Modelle → Headless-Introducing!).</summary>
    public static async Task RunEasySetupWizardAsync(Window owner, HeadlessClientSpec spec, Action? onFinished = null)
    {
        if (Interlocked.CompareExchange(ref _wizardRunning, 1, 0) != 0)
        {
            McpPopups.ShowToast("Easy Setup aktiv", "Es läuft bereits ein Einrichtungs-Assistent.", "info", 4);
            return;
        }
        try
        {
            // 1. Prüfen ob Client installiert ist
            ActiveStatusText = $"Prüfe Installation von {spec.Name} …";
            Notify();

            string? exe = FindCliExecutable(spec.BinaryName, spec.FallbackBinaries);
            if (exe == null)
            {
                var installAsk = MessageBox.Show(
                    owner,
                    $"{spec.Name} ({spec.BinaryName}) wurde auf diesem PC noch nicht gefunden.\n\n" +
                    $"Soll FancyEngine {spec.Name} jetzt automatisch für dich installieren?\n\nBefehl: {spec.InstallPowerShellCmd}",
                    $"Easy Setup · {spec.Name} installieren",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Question);

                if (installAsk != MessageBoxResult.Yes)
                {
                    ActiveStatusText = $"Installation von {spec.Name} abgebrochen.";
                    Notify();
                    return;
                }

                ActiveStatusText = $"Installiere {spec.Name} im Terminal …";
                Notify();
                await RunInVisibleTerminalAsync($"{spec.Name} installieren", spec.InstallPowerShellCmd);

                exe = FindCliExecutable(spec.BinaryName, spec.FallbackBinaries);
                if (exe == null)
                {
                    MessageBox.Show(owner,
                        $"{spec.Name} konnte nach der Installation noch nicht im PATH gefunden werden. " +
                        "Prüfe ggf., ob Node.js/npm installiert ist, oder starte FancyEngine kurz neu.",
                        "Easy Setup", MessageBoxButton.OK, MessageBoxImage.Warning);
                    ActiveStatusText = $"{spec.Name} nicht gefunden.";
                    Notify();
                    return;
                }
            }

            // 2. Prüfen ob eingeloggt – sonst Login im Terminal öffnen!
            ActiveStatusText = $"Prüfe Login-Status für {spec.Name} …";
            Notify();
            var (loggedIn, loginDetail) = await CheckLoggedInAsync(spec, exe);
            if (!loggedIn)
            {
                McpPopups.ShowToast($"{spec.Name} Login nötig", "Ein Terminal für die Anmeldung wird geöffnet – danach startet automatisch die Modell-Auswahl.", "info", 8);
                ActiveStatusText = $"Warte auf Login in {spec.Name} (Terminal geöffnet) …";
                Notify();

                await RunInVisibleTerminalAsync(
                    $"{spec.Name} Anmeldung",
                    spec.LoginTerminalCmd,
                    "Anmeldung abgeschlossen? Schließe das Fenster, damit FancyEngine weitermacht.");

                (loggedIn, loginDetail) = await CheckLoggedInAsync(spec, exe);
                if (!loggedIn)
                {
                    var cont = MessageBox.Show(owner,
                        $"Der Login für {spec.Name} konnte noch nicht bestätigt werden ({loginDetail}).\n\nTrotzdem fortfahren und Modelle abrufen?",
                        "Login prüfen", MessageBoxButton.YesNo, MessageBoxImage.Question);
                    if (cont != MessageBoxResult.Yes)
                    {
                        ActiveStatusText = $"Login für {spec.Name} abgebrochen.";
                        Notify();
                        return;
                    }
                }
            }

            // 3. MCP automatisch aktivieren + MCP & Agent-Skill eintragen!
            ActiveStatusText = $"Aktiviere FancyEngine MCP & installiere Skill für {spec.Name} …";
            Notify();
            if (!Config.Current.McpEnabled)
            {
                Config.Current.McpEnabled = true;
                Config.Save();
            }
            FancyMcpServer.Apply();
            McpClientInstaller.InstallForClient(spec.Id);

            // 4. Verfügbare Modelle LIVE abrufen!
            ActiveStatusText = $"Rufe verfügbare Modelle von {spec.Name} ab …";
            Notify();
            var (models, liveFetched) = await FetchModelsAsync(spec, exe);

            // 5. Modell, Reasoning & Aufgabe im cleanen Glas-Dialog wählen lassen
            var pick = ShowModelPickerDialog(owner, spec, models, liveFetched);
            if (pick == null)
            {
                ActiveStatusText = "Start abgebrochen (MCP & Skill sind bereits eingerichtet).";
                Notify();
                onFinished?.Invoke();
                return;
            }

            // 6. Agent per 1 Klick im Headless-Mode starten!
            await StartHeadlessAgentAsync(spec, exe, pick.Value.ModelId, pick.Value.Reasoning, pick.Value.CustomPrompt);
            onFinished?.Invoke();
        }
        catch (Exception ex)
        {
            Config.Log(ex);
            ActiveStatusText = $"Fehler: {ex.Message}";
            Notify();
        }
        finally
        {
            Interlocked.Exchange(ref _wizardRunning, 0);
        }
    }

    static (string ModelId, string Reasoning, string CustomPrompt)? ShowModelPickerDialog(
        Window owner,
        HeadlessClientSpec spec,
        List<AiModelOption> models,
        bool liveFetched)
    {
        (string, string, string)? result = null;
        var dlg = new Window
        {
            Title = $"{spec.Name} · Modell & Reasoning wählen",
            Width = 500, SizeToContent = SizeToContent.Height,
            WindowStyle = WindowStyle.None, AllowsTransparency = true, Background = Brushes.Transparent,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, Owner = owner,
            ResizeMode = ResizeMode.NoResize
        };

        var modelCombo = new ComboBox
        {
            ItemsSource = models,
            SelectedIndex = models.Count > 0 ? 0 : -1,
            Padding = new Thickness(10, 7, 10, 7),
            Margin = new Thickness(0, 4, 0, 12)
        };

        var reasoningOptions = spec.ReasoningLevels.Select(r => string.IsNullOrEmpty(r) ? "Standard (Automatisch)" : r.ToUpperInvariant()).ToList();
        var reasoningCombo = new ComboBox
        {
            ItemsSource = reasoningOptions,
            SelectedIndex = reasoningOptions.Count > 2 ? 2 : 0, // z. B. MEDIUM als ausgewogener Standard
            Padding = new Thickness(10, 7, 10, 7),
            Margin = new Thickness(0, 4, 0, 12),
            IsEnabled = spec.ReasoningLevels.Length > 1
        };

        var promptBox = new TextBox
        {
            Height = 64, TextWrapping = TextWrapping.Wrap, AcceptsReturn = true,
            VerticalContentAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 4, 0, 14),
            ToolTip = "Leer lassen für das komplette interaktive FancyEngine-Introducing über Glas-Popups"
        };

        var startBtn = new Button
        {
            Content = "Headless-Agent jetzt starten",
            Style = (Style)Application.Current.FindResource("AccentButton"),
            Padding = new Thickness(18, 9, 18, 9),
            Margin = new Thickness(8, 0, 0, 0)
        };
        var cancelBtn = new Button
        {
            Content = "Abbrechen",
            Style = (Style)Application.Current.FindResource("FlatButton"),
            Padding = new Thickness(14, 9, 14, 9)
        };

        cancelBtn.Click += (_, _) => dlg.Close();
        startBtn.Click += (_, _) =>
        {
            string modelId = (modelCombo.SelectedItem as AiModelOption)?.Id ?? models.FirstOrDefault()?.Id ?? "";
            string reasoning = "";
            if (spec.ReasoningLevels.Length > 0)
            {
                int rIdx = Math.Clamp(reasoningCombo.SelectedIndex, 0, spec.ReasoningLevels.Length - 1);
                reasoning = spec.ReasoningLevels[rIdx];
            }
            result = (modelId, reasoning, promptBox.Text.Trim());
            dlg.Close();
        };

        var stack = new StackPanel
        {
            Children =
            {
                new TextBlock { Text = $"EASY SETUP · {spec.Name.ToUpperInvariant()}", FontSize = 10, FontWeight = FontWeights.Bold, Foreground = (Brush)Application.Current.Resources["AccentBrush"] },
                new TextBlock { Text = "Modell & Reasoning auswählen", FontSize = 19, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White, Margin = new Thickness(0, 3, 0, 2) },
                new TextBlock
                {
                    Text = liveFetched
                        ? $"✓ {models.Count} Modelle live von {spec.Name} abgerufen · MCP & Skill sind bereits eingetragen."
                        : $"✓ {spec.Name} ist bereit · MCP & Skill sind eingetragen. Wähle dein Modell für den Headless-Start:",
                    FontSize = 12, Foreground = new SolidColorBrush(Color.FromRgb(0x8E, 0xF0, 0xAA)),
                    TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 14)
                },
                new TextBlock { Text = "Modell", FontSize = 12, Foreground = new SolidColorBrush(Color.FromArgb(0xCC, 255, 255, 255)) },
                modelCombo,
                new TextBlock { Text = "Reasoning / Denktiefe", FontSize = 12, Foreground = new SolidColorBrush(Color.FromArgb(0xCC, 255, 255, 255)) },
                reasoningCombo,
                new TextBlock { Text = "Optionaler Start-Wunsch (leer = Komplettes interaktives Introducing per Popups)", FontSize = 12, Foreground = new SolidColorBrush(Color.FromArgb(0xCC, 255, 255, 255)) },
                promptBox,
                new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Children = { cancelBtn, startBtn } }
            }
        };

        dlg.Content = new Border
        {
            CornerRadius = new CornerRadius(16), Padding = new Thickness(22, 18, 22, 18), Margin = new Thickness(10),
            Background = new SolidColorBrush(Color.FromArgb(0xF6, 0x0E, 0x10, 0x18)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x55, Theme.Accent.R, Theme.Accent.G, Theme.Accent.B)),
            BorderThickness = new Thickness(1.2),
            Child = stack
        };

        dlg.ShowDialog();
        return result;
    }

    /// <summary>Startet den gewählten KI-Agenten unsichtbar im Headless-Mode mit dem Introducing-Prompt.</summary>
    public static Task StartHeadlessAgentAsync(HeadlessClientSpec spec, string exePath, string modelId, string reasoning, string customPrompt)
    {
        StopRunningAgent();
        int myGen;
        lock (RunLock) myGen = ++_activeAgentGen;

        string prompt = BuildIntroducingPrompt(customPrompt);
        var (psi, sendViaStdin) = BuildHeadlessProcessStartInfo(spec, exePath, modelId, reasoning, prompt);

        ActiveStatusText = $"● {spec.Name} ({modelId}) läuft im Headless-Mode …";
        LastAgentOutput = "";
        Notify();

        McpPopups.ShowToast(
            $"{spec.Name} gestartet",
            string.IsNullOrWhiteSpace(customPrompt)
                ? $"Modell {modelId} startet jetzt dein persönliches FancyEngine-Introducing per Popups …"
                : $"Modell {modelId} arbeitet im Hintergrund an deinem Wunsch …",
            "info", 6);

        return Task.Run(() =>
        {
            try
            {
                using var proc = Process.Start(psi);
                if (proc == null)
                {
                    ActiveStatusText = $"Konnte {spec.Name} nicht starten.";
                    Notify();
                    return;
                }

                bool superseded = false;
                lock (RunLock)
                {
                    if (_activeAgentGen != myGen)
                        superseded = true;
                    else
                        _activeHeadlessProc = proc;
                }
                if (superseded)
                {
                    try { proc.Kill(entireProcessTree: true); } catch { }
                    return;
                }

                if (sendViaStdin)
                {
                    proc.StandardInput.Write(prompt);
                    proc.StandardInput.Flush();
                }
                proc.StandardInput.Close();

                var sb = new StringBuilder();
                proc.OutputDataReceived += (_, e) => { if (e.Data != null) { lock (sb) sb.AppendLine(e.Data); } };
                proc.ErrorDataReceived += (_, e) => { if (e.Data != null) { lock (sb) sb.AppendLine(e.Data); } };
                proc.BeginOutputReadLine();
                proc.BeginErrorReadLine();
                proc.WaitForExit();

                lock (sb) LastAgentOutput = sb.ToString().Trim();
                int code = proc.ExitCode;
                lock (RunLock)
                {
                    if (_activeAgentGen == myGen)
                    {
                        ActiveStatusText = code == 0
                            ? $"✓ {spec.Name} ({modelId}) hat die Aufgabe erfolgreich abgeschlossen."
                            : $"⚠ {spec.Name} beendet (Code {code}).";
                    }
                }
            }
            catch (Exception ex)
            {
                Config.Log(ex);
                ActiveStatusText = $"⚠ Fehler beim Headless-Start: {ex.Message}";
                McpPopups.ShowToast($"{spec.Name} Fehler", ex.Message, "error", 7);
            }
            finally
            {
                lock (RunLock)
                {
                    if (_activeAgentGen == myGen)
                        _activeHeadlessProc = null;
                }
                Notify();
            }
        });
    }

    public static void StopRunningAgent()
    {
        lock (RunLock)
        {
            _activeAgentGen++;
            try
            {
                if (_activeHeadlessProc is { HasExited: false })
                {
                    _activeHeadlessProc.Kill(entireProcessTree: true);
                    ActiveStatusText = "Headless-Agent gestoppt.";
                }
            }
            catch { }
            finally
            {
                _activeHeadlessProc = null;
            }
        }
        Notify();
    }

    static string SanitizeToken(string? val)
    {
        if (string.IsNullOrWhiteSpace(val)) return "";
        var sb = new StringBuilder(val.Length);
        foreach (char c in val.Trim())
        {
            if (char.IsLetterOrDigit(c) || c is '.' or '_' or '-' or ':' or '/')
                sb.Append(c);
        }
        return sb.ToString();
    }

    static (ProcessStartInfo Psi, bool SendViaStdin) BuildHeadlessProcessStartInfo(
        HeadlessClientSpec spec, string exePath, string modelId, string reasoning, string prompt)
    {
        string safeModel = SanitizeToken(modelId);
        string safeReasoning = SanitizeToken(reasoning);
        bool isCmdScript = exePath.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase) || exePath.EndsWith(".bat", StringComparison.OrdinalIgnoreCase);
        bool useStdin = spec.Id is "claude_code" or "codex";

        var argList = new List<string>();
        switch (spec.Id)
        {
            case "antigravity_cli":
                argList.Add("-p");
                argList.Add(prompt);
                if (!string.IsNullOrEmpty(safeModel)) { argList.Add("--model"); argList.Add(safeModel); }
                if (!string.IsNullOrEmpty(safeReasoning)) { argList.Add("--effort"); argList.Add(safeReasoning); }
                argList.Add("--dangerously-skip-permissions");
                break;

            case "claude_code":
                argList.Add("-p");
                if (!string.IsNullOrEmpty(safeModel)) { argList.Add("--model"); argList.Add(safeModel); }
                if (!string.IsNullOrEmpty(safeReasoning)) { argList.Add("--effort"); argList.Add(safeReasoning); }
                argList.Add("--allowedTools");
                argList.Add("mcp__fancyengine__*");
                break;

            case "codex":
                argList.Add("exec");
                if (!string.IsNullOrEmpty(safeModel)) { argList.Add("--model"); argList.Add(safeModel); }
                if (!string.IsNullOrEmpty(safeReasoning)) { argList.Add("-c"); argList.Add($"model_reasoning_effort={safeReasoning}"); }
                argList.Add("--full-auto");
                argList.Add("-");
                break;

            case "gemini_cli":
                argList.Add("-p");
                argList.Add(prompt);
                if (!string.IsNullOrEmpty(safeModel)) { argList.Add("-m"); argList.Add(safeModel); }
                argList.Add("--yolo");
                break;

            case "opencode":
                argList.Add("run");
                argList.Add(prompt);
                if (!string.IsNullOrEmpty(safeModel)) { argList.Add("-m"); argList.Add(safeModel); }
                break;

            default:
                argList.Add("-p");
                argList.Add(prompt);
                if (!string.IsNullOrEmpty(safeModel)) { argList.Add("--model"); argList.Add(safeModel); }
                break;
        }

        ProcessStartInfo psi;
        if (isCmdScript)
        {
            // cmd.exe-Argumente sicher als einzeilige gequotete Parameter ohne Steuerzeichen/Quotes übergeben
            static string QuoteCmdArg(string s)
            {
                var clean = s.Replace("\r\n", " ").Replace('\r', ' ').Replace('\n', ' ')
                             .Replace("\"", "'").Replace("%", "%%").Replace("^", " ");
                return $"\"{clean}\"";
            }
            string joined = string.Join(" ", argList.Select(QuoteCmdArg));
            psi = new ProcessStartInfo("cmd.exe", $"/d /s /c \"\"{exePath}\" {joined}\"");
        }
        else
        {
            psi = new ProcessStartInfo(exePath);
            foreach (var a in argList) psi.ArgumentList.Add(a);
        }

        psi.UseShellExecute = false;
        psi.CreateNoWindow = true;
        psi.RedirectStandardInput = true;
        psi.RedirectStandardOutput = true;
        psi.RedirectStandardError = true;
        psi.StandardOutputEncoding = Encoding.UTF8;
        psi.StandardErrorEncoding = Encoding.UTF8;
        psi.WorkingDirectory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return (psi, useStdin);
    }

    static string BuildIntroducingPrompt(string customPrompt)
    {
        if (!string.IsNullOrWhiteSpace(customPrompt))
        {
            return
                "Du läufst im FancyEngine Headless-Modus mit direktem Zugriff auf die `fancyengine_*` MCP-Tools.\n" +
                "1. Rufe zuerst `fancyengine_overview` (und bei Layout/Design `fancyengine_screenshot`) auf.\n" +
                "2. Setze den Wunsch des Nutzers sauber um, frage bei Unklarheiten über `fancyengine_ask` oder `fancyengine_form` nach.\n" +
                "3. Prüfe visuelle Änderungen mit `fancyengine_screenshot` und zeige am Ende ein kurzes `fancyengine_popup` (kind='success').\n\n" +
                $"Wunsch des Nutzers: {customPrompt}";
        }

        return
            "Du bist der persönliche FancyEngine-OS-Einrichtungsassistent und läufst im Headless-Modus. Der Nutzer hat dich gerade über das 1-Klick Easy-Setup gestartet.\n" +
            "Führe jetzt ein kurzes, sympathisches, interaktives Introducing & Desktop-Setup direkt über die FancyEngine-Glas-Popups auf Deutsch durch:\n" +
            "1. Rufe zuerst `fancyengine_overview`, `fancyengine_list_presets` und `fancyengine_screenshot` auf, um den aktuellen Desktop, Monitore, Tastaturen (z. B. FUN68 ISO HE) und offene Apps zu sehen.\n" +
            "2. Begrüße den Nutzer kurz per `fancyengine_popup` (kind='info', Titel 'Willkommen bei FancyEngine OS').\n" +
            "3. Frage den Nutzer über `fancyengine_form` (oder 2 kurze `fancyengine_ask`-Schritte), wie sein Traum-Desktop aussehen soll: Design-Stil/Preset, welche Widgets an sein sollen, ob Custom-Task-Manager & Tastatur-/PC-RGB aktiviert werden sollen und welche Lieblings-Apps ins Dock gehören.\n" +
            "4. Richte anhand der Antworten ALLES direkt ein (Preset/Akzentfarbe, Widgets sauber anordnen, Dock-Apps, Wallpaper, RGB/FUN68-Tastatur, OS-Module, ggf. offene Fenster schön verteilen).\n" +
            "5. Mache einen finalen `fancyengine_screenshot`, überprüfe ob alles sauber aussieht (keine Überlappungen), korrigiere bei Bedarf und verabschiede dich mit einem Erfolgs-Popup `fancyengine_popup` (kind='success').";
    }

    static async Task<(int Code, string Stdout, string Stderr)> RunCliCaptureAsync(string exePath, string args, int timeoutMs)
    {
        return await Task.Run(() =>
        {
            try
            {
                bool isCmd = exePath.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase) || exePath.EndsWith(".bat", StringComparison.OrdinalIgnoreCase);
                var psi = new ProcessStartInfo(isCmd ? "cmd.exe" : exePath, isCmd ? $"/d /s /c \"\"{exePath}\" {args}\"" : args)
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    StandardOutputEncoding = Encoding.UTF8,
                    StandardErrorEncoding = Encoding.UTF8,
                };
                using var p = Process.Start(psi);
                if (p == null) return (-1, "", "Process start failed");
                var outTask = p.StandardOutput.ReadToEndAsync();
                var errTask = p.StandardError.ReadToEndAsync();
                if (!p.WaitForExit(timeoutMs))
                {
                    try { p.Kill(entireProcessTree: true); } catch { }
                    return (-2, "", "Timeout");
                }
                if (!Task.WhenAll(outTask, errTask).Wait(1000))
                    return (p.ExitCode, outTask.IsCompletedSuccessfully ? outTask.Result : "", errTask.IsCompletedSuccessfully ? errTask.Result : "");
                return (p.ExitCode, outTask.GetAwaiter().GetResult(), errTask.GetAwaiter().GetResult());
            }
            catch (Exception ex) { return (-1, "", ex.Message); }
        });
    }
}
