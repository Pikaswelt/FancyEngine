using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using SD = System.Drawing;
using WF = System.Windows.Forms;

namespace FancyEngine;

/// <summary>Snapshot eines angeschlossenen Windows-Bildschirms mit Pixel- und WPF-DIP-Koordinaten.</summary>
public sealed record MonitorInfo(
    string DeviceName,
    int Index,
    bool IsPrimary,
    SD.Rectangle Bounds,
    SD.Rectangle WorkingArea,
    Rect BoundsDip,
    Rect WorkAreaDip)
{
    public string ShortName => IsPrimary ? $"Bildschirm {Index} (Haupt)" : $"Bildschirm {Index}";
    public string ResolutionLabel => $"{Bounds.Width}×{Bounds.Height}";
}

/// <summary>
/// Multi-Monitor-Verwaltung: erkennt alle angeschlossenen Monitore, rechnet DPI/DIP-Koordinaten um
/// und zeigt auf Wunsch kurz Nummern-Overlays zur Identifizierung an.
/// </summary>
public static class MonitorHelper
{
    static readonly List<Window> IdentifyWindows = new();
    static DispatcherTimer? _identifyTimer;

    /// <summary>Liefert alle angeschlossenen Monitore: Hauptmonitor zuerst (= 1), danach von links nach rechts.</summary>
    public static MonitorInfo[] GetMonitors()
    {
        var screens = WF.Screen.AllScreens;
        if (screens.Length == 0)
        {
            var b = new SD.Rectangle(0, 0, 1920, 1080);
            var wa = new SD.Rectangle(0, 0, 1920, 1040);
            return [new MonitorInfo(@"\\.\DISPLAY1", 1, true, b, wa, ToDipRect(b), ToDipRect(wa))];
        }

        var ordered = screens
            .OrderByDescending(s => s.Primary)
            .ThenBy(s => s.Bounds.Left)
            .ThenBy(s => s.Bounds.Top)
            .ThenBy(s => s.DeviceName, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        var result = new MonitorInfo[ordered.Length];
        for (int i = 0; i < ordered.Length; i++)
        {
            var s = ordered[i];
            result[i] = new MonitorInfo(
                s.DeviceName,
                i + 1,
                s.Primary,
                s.Bounds,
                s.WorkingArea,
                ToDipRect(s.Bounds),
                ToDipRect(s.WorkingArea));
        }
        return result;
    }

    public static MonitorInfo PrimaryMonitor()
    {
        var all = GetMonitors();
        return all.FirstOrDefault(m => m.IsPrimary) ?? all[0];
    }

    public static MonitorInfo ResolveMonitor(string? monitorId)
    {
        var all = GetMonitors();
        if (!string.IsNullOrWhiteSpace(monitorId))
        {
            var hit = all.FirstOrDefault(m => string.Equals(m.DeviceName, monitorId, StringComparison.OrdinalIgnoreCase));
            if (hit != null) return hit;
        }
        return all.FirstOrDefault(m => m.IsPrimary) ?? all[0];
    }

    /// <summary>Vergleicht zwei Monitor-IDs (null/leer gilt als Hauptmonitor).</summary>
    public static bool SameMonitor(string? monitorIdA, string? monitorIdB)
    {
        var primary = PrimaryMonitor().DeviceName;
        var a = string.IsNullOrWhiteSpace(monitorIdA) ? primary : monitorIdA;
        var b = string.IsNullOrWhiteSpace(monitorIdB) ? primary : monitorIdB;
        return string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Gibt das umschließende Rechteck über alle angeschlossenen Monitore zurück (für Span-Modus).</summary>
    public static SD.Rectangle VirtualScreenBounds()
    {
        var all = GetMonitors();
        if (all.Length == 0) return Native.PrimaryScreenBounds();
        int left = all.Min(m => m.Bounds.Left);
        int top = all.Min(m => m.Bounds.Top);
        int right = all.Max(m => m.Bounds.Right);
        int bottom = all.Max(m => m.Bounds.Bottom);
        return new SD.Rectangle(left, top, Math.Max(1, right - left), Math.Max(1, bottom - top));
    }

    public static (double ScaleX, double ScaleY) GetPrimaryDpiScale()
    {
        var pb = Native.PrimaryScreenBounds();
        double sx = SystemParameters.PrimaryScreenWidth > 0 && pb.Width > 0
            ? pb.Width / SystemParameters.PrimaryScreenWidth
            : 1.0;
        double sy = SystemParameters.PrimaryScreenHeight > 0 && pb.Height > 0
            ? pb.Height / SystemParameters.PrimaryScreenHeight
            : 1.0;
        return (Math.Max(0.5, sx), Math.Max(0.5, sy));
    }

    public static Rect ToDipRect(SD.Rectangle px)
    {
        var (sx, sy) = GetPrimaryDpiScale();
        return new Rect(px.Left / sx, px.Top / sy, px.Width / sx, px.Height / sy);
    }

    public static Rect GetWorkAreaDip(string? monitorId) => ResolveMonitor(monitorId).WorkAreaDip;

    public static MonitorInfo GetMonitorAtDipPoint(double dipX, double dipY)
    {
        var (sx, sy) = GetPrimaryDpiScale();
        int px = (int)Math.Round(dipX * sx);
        int py = (int)Math.Round(dipY * sy);
        var all = GetMonitors();
        var hit = all.FirstOrDefault(m => m.Bounds.Contains(px, py));
        if (hit != null) return hit;

        // Nächsten Monitor anhand Mittelpunkt-Distanz wählen
        MonitorInfo best = all[0];
        double bestDist = double.MaxValue;
        foreach (var m in all)
        {
            double cx = m.Bounds.Left + m.Bounds.Width / 2.0;
            double cy = m.Bounds.Top + m.Bounds.Height / 2.0;
            double d = (px - cx) * (px - cx) + (py - cy) * (py - cy);
            if (d < bestDist) { bestDist = d; best = m; }
        }
        return best;
    }

    /// <summary>Blendet für 2,5 Sekunden die jeweilige Bildschirmnummer auf jedem angeschlossenen Monitor ein.</summary>
    public static void ShowIdentifyOverlays()
    {
        CloseIdentifyOverlays();
        var monitors = GetMonitors();
        var accent = Theme.Accent;
        var accentBrush = Theme.Frozen(new SolidColorBrush(accent));
        var bgBrush = Theme.Frozen(new SolidColorBrush(Color.FromArgb(0xDC, 0x10, 0x11, 0x18)));
        var subtle = Theme.Frozen(new SolidColorBrush(Color.FromRgb(0xB8, 0xBC, 0xCC)));

        foreach (var mon in monitors)
        {
            var card = new Border
            {
                CornerRadius = new CornerRadius(18),
                Background = bgBrush,
                BorderBrush = accentBrush,
                BorderThickness = new Thickness(2),
                Padding = new Thickness(28, 18, 28, 18),
                Child = new StackPanel
                {
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Children =
                    {
                        new TextBlock
                        {
                            Text = mon.Index.ToString(),
                            FontSize = 56,
                            FontWeight = FontWeights.Bold,
                            Foreground = Brushes.White,
                            HorizontalAlignment = HorizontalAlignment.Center
                        },
                        new TextBlock
                        {
                            Text = mon.IsPrimary ? $"Hauptmonitor · {mon.ResolutionLabel}" : mon.ResolutionLabel,
                            FontSize = 14,
                            Foreground = subtle,
                            HorizontalAlignment = HorizontalAlignment.Center,
                            Margin = new Thickness(0, 2, 0, 0)
                        }
                    }
                }
            };

            var w = new Window
            {
                WindowStyle = WindowStyle.None,
                AllowsTransparency = true,
                Background = Brushes.Transparent,
                ShowInTaskbar = false,
                Topmost = true,
                ResizeMode = ResizeMode.NoResize,
                SizeToContent = SizeToContent.WidthAndHeight,
                ShowActivated = false,
                IsHitTestVisible = false,
                Content = card
            };
            var wa = mon.WorkAreaDip;
            w.Loaded += (_, _) =>
            {
                w.Left = wa.Left + 36;
                w.Top = wa.Bottom - w.ActualHeight - 36;
            };
            w.Show();
            IdentifyWindows.Add(w);
        }

        _identifyTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2.6) };
        _identifyTimer.Tick += (_, _) => CloseIdentifyOverlays();
        _identifyTimer.Start();
    }

    public static void CloseIdentifyOverlays()
    {
        _identifyTimer?.Stop();
        _identifyTimer = null;
        foreach (var w in IdentifyWindows.ToList())
        {
            try { w.Close(); } catch { }
        }
        IdentifyWindows.Clear();
    }
}
