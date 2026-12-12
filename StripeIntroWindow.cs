using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using WF = System.Windows.Forms;

namespace FancyEngine;

/// <summary>
/// Cinematische Streifen-Opening-Animation: Ein leuchtender dunkler Glas-Streifen mit Akzent-Lichtkanten
/// fegt über den Bildschirm, zeigt das FancyEngine-Logo mit Lichtreflex und zieht elegant wieder weg –
/// dahinter ist der komplette FancyEngine-Desktop sofort aktiv. 100 % GPU-beschleunigt, 0 ms Blackscreen.
/// </summary>
public sealed class StripeIntroWindow : Window
{
    readonly Border _backdrop = new() { Opacity = 0 };
    readonly Grid _stripeHost = new() { Height = 216, VerticalAlignment = VerticalAlignment.Center, ClipToBounds = false };
    readonly TranslateTransform _stripeSlide = new();
    readonly Border _badge = new();
    readonly ScaleTransform _badgeScale = new(0.76, 0.76);
    readonly StackPanel _textStack = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(24, 0, 0, 0), Opacity = 0 };
    readonly TranslateTransform _textSlide = new(28, 0);
    readonly Rectangle _sheen = new() { Width = 140, Opacity = 0, IsHitTestVisible = false };
    readonly TranslateTransform _sheenMove = new();

    bool _finishing, _closed;
    public event Action? Done;

    public StripeIntroWindow()
    {
        Title = "FancyEngine Opening";
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        Cursor = System.Windows.Input.Cursors.None;

        var accent = Theme.Accent;
        var accentHi = Color.FromRgb(
            (byte)Math.Min(255, accent.R + (255 - accent.R) * 0.45),
            (byte)Math.Min(255, accent.G + (255 - accent.G) * 0.45),
            (byte)Math.Min(255, accent.B + (255 - accent.B) * 0.45));

        // Dezenter dunkler Schleier, damit der Desktop leicht durchscheint und der Streifen maximal knallt
        _backdrop.Background = Theme.Frozen(new RadialGradientBrush(
            new GradientStopCollection
            {
                new(Color.FromArgb(0xB8, (byte)(0x0C + accent.R * 0.08), (byte)(0x0A + accent.G * 0.08), (byte)(0x16 + accent.B * 0.08)), 0),
                new(Color.FromArgb(0xD6, 0x06, 0x06, 0x0C), 1)
            }));

        // Leuchtende obere & untere Laser-Kante des Streifens
        Brush LaserLine() => Theme.Frozen(new LinearGradientBrush(
            new GradientStopCollection
            {
                new(Color.FromArgb(0x00, accent.R, accent.G, accent.B), 0),
                new(Color.FromArgb(0xCC, accent.R, accent.G, accent.B), 0.2),
                new(Color.FromArgb(0xFF, accentHi.R, accentHi.G, accentHi.B), 0.5),
                new(Color.FromArgb(0xCC, accent.R, accent.G, accent.B), 0.8),
                new(Color.FromArgb(0x00, accent.R, accent.G, accent.B), 1),
            }, new Point(0, 0), new Point(1, 0)));

        var stripeFill = Theme.Frozen(new LinearGradientBrush(
            new GradientStopCollection
            {
                new(Color.FromArgb(0xEC, 0x0B, 0x0A, 0x13), 0),
                new(Color.FromArgb(0xF6, (byte)(0x14 + accent.R * 0.12), (byte)(0x11 + accent.G * 0.12), (byte)(0x22 + accent.B * 0.12)), 0.5),
                new(Color.FromArgb(0xEC, 0x0B, 0x0A, 0x13), 1),
            }, new Point(0, 0), new Point(1, 0)));

        var glowEllipse = new Ellipse
        {
            Width = 680, Height = 260, IsHitTestVisible = false, Opacity = 0.34,
            Fill = Theme.Frozen(new RadialGradientBrush(accent, Color.FromArgb(0, accent.R, accent.G, accent.B)))
        };

        // FancyEngine "F"-Emblem
        _badge.Width = 68;
        _badge.Height = 68;
        _badge.CornerRadius = new CornerRadius(19);
        _badge.BorderThickness = new Thickness(1.2);
        _badge.BorderBrush = Theme.Frozen(new LinearGradientBrush(
            Color.FromArgb(0xB0, 0xFF, 0xFF, 0xFF), Color.FromArgb(0x28, 0xFF, 0xFF, 0xFF), 45));
        _badge.Background = Theme.Frozen(new LinearGradientBrush(accentHi, accent, 45));
        _badge.RenderTransformOrigin = new Point(0.5, 0.5);
        _badge.RenderTransform = _badgeScale;
        _badge.Opacity = 0;
        _badge.Effect = new DropShadowEffect { Color = accent, BlurRadius = 26, ShadowDepth = 0, Opacity = 0.72 };
        _badge.Child = new TextBlock
        {
            Text = "F", Foreground = Brushes.White, FontSize = 35, FontWeight = FontWeights.Bold,
            FontFamily = Txt.Font, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
        };

        // Wortmarke + Untertitel
        var title = string.IsNullOrWhiteSpace(Config.Current.Title) ? "FANCYENGINE" : Config.Current.Title.Trim().ToUpperInvariant();
        var sub = Txt.Expand(Config.Current.BootSubtitle ?? "");
        if (string.IsNullOrWhiteSpace(sub)) sub = "DESKTOP EXPERIENCE";

        _textStack.RenderTransform = _textSlide;
        _textStack.Children.Add(new TextBlock
        {
            Text = Txt.Spaced(title, "  "),
            FontFamily = Txt.Font,
            FontSize = 34,
            FontWeight = FontWeights.Light,
            Foreground = Brushes.White,
            Effect = new DropShadowEffect { BlurRadius = 14, ShadowDepth = 0, Opacity = 0.55 }
        });
        _textStack.Children.Add(new TextBlock
        {
            Text = Txt.Spaced(sub.ToUpperInvariant()),
            FontFamily = Txt.Font,
            FontSize = 11.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = Theme.Frozen(new SolidColorBrush(Color.FromArgb(0xC8, accentHi.R, accentHi.G, accentHi.B))),
            Margin = new Thickness(2, 6, 0, 0)
        });

        var lockup = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { _badge, _textStack }
        };

        // Schräger Lichtreflex, der über Streifen & Logo wischt
        _sheen.Fill = Theme.Frozen(new LinearGradientBrush(
            new GradientStopCollection
            {
                new(Color.FromArgb(0x00, 0xFF, 0xFF, 0xFF), 0),
                new(Color.FromArgb(0x2E, 0xFF, 0xFF, 0xFF), 0.5),
                new(Color.FromArgb(0x00, 0xFF, 0xFF, 0xFF), 1),
            }, new Point(0, 0), new Point(1, 0)));
        _sheen.RenderTransform = new TransformGroup
        {
            Children = { new SkewTransform(-22, 0), _sheenMove }
        };

        var bandInner = new Grid { ClipToBounds = true, Background = stripeFill };
        bandInner.Children.Add(glowEllipse);
        bandInner.Children.Add(lockup);
        bandInner.Children.Add(_sheen);

        var topLine = new Border { Height = 2, VerticalAlignment = VerticalAlignment.Top, Background = LaserLine() };
        var botLine = new Border { Height = 2, VerticalAlignment = VerticalAlignment.Bottom, Background = LaserLine() };

        var bandContainer = new Grid
        {
            Effect = new DropShadowEffect { BlurRadius = 38, ShadowDepth = 0, Opacity = 0.72 },
            Children = { bandInner, topLine, botLine }
        };

        _stripeHost.RenderTransform = _stripeSlide;
        _stripeHost.Children.Add(bandContainer);

        Content = new Grid { Children = { _backdrop, _stripeHost } };

        PreviewKeyDown += (_, _) => FinishNow();
        PreviewMouseDown += (_, _) => FinishNow();
        Closed += (_, _) => { _closed = true; FinishNow(); };
    }

    public void Play()
    {
        var scr = Native.PrimaryScreenBounds();
        Show();
        Native.PlaceOn(this, scr, topmost: true);
        UpdateLayout();

        double w = ActualWidth > 100 ? ActualWidth : SystemParameters.PrimaryScreenWidth;
        double h = ActualHeight > 100 ? ActualHeight : SystemParameters.PrimaryScreenHeight;
        string dir = (Config.Current.BootWipeDirection ?? "left").Trim().ToLowerInvariant();
        double speedScale = Math.Clamp(Config.Current.BootWipeSeconds, 0.2, 2.0) / 0.72;
        double slideInDur = Math.Clamp(0.44 * speedScale, 0.16, 1.4);
        double slideOutDur = Math.Clamp(0.46 * speedScale, 0.16, 1.4);

        var (enterFrom, exitTo, useY) = dir switch
        {
            "right" => (w + 80, -w - 100, false),
            "top" => (-h * 0.65 - 120, h * 0.65 + 140, true),
            "bottom" => (h * 0.65 + 120, -h * 0.65 - 140, true),
            _ => (-w - 80, w + 100, false)
        };

        _stripeSlide.X = useY ? 0 : enterFrom;
        _stripeSlide.Y = useY ? enterFrom : 0;
        _sheenMove.X = -w * 0.55;

        var easeOut = new QuarticEase { EasingMode = EasingMode.EaseOut };
        var easeIn = new QuarticEase { EasingMode = EasingMode.EaseIn };
        var popOut = new BackEase { Amplitude = 0.35, EasingMode = EasingMode.EaseOut };

        // 1) Hintergrund sanft abdunkeln (0.00 -> 0.24 s)
        _backdrop.BeginAnimation(OpacityProperty, Anim(0, 1, 0.0, 0.24, easeOut));

        // 2) Streifen fegt in die Mitte
        if (Config.Current.BootWipeEnabled)
            _stripeSlide.BeginAnimation(useY ? TranslateTransform.YProperty : TranslateTransform.XProperty,
                Anim(enterFrom, 0, 0.04, slideInDur, easeOut));
        else
        {
            _stripeSlide.X = 0;
            _stripeSlide.Y = 0;
            _stripeHost.BeginAnimation(OpacityProperty, Anim(0, 1, 0.0, 0.22, easeOut));
        }

        // 3) Logo-Badge & Schriftzug erscheinen sauber
        _badge.BeginAnimation(OpacityProperty, Anim(0, 1, 0.28, 0.30, easeOut));
        _badgeScale.BeginAnimation(ScaleTransform.ScaleXProperty, Anim(0.74, 1, 0.28, 0.42, popOut));
        _badgeScale.BeginAnimation(ScaleTransform.ScaleYProperty, Anim(0.74, 1, 0.28, 0.42, popOut));

        _textStack.BeginAnimation(OpacityProperty, Anim(0, 1, 0.36, 0.34, easeOut));
        _textSlide.BeginAnimation(TranslateTransform.XProperty, Anim(28, 0, 0.36, 0.42, easeOut));

        // 4) Edler Lichtreflex wischt über das Logo
        _sheen.BeginAnimation(OpacityProperty, Anim(1, 1, 0.62, 0.50));
        _sheenMove.BeginAnimation(TranslateTransform.XProperty, Anim(-w * 0.55, w * 0.55, 0.62, 0.50, new CubicEase { EasingMode = EasingMode.EaseInOut }));

        // 5) Streifen zieht wieder raus & enthüllt FancyEngine
        double exitBegin = Math.Max(1.10, 0.88 + slideInDur);
        if (Config.Current.BootWipeEnabled)
        {
            var exit = Anim(0, exitTo, exitBegin, slideOutDur, easeIn);
            exit.Completed += (_, _) => FinishNow();
            _stripeSlide.BeginAnimation(useY ? TranslateTransform.YProperty : TranslateTransform.XProperty, exit);
        }
        else
        {
            var fadeOut = Anim(1, 0, exitBegin, 0.34, easeIn);
            fadeOut.Completed += (_, _) => FinishNow();
            _stripeHost.BeginAnimation(OpacityProperty, fadeOut);
        }
        _backdrop.BeginAnimation(OpacityProperty, Anim(1, 0, exitBegin + 0.06, 0.36, easeIn));
    }

    static DoubleAnimation Anim(double from, double to, double beginSec, double durSec, IEasingFunction? ease = null)
    {
        var a = new DoubleAnimation(from, to, TimeSpan.FromSeconds(durSec))
        {
            BeginTime = TimeSpan.FromSeconds(beginSec),
            EasingFunction = ease
        };
        Timeline.SetDesiredFrameRate(a, 60);
        return a;
    }

    void FinishNow()
    {
        if (_finishing) return;
        _finishing = true;
        if (!_closed)
        {
            try { Close(); } catch { }
        }
        Done?.Invoke();
    }
}
