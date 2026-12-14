using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using Microsoft.Win32;

namespace FancyEngine;

public partial class SettingsWindow
{
    // =====================================================================
    //  KI & MCP-Server (Opt-in · /fancyengine für Claude & Antigravity)
    // =====================================================================
    FrameworkElement McpPage()
    {
        var p = Page("KI & MCP", "Aktiviere den lokalen FancyEngine MCP-Server, damit Claude Desktop, Claude Code, Antigravity CLI und Antigravity IDE über /fancyengine deinen Desktop sehen, einrichten, Apps verteilen, Popups zeigen und Hardware steuern können.");
        var s = Config.Current;

        var statusTxt = new TextBlock { FontSize = 12.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) };
        var easyStatusTxt = new TextBlock { FontSize = 12, Foreground = new SolidColorBrush(Color.FromRgb(0x9E, 0xEA, 0xFF)), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0), Visibility = Visibility.Collapsed };
        var actionFeedback = new TextBlock { FontSize = 12, Foreground = new SolidColorBrush(Color.FromRgb(0x8E, 0xF0, 0xAA)), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0), Visibility = Visibility.Collapsed };
        Button? stopAgentBtn = null;

        void SyncMcpStatus()
        {
            if (s.McpEnabled && FancyMcpServer.IsRunning)
            {
                string last = FancyMcpServer.LastToolCalled != null
                    ? $" · Letztes Tool: {FancyMcpServer.LastToolCalled} ({FancyMcpServer.TotalRequestsHandled} Anfragen)"
                    : $" · Bereit für KI-Agenten ({FancyMcpServer.ToolCount} Tools, Vision, Popups, Ressourcen & /fancyengine)";
                statusTxt.Text = $"✓ MCP-Server aktiv auf {FancyMcpServer.EndpointUrl} (nur lokal 127.0.0.1){last}";
                statusTxt.Foreground = new SolidColorBrush(Color.FromRgb(0x8E, 0xF0, 0xAA));
            }
            else if (s.McpEnabled && !string.IsNullOrWhiteSpace(FancyMcpServer.LastError))
            {
                statusTxt.Text = $"⚠ Fehler beim Starten des MCP-Servers: {FancyMcpServer.LastError}";
                statusTxt.Foreground = new SolidColorBrush(Color.FromRgb(0xFF, 0x8A, 0x80));
            }
            else
            {
                statusTxt.Text = "○ MCP-Server ist aus (Opt-in). Schalte ihn oben ein, damit KI-Clients zugreifen dürfen.";
                statusTxt.Foreground = Subtle;
            }

            if (!string.IsNullOrWhiteSpace(AiEasySetup.ActiveStatusText))
            {
                easyStatusTxt.Text = AiEasySetup.ActiveStatusText;
                easyStatusTxt.Visibility = Visibility.Visible;
            }
            else
            {
                easyStatusTxt.Visibility = Visibility.Collapsed;
            }
            if (stopAgentBtn != null)
                stopAgentBtn.Visibility = AiEasySetup.IsAgentRunning ? Visibility.Visible : Visibility.Collapsed;
        }

        stopAgentBtn = Btn("Agent stoppen", () => AiEasySetup.StopRunningAgent());
        stopAgentBtn.Visibility = AiEasySetup.IsAgentRunning ? Visibility.Visible : Visibility.Collapsed;

        SyncMcpStatus();
        FancyMcpServer.StateChanged += SyncMcpStatus;
        AiEasySetup.StateChanged += SyncMcpStatus;
        p.Unloaded += (_, _) =>
        {
            FancyMcpServer.StateChanged -= SyncMcpStatus;
            AiEasySetup.StateChanged -= SyncMcpStatus;
        };

        // ---- EASY KI-SETUP (1-Klick Headless-Introducing mit Install/Login/Model-Abruf) ----
        p.Children.Add(Section("Easy KI-Setup · 1-Klick Headless-Introducing"));
        var easyWrap = new WrapPanel { Margin = new Thickness(0, 8, 0, 4) };
        foreach (var spec in AiEasySetup.Clients)
        {
            bool installed = AiEasySetup.IsInstalled(spec);
            var localSpec = spec;
            var tile = new Border
            {
                Width = 212, Padding = new Thickness(12, 10, 12, 10), Margin = new Thickness(0, 0, 10, 10),
                CornerRadius = new CornerRadius(12), Cursor = Cursors.Hand,
                Background = installed
                    ? (Brush)Application.Current.Resources["AccentSoftBrush"]
                    : new SolidColorBrush(Color.FromArgb(0x14, 255, 255, 255)),
                BorderThickness = new Thickness(1),
                BorderBrush = installed
                    ? (Brush)Application.Current.Resources["AccentBrush"]
                    : new SolidColorBrush(Color.FromArgb(0x22, 255, 255, 255)),
                Child = new StackPanel
                {
                    Children =
                    {
                        new DockPanel
                        {
                            Children =
                            {
                                new TextBlock { Text = localSpec.ShortTag.ToUpperInvariant(), FontSize = 9.5, FontWeight = FontWeights.Bold, Foreground = Subtle },
                                new TextBlock
                                {
                                    Text = installed ? "✓ BEREIT" : "⬇ INSTALL",
                                    FontSize = 9.5, FontWeight = FontWeights.Bold, HorizontalAlignment = HorizontalAlignment.Right,
                                    Foreground = new SolidColorBrush(installed ? Color.FromRgb(0x8E, 0xF7, 0xAD) : Color.FromRgb(0xFF, 0xDB, 0x8A))
                                }
                            }
                        },
                        new TextBlock { Text = localSpec.Name, FontSize = 14, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White, Margin = new Thickness(0, 4, 0, 2) },
                        new TextBlock { Text = installed ? "Klicken → Modelle abrufen & Headless starten" : "Klicken → Installieren, Login & starten", FontSize = 11, Foreground = Subtle, TextWrapping = TextWrapping.Wrap }
                    }
                }
            };
            tile.MouseLeftButtonUp += async (_, _) =>
            {
                if (_easySetupBusy) return;
                _easySetupBusy = true;
                try
                {
                    await AiEasySetup.RunEasySetupWizardAsync(this, localSpec, () => Dispatcher.BeginInvoke(() => { if (IsLoaded) RefreshPage("mcp"); }));
                }
                catch (Exception ex)
                {
                    Config.Log(ex);
                }
                finally
                {
                    _easySetupBusy = false;
                }
            };
            easyWrap.Children.Add(tile);
        }

        var easyStack = new StackPanel { Children = { easyWrap, easyStatusTxt } };
        p.Children.Add(Card(
            Row("KI-Client anklicken → automatisches Setup & Introducing",
                "Prüft Installation (fragt ggf. nach Install), öffnet bei Bedarf Login im Terminal, trägt MCP & Skill ein, ruft Live-Modelle ab, lässt Modell & Reasoning wählen und startet das interaktive Popup-Introducing im Headless-Mode!",
                stopAgentBtn, "\uE945", easyStack)));

        // ---- MCP-Server Opt-in Master Switch ----
        p.Children.Add(Section("MCP-Server (Opt-in)"));
        var testPopupBtn = Btn("Test-Popup", () => McpPopups.ShowToast("FancyEngine MCP bereit", "Dein KI-Agent kann jetzt Popups, Rückfragen & Desktop-Steuerung nutzen.", "success", 5));
        var masterToggle = Toggle(s.McpEnabled, v => { s.McpEnabled = v; FancyMcpServer.Apply(); RefreshPage("mcp"); });

        p.Children.Add(Card(
            Row("MCP-Server aktivieren (lokal 127.0.0.1)",
                $"Standardmäßig aus – nach dem Einschalten stehen {FancyMcpServer.ToolCount} MCP-Tools, Screenshots, Glas-Popups, Fenster-Verteilung und /fancyengine bereit",
                Buttons(testPopupBtn, masterToggle), "\uE99A", statusTxt)));

        // ---- 1-Klick-Installation für alle 8 KI-Clients ----
        p.Children.Add(Section("1-Klick-Einrichtung: /fancyengine & Agent-Skill (8 Clients)"));

        var installAllBtn = Btn("Für alle 8 Clients installieren", () =>
        {
            if (!s.McpEnabled) { s.McpEnabled = true; Changed(); FancyMcpServer.Apply(); }
            var (_, msg) = McpClientInstaller.InstallForAllClients();
            actionFeedback.Text = msg;
            actionFeedback.Visibility = Visibility.Visible;
            RefreshPage("mcp");
        }, accent: true);

        var clients = McpClientInstaller.InspectAll();
        var clientCards = new StackPanel { Margin = new Thickness(0, 8, 0, 2) };
        foreach (var c in clients)
        {
            bool ready = c.McpRegistered && c.SkillAndCommandInstalled;
            var badge = new Border
            {
                CornerRadius = new CornerRadius(6), Padding = new Thickness(8, 3, 8, 3), Margin = new Thickness(0, 0, 8, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Background = new SolidColorBrush(ready
                    ? Color.FromArgb(0x38, 0x30, 0xD1, 0x58)
                    : (c.ClientDetected ? Color.FromArgb(0x30, 0x38, 0xC6, 0xF4) : Color.FromArgb(0x22, 255, 255, 255))),
                Child = new TextBlock
                {
                    Text = ready ? "✓ EINGERICHTET" : (c.ClientDetected ? "ERKANNT" : "OPTIONAL"),
                    FontSize = 10, FontWeight = FontWeights.Bold,
                    Foreground = new SolidColorBrush(ready
                        ? Color.FromRgb(0x8E, 0xF7, 0xAD)
                        : (c.ClientDetected ? Color.FromRgb(0x9E, 0xEA, 0xFF) : Color.FromRgb(0xBB, 0xBB, 0xCC)))
                }
            };

            string cid = c.Id;
            var installBtn = Btn(ready ? "Aktualisieren" : "Einrichten", () =>
            {
                if (!s.McpEnabled) { s.McpEnabled = true; Changed(); FancyMcpServer.Apply(); }
                var (_, msg) = McpClientInstaller.InstallForClient(cid);
                actionFeedback.Text = msg;
                actionFeedback.Visibility = Visibility.Visible;
                RefreshPage("mcp");
            }, accent: !ready && c.ClientDetected);
            installBtn.Padding = new Thickness(11, 5, 11, 5);

            var rightBtns = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            rightBtns.Children.Add(badge);
            rightBtns.Children.Add(installBtn);
            if (c.McpRegistered)
            {
                var remBtn = Btn("Entfernen", () =>
                {
                    McpClientInstaller.UninstallForClient(cid);
                    RefreshPage("mcp");
                });
                remBtn.Padding = new Thickness(10, 5, 10, 5);
                remBtn.Margin = new Thickness(6, 0, 0, 0);
                rightBtns.Children.Add(remBtn);
            }
            DockPanel.SetDock(rightBtns, Dock.Right);

            var dock = new DockPanel { LastChildFill = true };
            dock.Children.Add(rightBtns);
            dock.Children.Add(new StackPanel
            {
                Margin = new Thickness(0, 0, 10, 0),
                Children =
                {
                    new TextBlock { Text = $"{c.Name}  ·  {c.CommandNote}", FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White },
                    new TextBlock { Text = c.Description, FontSize = 11.5, Foreground = Subtle, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) }
                }
            });

            clientCards.Children.Add(new Border
            {
                CornerRadius = new CornerRadius(10), Padding = new Thickness(12, 9, 12, 9), Margin = new Thickness(0, 0, 0, 6),
                Background = new SolidColorBrush(Color.FromArgb(0x14, 255, 255, 255)),
                BorderBrush = new SolidColorBrush(ready ? Color.FromArgb(0x55, 0x30, 0xD1, 0x58) : Color.FromArgb(0x20, 255, 255, 255)),
                BorderThickness = new Thickness(1),
                Child = dock
            });
        }

        p.Children.Add(Card(
            Row("Claude, Antigravity, Codex, Gemini CLI, OpenCode & Cursor",
                "Installiert automatisch die MCP-Konfiguration (ohne andere Server zu überschreiben), den KI-Skill (SKILL.md) und den /fancyengine Befehl",
                installAllBtn, "\uE896", new StackPanel { Children = { actionFeedback, clientCards } })));

        // ---- Berechtigungen & Sicherheit ----
        p.Children.Add(Section("Berechtigungen für KI-Agenten"));
        p.Children.Add(Card(
            Row("Desktop & Fenster sehen (Screenshots)",
                "Erlaubt fancyengine_screenshot, damit die KI deinen Desktop, Widgets und Fenster selbst sehen & prüfen kann",
                Toggle(s.McpAllowScreenshots, v => s.McpAllowScreenshots = v), "\uE722"),
            Row("Apps starten & Fenster verteilen",
                "Erlaubt der KI, Apps zu öffnen und offene Fenster sauber im Splitscreen, Grid oder auf mehreren Monitoren zu verteilen",
                Toggle(s.McpAllowWindowControl, v => s.McpAllowWindowControl = v), "\uE737"),
            Row("Glas-Popups, Rückfragen & Formulare",
                "Erlaubt der KI, dezente Status-Popups sowie klickbare Rückfragen & Setup-Formulare direkt auf dem Desktop anzuzeigen",
                Toggle(s.McpAllowPopups, v => s.McpAllowPopups = v), "\uEA8F"),
            Row("Hardware, RGB, Audio & Prozesse steuern",
                "Erlaubt der KI, PC-RGB, FUN68-Tastatur-RGB (Per-Key & Live-Gaming), Lautstärke/Booster und Prozesse/Task-Manager zu steuern",
                Toggle(s.McpAllowSystemActions, v => s.McpAllowSystemActions = v), "\uE790"),
            Row("Lokaler MCP-Port (127.0.0.1)",
                "Standard 47391 – nur lokal auf diesem PC erreichbar",
                Input(s.McpPort.ToString(), txt => { if (int.TryParse(txt, out int port) && port is >= 1024 and <= 65000) { s.McpPort = port; FancyMcpServer.Apply(); } }, width: 96), "\uE968")));

        return p;
    }
}
