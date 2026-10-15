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
    bool _pinVisible, _allowClose, _busy;
    int _fails;
    DateTime _cooldownUntil;

    public event Action? Unlocked;

    public LockWindow()
    {
        InitializeComponent();
        var screen = WF.Screen.PrimaryScreen!.Bounds;

        var c = Theme.Accent;
        Fallback.Fill = Theme.Frozen(new LinearGradientBrush(Color.FromRgb((byte)(c.R / 3), (byte)(c.G / 3), (byte)(c.B / 3)), Colors.Black, 60));
        Wallpaper.Source = WallpaperProvider.GetBlurred((double)screen.Width / screen.Height);

        var name = Environment.UserName;
        AvatarText.Text = name.Length > 0 ? char.ToUpperInvariant(name[0]).ToString() : "?";
        UserText.Text = name;
        BrandText.Text = Config.Current.Title;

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
            Root.BeginAnimation(OpacityProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(400)));
            Keyboard.Focus(this);
        };
        Deactivated += (_, _) =>
        {
            if (!_allowClose)
                Dispatcher.BeginInvoke(() => { Topmost = true; Native.ForceForeground(this); }, DispatcherPriority.Background);
        };
        Closing += (_, e) => { if (!_allowClose && !App.Exiting) e.Cancel = true; };
        Closed += (_, _) => { _clock.Stop(); _backToClock.Stop(); _cooldownTimer.Stop(); };
        PreviewKeyDown += OnKey;
        MouseDown += (_, _) => ShowPin();
    }

    // ---------- Uhr ----------
    void UpdateClock()
    {
        var now = DateTime.Now;
        DayText.FontFamily = TimeText.FontFamily = DateText.FontFamily = Txt.Font;
        DayText.Text = Txt.Spaced(now.ToString("dddd").ToUpper(), "  ");
        TimeText.Text = now.ToString(Config.Current.Clock24h ? "HH:mm" : "h:mm");
        DateText.Text = Txt.Spaced(now.ToString("d. MMMM yyyy").ToUpper());
        // Nur einmal pro Minute aufwachen statt jede Sekunde
        _clock.Interval = TimeSpan.FromSeconds(60 - now.Second) + TimeSpan.FromMilliseconds(50);
        _clock.Start();
    }

    // ---------- Ansichten ----------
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
    }

    // ---------- Eingabe ----------
    void OnKey(object sender, KeyEventArgs e)
    {
        e.Handled = true;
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
                    b.Click += (_, _) => Backspace();
                    break;
                case "ok":
                    b.Content = ""; b.FontFamily = iconFont; b.FontSize = 20;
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
            Dots.Children.Add(new Ellipse
            {
                Width = 14, Height = 14, Margin = new Thickness(7, 0, 7, 0),
                Stroke = Brushes.White, StrokeThickness = 1.5,
                Fill = i < _pin.Length ? Brushes.White : Brushes.Transparent
            });
        }
    }

    async Task Submit()
    {
        if (_busy || _pin.Length == 0 || DateTime.Now < _cooldownUntil) return;
        _busy = true;
        var attempt = _pin.ToString();
        bool ok = await Task.Run(() => Config.VerifyPin(attempt)); // Hash-Berechnung blockiert die Animation nicht
        _busy = false;

        if (ok)
        {
            _allowClose = true;
            _backToClock.Stop();
            var fade = new DoubleAnimation(0, TimeSpan.FromMilliseconds(140)) { EasingFunction = new CubicEase() };
            fade.Completed += (_, _) => { Unlocked?.Invoke(); Close(); };
            Root.BeginAnimation(OpacityProperty, fade);
            return;
        }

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
