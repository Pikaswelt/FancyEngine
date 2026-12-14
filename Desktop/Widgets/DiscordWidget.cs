using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace FancyEngine;

/// <summary>
/// Interaktives Discord-Desktop-Widget direkt auf dem Homescreen:
/// Schneller Zugriff auf Voice-Calls, DMs und Server-Kanäle über Edge WebView2 mit dauerhaftem Login,
/// automatischen Mikrofon-/Kamera-Rechten, Schnell-Call-Favoriten, Kompakt-Modus &amp; Immer-im-Vordergrund-Pin.
/// </summary>
public sealed class DiscordWidget : WidgetWindow
{
    static readonly string DiscordDataDir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "FancyEngine", "WebView2", "Discord");

    static readonly Color Blurple = Color.FromRgb(0x58, 0x65, 0xF2);
    static readonly Brush BlurpleBrush = Theme.Frozen(new SolidColorBrush(Blurple));
    static readonly Brush BarBg = Theme.Frozen(new SolidColorBrush(Color.FromRgb(0x14, 0x16, 0x22)));
    static readonly Brush PillBg = Theme.Frozen(new SolidColorBrush(Color.FromArgb(0x22, 0xFF, 0xFF, 0xFF)));
    static readonly Brush VoicePillBg = Theme.Frozen(new SolidColorBrush(Color.FromArgb(0x36, 0x30, 0xD1, 0x58)));
    static readonly Brush SubtleBrush = Theme.Frozen(new SolidColorBrush(Color.FromArgb(0xA8, 0xFF, 0xFF, 0xFF)));

    const string CompactCss = """
        /* Kompakter Widget-Modus: Fokus auf Nachrichten & Calls, schlanke Seitenleisten */
        nav[aria-label*="Server"], nav[aria-label*="Servers"] { width: 52px !important; min-width: 52px !important; }
        div[class*="sidebar_"] { width: 178px !important; min-width: 150px !important; }
        div[class*="membersWrap_"], aside[class*="profilePanel_"] { display: none !important; }
        section[class*="title_"] { min-height: 40px !important; }
        """;

    readonly WebView2 _web = new() { DefaultBackgroundColor = System.Drawing.Color.FromArgb(0x1E, 0x1F, 0x22) };
    readonly System.Windows.Shapes.Ellipse _statusDot = new() { Width = 7, Height = 7, Fill = BlurpleBrush, Margin = new Thickness(0, 0, 7, 0), VerticalAlignment = VerticalAlignment.Center };
    readonly TextBlock _statusLabel = new() { Text = "Discord", FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White, VerticalAlignment = VerticalAlignment.Center };
    readonly Button _dmBtn;
    readonly Button _pinCurBtn;
    readonly Button _compactBtn;
    readonly Button _pinTopBtn;
    readonly Button _openAppBtn;
    readonly Button _reloadBtn;
    readonly Border _headerBar;
    readonly WrapPanel _quickBar = new() { Margin = new Thickness(8, 4, 8, 5) };
    readonly Border _quickBarHost;
    readonly Border _outerFrame;
    readonly Border _fallbackOverlay;
    readonly TextBlock _fallbackTitle = new() { Text = "Discord wird geladen …", FontSize = 15, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center };
    readonly TextBlock _fallbackSub = new() { Text = "Einen Moment – dein Login bleibt dauerhaft gespeichert.", FontSize = 12, Foreground = SubtleBrush, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, Margin = new Thickness(20, 6, 20, 14) };
    readonly StackPanel _fallbackActions = new() { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Visibility = Visibility.Collapsed };

    bool _ready;
    bool _initializing;
    bool _closed;
    bool _isTopmost;
    string _currentUrl = "https://discord.com/channels/@me";

    static bool IsDiscordUrl(string? url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return false;
        if (!uri.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)) return false;
        var host = uri.Host;
        return host.Equals("discord.com", StringComparison.OrdinalIgnoreCase)
            || host.EndsWith(".discord.com", StringComparison.OrdinalIgnoreCase)
            || host.Equals("discordapp.com", StringComparison.OrdinalIgnoreCase)
            || host.EndsWith(".discordapp.com", StringComparison.OrdinalIgnoreCase);
    }

    static bool IsDiscordChannelsUrl(string? url) =>
        IsDiscordUrl(url) && Uri.TryCreate(url, UriKind.Absolute, out var uri) &&
        uri.AbsolutePath.StartsWith("/channels/", StringComparison.OrdinalIgnoreCase);

    public override bool IsPinnedTopmost => _isTopmost;

    public DiscordWidget() : base("discord", allowsTransparency: false, interactive: true)
    {
        var s = Config.Current;
        Width = Math.Clamp(s.DiscordWidth, 320, 1000);
        Height = Math.Clamp(s.DiscordHeight, 340, 1000);

        // ---- Header-Leiste ----
        _dmBtn = HeaderPill("💬 DMs", "Direktnachrichten & Freunde öffnen", () => Navigate("https://discord.com/channels/@me"));
        _pinCurBtn = HeaderPill("+ Pin", "Aktuellen Call / Kanal als Schnell-Button anheften", PinCurrentChannel);
        _compactBtn = HeaderPill("Kompakt", "Kompakt- / Vollansicht umschalten", ToggleCompactMode);
        _pinTopBtn = HeaderIcon("\uE718", "Immer im Vordergrund an/aus (praktisch bei Calls)", ToggleTopmost);
        _openAppBtn = HeaderIcon("\uE8A7", "Aktuellen Kanal in der Discord-Desktop-App öffnen", OpenInNativeDiscord);
        _reloadBtn = HeaderIcon("\uE72C", "Discord neu laden (falls etwas hängt)", ReloadDiscord);

        var leftHeader = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { _statusDot, _statusLabel, _dmBtn, _pinCurBtn }
        };
        var rightHeader = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { _compactBtn, _pinTopBtn, _openAppBtn, _reloadBtn }
        };

        var headerGrid = new Grid { Children = { leftHeader, rightHeader } };
        _headerBar = new Border
        {
            Background = BarBg,
            Padding = new Thickness(10, 6, 6, 6),
            BorderBrush = Theme.Frozen(new SolidColorBrush(Color.FromArgb(0x1C, 255, 255, 255))),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Child = headerGrid
        };

        // ---- Favoriten- / Schnell-Call-Leiste ----
        _quickBarHost = new Border
        {
            Background = Theme.Frozen(new SolidColorBrush(Color.FromRgb(0x11, 0x13, 0x1D))),
            BorderBrush = Theme.Frozen(new SolidColorBrush(Color.FromArgb(0x16, 255, 255, 255))),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Visibility = Visibility.Collapsed,
            Child = _quickBar
        };

        // ---- Lade- & Fehler-Overlay ----
        var retryBtn = new Button { Content = "Neu laden", Style = (Style)Application.Current.FindResource("AccentButton"), Padding = new Thickness(14, 7, 14, 7), Margin = new Thickness(0, 0, 8, 0) };
        retryBtn.Click += (_, _) => { _ready = false; _ = EnsureInitAsync(); };
        var appBtn = new Button { Content = "Discord-App öffnen", Style = (Style)Application.Current.FindResource("FlatButton"), Padding = new Thickness(14, 7, 14, 7) };
        appBtn.Click += (_, _) => OpenInNativeDiscord();
        _fallbackActions.Children.Add(retryBtn);
        _fallbackActions.Children.Add(appBtn);

        _fallbackOverlay = new Border
        {
            Background = Theme.Frozen(new SolidColorBrush(Color.FromRgb(0x18, 0x1A, 0x24))),
            Child = new StackPanel
            {
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center,
                Children = { _fallbackTitle, _fallbackSub, _fallbackActions }
            }
        };

        var webHost = new Grid { Children = { _web, _fallbackOverlay } };

        var layout = new Grid();
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        layout.Children.Add(_headerBar);
        Grid.SetRow(_quickBarHost, 1);
        layout.Children.Add(_quickBarHost);
        Grid.SetRow(webHost, 2);
        layout.Children.Add(webHost);

        _outerFrame = new Border
        {
            BorderThickness = new Thickness(1),
            Child = layout
        };
        _outerFrame.SetResourceReference(Border.BorderBrushProperty, "CardEdgeBrush");
        SetBody(_outerFrame);

        Loaded += (_, _) => _ = EnsureInitAsync();
        Closed += (_, _) =>
        {
            _closed = true;
            try { _web.Dispose(); } catch { }
        };
    }

    static Button HeaderPill(string text, string tip, Action onClick)
    {
        var b = new Button
        {
            Content = text,
            ToolTip = tip,
            Foreground = Brushes.White,
            Background = PillBg,
            FontSize = 11,
            FontWeight = FontWeights.Medium,
            Padding = new Thickness(8, 3, 8, 3),
            Margin = new Thickness(6, 0, 0, 0),
            Cursor = Cursors.Hand,
            Focusable = false,
            BorderThickness = new Thickness(0)
        };
        b.Click += (_, e) => { e.Handled = true; if (!App.Current.EditMode) onClick(); };
        return b;
    }

    static Button HeaderIcon(string glyph, string tip, Action onClick)
    {
        var b = new Button
        {
            Content = glyph,
            ToolTip = tip,
            Style = (Style)Application.Current.FindResource("IconButton"),
            Width = 28,
            Height = 26,
            FontSize = 12,
            Margin = new Thickness(2, 0, 0, 0)
        };
        b.Click += (_, e) => { e.Handled = true; if (!App.Current.EditMode) onClick(); };
        return b;
    }

    async Task EnsureInitAsync()
    {
        if (_ready || _initializing || _closed) return;
        _initializing = true;
        ShowLoading("Discord wird verbunden …", "Login, Calls & Nachrichten werden geladen …", showActions: false);

        try
        {
            Directory.CreateDirectory(DiscordDataDir);
            // Wichtig für stabile Discord-Voice-Calls: kein Background-Throttling, Autoplay erlaubt, WebRTC aktiv!
            var opts = new CoreWebView2EnvironmentOptions(
                "--autoplay-policy=no-user-gesture-required " +
                "--disable-background-timer-throttling " +
                "--disable-renderer-backgrounding " +
                "--disable-backgrounding-occluded-windows " +
                "--disable-features=CalculateNativeWinOcclusion");
            var env = await CoreWebView2Environment.CreateAsync(null, DiscordDataDir, opts);
            if (_closed) return;
            await _web.EnsureCoreWebView2Async(env);
            if (_closed) return;

            var core = _web.CoreWebView2;
            core.Settings.AreDefaultContextMenusEnabled = true;
            core.Settings.AreDevToolsEnabled = false;
            core.Settings.IsStatusBarEnabled = false;
            core.Settings.IsBuiltInErrorPageEnabled = false;
            core.Settings.UserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36";

            // Mikrofon, Kamera, Benachrichtigungen & Zwischenablage für Discord-Calls automatisch erlauben!
            core.PermissionRequested += (_, e) =>
            {
                if (IsDiscordUrl(e.Uri))
                {
                    if (e.PermissionKind is CoreWebView2PermissionKind.Microphone
                        or CoreWebView2PermissionKind.Camera
                        or CoreWebView2PermissionKind.Notifications
                        or CoreWebView2PermissionKind.ClipboardRead
                        or CoreWebView2PermissionKind.Autoplay)
                    {
                        e.State = CoreWebView2PermissionState.Allow;
                    }
                }
            };

            // Externe Links im Standardbrowser öffnen statt Discord-Widget zu verlassen
            core.NewWindowRequested += (_, e) =>
            {
                e.Handled = true;
                if (!string.IsNullOrWhiteSpace(e.Uri) &&
                    (e.Uri.StartsWith("https://", StringComparison.OrdinalIgnoreCase) || e.Uri.StartsWith("http://", StringComparison.OrdinalIgnoreCase)))
                {
                    if (IsDiscordChannelsUrl(e.Uri))
                        core.Navigate(e.Uri);
                    else
                        Launch.Start(e.Uri);
                }
            };

            core.SourceChanged += (_, _) =>
            {
                var u = core.Source;
                if (IsDiscordUrl(u))
                    _currentUrl = u;
            };

            core.NavigationCompleted += async (_, e) =>
            {
                if (_closed) return;
                if (!e.IsSuccess && e.WebErrorStatus != CoreWebView2WebErrorStatus.OperationCanceled)
                {
                    _statusDot.Fill = new SolidColorBrush(Color.FromRgb(0xFF, 0x6B, 0x6B));
                    ShowLoading("Discord konnte gerade nicht geladen werden",
                        $"Verbindungsproblem ({e.WebErrorStatus}). Klicke auf „Neu laden“ oder öffne die Discord-App.", showActions: true);
                    return;
                }
                _fallbackOverlay.Visibility = Visibility.Collapsed;
                _statusDot.Fill = new SolidColorBrush(Color.FromRgb(0x30, 0xD1, 0x58));
                await ApplyCompactCssAsync();
            };

            // Automatische Selbstheilung, falls der Chromium-Prozess unerwartet abstürzt
            core.ProcessFailed += (_, _) =>
            {
                if (App.Exiting || _closed) return;
                Dispatcher.BeginInvoke(() =>
                {
                    if (_closed) return;
                    _statusDot.Fill = new SolidColorBrush(Color.FromRgb(0xFF, 0xB0, 0x20));
                    ShowLoading("Discord wird neu verbunden …", "Prozess wird automatisch wiederhergestellt.", showActions: true);
                    try { core.Reload(); } catch { }
                });
            };

            _ready = true;
            var startUrl = string.IsNullOrWhiteSpace(Config.Current.DiscordStartUrl)
                ? "https://discord.com/channels/@me"
                : Config.Current.DiscordStartUrl.Trim();
            if (!IsDiscordUrl(startUrl))
                startUrl = "https://discord.com/channels/@me";
            _currentUrl = startUrl;
            core.Navigate(startUrl);
        }
        catch (WebView2RuntimeNotFoundException)
        {
            _statusDot.Fill = new SolidColorBrush(Color.FromRgb(0xFF, 0x6B, 0x6B));
            ShowLoading("Microsoft Edge WebView2 fehlt",
                "Für das eingebettete Discord-Widget wird die kostenlose Microsoft Edge WebView2 Runtime benötigt.", showActions: true);
        }
        catch (Exception ex)
        {
            Config.Log(ex);
            _statusDot.Fill = new SolidColorBrush(Color.FromRgb(0xFF, 0x6B, 0x6B));
            ShowLoading("Discord-Widget Fehler", ex.Message, showActions: true);
        }
        finally
        {
            _initializing = false;
        }
    }

    void ShowLoading(string title, string sub, bool showActions)
    {
        _fallbackTitle.Text = title;
        _fallbackSub.Text = sub;
        _fallbackActions.Visibility = showActions ? Visibility.Visible : Visibility.Collapsed;
        _fallbackOverlay.Visibility = Visibility.Visible;
    }

    void Navigate(string url)
    {
        if (string.IsNullOrWhiteSpace(url)) return;
        _currentUrl = url;
        if (_ready && _web.CoreWebView2 != null)
            _web.CoreWebView2.Navigate(url);
        else
            _ = EnsureInitAsync();
    }

    void ReloadDiscord()
    {
        if (_ready && _web.CoreWebView2 != null)
        {
            _fallbackOverlay.Visibility = Visibility.Collapsed;
            _web.CoreWebView2.Reload();
        }
        else
        {
            _ready = false;
            _ = EnsureInitAsync();
        }
    }

    void ToggleCompactMode()
    {
        Config.Current.DiscordCompactMode = !Config.Current.DiscordCompactMode;
        try { Config.Save(); } catch { }
        UpdateHeaderVisuals();
        _ = ApplyCompactCssAsync();
    }

    void ToggleTopmost()
    {
        Config.Current.DiscordAlwaysOnTop = !Config.Current.DiscordAlwaysOnTop;
        try { Config.Save(); } catch { }
        ApplyTopmostState();
        UpdateHeaderVisuals();
    }

    void ApplyTopmostState()
    {
        _isTopmost = Config.Current.DiscordAlwaysOnTop;
        Topmost = _isTopmost;
        if (_isTopmost)
        {
            Native.SetWindowPos(Native.Handle(this), Native.HWND_TOPMOST, 0, 0, 0, 0,
                Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
        }
        else
        {
            Native.SetWindowPos(Native.Handle(this), new IntPtr(-2) /* HWND_NOTOPMOST */, 0, 0, 0, 0,
                Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
            DesktopLayer.Restack();
        }
    }

    async Task ApplyCompactCssAsync()
    {
        if (!_ready || _web.CoreWebView2 == null) return;
        try
        {
            bool compact = Config.Current.DiscordCompactMode;
            string cssJson = System.Text.Json.JsonSerializer.Serialize(CompactCss);
            string js = $$"""
                (() => {
                  let st = document.getElementById('fe-discord-compact');
                  if ({{(compact ? "true" : "false")}}) {
                    if (!st) {
                      st = document.createElement('style');
                      st.id = 'fe-discord-compact';
                      document.head.appendChild(st);
                    }
                    st.textContent = {{cssJson}};
                  } else if (st) {
                    st.remove();
                  }
                })();
                """;
            await _web.CoreWebView2.ExecuteScriptAsync(js);
        }
        catch { }
    }

    async void PinCurrentChannel()
    {
        var url = _currentUrl;
        if (!IsDiscordChannelsUrl(url))
            return;

        string title = "Discord Kanal";
        bool isVoice = false;
        try
        {
            if (_ready && _web.CoreWebView2 != null)
            {
                var docTitle = _web.CoreWebView2.DocumentTitle ?? "";
                if (!string.IsNullOrWhiteSpace(docTitle))
                {
                    title = docTitle.Replace("Discord | ", "", StringComparison.OrdinalIgnoreCase)
                                    .Replace(" - Discord", "", StringComparison.OrdinalIgnoreCase)
                                    .Trim();
                    if (title.Length > 22) title = title[..22].Trim();
                }
                // Prüfen ob gerade ein Sprachkanal verbunden/sichtbar ist
                var jsRes = await _web.CoreWebView2.ExecuteScriptAsync("document.querySelector('[aria-label*=\"Disconnect\"],[aria-label*=\"Trennen\"]') ? '1' : '0'");
                isVoice = jsRes.Contains('1');
            }
        }
        catch { }

        var list = Config.Current.DiscordQuickLinks;
        if (!list.Any(q => string.Equals(q.Url, url, StringComparison.OrdinalIgnoreCase)))
        {
            list.Add(new DiscordQuickLink { Name = string.IsNullOrWhiteSpace(title) ? "Kanal" : title, Url = url, IsVoice = isVoice });
            try { Config.Save(); } catch { }
            RebuildQuickBar();
        }
    }

    void OpenInNativeDiscord()
    {
        try
        {
            var deep = _currentUrl.StartsWith("https://discord.com/", StringComparison.OrdinalIgnoreCase)
                ? "discord://discord.com/" + _currentUrl["https://discord.com/".Length..]
                : "discord://-/channels/@me";
            Native.AllowSetForegroundWindow(Native.ASFW_ANY);
            Process.Start(new ProcessStartInfo(deep) { UseShellExecute = true })?.Dispose();
            Launch.TryFocusRunningApp("Discord");
        }
        catch
        {
            Launch.Start(_currentUrl);
        }
    }

    void RebuildQuickBar()
    {
        _quickBar.Children.Clear();
        var links = Config.Current.DiscordQuickLinks;
        if (links == null || links.Count == 0)
        {
            _quickBarHost.Visibility = Visibility.Collapsed;
            return;
        }
        _quickBarHost.Visibility = Visibility.Visible;
        var chipFg = TextBrush(Brushes.White);
        foreach (var q in links.ToList())
        {
            var prefix = q.IsVoice ? "🎙️ " : "💬 ";
            var chip = new Button
            {
                Content = prefix + q.Name,
                ToolTip = $"{q.Url}\nLinksklick = öffnen · Rechtsklick = entfernen",
                Foreground = chipFg,
                Background = q.IsVoice ? VoicePillBg : PillBg,
                FontSize = 11,
                Padding = new Thickness(8, 3, 8, 3),
                Margin = new Thickness(0, 0, 5, 4),
                Cursor = Cursors.Hand,
                Focusable = false,
                BorderThickness = new Thickness(0)
            };
            var captured = q;
            chip.Click += (_, e) => { e.Handled = true; if (!App.Current.EditMode) Navigate(captured.Url); };
            var del = new MenuItem { Header = "Schnell-Button entfernen" };
            del.Click += (_, _) =>
            {
                Config.Current.DiscordQuickLinks.Remove(captured);
                try { Config.Save(); } catch { }
                RebuildQuickBar();
            };
            chip.ContextMenu = new ContextMenu { Items = { del } };
            _quickBar.Children.Add(chip);
        }
    }

    static readonly Brush DefaultQuickBarBg = Theme.Frozen(new SolidColorBrush(Color.FromRgb(0x11, 0x13, 0x1D)));
    static readonly Brush DefaultFallbackBg = Theme.Frozen(new SolidColorBrush(Color.FromRgb(0x18, 0x1A, 0x24)));
    static readonly Brush DefaultWindowBg = Theme.Frozen(new SolidColorBrush(Color.FromRgb(0x12, 0x13, 0x1C)));

    void UpdateHeaderVisuals()
    {
        var primary = TextBrush(Brushes.White);
        var subtle = TextBrush(SubtleBrush, 0xA8);
        _statusLabel.Foreground = primary;
        _fallbackTitle.Foreground = primary;
        _fallbackSub.Foreground = subtle;
        _dmBtn.Foreground = primary;
        _pinCurBtn.Foreground = primary;
        _compactBtn.Foreground = primary;
        _openAppBtn.Foreground = primary;
        _reloadBtn.Foreground = primary;
        _compactBtn.Background = Config.Current.DiscordCompactMode
            ? (Brush)Application.Current.Resources["AccentSoftBrush"]
            : PillBg;
        _pinTopBtn.Foreground = _isTopmost
            ? (Brush)Application.Current.Resources["AccentBrush"]
            : primary;

        if (TryResolveBackgroundColor(out var bg, out bool explicitAlpha) && ResolveBackgroundAlpha(bg, explicitAlpha) > 0)
        {
            var barColor = Color.FromRgb(bg.R, bg.G, bg.B);
            var barBrush = Theme.Frozen(new SolidColorBrush(barColor));
            byte qR = (byte)Math.Max(0, bg.R - 8), qG = (byte)Math.Max(0, bg.G - 8), qB = (byte)Math.Max(0, bg.B - 8);
            _headerBar.Background = barBrush;
            _quickBarHost.Background = Theme.Frozen(new SolidColorBrush(Color.FromRgb(qR, qG, qB)));
            _fallbackOverlay.Background = barBrush;
            Background = barBrush;
            _outerFrame.BorderBrush = MakeBackgroundBorderBrush(barColor, 255);
        }
        else
        {
            _headerBar.Background = BarBg;
            _quickBarHost.Background = DefaultQuickBarBg;
            _fallbackOverlay.Background = DefaultFallbackBg;
            Background = DefaultWindowBg;
            _outerFrame.SetResourceReference(Border.BorderBrushProperty, "CardEdgeBrush");
        }
    }

    protected override void OnScaleChanged(double scale)
    {
        var s = Config.Current;
        Width = Math.Clamp(s.DiscordWidth * scale, 300, 1200);
        Height = Math.Clamp(s.DiscordHeight * scale, 320, 1100);
    }

    public override void ApplyConfig()
    {
        var s = Config.Current;
        double sc = Math.Clamp(Cfg.Scale, 0.5, 2.0);
        Width = Math.Clamp(s.DiscordWidth * sc, 300, 1200);
        Height = Math.Clamp(s.DiscordHeight * sc, 320, 1100);
        ApplyTopmostState();
        UpdateHeaderVisuals();
        RebuildQuickBar();
        if (_ready) _ = ApplyCompactCssAsync();
        base.ApplyConfig();
    }

    protected override Point DefaultPosition(Rect wa, Size s) =>
        new(wa.Left + 24, wa.Top + Math.Max(66, (wa.Height - s.Height) / 2));
}
