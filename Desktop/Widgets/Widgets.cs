using System;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using System.Windows.Threading;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;
using NAudio.Wave;

namespace FancyEngine;

// ======================================================================
//  Label oben links  ("KANSO / SAKURA NIGHT")
// ======================================================================
public sealed class LabelWidget : WidgetWindow
{
    static readonly Brush DefaultText = Theme.Frozen(new SolidColorBrush(Color.FromArgb(0xD8, 0xF0, 0xF0, 0xF8)));
    readonly Border _pill;
    readonly TextBlock _text = new()
    {
        FontFamily = new FontFamily("Cascadia Mono, Consolas"),
        FontSize = 10.5,
        FontWeight = FontWeights.SemiBold,
        Foreground = DefaultText,
        VerticalAlignment = VerticalAlignment.Center
    };

    public LabelWidget() : base("label")
    {
        var dot = new Ellipse { Width = 6, Height = 6, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
        dot.SetResourceReference(Shape.FillProperty, "AccentBrush");
        _pill = new Border
        {
            Margin = new Thickness(20, 16, 20, 22),
            Padding = new Thickness(12, 6, 13, 6),
            CornerRadius = new CornerRadius(12),
            BorderThickness = new Thickness(1),
            Effect = InfoCard.MakeShadow(14, 3, 0.34),
            Child = new StackPanel { Orientation = Orientation.Horizontal, Children = { dot, _text } }
        };
        _pill.SetResourceReference(Border.BackgroundProperty, "CardGlassBrush");
        _pill.SetResourceReference(Border.BorderBrushProperty, "CardEdgeBrush");
        SetBody(_pill);
    }

    public override void ApplyConfig()
    {
        _text.Text = Txt.Spaced(Config.Current.LabelText.ToUpperInvariant());
        _text.Foreground = TextBrush(DefaultText, 0xEB);
        ApplyCardBackground(_pill, hasDefaultGlass: true);
        base.ApplyConfig();
    }

    protected override Point DefaultPosition(Rect wa, Size s) => new(wa.Left + 16, wa.Top + 12);
}

// ======================================================================
//  Uhr oben rechts
// ======================================================================
public sealed class ClockWidget : WidgetWindow
{
    static readonly Brush DefaultDay = Theme.Frozen(new SolidColorBrush(Color.FromArgb(0xE8, 0xEA, 0xEA, 0xF4)));
    static readonly Brush DefaultDate = Theme.Frozen(new SolidColorBrush(Color.FromArgb(0xB8, 0xD8, 0xDA, 0xE6)));
    readonly Border _card;
    readonly TextBlock _day = new() { FontSize = 14, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Right,
        Foreground = DefaultDay };
    readonly TextBlock _time = new() { FontSize = 76, FontWeight = FontWeights.Light, HorizontalAlignment = HorizontalAlignment.Right,
        Foreground = Brushes.White, Margin = new Thickness(0, -10, -4, -10) };
    readonly TextBlock _date = new() { FontSize = 11, FontWeight = FontWeights.Bold, HorizontalAlignment = HorizontalAlignment.Right,
        Foreground = DefaultDate, Margin = new Thickness(0, 2, 0, 0) };
    readonly Border _accentRule = new() { Width = 38, Height = 2.5, CornerRadius = new CornerRadius(1.25), HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 6, 1, 5) };
    readonly DispatcherTimer _timer = new();

    public ClockWidget() : base("clock")
    {
        System.Windows.Documents.Typography.SetNumeralAlignment(_time, FontNumeralAlignment.Tabular);
        _accentRule.SetResourceReference(Border.BackgroundProperty, "AccentBarBrush");
        var panel = new StackPanel { Children = { _day, _time, _accentRule, _date } };
        _card = new Border
        {
            Margin = new Thickness(20, 14, 20, 20),
            Padding = new Thickness(6, 4, 6, 6),
            CornerRadius = new CornerRadius(18),
            Child = panel,
            Effect = InfoCard.MakeShadow(16, 3, 0.45)
        };
        SetBody(_card);
        _timer.Tick += (_, _) => Tick();
        Closed += (_, _) => _timer.Stop();
    }

    public override void ApplyConfig()
    {
        var f = Txt.Font;
        bool alpine = Config.Current.ActivePreset == HomescreenPresets.Alpine;
        _time.HorizontalAlignment = _day.HorizontalAlignment = _date.HorizontalAlignment = _accentRule.HorizontalAlignment =
            alpine ? HorizontalAlignment.Left : HorizontalAlignment.Right;
        _time.FontSize = alpine ? 70 : 76;
        _day.FontFamily = _time.FontFamily = _date.FontFamily = f;
        _time.Foreground = TextBrush(Brushes.White);
        _day.Foreground = TextBrush(DefaultDay, 0xE8);
        _date.Foreground = TextBrush(DefaultDate, 0xB8);
        bool hasBg = ApplyCardBackground(_card, hasDefaultGlass: false);
        _card.BorderThickness = new Thickness(hasBg ? 1 : 0);
        _card.Padding = hasBg ? new Thickness(20, 12, 20, 14) : new Thickness(6, 4, 6, 6);
        _card.Effect = hasBg ? InfoCard.CardShadow : InfoCard.MakeShadow(16, 3, 0.45);
        Tick();
        base.ApplyConfig();
    }

    void Tick()
    {
        var s = Config.Current;
        var now = DateTime.Now;
        _day.Text = Txt.Spaced(now.ToString("dddd").ToUpper(), "  ");
        var fmt = (s.Clock24h ? "HH:mm" : "h:mm") + (s.ClockShowSeconds ? ":ss" : "");
        _time.Text = now.ToString(fmt, CultureInfo.CurrentCulture);
        _date.Text = Txt.Spaced(now.ToString("d. MMMM yyyy").ToUpper());
        // Nur aufwachen, wenn sich die Anzeige wirklich ändert
        _timer.Interval = s.ClockShowSeconds
            ? TimeSpan.FromMilliseconds(1000 - now.Millisecond + 10)
            : TimeSpan.FromSeconds(60 - now.Second) - TimeSpan.FromMilliseconds(now.Millisecond) + TimeSpan.FromMilliseconds(30);
        _timer.Start();
    }

