using System;
using System.Globalization;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace FancyEngine;

/// <summary>Gemeinsames Aussehen der Info-Karten (wie das Musik-Widget).</summary>
internal static class InfoCard
{
    public static readonly Brush Dim = Theme.Frozen(new SolidColorBrush(Color.FromArgb(0xA0, 0xFF, 0xFF, 0xFF)));
    public static readonly Brush Faint = Theme.Frozen(new SolidColorBrush(Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF)));

    /// <summary>Glas: leicht violett getönt, heller Lichtrand oben links, weicher Schatten.</summary>
    public static readonly Brush GlassFill = Theme.Frozen(new LinearGradientBrush(
        new GradientStopCollection
        {
            new(Color.FromArgb(0xCC, 0x28, 0x20, 0x3A), 0),
            new(Color.FromArgb(0xC0, 0x15, 0x12, 0x21), 0.52),
            new(Color.FromArgb(0xD2, 0x0C, 0x0A, 0x14), 1),
        }, new Point(0, 0), new Point(1, 1)));

    public static readonly Brush GlassEdge = Theme.Frozen(new LinearGradientBrush(
        new GradientStopCollection
        {
            new(Color.FromArgb(0x78, 0xFF, 0xFF, 0xFF), 0),
            new(Color.FromArgb(0x22, 0xFF, 0xFF, 0xFF), 0.45),
            new(Color.FromArgb(0x10, 0xFF, 0xFF, 0xFF), 1),
        }, new Point(0, 0), new Point(1, 1)));

    public static readonly System.Windows.Media.Effects.DropShadowEffect CardShadow = MakeShadow(20, 4, 0.36);

    public static System.Windows.Media.Effects.DropShadowEffect MakeShadow(double blur, double depth, double opacity)
    {
        var s = new System.Windows.Media.Effects.DropShadowEffect
        {
            BlurRadius = blur, ShadowDepth = depth, Direction = 270, Opacity = opacity,
            RenderingBias = System.Windows.Media.Effects.RenderingBias.Quality
        };
        s.Freeze();
        return s;
    }

    public static Border Make(UIElement child) => Glass(child, new Thickness(18, 15, 18, 15));

    public static Border Glass(UIElement child, Thickness padding, double radius = 20)
    {
        var b = new Border
        {
            // Genug Außenabstand für weichen Gaussian-Blur (BlurRadius 20 + Depth 4), damit nie eine Kante sichtbar wird
            Margin = new Thickness(32, 26, 32, 36), Padding = padding, CornerRadius = new CornerRadius(radius),
            BorderThickness = new Thickness(1),
            Effect = CardShadow,
            Child = child
        };
        b.SetResourceReference(Border.BackgroundProperty, "CardGlassBrush");
        b.SetResourceReference(Border.BorderBrushProperty, "CardEdgeBrush");
        return b;
    }

    public static TextBlock Caption() => new() { FontSize = 9.5, FontWeight = FontWeights.Bold, Foreground = Dim };
}

