using System;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace FancyEngine;

/// <summary>
/// Release-Countdown mit eigenem Wallpaper als Hintergrund (z. B. Silver Palace).
/// Titel, Datum und Bild kommen aus den Einstellungen (Desktop → Release-Countdown).
/// </summary>
public sealed class CountdownWidget : WidgetWindow
{
    const double CardWidth = 420, CardHeight = 236;

    static readonly Brush CellFill = Theme.Frozen(new SolidColorBrush(Color.FromArgb(0x62, 0x10, 0x0C, 0x1A)));
    static readonly Brush CellEdge = Theme.Frozen(new SolidColorBrush(Color.FromArgb(0x36, 0xFF, 0xFF, 0xFF)));
    static readonly Brush ShadeBrush = Theme.Frozen(new LinearGradientBrush(new GradientStopCollection
    {
        new(Color.FromArgb(0x10, 0, 0, 0), 0),
        new(Color.FromArgb(0x40, 0x08, 0x05, 0x10), 0.45),
        new(Color.FromArgb(0xE0, 0x08, 0x05, 0x10), 1),
    }, new Point(0, 0), new Point(0, 1)));

    readonly Border _card = new()
    {
        Width = CardWidth, Height = CardHeight, Margin = new Thickness(32, 26, 32, 36), CornerRadius = new CornerRadius(20),
        BorderBrush = InfoCard.GlassEdge, BorderThickness = new Thickness(1), ClipToBounds = true,
        Effect = InfoCard.CardShadow,
    };
    readonly Border _image = new() { CornerRadius = new CornerRadius(19) };
    readonly Border _shade = new() { CornerRadius = new CornerRadius(19), Background = ShadeBrush };
    readonly Border _chip = new() { CornerRadius = new CornerRadius(10), Padding = new Thickness(10, 3, 10, 4), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
    readonly TextBlock _chipText = new() { FontSize = 9.5, FontWeight = FontWeights.Bold, Foreground = Brushes.White };
    readonly TextBlock _title = new() { FontSize = 26, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White, TextTrimming = TextTrimming.CharacterEllipsis };
    readonly TextBlock _date = new() { FontSize = 12, Foreground = InfoCard.Dim, Margin = new Thickness(0, 1, 0, 10) };
    readonly StackPanel _units = new() { Orientation = Orientation.Horizontal };
    readonly TextBlock _message = new() { FontSize = 15, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White, TextWrapping = TextWrapping.Wrap };
    readonly (TextBlock Value, TextBlock Label, Border Box)[] _cells = new (TextBlock, TextBlock, Border)[4];
    readonly DispatcherTimer _timer = new(DispatcherPriority.Background);
    string? _loadedImage;
    bool _hasLoadedImageFile;

    public CountdownWidget() : base("countdown")
    {
        string[] labels = ["TAGE", "STD", "MIN", "SEK"];
        for (int i = 0; i < 4; i++)
        {
            var v = new TextBlock { FontSize = 26, FontWeight = FontWeights.Light, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center };
            System.Windows.Documents.Typography.SetNumeralAlignment(v, FontNumeralAlignment.Tabular);
            var l = new TextBlock { FontSize = 8.5, FontWeight = FontWeights.Bold, Foreground = InfoCard.Dim, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, -2, 0, 0) };
            l.Text = Txt.Spaced(labels[i]);
            var box = new Border
            {
                Width = 72, Padding = new Thickness(0, 5, 0, 7), Margin = new Thickness(0, 0, 8, 0), CornerRadius = new CornerRadius(12),
                Background = CellFill,
                BorderBrush = CellEdge, BorderThickness = new Thickness(1),
                Child = new StackPanel { Children = { v, l } }
            };
            _cells[i] = (v, l, box);
            _units.Children.Add(box);
        }
        _card.SetResourceReference(Border.BorderBrushProperty, "CardEdgeBrush");
        _chip.Child = _chipText;
        _chip.SetResourceReference(Border.BackgroundProperty, "AccentSoftBrush");

        var bottom = new StackPanel { VerticalAlignment = VerticalAlignment.Bottom, Children = { _title, _date, _units, _message } };
        var content = new Grid { Margin = new Thickness(20, 16, 20, 16), Children = { _chip, bottom } };
        _card.Child = new Grid { Children = { _image, _shade, content } };
        SetBody(_card);

        _card.Cursor = System.Windows.Input.Cursors.Hand;
        _card.MouseLeftButtonUp += (_, _) => { if (!App.Current.EditMode) App.Current.OpenSettings(page: "desktop"); };
        _card.ToolTip = "Klicken = Countdown einstellen";

        _timer.Tick += (_, _) => Tick();
        DesktopLayer.CoveredChanged += OnCovered;
        Closed += (_, _) => { _timer.Stop(); DesktopLayer.CoveredChanged -= OnCovered; };
    }

