using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace FancyEngine;

/// <summary>
/// Hält volle Einstellungsseiten übersichtlich: Das Wichtigste steht offen oben, alles Weitere liegt in aufklappbaren
/// Bereichen. Jeder zeigt zugeklappt, was darin steckt – es geht keine Einstellung verloren.
/// </summary>
public partial class SettingsWindow
{
    /// <summary>Kennzeichnet Überschriften aus <see cref="Section"/>.</summary>
    sealed record SectionMark(string Title);
    /// <summary>Kennzeichnet Zeilentitel aus <see cref="Row"/>.</summary>
    static readonly object RowTitle = new();

    /// <summary>Übersichten und Listen, bei denen Zuklappen nur im Weg wäre.</summary>
    static readonly HashSet<string> UnfoldedPages = ["home", "os", "store", "presets", "usage", "windows-live", "taskmgr"];

    /// <summary>Darum geht es auf der jeweiligen Seite – von Anfang an offen.</summary>
    static readonly string[] OpenByDefault =
    [
        "Zusatz-Ressourcen erforderlich", "Tastatur-Beleuchtungsmodus", "Beleuchtungs-Modus", "Farben", "Helligkeit",
        "Modus bearbeiten", "Startliste", "Cursor-Stil", "Sperrbildschirm-Hintergrund", "Kopfhörer", "Mikrofon",
        "Auf dem Desktop", "Widgets ein-", "Wobbly", "Easy KI-Setup", "Updates", "Verhalten", "Profil bearbeiten"
    ];

    /// <summary>Vom Benutzer auf- oder zugeklappt, solange FancyEngine läuft.</summary>
    static readonly Dictionary<string, bool> FoldState = new();

    static void FoldSections(FrameworkElement content, string page)
    {
        if (content is not StackPanel root || UnfoldedPages.Contains(page)) return;
        var all = root.Children.Cast<UIElement>().ToList();
        if (all.Count(IsSection) < 2) return;

        StackPanel? body = null;
        foreach (var child in all)
        {
            if (child is TextBlock { Tag: SectionMark mark })
            {
                int at = root.Children.IndexOf(child);
                root.Children.RemoveAt(at);
                body = new StackPanel { Margin = new Thickness(0, 6, 0, 8) };
                root.Children.Insert(at, FoldHeader(mark.Title, page, body));
                root.Children.Insert(at + 1, body);
            }
            else if (body != null)
            {
                root.Children.Remove(child);
                body.Children.Add(child);
            }
        }
        // Erst jetzt ist bekannt, was in den Bereichen steckt
        foreach (var header in root.Children.OfType<Button>())
            if (header.Tag is Action describe) describe();
    }

    static bool IsSection(UIElement e) => e is TextBlock { Tag: SectionMark };

    static Button FoldHeader(string title, string page, StackPanel body)
    {
        // Zähler und Bildschirmname in der Überschrift ändern sich, der Bereich bleibt derselbe
        var key = page + "|" + title.Split(" (")[0];
        bool open = FoldState.TryGetValue(key, out var remembered) ? remembered : OpenByDefault.Any(o => title.StartsWith(o, StringComparison.Ordinal));

        var arrow = new TextBlock
        {
            Text = "\uE70D", FontFamily = (FontFamily)Application.Current.Resources["IconFont"], FontSize = 12, Foreground = Subtle,
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(16, 0, 2, 0), RenderTransformOrigin = new Point(.5, .5)
        };
        var hint = new TextBlock { FontSize = 12, Foreground = Subtle, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 3, 0, 0) };
        var dock = new DockPanel();
        DockPanel.SetDock(arrow, Dock.Right);
        dock.Children.Add(arrow);
        dock.Children.Add(new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center,
            Children = { new TextBlock { Text = title, FontSize = 13.5, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White, TextTrimming = TextTrimming.CharacterEllipsis }, hint }
        });
        var header = new Button { Content = dock, Template = FoldTemplate, Cursor = Cursors.Hand, Margin = new Thickness(0, 0, 0, 8), Background = CardFill, BorderBrush = CardEdge };
        AutomationProperties.SetName(header, title);

        void Show()
        {
            body.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
            arrow.RenderTransform = new RotateTransform(open ? 180 : 0);
            hint.Visibility = open || hint.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
            AutomationProperties.SetItemStatus(header, open ? "Aufgeklappt" : "Zugeklappt");
        }
        header.Click += (_, _) => { FoldState[key] = open = !open; Show(); };
        header.Tag = (Action)(() => { hint.Text = string.Join("  ·  ", RowTitles(body).Distinct().Take(6)); Show(); });
        return header;
    }

    static IEnumerable<string> RowTitles(DependencyObject parent)
    {
        foreach (var child in LogicalTreeHelper.GetChildren(parent).OfType<DependencyObject>())
        {
            if (child is TextBlock t && ReferenceEquals(t.Tag, RowTitle)) yield return t.Text;
            else foreach (var inner in RowTitles(child)) yield return inner;
        }
    }

    static readonly ControlTemplate FoldTemplate = MakeFoldTemplate();

    static ControlTemplate MakeFoldTemplate()
    {
        var box = new FrameworkElementFactory(typeof(Border), "Box");
        box.SetValue(Border.CornerRadiusProperty, new CornerRadius(12));
        box.SetValue(Border.PaddingProperty, new Thickness(16, 11, 14, 11));
        box.SetValue(Border.BorderThicknessProperty, new Thickness(1));
        box.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Control.BackgroundProperty));
        box.SetValue(Border.BorderBrushProperty, new TemplateBindingExtension(Control.BorderBrushProperty));
        box.AppendChild(new FrameworkElementFactory(typeof(ContentPresenter)));
        var template = new ControlTemplate(typeof(Button)) { VisualTree = box };
        var over = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
        over.Setters.Add(new Setter(Border.BackgroundProperty, Theme.Frozen(new SolidColorBrush(Color.FromRgb(0x33, 0x33, 0x37))), "Box"));
        template.Triggers.Add(over);
        template.Seal();
        return template;
    }
}
