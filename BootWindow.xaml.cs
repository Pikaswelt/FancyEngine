using System;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using WF = System.Windows.Forms;

namespace FancyEngine;

/// <summary>
/// Start-Animation: eine Leuchtlinie wächst aus der Mitte, wird zur Welle,
/// der Name baut sich Buchstabe für Buchstabe auf. Oder ein eigenes Video.
/// </summary>
public partial class BootWindow : Window
{
    const double Duration = 3.6;
    const double FadeSeconds = 0.55;
    bool _finishing, _running;
    TimeSpan? _start;
    System.Windows.Threading.DispatcherTimer? _maxTimer;

    public BootWindow()
    {
        InitializeComponent();
        var s = Config.Current;
        var c = Theme.Accent;
        var font = Txt.Font;

        Glow.Fill = Theme.Frozen(new RadialGradientBrush(Color.FromArgb(0x38, c.R, c.G, c.B), Color.FromArgb(0, c.R, c.G, c.B)));
        Wave.Configure(120, 1, c);
        Wave.IdleLevel = 0;

        var now = DateTime.Now;
        TopText.FontFamily = font;
        TopText.Text = Txt.Spaced($"{now:dddd} · {now:HH:mm}".ToUpper());
        SubText.FontFamily = font;
        SubText.Text = Txt.Expand(s.BootSubtitle ?? "");

        foreach (var ch in s.Title.ToUpper())
        {
            Letters.Children.Add(new TextBlock
            {
                Text = ch == ' ' ? " " : ch.ToString(),
                FontFamily = font, FontSize = 44, FontWeight = FontWeights.Light, Foreground = Brushes.White,
                Opacity = 0, Margin = new Thickness(14, 0, 14, 0),
                RenderTransform = new TranslateTransform(0, 16)
            });
        }

        SourceInitialized += (_, _) => Native.PlaceOn(this, WF.Screen.PrimaryScreen!.Bounds);
        Loaded += (_, _) => { Native.PlaceOn(this, WF.Screen.PrimaryScreen!.Bounds); Start(); };
        PreviewKeyDown += (_, _) => Finish();
        PreviewMouseDown += (_, _) => Finish();
        Closed += (_, _) => { StopLoop(); _maxTimer?.Stop(); };
    }

    void Start()
    {
        // Harte Obergrenze: spätestens nach BootMaxSeconds (inklusive Ausblenden) ist das Intro vorbei
        double max = Math.Clamp(Config.Current.BootMaxSeconds, 1, 60);
        _maxTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(Math.Max(0.3, max - FadeSeconds)) };
        _maxTimer.Tick += (_, _) => { _maxTimer.Stop(); Finish(); };
        _maxTimer.Start();