    void OnCovered(bool covered)
    {
        if (covered) _timer.Stop();
        else Tick();
    }

    public override void ApplyConfig()
    {
        var s = Config.Current;
        var f = Txt.Font;
        var primary = TextBrush(Brushes.White);
        var dim = TextBrush(InfoCard.Dim, 0xA8);
        _title.FontFamily = _date.FontFamily = _message.FontFamily = _chipText.FontFamily = f;
        _title.Foreground = _message.Foreground = _chipText.Foreground = primary;
        _date.Foreground = dim;
        foreach (var (v, l, _) in _cells)
        {
            v.FontFamily = f;
            l.FontFamily = f;
            v.Foreground = primary;
            l.Foreground = dim;
        }

        _title.Text = string.IsNullOrWhiteSpace(s.CountdownTitle) ? "Release" : s.CountdownTitle.Trim();
        LoadImage(s.CountdownImage);
        ApplyBackgroundStyle();
        Tick();
        base.ApplyConfig();
    }

    void ApplyBackgroundStyle()
    {
        if (TryResolveBackgroundColor(out var bg, out bool explicitAlpha))
        {
            byte a = ResolveBackgroundAlpha(bg, explicitAlpha);
            bool light = a > 0 && IsLightColor(bg);
            _card.BorderBrush = MakeBackgroundBorderBrush(bg, a);
            if (_hasLoadedImageFile)
            {
                if (a == 0)
                {
                    _shade.Visibility = Visibility.Collapsed;
                }
                else
                {
                    _shade.Visibility = Visibility.Visible;
                    _shade.Background = Theme.Frozen(new LinearGradientBrush(new GradientStopCollection
                    {
                        new(Color.FromArgb((byte)(a * 0.14), bg.R, bg.G, bg.B), 0),
                        new(Color.FromArgb((byte)(a * 0.45), bg.R, bg.G, bg.B), 0.45),
                        new(Color.FromArgb((byte)Math.Min(255, a * 0.95), bg.R, bg.G, bg.B), 1),
                    }, new Point(0, 0), new Point(0, 1)));
                }
            }
            else
            {
                _image.Background = a == 0
                    ? Brushes.Transparent
                    : Theme.Frozen(new SolidColorBrush(Color.FromArgb(a, bg.R, bg.G, bg.B)));
                _shade.Visibility = Visibility.Collapsed;
            }

            var cellFill = a == 0
                ? Theme.Frozen(new SolidColorBrush(Color.FromArgb(0x36, 0x10, 0x0C, 0x1A)))
                : (light
                    ? Theme.Frozen(new SolidColorBrush(Color.FromArgb(0x20, 0, 0, 0)))
                    : Theme.Frozen(new SolidColorBrush(Color.FromArgb(0x48, 0, 0, 0))));
            var cellEdge = light
                ? Theme.Frozen(new SolidColorBrush(Color.FromArgb(0x28, 0, 0, 0)))
                : CellEdge;
            foreach (var (_, _, box) in _cells)
            {
                box.Background = cellFill;
                box.BorderBrush = cellEdge;
            }
            return;
        }

        _card.SetResourceReference(Border.BorderBrushProperty, "CardEdgeBrush");
        _shade.Background = ShadeBrush;
        _shade.Visibility = Visibility.Visible;
        if (!_hasLoadedImageFile) ApplyDefaultAccentBackdrop();
        foreach (var (_, _, box) in _cells)
        {
            box.Background = CellFill;
            box.BorderBrush = CellEdge;
        }
    }