    protected override Point DefaultPosition(Rect wa, Size s) => Config.Current.ActivePreset == HomescreenPresets.Alpine
        ? new(wa.Left + Math.Clamp(wa.Width * 0.036, 16, 86), wa.Top + Math.Clamp(wa.Height * 0.052, 12, 72))
        : new(wa.Right - s.Width - 28, wa.Top + 18);
}

// ======================================================================
//  Kalender
// ======================================================================
public sealed class CalendarWidget : WidgetWindow
{
    static readonly Brush DefaultDim = Theme.Frozen(new SolidColorBrush(Color.FromArgb(0x88, 0xFF, 0xFF, 0xFF)));
    static readonly Brush DefaultWeekend = Theme.Frozen(new SolidColorBrush(Color.FromArgb(0xB8, 0xFF, 0xFF, 0xFF)));
    readonly Border _card;
    readonly Grid _grid = new();
    readonly TextBlock _header = new() { FontSize = 11, FontWeight = FontWeights.Bold, Foreground = Brushes.White, Margin = new Thickness(2, 0, 0, 10) };
    readonly DispatcherTimer _midnight = new();

    public CalendarWidget() : base("calendar")
    {
        for (int i = 0; i < 7; i++) _grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(22) });
        _card = InfoCard.Glass(new StackPanel { Children = { _header, _grid } }, new Thickness(15, 13, 15, 13), radius: 18);
        SetBody(_card);
        _midnight.Tick += (_, _) => Build();
        Closed += (_, _) => _midnight.Stop();
    }

    public override void ApplyConfig()
    {
        ApplyCardBackground(_card, hasDefaultGlass: true);
        Build();
        base.ApplyConfig();
    }

    void Build()
    {
        var today = DateTime.Today;
        var font = Txt.Font;
        var primary = TextBrush(Brushes.White);
        var dim = TextBrush(DefaultDim, 0x88);
        var weekend = TextBrush(DefaultWeekend, 0xB8);
        Brush todayFg = Brushes.White;
        if (TryResolveTextColor(out var tc))
        {
            todayFg = ContrastRatio(tc, Theme.Accent) >= 2.6
                ? primary
                : (IsLightColor(Theme.Accent) ? Theme.Frozen(new SolidColorBrush(Color.FromRgb(0x12, 0x12, 0x1A))) : Brushes.White);
        }

        _header.FontFamily = font;
        _header.Foreground = primary;
        _header.Text = Txt.Spaced(today.ToString("MMMM yyyy").ToUpper());
        _grid.Children.Clear();
        _grid.RowDefinitions.Clear();

        var first = new DateTime(today.Year, today.Month, 1);
        int offset = ((int)first.DayOfWeek + 6) % 7; // Montag = 0
        int days = DateTime.DaysInMonth(today.Year, today.Month);
        int rows = 1 + (offset + days + 6) / 7;
        for (int r = 0; r < rows; r++) _grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(r == 0 ? 19 : 20) });

        string[] heads = ["M", "D", "M", "D", "F", "S", "S"];
        for (int c = 0; c < 7; c++) Add(Cell(heads[c], 7.8, dim, font, FontWeights.Bold), 0, c);

        for (int d = 1; d <= days; d++)
        {
            int idx = offset + d - 1, row = 1 + idx / 7, col = idx % 7;
            if (d == today.Day)
            {
                var g = new Grid();
                var pill = new Ellipse { Width = 19, Height = 19 };
                pill.SetResourceReference(Shape.FillProperty, "AccentBrush");
                g.Children.Add(pill);
                g.Children.Add(Cell(d.ToString(), 8.8, todayFg, font, FontWeights.Bold));
                Add(g, row, col);
            }
            else Add(Cell(d.ToString(), 8.8, col >= 5 ? weekend : primary, font, FontWeights.Medium), row, col);
        }

        _midnight.Interval = today.AddDays(1) - DateTime.Now + TimeSpan.FromSeconds(1);
        _midnight.Start();
    }

    static TextBlock Cell(string t, double size, Brush fg, FontFamily f, FontWeight w) => new()
    {
        Text = t, FontSize = size, Foreground = fg, FontFamily = f, FontWeight = w,
        HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
    };

    void Add(UIElement e, int row, int col)
    {
        Grid.SetRow(e, row);
        Grid.SetColumn(e, col);
        _grid.Children.Add(e);
    }

    protected override Point DefaultPosition(Rect wa, Size s) => new(wa.Left + 20, wa.Top + wa.Height * 0.63);
}

// ======================================================================
//  Audio-Wellenform
// ======================================================================
public sealed class VisualizerWidget : WidgetWindow
{
    readonly Border _card;
    readonly WaveView _wave = new();
    readonly DispatcherTimer _watch = new() { Interval = TimeSpan.FromMilliseconds(250) };
    bool _rendering;
    TimeSpan _lastFrame;

    public VisualizerWidget() : base("visualizer")
    {
        _card = new Border { Padding = new Thickness(4), CornerRadius = new CornerRadius(16), Child = _wave };
        SetBody(_card);
        _watch.Tick += (_, _) => UpdateRendering();
        Loaded += (_, _) =>
        {
            AudioMonitor.Instance.Start();
            _watch.Start();
        };
        DesktopLayer.CoveredChanged += OnCovered;
        Closed += (_, _) =>
        {
            DesktopLayer.CoveredChanged -= OnCovered;
            _watch.Stop();
            SetRendering(false);
            AudioMonitor.Instance.Stop();
        };
    }

