using System;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using WF = System.Windows.Forms;

namespace FancyEngine;

/// <summary>Sperrbildschirm mit Uhr und PIN-Eingabe.</summary>
public partial class LockWindow : Window
{
    readonly StringBuilder _pin = new();
    readonly DispatcherTimer _clock = new();
    readonly DispatcherTimer _backToClock = new() { Interval = TimeSpan.FromSeconds(30) };
    readonly DispatcherTimer _cooldownTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    readonly DispatcherTimer _videoWatchdog = new() { Interval = TimeSpan.FromMilliseconds(950) };
    bool _pinVisible, _allowClose, _busy;
    readonly bool _previewMode;
    readonly bool _hasVideo;
    readonly bool _muteVideo = Config.Current.LockVideoMuted || MusicEngine.Owns(MusicArea.Lock);
    readonly string? _videoPath;
    readonly System.Drawing.Rectangle _screen;
    readonly System.Windows.Media.Effects.BlurEffect? _videoBlur;
    WebVideoBackdropWindow? _webBackdrop;
    bool _usingWebVideo;
    bool _mediaElementReady;
    int _fails;
    DateTime _cooldownUntil;

    public event Action? Unlocked;

    static readonly Brush _dotStroke = Theme.Frozen(new SolidColorBrush(Color.FromArgb(0xB0, 0xFF, 0xFF, 0xFF)));

