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
    FrameworkElement AppsPage()
    {
        var p = Page("Desktop-Apps", "Die normalen Windows-Symbole werden ausgeblendet. Lege nur die Apps auf den Desktop, die du willst – jede ist ein eigenes Widget, das du frei verschieben und vergrößern kannst.");
        var s = Config.Current;

        p.Children.Add(Card(
            Row("Windows-Desktopsymbole ausblenden", "Wie Rechtsklick → Ansicht → Desktopsymbole anzeigen. Beim Beenden von FancyEngine kommen sie zurück.",
                Toggle(s.HideDesktopIcons, v => s.HideDesktopIcons = v), ""),
            Row("Symbolgröße", "Für alle Desktop-Apps (einzelne kannst du im Anordnen-Modus an der Ecke ziehen)",
                SliderBox(28, 96, s.DesktopIconSize, v => $"{v:0} px", v => s.DesktopIconSize = v, snap: 2), ""),
            Row("Raster beginnt", "An welchem Rand neue und neu angeordnete Apps stehen",
                Segmented([("left", "Links"), ("right", "Rechts")], s.DesktopAppsSide == "right" ? "right" : "left", v => s.DesktopAppsSide = v, "apps"), "\uE8E2"),
            Row("Anordnen & Raster", "Apps kannst du jederzeit direkt auf dem Desktop ziehen (rastet sauber im Raster ein · Alt = frei). Oder alle sauber neu anordnen:",
                Buttons(
                    Btn(App.Current.EditMode ? "Fertig" : "Widgets anordnen", () => { App.Current.SetEditMode(!App.Current.EditMode); RefreshPage("apps"); }, accent: true),
                    Btn("Sauber im Raster anordnen", () => { App.Current.ResetDesktopAppPositions(); })), "")));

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

        // ---- Website als Desktop-App hinzufügen ----
        p.Children.Add(Section("Website als App hinzufügen"));
        var webUrlBox = new TextBox { VerticalAlignment = VerticalAlignment.Center };
        var webUrlHint = new TextBlock
        {
            Text = "Website-URL eingeben (z. B. youtube.com oder https://twitch.tv)",
            Foreground = Subtle, FontSize = 13, IsHitTestVisible = false,
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 12, 0)
        };
        webUrlBox.TextChanged += (_, _) => webUrlHint.Visibility = string.IsNullOrEmpty(webUrlBox.Text) ? Visibility.Visible : Visibility.Collapsed;
        var webUrlWrap = new Grid { Children = { webUrlBox, webUrlHint } };

        var webNameBox = new TextBox { Width = 170, VerticalAlignment = VerticalAlignment.Center };
        var webNameHint = new TextBlock
        {
            Text = "Name (optional)",
            Foreground = Subtle, FontSize = 13, IsHitTestVisible = false,
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 8, 0)
        };
        webNameBox.TextChanged += (_, _) => webNameHint.Visibility = string.IsNullOrEmpty(webNameBox.Text) ? Visibility.Visible : Visibility.Collapsed;
        var webNameWrap = new Grid { Margin = new Thickness(8, 0, 8, 0), Children = { webNameBox, webNameHint } };

        var webMsg = new TextBlock { FontSize = 12, Foreground = new SolidColorBrush(Color.FromRgb(0xFF, 0x6B, 0x6B)), Margin = new Thickness(2, 6, 0, 0), Visibility = Visibility.Collapsed };

        void AddWebsiteShortcut(string rawUrl, string? customName = null)
        {
            var u = (rawUrl ?? "").Trim();
            if (string.IsNullOrWhiteSpace(u))
            {
                webMsg.Text = "Bitte zuerst eine Website-URL eingeben (z. B. youtube.com).";
                webMsg.Visibility = Visibility.Visible;
                return;
            }
            if (!u.StartsWith("http://", StringComparison.OrdinalIgnoreCase) && !u.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                u = "https://" + u;
            if (!Uri.TryCreate(u, UriKind.Absolute, out var uri) || string.IsNullOrWhiteSpace(uri.Host) || !uri.Host.Contains('.'))
            {
                webMsg.Text = "Bitte eine gültige Website-Adresse eingeben (z. B. https://youtube.com).";
                webMsg.Visibility = Visibility.Visible;
                return;
            }

            var label = (customName ?? "").Trim();
            if (string.IsNullOrEmpty(label))
            {
                var host = uri.Host.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? uri.Host[4..] : uri.Host;
                var dot = host.IndexOf('.');
                var stem = dot > 0 ? host[..dot] : host;
                label = stem.Length > 0 ? char.ToUpper(stem[0]) + stem[1..] : host;
            }

            webMsg.Visibility = Visibility.Collapsed;
            App.Current.AddDesktopApp(label, uri.ToString());
        }

        var addWebBtn = Btn("Auf Desktop legen", () => AddWebsiteShortcut(webUrlBox.Text, webNameBox.Text), accent: true);
        webUrlBox.KeyDown += (_, e) => { if (e.Key == Key.Enter) AddWebsiteShortcut(webUrlBox.Text, webNameBox.Text); };
        webNameBox.KeyDown += (_, e) => { if (e.Key == Key.Enter) AddWebsiteShortcut(webUrlBox.Text, webNameBox.Text); };

        var webInputRow = new Grid { Margin = new Thickness(0, 6, 0, 10) };
        webInputRow.ColumnDefinitions.Add(new ColumnDefinition());
        webInputRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        webInputRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        webInputRow.Children.Add(webUrlWrap);
        Grid.SetColumn(webNameWrap, 1);
        webInputRow.Children.Add(webNameWrap);
        Grid.SetColumn(addWebBtn, 2);
        webInputRow.Children.Add(addWebBtn);

        var quickSites = new WrapPanel { Margin = new Thickness(0, 2, 0, 4) };
        foreach (var (sName, sUrl) in new (string, string)[]
                 {
                     ("YouTube", "https://www.youtube.com"),
                     ("Twitch", "https://www.twitch.tv"),
                     ("ChatGPT", "https://chatgpt.com"),
                     ("GitHub", "https://github.com"),
                     ("Netflix", "https://www.netflix.com"),
                     ("Discord Web", "https://discord.com/app"),
                     ("Spotify Web", "https://open.spotify.com"),
                 })
        {
            var siteChip = new Border
            {
                CornerRadius = new CornerRadius(9), Padding = new Thickness(10, 5, 10, 5), Margin = new Thickness(0, 0, 8, 8),
                Cursor = Cursors.Hand, Background = new SolidColorBrush(Color.FromArgb(0x16, 255, 255, 255)),
                BorderBrush = new SolidColorBrush(Color.FromArgb(0x22, 255, 255, 255)), BorderThickness = new Thickness(1),
                ToolTip = $"{sUrl} auf den Desktop legen",
                Child = new TextBlock { Text = "+ " + sName, Foreground = Brushes.White, FontSize = 12 }
            };
            var capName = sName; var capUrl = sUrl;
            siteChip.MouseLeftButtonUp += (_, _) => AddWebsiteShortcut(capUrl, capName);
            quickSites.Children.Add(siteChip);
        }

        var webBlock = new StackPanel
        {
            Children =
            {
                Row("Website auf dem Homescreen ablegen", "Öffnet beim Klick direkt im Browser – das Website-Icon (Favicon) wird automatisch geladen", null, "\uE774"),
                webInputRow,
                quickSites,
                webMsg
            }
        };
        p.Children.Add(Card(webBlock));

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
}
