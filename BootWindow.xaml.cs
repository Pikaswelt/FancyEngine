using System;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using WF = System.Windows.Forms;

namespace FancyEngine;

/// <summary>
/// Start-Animation: eine Leuchtlinie wächst aus der Mitte, wird zur Welle,
/// der Name baut sich Buchstabe für Buchstabe auf. Oder ein eigenes Video.
///
/// Das Fenster wird genau einmal gebaut und dabei außerhalb des Bildschirms aufgebaut
/// (Layout, Schriften, Video geöffnet). Danach wird dasselbe Fenster immer wieder
/// verwendet – deshalb kommt die Animation ohne Verzögerung, auch mit Video.
/// </summary>
public partial class BootWindow : Window
{
    const double Duration = 3.6;
    const double FadeSeconds = 0.55;

    bool _prepared, _playing, _finishing, _running, _wasWarm, _videoReady;
    DispatcherTimer? _openTimer;
    readonly System.Diagnostics.Stopwatch _since = new();
    TimeSpan? _start;
    DispatcherTimer? _maxTimer;
    string? _videoPath;
    string _title = "";

    /// <summary>Das Intro ist durch und das Fenster wieder versteckt.</summary>
    public event Action? Done;

    public BootWindow()
    {
        InitializeComponent();
        ShowActivated = false; // niemals den Fokus stehlen (auch beim Vorwärmen nicht)
        Build(rebuildLetters: true);

        Video.MediaOpened += (_, _) =>
        {
            TraceOut($"Video bereit: {Video.NaturalVideoWidth}x{Video.NaturalVideoHeight}");
            _videoReady = true;
            // Beim Vorwärmen: erstes Bild stehen lassen, kein Ton
            if (!_playing) Video.Pause();
            // Läuft das Intro schon und hat auf das Video gewartet: ab jetzt zählt die Laufzeit
            else if (!_finishing && _openTimer != null) { _openTimer.Stop(); _openTimer = null; StartMaxTimer(); }
        };
        Video.MediaEnded += (_, _) => Finish();
        Video.MediaFailed += (_, e) => { Config.Log(e.ErrorException); DropVideo(); if (_playing) PlayIntro(); };
        PreviewKeyDown += (_, _) => Finish();
        PreviewMouseDown += (_, _) => Finish();
        Closed += (_, _) => { StopLoop(); _maxTimer?.Stop(); DropVideo(); };

        PreloadVideo(); // Video schon jetzt öffnen: das ist der teure Teil
    }

    // ---------- Vorwärmen ----------

    /// <summary>Baut das Intro außerhalb des Bildschirms auf und öffnet das Video – ohne es zu zeigen.</summary>
    public void Prepare()
    {
        if (_prepared) return;
        var b = WF.Screen.PrimaryScreen!.Bounds;
        // Erst außerhalb des sichtbaren Bereichs: echtes Fenster, echtes Layout, Video geöffnet
        Native.PlaceOn(this, new System.Drawing.Rectangle(-32000, -32000, b.Width, b.Height), topmost: false);
        Show();
        UpdateLayout();
        PreloadVideo();
        Hide();
        _prepared = true;
        _wasWarm = true;
    }

    /// <summary>Zeigt das Intro sofort auf dem Bildschirm und spielt es ab.</summary>
    public void Play()
    {
        if (_playing) return;
        bool warm = _prepared;
        _wasWarm = warm;
        _prepared = true;
        _playing = true;
        _finishing = false;
        _start = null;
        Reset();

        _since.Restart(); // ab hier zählt die Wartezeit bis zum ersten Bild
        var b = WF.Screen.PrimaryScreen!.Bounds;
        Native.PlaceOn(this, b); // Fenster (falls neu) entsteht gleich in der richtigen Größe
        if (!IsVisible) Show();
        UpdateLayout();
        Native.PlaceOn(this, b);
        Native.ForceForeground(this);

        if (Trace) CompositionTarget.Rendering += FirstFrame;
        Start();
    }