    public LockWindow(bool previewMode = false)
    {
        InitializeComponent();
        _previewMode = previewMode;
        var screen = Native.PrimaryScreenBounds();
        _screen = screen;

        var c = Theme.Accent;
        Fallback.Fill = Theme.Frozen(new LinearGradientBrush(Color.FromRgb((byte)(c.R / 3), (byte)(c.G / 3), (byte)(c.B / 3)), Colors.Black, 60));

        var mediaPath = WallpaperProvider.FindLockMediaPath();
        if (mediaPath != null && (WallpaperEngine.IsVideo(mediaPath) || mediaPath.EndsWith(".gif", StringComparison.OrdinalIgnoreCase)))
        {
            _hasVideo = true;
            _videoPath = System.IO.Path.GetFullPath(mediaPath);
            WallpaperSharp.Source = WallpaperProvider.GetSharp(screen.Width) ?? IconLoader.Thumbnail(mediaPath, 1920);
            _videoBlur = new System.Windows.Media.Effects.BlurEffect
            {
                Radius = 0,
                KernelType = System.Windows.Media.Effects.KernelType.Gaussian,
                RenderingBias = System.Windows.Media.Effects.RenderingBias.Performance
            };
            if (!WallpaperEngine.IsWebVideo(_videoPath))
            {
                WallpaperVideo.IsMuted = _muteVideo;
                WallpaperVideo.Volume = 1.0;
                try
                {
                    WallpaperVideo.Source = new Uri(_videoPath, UriKind.Absolute);
                }
                catch (Exception ex)
                {
                    Config.Log(ex);
                    SwitchToWebVideo();
                }
                WallpaperVideo.Visibility = Visibility.Visible;
                WallpaperVideo.MediaOpened += (_, _) =>
                {
                    if (_usingWebVideo) return;
                    try
                    {
                        WallpaperVideo.Play();
                        if (WallpaperVideo.NaturalVideoWidth > 0)
                        {
                            _mediaElementReady = true;
                            WallpaperVideo.Opacity = 1;
                        }
                    }
                    catch { SwitchToWebVideo(); }
                };
                WallpaperVideo.MediaEnded += (_, _) =>
                {
                    if (_usingWebVideo) return;
                    try { WallpaperVideo.Position = TimeSpan.Zero; WallpaperVideo.Play(); } catch { }
                };
                WallpaperVideo.MediaFailed += (_, e) =>
                {
                    Config.Log(e.ErrorException);
                    SwitchToWebVideo();
                };
                _videoWatchdog.Tick += (_, _) =>
                {
                    _videoWatchdog.Stop();
                    if (_usingWebVideo || _allowClose) return;
                    bool playing = _mediaElementReady && WallpaperVideo.NaturalVideoWidth > 0 && WallpaperVideo.Position > TimeSpan.Zero;
                    if (playing)
                    {
                        WallpaperVideo.Opacity = 1;
                        return;
                    }
                    SwitchToWebVideo();
                };
            }
        }
        else
        {
            WallpaperSharp.Source = WallpaperProvider.GetSharp(screen.Width);
            if (WallpaperSharp.Source != null)
            {
                // Echter Weichzeichner auf dem scharfen Bild – kein Pixelraster wie beim hochskalierten Mini-Bild
                WallpaperBlur.Source = WallpaperSharp.Source;
                WallpaperBlur.Effect = new System.Windows.Media.Effects.BlurEffect { Radius = 60, KernelType = System.Windows.Media.Effects.KernelType.Gaussian, RenderingBias = System.Windows.Media.Effects.RenderingBias.Performance };
            }
            else
            {
                WallpaperBlur.Source = WallpaperProvider.GetBlurred((double)screen.Width / Math.Max(1, screen.Height));
                WallpaperBlur.Opacity = 1;
            }
        }

        if (_previewMode)
            HintText.Text = "Vorschau – Klicken oder Esc zum Schließen";

        var hi = Color.FromRgb((byte)Math.Min(255, c.R + 40), (byte)Math.Min(255, c.G + 40), (byte)Math.Min(255, c.B + 40));
        var lo = Color.FromRgb((byte)(c.R * 0.55), (byte)(c.G * 0.55), (byte)(c.B * 0.55));
        AvatarDisc.Background = Theme.Frozen(new LinearGradientBrush(hi, lo, 45));

        var name = Environment.UserName;
        var initial = name.Length > 0 ? char.ToUpperInvariant(name[0]).ToString() : "?";
        AvatarText.Text = SmallAvatarText.Text = initial;
        UserText.Text = SmallUserText.Text = name;
        BrandText.Text = Txt.Spaced((Config.Current.Title ?? "").ToUpper());

        BuildKeypad();
        UpdateDots();
        UpdateClock();

        _clock.Tick += (_, _) => UpdateClock();
        _backToClock.Tick += (_, _) => HidePin();
        _cooldownTimer.Tick += (_, _) => UpdateCooldown();

        SourceInitialized += (_, _) => Native.PlaceOn(this, screen);
        Loaded += (_, _) =>
        {
            Native.PlaceOn(this, screen);
            if (_hasVideo && _videoPath != null)
            {
                if (WallpaperEngine.IsWebVideo(_videoPath))
                    SwitchToWebVideo();
                else
                {
                    try { WallpaperVideo.Play(); } catch (Exception ex) { Config.Log(ex); SwitchToWebVideo(); }
                    _videoWatchdog.Start();
                }
            }
            Root.BeginAnimation(OpacityProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(400)));
            Zoom(1.0, 1100);
            Keyboard.Focus(this);
        };
        Deactivated += (_, _) =>
        {
            if (!_allowClose && !_previewMode)
                Dispatcher.BeginInvoke(() =>
                {
                    Topmost = true;
                    Native.ForceForeground(this);
                    SyncWebBackdrop();
                }, DispatcherPriority.Background);
        };
        Closing += (_, e) => { if (!_allowClose && !_previewMode && !App.Exiting) e.Cancel = true; };
        Closed += (_, _) =>
        {
            _clock.Stop();
            _backToClock.Stop();
            _cooldownTimer.Stop();
            _videoWatchdog.Stop();
            if (_hasVideo)
            {
                try { WallpaperVideo.Stop(); WallpaperVideo.Close(); WallpaperVideo.Source = null; } catch { }
            }
            WallpaperSharp.Source = null;
            WallpaperBlur.Source = null;
            _webBackdrop?.CloseBackdrop();
            _webBackdrop = null;
        };
        PreviewKeyDown += OnKey;
        MouseDown += (_, _) =>
        {
            if (_previewMode) PreviewClose();
            else if (!Config.HasPin) UnlockWithoutPin();
            else ShowPin();
        };
    }

    // ---------- Uhr ----------
    void UpdateClock()
    {
        var now = DateTime.Now;
        DayText.FontFamily = TimeText.FontFamily = BrandText.FontFamily = Txt.Font;
        DayText.Text = Txt.Spaced(now.ToString("dddd, d. MMMM").ToUpper());
        TimeText.Text = now.ToString(Config.Current.Clock24h ? "HH:mm" : "h:mm");
        // Nur einmal pro Minute aufwachen statt jede Sekunde
        _clock.Interval = TimeSpan.FromSeconds(60 - now.Second) + TimeSpan.FromMilliseconds(50);
        _clock.Start();
    }

    // ---------- Ansichten ----------
    internal void PreviewPin() { ShowPin(); _backToClock.Stop(); }
    internal void PreviewClose() { _allowClose = true; Close(); }

    void ShowPin()
    {
        _backToClock.Stop(); _backToClock.Start();
        if (_pinVisible) return;
        _pinVisible = true;
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        ClockPanel.BeginAnimation(OpacityProperty, new DoubleAnimation(0, TimeSpan.FromMilliseconds(250)));
        ClockShift.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(-60, TimeSpan.FromMilliseconds(300)) { EasingFunction = ease });
        PinPanel.Visibility = Visibility.Visible;
        PinPanel.BeginAnimation(OpacityProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(300)) { BeginTime = TimeSpan.FromMilliseconds(100) });
        var pop = new DoubleAnimation(0.94, 1, TimeSpan.FromMilliseconds(380)) { EasingFunction = new BackEase { Amplitude = 0.35, EasingMode = EasingMode.EaseOut }, BeginTime = TimeSpan.FromMilliseconds(60) };
        CardScale.BeginAnimation(ScaleTransform.ScaleXProperty, pop);
        CardScale.BeginAnimation(ScaleTransform.ScaleYProperty, pop);
        SetBackdrop(true);
    }

    /// <summary>Nahtloser Wechsel auf GPU-beschleunigtes WebView2-HTML5-Video (für 4K60, HEVC, AV1, VP9, WebM).</summary>
    void SwitchToWebVideo()
    {
        if (_usingWebVideo || _allowClose || string.IsNullOrWhiteSpace(_videoPath)) return;
        _usingWebVideo = true;
        _videoWatchdog.Stop();
        WallpaperEngine.MarkWebVideo(_videoPath);
        try { WallpaperVideo.Stop(); WallpaperVideo.Close(); WallpaperVideo.Source = null; WallpaperVideo.Visibility = Visibility.Collapsed; } catch { }

        try
        {
            _webBackdrop = new WebVideoBackdropWindow();
            _webBackdrop.FirstFrameReady += () => Dispatcher.BeginInvoke(() =>
            {
                if (_allowClose) return;
                SyncWebBackdrop();
                var fadeOut = new DoubleAnimation(0, TimeSpan.FromMilliseconds(220));
                WallpaperLayer.BeginAnimation(OpacityProperty, fadeOut);
                Fallback.BeginAnimation(OpacityProperty, fadeOut);
            });
            _webBackdrop.Load(_videoPath, _muteVideo, autoplay: true);
            SyncWebBackdrop();
        }
        catch (Exception ex) { Config.Log(ex); }
    }

    void SyncWebBackdrop()
    {
        if (_webBackdrop == null || _allowClose) return;
        var hwnd = Native.Handle(this);
        if (hwnd == IntPtr.Zero) return;
        _webBackdrop.SyncToRect(_screen.X, _screen.Y, _screen.Width, _screen.Height, hwnd, cornerRadiusPx: 0, show: true);
    }

    /// <summary>Hintergrund weichzeichnen und abdunkeln (PIN) bzw. wieder scharf (Uhr).</summary>
    void SetBackdrop(bool soft)
    {
        var d = TimeSpan.FromMilliseconds(soft ? 350 : 450);
        if (_usingWebVideo && _webBackdrop != null)
        {
            _webBackdrop.SetBlur(soft ? 24 : 0, soft ? 1.04 : 1.0);
        }
        else if (_hasVideo && _videoBlur != null)
        {
            if (soft)
            {
                WallpaperVideo.Effect = _videoBlur;
                _videoBlur.BeginAnimation(System.Windows.Media.Effects.BlurEffect.RadiusProperty, new DoubleAnimation(42, d));
            }
            else
            {
                var clear = new DoubleAnimation(0, d);
                clear.Completed += (_, _) => { if (!_pinVisible) WallpaperVideo.Effect = null; };
                _videoBlur.BeginAnimation(System.Windows.Media.Effects.BlurEffect.RadiusProperty, clear);
            }
        }
        else if (WallpaperSharp.Source != null)
            WallpaperBlur.BeginAnimation(OpacityProperty, new DoubleAnimation(soft ? 1 : 0, d));
        Dim.BeginAnimation(OpacityProperty, new DoubleAnimation(soft ? 0.36 : 0, d));
        if (!_usingWebVideo) Zoom(soft ? 1.04 : 1.0, soft ? 500 : 600);
    }

    void UnlockWithoutPin()
    {
        if (_allowClose) return;
        _allowClose = true;
        _backToClock.Stop();
        _webBackdrop?.PauseAndHide();
        var fade = new DoubleAnimation(0, TimeSpan.FromMilliseconds(160)) { EasingFunction = new CubicEase() };
        fade.Completed += (_, _) => { Unlocked?.Invoke(); Close(); };
        Root.BeginAnimation(OpacityProperty, fade);
    }

    void Zoom(double to, int ms)
    {
        var a = new DoubleAnimation(to, TimeSpan.FromMilliseconds(ms)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } };
        WallScale.BeginAnimation(ScaleTransform.ScaleXProperty, a);
        WallScale.BeginAnimation(ScaleTransform.ScaleYProperty, a);
    }

    void HidePin()
    {
        _backToClock.Stop();
        if (!_pinVisible) return;
        _pinVisible = false;
        _pin.Clear();
        UpdateDots();
        if (DateTime.Now >= _cooldownUntil) Message.Text = "";
        var hide = new DoubleAnimation(0, TimeSpan.FromMilliseconds(200));
        hide.Completed += (_, _) => { if (!_pinVisible) PinPanel.Visibility = Visibility.Collapsed; };
        PinPanel.BeginAnimation(OpacityProperty, hide);
        ClockPanel.BeginAnimation(OpacityProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(300)));
        ClockShift.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(0, TimeSpan.FromMilliseconds(300)) { EasingFunction = new CubicEase() });
        SetBackdrop(false);
    }

    // ---------- Eingabe ----------
    void OnKey(object sender, KeyEventArgs e)
    {
        e.Handled = true;
        if (_previewMode)
        {
            PreviewClose();
            return;
        }
        if (!Config.HasPin)
        {
            UnlockWithoutPin();
            return;
        }
        int digit = e.Key switch
        {
            >= Key.D0 and <= Key.D9 => e.Key - Key.D0,
            >= Key.NumPad0 and <= Key.NumPad9 => e.Key - Key.NumPad0,
            _ => -1
        };

        if (!_pinVisible)
        {
            ShowPin();
            if (digit >= 0) Append(digit);
            return;
        }

        _backToClock.Stop(); _backToClock.Start();
        if (e.Key == Key.Escape) HidePin();
        else if (e.Key == Key.Back) Backspace();
        else if (e.Key == Key.Enter) _ = Submit();
        else if (digit >= 0) Append(digit);
    }

    void BuildKeypad()
    {
        var style = (Style)FindResource("KeyButton");
        var iconFont = (FontFamily)FindResource("IconFont");
        foreach (var k in new[] { "1", "2", "3", "4", "5", "6", "7", "8", "9", "back", "0", "ok" })
        {
            var b = new Button { Style = style };
            switch (k)
            {
                case "back":
                    b.Content = ""; b.FontFamily = iconFont; b.FontSize = 20;
                    b.Background = Brushes.Transparent; b.BorderBrush = Brushes.Transparent;
                    b.Click += (_, _) => Backspace();
                    break;
                case "ok":
                    b.Content = ""; b.FontFamily = iconFont; b.FontSize = 20;
                    b.SetResourceReference(BackgroundProperty, "AccentSoftBrush"); b.BorderBrush = Brushes.Transparent;
                    b.Click += (_, _) => _ = Submit();
                    break;
                default:
                    int d = k[0] - '0';
                    b.Content = k;
                    b.Click += (_, _) => Append(d);
                    break;
            }
            Keypad.Children.Add(b);
        }
    }

    void Append(int digit)
    {
        _backToClock.Stop(); _backToClock.Start();
        if (_busy || DateTime.Now < _cooldownUntil || _pin.Length >= 12) return;
        _pin.Append((char)('0' + digit));
        if (Message.Text.Length > 0 && DateTime.Now >= _cooldownUntil) Message.Text = "";
        UpdateDots();
        int len = Config.Current.PinLength;
        if (len > 0 && _pin.Length == len) _ = Submit();
    }

    void Backspace()
    {
        if (_busy || _pin.Length == 0) return;
        _pin.Length--;
        UpdateDots();
    }

    void UpdateDots()
    {
        Dots.Children.Clear();
        int slots = Math.Max(Math.Max(Config.Current.PinLength, _pin.Length), 4);
        for (int i = 0; i < slots; i++)
        {
            bool filled = i < _pin.Length;
            var dot = new Ellipse
            {
                Width = 13, Height = 13, Margin = new Thickness(8, 0, 8, 0),
                Stroke = filled ? Brushes.Transparent : _dotStroke, StrokeThickness = 1.5,
                Fill = filled ? (Brush)FindResource("AccentBrush") : Brushes.Transparent,
                RenderTransformOrigin = new Point(0.5, 0.5)
            };
            if (filled && i == _pin.Length - 1)
            {
                var st = new ScaleTransform();
                dot.RenderTransform = st;
                var pop = new DoubleAnimation(0.4, 1, TimeSpan.FromMilliseconds(220)) { EasingFunction = new BackEase { Amplitude = 0.6, EasingMode = EasingMode.EaseOut } };
                st.BeginAnimation(ScaleTransform.ScaleXProperty, pop);
                st.BeginAnimation(ScaleTransform.ScaleYProperty, pop);
            }
            Dots.Children.Add(dot);
        }
    }

    async Task Submit()
    {
        if (_busy || _pin.Length == 0 || DateTime.Now < _cooldownUntil) return;
        _busy = true;
        bool ok = false;
        try
        {
            var attempt = _pin.ToString();
            ok = await Task.Run(() => Config.VerifyPin(attempt)); // Hash-Berechnung blockiert die Animation nicht

            if (ok)
            {
                _allowClose = true;
                _backToClock.Stop();
                _webBackdrop?.PauseAndHide();
                var fade = new DoubleAnimation(0, TimeSpan.FromMilliseconds(140)) { EasingFunction = new CubicEase() };
                fade.Completed += (_, _) => { Unlocked?.Invoke(); Close(); };
                Root.BeginAnimation(OpacityProperty, fade);
                return;
            }

            _busy = false;
            _fails++;
            _pin.Clear();
            UpdateDots();
            Shake();
            if (_fails % 5 == 0)
            {
                _cooldownUntil = DateTime.Now.AddSeconds(30 * (_fails / 5));
                UpdateCooldown();
                _cooldownTimer.Start();
            }
            else Message.Text = "Falsche PIN";
        }
        catch (Exception ex)
        {
            Config.Log(ex);
            _busy = false;
        }
    }

    void UpdateCooldown()
    {
        var left = _cooldownUntil - DateTime.Now;
        if (left <= TimeSpan.Zero)
        {
            _cooldownTimer.Stop();
            Message.Text = "";
            return;
        }
        Message.Text = $"Zu viele Versuche – bitte {Math.Ceiling(left.TotalSeconds)} s warten";
    }

    void Shake()
    {
        var a = new DoubleAnimationUsingKeyFrames { Duration = TimeSpan.FromMilliseconds(420) };
        double[] xs = { -14, 12, -9, 7, -4, 0 };
        for (int i = 0; i < xs.Length; i++)
            a.KeyFrames.Add(new EasingDoubleKeyFrame(xs[i], KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(70 * (i + 1)))));
        DotsShift.BeginAnimation(TranslateTransform.XProperty, a);
    }
}

/// <summary>Schwarze Abdeckung für weitere Monitore, solange gesperrt ist.</summary>
public sealed class BlackoutWindow : Window
{
    public BlackoutWindow(System.Drawing.Rectangle bounds)
    {
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        Background = Brushes.Black;
        SourceInitialized += (_, _) =>
        {
            Native.AddExStyle(this, Native.WS_EX_NOACTIVATE | Native.WS_EX_TOOLWINDOW);
            Native.PlaceOn(this, bounds);
        };
        Loaded += (_, _) => Native.PlaceOn(this, bounds);
    }
}
