using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace FancyEngine;

public partial class App
{
    bool _modesPending;
    StartModeWindow? _modeWindow;

    void PlayStartupIntro()
    {
        PlayBoot(() =>
        {
            if (_modeWindow != null) _modeWindow.Reveal();
            else ShowPendingModes();
        });
        // Render behind the topmost intro so its wipe reveals the picker.
        if (_booting) ShowPendingModes();
    }

    void ShowPendingModes()
    {
        if (!_modesPending || IsLocked || Exiting) return;
        _modesPending = false;
        if (Config.Current.StartModes.Enabled) OpenModes(false);
    }

    public void PreviewModes()
    {
        if (!IsLocked && !_booting) OpenModes(true);
    }

    void OpenModes(bool preview)
    {
        if (_modeWindow != null) { _modeWindow.Activate(); return; }
        try
        {
            var window = new StartModeWindow(preview);
            _modeWindow = window;
            window.Closed += (_,_) => { _modeWindow = null; MusicEngine.Update(); };
            window.IsEnabled = !_booting;
            if (_booting)
            {
                // Hinter dem Intro ohne Fokus. WPF verbietet das bei maximierten Fenstern, darum vorerst nur bildschirmfüllend.
                window.ShowActivated = false;
                window.WindowState = WindowState.Normal;
                Native.PlaceOn(window, Native.PrimaryScreenBounds(), topmost: false);
            }
            window.Show();
            if (!_booting) window.Reveal();
            MusicEngine.Update();
        }
        catch (Exception ex) { _modeWindow = null; Config.Log(ex); }
    }
}

public partial class StartModeWindow : Window
{
    readonly StartModeOptions options = Config.Current.StartModes;
    readonly bool preview;
    readonly ImageSource?[] images;
    int index;
    int appPage;
    int cardPage;

    public StartModeWindow(bool preview)
    {
        InitializeComponent();
        this.preview = preview;
        options.Normalize();
        Greeting.Text = $"Hallo, {(string.IsNullOrWhiteSpace(options.User) ? Environment.UserName : options.User.Trim())}.";
        Subtitle.Text = options.Subtitle;
        EnabledAtStart.IsChecked = options.Enabled;
        EnabledAtStart.Focusable = !preview;
        EnabledAtStart.Click += (_,_) =>
        {
            if (preview) { EnabledAtStart.IsChecked = options.Enabled; return; }
            options.Enabled = EnabledAtStart.IsChecked == true;
            SaveChoice();
        };
        Go.Click += (_,_) => Start();
        Settings.Click += (_,_) => { if (preview) return; Close(); App.Current.OpenSettings("startmodes"); };
        var atlas = new BitmapImage(new Uri("pack://application:,,,/FancyEngine;component/Assets/StartModes.png"));
        images = options.Modes.Select(m => Picture(m, atlas)).ToArray();
        InitLayout();
        cardPage = options.Selected / 3;
        SelectMode(options.Selected);
        PreviewKeyDown += (_,e) =>
        {
            if (preview && (e.Key == Key.F11 || (inspecting && e.Key == Key.Escape)))
            {
                TogglePreview();
                e.Handled = true;
                return;
            }
            if (e.Key == Key.Escape) { Close(); e.Handled = true; return; }
            if (preview && !inspecting) { EditorKey(e); return; }
            if (e.Key is Key.Left or Key.Right)
            {
                var next = (index + (e.Key == Key.Left ? -1 : 1) + images.Length) % images.Length;
                cardPage = next / 3;
                SelectMode(next);
            }
            else if (!preview && e.Key == Key.Enter && Keyboard.FocusedElement is not Button) Start();
            else return;
            e.Handled = true;
        };
    }

    internal void Reveal()
    {
        IsEnabled = true;
        ShowActivated = true;
        WindowState = WindowState.Maximized;
        Topmost = true;
        Native.ForceForeground(this);
        Focus();
    }

