using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using Microsoft.Win32;

namespace NovaShell;

public partial class SettingsWindow : Window
{
    static readonly string[] Presets =
        ["#7C5CFF", "#0A84FF", "#00C2A8", "#30D158", "#FFB020", "#FF6A3D", "#FF375F", "#BF5AF2", "#E5E5EA"];

    bool _saved;

    public SettingsWindow(bool firstRun)
    {
        InitializeComponent();
        SourceInitialized += (_, _) => Native.UseDarkTitleBar(this);
        Closed += (_, _) => { if (!_saved) Theme.Apply(Config.Current.Accent); }; // Vorschau zurücknehmen

        var s = Config.Current;
        FirstRunBanner.Visibility = firstRun || !Config.HasPin ? Visibility.Visible : Visibility.Collapsed;
        CurrentPinRow.Visibility = Config.HasPin ? Visibility.Visible : Visibility.Collapsed;

        TitleBox.Text = s.Title;
        AccentBox.Text = s.Accent;
        WallpaperBox.Text = s.WallpaperPath ?? "";
        AutostartToggle.IsChecked = Autostart.IsEnabled;
        BootToggle.IsChecked = s.BootAnimation;
        VideoBox.Text = s.BootVideoPath ?? "";
        LockStartToggle.IsChecked = s.LockOnStart;
        ResumeToggle.IsChecked = s.LockOnResume;
        AutoLockBox.Text = s.AutoLockMinutes.ToString();
        DockToggle.IsChecked = s.DockEnabled;
        WinKeyToggle.IsChecked = s.WinKeyOpensLauncher;

        foreach (var hex in Presets)
        {
            Theme.TryParse(hex, out var c);
            var b = new Button
            {
                Width = 30, Height = 30, Margin = new Thickness(0, 0, 8, 0), Cursor = System.Windows.Input.Cursors.Hand,
                ToolTip = hex,
                Template = SwatchTemplate(c)
            };
            b.Click += (_, _) => AccentBox.Text = hex;
            Swatches.Children.Add(b);
        }
    }

    static ControlTemplate SwatchTemplate(Color c)
    {
        var ellipse = new FrameworkElementFactory(typeof(Ellipse));
        ellipse.SetValue(Shape.FillProperty, new SolidColorBrush(c));
        ellipse.SetValue(Shape.StrokeProperty, new SolidColorBrush(Color.FromArgb(0x40, 255, 255, 255)));
        ellipse.SetValue(Shape.StrokeThicknessProperty, 1.0);
        return new ControlTemplate(typeof(Button)) { VisualTree = ellipse };
    }

    void AccentBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (Theme.TryParse(AccentBox.Text, out _)) Theme.Apply(AccentBox.Text); // Live-Vorschau
    }

    void BrowseWallpaper_Click(object sender, RoutedEventArgs e)
    {
        var d = new OpenFileDialog { Filter = "Bilder|*.jpg;*.jpeg;*.png;*.bmp;*.webp|Alle Dateien|*.*" };
        if (d.ShowDialog(this) == true) WallpaperBox.Text = d.FileName;
    }

    void BrowseVideo_Click(object sender, RoutedEventArgs e)
    {
        var d = new OpenFileDialog { Filter = "Videos|*.mp4;*.wmv;*.avi;*.mov|Alle Dateien|*.*" };
        if (d.ShowDialog(this) == true) VideoBox.Text = d.FileName;
    }

    void TestBoot_Click(object sender, RoutedEventArgs e)
    {
        // Ungespeicherte Werte kurz für den Test übernehmen
        var s = Config.Current;
        var (oldTitle, oldVideo) = (s.Title, s.BootVideoPath);
        s.Title = TitleBox.Text.Trim().Length > 0 ? TitleBox.Text.Trim() : oldTitle;
        s.BootVideoPath = Empty(VideoBox.Text);
        App.Current.PlayBoot(null);
        s.Title = oldTitle;
        s.BootVideoPath = oldVideo;
    }

    void Cancel_Click(object sender, RoutedEventArgs e) => Close();

    void Save_Click(object sender, RoutedEventArgs e)
    {
        ErrorText.Text = "";
        if (!int.TryParse(AutoLockBox.Text.Trim(), out int mins) || mins < 0 || mins > 1440)
        { ErrorText.Text = "Auto-Sperre: bitte eine Zahl von 0 bis 1440."; return; }
        if (!Theme.TryParse(AccentBox.Text, out _))
        { ErrorText.Text = "Ungültige Farbe (Beispiel: #7C5CFF)."; return; }

        string newPin = NewPin.Password, confirm = ConfirmPin.Password;
        if (newPin.Length > 0 || confirm.Length > 0)
        {
            if (Config.HasPin && !Config.VerifyPin(CurrentPin.Password))
            { ErrorText.Text = "Die aktuelle PIN ist falsch."; return; }
            if (!Config.IsValidPin(newPin))
            { ErrorText.Text = "Die PIN muss aus 4–12 Ziffern bestehen."; return; }
            if (newPin != confirm)
            { ErrorText.Text = "Die PINs stimmen nicht überein."; return; }
            Config.SetPin(newPin);
        }

        var s = Config.Current;
        s.Title = TitleBox.Text.Trim().Length > 0 ? TitleBox.Text.Trim() : "NovaShell";
        s.Accent = AccentBox.Text.Trim();
        s.WallpaperPath = Empty(WallpaperBox.Text);
        s.BootAnimation = BootToggle.IsChecked == true;
        s.BootVideoPath = Empty(VideoBox.Text);
        s.LockOnStart = LockStartToggle.IsChecked == true;
        s.LockOnResume = ResumeToggle.IsChecked == true;
        s.AutoLockMinutes = mins;
        s.DockEnabled = DockToggle.IsChecked == true;
        s.WinKeyOpensLauncher = WinKeyToggle.IsChecked == true;

        try
        {
            Config.Save();
            if (AutostartToggle.IsChecked != Autostart.IsEnabled) Autostart.Set(AutostartToggle.IsChecked == true);
        }
        catch (Exception ex)
        {
            Config.Log(ex);
            ErrorText.Text = "Speichern fehlgeschlagen: " + ex.Message;
            return;
        }

        _saved = true;
        Theme.Apply(s.Accent);
        App.Current.ApplySettings();
        Close();
    }

    static string? Empty(string s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
}