    void ApplyDefaultAccentBackdrop()
    {
        var a = Theme.Accent;
        _image.Background = new RadialGradientBrush(
            new GradientStopCollection
            {
                new(Color.FromArgb(0xC0, a.R, a.G, a.B), 0),
                new(Color.FromArgb(0xD8, 0x16, 0x12, 0x22), 1),
            }) { Center = new Point(0.85, 0.1), GradientOrigin = new Point(0.85, 0.1), RadiusX = 0.9, RadiusY = 1.2 };
    }

    void LoadImage(string? path)
    {
        if (path == _loadedImage && (_hasLoadedImageFile || string.IsNullOrWhiteSpace(path))) return;
        _loadedImage = path;
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            _hasLoadedImageFile = false;
            ApplyDefaultAccentBackdrop();
            return;
        }
        try
        {
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.UriSource = new Uri(path);
            bmp.DecodePixelWidth = 900; // scharf genug für die Karte, spart Speicher
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            bmp.EndInit();
            bmp.Freeze();
            _image.Background = new ImageBrush(bmp) { Stretch = Stretch.UniformToFill, AlignmentY = AlignmentY.Center };
            _hasLoadedImageFile = true;
        }
        catch (Exception ex)
        {
            Config.Log(ex);
            _loadedImage = null;
            _hasLoadedImageFile = false;
            ApplyDefaultAccentBackdrop();
        }
    }

    void Tick()
    {
        var s = Config.Current;
        _timer.Stop();
        if (s.CountdownDate is not DateTime target)
        {
            _chipText.Text = Txt.Spaced("RELEASE");
            _date.Text = "";
            _units.Visibility = Visibility.Collapsed;
            _message.Visibility = Visibility.Visible;
            _message.Text = "Release-Datum festlegen – klicken";
            return;
        }

        var left = target - DateTime.Now;
        _date.Text = target.ToString(target.TimeOfDay == TimeSpan.Zero ? "dddd, d. MMMM yyyy" : "dddd, d. MMMM yyyy · HH:mm 'Uhr'", CultureInfo.CurrentCulture);
        if (left <= TimeSpan.Zero)
        {
            _chipText.Text = Txt.Spaced("VERFÜGBAR");
            _units.Visibility = Visibility.Collapsed;
            _message.Visibility = Visibility.Visible;
            _message.Text = left > TimeSpan.FromDays(-1) ? "Heute erschienen – viel Spaß! ✦" : "Ist erschienen ✦";
            return;
        }

        _chipText.Text = Txt.Spaced(left.TotalDays >= 1 ? $"NOCH {(int)left.TotalDays} TAGE" : "HEUTE");
        _units.Visibility = Visibility.Visible;
        _message.Visibility = Visibility.Collapsed;
        int[] values = [(int)left.TotalDays, left.Hours, left.Minutes, left.Seconds];
        for (int i = 0; i < 4; i++) _cells[i].Value.Text = values[i].ToString(i == 0 ? "0" : "00");

        if (DesktopLayer.Covered) return; // niemand sieht hin -> nicht jede Sekunde aufwachen
        _timer.Interval = TimeSpan.FromMilliseconds(1000 - DateTime.Now.Millisecond + 10);
        _timer.Start();
    }

    protected override Point DefaultPosition(Rect wa, Size s) => new(wa.Left + (wa.Width - s.Width) / 2, wa.Top + 40);
}
