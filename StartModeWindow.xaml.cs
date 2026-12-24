using System;
using System.Collections.Generic;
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
            window.Closed += (_,_) => { window.ReleaseMedia(); _modeWindow = null; MusicEngine.Update(); };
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
    readonly BitmapSource atlas;
    bool live; // sichtbar: Videos und Animationen laufen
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
        Skip.Click += (_,_) => { if (!preview) Close(); };
        Settings.Click += (_,_) => { if (preview) return; Close(); App.Current.OpenSettings("startmodes"); };
        atlas = new BitmapImage(new Uri("pack://application:,,,/FancyEngine;component/Assets/StartModes.png"));
        InitLayout();
        cardPage = options.Selected / ModeGrid.Cards;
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
                var next = (index + (e.Key == Key.Left ? -1 : 1) + options.Modes.Count) % options.Modes.Count;
                cardPage = next / ModeGrid.Cards;
                SelectMode(next);
            }
            else if (!preview && e.Key == Key.Enter && Keyboard.FocusedElement is not Button) Start();
            else return;
            e.Handled = true;
        };
    }

    internal void Reveal()
    {
        // Hinter dem Intro war der Bildschirm schon zu sehen – dann nicht noch einmal einblenden
        bool alreadySeen = !IsEnabled;
        IsEnabled = true;
        ShowActivated = true;
        WindowState = WindowState.Maximized;
        Topmost = true;
        Native.ForceForeground(this);
        Focus();
        GoLive(!alreadySeen);
    }

    internal static SolidColorBrush Paint(string hex, string fallback)
    {
        try { return new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex)); }
        catch { return new SolidColorBrush((Color)ColorConverter.ConvertFromString(fallback)); }
    }

    readonly Dictionary<int, ImageSource> strips = new();

    /// <summary>Mitgeliefertes Motiv (0 Stadt, 1 Arcade, 2 Berge, 3 einfarbig).</summary>
    ImageSource? Strip(int artwork)
    {
        if (artwork is < 0 or > 2) return null;
        if (strips.TryGetValue(artwork, out var strip)) return strip;
        int h = atlas.PixelHeight / 3;
        return strips[artwork] = new CroppedBitmap(atlas, new Int32Rect(0, h * artwork + 2, atlas.PixelWidth, h - 4));
    }

    static readonly string[] ModeIcons = ["\uE943", "\uE7FC", "\uE8BE", "\uE8A9"];

    void AddCard(int i)
    {
        var m = options.Modes[i];
        var art = draft.Art[m.LayerId];
        bool active = i == index, own = ModeMedia.Usable(art.Card);
        var accent = Paint(options.Modes[index].Accent, "#18EFF5");
        const double w = 478, h = 176, radius = 18;

        var picture = new ModeMedia(own ? art.Card : art.Image, Strip(art.Artwork), 960) { Background = Paint(m.Color, "#080D1C") };
        var panel = new Grid { Width = w, Height = h, Clip = new RectangleGeometry(new Rect(0, 0, w, h), radius, radius) };
        panel.Children.Add(picture);
        panel.Children.Add(new Border { Background = new LinearGradientBrush(Color.FromArgb(20,4,9,20), Color.FromArgb(205,4,9,20), new Point(0,.25), new Point(0,1)) });

        var name = new TextBlock { Text = string.IsNullOrWhiteSpace(m.Name) ? $"Modus {i+1}" : m.Name, FontSize = 24,
            FontWeight = FontWeights.SemiBold, MaxWidth = 360, TextTrimming = TextTrimming.CharacterEllipsis };
        var label = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(22,0,0,18), VerticalAlignment = VerticalAlignment.Bottom };
        label.Children.Add(new TextBlock { Text = ModeIcons[art.Artwork], FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
            FontSize = 22, Foreground = active ? accent : Brushes.White, Margin = new Thickness(0,6,12,0) });
        label.Children.Add(name);
        panel.Children.Add(label);
        panel.Children.Add(new Border { CornerRadius = new CornerRadius(radius), BorderThickness = new Thickness(active ? 3 : 1),
            BorderBrush = active ? accent : Paint("#30FFFFFF","#FFFFFF") });
        if (!active) panel.Opacity = .82;

        var button = new Button { Style = (Style)Resources["Card"], Content = panel, Tag = name };
        Hover(panel, button);
        button.Click += (_,_) => SelectMode(i);
        // Ein geerbtes Video läuft schon groß im Hintergrund – auf der Karte erst unter der Maus
        if (own) media.Add(picture);
        else
        {
            hoverMedia.Add(picture);
            button.MouseEnter += (_,_) => { if (live) picture.Play(); };
            button.MouseLeave += (_,_) => picture.Pause();
        }
        var (x, y) = ModeGrid.Card(i);
        Place("card-" + m.LayerId, "Karte · " + m.Name, button, x, y);
    }

    void SelectMode(int i)
    {
        bool switched = index != i;
        if (switched) appPage = 0;
        index = i;
        ClearLayers();
        var mode = options.Modes[i];
        var art = draft.Art[mode.LayerId];
        var bg = Paint(mode.Color, "#080D1C");
        var accent = Paint(mode.Accent, "#18EFF5");
        Surface.Background = bg;
        Background = preview ? Paint("#060914","#060914") : bg;
        ShowHero(art.Image, art.Artwork);
        var c = bg.Color;
        Color Tint(byte a) => Color.FromArgb(a,c.R,c.G,c.B);
        SideShade.Background = new LinearGradientBrush(Tint(205), Tint(0), new Point(0,0), new Point(.68,0));
        Fade.Background = new LinearGradientBrush(Tint(0), Tint(235), new Point(0,.42), new Point(0,1));
        Go.Background = accent;
        Go.Foreground = Ink(accent.Color);
        Brand.Foreground = Greeting.Foreground = EnabledAtStart.Foreground = Skip.Foreground = Ink(c);
        Heading.Foreground = Subtitle.Foreground = Ink(c) == Brushes.Black ? Brushes.Black : Paint("#C9D6EA","#FFFFFF");
        var entries = mode.Targets.Where(t => !string.IsNullOrWhiteSpace(t.Target)).ToArray();
        Heading.Visibility = Visibility.Collapsed;
        PlaceBase(entries.Length > 0);
        int modes = options.Modes.Count;
        for (int j = cardPage * ModeGrid.Cards; j < Math.Min(modes, (cardPage+1) * ModeGrid.Cards); j++) AddCard(j);
        Pager("modes", modes, ModeGrid.Cards, cardPage, 651, page => { cardPage = page; SelectMode(index); });
        Pager("apps", entries.Length, ModeGrid.Apps, appPage, 471, page => { appPage = page; SelectMode(index); });
        for (int j = appPage * ModeGrid.Apps; j < Math.Min(entries.Length, (appPage+1) * ModeGrid.Apps); j++) AddApp(entries[j], j);
        if (entries.Length == 0)
            PlaceAt("empty", "Hinweis bei leerer Liste", new TextBlock { Text = "Noch keine Apps – in den Einstellungen hinzufügen", Foreground = Heading.Foreground, Opacity = .8, FontSize = 18 });
        FinishLayers();
        if (!live) return;
        foreach (var m in media) m.Play();
        foreach (var p in parts)
        {
            if (switched && (p.Key.StartsWith("app") || p.Key is "heading" or "empty")) Enter(p, 60);
            if (!preview || inspecting) Loop(p);
        }
    }

    void AddApp(ModeTarget t, int slot)
    {
        var name = string.IsNullOrWhiteSpace(t.Name) ? t.Target : t.Name;
        var panel = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var custom = draft.Layout.TryGetValue("app-" + t.LayerId, out var layer) ? layer.Picture : null;
        if (ModeMedia.Usable(custom))
        {
            var picture = new ModeMedia(custom, null, 160, Stretch.Uniform) { Width = 96, Height = 46 };
            media.Add(picture);
            panel.Children.Add(picture);
        }
        else
        {
            var icon = Uri.TryCreate(t.Target, UriKind.Absolute, out var u) && !u.IsFile && u.Scheme != "shell"
                ? null : IconLoader.Load(t.Target, 48);
            if (icon != null) panel.Children.Add(new Image { Source = icon, Height = 42 });
            else panel.Children.Add(new TextBlock { Text = "\uE8A5", FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 34, Height = 42, TextAlignment = TextAlignment.Center });
        }
        var caption = new TextBlock { Text = name, FontSize = 15, TextAlignment = TextAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(8,8,8,0) };
        panel.Children.Add(caption);
        var (x, y) = ModeGrid.App(slot);
        Place("app-" + t.LayerId, "App · " + name, new Border { Width = 126, Height = 104, ToolTip = name, Background = Paint("#80101828","#101828"),
            BorderThickness = new Thickness(1), BorderBrush = Paint("#24FFFFFF","#FFFFFF"), CornerRadius = new CornerRadius(16), Tag = caption, Child = panel }, x, y);
    }

    /// <summary>Ab jetzt sichtbar: Videos starten und Objekte einblenden.</summary>
    internal void GoLive(bool entrance)
    {
        live = true;
        hero?.Play();
        foreach (var m in media) m.Play();
        if (entrance) PlayEntrance();
        else foreach (var p in parts) Loop(p, once: preview && !inspecting);
    }

    internal void ReleaseMedia()
    {
        live = false;
        foreach (var m in media.Concat(hoverMedia)) m.Dispose();
        media.Clear();
        hoverMedia.Clear();
        foreach (ModeMedia m in Hero.Children) m.Dispose();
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
