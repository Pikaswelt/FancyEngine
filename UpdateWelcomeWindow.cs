using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;

namespace FancyEngine;

public sealed record AppBackdropPreset(string Id, string Title, string Category, string FileName, string Accent);

/// <summary>Verwaltet die mitgelieferten 2K Epic-App-Hintergründe der FancyEngine-App.</summary>
public static class AppBackdrops
{
    public const string CurrentUpdateTag = "0.5.1";
    public const string DefaultFileName = "06_Cosmic_Obsidian_Eclipse.png";

    public static readonly AppBackdropPreset[] All =
    [
        new("sakura_cyberpunk", "Sakura Cyberpunk Horizon", "EPIC SCENE", "05_Sakura_Cyberpunk_Horizon.png", "#FF6FAE"),
        new("cosmic_eclipse",   "Cosmic Obsidian Eclipse",  "EPIC SCENE", "06_Cosmic_Obsidian_Eclipse.png",  "#BF5AF2"),
    ];

    public static string StarterDir => Path.Combine(AppContext.BaseDirectory, "StarterWallpapers");

    public static string? ResolvePath(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        if (File.Exists(value)) return value;
        var bundled = Path.Combine(StarterDir, Path.GetFileName(value));
        if (File.Exists(bundled)) return bundled;
        return null;
    }

    public static BitmapSource? LoadBitmap(string? path, int decodeWidth = 0)
    {
        var resolved = ResolvePath(path);
        if (resolved == null) return null;
        try
        {
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            if (decodeWidth > 0) bmp.DecodePixelWidth = decodeWidth;
            bmp.UriSource = new Uri(resolved, UriKind.Absolute);
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch (Exception ex)
        {
            Config.Log(ex);
            return null;
        }
    }

    public static bool HasAnyBundled() => All.Any(p => ResolvePath(p.FileName) != null);
}

/// <summary>
/// Willkommens-Auswahl beim 1. Start nach einem Update: lässt den Nutzer direkt einen neuen
/// App-Hintergrund für die FancyEngine-App auswählen.
/// </summary>
public sealed class UpdateWelcomeWindow : Window
{
    readonly Image _bgPreview = new()
    {
        Stretch = Stretch.UniformToFill,
        Opacity = 0.42,
        IsHitTestVisible = false
    };
    readonly CheckBox _syncAccent = new()
    {
        Content = "Passende Akzentfarbe automatisch mit übernehmen",
        IsChecked = true,
        Foreground = new SolidColorBrush(Color.FromArgb(0xE6, 255, 255, 255)),
        FontSize = 13,
        VerticalAlignment = VerticalAlignment.Center
    };

    readonly List<(AppBackdropPreset Preset, Border Card, Border CheckBadge)> _tiles = new();
    AppBackdropPreset _selected;
    readonly Action<string?>? _onCompleted;

    public UpdateWelcomeWindow(Action<string?>? onCompleted = null)
    {
        _onCompleted = onCompleted;
        _selected = AppBackdrops.All.FirstOrDefault(p =>
            string.Equals(p.FileName, Config.Current.AppBackdrop, StringComparison.OrdinalIgnoreCase))
            ?? AppBackdrops.All[1];

        Title = $"Willkommen bei FancyEngine v{AppBackdrops.CurrentUpdateTag}";
        Width = 880;
        Height = 560;
        MinWidth = 760;
        MinHeight = 500;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        Background = new SolidColorBrush(Color.FromRgb(0x0C, 0x0C, 0x12));
        UseLayoutRounding = true;
        Topmost = true;

        RenderOptions.SetBitmapScalingMode(_bgPreview, BitmapScalingMode.HighQuality);

        SourceInitialized += (_, _) =>
        {
            Native.UseDarkTitleBar(this);
            Native.RoundCorners(this);
        };

        var root = new Grid();

        // Live-Hintergrundvorschau + dunkles Glas-Scrim
        root.Children.Add(_bgPreview);
        root.Children.Add(new Border
        {
            IsHitTestVisible = false,
            Background = new LinearGradientBrush(
                new GradientStopCollection
                {
                    new(Color.FromArgb(0xD8, 0x09, 0x09, 0x10), 0),
                    new(Color.FromArgb(0xA4, 0x0C, 0x0C, 0x16), 0.5),
                    new(Color.FromArgb(0xEE, 0x08, 0x08, 0x0E), 1)
                }, new Point(0, 0), new Point(0, 1))
        });

        var layout = new Grid { Margin = new Thickness(34, 24, 34, 24) };
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        // ---- Header (ziehbar) ----
        var header = new Grid { Background = Brushes.Transparent, Margin = new Thickness(0, 0, 0, 18) };
        header.MouseLeftButtonDown += (_, e) => { if (e.ChangedButton == MouseButton.Left) DragMove(); };

        var badge = new Border
        {
            CornerRadius = new CornerRadius(99),
            Padding = new Thickness(11, 4, 11, 4),
            HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(0, 0, 0, 10),
            Background = new SolidColorBrush(Color.FromArgb(0x38, 0x38, 0xC6, 0xF4)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x88, 0x38, 0xC6, 0xF4)),
            BorderThickness = new Thickness(1),
            Child = new TextBlock
            {
                Text = $"NEU IN v{AppBackdrops.CurrentUpdateTag} · UPDATE-HIGHLIGHT",
                FontSize = 10.5,
                FontWeight = FontWeights.Bold,
                Foreground = new SolidColorBrush(Color.FromRgb(0x9C, 0xE6, 0xFF))
            }
        };