    void FirstFrame(object? sender, EventArgs e)
    {
        CompositionTarget.Rendering -= FirstFrame;
        TraceOut($"Intro sichtbar ({(_wasWarm ? "vorgewärmt" : "Kaltstart")}, +{_since.ElapsedMilliseconds} ms)");
    }

    // ---------- Ablauf ----------

    void Start()
    {
        _maxTimer?.Stop();
        _openTimer?.Stop();
        _openTimer = null;
        var video = Config.Current.BootVideoPath;
        if (!string.IsNullOrWhiteSpace(video) && File.Exists(video))
        {
            PlayVideo(video);
            if (_videoReady) { StartMaxTimer(); return; }
            // Video noch nicht offen (Kaltstart, Platte voll ausgelastet): Laufzeit erst ab dem ersten Bild zählen.
            // Kommt es nicht binnen 3 s, lieber die eingebaute Animation zeigen als einen schwarzen Bildschirm.
            _openTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
            _openTimer.Tick += (_, _) =>
            {
                _openTimer?.Stop();
                _openTimer = null;
                if (!_playing || _finishing || _videoReady) return;
                TraceOut("Video zu langsam – eingebaute Animation");
                PlayIntro();
                StartMaxTimer();
            };
            _openTimer.Start();
        }
        else
        {
            PlayIntro();
            StartMaxTimer();
        }
    }

