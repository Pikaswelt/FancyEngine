using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace FancyEngine;

/// <summary>Auswahl zwischen Standard und Performance mit gemessenem Speichervergleich.</summary>
public partial class EngineModeWindow : Window
{
    static readonly (string Name, bool InPerformance)[] Parts =
    [
        ("Widgets", true), ("Dock", true), ("Desktop-Icons", true), ("Video-Hintergrund", true),
        ("Taskleiste", false), ("Startmenü", false), ("RGB", false), ("Sperrbildschirm", false),
    ];
    static readonly Brush Text = Theme.Frozen(new SolidColorBrush(Color.FromRgb(0xEE, 0xF3, 0xF8)));
    static readonly Brush Muted = Theme.Frozen(new SolidColorBrush(Color.FromRgb(0x8C, 0x98, 0xA7)));
    static readonly Brush Edge = Theme.Frozen(new SolidColorBrush(Color.FromRgb(0x2A, 0x33, 0x40)));

    static readonly DependencyProperty ShownMbProperty = DependencyProperty.Register("ShownMb", typeof(double), typeof(EngineModeWindow),
        new PropertyMetadata(0.0, (d, e) => ((EngineModeWindow)d).Number.Text = $"{(double)e.NewValue:N0}"));

    readonly DispatcherTimer _measure = new(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(1) };
    string _selected = EngineModes.Current;

    public EngineModeWindow()
    {
        InitializeComponent();
        FailText.Visibility = EngineModes.StartFailed ? Visibility.Visible : Visibility.Collapsed;
        // Auf hellen Akzentfarben ist weiße Schrift nicht lesbar
        var a = Theme.Accent;
        GoText.Foreground = 0.299 * a.R + 0.587 * a.G + 0.114 * a.B > 140 ? Theme.Frozen(new SolidColorBrush(Color.FromRgb(0x06, 0x16, 0x1E))) : Brushes.White;

        (_selected == EngineModeRules.Performance ? PerformanceBtn : StandardBtn).IsChecked = true;
        StandardBtn.Checked += (_, _) => Select(EngineModeRules.Standard);
        PerformanceBtn.Checked += (_, _) => Select(EngineModeRules.Performance);
        GoBtn.Click += (_, _) => { var mode = _selected; Close(); EngineModes.Switch(mode); };
        CloseBtn.Click += (_, _) => Close();
        KeyDown += (_, e) => { if (e.Key == Key.Escape) Close(); };
        MouseLeftButtonDown += (_, e) => { if (e.ButtonState == MouseButtonState.Pressed) DragMove(); };
        _measure.Tick += (_, _) => Update(animate: false);
        Loaded += (_, _) => { Update(animate: false); _measure.Start(); };
        Closed += (_, _) => _measure.Stop();
        ShowFeatures();
    }

    void Select(string mode)
    {
        _selected = mode;
        ShowFeatures();
        Update(animate: true);
    }

    void ShowFeatures()
    {
        bool performance = _selected == EngineModeRules.Performance;
        Features.Children.Clear();
        foreach (var (name, inPerformance) in Parts)
        {
            bool on = !performance || inPerformance;
            Features.Children.Add(new Border
            {
                CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1), BorderBrush = Edge,
                Padding = new Thickness(11, 5, 11, 6), Margin = new Thickness(4),
                Child = new TextBlock { Text = (on ? "✓  " : "–  ") + name, FontSize = 13, Foreground = on ? Text : Muted }
            });
        }
        Note.Text = performance
            ? "Nur im Standard-Modus: Startmenü, RGB, PIN-Sperre, Fenstereffekte, Discord- und Store-Widgets sowie Web-, Szenen- und YouTube-Hintergründe. Die Taskleiste ist hier die von Windows."
            : "Alle Funktionen stehen zur Verfügung.";
        GoText.Text = _selected == EngineModes.Current
            ? (performance ? "Bei Performance bleiben" : "Bei Standard bleiben")
            : (performance ? "Zu Performance wechseln" : "Zu Standard wechseln");
    }

    void Update(bool animate)
    {
        var current = EngineModes.Current;
        int live = EngineModes.MeasureMb(current);
        var saved = Config.Current.EngineMemory;
        var standard = EngineModeRules.Memory(EngineModeRules.Standard, current, live, saved);
        var performance = EngineModeRules.Memory(EngineModeRules.Performance, current, live, saved);
        bool perf = _selected == EngineModeRules.Performance;
        var (mine, other) = perf ? (performance, standard) : (standard, performance);

        Difference.Text = EngineModeRules.Difference(mine.Mb, other.Mb) + (perf ? " als im Standard-Modus" : " als im Performance-Modus");
        StandardText.Text = $"{standard.Mb:N0} MB, {standard.Source}";
        PerformanceText.Text = $"{performance.Mb:N0} MB, {performance.Source}";

        double max = Math.Max(standard.Mb, performance.Mb);
        void Bar(Border bar, int mb, bool on)
        {
            bar.Width = Math.Max(9, ((FrameworkElement)bar.Parent).ActualWidth * mb / max);
            if (on) bar.SetResourceReference(Border.BackgroundProperty, "AccentBrush");
            else bar.Background = Muted;
        }
        UpdateLayout(); // Textbreiten bestimmen die Balkenlänge
        Bar(StandardBar, standard.Mb, !perf);
        Bar(PerformanceBar, performance.Mb, perf);

        if (animate && SystemParameters.ClientAreaAnimation)
            BeginAnimation(ShownMbProperty, new DoubleAnimation(mine.Mb, TimeSpan.FromMilliseconds(380)) { EasingFunction = new CubicEase() });
        else
        {
            BeginAnimation(ShownMbProperty, null);
            SetValue(ShownMbProperty, (double)mine.Mb);
        }
    }
}
