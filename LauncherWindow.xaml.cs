using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Animation;

namespace FancyEngine;

/// <summary>Eigenes Startmenü mit Suche über alle installierten Apps.</summary>
public partial class LauncherWindow : Window
{
    List<AppEntry> _all = new();

    public LauncherWindow()
    {
        InitializeComponent();
        var name = Environment.UserName;
        UserText.Text = name;
        AvatarText.Text = name.Length > 0 ? char.ToUpperInvariant(name[0]).ToString() : "?";

        SourceInitialized += (_, _) => Native.AddExStyle(this, Native.WS_EX_TOOLWINDOW);
        Deactivated += (_, _) => Hide();
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) { Hide(); e.Handled = true; } };
    }

    public async void ShowLauncher()
    {
        var wa = SystemParameters.WorkArea;
        Left = wa.Left + (wa.Width - Width) / 2;
        Top = wa.Bottom - Height - 64; // über dem Dock

        int h = DateTime.Now.Hour;
        var greet = h < 5 ? "Gute Nacht" : h < 11 ? "Guten Morgen" : h < 18 ? "Guten Tag" : "Guten Abend";
        Greeting.Text = $"{greet}, {Environment.UserName}";
        Search.Text = "";

        Show();
        Native.ForceForeground(this);
        Search.Focus();

        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        Panel.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(160)));
        Slide.BeginAnimation(System.Windows.Media.TranslateTransform.YProperty,
            new DoubleAnimation(24, 0, TimeSpan.FromMilliseconds(220)) { EasingFunction = ease });

        if (_all.Count == 0)
        {
            SectionTitle.Text = "Apps werden geladen …";
            try { _all = await AppIndex.GetAsync(); }
            catch (Exception ex) { Config.Log(ex); }
        }
        Filter();
    }

    void Filter()
    {
        var q = Search.Text.Trim();
        Placeholder.Visibility = q.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        IEnumerable<AppEntry> r = _all;
        if (q.Length > 0)
            r = _all.Where(a => a.Name.Contains(q, StringComparison.CurrentCultureIgnoreCase))
                    .OrderBy(a => a.Name.StartsWith(q, StringComparison.CurrentCultureIgnoreCase) ? 0 : 1);
        var list = r.ToList();
        List.ItemsSource = list;
        SectionTitle.Text = q.Length == 0 ? $"Alle Apps ({list.Count})" : $"Ergebnisse ({list.Count})";
        if (list.Count > 0)
        {
            List.SelectedIndex = 0;
            List.ScrollIntoView(list[0]);
        }
    }

    void Search_TextChanged(object sender, TextChangedEventArgs e) => Filter();

    void Search_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        int count = List.Items.Count;
        switch (e.Key)
        {
            case Key.Down when count > 0:
                List.SelectedIndex = Math.Min(count - 1, List.SelectedIndex + 1);
                List.ScrollIntoView(List.SelectedItem);
                e.Handled = true;
                break;
            case Key.Up when count > 0:
                List.SelectedIndex = Math.Max(0, List.SelectedIndex - 1);
                List.ScrollIntoView(List.SelectedItem);
                e.Handled = true;
                break;
            case Key.Enter:
                if (List.SelectedItem is AppEntry a) Open(a);
                e.Handled = true;
                break;
        }
    }

    void List_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (ItemsControl.ContainerFromElement(List, (DependencyObject)e.OriginalSource) is ListBoxItem { DataContext: AppEntry a })
            Open(a);
    }

    void Open(AppEntry a)
    {
        Hide();
        Launch.Start(a.Target);
    }

    void Pin_Click(object sender, RoutedEventArgs e)
    {
        if (List.SelectedItem is AppEntry a) App.Current.PinToDock(a.Name, a.Target);
    }

    void Settings_Click(object sender, RoutedEventArgs e) { Hide(); App.Current.OpenSettings(); }
    void Lock_Click(object sender, RoutedEventArgs e) { Hide(); App.Current.Lock(); }
    void SignOut_Click(object sender, RoutedEventArgs e) => Power("abmelden", "/l");
    void Restart_Click(object sender, RoutedEventArgs e) => Power("neu starten", "/r /t 0");
    void Shutdown_Click(object sender, RoutedEventArgs e) => Power("herunterfahren", "/s /t 0");

    void Power(string what, string args)
    {
        Hide();
        if (MessageBox.Show($"Wirklich {what}? Nicht gespeicherte Arbeit geht verloren.", "FancyEngine",
                MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
            Launch.Run("shutdown.exe", args);
    }
}
