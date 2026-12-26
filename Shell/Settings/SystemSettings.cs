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

        p.Children.Add(Section("Windows-Benachrichtigungen"));
        p.Children.Add(Card(
            Row("Windows-Banner automatisch aus",
                "Solange „Eigene Benachrichtigungen“ aktiv ist, schaltet FancyEngine die Windows-Banner automatisch aus (Mitteilungszentrale bleibt aktiv) und stellt sie beim Ausschalten oder Beenden wieder her.",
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
        var p = Page("System & Updates", "Autostart, automatische GitHub-Updates, Tastenkürzel und Wartung.");
        var s = Config.Current;

        p.Children.Add(Card(
            Row("Mit Windows starten", "FancyEngine startet automatisch direkt nach der Anmeldung",
                LiveToggle(Autostart.IsEnabled, v => { try { Autostart.Set(v); } catch (Exception ex) { Config.Log(ex); } }), ""),
            Row("Startmenü & Windows-Suche", "Windows-Taste, Start-Symbol und Suchfeld-Overlay verwaltest du direkt in ihren eigenen Tabs",
                Buttons(Btn("Startmenü →", () => ShowPage("startmenu")), Btn("Windows-Suche →", () => ShowPage("search"))), "")));

        if (EngineModes.Available)
        {
            p.Children.Add(Section("Modus"));
            p.Children.Add(Card(
                Row("Standard oder Performance (Beta)", "Performance zeigt nur den Desktop und braucht deutlich weniger Arbeitsspeicher",
                    Btn("Modi vergleichen", () => EngineModes.ShowPicker(), accent: true), "\uEC4A")));
        }

        // ---- Automatische Updates (GitHub) ----
        p.Children.Add(Section("Updates (GitHub)"));
        var updStatus = new TextBlock { FontSize = 12, Foreground = Subtle, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 3, 0, 0) };
        Button? updBtn = null;
        void SyncUpd()
        {
            updStatus.Text = $"Installiert: v{AutoUpdater.CurrentVersionText} · {AutoUpdater.Status}";
            updStatus.Foreground = AutoUpdater.LastCheckFailed
                ? new SolidColorBrush(Color.FromRgb(0xFF, 0x6B, 0x6B))
                : (AutoUpdater.Status.StartsWith("✓") || AutoUpdater.Status.StartsWith("⬆")
                    ? new SolidColorBrush(Color.FromRgb(0x63, 0xE6, 0x8C))
                    : Subtle);
            if (updBtn != null)
            {
                updBtn.IsEnabled = !AutoUpdater.IsBusy;
                updBtn.Content = AutoUpdater.IsBusy ? "Prüft …" : "Jetzt prüfen & updaten";
            }
        }
        updBtn = Btn("Jetzt prüfen & updaten", () => { _ = AutoUpdater.CheckAndUpdateAsync(autoInstall: true); SyncUpd(); }, accent: true);
        var openGhBtn = Btn("GitHub Releases", () => Launch.Start(AutoUpdater.LatestReleasePageUrl));
        SyncUpd();
        AutoUpdater.StatusChanged += SyncUpd;
        p.Unloaded += (_, _) => AutoUpdater.StatusChanged -= SyncUpd;

        p.Children.Add(Card(
            Row("Automatische Updates (GitHub)",
                "Prüft nach dem Start und alle 2 Minuten automatisch auf neue Releases von Pikaswelt/FancyEngine und fragt bei jeder neuen Version einmal nach",
                Toggle(s.AutoUpdateEnabled, v => s.AutoUpdateEnabled = v), "\uE896", updStatus),
            Row("Manuell prüfen", "Sucht sofort nach einer neuen Version auf GitHub und installiert sie bei Bedarf", Buttons(openGhBtn, updBtn), "\uE72C")));

        p.Children.Add(Section("Tastenkürzel"));
        p.Children.Add(Card(
            Row("Kontrollzentrum öffnen", "Auch über das Tray-Menü erreichbar", Kbd("Strg", "Alt", "K"), "\uE713"),
            Row("Sperrbildschirm öffnen", null, Kbd("Strg", "Alt", "L"), ""),
            Row("Startmenü öffnen", "Zusätzlich zu Windows-Taste & Taskleisten-Startsymbol", Kbd("Strg", "Alt", "Leertaste"), ""),
            Row("Windows-Suche öffnen", "Zusätzlich zum Klick ins Taskleisten-Suchfeld", Kbd("Win", "S"), "\uE721")));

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
}