    public override void ApplyConfig()
    {
        var s = Config.Current;
        _wave.Width = Math.Clamp(s.VisualizerWidth, 120, 1200);
        _wave.Height = 46;
        var waveColor = TryResolveTextColor(out var tc) ? tc : Theme.Accent;
        _wave.Configure(Math.Clamp(s.VisualizerPoints, 24, 300), s.VisualizerSensitivity, waveColor, s.VisualizerStyle);
        bool hasBg = ApplyCardBackground(_card, hasDefaultGlass: false);
        _card.BorderThickness = new Thickness(hasBg ? 1 : 0);
        _card.Padding = hasBg ? new Thickness(14, 10, 14, 10) : new Thickness(4);
        _card.Margin = hasBg ? new Thickness(20, 14, 20, 20) : new Thickness(0);
        _card.Effect = hasBg ? InfoCard.CardShadow : null;
        base.ApplyConfig();
    }

    // Spart Strom: keine Audio-Aufnahme und kein Watch-Timer, solange ein Fenster den eigenen Monitor verdeckt
    void OnCovered(bool _)
    {
        bool covered = DesktopLayer.IsMonitorCovered(TargetMonitorId);
        if (covered) { _watch.Stop(); AudioMonitor.Instance.Stop(); SetRendering(false); }
        else { AudioMonitor.Instance.Start(); _watch.Start(); UpdateRendering(); }
    }

    void UpdateRendering() => SetRendering((!DesktopLayer.IsMonitorCovered(TargetMonitorId) || Preview.Active) &&
        (Config.Current.VisualizerIdleMotion || AudioMonitor.Instance.IsActive || !_wave.Settled));

    void SetRendering(bool on)
    {
        if (on == _rendering) return;
        _rendering = on;
        if (on) AnimationEngine.Frame += OnFrame;
        else AnimationEngine.Frame -= OnFrame;
    }

    void OnFrame(object? sender, EventArgs e)
    {
        var t = ((RenderingEventArgs)e).RenderingTime;
        bool active = AudioMonitor.Instance.IsActive;
        // mit Musik ~60 FPS, Ruhe-Animation ~30 FPS (spart Leistung)
        if (t - _lastFrame < TimeSpan.FromMilliseconds(active ? 15 : 32)) return;
        double dt = Math.Min(0.1, (t - _lastFrame).TotalSeconds);
        _lastFrame = t;
        bool idleMotion = Config.Current.VisualizerIdleMotion;
        _wave.Update(AudioMonitor.Instance, dt, idleMotion);
        if (!active && !idleMotion && _wave.Settled) SetRendering(false);
    }

    protected override Point DefaultPosition(Rect wa, Size s) =>
        new(wa.Left + (wa.Width - s.Width) / 2, wa.Top + wa.Height * 0.79);
}

/// <summary>
/// Zeichnet die Audio-Welle mit Leuchten. Zwei Stile: "flow" (weiche, ineinanderlaufende Wellen) und
/// "zigzag" (Zacken). Die Höhe folgt dem Frequenzspektrum – Bass in der Mitte, Höhen nach außen.
/// Kann auch synthetisch angetrieben werden (Boot-Animation).
/// </summary>
public sealed class WaveView : FrameworkElement
{
    const int FftBits = 11, FftSize = 1 << FftBits, Bands = 28;

    double[] _amp = [];
    double[] _base = [];
    double[] _target = [];
    readonly double[] _bands = new double[Bands];
    readonly float[] _samples = new float[FftSize];
    readonly NAudio.Dsp.Complex[] _fft = new NAudio.Dsp.Complex[FftSize];
    static readonly float[] Window = MakeWindow();
    static readonly (double F0, double F1, double Weight)[] BandTable = MakeBandTable();
    double[] _envBuf = [];
    double _sensitivity = 1;
    Pen _core = new(), _glow = new(), _halo = new(), _soft = new(), _faint = new();

    static (double, double, double)[] MakeBandTable()
    {
        const double lo = 35, hi = 14000;
        var t = new (double, double, double)[Bands];
        for (int b = 0; b < Bands; b++)
        {
            double f0 = lo * Math.Pow(hi / lo, (double)b / Bands);
            double f1 = lo * Math.Pow(hi / lo, (double)(b + 1) / Bands);
            double w = Math.Pow(Math.Sqrt(f0 * f1) / 120, 0.42);
            t[b] = (f0, f1, w);
        }
        return t;
    }

    public bool Settled { get; private set; } = true;

    /// <summary>Höhe der Welle in Ruhe (0 = flache Linie). Die Boot-Animation nutzt 0.</summary>
    public double IdleLevel { get; set; } = 0.55;

    /// <summary>"flow" oder "zigzag"</summary>
    public string WaveStyle { get; set; } = "zigzag";

    public WaveView() => Configure(110, 1, Color.FromRgb(0x38, 0xC6, 0xF4));

    static float[] MakeWindow()
    {
        var w = new float[FftSize];
        for (int i = 0; i < FftSize; i++) w[i] = (float)(0.5 - 0.5 * Math.Cos(2 * Math.PI * i / (FftSize - 1))); // Hann
        return w;
    }

    public void Configure(int points, double sensitivity, Color accent, string? style = null)
    {
        if (_amp.Length != points)
        {
            _amp = new double[points];
            _base = new double[points];
            _target = new double[points];
            var rnd = new Random(7);
            for (int i = 0; i < points; i++) _base[i] = 0.18 + rnd.NextDouble() * 0.5; // ruhige Grundwelle
        }
        if (style != null) WaveStyle = style;
        _sensitivity = sensitivity;
        _core = Pen(MakeBrush(accent, 1.0), 1.4);
        _glow = Pen(MakeBrush(accent, 0.35), 4);
        _halo = Pen(MakeBrush(accent, 0.10), 10);
        _soft = Pen(MakeBrush(accent, 0.55), 1.1);
        _faint = Pen(MakeBrush(accent, 0.28), 1.0);
        InvalidateVisual();
    }