// ======================================================================
//  Wetter (Open-Meteo, ohne Konto/Schlüssel)
// ======================================================================
public sealed class WeatherWidget : WidgetWindow
{
    static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(12) };

    readonly Border _card;
    readonly TextBlock _place = InfoCard.Caption();
    readonly TextBlock _glyph = new() { FontSize = 34, Foreground = Brushes.White, FontFamily = new FontFamily("Segoe UI Symbol"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
    readonly TextBlock _temp = new() { FontSize = 40, FontWeight = FontWeights.Light, Foreground = Brushes.White, VerticalAlignment = VerticalAlignment.Center };
    readonly TextBlock _desc = new() { FontSize = 13, Foreground = Brushes.White };
    readonly TextBlock _range = new() { FontSize = 12, Foreground = InfoCard.Dim, Margin = new Thickness(0, 1, 0, 0) };
    readonly StackPanel _days = new() { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) };
    readonly DispatcherTimer _refresh = new() { Interval = TimeSpan.FromMinutes(30) };
    string _loadedFor = "";
    DateTime _lastLoad;

    public WeatherWidget() : base("weather")
    {
        var head = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 0), Children = { _glyph, _temp } };
        var body = new StackPanel { MinWidth = 220, Children = { _place, head, _desc, _range, _days } };
        _card = InfoCard.Make(body);
        SetBody(_card);
        _refresh.Tick += (_, _) => _ = Load();
        DesktopLayer.CoveredChanged += OnCovered;
        Closed += (_, _) => { _refresh.Stop(); DesktopLayer.CoveredChanged -= OnCovered; };
        Loaded += (_, _) => Dispatcher.BeginInvoke(async () => await Load(), DispatcherPriority.ApplicationIdle);
        _place.Text = "WETTER";
        _desc.Text = "Ort in den Einstellungen festlegen";
    }

    // Wenn der Desktop lange verdeckt war: beim Zurückkehren aktualisieren, statt im Hintergrund abzufragen
    void OnCovered(bool covered)
    {
        if (covered) _refresh.Stop();
        else
        {
            if (DateTime.Now - _lastLoad > _refresh.Interval) _ = Load();
            _refresh.Start();
        }
    }

    public override void ApplyConfig()
    {
        var f = Txt.Font;
        _place.FontFamily = _temp.FontFamily = _desc.FontFamily = _range.FontFamily = f;
        var primary = TextBrush(Brushes.White);
        var dim = TextBrush(InfoCard.Dim, 0xA8);
        _glyph.Foreground = _temp.Foreground = _desc.Foreground = primary;
        _place.Foreground = _range.Foreground = dim;
        foreach (var sp in _days.Children)
        {
            if (sp is StackPanel dayCol && dayCol.Children.Count >= 3)
            {
                if (dayCol.Children[0] is TextBlock t0) { t0.FontFamily = f; t0.Foreground = dim; }
                if (dayCol.Children[1] is TextBlock t1) t1.Foreground = primary;
                if (dayCol.Children[2] is TextBlock t2) { t2.FontFamily = f; t2.Foreground = dim; }
            }
        }
        ApplyCardBackground(_card, hasDefaultGlass: true);
        var s = Config.Current;
        if (IsLoaded && $"{s.WeatherLat},{s.WeatherLon}" != _loadedFor) _ = Load();
        base.ApplyConfig();
    }

    async Task Load()
    {
        var s = Config.Current;
        if (s.WeatherLat is not double lat || s.WeatherLon is not double lon) return;
        _loadedFor = $"{lat},{lon}";
        _refresh.Start();
        try
        {
            string url = string.Format(CultureInfo.InvariantCulture,
                "https://api.open-meteo.com/v1/forecast?latitude={0:0.###}&longitude={1:0.###}" +
                "&current=temperature_2m,weather_code,is_day&daily=weather_code,temperature_2m_max,temperature_2m_min" +
                "&timezone=auto&forecast_days=4", lat, lon);
            using var doc = JsonDocument.Parse(await Http.GetStringAsync(url));
            var cur = doc.RootElement.GetProperty("current");
            var daily = doc.RootElement.GetProperty("daily");
            int code = cur.GetProperty("weather_code").GetInt32();
            bool day = cur.GetProperty("is_day").GetInt32() == 1;

            _place.Text = Txt.Spaced((s.WeatherPlace.Length > 0 ? s.WeatherPlace : s.WeatherCity).ToUpper());
            _temp.Text = $"{Math.Round(cur.GetProperty("temperature_2m").GetDouble()):0}°";
            var (glyph, text) = Describe(code, day);
            _glyph.Text = glyph;
            _desc.Text = text;
            _range.Text = $"H {Math.Round(daily.GetProperty("temperature_2m_max")[0].GetDouble()):0}°  ·  T {Math.Round(daily.GetProperty("temperature_2m_min")[0].GetDouble()):0}°";

            _days.Children.Clear();
            var dates = daily.GetProperty("time");
            var primaryFg = TextBrush(Brushes.White);
            var dimFg = TextBrush(InfoCard.Dim, 0xA8);
            for (int i = 1; i < dates.GetArrayLength() && i <= 3; i++)
            {
                var date = DateTime.Parse(dates[i].GetString()!, CultureInfo.InvariantCulture);
                var (g, _) = Describe(daily.GetProperty("weather_code")[i].GetInt32(), true);
                _days.Children.Add(new StackPanel
                {
                    Margin = new Thickness(0, 0, i < 3 ? 22 : 0, 0),
                    Children =
                    {
                        new TextBlock { Text = date.ToString("ddd", CultureInfo.CurrentCulture).TrimEnd('.').ToUpper(), FontSize = 9.5, FontWeight = FontWeights.Bold, Foreground = dimFg, FontFamily = Txt.Font },
                        new TextBlock { Text = g, FontSize = 16, Foreground = primaryFg, FontFamily = new FontFamily("Segoe UI Symbol"), Margin = new Thickness(0, 2, 0, 0) },
                        new TextBlock { Text = $"{Math.Round(daily.GetProperty("temperature_2m_max")[i].GetDouble()):0}° / {Math.Round(daily.GetProperty("temperature_2m_min")[i].GetDouble()):0}°", FontSize = 11, Foreground = dimFg, FontFamily = Txt.Font },
                    }
                });
            }
            _lastLoad = DateTime.Now;
        }
        catch (Exception ex)
        {
            Config.Log(ex);
            if (_lastLoad == default) _desc.Text = "Keine Verbindung";
        }
    }

    /// <summary>WMO-Wettercodes → Symbol + Text.</summary>
    static (string, string) Describe(int code, bool day) => code switch
    {
        0 => (day ? "☀" : "☾", "Klar"),
        1 => (day ? "🌤" : "☾", "Überwiegend klar"),
        2 => ("⛅", "Teilweise bewölkt"),
        3 => ("☁", "Bewölkt"),
        45 or 48 => ("🌫", "Nebel"),
        >= 51 and <= 57 => ("☂", "Nieselregen"),
        >= 61 and <= 67 => ("☂", "Regen"),
        >= 71 and <= 77 => ("❄", "Schnee"),
        >= 80 and <= 82 => ("☂", "Regenschauer"),
        85 or 86 => ("❄", "Schneeschauer"),
        >= 95 => ("⚡", "Gewitter"),
        _ => ("☁", "—"),
    };

    /// <summary>Ort suchen (für die Einstellungen). Gibt (Name, Breite, Länge) zurück.</summary>
    public static async Task<(string Name, double Lat, double Lon)?> Geocode(string city)
    {
        try
        {
            var url = "https://geocoding-api.open-meteo.com/v1/search?count=1&language=de&name=" + Uri.EscapeDataString(city.Trim());
            using var doc = JsonDocument.Parse(await Http.GetStringAsync(url));
            if (!doc.RootElement.TryGetProperty("results", out var r) || r.GetArrayLength() == 0) return null;
            var e = r[0];
            return (e.GetProperty("name").GetString() ?? city, e.GetProperty("latitude").GetDouble(), e.GetProperty("longitude").GetDouble());
        }
        catch (Exception ex) { Config.Log(ex); return null; }
    }

    protected override Point DefaultPosition(Rect wa, Size s) => new(wa.Right - s.Width - 24, wa.Top + 310);
}