        var video = Config.Current.BootVideoPath;
        if (!string.IsNullOrWhiteSpace(video) && File.Exists(video))
        {
            Anim.Visibility = Visibility.Collapsed;
            Video.Visibility = Visibility.Visible;
            Video.MediaEnded += (_, _) => Finish();
            Video.MediaFailed += (_, _) =>
            {
                Video.Visibility = Visibility.Collapsed;
                Overlay.Visibility = Visibility.Collapsed;
                Anim.Visibility = Visibility.Visible;
                PlayIntro();
            };
            Video.Source = new Uri(video);
            Video.Play();
            ShowOverlay();
            return;
        }
        PlayIntro();
    }

    /// <summary>Text über dem Video: erste Zeile groß, weitere Zeilen kleiner. Platzhalter werden ersetzt.</summary>
    void ShowOverlay()
    {
        var s = Config.Current;
        if (!s.BootOverlayEnabled || string.IsNullOrWhiteSpace(s.BootOverlayText)) return;
        var font = Txt.Font;
        double size = Math.Clamp(s.BootOverlaySize, 16, 140);
        var lines = Txt.Expand(s.BootOverlayText).Replace("\r", "").Split('\n');
        for (int i = 0; i < lines.Length; i++)
        {
            bool first = i == 0;
            Overlay.Children.Add(new TextBlock
            {
                Text = first ? Txt.Spaced(lines[i].ToUpper(), "  ") : lines[i],
                FontFamily = font,
                FontSize = first ? size : size * 0.36,
                FontWeight = first ? FontWeights.Light : FontWeights.Normal,
                Foreground = first ? Brushes.White : new SolidColorBrush(Color.FromArgb(0xE0, 255, 255, 255)),
                HorizontalAlignment = HorizontalAlignment.Center,
                TextAlignment = TextAlignment.Center,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, first ? 0 : size * 0.18, 0, 0)
            });
        }
        Overlay.VerticalAlignment = s.BootOverlayPosition switch
        {
            "top" => VerticalAlignment.Top,
            "bottom" => VerticalAlignment.Bottom,
            _ => VerticalAlignment.Center
        };
        Overlay.Visibility = Visibility.Visible;
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        Overlay.BeginAnimation(OpacityProperty, A(0, 1, 0.5, 0.9));
        OverlayShift.BeginAnimation(TranslateTransform.YProperty, A(18, 0, 0.5, 1.0, ease));
    }

    void PlayIntro()
    {
        var outE = new CubicEase { EasingMode = EasingMode.EaseOut };
        var quint = new QuinticEase { EasingMode = EasingMode.EaseOut };

        // Linie wächst aus der Mitte
        Wave.BeginAnimation(OpacityProperty, A(0, 1, 0.05, 0.5));
        WaveScale.BeginAnimation(ScaleTransform.ScaleXProperty, A(0, 1, 0.05, 1.1, quint));
        Glow.BeginAnimation(OpacityProperty, A(0, 1, 0.2, 1.4));
        TopText.BeginAnimation(OpacityProperty, A(0, 1, 1.0, 0.6));

        // Buchstaben nacheinander, Abstand zieht sich zusammen
        for (int i = 0; i < Letters.Children.Count; i++)
        {
            var t = (TextBlock)Letters.Children[i];
            double begin = 0.55 + i * 0.055;
            t.BeginAnimation(OpacityProperty, A(0, 1, begin, 0.5));
            ((TranslateTransform)t.RenderTransform).BeginAnimation(TranslateTransform.YProperty, A(16, 0, begin, 0.7, outE));
            var m = new ThicknessAnimation(new Thickness(14, 0, 14, 0), new Thickness(4, 0, 4, 0), TimeSpan.FromSeconds(1.3))
            {
                BeginTime = TimeSpan.FromSeconds(0.55), EasingFunction = quint
            };
            t.BeginAnimation(MarginProperty, m);
        }

        SubText.BeginAnimation(OpacityProperty, A(0, 1, 1.5, 0.7));
        SubShift.BeginAnimation(TranslateTransform.YProperty, A(10, 0, 1.5, 0.8, outE));

        // Welle wird per Frame berechnet
        _running = true;
        CompositionTarget.Rendering += OnFrame;
    }

    void OnFrame(object? sender, EventArgs e)
    {
        var now = ((RenderingEventArgs)e).RenderingTime;
        _start ??= now;
        double t = (now - _start.Value).TotalSeconds;
        double intensity = 0.06 + 0.85 * Smooth(0.35, 1.3, t) * (1 - Smooth(2.6, 3.3, t));
        Wave.Synthetic(t, intensity);
        if (t >= Duration) Finish();
    }

    static double Smooth(double a, double b, double x)
    {
        double k = Math.Clamp((x - a) / (b - a), 0, 1);
        return k * k * (3 - 2 * k);
    }

    static DoubleAnimation A(double from, double to, double begin, double dur, IEasingFunction? ease = null)
    {
        var a = new DoubleAnimation(from, to, TimeSpan.FromSeconds(dur))
        {
            BeginTime = TimeSpan.FromSeconds(begin),
            EasingFunction = ease ?? new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        Timeline.SetDesiredFrameRate(a, 60);
        return a;
    }

    void StopLoop()
    {
        if (!_running) return;
        _running = false;
        CompositionTarget.Rendering -= OnFrame;
    }

    void Finish()
    {
        if (_finishing) return;
        _finishing = true;
        _maxTimer?.Stop();
        var fade = new DoubleAnimation(0, TimeSpan.FromSeconds(FadeSeconds)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn } };
        fade.Completed += (_, _) =>
        {
            StopLoop();
            Video.Stop();
            Video.Close();
            Close();
        };
        Root.BeginAnimation(OpacityProperty, fade);
    }
}
