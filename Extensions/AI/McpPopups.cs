using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using WF = System.Windows.Forms;

namespace FancyEngine;

/// <summary>Feld-Definition für interaktive KI-Formulare (<c>fancyengine_form</c>).</summary>
public sealed class McpFormField
{
    public string Name { get; set; } = "";
    public string Label { get; set; } = "";
    /// <summary>text, textarea, number, select, checkbox</summary>
    public string Type { get; set; } = "text";
    public string? DefaultValue { get; set; }
    public List<string>? Options { get; set; }
    public bool Required { get; set; }
}

/// <summary>
/// Minimalistische FancyEngine-Glas-Popups, interaktive Rückfragen (Buttons) &amp; Formulare für KI-Agenten (MCP).
/// </summary>
public static class McpPopups
{
    static readonly List<Window> ActiveToasts = new();
    const int MaxActiveToasts = 4;

    /// <summary>Zeigt ein minimalistisches Glas-Popup oben rechts auf dem Desktop (klaut keinen Fokus).</summary>
    public static void ShowToast(string title, string message, string kind = "info", double durationSec = 6.0, string? actionLabel = null, Action? onAction = null)
    {
        var app = Application.Current;
        if (app == null || App.Exiting) return;

        app.Dispatcher.BeginInvoke(() =>
        {
            if (App.Exiting) return;
            var (accentCol, glyph) = kind.ToLowerInvariant() switch
            {
                "success" => (Color.FromRgb(0x30, 0xD1, 0x58), "\uE73E"),
                "warning" => (Color.FromRgb(0xFF, 0xB0, 0x20), "\uE7BA"),
                "error"   => (Color.FromRgb(0xFF, 0x45, 0x3A), "\uEA39"),
                _         => (Theme.Accent, "\uE946"),
            };

            var w = new Window
            {
                Width = 376,
                SizeToContent = SizeToContent.Height,
                WindowStyle = WindowStyle.None,
                AllowsTransparency = true,
                Background = Brushes.Transparent,
                ShowInTaskbar = false,
                ShowActivated = false,
                Topmost = true,
                ResizeMode = ResizeMode.NoResize,
                Opacity = 0,
            };

            var closeBtn = new Button
            {
                Content = "\uE8BB",
                FontFamily = (FontFamily)Application.Current.Resources["IconFont"],
                FontSize = 9,
                Width = 24, Height = 24,
                Background = Brushes.Transparent, BorderThickness = new Thickness(0),
                Foreground = new SolidColorBrush(Color.FromArgb(0x88, 255, 255, 255)),
                Cursor = Cursors.Hand, VerticalAlignment = VerticalAlignment.Top
            };
            closeBtn.Click += (_, _) => DismissToast(w);

            var iconBadge = new Border
            {
                Width = 32, Height = 32, CornerRadius = new CornerRadius(9),
                Margin = new Thickness(0, 0, 12, 0), VerticalAlignment = VerticalAlignment.Top,
                Background = new SolidColorBrush(Color.FromArgb(0x2E, accentCol.R, accentCol.G, accentCol.B)),
                BorderBrush = new SolidColorBrush(Color.FromArgb(0x66, accentCol.R, accentCol.G, accentCol.B)),
                BorderThickness = new Thickness(1),
                Child = new TextBlock
                {
                    Text = glyph,
                    FontFamily = (FontFamily)Application.Current.Resources["IconFont"],
                    FontSize = 14,
                    Foreground = new SolidColorBrush(accentCol),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                }
            };

            var textStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            textStack.Children.Add(new TextBlock
            {
                Text = "FANCYENGINE KI",
                FontSize = 9.5, FontWeight = FontWeights.Bold,
                Foreground = new SolidColorBrush(Color.FromArgb(0xBB, accentCol.R, accentCol.G, accentCol.B))
            });
            textStack.Children.Add(new TextBlock
            {
                Text = string.IsNullOrWhiteSpace(title) ? "FancyEngine" : title,
                FontSize = 13.5, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White,
                TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0)
            });
            if (!string.IsNullOrWhiteSpace(message))
            {
                textStack.Children.Add(new TextBlock
                {
                    Text = message,
                    FontSize = 12, Foreground = new SolidColorBrush(Color.FromArgb(0xCC, 255, 255, 255)),
                    TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 3, 0, 0)
                });
            }

            if (!string.IsNullOrWhiteSpace(actionLabel) && onAction != null)
            {
                var actBtn = new Button
                {
                    Content = actionLabel,
                    Style = (Style)Application.Current.FindResource("AccentButton"),
                    Padding = new Thickness(12, 5, 12, 5),
                    FontSize = 11.5,
                    HorizontalAlignment = HorizontalAlignment.Left,
                    Margin = new Thickness(0, 8, 0, 0)
                };
                actBtn.Click += (_, _) => { try { onAction(); } catch { } DismissToast(w); };
                textStack.Children.Add(actBtn);
            }

            var dock = new DockPanel { LastChildFill = true };
            DockPanel.SetDock(iconBadge, Dock.Left);
            DockPanel.SetDock(closeBtn, Dock.Right);
            dock.Children.Add(iconBadge);
            dock.Children.Add(closeBtn);
            dock.Children.Add(textStack);

            var card = new Border
            {
                CornerRadius = new CornerRadius(14),
                Padding = new Thickness(14, 12, 12, 12),
                Margin = new Thickness(6),
                Background = new SolidColorBrush(Color.FromArgb(0xEC, 0x0E, 0x10, 0x18)),
                BorderBrush = new SolidColorBrush(Color.FromArgb(0x55, accentCol.R, accentCol.G, accentCol.B)),
                BorderThickness = new Thickness(1),
                CacheMode = new BitmapCache(),
                Child = dock
            };
            card.MouseLeftButtonUp += (_, e) =>
            {
                if (e.OriginalSource is not Button) DismissToast(w);
            };
            w.Content = card;

            var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(Math.Clamp(durationSec, 2, 30)) };
            t.Tick += (_, _) => { t.Stop(); DismissToast(w); };