    internal static SolidColorBrush Paint(string hex, string fallback)
    {
        try { return new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex)); }
        catch { return new SolidColorBrush((Color)ColorConverter.ConvertFromString(fallback)); }
    }

    static ImageSource? Picture(StartMode m, BitmapSource atlas)
    {
        if (File.Exists(m.Image))
        {
            try
            {
                using var stream = File.OpenRead(m.Image);
                var b = new BitmapImage();
                b.BeginInit();
                b.CacheOption = BitmapCacheOption.OnLoad;
                b.DecodePixelWidth = 1920;
                b.StreamSource = stream;
                b.EndInit();
                b.Freeze();
                return b;
            }
            catch (Exception ex) { Config.Log(ex); }
        }
        if (m.Artwork == 3) return null;
        int h = atlas.PixelHeight / 3;
        return new CroppedBitmap(atlas, new Int32Rect(0, h * m.Artwork + 2, atlas.PixelWidth, h - 4));
    }

    void AddCard(int i)
    {
        var m = options.Modes[i];
        var panel = new Grid();
        panel.Children.Add(new Border { CornerRadius = new CornerRadius(12),
            Background = images[i] is ImageSource image ? new ImageBrush(image) { Stretch = Stretch.UniformToFill } : Paint(m.Color, "#080D1C") });
        panel.Children.Add(new Border { CornerRadius = new CornerRadius(12),
            Background = new LinearGradientBrush(Color.FromArgb(218,4,9,20), Colors.Transparent, new Point(0,0), new Point(.06,.73)) });
        var label = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(28,18,0,0), VerticalAlignment = VerticalAlignment.Top };
        string[] icons = ["\uE943","\uE7FC","\uE8BE","\uE8A9"];
        label.Children.Add(new TextBlock { Text = icons[m.Artwork], FontFamily = new FontFamily("Segoe Fluent Icons"), FontSize = 36, Margin = new Thickness(0,5,20,0) });
        label.Children.Add(new TextBlock { Text = string.IsNullOrWhiteSpace(m.Name) ? $"Modus {i+1}" : m.Name, FontSize = 30,
            FontWeight = FontWeights.Bold, MaxWidth = 334, TextTrimming = TextTrimming.CharacterEllipsis });
        panel.Children.Add(label);
        bool active = i == index;
        var accent = Paint(options.Modes[index].Accent, "#18EFF5");
        if (active) panel.Children.Add(new TextBlock { Text = "✓", Foreground = accent, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0,12,17,0), FontSize = 31, FontWeight = FontWeights.Bold });
        var frame = new Border { Width = 492, Height = 220, CornerRadius = new CornerRadius(14), Child = panel,
            BorderBrush = active ? accent : Brushes.Transparent, BorderThickness = new Thickness(3) };
        var button = new Button { Content = frame, Tag = label.Children[1], FocusVisualStyle = null };
        button.Click += (_,_) => SelectMode(i);
        Place("card-" + m.LayerId, "Modus · " + m.Name, button, 44 + (i % 3) * 510, 551);
    }

    void SelectMode(int i)
    {
        if (index != i) appPage = 0;
        index = i;
        ClearLayers();
        var mode = options.Modes[i];
        var bg = Paint(mode.Color, "#080D1C");
        var accent = Paint(mode.Accent, "#18EFF5");
        Surface.Background = bg;
        Background = preview ? Paint("#060914","#060914") : bg;
        Hero.Source = images[i];
        var c = bg.Color;
        var clear = Color.FromArgb(0,c.R,c.G,c.B);
        SideShade.Background = new LinearGradientBrush(c, clear, new Point(.2,0), new Point(.62,0));
        Fade.Background = new LinearGradientBrush(clear, c, new Point(0,.60), new Point(0,1));
        Go.Background = accent;
        Go.Foreground = Ink(accent.Color);
        Brand.Foreground = Greeting.Foreground = EnabledAtStart.Foreground = Skip.Foreground = Ink(c);
        Heading.Foreground = Subtitle.Foreground = Ink(c) == Brushes.Black ? Brushes.Black : Paint("#BAD6FF","#FFFFFF");
        PlaceBase();
        for (int j = cardPage * 3; j < Math.Min(images.Length, (cardPage+1)*3); j++) AddCard(j);
        Pager("modes", images.Length, 3, cardPage, 642, page => { cardPage = page; SelectMode(index); });
        var entries = mode.Targets.Where(t => !string.IsNullOrWhiteSpace(t.Target)).ToArray();
        Pager("apps", entries.Length, 5, appPage, 414, page => { appPage = page; SelectMode(index); });
        int slot = 0;
        foreach (var t in entries.Skip(appPage * 5).Take(5))
        {
            var panel = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            var icon = Uri.TryCreate(t.Target, UriKind.Absolute, out var u) && !u.IsFile && u.Scheme != "shell"
                ? null : IconLoader.Load(t.Target, 48);
            if (icon != null) panel.Children.Add(new Image { Source = icon, Height = 48 });
            else panel.Children.Add(new TextBlock { Text = "\uE8A5", FontFamily = new FontFamily("Segoe Fluent Icons"), FontSize = 40, Height = 48, TextAlignment = TextAlignment.Center });
            var name = string.IsNullOrWhiteSpace(t.Name) ? t.Target : t.Name;
            panel.Children.Add(new TextBlock { Text = name, FontSize = 20, TextAlignment = TextAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(8,6,8,0) });
            Place("app-" + t.LayerId, "App · " + name, new Border { Width = 155, Height = 115, ToolTip = name, Background = Paint("#DA111B2B","#111B2B"),
                BorderThickness = new Thickness(1.5), BorderBrush = Paint("#42516B","#42516B"), CornerRadius = new CornerRadius(14), Tag = panel.Children[1], Child = panel }, 58 + 172 * slot++, 376);
        }
        if (entries.Length == 0)
            Place("empty", "Hinweis bei leerer Liste", new TextBlock { Text = "Noch keine Apps · In den Einstellungen hinzufügen", Foreground = Ink(c), FontSize = 22 }, 58, 380);
        FinishLayers();
    }

    static Brush Ink(Color c) => 299*c.R + 587*c.G + 114*c.B > 150000 ? Brushes.Black : Brushes.White;

    void SaveChoice()
    {
        try { Config.Save(); }
        catch (Exception ex)
        {
            Config.Log(ex);
            MessageBox.Show(this, "Die Auswahl konnte nicht gespeichert werden.", "Fancy Engine");
        }
    }

    void Start()
    {
        if (!IsVisible || !IsEnabled || App.Current.IsLocked) return;
        if (preview) return;
        options.Selected = index;
        SaveChoice();
        Close();
        foreach (var target in options.Modes[index].Targets.Where(t => !string.IsNullOrWhiteSpace(t.Target)).ToArray())
        {
            try
            {
                var (file, args) = target.Command();
                Launch.Start(file, args);
            }
            catch (Exception ex) { Config.Log(ex); MessageBox.Show($"Start fehlgeschlagen: {target.Name}", "Fancy Engine"); }
        }
    }
}
