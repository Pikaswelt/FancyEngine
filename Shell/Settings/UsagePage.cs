using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;

namespace FancyEngine;

public partial class SettingsWindow
{
    int usageDays = 1, usageFilter, usageOffset;
    static TextBlock UsageText(string text, double size, Brush? brush = null) => new()
    {
        Text = text, FontSize = size, Foreground = brush ?? Brushes.White,
        VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis,
        Margin = new Thickness(0, 3, 0, 3)
    };

    FrameworkElement UsagePage()
    {
        var page = Page("Nutzungszeit", "Die Zeit zählt für das aktive Fenster. Nach fünf Minuten ohne Eingabe pausiert die App-Zeit. FancyEngine zählt seine Laufzeit auch im Leerlauf.");
        var options = new WrapPanel { Margin = new Thickness(0,0,0,12) };
        foreach (var (days, name) in new[] { (1,"Heute"), (7,"7 Tage"), (30,"30 Tage"), (0,"Gesamt") })
            options.Children.Add(Compact(name, () => { usageDays = days; usageOffset = 0; RefreshPage("usage"); }, usageDays == days));
        page.Children.Add(options);
        var summary = new UniformGrid { Columns = 3, Margin = new Thickness(0,8,0,12) };
        var daysChart = new UniformGrid { Columns = 7, Margin = new Thickness(0,0,0,14) };
        var results = new StackPanel();
        var error = UsageText("", 13, Brushes.Salmon);
        page.Children.Add(error);
        page.Children.Add(summary);
        page.Children.Add(Section("Aktive Zeit der letzten sieben Tage"));
        page.Children.Add(daysChart);
        var filters = new WrapPanel { Margin = new Thickness(0,4,0,10) };
        foreach (var (filter, title) in new[] { (0,"Alle"), (1,"Apps"), (2,"Spiele") })
            filters.Children.Add(Compact(title, () => { usageFilter = filter; usageOffset = 0; RefreshPage("usage"); }, usageFilter == filter));
        page.Children.Add(filters);
        page.Children.Add(results);
        var accent = (Brush)FindResource("AccentBrush");

        void Draw()
        {
            var ledger = UsageTracker.Snapshot();
            var today = DateOnly.FromDateTime(DateTime.Now);
            var period = ledger.Summary(today, usageDays);
            long active = period.Apps.Values.Sum();
            long games = period.Apps.Where(pair => ledger.IsGame(pair.Key)).Sum(pair => pair.Value);
            error.Text = UsageTracker.Error ?? "";
            error.Visibility = error.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            summary.Children.Clear();
            foreach (var (title, time) in new[] { ("Aktive Zeit", active), ("Davon Spiele", games), ("FancyEngine läuft", period.EngineMs) })
                summary.Children.Add(new StackPanel { Children = { UsageText(title, 13, Subtle), UsageText(UsageLedger.Duration(time), 26) } });

            var week = Enumerable.Range(-6, 7).Select(i => today.AddDays(i)).Select(date =>
                (Date: date, Time: ledger.Daily.GetValueOrDefault(date)?.Apps.Values.Sum() ?? 0L)).ToArray();
            long peak = Math.Max(1L, week.Max(d => d.Time));
            daysChart.Children.Clear();
            foreach (var (date, time) in week)
            {
                var day = new StackPanel { Margin = new Thickness(3,0,3,0), ToolTip = date.ToString("dd.MM.yyyy") };
                day.Children.Add(UsageText(UsageLedger.Duration(time), 11));
                day.Children.Add(new Grid { Height = 68, Children =
                {
                    new Border { Background = DividerFill, CornerRadius = new CornerRadius(5) },
                    new Border { Background = accent, Opacity = date == today ? 1 : 0.62, Height = time > 0 ? Math.Max(2, 68.0 * time / peak) : 0,
                        VerticalAlignment = VerticalAlignment.Bottom, CornerRadius = new CornerRadius(5) }
                } });
                day.Children.Add(UsageText(date == today ? "Heute" : date.ToString("ddd"), 12, Subtle));
                daysChart.Children.Add(day);
            }
            var entries = period.Apps.Where(x => usageFilter == 0 || ledger.IsGame(x.Key) == (usageFilter == 2))
                .OrderByDescending(x => x.Value).ThenBy(x => x.Key).ToList();
            results.Children.Clear();
            if (entries.Count == 0)
            {
                results.Children.Add(Card(Row("Keine Einträge", Config.Current.TrackUsage
                    ? "Öffne eine App oder ein Spiel. Die Zeit erscheint beim nächsten Fensterwechsel."
                    : "Die Erfassung ist ausgeschaltet.", null)));
                return;
            }

            var rows = new List<UIElement>();
            foreach (var (app, time) in entries.Skip(usageOffset).Take(10))
            {
                var chooser = new ContextMenu();
                foreach (var (title, mode) in new (string, bool?)[] { ("Automatisch erkennen", null), ("Als Spiel zählen", true), ("Als App zählen", false) })
                {
                    var item = new MenuItem { Header = title };
                    item.Click += (_, _) => { UsageTracker.SetCategory(app, mode); usageOffset = 0; Draw(); };
                    chooser.Items.Add(item);
                }
                var category = Btn(ledger.IsGame(app) ? "Spiel ▾" : "App ▾", () => chooser.IsOpen = true);
                category.ContextMenu = chooser;
                chooser.PlacementTarget = category;
                chooser.Placement = PlacementMode.Bottom;
                var bar = new Grid { Height = 5, Margin = new Thickness(0,7,0,0), Background = DividerFill };
                bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(time, GridUnitType.Star) });
                bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(0, active-time), GridUnitType.Star) });
                bar.Children.Add(new Border { Background = accent, CornerRadius = new CornerRadius(2) });
                rows.Add(Row(app, null, Buttons(UsageText(UsageLedger.Duration(time), 14), category), null, bar));
            }
            results.Children.Add(Card(rows.ToArray()));
            var nav = new WrapPanel();
            if (usageOffset > 0) nav.Children.Add(Compact("Zurück", () => { usageOffset -= 10; Draw(); }));
            if (entries.Count > usageOffset + 10) nav.Children.Add(Compact("Weitere Apps", () => { usageOffset += 10; Draw(); }));
            results.Children.Add(nav);
        }

        page.Children.Add(Section("Datenschutz"));
        page.Children.Add(Card(
            Row("Nutzungszeit lokal erfassen", "Nur Prozessnamen und Zeiten. Keine Fenstertitel oder Dateipfade. Die letzten 30 Tage und Gesamtsummen bleiben gespeichert.",
                Toggle(Config.Current.TrackUsage, v => { Config.Current.TrackUsage = v; UsageTracker.Apply(); Draw(); })),
            Row("Spielerkennung", "Vollbild ist ein Hinweis. Über die Kategorie neben jeder App kannst du die Zuordnung für alle Zeiträume ändern.", null),
            Row("Verlauf löschen", "Löscht alle erfassten Zeiten und Kategorieänderungen.", Btn("Löschen", () =>
            {
                if (MessageBox.Show(this, "Alle gespeicherten Nutzungszeiten und Zuordnungen endgültig löschen?", "Nutzungszeit",
                    MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
                UsageTracker.Reset();
                usageOffset = 0;
                Draw();
            }))));
        Draw();
        var timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(30) };
        timer.Tick += (_, _) => { if (IsActive && !results.IsMouseOver && !results.IsKeyboardFocusWithin && Config.Current.TrackUsage) Draw(); };
        void OnActive(object? sender, EventArgs e) => Draw();
        page.Loaded += (_, _) => { timer.Start(); Activated += OnActive; };
        page.Unloaded += (_, _) => { timer.Stop(); Activated -= OnActive; };
        return page;
    }
}