            while (ActiveToasts.Count >= MaxActiveToasts)
            {
                var oldest = ActiveToasts[0];
                ActiveToasts.RemoveAt(0);
                DismissToast(oldest);
            }
            ActiveToasts.Add(w);
            w.Closed += (_, _) => { t.Stop(); if (ActiveToasts.Remove(w)) ReflowToasts(); };
            w.Show();
            w.UpdateLayout();
            ReflowToasts();

            var fade = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(220)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } };
            w.BeginAnimation(UIElement.OpacityProperty, fade);
            t.Start();
        });
    }

    static void DismissToast(Window w)
    {
        if (!w.IsLoaded || Equals(w.Tag, "dismissing")) return;
        w.Tag = "dismissing";
        var fade = new DoubleAnimation(w.Opacity, 0, TimeSpan.FromMilliseconds(180));
        fade.Completed += (_, _) => { try { w.Close(); } catch { } };
        w.BeginAnimation(UIElement.OpacityProperty, fade);
    }

    static void ReflowToasts()
    {
        var wa = SystemParameters.WorkArea;
        double top = wa.Top + 16;
        foreach (var w in ActiveToasts.ToList())
        {
            w.Left = wa.Right - w.Width - 16;
            w.Top = top;
            top += Math.Max(78, w.ActualHeight) + 6;
        }
    }

    /// <summary>Zeigt eine interaktive KI-Rückfrage mit klickbaren Buttons und liefert die gewählte Option zurück.</summary>
    public static Task<(bool Answered, string? Choice)> AskAsync(string title, string question, string[] options, int timeoutSec = 90)
    {
        var tcs = new TaskCompletionSource<(bool, string?)>(TaskCreationOptions.RunContinuationsAsynchronously);
        var app = Application.Current;
        if (app == null || App.Exiting) { tcs.TrySetResult((false, null)); return tcs.Task; }

        app.Dispatcher.BeginInvoke(() =>
        {
            if (App.Exiting) { tcs.TrySetResult((false, null)); return; }
            var opts = (options is { Length: > 0 } ? options : ["Ja", "Nein"]).Take(6).ToArray();
            var w = new Window
            {
                Title = string.IsNullOrWhiteSpace(title) ? "FancyEngine KI-Rückfrage" : title,
                Width = 460,
                SizeToContent = SizeToContent.Height,
                WindowStyle = WindowStyle.None,
                AllowsTransparency = true,
                Background = Brushes.Transparent,
                WindowStartupLocation = WindowStartupLocation.CenterScreen,
                Topmost = true,
                ResizeMode = ResizeMode.NoResize
            };

            var btnWrap = new WrapPanel { Margin = new Thickness(0, 16, 0, 0), HorizontalAlignment = HorizontalAlignment.Right };
            for (int i = 0; i < opts.Length; i++)
            {
                string opt = opts[i];
                var b = new Button
                {
                    Content = opt,
                    Style = (Style)Application.Current.FindResource(i == 0 ? "AccentButton" : "FlatButton"),
                    Padding = new Thickness(16, 8, 16, 8),
                    Margin = new Thickness(8, 6, 0, 0)
                };
                b.Click += (_, _) => { tcs.TrySetResult((true, opt)); w.Close(); };
                btnWrap.Children.Add(b);
            }

            var cancelBtn = new Button
            {
                Content = "\uE8BB",
                FontFamily = (FontFamily)Application.Current.Resources["IconFont"],
                FontSize = 10, Width = 28, Height = 28,
                Background = Brushes.Transparent, BorderThickness = new Thickness(0),
                Foreground = new SolidColorBrush(Color.FromArgb(0x88, 255, 255, 255)),
                Cursor = Cursors.Hand
            };
            cancelBtn.Click += (_, _) => { tcs.TrySetResult((false, null)); w.Close(); };

            var header = new DockPanel { LastChildFill = true };
            DockPanel.SetDock(cancelBtn, Dock.Right);
            header.Children.Add(cancelBtn);
            header.Children.Add(new StackPanel
            {
                Children =
                {
                    new TextBlock { Text = "FANCYENGINE KI · RÜCKFRAGE", FontSize = 10, FontWeight = FontWeights.Bold, Foreground = (Brush)Application.Current.Resources["AccentBrush"] },
                    new TextBlock { Text = string.IsNullOrWhiteSpace(title) ? "Entscheidung benötigt" : title, FontSize = 17, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White, Margin = new Thickness(0, 3, 0, 0) }
                }
            });

            w.Content = new Border
            {
                CornerRadius = new CornerRadius(16),
                Padding = new Thickness(22, 18, 22, 18),
                Margin = new Thickness(10),
                Background = new SolidColorBrush(Color.FromArgb(0xF5, 0x0E, 0x10, 0x18)),
                BorderBrush = new SolidColorBrush(Color.FromArgb(0x55, Theme.Accent.R, Theme.Accent.G, Theme.Accent.B)),
                BorderThickness = new Thickness(1.2),
                Child = new StackPanel
                {
                    Children =
                    {
                        header,
                        new TextBlock { Text = question, FontSize = 13.5, Foreground = new SolidColorBrush(Color.FromArgb(0xDD, 255, 255, 255)), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 0) },
                        btnWrap
                    }
                }
            };

            var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(Math.Clamp(timeoutSec, 10, 300)) };
            timer.Tick += (_, _) => { timer.Stop(); tcs.TrySetResult((false, null)); try { w.Close(); } catch { } };
            w.Closed += (_, _) => { timer.Stop(); tcs.TrySetResult((false, null)); };
            timer.Start();

            w.Show();
            Native.ForceForeground(w);
        });

        return tcs.Task;
    }

    /// <summary>Zeigt ein interaktives Glas-Formular mit Feldern (Text, Auswahl, Checkbox, Zahl) und gibt die Werte zurück.</summary>
    public static Task<(bool Submitted, Dictionary<string, object?> Values)> ShowFormAsync(string title, string? subtitle, List<McpFormField> fields, int timeoutSec = 180)
    {
        var tcs = new TaskCompletionSource<(bool, Dictionary<string, object?>)>(TaskCreationOptions.RunContinuationsAsynchronously);
        var app = Application.Current;
        if (app == null || App.Exiting) { tcs.TrySetResult((false, new())); return tcs.Task; }

        app.Dispatcher.BeginInvoke(() =>
        {
            if (App.Exiting) { tcs.TrySetResult((false, new())); return; }
            var w = new Window
            {
                Title = string.IsNullOrWhiteSpace(title) ? "FancyEngine KI-Formular" : title,
                Width = 490,
                MaxHeight = 640,
                SizeToContent = SizeToContent.Height,
                WindowStyle = WindowStyle.None,
                AllowsTransparency = true,
                Background = Brushes.Transparent,
                WindowStartupLocation = WindowStartupLocation.CenterScreen,
                Topmost = true,
                ResizeMode = ResizeMode.NoResize
            };

            var readers = new List<(string Name, bool Required, bool IsNumber, Func<object?> Read)>();
            var fieldPanel = new StackPanel { Margin = new Thickness(0, 12, 0, 6) };

            foreach (var f in fields)
            {
                if (string.IsNullOrWhiteSpace(f.Name)) continue;
                string label = string.IsNullOrWhiteSpace(f.Label) ? f.Name : f.Label;
                string type = (f.Type ?? "text").ToLowerInvariant();

                if (type == "checkbox")
                {
                    var cb = new CheckBox
                    {
                        Content = label,
                        Foreground = Brushes.White,
                        FontSize = 13,
                        IsChecked = string.Equals(f.DefaultValue, "true", StringComparison.OrdinalIgnoreCase),
                        Margin = new Thickness(0, 4, 0, 10)
                    };
                    fieldPanel.Children.Add(cb);
                    readers.Add((f.Name, false, false, () => cb.IsChecked == true));
                }
                else if (type == "select" && f.Options is { Count: > 0 })
                {
                    fieldPanel.Children.Add(new TextBlock { Text = label, FontSize = 12, Foreground = new SolidColorBrush(Color.FromArgb(0xBB, 255, 255, 255)), Margin = new Thickness(0, 0, 0, 4) });
                    var combo = new ComboBox { ItemsSource = f.Options, Margin = new Thickness(0, 0, 0, 10), Padding = new Thickness(8, 6, 8, 6) };
                    combo.SelectedItem = !string.IsNullOrEmpty(f.DefaultValue) && f.Options.Contains(f.DefaultValue) ? f.DefaultValue : f.Options[0];
                    fieldPanel.Children.Add(combo);
                    readers.Add((f.Name, f.Required, false, () => combo.SelectedItem?.ToString() ?? ""));
                }
                else
                {
                    fieldPanel.Children.Add(new TextBlock { Text = label + (f.Required ? " *" : ""), FontSize = 12, Foreground = new SolidColorBrush(Color.FromArgb(0xBB, 255, 255, 255)), Margin = new Thickness(0, 0, 0, 4) });
                    var tb = new TextBox
                    {
                        Text = f.DefaultValue ?? "",
                        Margin = new Thickness(0, 0, 0, 10),
                        AcceptsReturn = type == "textarea",
                        Height = type == "textarea" ? 72 : 32,
                        TextWrapping = type == "textarea" ? TextWrapping.Wrap : TextWrapping.NoWrap,
                        VerticalContentAlignment = type == "textarea" ? VerticalAlignment.Top : VerticalAlignment.Center
                    };
                    fieldPanel.Children.Add(tb);
                    readers.Add((f.Name, f.Required, type == "number", () =>
                    {
                        string v = tb.Text.Trim();
                        if (type == "number")
                        {
                            if (string.IsNullOrEmpty(v)) return "";
                            if (double.TryParse(v, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double d) && double.IsFinite(d))
                                return d;
                            if (double.TryParse(v, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.CurrentCulture, out double dc) && double.IsFinite(dc))
                                return dc;
                            return null;
                        }
                        return v;
                    }));
                }
            }

            var errTxt = new TextBlock { FontSize = 11.5, Foreground = new SolidColorBrush(Color.FromRgb(0xFF, 0x7A, 0x7A)), Visibility = Visibility.Collapsed, Margin = new Thickness(0, 0, 0, 6) };

            var okBtn = new Button { Content = "Übernehmen", Style = (Style)Application.Current.FindResource("AccentButton"), Padding = new Thickness(16, 8, 16, 8), Margin = new Thickness(8, 0, 0, 0) };
            var cancelBtn = new Button { Content = "Abbrechen", Style = (Style)Application.Current.FindResource("FlatButton"), Padding = new Thickness(16, 8, 16, 8) };

            cancelBtn.Click += (_, _) => { tcs.TrySetResult((false, new())); w.Close(); };
            okBtn.Click += (_, _) =>
            {
                var dict = new Dictionary<string, object?>();
                foreach (var (name, req, isNum, read) in readers)
                {
                    var val = read();
                    if (isNum && val == null)
                    {
                        errTxt.Text = $"Bitte gib für „{name}“ eine gültige Zahl ein.";
                        errTxt.Visibility = Visibility.Visible;
                        return;
                    }
                    if (req && (val == null || string.IsNullOrWhiteSpace(val.ToString())))
                    {
                        errTxt.Text = $"Bitte fülle das Pflichtfeld „{name}“ aus.";
                        errTxt.Visibility = Visibility.Visible;
                        return;
                    }
                    dict[name] = val;
                }
                tcs.TrySetResult((true, dict));
                w.Close();
            };

            var stack = new StackPanel
            {
                Children =
                {
                    new TextBlock { Text = "FANCYENGINE KI · EINRICHTUNG", FontSize = 10, FontWeight = FontWeights.Bold, Foreground = (Brush)Application.Current.Resources["AccentBrush"] },
                    new TextBlock { Text = string.IsNullOrWhiteSpace(title) ? "Konfiguration" : title, FontSize = 18, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White, Margin = new Thickness(0, 3, 0, 0) }
                }
            };
            if (!string.IsNullOrWhiteSpace(subtitle))
                stack.Children.Add(new TextBlock { Text = subtitle, FontSize = 12.5, Foreground = new SolidColorBrush(Color.FromArgb(0xB0, 255, 255, 255)), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) });

            stack.Children.Add(new ScrollViewer { MaxHeight = 400, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = fieldPanel });
            stack.Children.Add(errTxt);
            stack.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 8, 0, 0), Children = { cancelBtn, okBtn } });

            w.Content = new Border
            {
                CornerRadius = new CornerRadius(16),
                Padding = new Thickness(22, 18, 22, 18),
                Margin = new Thickness(10),
                Background = new SolidColorBrush(Color.FromArgb(0xF5, 0x0E, 0x10, 0x18)),
                BorderBrush = new SolidColorBrush(Color.FromArgb(0x55, Theme.Accent.R, Theme.Accent.G, Theme.Accent.B)),
                BorderThickness = new Thickness(1.2),
                Child = stack
            };

            var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(Math.Clamp(timeoutSec, 15, 600)) };
            timer.Tick += (_, _) => { timer.Stop(); tcs.TrySetResult((false, new())); try { w.Close(); } catch { } };
            w.Closed += (_, _) => { timer.Stop(); tcs.TrySetResult((false, new())); };
            timer.Start();

            w.Show();
            Native.ForceForeground(w);
        });

        return tcs.Task;
    }
}
