using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using Microsoft.Win32;

namespace FancyEngine;

/// <summary>Einstellungen: Seitenleiste + Karten. Jede Änderung wird sofort angewendet und gespeichert.</summary>
public partial class SettingsWindow : Window
{
    static readonly (string Key, string Glyph, string Title)[] Pages =
    [
        ("desktop", "", "Desktop"),
        ("apps", "", "Desktop-Apps"),
        ("dock", "", "Dock"),
        ("wallpaper", "", "Hintergrund"),
        ("taskbar", "", "Taskleiste"),
        ("volume", "", "Lautstärke"),
        ("notify", "", "Benachrichtigungen"),
        ("look", "", "Aussehen"),
        ("lock", "", "Sperrbildschirm"),
        ("boot", "", "Start-Animation"),
        ("system", "", "System"),
    ];

    static readonly string[] Swatches =
        ["#38C6F4", "#0A84FF", "#7C5CFF", "#BF5AF2", "#FF6FAE", "#FF375F", "#FF7A45", "#FFB020", "#30D158", "#00C2A8", "#E5E5EA"];

    static readonly string[] FontChoices =
        ["Segoe UI", "Segoe UI Variable Display", "Bahnschrift", "Cascadia Code", "Consolas", "Georgia", "Century Gothic"];

    readonly DispatcherTimer _apply = new() { Interval = TimeSpan.FromMilliseconds(70) };
    readonly DispatcherTimer _save = new() { Interval = TimeSpan.FromMilliseconds(500) };
    readonly Dictionary<string, RadioButton> _nav = new();
    string _page = "desktop";

    public SettingsWindow()
    {
        InitializeComponent();
        SourceInitialized += (_, _) => { Native.UseDarkTitleBar(this); Native.RoundCorners(this); };

        _apply.Tick += (_, _) => { _apply.Stop(); App.Current.ApplySettings(); };
        _save.Tick += (_, _) => { _save.Stop(); SaveNow(); };
        Closed += (_, _) => { if (_save.IsEnabled) { _save.Stop(); SaveNow(); } };

        foreach (var (key, glyph, title) in Pages)
        {
            var rb = new RadioButton { Content = title, Tag = glyph, GroupName = "nav", Style = (Style)FindResource("NavItem") };
            rb.Checked += (_, _) => { if (_page != key || PageHost.Content == null) ShowPage(key); };
            _nav[key] = rb;
            Nav.Children.Add(rb);
        }
        ShowPage("desktop");
        SyncEditMode();
    }

    // ---------- Navigation ----------
    public void ShowPage(string key)
    {
        _page = key;
        if (_nav.TryGetValue(key, out var rb) && rb.IsChecked != true) rb.IsChecked = true;
        PageHost.Content = key switch
        {
            "dock" => DockPage(),
            "apps" => AppsPage(),
            "wallpaper" => WallpaperPage(),
            "taskbar" => TaskbarPage(),
            "notify" => NotifyPage(),
            "volume" => VolumePage(),
            "look" => LookPage(),
            "lock" => LockPage(),
            "boot" => BootPage(),
            "system" => SystemPage(),
            _ => DesktopPage(),
        };
        Scroller.ScrollToTop();
    }

    public void RefreshDockPage() => RefreshPage("dock");

    public void RefreshPage(string key)
    {
        if (_page != key) return;
        double offset = Scroller.VerticalOffset;
        ShowPage(key);
        Scroller.UpdateLayout();
        Scroller.ScrollToVerticalOffset(offset); // Position beim Neuaufbau behalten
    }

    public void SyncEditMode() =>
        EditButtonText.Text = App.Current.EditMode ? "Fertig mit Anordnen" : "Widgets anordnen";

    void Edit_Click(object sender, RoutedEventArgs e) => App.Current.SetEditMode(!App.Current.EditMode);
    void Min_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    void Close_Click(object sender, RoutedEventArgs e) => Close();

    void Changed()
    {
        _apply.Stop(); _apply.Start();
        _save.Stop(); _save.Start();
    }

    static void SaveNow()
    {
        try { Config.Save(); } catch (Exception ex) { Config.Log(ex); }
    }

    // =====================================================================
    //  Seiten
    // =====================================================================
    FrameworkElement DesktopPage()
    {
        var p = Page("Desktop", "Widgets liegen direkt auf deinem Desktop – immer hinter deinen Fenstern. Apps bleiben ganz normal im Vollbild.");

        p.Children.Add(Card(
            Row("Fest im Desktop verankern (experimentell)",
                "Hängt Widgets direkt in den Windows-Explorer. Kann Taskleiste und Desktop spürbar ausbremsen – bei Ruckeln ausschalten. " +
                "Ausgeschaltet liegen die Widgets trotzdem immer hinter allen Fenstern.",
                Toggle(Config.Current.EmbedInDesktop, v => Config.Current.EmbedInDesktop = v), "")));

        p.Children.Add(Card(
            Row("Widgets anordnen", "Ziehen = verschieben · Ecke ziehen oder Mausrad = Größe ändern",
                Buttons(Btn(App.Current.EditMode ? "Fertig" : "Anordnen", () => { App.Current.SetEditMode(!App.Current.EditMode); ShowPage("desktop"); }, accent: true),
                        Btn("Positionen zurücksetzen", App.Current.ResetWidgetPositions)), "")));

        var s = Config.Current;
        foreach (var (key, name, _) in App.WidgetTypes)
        {
            var c = s.Widget(key);
            var (glyph, desc) = key switch
            {
                "label" => ("", "Kleiner Schriftzug oben links"),
                "clock" => ("", "Wochentag, Uhrzeit und Datum"),
                "calendar" => ("", "Monatsübersicht mit dem heutigen Tag"),
                "visualizer" => ("", "Reagiert live auf den Sound deines PCs"),
                "media" => ("", "Song, Cover, Künstler und Steuerung"),
                "weather" => ("\uE753", "Aktuelles Wetter und die nächsten Tage"),
                "system" => ("\uE7F4", "CPU, Arbeitsspeicher und Akku"),
                "countdown" => ("\uE916", "Countdown bis zum Release \u2013 mit deinem Wallpaper"),
                _ => ("", "Deine Lieblings-Apps zum Starten"),
            };

            var rows = new List<UIElement>
            {
                Row(name, desc, Toggle(c.Enabled, v => { c.Enabled = v; }), glyph),
                Row("Größe", null, SliderBox(0.5, 2.5, c.Scale, v => $"{v * 100:0} %", v => c.Scale = v)),
                Row("Deckkraft", null, SliderBox(0.2, 1, c.Opacity, v => $"{v * 100:0} %", v => c.Opacity = v)),
            };
            switch (key)
            {
                case "label":
                    rows.Add(Row("Text", null, Input(s.LabelText, v => s.LabelText = v)));
                    break;
                case "clock":
                    rows.Add(Row("24-Stunden-Format", null, Toggle(s.Clock24h, v => s.Clock24h = v)));
                    rows.Add(Row("Sekunden anzeigen", null, Toggle(s.ClockShowSeconds, v => s.ClockShowSeconds = v)));
                    break;
                case "visualizer":
                    rows.Add(Row("Bewegen, wenn keine Musik läuft", "Ruhige, gleichmäßige Welle statt Stillstand", Toggle(s.VisualizerIdleMotion, v => s.VisualizerIdleMotion = v)));
                    rows.Add(Row("Empfindlichkeit", "Leise Musik wird automatisch verstärkt – hier zusätzlich anpassen", SliderBox(0.3, 3, s.VisualizerSensitivity, v => $"{v:0.0}×", v => s.VisualizerSensitivity = v)));
                    rows.Add(Row("Breite", null, SliderBox(150, 900, s.VisualizerWidth, v => $"{v:0} px", v => s.VisualizerWidth = v, snap: 10)));
                    rows.Add(Row("Stil", "Fließend = weiche Wellen, ruhiger fürs Auge · Zacken = wie früher", Segmented(
                        [("flow", "Fließend"), ("zigzag", "Zacken")], s.VisualizerStyle, v => s.VisualizerStyle = v, "desktop")));
                    if (s.VisualizerStyle == "zigzag")
                        rows.Add(Row("Detail", "Anzahl der Zacken", SliderBox(30, 240, s.VisualizerPoints, v => $"{v:0}", v => s.VisualizerPoints = (int)v, snap: 2)));
                    break;
                case "media":
                    rows.Add(Row("Nur Spotify", "Aus = auch andere Player (Browser, YouTube, …)", Toggle(s.MediaSpotifyOnly, v => s.MediaSpotifyOnly = v)));
                    rows.Add(Row("Ausblenden, wenn nichts läuft", null, Toggle(s.MediaHideWhenIdle, v => s.MediaHideWhenIdle = v)));
                    break;
                case "countdown":
                    rows.Add(Row("Titel", null, Input(s.CountdownTitle, v => s.CountdownTitle = v)));
                    rows.Add(Row("Release", "Datum und Uhrzeit, z. B. 05.03.2027 18:00 (Uhrzeit optional)", CountdownDateInput()));
                    rows.Add(Row("Wallpaper", string.IsNullOrEmpty(s.CountdownImage) ? "Noch kein Bild – Hintergrund in deiner Akzentfarbe" : System.IO.Path.GetFileName(s.CountdownImage),
                        Buttons(Btn("Bild wählen …", PickCountdownImage, accent: true),
                                Btn("Entfernen", () => { s.CountdownImage = null; Changed(); RefreshPage("desktop"); }))));
                    break;
                case "weather":
                    rows.Add(Row("Ort", s.WeatherPlace.Length > 0 ? $"Gefunden: {s.WeatherPlace}" : "Stadt eingeben und suchen – Wetterdaten von Open-Meteo", WeatherSearch()));
                    break;
                case "dock":
                    rows.Add(Row("Start-Knopf anzeigen", "Öffnet das FancyEngine-Startmenü", Toggle(s.DockShowStart, v => s.DockShowStart = v)));
                    rows.Add(Row("Apps im Dock", $"{s.DockItems.Count} Apps", Btn("Bearbeiten", () => ShowPage("dock"))));
                    break;
            }
            p.Children.Add(Card(rows.ToArray()));
        }
        return p;
    }