    static Pen Pen(Brush b, double w)
    {
        var p = new Pen(b, w) { LineJoin = PenLineJoin.Round, StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        p.Freeze();
        return p;
    }

    static Brush MakeBrush(Color a, double alpha)
    {
        Color C(Color c, double k) => Color.FromArgb((byte)(255 * alpha * k), c.R, c.G, c.B);
        var white = Color.FromRgb(0xF0, 0xFA, 0xFF);
        var b = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 0) };
        b.GradientStops.Add(new GradientStop(C(a, 0), 0));
        b.GradientStops.Add(new GradientStop(C(a, 0.7), 0.18));
        b.GradientStops.Add(new GradientStop(C(white, 1), 0.5));
        b.GradientStops.Add(new GradientStop(C(a, 0.7), 0.82));
        b.GradientStops.Add(new GradientStop(C(a, 0), 1));
        b.Freeze();
        return b;
    }

    double _gain = 0.05;   // automatische Lautstärke-Anpassung (gleitender Spitzenwert)
    double _phase;         // läuft immer weiter -> Wellen fließen
    double _idleBlend = 1; // 1 = Ruhe-Animation voll sichtbar, 0 = nur Musik
    double _level;         // geglättete Gesamtlautstärke (0..1)

    /// <summary>
    /// Echte Audiodaten: Spektrum in 28 Bändern (logarithmisch), automatisch verstärkt, damit auch leise
    /// Musik deutlich ausschlägt. Schnell rauf, sanft runter. Ohne Ton läuft eine ruhige Welle weiter.
    /// </summary>
    public void Update(AudioMonitor m, double dt, bool idleMotion)
    {
        bool active = m.IsActive;
        int pts = _amp.Length;
        _idleBlend = Math.Clamp(_idleBlend + (active ? -dt * 2.5 : dt * 1.2), 0, 1);

        if (active) Spectrum(m);
        else Array.Clear(_bands);

        // Bänder auf Punkte verteilen: Mitte = Bass, außen = Höhen (symmetrisch)
        for (int i = 0; i < pts; i++)
        {
            double t = pts == 1 ? 0 : (double)i / (pts - 1);
            double b = Math.Abs(t - 0.5) * 2 * (Bands - 1);
            int b0 = (int)b, b1 = Math.Min(Bands - 1, b0 + 1);
            double f = b - b0;
            _target[i] = _bands[b0] * (1 - f) + _bands[b1] * f;
        }

        bool settled = true;
        double sum = 0;
        double attack = Math.Min(1, dt * 22), release = Math.Min(1, dt * (WaveStyle == "flow" ? 4.5 : 7));
        for (int i = 0; i < pts; i++)
        {
            // leicht mit den Nachbarn glätten -> keine einzelnen Ausreißer
            double tg = (_target[Math.Max(0, i - 1)] + 2 * _target[i] + _target[Math.Min(pts - 1, i + 1)]) / 4;
            double v = _amp[i] + (tg - _amp[i]) * (tg > _amp[i] ? attack : release);
            if (Math.Abs(v - _amp[i]) > 0.002 || v > 0.01) settled = false;
            _amp[i] = v < 0.002 ? 0 : v;
            sum += _amp[i];
        }
        _level += ((pts > 0 ? sum / pts : 0) - _level) * Math.Min(1, dt * 6);
        // Wellen fließen schneller, wenn es lauter wird
        _phase += dt * (1 + _level * 2.2);
        Settled = settled && (!idleMotion || IdleLevel <= 0);
        InvalidateVisual();
    }

    void Spectrum(AudioMonitor m)
    {
        int n = m.CopyLatest(_samples);
        for (int i = 0; i < FftSize; i++)
        {
            _fft[i].X = i < n ? _samples[i] * Window[i] : 0;
            _fft[i].Y = 0;
        }
        NAudio.Dsp.FastFourierTransform.FFT(true, FftBits, _fft);

        double rate = m.SampleRate, binHz = rate / FftSize, frameMax = 0;
        for (int b = 0; b < Bands; b++)
        {
            var (f0, f1, weight) = BandTable[b];
            int i0 = Math.Max(1, (int)(f0 / binHz)), i1 = Math.Min(FftSize / 2 - 1, Math.Max(i0, (int)(f1 / binHz)));
            double peakSq = 0;
            for (int i = i0; i <= i1; i++)
            {
                double magSq = _fft[i].X * _fft[i].X + _fft[i].Y * _fft[i].Y;
                if (magSq > peakSq) peakSq = magSq;
            }
            // Musik hat oben weniger Energie -> Höhen etwas anheben, damit die Ränder nicht tot sind
            double peak = Math.Sqrt(peakSq) * weight;
            _bands[b] = peak;
            if (peak > frameMax) frameMax = peak;
        }
        // schnell rauf bei lauten Stellen, langsam runter (~3 s) -> leise Lieder werden hochgezogen
        _gain = frameMax > _gain ? frameMax : Math.Max(1e-5, _gain * 0.993);
        for (int b = 0; b < Bands; b++)
            _bands[b] = Math.Min(1, Math.Pow(_bands[b] / _gain, 0.8) * 0.95 * _sensitivity);
    }

    /// <summary>Synthetische Welle für Animationen.</summary>
    public void Synthetic(double t, double intensity)
    {
        _phase = t * 1.6;
        for (int i = 0; i < _amp.Length; i++)
            _amp[i] = intensity * (0.25 + 0.75 * Math.Abs(Math.Sin(i * 0.47 + t * 9) * Math.Sin(i * 0.11 - t * 3.3)));
        InvalidateVisual();
    }

    /// <summary>Hüllkurve an Stelle t (0..1): Musik oder ruhige Grundwelle, an den Rändern ausgeblendet.</summary>
    double Envelope(double t, int i)
    {
        double env = Math.Pow(Math.Sin(Math.PI * t), 1.3);
        double idle = WaveStyle == "flow"
            ? IdleLevel * (0.95 + 0.25 * Math.Sin(_phase * 0.9 + t * 4)) * _idleBlend
            : _base[i] * IdleLevel * (0.55 + 0.45 * Math.Sin(_phase * 2.2 - i * 0.21)) * _idleBlend;
        return Math.Min(1, Math.Max(_amp[i], idle)) * env;
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight, mid = h / 2, half = h / 2 - 3;
        int n = _amp.Length;
        if (w <= 0 || n < 2) return;

        if (WaveStyle != "flow")
        {
            var geo = new StreamGeometry();
            using (var ctx = geo.Open())
            {
                for (int i = 0; i < n; i++)
                {
                    double t = (double)i / (n - 1);
                    var p = new Point(t * w, mid + (i % 2 == 0 ? -1 : 1) * Envelope(t, i) * half);
                    if (i == 0) ctx.BeginFigure(p, false, false);
                    else ctx.LineTo(p, true, true);
                }
            }
            geo.Freeze();
            dc.DrawGeometry(null, _halo, geo);
            dc.DrawGeometry(null, _glow, geo);
            dc.DrawGeometry(null, _core, geo);
            return;
        }

        // Drei weiche Wellen mit unterschiedlicher Länge und Geschwindigkeit, gemeinsame Hüllkurve
        int steps = (int)Math.Clamp(w / 3, 60, 260);
        if (_envBuf.Length != steps + 1) _envBuf = new double[steps + 1];
        var env = _envBuf;
        for (int s = 0; s <= steps; s++)
        {
            double t = (double)s / steps, x = t * (n - 1);
            int i0 = (int)x, i1 = Math.Min(n - 1, i0 + 1);
            double f = x - i0;
            env[s] = Envelope(t, i0) * (1 - f) + Envelope(t, i1) * f;
        }
        StreamGeometry Strand(double cycles, double speed, double offset, double scale)
        {
            var geo = new StreamGeometry();
            using (var ctx = geo.Open())
            {
                for (int s = 0; s <= steps; s++)
                {
                    double t = (double)s / steps;
                    double y = mid + env[s] * half * scale * Math.Sin(2 * Math.PI * cycles * t - _phase * speed + offset);
                    var p = new Point(t * w, y);
                    if (s == 0) ctx.BeginFigure(p, false, false);
                    else ctx.LineTo(p, true, true);
                }
            }
            geo.Freeze();
            return geo;
        }
        dc.DrawGeometry(null, _faint, Strand(1.6, 1.3, 2.1, 0.75));
        dc.DrawGeometry(null, _soft, Strand(3.4, -2.1, 0.9, 0.85));
        var main = Strand(2.4, 2.6, 0, 1);
        dc.DrawGeometry(null, _halo, main);
        dc.DrawGeometry(null, _glow, main);
        dc.DrawGeometry(null, _core, main);
    }
}