        var titleStack = new StackPanel
        {
            Children =
            {
                badge,
                new TextBlock
                {
                    Text = "Wähle deinen FancyEngine App-Hintergrund",
                    FontSize = 26,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = Brushes.White
                },
                new TextBlock
                {
                    Text = "Verleihe der FancyEngine-App einen neuen Look mit exklusiven 2K-Szenen. Dein PC-Desktop-Wallpaper bleibt komplett unberührt.",
                    FontSize = 13.5,
                    Foreground = new SolidColorBrush(Color.FromArgb(0xB8, 255, 255, 255)),
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, 5, 48, 0)
                }
            }
        };

        var closeBtn = new Button
        {
            Style = (Style)Application.Current.FindResource("IconButton"),
            Content = "\uE8BB",
            FontSize = 11,
            Width = 36,
            Height = 36,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top
        };
        closeBtn.Click += (_, _) => Finish(applySelected: false, openPage: null);

        header.Children.Add(titleStack);
        header.Children.Add(closeBtn);
        Grid.SetRow(header, 0);
        layout.Children.Add(header);

        // ---- 2-Spalten Hero Showcase ----
        var grid = new System.Windows.Controls.Primitives.UniformGrid
        {
            Columns = 2,
            Rows = 1,
            Margin = new Thickness(-8, 0, -8, 0)
        };

        foreach (var preset in AppBackdrops.All)
        {
            var bmp = AppBackdrops.LoadBitmap(preset.FileName, decodeWidth: 800);
            Theme.TryParse(preset.Accent, out var acc);

            var imgGrid = new Grid
            {
                Height = 228,
                ClipToBounds = true,
                Background = bmp != null
                    ? new ImageBrush(bmp) { Stretch = Stretch.UniformToFill }
                    : new SolidColorBrush(Color.FromArgb(0x28, acc.R, acc.G, acc.B))
            };

            imgGrid.Children.Add(new Border
            {
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(8, 3, 8, 3),
                Margin = new Thickness(10),
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Top,
                Background = new SolidColorBrush(Color.FromArgb(0xCC, acc.R, acc.G, acc.B)),
                Child = new TextBlock { Text = preset.Category, FontSize = 10, FontWeight = FontWeights.Bold, Foreground = Brushes.White }
            });

            var checkBadge = new Border
            {
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(8, 3, 8, 3),
                Margin = new Thickness(10),
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Top,
                Background = new SolidColorBrush(Color.FromArgb(0xE8, 0x1E, 0xA8, 0x52)),
                Visibility = Visibility.Collapsed,
                Child = new TextBlock { Text = "✓ GEWÄHLT", FontSize = 10, FontWeight = FontWeights.Bold, Foreground = Brushes.White }
            };
            imgGrid.Children.Add(checkBadge);

            var caption = new Border
            {
                Padding = new Thickness(14, 11, 14, 12),
                Background = new SolidColorBrush(Color.FromArgb(0xCC, 0x10, 0x10, 0x18)),
                Child = new DockPanel
                {
                    Children =
                    {
                        new Border
                        {
                            Width = 10, Height = 10, CornerRadius = new CornerRadius(5),
                            Background = new SolidColorBrush(acc),
                            VerticalAlignment = VerticalAlignment.Center,
                            Margin = new Thickness(0, 0, 9, 0)
                        },
                        new TextBlock
                        {
                            Text = preset.Title,
                            FontSize = 14.5,
                            FontWeight = FontWeights.SemiBold,
                            Foreground = Brushes.White,
                            VerticalAlignment = VerticalAlignment.Center,
                            TextTrimming = TextTrimming.CharacterEllipsis
                        }
                    }
                }
            };

            var card = new Border
            {
                Margin = new Thickness(8),
                CornerRadius = new CornerRadius(14),
                ClipToBounds = true,
                Cursor = Cursors.Hand,
                VerticalAlignment = VerticalAlignment.Center,
                BorderThickness = new Thickness(2),
                Background = new SolidColorBrush(Color.FromArgb(0xA0, 0x12, 0x12, 0x1B)),
                Child = new StackPanel { Children = { imgGrid, caption } }
            };

            var captured = preset;
            card.MouseLeftButtonUp += (_, e) =>
            {
                SelectPreset(captured);
                if (e.ClickCount >= 2)
                    Finish(applySelected: true, openPage: "look");
            };

            _tiles.Add((preset, card, checkBadge));
            grid.Children.Add(card);
        }

