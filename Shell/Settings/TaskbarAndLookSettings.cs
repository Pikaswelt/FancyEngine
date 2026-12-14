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

public partial class SettingsWindow
{
    FrameworkElement TaskbarPage()
    {
        var p = Page("Taskleiste", "Transparente, unscharfe oder Acryl-Taskleiste direkt in FancyEngine eingebaut – ersetzt TranslucentTB ohne Zusatz-App.");
        var s = Config.Current;

        var deskAccent = s.TaskbarStates.TryGetValue("desktop", out var da) ? da.Accent : "clear";
        string quickCurrent = !s.TaskbarEnabled ? "normal" : deskAccent;
        var quickButtons = new WrapPanel { Margin = new Thickness(0, 6, 0, 4) };
        void AddQuickTaskbar(string key, string label)
        {
            var b = Btn(label, () =>
            {
                TaskbarEngine.ApplyQuickPreset(key);
                Changed();
                RefreshPage("taskbar");
            }, accent: string.Equals(quickCurrent, key, StringComparison.OrdinalIgnoreCase));
            b.Margin = new Thickness(0, 0, 8, 6);
            quickButtons.Children.Add(b);
        }
        AddQuickTaskbar("clear", "Transparent (Klar)");
        AddQuickTaskbar("blur", "Unscharf (Blur)");
        AddQuickTaskbar("acrylic", "Acryl (Glas)");
        AddQuickTaskbar("normal", "Windows-Normal");

        var topRows = new List<UIElement>
        {
            Row("Transparente Taskleiste (1-Klick-Stil)",
                "Aktiviert sofort eine durchsichtige, unscharfe oder Acryl-Taskleiste auf allen Monitoren (ersetzt TranslucentTB)",
                null, "", quickButtons),
            Row("Transparente Taskleiste aktiv", "Ein = FancyEngine steuert die Taskleisten-Transparenz · Aus = normales Windows-Aussehen",
                Toggle(s.TaskbarEnabled, v => { s.TaskbarEnabled = v; RefreshPage("taskbar"); }), "\uE790"),
            Row("Taskleiste komplett ausblenden",
                "Blendet die Windows-Taskleiste dauerhaft komplett aus – sie erscheint auch am unteren Rand nicht mehr (beim Beenden oder Deaktivieren sofort wieder da).",
                Toggle(s.TaskbarCompletelyHidden, v => { s.TaskbarCompletelyHidden = v; RefreshPage("taskbar"); }), "\uE711"),
            Row("Taskleiste auf dem Desktop automatisch ausblenden",
                "Aus = die Leiste bleibt immer sichtbar · Ein = klappt auf dem leeren Desktop animiert weg und fährt am unteren Rand wieder hoch.",
                Toggle(s.TaskbarHideOnDesktop, v => s.TaskbarHideOnDesktop = v), "\uE73F"),
        };

        if (TaskbarEngine.IsTranslucentTbRunning())
        {
            topRows.Add(Row("TranslucentTB erkannt",
                "TranslucentTB läuft aktuell noch im Hintergrund und kann sich mit FancyEngine überschneiden. Beende es hier und deinstalliere es bei Bedarf.",
                Btn("TranslucentTB beenden", () =>
                {
                    TaskbarEngine.StopTranslucentTb();
                    TaskbarEngine.Apply();
                    RefreshPage("taskbar");
                }, accent: true), "\uE7BA"));
        }

        var backupPath = System.IO.Path.Combine(Config.Dir, "Backup", "translucenttb-settings.json");
        if (System.IO.File.Exists(backupPath))
        {
            topRows.Add(Row("Gesicherte TranslucentTB-Einstellung", "Deine alte TranslucentTB-Konfiguration übernehmen",
                Btn("Einstellung laden", () =>
                {
                    if (TaskbarEngine.ImportTranslucentTB(backupPath)) { Changed(); RefreshPage("taskbar"); }
                }), ""));
        }
        p.Children.Add(Card(topRows.ToArray()));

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
            try
            {
                all = await AppIndex.GetAsync();
                Filter();
            }
            catch (Exception ex)
            {
                Config.Log(ex);
            }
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
        var p = Page("Design & Farben", "Akzentfarbe, App-Hintergrund, Schriftart und Name für FancyEngine. Fenster-Effekte wie Wobbly Windows & Titelleisten findest du unter „Fenster & Effekte“.");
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
            dot.MouseLeftButtonUp += (_, _) => { hex.Text = c; RefreshPage("look"); };
            swatches.Children.Add(dot);
        }
        p.Children.Add(Card(
            Row("Akzentfarbe", "Für die Welle, den Kalender, Schalter und Hervorhebungen", null, ""),
            swatches,
            Row("Eigene Farbe", "Hex-Wert, z. B. #38C6F4", hex)));