/// <summary>Fängt den gerade abgespielten Systemsound ab (WASAPI-Loopback) – nur zum Anzeigen, nichts wird gespeichert.</summary>
public sealed class AudioMonitor : IMMNotificationClient
{
    public static AudioMonitor Instance { get; } = new();

    readonly float[] _ring = new float[4096];
    readonly float[] _ringL = new float[4096];
    readonly float[] _ringR = new float[4096];
    readonly object _lock = new();
    readonly object _ctrlLock = new();
    int _pos;
    long _lastLoud;
    WasapiLoopbackCapture? _cap;
    MMDeviceEnumerator? _enum;
    bool _wanted;

    public int SampleRate { get; private set; } = 48000;
    public bool IsActive => Environment.TickCount64 - Interlocked.Read(ref _lastLoud) < 1200;

    public void Start()
    {
        lock (_ctrlLock)
        {
            if (App.Exiting) return;
            _wanted = true;
            if (_cap != null) return;
            try
            {
                if (_enum == null)
                {
                    _enum = new MMDeviceEnumerator();
                    _enum.RegisterEndpointNotificationCallback(this);
                }
                var cap = new WasapiLoopbackCapture();
                cap.DataAvailable += OnData;
                cap.RecordingStopped += OnStopped;
                cap.StartRecording();
                _cap = cap;
            }
            catch (Exception ex) { Config.Log(ex); }
        }
    }

    public void Stop()
    {
        WasapiLoopbackCapture? c;
        MMDeviceEnumerator? en = null;
        lock (_ctrlLock)
        {
            _wanted = false;
            c = _cap;
            _cap = null;
            if (App.Exiting && _enum != null)
            {
                en = _enum;
                _enum = null;
            }
        }
        if (c != null)
        {
            c.DataAvailable -= OnData;
            c.RecordingStopped -= OnStopped;
            try { c.StopRecording(); c.Dispose(); } catch { }
        }
        if (en != null)
        {
            try { en.UnregisterEndpointNotificationCallback(this); } catch { }
            try { en.Dispose(); } catch { }
        }
    }

    void Restart()
    {
        lock (_ctrlLock)
        {
            if (!_wanted || App.Exiting) return;
            Stop();
            Start();
        }
    }

    void OnStopped(object? sender, StoppedEventArgs e)
    {
        if (e.Exception == null || App.Exiting) return;
        // z. B. Kopfhörer abgezogen -> kurz warten und neu verbinden
        Application.Current?.Dispatcher.BeginInvoke(async () =>
        {
            await System.Threading.Tasks.Task.Delay(1500);
            Restart();
        });
    }