// ======================================================================
//  System: CPU, Arbeitsspeicher, Akku
// ======================================================================
public sealed class SystemWidget : WidgetWindow
{
    readonly Border _card;
    readonly DispatcherTimer _timer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(2) };
    readonly (TextBlock Label, TextBlock Value, Border Track, Border Fill, FrameworkElement Row) _cpu, _ram, _bat;
    long _idle, _total;
    const double BarWidth = 180;

    public SystemWidget() : base("system")
    {
        _cpu = Meter("CPU");
        _ram = Meter("RAM");
        _bat = Meter("AKKU");
        _card = InfoCard.Make(new StackPanel { Children = { _cpu.Row, _ram.Row, _bat.Row } });
        SetBody(_card);
        _timer.Tick += (_, _) => Tick();
        DesktopLayer.CoveredChanged += OnCovered;
        Closed += (_, _) => { _timer.Stop(); DesktopLayer.CoveredChanged -= OnCovered; };
        Loaded += (_, _) => { Tick(); if (!DesktopLayer.Covered) _timer.Start(); };
    }

    // Nichts messen, solange man es nicht sieht
    void OnCovered(bool covered)
    {
        if (covered) _timer.Stop();
        else { Tick(); _timer.Start(); }
    }

    (TextBlock, TextBlock, Border, Border, FrameworkElement) Meter(string name)
    {
        var label = InfoCard.Caption();
        label.Text = Txt.Spaced(name);
        var value = new TextBlock { FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Right };
        System.Windows.Documents.Typography.SetNumeralAlignment(value, FontNumeralAlignment.Tabular);
        var track = new Border { Height = 5, CornerRadius = new CornerRadius(2.5), Background = InfoCard.Faint };
        var fill = new Border { Height = 5, CornerRadius = new CornerRadius(2.5), HorizontalAlignment = HorizontalAlignment.Left, Width = 0 };
        fill.SetResourceReference(Border.BackgroundProperty, "AccentBarBrush");
        var top = new Grid { Children = { label, value } };
        var bar = new Grid { Margin = new Thickness(0, 7, 0, 0), Children = { track, fill } };
        var row = new StackPanel { Width = BarWidth, Margin = new Thickness(0, 4, 0, 6), Children = { top, bar } };
        return (label, value, track, fill, row);
    }

    public override void ApplyConfig()
    {
        var primary = TextBrush(Brushes.White);
        var dim = TextBrush(InfoCard.Dim, 0xA8);
        var trackBrush = TextBrush(InfoCard.Faint, 0x36);
        foreach (var m in new[] { _cpu, _ram, _bat })
        {
            m.Value.FontFamily = Txt.Font;
            m.Value.Foreground = primary;
            m.Label.FontFamily = Txt.Font;
            m.Label.Foreground = dim;
            m.Track.Background = trackBrush;
        }
        ApplyCardBackground(_card, hasDefaultGlass: true);
        base.ApplyConfig();
    }

    void Tick()
    {
        // CPU: Anteil der nicht untätigen Zeit seit dem letzten Tick
        if (GetSystemTimes(out var idle, out var kernel, out var user))
        {
            long i = idle, t = kernel + user; // Kernelzeit enthält die Leerlaufzeit
            long di = i - _idle, dt = t - _total;
            if (_total != 0 && dt > 0) Set(_cpu, Math.Clamp(1 - (double)di / dt, 0, 1), null);
            _idle = i; _total = t;
        }

        var mem = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
        if (GlobalMemoryStatusEx(ref mem) && mem.ullTotalPhys > 0)
        {
            double used = (mem.ullTotalPhys - mem.ullAvailPhys) / 1073741824.0, total = mem.ullTotalPhys / 1073741824.0;
            Set(_ram, Math.Clamp(used / total, 0, 1), $"{used:0.0} / {total:0} GB");
        }

        var p = System.Windows.Forms.SystemInformation.PowerStatus;
        bool hasBattery = p.BatteryChargeStatus != System.Windows.Forms.BatteryChargeStatus.NoSystemBattery && p.BatteryLifePercent >= 0f && p.BatteryLifePercent <= 1f;
        _bat.Row.Visibility = hasBattery ? Visibility.Visible : Visibility.Collapsed;
        if (hasBattery)
        {
            float pct = Math.Clamp(p.BatteryLifePercent, 0f, 1f);
            bool charging = p.PowerLineStatus == System.Windows.Forms.PowerLineStatus.Online;
            Set(_bat, pct, $"{pct * 100:0} %{(charging ? "  ⚡" : "")}");
        }
    }

    static void Set((TextBlock Label, TextBlock Value, Border Track, Border Fill, FrameworkElement Row) m, double v, string? text)
    {
        m.Value.Text = text ?? $"{v * 100:0} %";
        m.Fill.Width = BarWidth * v;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct MEMORYSTATUSEX
    {
        public uint dwLength, dwMemoryLoad;
        public ulong ullTotalPhys, ullAvailPhys, ullTotalPageFile, ullAvailPageFile, ullTotalVirtual, ullAvailVirtual, ullAvailExtendedVirtual;
    }

    [DllImport("kernel32.dll")] static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX m);
    [DllImport("kernel32.dll")] static extern bool GetSystemTimes(out long idle, out long kernel, out long user);

    protected override Point DefaultPosition(Rect wa, Size s) => new(wa.Right - s.Width - 24, wa.Top + 535);
}
