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
    const int TargetFps = 120;
    static double WipeSeconds => Math.Clamp(Config.Current.BootWipeSeconds, 0.2, 2.5);

    bool _prepared, _playing, _finishing, _running, _wasWarm, _videoReady, _waitingReveal;
    DispatcherTimer? _openTimer;
    readonly System.Diagnostics.Stopwatch _since = new();
    readonly System.Diagnostics.Stopwatch _wipeWatch = new();
    EventHandler? _wipeHandler;
    TimeSpan? _start;
    double _released, _lastFrame, _loadShown;
    bool _holding;
    DispatcherTimer? _maxTimer, _releaseTimer;
    string? _videoPath;
    string? _backdropPath;
    string _title = "";

    /// <summary>Das Intro ist durch und das Fenster wieder versteckt.</summary>
    public event Action? Done;

    /// <summary>Solange das zutrifft, bleibt das Wellen-Intro als Ladebildschirm stehen (dahinter entsteht der Desktop).</summary>
    public Func<bool>? Hold { get; set; }
    /// <summary>Echter Ladefortschritt von 0 bis 1 für den Balken.</summary>
    public Func<double>? Progress { get; set; }
    const double MaxHoldSeconds = 15;

    /// <summary>Zeigt das Intro ein eigenes Hintergrundbild? Video und Logo-Banner haben keins.</summary>
    public static bool HasBackdrop =>
        !string.Equals(Config.Current.BootStyle, "stripe", StringComparison.OrdinalIgnoreCase) && BackdropPath() != null;

    public BootWindow()
    {
        InitializeComponent();
        ShowActivated = false; // niemals den Fokus stehlen (auch beim Vorwärmen nicht)
        Build(rebuildLetters: true);

        Video.MediaOpened += (_, _) =>
        {
            TraceOut($"Video bereit: {Video.NaturalVideoWidth}x{Video.NaturalVideoHeight}");
            _videoReady = true;
            if (!_playing)
            {
                // Beim Vorwärmen: Frame 0 dekodiert im Speicher halten, stumm pausiert -> sofort abspielbereit!
                Video.Position = TimeSpan.Zero;
                Video.Pause();
                Hide();
                return;
            }

            if (_waitingReveal && !_finishing)
            {
                _openTimer?.Stop();
                _openTimer = null;
                _waitingReveal = false;
                RevealVideoNow();
            }
        };
        Video.MediaEnded += (_, _) => Finish();
        Video.MediaFailed += (_, e) =>
        {
            Config.Log(e.ErrorException);
            DropVideo();
            if (_playing && !_finishing)
            {
                _waitingReveal = false;
                RevealOnScreen();
                PlayIntro();
                StartMaxTimer();
            }
        };
        PreviewKeyDown += (_, _) => Finish();
        PreviewMouseDown += (_, _) => Finish();
        Closing += (_, e) =>
        {
            if (!App.Exiting && !Preview.Active)
            {
                e.Cancel = true;
                Finish();
            }
        };
        Closed += (_, _) =>
        {
            CompositionTarget.Rendering -= FirstFrame;
            StopLoop();
            StopWipe();
            _openTimer?.Stop();
            _openTimer = null;
            _maxTimer?.Stop();
            _releaseTimer?.Stop();
            DropVideo();
            if (_playing)
            {
                _playing = false;
                _finishing = false;
                _waitingReveal = false;
                Done?.Invoke();
            }
        };

        PreloadVideo(); // Video schon jetzt öffnen: das ist der teure Teil
    }

    // ---------- Vorwärmen ----------

    /// <summary>Baut das Intro außerhalb des Bildschirms auf und dekodiert Frame 0 des Videos – komplett unsichtbar.</summary>
    public void Prepare()
    {
        if (_prepared) return;
        var b = Native.PrimaryScreenBounds();
        // Außerhalb des sichtbaren Bereichs: echtes Fenster, echtes Layout, MediaElement öffnet & dekodiert Frame 0
        Native.PlaceOn(this, new System.Drawing.Rectangle(-32000, -32000, b.Width, b.Height), topmost: false);
        Show();
        UpdateLayout();
        PreloadVideo(forceDecode: true);
        LoadBackdrop();
        _prepared = true;
        _wasWarm = true;
    }

    /// <summary>
    /// Spielt das Intro ab – bei eigenem Video wird das Fenster erst sichtbar, wenn das Video fertig geladen
    /// und Frame 0 gerendert ist (0 ms Blackscreen!).
    /// </summary>
    public void Play()
    {
        if (_playing) return;
        bool warm = _prepared;
        _wasWarm = warm;
        _prepared = true;
        _playing = true;
        _finishing = false;
        _waitingReveal = false;
        _holding = false;
        _start = null;
        _released = _lastFrame = _loadShown = 0;
        _releaseTimer?.Stop();
        Reset();

        _since.Restart();
        CompositionTarget.Rendering -= FirstFrame;
        if (Trace) CompositionTarget.Rendering += FirstFrame;
        Start();
    }

    void RevealOnScreen()
    {
        var b = Native.PrimaryScreenBounds();
        Native.PlaceOn(this, b, topmost: true);
        if (!IsVisible) Show();
        UpdateLayout();
        Native.PlaceOn(this, b, topmost: true);
        Native.ForceForeground(this);
    }

    void RevealVideoNow()
    {
        if (!string.IsNullOrWhiteSpace(_videoPath))
            ContentHost.Background = WallpaperPoster.Brush(_videoPath, applyToDesktop: false);
        Video.Position = TimeSpan.Zero;
        Video.IsMuted = MusicEngine.Owns(MusicArea.Boot);
        Video.Play();

        // Einen Render-Frame abwarten, damit Frame 0 auf der GPU liegt, dann per Balken (Links -> Rechts) einblenden
        Dispatcher.BeginInvoke(() =>
        {
            if (!_playing || _finishing) return;
            RevealOnScreen();
            RunWipeIn(() =>
            {
                if (!_playing || _finishing) return;
                ShowOverlay();
                StartMaxTimer();
                if (!string.IsNullOrWhiteSpace(_videoPath))
                    WallpaperPoster.CaptureLater(Video, _videoPath, applyToDesktop: false);
            });
        }, DispatcherPriority.Render);
    }

    void StyleWipeBar(bool vertical)
    {
        var c = Theme.Accent;
        var hi = Color.FromRgb(
            (byte)Math.Min(255, c.R + (255 - c.R) * 0.50),
            (byte)Math.Min(255, c.G + (255 - c.G) * 0.50),
            (byte)Math.Min(255, c.B + (255 - c.B) * 0.50));

        if (vertical)
        {
            WipeBar.Width = double.NaN;
            WipeBar.Height = 170;
            WipeBar.HorizontalAlignment = HorizontalAlignment.Stretch;
            WipeBar.VerticalAlignment = VerticalAlignment.Top;
            WipeAccentBand.Width = double.NaN;
            WipeAccentBand.Height = 22;
            WipeAccentBand.HorizontalAlignment = HorizontalAlignment.Stretch;
            WipeAccentBand.VerticalAlignment = VerticalAlignment.Center;
            WipeCore.Width = double.NaN;
            WipeCore.Height = 4;
            WipeCore.HorizontalAlignment = HorizontalAlignment.Stretch;
            WipeCore.VerticalAlignment = VerticalAlignment.Center;
        }
        else
        {
            WipeBar.Width = 170;
            WipeBar.Height = double.NaN;
            WipeBar.HorizontalAlignment = HorizontalAlignment.Left;
            WipeBar.VerticalAlignment = VerticalAlignment.Stretch;
            WipeAccentBand.Width = 22;
            WipeAccentBand.Height = double.NaN;
            WipeAccentBand.HorizontalAlignment = HorizontalAlignment.Center;
            WipeAccentBand.VerticalAlignment = VerticalAlignment.Stretch;
            WipeCore.Width = 4;
            WipeCore.Height = double.NaN;
            WipeCore.HorizontalAlignment = HorizontalAlignment.Center;
            WipeCore.VerticalAlignment = VerticalAlignment.Stretch;
        }

        var endPt = vertical ? new Point(0, 1) : new Point(1, 0);

        // Weicher, breiter Lichtschein (rein per Gradient -> 120 FPS ohne DropShadow-Last)
        WipeOuterGlow.Background = Theme.Frozen(new LinearGradientBrush(
            new GradientStopCollection
            {
                new(Color.FromArgb(0x00, c.R, c.G, c.B), 0.00),
                new(Color.FromArgb(0x40, c.R, c.G, c.B), 0.28),
                new(Color.FromArgb(0xAA, c.R, c.G, c.B), 0.44),
                new(Color.FromArgb(0xCC, hi.R, hi.G, hi.B), 0.50),
                new(Color.FromArgb(0xAA, c.R, c.G, c.B), 0.56),
                new(Color.FromArgb(0x40, c.R, c.G, c.B), 0.72),
                new(Color.FromArgb(0x00, c.R, c.G, c.B), 1.00),
            }, new Point(0, 0), endPt));

        // Klar sichtbarer, edler Haupt-Balken in Akzentfarbe
        WipeAccentBand.Background = Theme.Frozen(new LinearGradientBrush(
            new GradientStopCollection
            {
                new(Color.FromArgb(0x00, c.R, c.G, c.B), 0.0),
                new(Color.FromArgb(0xF0, c.R, c.G, c.B), 0.25),
                new(Color.FromArgb(0xFF, hi.R, hi.G, hi.B), 0.50),
                new(Color.FromArgb(0xF0, c.R, c.G, c.B), 0.75),
                new(Color.FromArgb(0x00, c.R, c.G, c.B), 1.0),
            }, new Point(0, 0), endPt));
    }

    void StopWipe()
    {
        if (_wipeHandler != null)
        {
            CompositionTarget.Rendering -= _wipeHandler;
            _wipeHandler = null;
        }
        _wipeWatch.Reset();
    }

    static double EaseCubicInOut(double t) =>
        t < 0.5 ? 4 * t * t * t : 1 - Math.Pow(-2 * t + 2, 3) / 2;

    /// <summary>
    /// Frame-exakter Wipe (native Monitor-Hz, z. B. 120/180 FPS):
    /// Balken-Mitte und Video-Kante (RevealClip) teilen sich in jedem einzelnen Frame exakt dieselbe Koordinate -> 0 px Lücke!
    /// </summary>
    void RunWipe(bool wipeIn, Action? onDone)
    {
        StopWipe();
        double w = ActualWidth > 100 ? ActualWidth : SystemParameters.PrimaryScreenWidth;
        double h = ActualHeight > 100 ? ActualHeight : SystemParameters.PrimaryScreenHeight;

        if (!Config.Current.BootWipeEnabled)
        {
            RevealClip.BeginAnimation(RectangleGeometry.RectProperty, null);
            RevealClip.Rect = wipeIn ? new Rect(0, 0, w, h) : new Rect(0, 0, 0, 0);
            WipeBar.Visibility = Visibility.Collapsed;
            onDone?.Invoke();
            return;
        }

        string dir = (Config.Current.BootWipeDirection ?? "left").Trim().ToLowerInvariant();
        if (dir is not ("left" or "right" or "top" or "bottom")) dir = "left";
        bool vertical = dir is "top" or "bottom";

        StyleWipeBar(vertical);
        double halfBar = (vertical ? WipeBar.Height : WipeBar.Width) / 2.0;
        double dur = WipeSeconds;

        RevealClip.BeginAnimation(RectangleGeometry.RectProperty, null);
        WipeBarX.BeginAnimation(TranslateTransform.XProperty, null);
        WipeBarX.BeginAnimation(TranslateTransform.YProperty, null);
        WipeBar.BeginAnimation(OpacityProperty, null);

        void ApplyProgress(double eased)
        {
            if (dir == "left")
            {
                double x = wipeIn ? eased * w : (1.0 - eased) * w;
                RevealClip.Rect = new Rect(0, 0, Math.Max(0, x), h);
                WipeBarX.X = x - halfBar;
                WipeBarX.Y = 0;
            }
            else if (dir == "right")
            {
                double x = wipeIn ? (1.0 - eased) * w : eased * w;
                RevealClip.Rect = new Rect(x, 0, Math.Max(0, w - x), h);
                WipeBarX.X = x - halfBar;
                WipeBarX.Y = 0;
            }
            else if (dir == "top")
            {
                double y = wipeIn ? eased * h : (1.0 - eased) * h;
                RevealClip.Rect = new Rect(0, 0, w, Math.Max(0, y));
                WipeBarX.X = 0;
                WipeBarX.Y = y - halfBar;
            }
            else // bottom
            {
                double y = wipeIn ? (1.0 - eased) * h : eased * h;
                RevealClip.Rect = new Rect(0, y, w, Math.Max(0, h - y));
                WipeBarX.X = 0;
                WipeBarX.Y = y - halfBar;
            }
        }

        ApplyProgress(0);
        WipeBar.Opacity = 0;
        WipeBar.Visibility = Visibility.Visible;

        _wipeWatch.Restart();
        _wipeHandler = (_, _) =>
        {
            double raw = Math.Clamp(_wipeWatch.Elapsed.TotalSeconds / dur, 0, 1);
            double eased = EaseCubicInOut(raw);
            ApplyProgress(eased);

            // Sanftes Ein-/Ausblenden des Balkens an den äußersten Bildschirmkanten
            double edgeFade = Math.Min(Math.Min(raw / 0.08, (1.0 - raw) / 0.10), 1.0);
            WipeBar.Opacity = Math.Clamp(edgeFade, 0, 1);

            if (raw >= 1.0)
            {
                StopWipe();
                RevealClip.Rect = wipeIn ? new Rect(0, 0, w, h) : new Rect(0, 0, 0, 0);
                WipeBar.Visibility = Visibility.Collapsed;
                onDone?.Invoke();
            }
        };
        CompositionTarget.Rendering += _wipeHandler;
    }

    void RunWipeIn(Action? onDone) => RunWipe(wipeIn: true, onDone);
    void RunWipeOut(Action onDone) => RunWipe(wipeIn: false, onDone);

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
        }
        else
        {
            ContentHost.Background = Brushes.Black;
            LoadBackdrop();
            RevealOnScreen();
            RunWipeIn(() =>
            {
                if (!_playing || _finishing) return;
                PlayIntro();
                StartMaxTimer();
            });
        }
    }

    /// <summary>Lädt das Bild hinter dem Wellen-Intro in Bildschirmbreite. Ohne Bild bleibt es schwarz.</summary>
    void LoadBackdrop()
    {
        var path = BackdropPath();
        if (path != _backdropPath)
        {
            BackdropImage.Source = AppBackdrops.LoadBitmap(path, Native.PrimaryScreenBounds().Width);
            _backdropPath = path;
        }
        Backdrop.Visibility = BackdropImage.Source != null ? Visibility.Visible : Visibility.Collapsed;
    }

    static string? BackdropPath()
    {
        var s = Config.Current;
        bool video = !string.IsNullOrWhiteSpace(s.BootVideoPath) && File.Exists(s.BootVideoPath);
        return video ? null : AppBackdrops.ResolvePath(s.BootImagePath);
    }

    void DropBackdrop()
    {
        BackdropImage.Source = null;
        _backdropPath = null;
        Backdrop.Visibility = Visibility.Collapsed;
    }

    /// <summary>Harte Obergrenze: spätestens nach BootMaxSeconds (inklusive Ausblenden) ist das Intro vorbei.</summary>
    void StartMaxTimer(double played = 0)
    {
        double max = _holding ? MaxHoldSeconds : Math.Clamp(Config.Current.BootMaxSeconds, 1, 60) - played;
        _maxTimer?.Stop();
        _maxTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(Math.Max(0.3, max - WipeSeconds)) };
        _maxTimer.Tick += (_, _) => { _maxTimer!.Stop(); Finish(); };
        _maxTimer.Start();
    }

    /// <summary>
    /// Eigenes Video: Fenster bleibt außerhalb des Bildschirms, bis MediaOpened meldet, dass Frame 0 bereit ist.
    /// Kein Video.Stop() vor Play(), damit der Decoder-Puffer nicht geleert wird!
    /// </summary>
    void PlayVideo(string path)
    {
        Anim.Visibility = Visibility.Collapsed;
        Video.Visibility = Visibility.Visible;

        bool sameReady = _videoReady && string.Equals(_videoPath, path, StringComparison.OrdinalIgnoreCase) && Video.Source != null;
        if (sameReady)
        {
            RevealVideoNow();
            return;
        }

        // Noch nicht dekodiert -> außerhalb des Bildschirms öffnen & stumm anspielen, damit MediaOpened sofort triggert
        var b = Native.PrimaryScreenBounds();
        Native.PlaceOn(this, new System.Drawing.Rectangle(-32000, -32000, b.Width, b.Height), topmost: false);
        if (!IsVisible) Show();
        UpdateLayout();

        _waitingReveal = true;
        _videoReady = false;
        _videoPath = path;
        Video.IsMuted = true;
        try
        {
            Video.Source = new Uri(Path.GetFullPath(path), UriKind.Absolute);
            Video.Play();
        }
        catch (Exception ex)
        {
            Config.Log(ex);
            _waitingReveal = false;
            DropVideo();
            ContentHost.Background = Brushes.Black;
            RevealOnScreen();
            PlayIntro();
            StartMaxTimer();
            return;
        }

        // Sicherheits-Fallback: falls das Video beschädigt ist und nach 5 s nicht öffnet -> eingebaute Animation
        _openTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        _openTimer.Tick += (_, _) =>
        {
            _openTimer?.Stop();
            _openTimer = null;
            if (!_playing || _finishing || _videoReady) return;
            _waitingReveal = false;
            TraceOut("Video zu langsam – eingebaute Animation");
            ContentHost.Background = Brushes.Black;
            RevealOnScreen();
            RunWipeIn(() =>
            {
                if (!_playing || _finishing) return;
                PlayIntro();
                StartMaxTimer();
            });
        };
        _openTimer.Start();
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

        // Wird dahinter noch geladen? Dann bleibt das Intro stehen und zeigt den Fortschritt
        _holding = Hold?.Invoke() == true;
        if (_holding)
        {
            Loader.Visibility = Visibility.Visible;
            Loader.BeginAnimation(OpacityProperty, A(0, 1, 0.35, 0.5));
        }

        // Welle wird per Frame berechnet
        _running = true;
        CompositionTarget.Rendering += OnFrame;
    }

    void OnFrame(object? sender, EventArgs e)
    {
        var now = ((RenderingEventArgs)e).RenderingTime;
        _start ??= now;
        double t = (now - _start.Value).TotalSeconds;
        if (_holding)
        {
            _released = t;
            if (Hold?.Invoke() != true)
            {
                _holding = false;
                // Ab hier gilt wieder die eingestellte Höchstdauer, der Balken darf aber noch voll werden
                StartMaxTimer(Math.Min(t, Math.Clamp(Config.Current.BootMaxSeconds, 1, 60) - WipeSeconds - 0.7));
            }
        }
        if (Loader.Visibility == Visibility.Visible)
        {
            _loadShown = LoadProgress.Glide(_loadShown, _holding ? Progress?.Invoke() ?? 0 : 1, t - _lastFrame);
            LoadScale.ScaleX = _loadShown;
        }
        _lastFrame = t;
        double fade = Math.Max(2.6, _released);
        double intensity = 0.06 + 0.85 * Smooth(0.35, 1.3, t) * (1 - Smooth(fade, fade + 0.7, t));
        Wave.Synthetic(t, intensity);
        if (t >= fade + (Duration - 2.6)) Finish();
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
        Timeline.SetDesiredFrameRate(a, TargetFps);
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

        RunWipeOut(() =>
        {
            StopLoop();
            Video.Pause();
            Video.IsMuted = true;
            var b = Native.PrimaryScreenBounds();
            Native.PlaceOn(this, new System.Drawing.Rectangle(-32000, -32000, b.Width, b.Height), topmost: false);
            Hide();
            DropBackdrop();
            _playing = false;
            _finishing = false;
            _waitingReveal = false;
            ReleaseVideoLater();
            Done?.Invoke();
        });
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

        LoadBar.Background = Theme.Frozen(new SolidColorBrush(c));
        LoadText.FontFamily = font;
        LoadText.Text = Config.FirstRun ? "Dein Desktop wird eingerichtet …" : "Desktop wird geladen …";

        var now = DateTime.Now;
        TopText.FontFamily = font;
        TopText.Text = Txt.Spaced($"{now:dddd} · {now:HH:mm}".ToUpper());
        SubText.FontFamily = font;
        // "Willkommen zurück" passt beim allerersten Start noch nicht
        var subtitle = Config.FirstRun && s.BootSubtitle == ShellSettings.DefaultBootSubtitle ? "Willkommen, {user}" : s.BootSubtitle;
        SubText.Text = Txt.Expand(subtitle ?? "");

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
        CompositionTarget.Rendering -= FirstFrame;
        Root.BeginAnimation(OpacityProperty, null);
        Root.Opacity = 1;
        Clear(Wave, OpacityProperty); Wave.Opacity = 0;
        Clear(WaveScale, ScaleTransform.ScaleXProperty); WaveScale.ScaleX = 0;
        Clear(Glow, OpacityProperty); Glow.Opacity = 0;
        Clear(TopText, OpacityProperty); TopText.Opacity = 0;
        Clear(SubText, OpacityProperty); SubText.Opacity = 0;
        Clear(SubShift, TranslateTransform.YProperty); SubShift.Y = 10;
        Clear(Loader, OpacityProperty); Loader.Opacity = 0;
        Loader.Visibility = Visibility.Collapsed;
        LoadScale.ScaleX = 0;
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

    void PreloadVideo(bool forceDecode = false)
    {
        var path = Config.Current.BootVideoPath;
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return;
        if (string.Equals(_videoPath, path, StringComparison.OrdinalIgnoreCase) && Video.Source != null && _videoReady) return;
        try
        {
            var full = Path.GetFullPath(path);
            _videoReady = false;
            _videoPath = path;
            Video.Visibility = Visibility.Visible;
            Video.IsMuted = true;
            Video.Source = new Uri(full, UriKind.Absolute);
            if (forceDecode) Video.Play(); // zwingt Media Foundation, Frame 0 sofort vorab zu dekodieren -> bei MediaOpened pausiert
        }
        catch (Exception ex)
        {
            Config.Log(ex);
            DropVideo();
        }
    }

    /// <summary>
    /// Nach dem Intro gibt es das Video frei: geöffnet belegt es dauerhaft rund 100 MB. Kurz verzögert, damit das
    /// Aufräumen nicht in den Wechsel zum Desktop fällt. Beim nächsten Abspielen öffnet PlayVideo es außerhalb des Bildschirms neu.
    /// </summary>
    void ReleaseVideoLater()
    {
        if (Video.Source == null) return;
        if (_releaseTimer == null)
        {
            _releaseTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(3) };
            _releaseTimer.Tick += (_, _) =>
            {
                _releaseTimer.Stop();
                if (_playing) return;
                DropVideo();
                ContentHost.Background = Brushes.Black;
            };
        }
        _releaseTimer.Start();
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