    void OnData(object? sender, WaveInEventArgs e)
    {
        if (sender is not WasapiLoopbackCapture cap) return;
        var wf = cap.WaveFormat;
        if (wf.Encoding != WaveFormatEncoding.IeeeFloat || wf.BitsPerSample != 32) return;
        var f = MemoryMarshal.Cast<byte, float>(e.Buffer.AsSpan(0, e.BytesRecorded));
        int ch = Math.Max(1, wf.Channels);
        SampleRate = wf.SampleRate;
        bool loud = false;
        lock (_lock)
        {
            for (int i = 0; i + ch <= f.Length; i += ch)
            {
                float l = f[i];
                float r = ch > 1 ? f[i + 1] : l;
                float m = 0;
                for (int c = 0; c < ch; c++) m += f[i + c];
                m /= ch;
                if (Math.Abs(m) > 0.0003f) loud = true; // auch sehr leise Musik erkennen
                _ring[_pos] = m;
                _ringL[_pos] = l;
                _ringR[_pos] = r;
                _pos = (_pos + 1) % _ring.Length;
            }
        }
        if (loud) Interlocked.Exchange(ref _lastLoud, Environment.TickCount64);
    }

    public int CopyLatest(float[] dest)
    {
        int n = Math.Min(dest.Length, _ring.Length);
        lock (_lock)
        {
            int start = (_pos - n + _ring.Length) % _ring.Length;
            for (int i = 0; i < n; i++) dest[i] = _ring[(start + i) % _ring.Length];
        }
        return n;
    }

    public int CopyLatestStereo(float[] left, float[] right)
    {
        int n = Math.Min(Math.Min(left.Length, right.Length), _ring.Length);
        lock (_lock)
        {
            int start = (_pos - n + _ring.Length) % _ring.Length;
            for (int i = 0; i < n; i++)
            {
                int idx = (start + i) % _ring.Length;
                left[i] = _ringL[idx];
                right[i] = _ringR[idx];
            }
        }
        return n;
    }

    // Standard-Ausgabegerät gewechselt -> neu verbinden
    public void OnDefaultDeviceChanged(DataFlow flow, Role role, string defaultDeviceId)
    {
        if (flow == DataFlow.Render && role == Role.Multimedia && !App.Exiting)
            Application.Current?.Dispatcher.BeginInvoke(Restart);
    }
    public void OnDeviceStateChanged(string deviceId, DeviceState newState) { }
    public void OnDeviceAdded(string pwstrDeviceId) { }
    public void OnDeviceRemoved(string deviceId) { }
    public void OnPropertyValueChanged(string pwstrDeviceId, PropertyKey key) { }
}

// ======================================================================
//  Dock
// ======================================================================
public sealed class DockWidget : WidgetWindow
{
    static readonly Brush DefaultSep = Theme.Frozen(new SolidColorBrush(Color.FromArgb(0x33, 255, 255, 255)));
    readonly Border _frame;
    readonly Rectangle _sep = new() { Width = 1, Margin = new Thickness(5, 8, 5, 8), Fill = DefaultSep };
    readonly StackPanel _items = new() { Orientation = Orientation.Horizontal };
    readonly StackPanel _start = new() { Orientation = Orientation.Horizontal };

    public DockWidget() : base("dock")
    {
        var startBtn = new Button { Style = (Style)Application.Current.FindResource("DockButton"), ToolTip = "Start" };
        var grid = new UniformGrid { Rows = 2, Columns = 2, Width = 14, Height = 14 };
        for (int i = 0; i < 4; i++) grid.Children.Add(new Rectangle { Fill = Brushes.White, RadiusX = 1.5, RadiusY = 1.5, Margin = new Thickness(1) });
        var face = new Border { Width = 34, Height = 34, CornerRadius = new CornerRadius(9), Child = grid };
        face.SetResourceReference(Border.BackgroundProperty, "AccentBrush");
        startBtn.Content = face;
        startBtn.Click += (_, _) => App.Current.ToggleLauncher();
        _start.Children.Add(startBtn);
        _start.Children.Add(_sep);

        _frame = new Border
        {
            Margin = new Thickness(32, 28, 32, 36), // Platz für Vergrößerung beim Überfahren + weichen Schatten ohne Kante
            Padding = new Thickness(9, 5, 9, 5),
            CornerRadius = new CornerRadius(20),
            BorderThickness = new Thickness(1),
            Effect = InfoCard.CardShadow,
            UseLayoutRounding = true,
            Child = new StackPanel { Orientation = Orientation.Horizontal, Children = { _start, _items } }
        };
        _frame.SetResourceReference(Border.BackgroundProperty, "CardGlassBrush");
        _frame.SetResourceReference(Border.BorderBrushProperty, "CardEdgeBrush");
        SetBody(_frame);
    }

    public override void ApplyConfig()
    {
        ApplyCardBackground(_frame, hasDefaultGlass: true);
        _sep.Fill = TextBrush(DefaultSep, 0x44);
        var fallbackFg = TextBrush(Brushes.White);
        _start.Visibility = Config.Current.DockShowStart ? Visibility.Visible : Visibility.Collapsed;
        _items.Children.Clear();
        var style = (Style)Application.Current.FindResource("DockButton");
        foreach (var item in Config.Current.DockItems.ToList())
        {
            var b = new Button { Style = style, ToolTip = item.Name, Content = DockIcon(item, 36, withShadow: true, fallbackTextBrush: fallbackFg) };
            b.Click += (_, _) => Launch.Start(item.Path, item.Args);
            var unpin = new MenuItem { Header = "Vom Dock lösen" };
            unpin.Click += (_, _) => App.Current.UnpinFromDock(item);
            var settings = new MenuItem { Header = "Dock bearbeiten …" };
            settings.Click += (_, _) => App.Current.OpenSettings(page: "dock");
            b.ContextMenu = new ContextMenu { Items = { unpin, settings } };
            _items.Children.Add(b);
        }
        void Tool(string icon, string title, Action run)
        {
            var button = new Button
            {
                Style = style, ToolTip = title,
                Content = new TextBlock { Text = icon, FontSize = 18, FontFamily = (FontFamily)FindResource("IconFont"),
                    Foreground = fallbackFg, TextAlignment = TextAlignment.Center, Width = 30, VerticalAlignment = VerticalAlignment.Center }
            };
            System.Windows.Automation.AutomationProperties.SetName(button, title);
            button.Click += (_, _) => run();
            _items.Children.Add(button);
        }
        // FancyEngine 2 gibt es nur für x64
        bool canSwitch = System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture == System.Runtime.InteropServices.Architecture.X64;
        if (_items.Children.Count > 0 && (canSwitch || Config.Current.DockShowTools))
            _items.Children.Add(new Rectangle { Width = 1, Margin = new Thickness(5, 8, 5, 8), Fill = _sep.Fill });
        if (Config.Current.DockShowTools)
        {
            Tool("\uE721", "Suchen", () => App.Current.ToggleSearch());
            Tool("\uE7C4", "Offene Fenster", () => App.Current.OpenSettings("windows-live"));
            Tool("\uE9D9", "Nutzungszeit", () => App.Current.OpenSettings("usage"));
            Tool("\uE713", "Kontrollzentrum", App.Current.ToggleControlCenter);
        }
        if (canSwitch) Tool("\uE8AB", "Zwischen V1 und V2 wechseln", EngineModes.OpenSwitch);
        base.ApplyConfig();
    }