    /// <summary>Harte Obergrenze: spätestens nach BootMaxSeconds (inklusive Ausblenden) ist das Intro vorbei.</summary>
    void StartMaxTimer()
    {
        double max = Math.Clamp(Config.Current.BootMaxSeconds, 1, 60);
        _maxTimer?.Stop();
        _maxTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(Math.Max(0.3, max - FadeSeconds)) };
        _maxTimer.Tick += (_, _) => { _maxTimer!.Stop(); Finish(); };
        _maxTimer.Start();
    }

    /// <summary>Eigenes Video: läuft weiter, war schon geöffnet – also sofort.</summary>
    void PlayVideo(string path)
    {
        Anim.Visibility = Visibility.Collapsed;
        Video.Visibility = Visibility.Visible;
        if (_videoPath != path || Video.Source == null)
        {
            Video.Stop();
            _videoReady = false;
            Video.Source = new Uri(path);
            _videoPath = path;
        }
        Video.Stop();   // zurück auf Anfang, Session bleibt offen
        Video.Play();
        ShowOverlay();
    }

    /// <summary>Text über dem Video: erste Zeile groß, weitere Zeilen kleiner. Platzhalter werden ersetzt.</summary>
    void ShowOverlay()
    {
        var s = Config.Current;
        if (!s.BootOverlayEnabled || string.IsNullOrWhiteSpace(s.BootOverlayText)) return;
        Overlay.Children.Clear();
        var font = Txt.Font;
        double size = Math.Clamp(s.BootOverlaySize, 16, 140);
        var lines = Txt.Expand(s.BootOverlayText).Replace("\r", "").Split('\n');
        for (int i = 0; i < lines.Length; i++)
        {
            bool first = i == 0;
            Overlay.Children.Add(new TextBlock
            {
                Text = first ? Txt.Spaced(lines[i].ToUpper(), "  ") : lines[i],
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

    /// <summary>Eigene Animation: Linie wächst aus der Mitte zur Welle, Name Buchstabe für Buchstabe.</summary>
    void PlayIntro()
    {
        DropVideo();
        Anim.Visibility = Visibility.Visible;
        Video.Visibility = Visibility.Collapsed;
        Overlay.Visibility = Visibility.Collapsed;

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
        if (_finishing || !_playing) return;
        _finishing = true;
        _maxTimer?.Stop();
        _openTimer?.Stop();
        _openTimer = null;
        var fade = new DoubleAnimation(0, TimeSpan.FromSeconds(FadeSeconds)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn } };
        fade.Completed += (_, _) =>
        {
            StopLoop();
            Video.Stop(); // angehalten, aber geöffnet -> nächstes Mal sofort
            Hide();
            _playing = false;
            _finishing = false;
            Done?.Invoke();
        };
        Root.BeginAnimation(OpacityProperty, fade);
    }

    // ---------- Aufbau / Zurücksetzen ----------

    /// <summary>Farben, Texte und Buchstaben aus den Einstellungen übernehmen.</summary>
    void Build(bool rebuildLetters)
    {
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

        if (!rebuildLetters && _title == s.Title) return;
        _title = s.Title;
        Letters.Children.Clear();
        foreach (var ch in s.Title.ToUpper())
        {
            Letters.Children.Add(new TextBlock
            {
                Text = ch == ' ' ? " " : ch.ToString(),
                FontFamily = font, FontSize = 44, FontWeight = FontWeights.Light, Foreground = Brushes.White,
                Opacity = 0, Margin = new Thickness(14, 0, 14, 0),
                RenderTransform = new TranslateTransform(0, 16)
            });
        }
    }

    /// <summary>Alles auf den Startzustand: das Fenster wird ja wiederverwendet.</summary>
    void Reset()
    {
        Root.BeginAnimation(OpacityProperty, null);
        Root.Opacity = 1;
        Clear(Wave, OpacityProperty); Wave.Opacity = 0;
        Clear(WaveScale, ScaleTransform.ScaleXProperty); WaveScale.ScaleX = 0;
        Clear(Glow, OpacityProperty); Glow.Opacity = 0;
        Clear(TopText, OpacityProperty); TopText.Opacity = 0;
        Clear(SubText, OpacityProperty); SubText.Opacity = 0;
        Clear(SubShift, TranslateTransform.YProperty); SubShift.Y = 10;
        Clear(Overlay, OpacityProperty); Overlay.Opacity = 0;
        Overlay.Visibility = Visibility.Collapsed;
        Overlay.Children.Clear();
        Clear(OverlayShift, TranslateTransform.YProperty); OverlayShift.Y = 18;
        foreach (var child in Letters.Children)
        {
            if (child is not TextBlock t) continue;
            Clear(t, OpacityProperty); t.Opacity = 0;
            Clear(t, MarginProperty); t.Margin = new Thickness(14, 0, 14, 0);
            if (t.RenderTransform is TranslateTransform tr) { Clear(tr, TranslateTransform.YProperty); tr.Y = 16; }
        }
        Build(rebuildLetters: false); // Uhrzeit/Datum aktualisieren
    }

    static void Clear(IAnimatable target, DependencyProperty property) => target.BeginAnimation(property, null);

    // ---------- Video ----------

    void PreloadVideo()
    {
        var path = Config.Current.BootVideoPath;
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return;
        if (_videoPath == path && Video.Source != null) return;
        _videoReady = false;
        Video.Source = new Uri(path); // öffnet die Datei im Hintergrund
        _videoPath = path;
    }

    void DropVideo()
    {
        Video.Visibility = Visibility.Collapsed;
        if (Video.Source == null && _videoPath == null) return;
        Video.Stop();
        Video.Close();
        Video.Source = null;
        _videoPath = null;
        _videoReady = false;
    }

    // ---------- Messwerte (nur mit FANCYENGINE_TRACE=1) ----------

    static bool Trace =>
        Environment.GetEnvironmentVariable("FANCYENGINE_TRACE") == "1" ||
        Environment.GetEnvironmentVariable("NOVASHELL_TRACE") == "1";

    static void TraceOut(string label)
    {
        if (!Trace) return;
        try { File.AppendAllText(Path.Combine(Config.Dir, "startup.txt"), $"\n{label}: {Native.SinceStart():0} ms"); } catch { }
    }
}