        // ---- FancyEngine App-Hintergrund (Sportwagen & Epic Scenes) ----
        var backdropWrap = new WrapPanel { Margin = new Thickness(0, 6, 0, 10) };

        void SetBackdrop(string? file, string? accent = null)
        {
            s.AppBackdrop = file;
            if (!string.IsNullOrEmpty(accent))
            {
                s.Accent = accent;
                Theme.Apply(accent);
            }
            ApplyAppBackdrop();
            Changed();
            RefreshPage("look");
        }

        // Schlichtes Dunkel (kein Bild)
        bool noneSelected = string.IsNullOrWhiteSpace(s.AppBackdrop);
        var noneTile = new Border
        {
            Width = 158, Margin = new Thickness(0, 0, 10, 10), CornerRadius = new CornerRadius(10), ClipToBounds = true,
            Cursor = Cursors.Hand, BorderThickness = new Thickness(noneSelected ? 2 : 1),
            Background = new SolidColorBrush(Color.FromRgb(0x14, 0x14, 0x1D)),
            Child = new StackPanel
            {
                Children =
                {
                    new Border
                    {
                        Height = 76, Background = new SolidColorBrush(Color.FromRgb(0x0E, 0x0E, 0x15)),
                        Child = new TextBlock { Text = "\uE708", FontFamily = (FontFamily)FindResource("IconFont"), FontSize = 22, Foreground = Subtle, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }
                    },
                    new TextBlock { Text = "Schlichtes Dunkel", FontSize = 12, FontWeight = FontWeights.Medium, Foreground = Brushes.White, Margin = new Thickness(8, 6, 8, 7), TextTrimming = TextTrimming.CharacterEllipsis }
                }
            }
        };
        if (noneSelected) noneTile.SetResourceReference(Border.BorderBrushProperty, "AccentBrush");
        else noneTile.BorderBrush = new SolidColorBrush(Color.FromArgb(0x22, 255, 255, 255));
        noneTile.MouseLeftButtonUp += (_, _) => SetBackdrop("");
        backdropWrap.Children.Add(noneTile);

        foreach (var bp in AppBackdrops.All)
        {
            bool sel = string.Equals(s.AppBackdrop, bp.FileName, StringComparison.OrdinalIgnoreCase);
            var bmp = AppBackdrops.LoadBitmap(bp.FileName, decodeWidth: 360);
            Theme.TryParse(bp.Accent, out var acc);

            var img = new Grid
            {
                Height = 76, ClipToBounds = true,
                Background = bmp != null ? new ImageBrush(bmp) { Stretch = Stretch.UniformToFill } : new SolidColorBrush(Color.FromArgb(0x28, acc.R, acc.G, acc.B))
            };
            img.Children.Add(new Border
            {
                CornerRadius = new CornerRadius(4), Padding = new Thickness(5, 1.5, 5, 1.5), Margin = new Thickness(5),
                HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
                Background = new SolidColorBrush(Color.FromArgb(0xCC, acc.R, acc.G, acc.B)),
                Child = new TextBlock { Text = bp.Category, FontSize = 8.5, FontWeight = FontWeights.Bold, Foreground = Brushes.White }
            });

            var tile = new Border
            {
                Width = 158, Margin = new Thickness(0, 0, 10, 10), CornerRadius = new CornerRadius(10), ClipToBounds = true,
                Cursor = Cursors.Hand, BorderThickness = new Thickness(sel ? 2 : 1),
                Background = new SolidColorBrush(Color.FromArgb(0x18, 255, 255, 255)),
                BorderBrush = sel ? new SolidColorBrush(acc) : new SolidColorBrush(Color.FromArgb(0x22, 255, 255, 255)),
                Child = new StackPanel
                {
                    Children =
                    {
                        img,
                        new TextBlock { Text = bp.Title, FontSize = 12, FontWeight = FontWeights.Medium, Foreground = Brushes.White, Margin = new Thickness(8, 6, 8, 7), TextTrimming = TextTrimming.CharacterEllipsis }
                    }
                }
            };
            var captured = bp;
            tile.MouseLeftButtonUp += (_, _) => SetBackdrop(captured.FileName, captured.Accent);
            backdropWrap.Children.Add(tile);
        }