        Grid.SetRow(grid, 1);
        layout.Children.Add(grid);

        // ---- Footer ----
        var footer = new Grid { Margin = new Thickness(0, 18, 0, 0) };
        footer.ColumnDefinitions.Add(new ColumnDefinition());
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var leftBar = new StackPanel { Orientation = Orientation.Vertical, VerticalAlignment = VerticalAlignment.Center };
        leftBar.Children.Add(_syncAccent);

        var weBtn = new Button
        {
            Style = (Style)Application.Current.FindResource("SecondaryButton"),
            Content = "Wallpaper Engine 1-Klick-Import öffnen →",
            HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(0, 8, 0, 0),
            Padding = new Thickness(12, 7, 12, 7),
            FontSize = 12
        };
        weBtn.Click += (_, _) => Finish(applySelected: true, openPage: "weimport");
        leftBar.Children.Add(weBtn);

        var customBtn = new Button
        {
            Style = (Style)Application.Current.FindResource("SecondaryButton"),
            Content = "Eigenes Bild wählen …",
            Margin = new Thickness(0, 0, 10, 0),
            Padding = new Thickness(14, 10, 14, 10)
        };
        customBtn.Click += (_, _) =>
        {
            var d = new Microsoft.Win32.OpenFileDialog { Filter = "Bilder|*.png;*.jpg;*.jpeg;*.webp;*.bmp" };
            if (d.ShowDialog(this) != true) return;
            var s = Config.Current;
            s.AppBackdrop = d.FileName;
            s.LastUpdateWelcomeVersion = AppBackdrops.CurrentUpdateTag;
            try { Config.Save(); } catch (Exception ex) { Config.Log(ex); }
            Close();
            App.Current.ApplySettings();
            _onCompleted?.Invoke("look");
        };

        var skipBtn = new Button
        {
            Style = (Style)Application.Current.FindResource("SecondaryButton"),
            Content = "Schlichtes Dunkel",
            Margin = new Thickness(0, 0, 10, 0),
            Padding = new Thickness(14, 10, 14, 10)
        };
        skipBtn.Click += (_, _) => Finish(applySelected: false, openPage: null);

        var applyBtn = new Button
        {
            Style = (Style)Application.Current.FindResource("AccentButton"),
            Content = "Übernehmen",
            Padding = new Thickness(20, 10, 20, 10),
            FontWeight = FontWeights.SemiBold
        };
        applyBtn.Click += (_, _) => Finish(applySelected: true, openPage: "look");

        var rightBar = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Bottom,
            Children = { customBtn, skipBtn, applyBtn }
        };

        footer.Children.Add(leftBar);
        Grid.SetColumn(rightBar, 1);
        footer.Children.Add(rightBar);
        Grid.SetRow(footer, 2);
        layout.Children.Add(footer);

        root.Children.Add(layout);
        Content = root;

        SelectPreset(_selected);
    }

    void SelectPreset(AppBackdropPreset preset)
    {
        _selected = preset;
        _bgPreview.Source = AppBackdrops.LoadBitmap(preset.FileName, decodeWidth: 1600);

        foreach (var (p, card, checkBadge) in _tiles)
        {
            bool active = p.Id == preset.Id;
            Theme.TryParse(p.Accent, out var acc);
            card.BorderBrush = active
                ? new SolidColorBrush(acc)
                : new SolidColorBrush(Color.FromArgb(0x28, 255, 255, 255));
            card.Effect = active
                ? new DropShadowEffect { Color = acc, BlurRadius = 18, ShadowDepth = 0, Opacity = 0.55 }
                : null;
            checkBadge.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    void Finish(bool applySelected, string? openPage)
    {
        var s = Config.Current;
        if (applySelected)
        {
            s.AppBackdrop = _selected.FileName;
            if (_syncAccent.IsChecked == true)
            {
                s.Accent = _selected.Accent;
                Theme.Apply(s.Accent);
            }
        }
        else
        {
            // Explizit "Schlichtes Dunkel" gewählt
            s.AppBackdrop = "";
        }
        s.LastUpdateWelcomeVersion = AppBackdrops.CurrentUpdateTag;
        try { Config.Save(); } catch (Exception ex) { Config.Log(ex); }

        Close();
        App.Current.ApplySettings();
        _onCompleted?.Invoke(openPage);
    }
}