    static readonly DropShadowEffect IconShadow = InfoCard.MakeShadow(9, 2, 0.42);

    public static FrameworkElement DockIcon(DockItem item, double size, bool withShadow = false, Brush? fallbackTextBrush = null)
    {
        var g = new Grid { Width = size, Height = size, UseLayoutRounding = true, SnapsToDevicePixels = true };
        var icon = IconLoader.Load(item.Path, 256);
        if (icon != null)
        {
            var img = new Image
            {
                Source = icon,
                Width = size,
                Height = size,
                Stretch = Stretch.Uniform,
                SnapsToDevicePixels = true,
                UseLayoutRounding = true,
                Effect = withShadow ? IconShadow : null
            };
            RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
            g.Children.Add(img);
        }
        else
        {
            var b = new Border { CornerRadius = new CornerRadius(size * 0.26), Background = new SolidColorBrush(Color.FromArgb(0x40, 255, 255, 255)) };
            b.Child = new TextBlock
            {
                Text = item.Name.Length > 0 ? char.ToUpperInvariant(item.Name[0]).ToString() : "?",
                Foreground = fallbackTextBrush ?? Brushes.White, FontSize = size * 0.45, FontWeight = FontWeights.SemiBold,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
            };
            g.Children.Add(b);
        }
        return g;
    }

    protected override Point DefaultPosition(Rect wa, Size s) => new(wa.Left + (wa.Width - s.Width) / 2, wa.Bottom - s.Height - 4);
}

// ======================================================================
//  Einzelne App als Symbol auf dem Desktop
// ======================================================================
public sealed class DesktopAppWidget : WidgetWindow
{
    readonly DesktopApp _app;
    readonly ScaleTransform _hoverScale = new(1, 1);
    readonly Border _box = new()
    {
        CornerRadius = new CornerRadius(14),
        Margin = new Thickness(6),
        Padding = new Thickness(7, 7, 7, 6),
        Background = Brushes.Transparent,
        BorderBrush = Brushes.Transparent,
        BorderThickness = new Thickness(1),
        Cursor = System.Windows.Input.Cursors.Hand,
        RenderTransformOrigin = new Point(0.5, 0.5),
        UseLayoutRounding = true
    };
    static readonly Brush Hover = Theme.Frozen(new SolidColorBrush(Color.FromArgb(0x32, 0x1A, 0x18, 0x26)));
    static readonly Brush HoverEdge = Theme.Frozen(new SolidColorBrush(Color.FromArgb(0x48, 255, 255, 255)));
    static readonly DropShadowEffect LabelShadow = InfoCard.MakeShadow(7, 1, 0.92);

    public DesktopAppWidget(DesktopApp app) : base("icon:" + app.Id)
    {
        _app = app;
        _box.RenderTransform = _hoverScale;
        _box.MouseEnter += (_, _) =>
        {
            if (App.Current.EditMode) return;
            _box.Background = Hover;
            _box.BorderBrush = HoverEdge;
            AnimateScale(1.07);
        };
        _box.MouseLeave += (_, _) =>
        {
            _box.Background = Brushes.Transparent;
            _box.BorderBrush = Brushes.Transparent;
            AnimateScale(1.0);
        };
        _box.MouseLeftButtonUp += (_, _) =>
        {
            if (!App.Current.EditMode && !WasDragged) Launch.Start(_app.Path);
        };

        var remove = new MenuItem { Header = "Vom Desktop entfernen" };
        remove.Click += (_, _) => App.Current.RemoveDesktopApp(_app);
        var arrange = new MenuItem { Header = "Widgets anordnen" };
        arrange.Click += (_, _) => App.Current.SetEditMode(true);
        var gridReset = new MenuItem { Header = "Alle Apps sauber im Raster anordnen" };
        gridReset.Click += (_, _) => App.Current.ResetDesktopAppPositions();
        var edit = new MenuItem { Header = "Desktop-Apps bearbeiten …" };
        edit.Click += (_, _) => App.Current.OpenSettings(page: "apps");
        _box.ContextMenu = new ContextMenu { Items = { remove, arrange, gridReset, edit } };
        SetBody(_box);
    }

    protected override bool AllowDirectDrag => true;
    protected override string? TargetMonitorId => _app.MonitorId;
    protected override void OnMonitorAssigned(string deviceName)
    {
        _app.MonitorId = deviceName;
        Cfg.MonitorId = deviceName;
    }
    protected override bool CanPlaceOnMonitor(MonitorProfile profile) => profile.AllowsDesktopApps;

    void AnimateScale(double to)
    {
        var ease = new System.Windows.Media.Animation.CubicEase { EasingMode = System.Windows.Media.Animation.EasingMode.EaseOut };
        var a = new System.Windows.Media.Animation.DoubleAnimation(to, TimeSpan.FromMilliseconds(130)) { EasingFunction = ease };
        _hoverScale.BeginAnimation(ScaleTransform.ScaleXProperty, a);
        _hoverScale.BeginAnimation(ScaleTransform.ScaleYProperty, a);
    }