    FrameworkElement DockPage()
    {
        var p = Page("Dock", "Welche Apps im Dock erscheinen und in welcher Reihenfolge. Rechtsklick auf ein Dock-Symbol löst es ebenfalls.");
        var items = Config.Current.DockItems;

        var rows = new List<UIElement>();
        if (items.Count == 0)
            rows.Add(Row("Noch keine Apps", "Füge unten Apps hinzu.", null));
        for (int i = 0; i < items.Count; i++)
        {
            var item = items[i];
            int index = i;
            var name = new TextBox { Text = item.Name, Width = 240, HorizontalAlignment = HorizontalAlignment.Left };
            name.TextChanged += (_, _) => { item.Name = name.Text; Changed(); };
            var up = IconBtn("", "Nach links", () => Move(index, -1));
            var down = IconBtn("", "Nach rechts", () => Move(index, +1));
            var del = IconBtn("", "Entfernen", () => { items.Remove(item); Changed(); ShowPage("dock"); });
            up.IsEnabled = i > 0;
            down.IsEnabled = i < items.Count - 1;

            var g = new Grid { Margin = new Thickness(0, 8, 0, 8) };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.ColumnDefinitions.Add(new ColumnDefinition());
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var icon = DockWidget.DockIcon(item, 30);
            icon.Margin = new Thickness(0, 0, 14, 0);
            g.Children.Add(icon);
            var mid = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            mid.Children.Add(name);
            mid.Children.Add(new TextBlock { Text = item.Path, FontSize = 11, Foreground = Subtle, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(2, 4, 0, 0) });
            Grid.SetColumn(mid, 1);
            g.Children.Add(mid);
            var btns = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0), Children = { up, down, del } };
            Grid.SetColumn(btns, 2);
            g.Children.Add(btns);
            rows.Add(g);
        }
        p.Children.Add(Card(rows.ToArray()));

        p.Children.Add(Section("App hinzufügen"));
        p.Children.Add(AppPicker("Klicke auf eine App, um sie ans Dock zu heften.", App.Current.PinToDock));
        return p;

        void Move(int i, int dir)
        {
            int j = i + dir;
            if (j < 0 || j >= items.Count) return;
            (items[i], items[j]) = (items[j], items[i]);
            Changed();
            RefreshPage("dock");
        }
    }

    FrameworkElement AppsPage()
    {
        var p = Page("Desktop-Apps", "Die normalen Windows-Symbole werden ausgeblendet. Lege nur die Apps auf den Desktop, die du willst – jede ist ein eigenes Widget, das du frei verschieben und vergrößern kannst.");
        var s = Config.Current;

        p.Children.Add(Card(
            Row("Windows-Desktopsymbole ausblenden", "Wie Rechtsklick → Ansicht → Desktopsymbole anzeigen. Beim Beenden von FancyEngine kommen sie zurück.",
                Toggle(s.HideDesktopIcons, v => s.HideDesktopIcons = v), ""),
            Row("Symbolgröße", "Für alle Desktop-Apps (einzelne kannst du im Anordnen-Modus an der Ecke ziehen)",
                SliderBox(28, 96, s.DesktopIconSize, v => $"{v:0} px", v => s.DesktopIconSize = v, snap: 2), ""),
            Row("Anordnen", "Ziehen = verschieben · Ecke oder Mausrad = Größe",
                Btn(App.Current.EditMode ? "Fertig" : "Widgets anordnen", () => { App.Current.SetEditMode(!App.Current.EditMode); RefreshPage("apps"); }, accent: true), "")));

        // ---- Aktuelle Desktop-Apps ----
        var apps = s.DesktopApps;
        p.Children.Add(Section($"Auf dem Desktop ({apps.Count})"));
        var rows = new List<UIElement>();
        if (apps.Count == 0)
            rows.Add(Row("Noch keine Apps auf dem Desktop", "Übernimm deine bisherigen Symbole oder füge unten einzelne Apps hinzu.", null, ""));
        foreach (var app in apps.ToList())
        {
            var name = new TextBox { Text = app.Name, Width = 240, HorizontalAlignment = HorizontalAlignment.Left };
            name.TextChanged += (_, _) => { app.Name = name.Text; Changed(); };
            var g = new Grid { Margin = new Thickness(0, 8, 0, 8) };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.ColumnDefinitions.Add(new ColumnDefinition());
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var icon = DockWidget.DockIcon(new DockItem { Name = app.Name, Path = app.Path }, 30);
            icon.Margin = new Thickness(0, 0, 14, 0);
            g.Children.Add(icon);
            var mid = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            mid.Children.Add(name);
            mid.Children.Add(new TextBlock { Text = app.Path, FontSize = 11, Foreground = Subtle, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(2, 4, 0, 0) });
            Grid.SetColumn(mid, 1);
            g.Children.Add(mid);
            var del = IconBtn("", "Vom Desktop entfernen", () => App.Current.RemoveDesktopApp(app));
            del.Margin = new Thickness(12, 0, 0, 0);
            Grid.SetColumn(del, 2);
            g.Children.Add(del);
            rows.Add(g);
        }
        p.Children.Add(Card(rows.ToArray()));

        // ---- Von deinem bisherigen Desktop ----
        var folder = ShellSettings.DesktopFolderItems()
            .Where(f => !apps.Any(a => string.Equals(a.Path, f.Path, StringComparison.OrdinalIgnoreCase))).ToList();
        p.Children.Add(Section("Von deinem Windows-Desktop"));
        var chips = new WrapPanel { Margin = new Thickness(0, 4, 0, 8) };
        foreach (var f in folder)
        {
            var chip = new Border
            {
                CornerRadius = new CornerRadius(10), Padding = new Thickness(8, 6, 12, 6), Margin = new Thickness(0, 0, 8, 8), Cursor = Cursors.Hand,
                Background = new SolidColorBrush(Color.FromArgb(0x12, 255, 255, 255)), ToolTip = "Zum Desktop hinzufügen",
                Child = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Children =
                    {
                        DockWidget.DockIcon(new DockItem { Name = f.Name, Path = f.Path }, 22),
                        new TextBlock { Text = f.Name, Foreground = Brushes.White, FontSize = 13, Margin = new Thickness(8, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center },
                        new TextBlock { Text = "", FontFamily = (FontFamily)FindResource("IconFont"), Foreground = Subtle, FontSize = 11, VerticalAlignment = VerticalAlignment.Center }
                    }
                }
            };
            chip.MouseLeftButtonUp += (_, _) => App.Current.AddDesktopApp(f.Name, f.Path);
            chips.Children.Add(chip);
        }
        var importAll = Btn($"Alle übernehmen ({folder.Count})", () => App.Current.ImportDesktopIcons(), accent: true);
        importAll.IsEnabled = folder.Count > 0;
        p.Children.Add(Card(
            Row("Bisherige Desktopsymbole", folder.Count == 0 ? "Alles schon übernommen." : "Klicke einzelne an oder übernimm alle auf einmal.", importAll, ""),
            chips));

        p.Children.Add(Section("Andere App hinzufügen"));
        p.Children.Add(AppPicker("Klicke auf eine App, um sie auf den Desktop zu legen.", App.Current.AddDesktopApp));
        return p;
    }

    FrameworkElement WallpaperPage()
    {
        var p = Page("Hintergrund", "Videos als animierter Hintergrund – oder ein Bild. Videos pausieren automatisch, sobald ein Fenster den Desktop verdeckt.");
        var s = Config.Current;

        void Use(string? file)
        {
            s.WallpaperFile = file;
            SaveNow();
            WallpaperEngine.Apply();
            RefreshPage("wallpaper");
        }

        var add = Btn("Video oder Bild hinzufügen …", () =>
        {
            var d = new OpenFileDialog
            {
                Filter = "Videos & Bilder|*.mp4;*.m4v;*.wmv;*.mov;*.avi;*.mkv;*.jpg;*.jpeg;*.png;*.bmp;*.webp;*.jfif|Alle Dateien|*.*",
                Multiselect = true
            };
            if (d.ShowDialog(this) != true) return;
            string? last = null;
            foreach (var f in d.FileNames)
            {
                try { last = WallpaperEngine.Import(f); }
                catch (Exception ex) { Config.Log(ex); }
            }
            if (last != null) Use(last);
        }, accent: true);
        var folder = Btn("Ordner öffnen", () =>
        {
            System.IO.Directory.CreateDirectory(Config.WallpaperDir);
            Process.Start(new ProcessStartInfo(Config.WallpaperDir) { UseShellExecute = true })?.Dispose();
        });

        // ---- Galerie ----
        var gallery = new WrapPanel { Margin = new Thickness(0, 6, 0, 10) };
        gallery.Children.Add(Tile(null, "Windows-Standard", s.WallpaperFile == null));
        foreach (var f in WallpaperEngine.Library())
            gallery.Children.Add(Tile(f, System.IO.Path.GetFileNameWithoutExtension(f), string.Equals(f, s.WallpaperFile, StringComparison.OrdinalIgnoreCase)));

        p.Children.Add(Card(Row("Deine Hintergründe", "Klicke auf ein Video oder Bild, um es zu verwenden. Rechtsklick = entfernen.", Buttons(folder, add), ""), gallery));

        p.Children.Add(Card(
            Row("Ton aus", "Video-Hintergründe laufen stumm", Toggle(s.WallpaperMuted, v => { s.WallpaperMuted = v; WallpaperEngine.Apply(); }), ""),
            Row("Pausieren, wenn verdeckt", "Spart Leistung: Video stoppt, sobald ein maximiertes Fenster oder Spiel den Desktop verdeckt",
                Toggle(s.WallpaperPauseWhenCovered, v => s.WallpaperPauseWhenCovered = v), "")));
        return p;

        FrameworkElement Tile(string? file, string name, bool selected)
        {
            var thumb = file == null ? null : IconLoader.Thumbnail(file, 256);
            var img = new Border
            {
                Height = 96, CornerRadius = new CornerRadius(8),
                Background = thumb != null ? new ImageBrush(thumb) { Stretch = Stretch.UniformToFill } : new SolidColorBrush(Color.FromArgb(0x18, 255, 255, 255)),
                Child = thumb == null
                    ? new TextBlock { Text = file == null ? "" : "", FontFamily = (FontFamily)FindResource("IconFont"), FontSize = 24, Foreground = Subtle, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }
                    : null
            };
            var badge = file != null && WallpaperEngine.IsVideo(file)
                ? new Border { CornerRadius = new CornerRadius(4), Padding = new Thickness(6, 2, 6, 2), Margin = new Thickness(6), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Background = new SolidColorBrush(Color.FromArgb(0xB0, 0, 0, 0)), Child = new TextBlock { Text = "VIDEO", FontSize = 9.5, FontWeight = FontWeights.Bold, Foreground = Brushes.White } }
                : null;
            var top = new Grid { Children = { img } };
            if (badge != null) top.Children.Add(badge);
            var tile = new Border
            {
                Width = 172, Margin = new Thickness(0, 0, 12, 12), Padding = new Thickness(4), CornerRadius = new CornerRadius(11), Cursor = Cursors.Hand,
                BorderThickness = new Thickness(2), BorderBrush = Brushes.Transparent,
                Child = new StackPanel { Children = { top, new TextBlock { Text = name, Foreground = Brushes.White, FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(2, 6, 2, 2) } } }
            };
            if (selected) tile.SetResourceReference(Border.BorderBrushProperty, "AccentBrush");
            tile.MouseLeftButtonUp += (_, _) => Use(file);
            if (file != null)
            {
                var del = new MenuItem { Header = "Aus der Bibliothek entfernen" };
                del.Click += (_, _) =>
                {
                    if (string.Equals(s.WallpaperFile, file, StringComparison.OrdinalIgnoreCase)) { s.WallpaperFile = null; WallpaperEngine.Apply(); }
                    try { System.IO.File.Delete(file); } catch (Exception ex) { Config.Log(ex); }
                    SaveNow();
                    RefreshPage("wallpaper");
                };
                tile.ContextMenu = new ContextMenu { Items = { del } };
            }
            return tile;
        }
    }

    FrameworkElement TaskbarPage()
    {
        var p = Page("Taskleiste", "Durchsichtige, unscharfe oder Acryl-Taskleiste – je nach Situation anders. Übernommen aus deiner TranslucentTB-Einstellung.");
        var s = Config.Current;

        var import = Btn("TranslucentTB-Einstellung laden", () =>
        {
            var backup = System.IO.Path.Combine(Config.Dir, "Backup", "translucenttb-settings.json");
            if (System.IO.File.Exists(backup) && TaskbarEngine.ImportTranslucentTB(backup)) { Changed(); RefreshPage("taskbar"); }
        });
        import.IsEnabled = System.IO.File.Exists(System.IO.Path.Combine(Config.Dir, "Backup", "translucenttb-settings.json"));
        p.Children.Add(Card(
            Row("Auf dem Desktop ausblenden", "Ist kein Fenster offen, verschwindet die Taskleiste. Maus an den unteren Rand = sie klappt aus.", Toggle(s.TaskbarHideOnDesktop, v => s.TaskbarHideOnDesktop = v), "\uE73F"),
            Row("Taskleiste anpassen", "Aus = normales Windows-Aussehen", Toggle(s.TaskbarEnabled, v => s.TaskbarEnabled = v), ""),
            Row("Gesicherte Einstellung", "Deine alte TranslucentTB-Konfiguration erneut übernehmen", import, "")));

        string[] accents = ["normal", "opaque", "clear", "blur", "acrylic"];
        string[] labels = ["Normal", "Deckend", "Klar", "Unscharf", "Acryl"];
        foreach (var (key, name, desc) in TaskbarAppearance.States)
        {
            var a = s.TaskbarStates.TryGetValue(key, out var x) ? x : s.TaskbarStates[key] = new TaskbarAppearance();
            var seg = new StackPanel { Orientation = Orientation.Horizontal };
            for (int i = 0; i < accents.Length; i++)
            {
                var acc = accents[i];
                var b = new Button { Content = labels[i], Padding = new Thickness(12, 6, 12, 6), Margin = new Thickness(i == 0 ? 0 : 4, 0, 0, 0) };
                b.Style = (Style)FindResource(a.Accent == acc ? "AccentButton" : "FlatButton");
                b.Click += (_, _) => { a.Accent = acc; Changed(); RefreshPage("taskbar"); };
                seg.Children.Add(b);
            }
            var color = Input(a.Color, v => { if (Theme.TryParse(v, out _)) a.Color = v.Trim(); }, 120);
            var rows = new List<UIElement>
            {
                Row(name, desc.Length > 0 ? desc : null, key == "desktop" ? null : Toggle(a.Enabled, v => a.Enabled = v)),
                Row("Effekt", null, seg),
            };
            if (a.Accent != "normal")
                rows.Add(Row("Farbe", "#AARRGGBB – AA = Deckkraft (00 = ganz durchsichtig)", color));
            p.Children.Add(Card(rows.ToArray()));
        }
        return p;
    }

    /// <summary>Durchsuchbare Liste aller installierten Apps + Dateiauswahl.</summary>
    Border AppPicker(string hintText, Action<string, string> onPick)
    {
        var search = new TextBox();
        var hint = new TextBlock { Text = "Apps durchsuchen …", Foreground = Subtle, IsHitTestVisible = false, Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, FontSize = 14 };
        var list = new ListBox
        {
            Height = 300, Background = Brushes.Transparent, BorderThickness = new Thickness(0), Margin = new Thickness(0, 10, 0, 6),
            ItemContainerStyle = (Style)FindResource("DarkListItem")
        };
        ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
        VirtualizingPanel.SetIsVirtualizing(list, true);
        list.ItemTemplate = AppTemplate();
        List<AppEntry> all = new();
        void Filter()
        {
            var q = search.Text.Trim();
            hint.Visibility = q.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            list.ItemsSource = q.Length == 0 ? all : all.Where(a => a.Name.Contains(q, StringComparison.CurrentCultureIgnoreCase)).ToList();
        }
        search.TextChanged += (_, _) => Filter();
        list.MouseLeftButtonUp += (_, e) =>
        {
            if (ItemsControl.ContainerFromElement(list, (DependencyObject)e.OriginalSource) is ListBoxItem { DataContext: AppEntry a })
                onPick(a.Name, a.Target);
        };
        _ = LoadApps();
        async System.Threading.Tasks.Task LoadApps()
        {
            all = await AppIndex.GetAsync();
            Filter();
        }

        var file = Btn("Programm oder Verknüpfung wählen …", () =>
        {
            var d = new OpenFileDialog { Filter = "Programme & Verknüpfungen|*.exe;*.lnk;*.url;*.bat|Alle Dateien|*.*" };
            if (d.ShowDialog(this) == true)
                onPick(System.IO.Path.GetFileNameWithoutExtension(d.FileName), d.FileName);
        });
        var searchGrid = new Grid { Children = { search, hint } };
        return Card(new StackPanel
        {
            Margin = new Thickness(0, 12, 0, 12),
            Children = { searchGrid, list, new TextBlock { Text = hintText, Foreground = Subtle, FontSize = 12, Margin = new Thickness(2, 0, 0, 10) }, file }
        });
    }

    FrameworkElement LookPage()
    {
        var p = Page("Aussehen", "Farbe und Schrift für Widgets, Dock, Start-Animation und Sperrbildschirm.");
        var s = Config.Current;

        var hex = Input(s.Accent, v =>
        {
            if (!Theme.TryParse(v, out _)) return;
            s.Accent = v.Trim();
            Theme.Apply(s.Accent);
        }, 140);
        var swatches = new WrapPanel { Margin = new Thickness(0, 4, 0, 14) };
        foreach (var c in Swatches)
        {
            Theme.TryParse(c, out var col);
            bool selected = string.Equals(c, s.Accent, StringComparison.OrdinalIgnoreCase);
            var dot = new Grid { Width = 38, Height = 38, Margin = new Thickness(0, 0, 10, 10), Cursor = Cursors.Hand, ToolTip = c };
            dot.Children.Add(new Ellipse { Stroke = selected ? Brushes.White : Brushes.Transparent, StrokeThickness = 2 });
            dot.Children.Add(new Ellipse { Margin = new Thickness(5), Fill = new SolidColorBrush(col) });
            dot.MouseLeftButtonUp += (_, _) => { hex.Text = c; ShowPage("look"); };
            swatches.Children.Add(dot);
        }
        p.Children.Add(Card(
            Row("Akzentfarbe", "Für die Welle, den Kalender, Schalter und Hervorhebungen", null, ""),
            swatches,
            Row("Eigene Farbe", "Hex-Wert, z. B. #38C6F4", hex)));

        var barColor = Input(s.TitlebarColor, v => { if (Theme.TryParse(v, out _)) s.TitlebarColor = v.Trim(); }, 140);
        p.Children.Add(Card(
            Row("Titelleisten einfärben", "Alle Programmfenster bekommen eine dunkle Leiste im FancyEngine-Look statt der Windows-Farbe", Toggle(s.TitlebarEnabled, v => s.TitlebarEnabled = v), ""),
            Row("Leistenfarbe", null, Segmented(
                [("#17171D", "Nacht"), ("#000000", "Schwarz"), ("#1A1726", "Violett"), ("#111C24", "Blaugrau")],
                s.TitlebarColor.ToUpperInvariant(), v => s.TitlebarColor = v, "look")),
            Row("Eigene Leistenfarbe", "Hex-Wert, z. B. #17171D", barColor),
            Row("Akzent-Rand am aktiven Fenster", "Dünner Rand in deiner Akzentfarbe – inaktive Fenster werden gedimmt", Toggle(s.TitlebarAccentBorder, v => s.TitlebarAccentBorder = v))));

        var fonts = new WrapPanel { Margin = new Thickness(0, 4, 0, 12) };
        var installed = new HashSet<string>(Fonts.SystemFontFamilies.Select(f => f.Source), StringComparer.OrdinalIgnoreCase);
        foreach (var f in FontChoices.Where(installed.Contains))
        {
            bool sel = string.Equals(f, s.Font, StringComparison.OrdinalIgnoreCase);
            var tile = new Border
            {
                Width = 150, Height = 84, Margin = new Thickness(0, 0, 10, 10), CornerRadius = new CornerRadius(10), Cursor = Cursors.Hand,
                Background = new SolidColorBrush(Color.FromArgb(0x10, 255, 255, 255)), BorderThickness = new Thickness(sel ? 2 : 1),
                Child = new StackPanel
                {
                    VerticalAlignment = VerticalAlignment.Center,
                    Children =
                    {
                        new TextBlock { Text = "23:49", FontFamily = new FontFamily(f), FontSize = 28, FontWeight = FontWeights.Light, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center },
                        new TextBlock { Text = f, FontSize = 11, Foreground = Subtle, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 2, 0, 0) }
                    }
                }
            };
            if (sel) tile.SetResourceReference(Border.BorderBrushProperty, "AccentBrush");
            else tile.BorderBrush = new SolidColorBrush(Color.FromArgb(0x18, 255, 255, 255));
            tile.MouseLeftButtonUp += (_, _) => { s.Font = f; Changed(); ShowPage("look"); };
            fonts.Children.Add(tile);
        }
        p.Children.Add(Card(Row("Schrift", "Für Uhr, Datum, Kalender und Start-Animation", null, ""), fonts));

        p.Children.Add(Card(Row("Name", "Erscheint in der Start-Animation und auf dem Sperrbildschirm",
            Input(s.Title, v => s.Title = v.Trim().Length > 0 ? v.Trim() : "FancyEngine"), "")));
        return p;
    }

    FrameworkElement LockPage()
    {
        var p = Page("Sperrbildschirm", "Eigener Sperrbildschirm mit PIN. Er ist ein Komfort-Schutz und ersetzt nicht die Windows-Anmeldung.");
        var s = Config.Current;

        var current = new PasswordBox { Width = 200, MaxLength = 12 };
        var pin1 = new PasswordBox { Width = 200, MaxLength = 12 };
        var pin2 = new PasswordBox { Width = 200, MaxLength = 12 };
        var msg = new TextBlock { FontSize = 12.5, Foreground = new SolidColorBrush(Color.FromRgb(0xFF, 0x6B, 0x6B)), TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };

        var save = Btn("PIN speichern", () =>
        {
            if (Config.HasPin && !Config.VerifyPin(current.Password)) { msg.Text = "Die aktuelle PIN ist falsch."; return; }
            if (!Config.IsValidPin(pin1.Password)) { msg.Text = "Die PIN muss aus 4–12 Ziffern bestehen."; return; }
            if (pin1.Password != pin2.Password) { msg.Text = "Die PINs stimmen nicht überein."; return; }
            Config.SetPin(pin1.Password);
            SaveNow();
            App.Current.ApplySettings();
            ShowPage("lock");
        }, accent: true);
        var remove = Btn("PIN entfernen", () =>
        {
            if (!Config.VerifyPin(current.Password)) { msg.Text = "Zum Entfernen bitte die aktuelle PIN eingeben."; return; }
            Config.RemovePin();
            SaveNow();
            App.Current.ApplySettings();
            ShowPage("lock");
        });

        var status = new Border
        {
            CornerRadius = new CornerRadius(10), Padding = new Thickness(10, 4, 10, 4),
            Background = new SolidColorBrush(Config.HasPin ? Color.FromArgb(0x30, 0x30, 0xD1, 0x58) : Color.FromArgb(0x30, 0xFF, 0xB0, 0x20)),
            Child = new TextBlock { Text = Config.HasPin ? "Aktiv" : "Keine PIN", Foreground = Brushes.White, FontSize = 12, FontWeight = FontWeights.SemiBold }
        };
        var pinRows = new List<UIElement>
        {
            Row("PIN", Config.HasPin ? $"Eingerichtet ({s.PinLength} Ziffern)" : "Lege eine PIN fest, damit der Sperrbildschirm aktiv wird.", status, "")
        };
        if (Config.HasPin) pinRows.Add(Row("Aktuelle PIN", null, current));
        pinRows.Add(Row(Config.HasPin ? "Neue PIN" : "PIN", "4–12 Ziffern", pin1));
        pinRows.Add(Row("PIN bestätigen", null, pin2));
        pinRows.Add(Row("", null, Buttons(Config.HasPin ? new FrameworkElement[] { remove, save } : new FrameworkElement[] { save }), content: msg));
        p.Children.Add(Card(pinRows.ToArray()));

        var wall = Input(s.WallpaperPath ?? "", v => s.WallpaperPath = string.IsNullOrWhiteSpace(v) ? null : v.Trim(), 220);
        p.Children.Add(Card(
            Row("Beim Start sperren", null, Toggle(s.LockOnStart, v => s.LockOnStart = v), ""),
            Row("Nach dem Standby sperren", null, Toggle(s.LockOnResume, v => s.LockOnResume = v), ""),
            Row("Automatisch sperren", "Nach Inaktivität – nicht, während ein Spiel oder Video im Vollbild läuft",
                SliderBox(0, 60, s.AutoLockMinutes, v => v < 1 ? "aus" : $"{v:0} min", v => s.AutoLockMinutes = (int)v, snap: 1), ""),
            Row("Hintergrund", "Leer = dein Windows-Hintergrund", Buttons(wall, Btn("…", () =>
            {
                var d = new OpenFileDialog { Filter = "Bilder|*.jpg;*.jpeg;*.png;*.bmp;*.webp|Alle Dateien|*.*" };
                if (d.ShowDialog(this) == true) wall.Text = d.FileName;
            })), ""),
            Row("Ausprobieren", Config.HasPin ? "Sperrt sofort" : "Erst eine PIN festlegen", Btn("Jetzt sperren", () => { SaveNow(); App.Current.Lock(); }), "")));
        return p;
    }

    FrameworkElement BootPage()
    {
        var p = Page("Start-Animation", "Wird beim Start von FancyEngine gezeigt. Eine Taste oder ein Klick überspringt sie.");
        var s = Config.Current;
        var video = Input(s.BootVideoPath ?? "", v => s.BootVideoPath = string.IsNullOrWhiteSpace(v) ? null : v.Trim(), 220);
        p.Children.Add(Card(
            Row("Start-Animation abspielen", null, Toggle(s.BootAnimation, v => s.BootAnimation = v), ""),
            Row("Maximale Dauer", "Danach wird das Intro ausgeblendet, auch bei langen Videos",
                SliderBox(1, 30, s.BootMaxSeconds, v => $"{v:0} s", v => s.BootMaxSeconds = v, snap: 1), ""),
            Row("Name", "Großer Schriftzug in der Animation", Input(s.Title, v => s.Title = v.Trim().Length > 0 ? v.Trim() : "FancyEngine"), ""),
            Row("Untertitel", "Platzhalter wie {user} oder {os} erlaubt (siehe unten)", Input(s.BootSubtitle, v => s.BootSubtitle = v), ""),
            Row("Eigenes Video", "Optional: .mp4 / .wmv statt der eingebauten Animation", Buttons(video, Btn("…", () =>
            {
                var d = new OpenFileDialog { Filter = "Videos|*.mp4;*.wmv;*.avi;*.mov|Alle Dateien|*.*" };
                if (d.ShowDialog(this) == true) video.Text = d.FileName;
            })), ""),
            Row("Vorschau", null, Btn("Abspielen", () => { SaveNow(); App.Current.PlayBoot(null); }, accent: true), "")));

        // ---- Text über dem Video ----
        p.Children.Add(Section("Text über dem Video"));
        var text = new TextBox
        {
            Text = s.BootOverlayText, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 96,
            VerticalContentAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 4, 0, 10)
        };
        var preview = new TextBlock { Foreground = Subtle, FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(2, 0, 0, 12) };
        void UpdatePreview() => preview.Text = "Vorschau: " + Txt.Expand(text.Text).Replace("\r", "").Replace("\n", "  ·  ");
        text.TextChanged += (_, _) => { s.BootOverlayText = text.Text; UpdatePreview(); Changed(); };
        UpdatePreview();

        var chips = new WrapPanel { Margin = new Thickness(0, 0, 0, 10) };
        foreach (var (key, desc) in Txt.Placeholders)
        {
            var chip = new Border
            {
                CornerRadius = new CornerRadius(8), Padding = new Thickness(10, 5, 10, 5), Margin = new Thickness(0, 0, 8, 8), Cursor = Cursors.Hand,
                Background = new SolidColorBrush(Color.FromArgb(0x14, 255, 255, 255)), ToolTip = desc + " – klicken zum Einfügen",
                Child = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Children =
                    {
                        new TextBlock { Text = key, Foreground = Brushes.White, FontSize = 12.5, FontFamily = new FontFamily("Cascadia Mono, Consolas") },
                        new TextBlock { Text = desc, Foreground = Subtle, FontSize = 11.5, Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center }
                    }
                }
            };
            chip.MouseLeftButtonUp += (_, _) =>
            {
                int at = text.CaretIndex;
                text.Text = text.Text.Insert(at, key);
                text.CaretIndex = at + key.Length;
                text.Focus();
            };
            chips.Children.Add(chip);
        }

        string[] posKeys = ["top", "center", "bottom"];
        string[] posNames = ["Oben", "Mitte", "Unten"];
        var pos = new StackPanel { Orientation = Orientation.Horizontal };
        for (int i = 0; i < posKeys.Length; i++)
        {
            var k = posKeys[i];
            var b = new Button { Content = posNames[i], Padding = new Thickness(14, 6, 14, 6), Margin = new Thickness(i == 0 ? 0 : 4, 0, 0, 0) };
            b.Style = (Style)FindResource(s.BootOverlayPosition == k ? "AccentButton" : "FlatButton");
            b.Click += (_, _) => { s.BootOverlayPosition = k; Changed(); RefreshPage("boot"); };
            pos.Children.Add(b);
        }

        p.Children.Add(Card(
            Row("Text anzeigen", "Wird über deinem eigenen Start-Video eingeblendet. Erste Zeile = groß, weitere Zeilen = klein.",
                Toggle(s.BootOverlayEnabled, v => s.BootOverlayEnabled = v), ""),
            new StackPanel
            {
                Margin = new Thickness(0, 8, 0, 4),
                Children =
                {
                    text, preview,
                    new TextBlock { Text = "Platzhalter (klicken zum Einfügen):", Foreground = Subtle, FontSize = 12, Margin = new Thickness(2, 0, 0, 8) },
                    chips
                }
            },
            Row("Position", null, pos, ""),
            Row("Schriftgröße", "Größe der ersten Zeile", SliderBox(20, 120, s.BootOverlaySize, v => $"{v:0} px", v => s.BootOverlaySize = v, snap: 2), "")));
        return p;
    }

    FrameworkElement VolumePage()
    {
        var p = Page("Lautstärke", "Hol das Maximum aus deinem Sound heraus: Alle Apps auf 100 % plus echter System-Booster über 100 % – ideal, wenn YouTube leiser ist als Spotify.");
        var s = Config.Current;

        // ---- Großer Maximum-Knopf ----
        var maxAll = Btn("Alles auf Maximum", () =>
        {
            VolumeEngine.MaxAllOutputs();
            VolumeEngine.MaxAllMics(boost: true);
            if (s.BoostOutputDb < 0.1f && VolumeEngine.ApoConfigDir() != null)
            {
                s.BoostOutputDb = 10f;
                s.BoostLoudness = true;
                s.VolumeKeepMax = true;
                Changed();
                VolumeEngine.ApplyBoost();
            }
            VolumeEngine.PlayTestTone();
            RefreshPage("volume");
        }, accent: true);
        maxAll.Padding = new Thickness(22, 12, 22, 12);
        maxAll.FontSize = 14.5;
        p.Children.Add(Card(
            Row("Maximale Lautstärke", "Stellt Headset/Lautsprecher, alle Apps (Chrome, Spotify, …) und Mikrofon auf 100 % und aktiviert bei Bedarf direkt den Booster (+10 dB).", maxAll, "")));

        p.Children.Add(BoostCard());

        // ---- Ausgabe ----
        p.Children.Add(Section("Kopfhörer & Lautsprecher"));
        var outRows = new List<UIElement>
        {
            Row("Gesamtlautstärke", VolumeEngine.OutputName(), LiveSlider(VolumeEngine.GetOutput(), VolumeEngine.SetOutput), "")
        };
        var apps = VolumeEngine.GetApps();
        if (apps.Count == 0)
            outRows.Add(Row("Apps", "Gerade spielt keine App Ton ab.", null));
        foreach (var a in apps)
        {
            int pid = a.Pid;
            outRows.Add(Row(a.Name, a.Muted ? "Stumm" : null, LiveSlider(a.Volume, v => VolumeEngine.SetApp(pid, v))));
        }
        outRows.Add(Row("", null, Buttons(
            Btn("Alle Apps auf 100 %", () => { VolumeEngine.MaxAllOutputs(); RefreshPage("volume"); }),
            Btn("Aktualisieren", () => RefreshPage("volume")))));
        p.Children.Add(Card(outRows.ToArray()));

        // ---- Mikrofon ----
        p.Children.Add(Section("Mikrofon"));
        var micRows = new List<UIElement>
        {
            Row("Mikrofon-Pegel", VolumeEngine.MicName(), LiveSlider(VolumeEngine.GetMic(), VolumeEngine.SetMic), "")
        };
        foreach (var b in VolumeEngine.GetMicBoost())
        {
            if (b.MaxDb - b.MinDb < 0.5f) continue;
            string name = b.Name;
            var sl = new Slider { Minimum = b.MinDb, Maximum = b.MaxDb, Value = Math.Clamp(b.Db, b.MinDb, b.MaxDb), Width = 220 };
            var lbl = new TextBlock { Text = $"{b.Db:+0;-0;0} dB", Width = 58, TextAlignment = TextAlignment.Right, Foreground = Subtle, FontSize = 13, VerticalAlignment = VerticalAlignment.Center };
            sl.ValueChanged += (_, e) => { lbl.Text = $"{e.NewValue:+0;-0;0} dB"; VolumeEngine.SetMicBoost(name, (float)e.NewValue); };
            micRows.Add(Row(name, $"Verstärkung {b.MinDb:0} bis {b.MaxDb:+0} dB", new StackPanel { Orientation = Orientation.Horizontal, Children = { sl, lbl } }));
        }
        micRows.Add(Row("", "Volle Verstärkung macht dich sehr laut – je nach Mikrofon rauscht es dann etwas mehr.", Buttons(
            Btn("Mikrofon auf Maximum", () => { VolumeEngine.MaxAllMics(boost: true); RefreshPage("volume"); }, accent: true))));
        p.Children.Add(Card(micRows.ToArray()));

        // ---- Automatik ----
        p.Children.Add(Section("Automatisch"));
        p.Children.Add(Card(
            Row("Ton immer auf Maximum halten", "Setzt Headset und jede App (z. B. Browser/YouTube) alle paar Sekunden wieder auf 100 % – auch nach Neustart.",
                Toggle(s.VolumeKeepMax, v => s.VolumeKeepMax = v), ""),
            Row("Mikrofon immer auf Maximum halten", "Falls Discord, Spiele oder Windows den Pegel wieder herunterregeln.",
                Toggle(s.VolumeKeepMicMax, v => s.VolumeKeepMicMax = v), null),
            Row("Dabei auch Mikrofon-Verstärkung maximal", null,
                Toggle(s.VolumeKeepMicBoost, v => s.VolumeKeepMicBoost = v), null),
            Row("Bei Anrufen nichts leiser machen", "Windows senkt sonst andere Töne um 80 %, sobald Discord & Co. ein Gespräch erkennen.",
                LiveToggle(VolumeEngine.DuckingOff, v => VolumeEngine.DuckingOff = v), null)));

        p.Children.Add(Card(
            Row("Windows-Sound-Verbesserungen", "Optional für noch gleichmäßigere Lautstärke: Gerät → Eigenschaften → Verbesserungen → „Lautstärkeausgleich“.",
                Btn("Windows-Sound öffnen", () =>
                {
                    try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("mmsys.cpl") { UseShellExecute = true }); }
                    catch (Exception ex) { Config.Log(ex); }
                }), "")));
        return p;
    }

    /// <summary>Booster über 100 % mit Equalizer APO – oder Anleitung, falls es fehlt.</summary>
    FrameworkElement BoostCard()
    {
        var s = Config.Current;
        var wrap = new StackPanel();
        wrap.Children.Add(Section("Booster – lauter als 100 %"));

        if (VolumeEngine.ApoConfigDir() == null)
        {
            wrap.Children.Add(Card(
                Row("Equalizer APO fehlt", "Windows kann höchstens 100 %. Für mehr braucht es das kostenlose Equalizer APO: herunterladen, installieren, im Fenster dein Headset UND dein Mikrofon anhaken, PC neu starten.",
                    Btn("Download-Seite öffnen", () =>
                    {
                        try { Process.Start(new ProcessStartInfo("https://sourceforge.net/projects/equalizerapo/") { UseShellExecute = true }); }
                        catch (Exception ex) { Config.Log(ex); }
                    }, accent: true), ""),
                Row("Schon installiert?", null, Btn("Erneut prüfen", () => RefreshPage("volume")))));
            return wrap;
        }

        var msg = new TextBlock { FontSize = 12.5, Foreground = new SolidColorBrush(Color.FromRgb(0xFF, 0x6B, 0x6B)), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) };
        var debounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(80) };
        debounce.Tick += (_, _) =>
        {
            debounce.Stop();
            msg.Text = VolumeEngine.ApplyBoost() ?? "";
        };

        static string BoostLabel(double db)
        {
            int pct = (int)Math.Round(100 + db / VolumeEngine.BoostMaxDb * 300);
            return db < 0.5 ? "100 % (0 dB)" : $"{pct} % (+{db:0} dB)";
        }

        Slider? outSlider = null;
        FrameworkElement BoostSlider(float value, Action<float> set, bool isOutput)
        {
            var sl = new Slider { Minimum = 0, Maximum = VolumeEngine.BoostMaxDb, Value = Math.Clamp(value, 0, VolumeEngine.BoostMaxDb), Width = 200, TickFrequency = 1, IsSnapToTickEnabled = true };
            var lbl = new TextBlock { Text = BoostLabel(sl.Value), Width = 96, TextAlignment = TextAlignment.Right, Foreground = Subtle, FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center };
            sl.ValueChanged += (_, e) =>
            {
                lbl.Text = BoostLabel(e.NewValue);
                set((float)e.NewValue);
                Changed();
                debounce.Stop();
                debounce.Start();
            };
            if (isOutput) outSlider = sl;
            return new StackPanel { Orientation = Orientation.Horizontal, Children = { sl, lbl } };
        }

        void SetPreset(float db)
        {
            s.BoostOutputDb = db;
            if (db > 0.5f) VolumeEngine.MaxAllOutputs();
            if (outSlider != null) outSlider.Value = db;
            Changed();
            msg.Text = VolumeEngine.ApplyBoost() ?? "";
            VolumeEngine.PlayTestTone();
        }

        var presets = new WrapPanel { Margin = new Thickness(0, 2, 0, 2) };
        foreach (var (label, db) in new (string, float)[] { ("Normal", 0), ("Laut +6 dB", 6), ("Sehr laut +12 dB", 12), ("Max +20 dB", 20) })
        {
            var b = Btn(label, () => SetPreset(db), accent: Math.Abs(s.BoostOutputDb - db) < 0.5f && db > 0);
            b.Padding = new Thickness(12, 6, 12, 6);
            b.FontSize = 12.5;
            b.Margin = new Thickness(0, 0, 6, 0);
            presets.Children.Add(b);
        }
        var testBtn = Btn("Testton", VolumeEngine.PlayTestTone);
        testBtn.Padding = new Thickness(12, 6, 12, 6);
        testBtn.FontSize = 12.5;
        presets.Children.Add(testBtn);

        bool apoActive = VolumeEngine.IsApoEnabledOnDefault(NAudio.CoreAudioApi.DataFlow.Render);
        var statusBrush = new SolidColorBrush(apoActive ? Color.FromRgb(0x30, 0xD1, 0x58) : Color.FromRgb(0xFF, 0xB0, 0x20));
        var statusText = new TextBlock
        {
            Text = apoActive
                ? $"✓ Booster aktiv auf „{VolumeEngine.OutputName()}“ – Änderungen wirken sofort live"
                : $"⚠ Equalizer APO ist für „{VolumeEngine.OutputName()}“ noch nicht angehakt – rechts aktivieren & PC neu starten",
            FontSize = 12, Foreground = statusBrush, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 3, 0, 0)
        };

        var rows = new List<UIElement>
        {
            Row("Ausgabe-Booster (100 % – 400 %)", null, BoostSlider(s.BoostOutputDb, v => s.BoostOutputDb = v, isOutput: true), "", statusText),
            Row("Schnellwahl", "Setzt alle Apps auf 100 % und wendet den Boost sofort an", presets, ""),
            Row("YouTube / Leise-Videos-Boost", "Hebt Stimmen und Mitten zusätzlich an, damit leise YouTube-Videos ähnlich laut klingen wie Spotify",
                Toggle(s.BoostLoudness, v => { s.BoostLoudness = v; debounce.Stop(); debounce.Start(); }), ""),
            Row("Mikrofon-Booster", $"{VolumeEngine.MicName()} · andere hören dich lauter", BoostSlider(s.BoostMicDb, v => s.BoostMicDb = v, isOutput: false), ""),
        };

        if (!apoActive)
            rows.Insert(1, Row("Gerät für Booster aktivieren", "Öffnet den Equalizer-APO-Configurator – dort dein aktuelles Ausgabegerät anhaken.",
                Btn("Configurator öffnen", VolumeEngine.OpenApoConfigurator, accent: true), ""));

        // Gleich beim Öffnen prüfen, ob FancyEngine die Datei schreiben darf
        var first = VolumeEngine.ApplyBoost();
        if (first != null && first.StartsWith("Kein Schreibzugriff"))
            rows.Insert(0, Row("Einmal freischalten", "FancyEngine darf die Booster-Einstellung noch nicht speichern. Windows fragt einmal nach Admin-Rechten.",
                Btn("Freischalten", () => { VolumeEngine.GrantApoAccess(); RefreshPage("volume"); }, accent: true), ""));
        else if (!string.IsNullOrEmpty(first))
        {
            msg.Text = first;
            rows.Add(Row("", null, null, content: msg));
        }

        wrap.Children.Add(Card(rows.ToArray()));
        return wrap;
    }

    /// <summary>Regler 0–100 %, der sofort die echte Lautstärke setzt (nicht in der Konfiguration).</summary>
    static FrameworkElement LiveSlider(float value, Action<float> set)
    {
        var s = new Slider { Minimum = 0, Maximum = 100, Value = Math.Round(Math.Clamp(value, 0, 1) * 100), Width = 220, TickFrequency = 1, IsSnapToTickEnabled = true };
        var lbl = new TextBlock { Text = $"{s.Value:0} %", Width = 58, TextAlignment = TextAlignment.Right, Foreground = Subtle, FontSize = 13, VerticalAlignment = VerticalAlignment.Center };
        s.ValueChanged += (_, e) => { lbl.Text = $"{e.NewValue:0} %"; set((float)(e.NewValue / 100)); };
        return new StackPanel { Orientation = Orientation.Horizontal, Children = { s, lbl } };
    }

    static CheckBox LiveToggle(bool value, Action<bool> set)
    {
        var c = new CheckBox { IsChecked = value, Margin = new Thickness(0) };
        c.Checked += (_, _) => set(true);
        c.Unchecked += (_, _) => set(false);
        return c;
    }

    FrameworkElement NotifyPage()
    {
        var p = Page("Benachrichtigungen", "FancyEngine zeigt Windows-Mitteilungen im eigenen Glas-Look oben rechts und sammelt sie im Startmenü.");
        var s = Config.Current;

        var status = new TextBlock { FontSize = 12, Foreground = Subtle, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 3, 0, 0) };
        void Upd() => status.Text = "Status: " + NotificationCenter.Status;
        Upd();
        NotificationCenter.StatusChanged += Upd;
        p.Unloaded += (_, _) => NotificationCenter.StatusChanged -= Upd;

        p.Children.Add(Card(
            Row("Eigene Benachrichtigungen", null,
                Toggle(s.NotificationsEnabled, v => { s.NotificationsEnabled = v; }), "", status),
            Row("Test-Benachrichtigung", "Zeigt sofort ein Beispiel-Banner", Btn("Anzeigen", NotificationCenter.ShowTest, accent: true), "")));

        p.Children.Add(Section("Windows-Banner ersetzen"));
        p.Children.Add(Card(
            Row("Windows-Banner ausschalten",
                "Damit nichts doppelt erscheint: In den Windows-Einstellungen bei den Apps „Banner anzeigen“ ausschalten (Mitteilungszentrale bleibt an). " +
                "FancyEngine liest die Mitteilungen trotzdem und zeigt sie im eigenen Look.",
                Btn("Windows-Einstellungen öffnen", () => Launch.Start("ms-settings:notifications")), ""),
            Row("Zugriff auf Mitteilungen", "Falls der Status „Kein Zugriff“ zeigt: hier FancyEngine bzw. Desktop-Apps erlauben",
                Btn("Datenschutz öffnen", () => Launch.Start("ms-settings:privacy-notifications")), "")));

        p.Children.Add(Section("Verhalten"));
        p.Children.Add(Card(
            Row("Nicht stören", "Keine Banner – Mitteilungen landen nur im Startmenü", Toggle(s.NotificationsDoNotDisturb, v => s.NotificationsDoNotDisturb = v), ""),
            Row("Ruhig bei Vollbild", "Keine Banner, während ein Spiel oder Film im Vollbild läuft", Toggle(s.NotificationsQuietInFullscreen, v => s.NotificationsQuietInFullscreen = v), ""),
            Row("Anzeigedauer", null, SliderBox(3, 15, s.NotificationSeconds, v => $"{v:0} s", v => s.NotificationSeconds = v, snap: 1), "")));
        return p;
    }

    TextBox CountdownDateInput()
    {
        var s = Config.Current;
        var text = s.CountdownDate is DateTime d
            ? d.ToString(d.TimeOfDay == TimeSpan.Zero ? "dd.MM.yyyy" : "dd.MM.yyyy HH:mm", System.Globalization.CultureInfo.GetCultureInfo("de-DE"))
            : "";
        var t = Input(text, v =>
        {
            v = v.Trim();
            if (v.Length == 0) { s.CountdownDate = null; return; }
            string[] formats = ["d.M.yyyy H:mm", "d.M.yyyy HH:mm", "d.M.yyyy", "d.M.yy H:mm", "d.M.yy"];
            if (DateTime.TryParseExact(v, formats, System.Globalization.CultureInfo.GetCultureInfo("de-DE"),
                    System.Globalization.DateTimeStyles.AllowWhiteSpaces, out var parsed))
                s.CountdownDate = parsed;
        }, 200);
        t.ToolTip = "TT.MM.JJJJ HH:MM";
        return t;
    }

    void PickCountdownImage()
    {
        var d = new OpenFileDialog { Filter = "Bilder|*.jpg;*.jpeg;*.png;*.bmp;*.webp;*.jfif|Alle Dateien|*.*" };
        if (d.ShowDialog(this) != true) return;
        try
        {
            // In den FancyEngine-Ordner kopieren -> bleibt, auch wenn das Original verschoben wird
            var dir = System.IO.Path.Combine(Config.Dir, "Countdown");
            System.IO.Directory.CreateDirectory(dir);
            var target = System.IO.Path.Combine(dir, System.IO.Path.GetFileName(d.FileName));
            if (!string.Equals(System.IO.Path.GetFullPath(d.FileName), System.IO.Path.GetFullPath(target), StringComparison.OrdinalIgnoreCase))
                System.IO.File.Copy(d.FileName, target, true);
            Config.Current.CountdownImage = target;
            Changed();
            RefreshPage("desktop");
        }
        catch (Exception ex)
        {
            Config.Log(ex);
            MessageBox.Show(this, "Das Bild konnte nicht übernommen werden:\n" + ex.Message, "FancyEngine", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    FrameworkElement SystemPage()
    {
        var p = Page("System", "Autostart, Tastenkürzel und Wartung.");
        var s = Config.Current;

        p.Children.Add(Card(
            Row("Mit Windows starten", "FancyEngine startet automatisch nach der Anmeldung",
                Toggle(Autostart.IsEnabled, v => { try { Autostart.Set(v); } catch (Exception ex) { Config.Log(ex); } }), ""),
            Row("Windows-Taste öffnet FancyEngine-Start", "Kombinationen wie Win+E oder Win+D funktionieren weiterhin",
                Toggle(s.WinKeyOpensLauncher, v => s.WinKeyOpensLauncher = v), "")));

        p.Children.Add(Section("Tastenkürzel"));
        p.Children.Add(Card(
            Row("Sperren", null, Kbd("Strg", "Alt", "L"), ""),
            Row("Startmenü", null, Kbd("Strg", "Alt", "Leertaste"), "")));

        p.Children.Add(Section("Wartung"));
        p.Children.Add(Card(
            Row("Einstellungsordner", Config.Dir, Btn("Öffnen", () => Process.Start(new ProcessStartInfo(Config.Dir) { UseShellExecute = true })?.Dispose()), ""),
            Row("Alles zurücksetzen", "Setzt alle Einstellungen inklusive PIN und Positionen zurück", Btn("Zurücksetzen", () =>
            {
                if (MessageBox.Show(this, "Wirklich alle FancyEngine-Einstellungen zurücksetzen?", "FancyEngine",
                        MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
                Config.ResetAll();
                Theme.Apply(Config.Current.Accent);
                App.Current.ApplySettings();
                ShowPage("system");
            }), ""),
            Row("FancyEngine beenden", "Entfernt alle Widgets bis zum nächsten Start", Btn("Beenden", () => { SaveNow(); App.Current.Quit(); }), "")));
        return p;
    }

    // =====================================================================
    //  Bausteine
    // =====================================================================
    static Brush Subtle => (Brush)Application.Current.Resources["SubtleTextBrush"];

    static StackPanel Page(string title, string subtitle)
    {
        var p = new StackPanel();
        p.Children.Add(new TextBlock { Text = title, FontSize = 30, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White, Margin = new Thickness(0, 0, 0, 6) });
        p.Children.Add(new TextBlock { Text = subtitle, FontSize = 13.5, Foreground = Subtle, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 24) });
        return p;
    }

    static TextBlock Section(string text)
    {
        var t = new TextBlock { Text = text.ToUpper(), FontSize = 11.5, FontWeight = FontWeights.Bold, Margin = new Thickness(4, 14, 0, 10) };
        t.SetResourceReference(TextBlock.ForegroundProperty, "AccentBrush");
        return t;
    }

    static readonly Brush CardFill = Theme.Frozen(new LinearGradientBrush(
        new GradientStopCollection
        {
            new(Color.FromRgb(0x19, 0x19, 0x22), 0),
            new(Color.FromRgb(0x14, 0x14, 0x1B), 1),
        }, new Point(0, 0), new Point(0, 1)));
    static readonly Brush CardEdge = Theme.Frozen(new LinearGradientBrush(
        new GradientStopCollection
        {
            new(Color.FromArgb(0x28, 255, 255, 255), 0),
            new(Color.FromArgb(0x10, 255, 255, 255), 1),
        }, new Point(0, 0), new Point(0, 1)));
    static readonly Brush DividerFill = Theme.Frozen(new SolidColorBrush(Color.FromArgb(0x12, 255, 255, 255)));

    static Border Card(params UIElement[] rows)
    {
        var sp = new StackPanel();
        for (int i = 0; i < rows.Length; i++)
        {
            if (i > 0 && rows[i] is not WrapPanel && rows[i - 1] is not WrapPanel)
                sp.Children.Add(new Rectangle { Height = 1, Fill = DividerFill });
            sp.Children.Add(rows[i]);
        }
        return new Border
        {
            Background = CardFill,
            BorderBrush = CardEdge,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(15),
            Padding = new Thickness(20, 4, 20, 4),
            Margin = new Thickness(0, 0, 0, 14),
            Child = sp
        };
    }

    static FrameworkElement Row(string title, string? desc, UIElement? control, string? glyph = null, UIElement? content = null)
    {
        var g = new Grid { MinHeight = 58, Margin = new Thickness(0, 6, 0, 6) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition());
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        if (glyph != null)
        {
            var ic = new Border
            {
                Width = 36, Height = 36, CornerRadius = new CornerRadius(10), Margin = new Thickness(0, 0, 14, 0), VerticalAlignment = VerticalAlignment.Center,
                BorderBrush = Theme.Frozen(new SolidColorBrush(Color.FromArgb(0x1A, 255, 255, 255))), BorderThickness = new Thickness(1),
                Child = new TextBlock { Text = glyph, FontFamily = (FontFamily)Application.Current.Resources["IconFont"], FontSize = 16, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }
            };
            ic.SetResourceReference(Border.BackgroundProperty, "AccentSoftBrush");
            ((TextBlock)ic.Child).Foreground = Brushes.White;
            g.Children.Add(ic);
        }

        var left = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        if (title.Length > 0) left.Children.Add(new TextBlock { Text = title, FontSize = 14.5, Foreground = Brushes.White });
        if (!string.IsNullOrEmpty(desc))
            left.Children.Add(new TextBlock { Text = desc, FontSize = 12, Foreground = Subtle, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 3, 0, 0) });
        if (content != null) left.Children.Add(content);
        Grid.SetColumn(left, 1);
        g.Children.Add(left);

        if (control is FrameworkElement fe)
        {
            fe.VerticalAlignment = VerticalAlignment.Center;
            fe.Margin = new Thickness(20, 0, 0, 0);
            Grid.SetColumn(fe, 2);
            g.Children.Add(fe);
        }
        return g;
    }

    CheckBox Toggle(bool value, Action<bool> set)
    {
        var c = new CheckBox { IsChecked = value, Margin = new Thickness(0) };
        c.Checked += (_, _) => { set(true); Changed(); };
        c.Unchecked += (_, _) => { set(false); Changed(); };
        return c;
    }

    FrameworkElement SliderBox(double min, double max, double value, Func<double, string> fmt, Action<double> set, double snap = 0)
    {
        var s = new Slider { Minimum = min, Maximum = max, Value = Math.Clamp(value, min, max), Width = 220 };
        if (snap > 0) { s.TickFrequency = snap; s.IsSnapToTickEnabled = true; }
        var lbl = new TextBlock { Text = fmt(s.Value), Width = 58, TextAlignment = TextAlignment.Right, Foreground = Subtle, FontSize = 13, VerticalAlignment = VerticalAlignment.Center };
        s.ValueChanged += (_, e) => { lbl.Text = fmt(e.NewValue); set(e.NewValue); Changed(); };
        return new StackPanel { Orientation = Orientation.Horizontal, Children = { s, lbl } };
    }

    TextBox Input(string value, Action<string> set, double width = 260)
    {
        var t = new TextBox { Text = value, Width = width };
        t.TextChanged += (_, _) => { set(t.Text); Changed(); };
        return t;
    }

    /// <summary>Knopfleiste zur Auswahl genau einer Möglichkeit.</summary>
    FrameworkElement Segmented((string Key, string Label)[] options, string current, Action<string> set, string page)
    {
        var sp = new StackPanel { Orientation = Orientation.Horizontal };
        for (int i = 0; i < options.Length; i++)
        {
            var (key, label) = options[i];
            var b = Btn(label, () => { set(key); Changed(); RefreshPage(page); }, accent: key == current);
            b.Padding = new Thickness(14, 6, 14, 6);
            b.Margin = new Thickness(i == 0 ? 0 : 4, 0, 0, 0);
            sp.Children.Add(b);
        }
        return sp;
    }

    /// <summary>Stadt eingeben → Ort suchen → Wetter-Widget einschalten.</summary>
    FrameworkElement WeatherSearch()
    {
        var s = Config.Current;
        var box = new TextBox { Text = s.WeatherCity, Width = 200 };
        Button? go = null;
        async void Search()
        {
            if (string.IsNullOrWhiteSpace(box.Text)) return;
            go!.IsEnabled = false;
            go.Content = "Suche …";
            var r = await WeatherWidget.Geocode(box.Text);
            go.IsEnabled = true;
            go.Content = "Suchen";
            if (r is not { } hit) { go.Content = "Nicht gefunden"; return; }
            s.WeatherCity = box.Text.Trim();
            s.WeatherPlace = hit.Name;
            s.WeatherLat = hit.Lat;
            s.WeatherLon = hit.Lon;
            s.Widget("weather").Enabled = true;
            Changed();
            RefreshPage("desktop");
        }
        go = Btn("Suchen", Search, accent: true);
        box.KeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Enter) Search(); };
        return Buttons(box, go);
    }

    static Button Btn(string text, Action click, bool accent = false)
    {
        var b = new Button { Content = text, Style = (Style)Application.Current.FindResource(accent ? "AccentButton" : "FlatButton"), Padding = new Thickness(16, 8, 16, 8) };
        b.Click += (_, _) => click();
        return b;
    }

    static Button IconBtn(string glyph, string tip, Action click)
    {
        var b = new Button { Content = glyph, ToolTip = tip, Style = (Style)Application.Current.FindResource("IconButton"), Width = 34, Height = 34, FontSize = 13 };
        b.Click += (_, _) => click();
        return b;
    }

    static StackPanel Buttons(params FrameworkElement[] items)
    {
        var sp = new StackPanel { Orientation = Orientation.Horizontal };
        for (int i = 0; i < items.Length; i++)
        {
            items[i].Margin = new Thickness(i == 0 ? 0 : 8, 0, 0, 0);
            sp.Children.Add(items[i]);
        }
        return sp;
    }

    static StackPanel Kbd(params string[] keys)
    {
        var sp = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var k in keys)
            sp.Children.Add(new Border
            {
                CornerRadius = new CornerRadius(6), Padding = new Thickness(10, 4, 10, 5), Margin = new Thickness(6, 0, 0, 0),
                Background = new SolidColorBrush(Color.FromArgb(0x16, 255, 255, 255)),
                BorderBrush = new SolidColorBrush(Color.FromArgb(0x26, 255, 255, 255)), BorderThickness = new Thickness(1, 1, 1, 2),
                Child = new TextBlock { Text = k, Foreground = Brushes.White, FontSize = 12.5 }
            });
        return sp;
    }

    static DataTemplate AppTemplate()
    {
        var panel = new FrameworkElementFactory(typeof(StackPanel));
        panel.SetValue(StackPanel.OrientationProperty, Orientation.Horizontal);
        var img = new FrameworkElementFactory(typeof(Image));
        img.SetBinding(Image.SourceProperty, new System.Windows.Data.Binding("Icon"));
        img.SetValue(WidthProperty, 24.0);
        img.SetValue(HeightProperty, 24.0);
        var txt = new FrameworkElementFactory(typeof(TextBlock));
        txt.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding("Name"));
        txt.SetValue(TextBlock.ForegroundProperty, Brushes.White);
        txt.SetValue(TextBlock.FontSizeProperty, 13.5);
        txt.SetValue(MarginProperty, new Thickness(12, 0, 0, 0));
        txt.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
        panel.AppendChild(img);
        panel.AppendChild(txt);
        return new DataTemplate { VisualTree = panel };
    }
}
