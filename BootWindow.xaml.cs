using System;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using WF = System.Windows.Forms;

namespace NovaShell;

/// <summary>Start-Animation (eigenes Video oder eingebaute Animation). Taste/Klick überspringt.</summary>
public partial class BootWindow : Window
{
    bool _finishing;
    readonly DispatcherTimer _end = new() { Interval = TimeSpan.FromSeconds(3.6) };

    public BootWindow()
    {
        InitializeComponent();
        TitleText.Text = Config.Current.Title;
        SubText.Text = $"Willkommen zurück, {Environment.UserName}";

        var c = Theme.Accent;
        Glow.Fill = Theme.Frozen(new RadialGradientBrush(Color.FromArgb(0x70, c.R, c.G, c.B), Color.FromArgb(0, c.R, c.G, c.B)));

        SourceInitialized += (_, _) => Native.PlaceOn(this, WF.Screen.PrimaryScreen!.Bounds);
        Loaded += (_, _) => { Native.PlaceOn(this, WF.Screen.PrimaryScreen!.Bounds); Start(); };
        PreviewKeyDown += (_, _) => Finish();
        PreviewMouseDown += (_, _) => Finish();
        _end.Tick += (_, _) => Finish();
    }

    void Start()
    {
        var video = Config.Current.BootVideoPath;
        if (!string.IsNullOrWhiteSpace(video) && File.Exists(video))
        {
            Anim.Visibility = Visibility.Collapsed;
            Video.Visibility = Visibility.Visible;
            Video.MediaEnded += (_, _) => Finish();
            Video.MediaFailed += (_, _) =>
            {
                Video.Visibility = Visibility.Collapsed;
                Anim.Visibility = Visibility.Visible;
                PlayIntro();
            };
            Video.Source = new Uri(video);
            Video.Play();
            return;
        }
        PlayIntro();
    }

    void PlayIntro()
    {
        var spin1 = new DoubleAnimation(0, 360, TimeSpan.FromSeconds(1.6)) { RepeatBehavior = RepeatBehavior.Forever };
        var spin2 = new DoubleAnimation(360, 0, TimeSpan.FromSeconds(2.6)) { RepeatBehavior = RepeatBehavior.Forever };
        Timeline.SetDesiredFrameRate(spin1, 60);
        Timeline.SetDesiredFrameRate(spin2, 60);
        Ring1Rot.BeginAnimation(RotateTransform.AngleProperty, spin1);
        Ring2Rot.BeginAnimation(RotateTransform.AngleProperty, spin2);

        var back = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.4 };
        Rings.BeginAnimation(OpacityProperty, A(0, 1, 0, 0.6));
        RingsScale.BeginAnimation(ScaleTransform.ScaleXProperty, A(0.6, 1, 0, 0.8, back));
        RingsScale.BeginAnimation(ScaleTransform.ScaleYProperty, A(0.6, 1, 0, 0.8, back));
        Glow.BeginAnimation(OpacityProperty, A(0, 1, 0.1, 1.4));
        TitleText.BeginAnimation(OpacityProperty, A(0, 1, 0.5, 0.7));
        TitleShift.BeginAnimation(TranslateTransform.YProperty, A(24, 0, 0.5, 0.8));
        SubText.BeginAnimation(OpacityProperty, A(0, 1, 1.1, 0.6));
        Bar.BeginAnimation(WidthProperty, A(0, 220, 0.2, 3.2, new QuadraticEase { EasingMode = EasingMode.EaseInOut }));
        _end.Start();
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

    void Finish()
    {
        if (_finishing) return;
        _finishing = true;
        _end.Stop();
        var fade = new DoubleAnimation(0, TimeSpan.FromMilliseconds(450)) { EasingFunction = new CubicEase() };
        fade.Completed += (_, _) =>
        {
            Video.Stop();
            Video.Close();
            Close();
        };
        Root.BeginAnimation(OpacityProperty, fade);
    }
}