    public override void ApplyConfig()
    {
        double size = Math.Clamp(Config.Current.DesktopIconSize, 24, 128);
        var (cellW, _) = DesktopGridMetrics();
        _box.Width = Math.Max(84, cellW - 14);
        var item = new DockItem { Name = _app.Name, Path = _app.Path };
        var label = new TextBlock
        {
            Text = _app.Name, Foreground = Brushes.White, FontSize = 11.5, FontWeight = FontWeights.Medium, FontFamily = Txt.Font,
            TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.CharacterEllipsis,
            MaxHeight = 32, Width = Math.Max(70, _box.Width - 16), Margin = new Thickness(0, 6, 0, 0),
            Effect = LabelShadow
        };
        var icon = DockWidget.DockIcon(item, size, withShadow: true);
        icon.HorizontalAlignment = HorizontalAlignment.Center;
        _box.Child = new StackPanel { Children = { icon, label } };
        _box.ToolTip = _app.Path;
        base.ApplyConfig();
    }

    internal static (double CellW, double CellH) DesktopGridMetrics()
    {
        double iconSize = Math.Clamp(Config.Current.DesktopIconSize, 24, 128);
        double cellW = Math.Max(100, iconSize + 52);
        double cellH = Math.Max(112, iconSize + 66);
        return (cellW, cellH);
    }

    protected override Point DefaultPosition(Rect wa, Size s)
    {
        // Einheitliches, überlappungsfreies Desktop-Raster pro Monitor (Spalten von oben links)
        var sameMonApps = Config.Current.DesktopApps
            .Where(a => MonitorHelper.SameMonitor(a.MonitorId, _app.MonitorId))
            .ToList();
        int index = sameMonApps.FindIndex(a => string.Equals(a.Id, _app.Id, StringComparison.OrdinalIgnoreCase));
        if (index < 0) index = 0;
        return GridSlot(index, wa);
    }

    /// <summary>Rasterplatz der n-ten App: Spalten von oben, je nach Einstellung vom linken oder rechten Rand aus.</summary>
    static Point GridSlot(int index, Rect wa)
    {
        var (cellW, cellH) = DesktopGridMetrics();
        int perCol = Math.Max(1, (int)Math.Floor((wa.Height - 130) / cellH));
        int col = index / perCol;
        if (Config.Current.DesktopAppsSide == "right")
            col = Math.Max(0, (int)Math.Floor((wa.Width - 36) / cellW) - 1 - col);
        return new Point(wa.Left + 18 + col * cellW, wa.Top + 56 + index % perCol * cellH);
    }

    protected override Point SnapDroppedPosition(Point pos)
    {
        // Mit gedrückter Alt-Taste komplett frei platzierbar; sonst sauberes Einrasten im Desktop-Raster ohne Überlappung
        if ((System.Windows.Input.Keyboard.Modifiers & System.Windows.Input.ModifierKeys.Alt) != 0)
            return pos;

        double cx = pos.X + (ActualWidth > 10 ? ActualWidth / 2 : 50);
        double cy = pos.Y + (ActualHeight > 10 ? ActualHeight / 2 : 55);
        var targetMon = MonitorHelper.GetMonitorAtDipPoint(cx, cy);
        var wa = targetMon.WorkAreaDip;
        var (cellW, cellH) = DesktopGridMetrics();
        double startX = wa.Left + 18;
        double startY = wa.Top + 56;
        int maxCols = Math.Max(1, (int)Math.Floor((wa.Width - 36) / cellW));
        int maxRows = Math.Max(1, (int)Math.Floor((wa.Height - 120) / cellH));

        int col = Math.Clamp((int)Math.Round((pos.X - startX) / cellW), 0, maxCols - 1);
        int row = Math.Clamp((int)Math.Round((pos.Y - startY) / cellH), 0, maxRows - 1);

        var monApps = Config.Current.DesktopApps
            .Where(a => MonitorHelper.SameMonitor(a.MonitorId, targetMon.DeviceName))
            .ToList();

        bool IsOccupied(int c, int r)
        {
            double tx = startX + c * cellW;
            double ty = startY + r * cellH;
            foreach (var other in monApps)
            {
                if (string.Equals(other.Id, _app.Id, StringComparison.OrdinalIgnoreCase)) continue;
                var oc = Config.Current.Widget("icon:" + other.Id);
                double ox, oy;
                if (oc.X is double ux && oc.Y is double uy)
                {
                    ox = ux; oy = uy;
                }
                else
                {
                    var slot = GridSlot(monApps.IndexOf(other), wa);
                    ox = slot.X;
                    oy = slot.Y;
                }
                if (Math.Abs(ox - tx) < cellW * 0.55 && Math.Abs(oy - ty) < cellH * 0.55)
                    return true;
            }
            return false;
        }

        if (!IsOccupied(col, row))
            return new Point(startX + col * cellW, startY + row * cellH);

        // Nächsten freien Rasterplatz in der Nähe suchen (damit niemals zwei Apps übereinander landen)
        for (int radius = 1; radius <= Math.Max(maxCols, maxRows); radius++)
        {
            for (int dc = -radius; dc <= radius; dc++)
            {
                for (int dr = -radius; dr <= radius; dr++)
                {
                    if (Math.Abs(dc) != radius && Math.Abs(dr) != radius) continue;
                    int nc = col + dc, nr = row + dr;
                    if (nc < 0 || nc >= maxCols || nr < 0 || nr >= maxRows) continue;
                    if (!IsOccupied(nc, nr))
                        return new Point(startX + nc * cellW, startY + nr * cellH);
                }
            }
        }
        return new Point(startX + col * cellW, startY + row * cellH);
    }
}

internal static class UiExt
{
    public static T With<T, TV>(this T o, Action<DependencyObject, TV> setter, TV value) where T : DependencyObject
    {
        setter(o, value);
        return o;
    }
}
