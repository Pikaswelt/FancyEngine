using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using WF = System.Windows.Forms;

namespace FancyEngine;

/// <summary>
/// Startmenü im Vollbild: Glas über dem weichgezeichneten Desktop, angeheftete Apps, alle Apps als Kacheln,
/// Schnellzugriff und Mitteilungen. Win-Taste (falls eingestellt) oder Strg+Alt+Leertaste.
/// </summary>
public partial class LauncherWindow : Window
{
    const double TileWidth = 120; // Kachel + Rand
    List<AppEntry> _all = new();
    readonly DispatcherTimer _clock = new() { Interval = TimeSpan.FromSeconds(1) };
    bool _syncingDnd;

    public LauncherWindow()
    {
        InitializeComponent();
        var name = Environment.UserName;
        UserText.Text = name;
        PcText.Text = Environment.MachineName;
        AvatarText.Text = name.Length > 0 ? char.ToUpperInvariant(name[0]).ToString() : "?";

        Notes.ItemsSource = NotificationCenter.Items;
        NotificationCenter.Items.CollectionChanged += OnNotesChanged;
        NotificationCenter.StatusChanged += UpdateNotesState;

        SourceInitialized += (_, _) =>
        {
            Native.AddExStyle(this, Native.WS_EX_TOOLWINDOW);
            // Acryl: der Desktop dahinter wird weichgezeichnet (ABGR, dunkles Violett)
            Native.SetAccent(Native.Handle(this), 4 /* ACCENT_ENABLE_ACRYLICBLURBEHIND */, 0x991E0E14);
        };
        Deactivated += (_, _) => HideLauncher();
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) { HideLauncher(); e.Handled = true; } };
        _clock.Tick += (_, _) => UpdateClock();
    }

    public async void ShowLauncher()
    {
        // Ganzer Hauptbildschirm (physische Pixel, unabhängig von der Skalierung)
        var scr = WF.Screen.PrimaryScreen!.Bounds;
        Root.Opacity = 0;
        Show();
        Native.PlaceOn(this, scr);

        int h = DateTime.Now.Hour;
        var greet = h < 5 ? "Gute Nacht" : h < 11 ? "Guten Morgen" : h < 18 ? "Guten Tag" : "Guten Abend";
        Greeting.Text = $"{greet}, {Environment.UserName}";
        UpdateClock();
        _clock.Start();
        Search.Text = "";
        _syncingDnd = true;
        DndToggle.IsChecked = Config.Current.NotificationsDoNotDisturb;
        _syncingDnd = false;
        UpdateNotesState();
        LoadPinned();

        Native.ForceForeground(this);
        Search.Focus();

        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        Root.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(170)));
        var zoom = new DoubleAnimation(0.965, 1, TimeSpan.FromMilliseconds(260)) { EasingFunction = ease };
        Zoom.BeginAnimation(ScaleTransform.ScaleXProperty, zoom);
        Zoom.BeginAnimation(ScaleTransform.ScaleYProperty, zoom);

        if (_all.Count == 0)
        {
            SectionTitle.Text = "APPS WERDEN GELADEN …";
            try { _all = await AppIndex.GetAsync(); }
            catch (Exception ex) { Config.Log(ex); }
        }
        Filter();
    }

    public void HideLauncher()
    {
        _clock.Stop();
        Hide();
    }

    void UpdateClock()
    {
        var now = DateTime.Now;
        ClockText.Text = now.ToString(Config.Current.Clock24h ? "HH:mm" : "h:mm", CultureInfo.CurrentCulture);
        DateText.Text = now.ToString("dddd, d. MMMM yyyy", CultureInfo.CurrentCulture);
    }

    void LoadPinned()
    {
        Pinned.ItemsSource = Config.Current.DockItems
            .Select(d => new AppEntry(d.Name, d.Path) { Icon = IconLoader.Load(Environment.ExpandEnvironmentVariables(d.Path), 48) })
            .ToList();
    }

    void Filter()
    {
        var q = Search.Text.Trim();
        Placeholder.Visibility = q.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        bool searching = q.Length > 0;
        Pinned.Visibility = PinnedTitle.Visibility = searching || Pinned.Items.Count == 0 ? Visibility.Collapsed : Visibility.Visible;

        IEnumerable<AppEntry> r = _all;
        if (searching)
            r = _all.Where(a => a.Name.Contains(q, StringComparison.CurrentCultureIgnoreCase))
                    .OrderBy(a => a.Name.StartsWith(q, StringComparison.CurrentCultureIgnoreCase) ? 0 : 1);
        var list = r.ToList();
        List.ItemsSource = list;
        SectionTitle.Text = searching ? $"ERGEBNISSE ({list.Count})" : $"ALLE APPS ({list.Count})";
        if (list.Count > 0)
        {
            List.SelectedIndex = searching ? 0 : -1;
            List.ScrollIntoView(list[0]);
        }
    }

    void Search_TextChanged(object sender, TextChangedEventArgs e) => Filter();

    void Search_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        int count = List.Items.Count;
        int cols = Math.Max(1, (int)(List.ActualWidth / TileWidth));
        int i = List.SelectedIndex;
        int Move(int d) => Math.Clamp(i < 0 ? 0 : i + d, 0, count - 1);
        switch (e.Key)
        {
            case Key.Right when count > 0: Select(Move(1)); break;
            case Key.Left when count > 0 && Search.Text.Length == 0: Select(Move(-1)); break;
            case Key.Down when count > 0: Select(i < 0 ? 0 : Move(cols)); break;
            case Key.Up when count > 0: Select(Move(-cols)); break;
            case Key.Enter:
                if ((List.SelectedItem ?? (count > 0 ? List.Items[0] : null)) is AppEntry a) Open(a);
                break;
            default: return;
        }
        e.Handled = true;

        void Select(int idx)
        {
            List.SelectedIndex = idx;
            List.ScrollIntoView(List.SelectedItem);
        }
    }

    void Tile_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (sender is ListBox lb && ItemsControl.ContainerFromElement(lb, (DependencyObject)e.OriginalSource) is ListBoxItem { DataContext: AppEntry a })
            Open(a);
    }

    void Root_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        // Klick ins Leere schließt das Startmenü
        if (e.OriginalSource == Root || e.OriginalSource is System.Windows.Shapes.Ellipse) HideLauncher();
    }

    void Open(AppEntry a)
    {
        HideLauncher();
        Launch.Start(a.Target);
    }

    void Pin_Click(object sender, RoutedEventArgs e)
    {
        if (List.SelectedItem is AppEntry a) App.Current.PinToDock(a.Name, a.Target);
        LoadPinned();
        Filter();
    }

    void Desktop_Click(object sender, RoutedEventArgs e)
    {
        if (List.SelectedItem is AppEntry a) App.Current.AddDesktopApp(a.Name, a.Target);
    }

    // ---------- Mitteilungen ----------
    void OnNotesChanged(object? sender, NotifyCollectionChangedEventArgs e) => UpdateNotesState();

    void UpdateNotesState()
    {
        bool any = NotificationCenter.Items.Count > 0;
        ClearAll.Visibility = any ? Visibility.Visible : Visibility.Collapsed;
        NotesEmpty.Visibility = any ? Visibility.Collapsed : Visibility.Visible;
        NotesEmpty.Text = !Config.Current.NotificationsEnabled ? "Eigene Benachrichtigungen sind ausgeschaltet"
            : NotificationCenter.Running ? "Keine neuen Mitteilungen"
            : NotificationCenter.Status;
    }

    void Note_Click(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject d && FindParent<Button>(d) != null) return; // ✕ gedrückt
        if (sender is FrameworkElement { Tag: NoteItem n })
        {
            HideLauncher();
            NotificationCenter.Open(n);
        }
    }

    void NoteClose_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (sender is FrameworkElement { Tag: NoteItem n }) NotificationCenter.Dismiss(n);
    }

    void ClearAll_Click(object sender, RoutedEventArgs e) => NotificationCenter.ClearAll();

    static T? FindParent<T>(DependencyObject d) where T : DependencyObject
    {
        for (var p = d; p != null; p = VisualTreeHelper.GetParent(p))
            if (p is T t) return t;
        return null;
    }

    // ---------- Schnellzugriff ----------
    void Dnd_Changed(object sender, RoutedEventArgs e)
    {
        if (_syncingDnd) return;
        Config.Current.NotificationsDoNotDisturb = DndToggle.IsChecked == true;
        try { Config.Save(); } catch (Exception ex) { Config.Log(ex); }
    }

    void Arrange_Click(object sender, RoutedEventArgs e) { HideLauncher(); App.Current.SetEditMode(true); }
    void Wallpaper_Click(object sender, RoutedEventArgs e) { HideLauncher(); App.Current.OpenSettings(page: "wallpaper"); }
    void Settings_Click(object sender, RoutedEventArgs e) { HideLauncher(); App.Current.OpenSettings(); }
    void Lock_Click(object sender, RoutedEventArgs e) { HideLauncher(); App.Current.Lock(); }
    void SignOut_Click(object sender, RoutedEventArgs e) => Power("abmelden", "/l");
    void Restart_Click(object sender, RoutedEventArgs e) => Power("neu starten", "/r /t 0");
    void Shutdown_Click(object sender, RoutedEventArgs e) => Power("herunterfahren", "/s /t 0");

    void Sleep_Click(object sender, RoutedEventArgs e)
    {
        HideLauncher();
        WF.Application.SetSuspendState(WF.PowerState.Suspend, false, false);
    }

    void Power(string what, string args)
    {
        HideLauncher();
        if (MessageBox.Show($"Wirklich {what}? Nicht gespeicherte Arbeit geht verloren.", "FancyEngine",
                MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
            Launch.Run("shutdown.exe", args);
    }
}