        // Falls ein eigenes Bild gewählt wurde, als aktive Kachel anzeigen
        if (!string.IsNullOrWhiteSpace(s.AppBackdrop) &&
            !AppBackdrops.All.Any(p2 => string.Equals(p2.FileName, s.AppBackdrop, StringComparison.OrdinalIgnoreCase)) &&
            System.IO.File.Exists(s.AppBackdrop))
        {
            var customBmp = AppBackdrops.LoadBitmap(s.AppBackdrop, decodeWidth: 360);
            var customTile = new Border
            {
                Width = 158, Margin = new Thickness(0, 0, 10, 10), CornerRadius = new CornerRadius(10), ClipToBounds = true,
                Cursor = Cursors.Hand, BorderThickness = new Thickness(2),
                Background = new SolidColorBrush(Color.FromArgb(0x18, 255, 255, 255)),
                Child = new StackPanel
                {
                    Children =
                    {
                        new Grid
                        {
                            Height = 76, ClipToBounds = true,
                            Background = customBmp != null ? new ImageBrush(customBmp) { Stretch = Stretch.UniformToFill } : new SolidColorBrush(Color.FromArgb(0x28, 255, 255, 255))
                        },
                        new TextBlock { Text = System.IO.Path.GetFileNameWithoutExtension(s.AppBackdrop), FontSize = 12, FontWeight = FontWeights.Medium, Foreground = Brushes.White, Margin = new Thickness(8, 6, 8, 7), TextTrimming = TextTrimming.CharacterEllipsis }
                    }
                }
            };
            customTile.SetResourceReference(Border.BorderBrushProperty, "AccentBrush");
            backdropWrap.Children.Add(customTile);
        }

        var pickCustomBackdrop = Btn("Eigenes Bild …", () =>
        {
            var d = new OpenFileDialog { Filter = "Bilder|*.png;*.jpg;*.jpeg;*.webp;*.bmp" };
            if (d.ShowDialog(this) == true) SetBackdrop(d.FileName);
        });

        p.Children.Add(Card(
            Row("FancyEngine App-Hintergrund", "Standard-Hintergrund oder eigenes Bild für die FancyEngine-App wählen (dein PC-Desktop bleibt unberührt)",
                pickCustomBackdrop, "\uEB9F"),
            backdropWrap,
            Row("Hintergrund-Helligkeit", "Wie stark das Bild hinter der App-Oberfläche durchscheint",
                SliderBox(0.10, 0.75, s.AppBackdropOpacity, v => $"{v * 100:0} %", v => { s.AppBackdropOpacity = v; ApplyAppBackdrop(); }))));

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
            tile.MouseLeftButtonUp += (_, _) => { s.Font = f; Changed(); RefreshPage("look"); };
            fonts.Children.Add(tile);
        }
        p.Children.Add(Card(Row("Schriftart", "Für Uhr, Datum, Kalender und Start-Intro", null, ""), fonts));

        p.Children.Add(Card(
            Row("Anzeigename", "Erscheint im Start-Intro und auf dem Sperrbildschirm",
                Input(s.Title, v => s.Title = v.Trim().Length > 0 ? v.Trim() : "FancyEngine"), ""),
            Row("Fenster-Effekte & Titelleisten", "Titelleisten-Farben, Wobbly Windows, Alt+Ziehen und Fenster-Animationen",
                Btn("Zu Fenster & Effekte →", () => ShowPage("windows")), "\uE737")));
        return p;
    }
}
