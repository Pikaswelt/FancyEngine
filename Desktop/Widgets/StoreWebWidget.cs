using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace FancyEngine;

/// <summary>
/// Host für aus dem Store installierte Community-Web-Widgets (HTML/CSS/JS) in einer sicheren WebView2-Sandbox.
/// </summary>
public sealed class StoreWebWidget : WidgetWindow
{
    static readonly string WebDataDir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "FancyEngine", "WebView2", "StoreWidgets");

    readonly InstalledStoreWidget _meta;
    readonly WebView2 _web = new() { DefaultBackgroundColor = System.Drawing.Color.FromArgb(0x14, 0x16, 0x20) };
    readonly Border _dragOverlay;
    readonly Border _frame;
    readonly string _virtualHost;
    readonly string _widgetDir;
    readonly byte _slotSeed;

    bool _ready;
    bool _initializing;
    bool _closed;

    public StoreWebWidget(InstalledStoreWidget meta) : base("store:" + meta.Id, allowsTransparency: false, interactive: meta.Interactive)
    {
        _meta = meta;
        _widgetDir = StoreManager.WidgetInstallDir(meta.Id);
        var hashBytes = SHA256.HashData(Encoding.UTF8.GetBytes(meta.Id));
        _slotSeed = hashBytes[0];
        var hash = Convert.ToHexString(hashBytes).ToLowerInvariant()[..12];
        _virtualHost = $"store-{hash}.fancyengine.local";

        Width = Math.Clamp(meta.Width, 120, 1200);
        Height = Math.Clamp(meta.Height, 80, 1200);

        // Transparentes Overlay nur im Anordnen-Modus, damit man WebView2-Widgets problemlos ziehen kann
        _dragOverlay = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(0x28, 0x38, 0xC6, 0xF4)),
            Visibility = Visibility.Collapsed,
            Child = new TextBlock
            {
                Text = $"{meta.Name} (Ziehen zum Verschieben)",
                Foreground = Brushes.White,
                FontSize = 11.5,
                FontWeight = FontWeights.SemiBold,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            }
        };

        var root = new Grid();
        root.Children.Add(_web);
        root.Children.Add(_dragOverlay);

        _frame = new Border
        {
            CornerRadius = new CornerRadius(14),
            BorderThickness = new Thickness(1),
            BorderBrush = Theme.Frozen(new SolidColorBrush(Color.FromArgb(0x24, 255, 255, 255))),
            Background = Theme.Frozen(new SolidColorBrush(Color.FromRgb(0x14, 0x16, 0x20))),
            Child = root
        };
        SetBody(_frame);

        Loaded += (_, _) => _ = EnsureInitAsync();
        Closed += (_, _) =>
        {
            _closed = true;
            try { _web.Dispose(); } catch { }
        };
    }

    public override void ApplyConfig()
    {
        OnScaleChanged(Math.Clamp(Cfg.Scale, 0.5, 2.5));
        base.ApplyConfig();
        if (_ready) _ = InjectThemeAsync();
    }

    protected override void OnScaleChanged(double scale)
    {
        var sc = Math.Clamp(scale, 0.5, 2.5);
        Width = Math.Clamp(_meta.Width * sc, 100, 1400);
        Height = Math.Clamp(_meta.Height * sc, 70, 1400);
    }

    public override void UpdateEditVisual()
    {
        base.UpdateEditVisual();
        bool edit = App.Current.EditMode;
        _dragOverlay.Visibility = edit ? Visibility.Visible : Visibility.Collapsed;
        // WebView2 liegt als eigenes Win32-Kindfenster über WPF-Overlays -> im Anordnen-Modus kurz ausblenden
        _web.Visibility = edit ? Visibility.Collapsed : Visibility.Visible;
    }

    protected override Point DefaultPosition(Rect wa, Size s)
    {
        int slot = _slotSeed % 4;
        return new(wa.Right - Width - 36, wa.Top + 140 + slot * 46);
    }

    async Task EnsureInitAsync()
    {
        if (_ready || _initializing || _closed) return;
        _initializing = true;
        try
        {
            Directory.CreateDirectory(WebDataDir);
            var env = await CoreWebView2Environment.CreateAsync(null, WebDataDir);
            if (_closed) return;
            await _web.EnsureCoreWebView2Async(env);
            if (_closed || _web.CoreWebView2 == null) return;

            var core = _web.CoreWebView2;
            core.Settings.AreDevToolsEnabled = false;
            core.Settings.AreDefaultContextMenusEnabled = false;
            core.Settings.IsStatusBarEnabled = false;
            core.Settings.AreDefaultScriptDialogsEnabled = false;

            core.SetVirtualHostNameToFolderMapping(_virtualHost, _widgetDir, CoreWebView2HostResourceAccessKind.DenyCors);

            core.NavigationStarting += (_, e) =>
            {
                if (Uri.TryCreate(e.Uri, UriKind.Absolute, out var uri) &&
                    uri.Host.Equals(_virtualHost, StringComparison.OrdinalIgnoreCase))
                    return;
                e.Cancel = true;
                if (StoreCatalogRules.IsAllowedHttpsUrl(e.Uri))
                {
                    try { Process.Start(new ProcessStartInfo(e.Uri) { UseShellExecute = true }); } catch { }
                }
            };

            core.NewWindowRequested += (_, e) =>
            {
                e.Handled = true;
                if (StoreCatalogRules.IsAllowedHttpsUrl(e.Uri))
                {
                    try { Process.Start(new ProcessStartInfo(e.Uri) { UseShellExecute = true }); } catch { }
                }
            };

            core.NavigationCompleted += (_, _) => _ = InjectThemeAsync();

            var entry = string.IsNullOrWhiteSpace(_meta.Entry) ? "index.html" : _meta.Entry.Replace('\\', '/').TrimStart('/');
            if (!StoreCatalogRules.IsSafeRelativePath(entry)) entry = "index.html";
            _ready = true;
            core.Navigate($"https://{_virtualHost}/{entry}");
        }
        catch (Exception ex)
        {
            Config.Log(ex);
        }
        finally
        {
            _initializing = false;
        }
    }

    async Task InjectThemeAsync()
    {
        if (_closed || !_ready || _web.CoreWebView2 == null) return;
        try
        {
            var s = Config.Current;
            var accent = string.IsNullOrWhiteSpace(s.Accent) ? "#38C6F4" : s.Accent;
            var font = string.IsNullOrWhiteSpace(s.Font) ? "Segoe UI" : s.Font;
            string textCss = TryResolveTextColor(out var tc)
                ? $"rgba({tc.R},{tc.G},{tc.B},{(tc.A / 255.0).ToString("0.###", CultureInfo.InvariantCulture)})"
                : "#F4F5FA";

            string bgCss;
            if (TryResolveBackgroundColor(out var bg, out bool explicitAlpha))
            {
                byte a = ResolveBackgroundAlpha(bg, explicitAlpha);
                bgCss = $"rgba({bg.R},{bg.G},{bg.B},{(a / 255.0).ToString("0.###", CultureInfo.InvariantCulture)})";
            }
            else
            {
                bgCss = $"rgba(20,22,32,{Math.Clamp(s.WidgetBackgroundOpacity, 0, 1).ToString("0.###", CultureInfo.InvariantCulture)})";
            }

            var payload = JsonSerializer.Serialize(new
            {
                accent,
                font,
                text = textCss,
                bg = bgCss,
                bgOpacity = Math.Clamp(s.WidgetBackgroundOpacity, 0, 1).ToString("0.###", CultureInfo.InvariantCulture)
            });

            var js = $$"""
                (function(t){
                  const r = document.documentElement.style;
                  r.setProperty('--fe-accent', t.accent);
                  r.setProperty('--fe-font', t.font);
                  r.setProperty('--fe-text', t.text);
                  r.setProperty('--fe-bg', t.bg);
                  r.setProperty('--fe-bg-opacity', t.bgOpacity);
                  window.fancyWidget = t;
                })({{payload}});
                """;
            await _web.CoreWebView2.ExecuteScriptAsync(js);
        }
        catch { }
    }
}
