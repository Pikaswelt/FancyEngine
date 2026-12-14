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
    // =====================================================================
    //  Custom Task-Manager (minimalistisches Homescreen-Design, Opt-in)
    // =====================================================================
    FrameworkElement TaskManagerPage()
    {
        var p = Page("Task-Manager", "Minimalistischer Task-Manager im cleanen FancyEngine-Homescreen-Design – gleicher Aufbau & alle Funktionen (Prozesse, Leistung, App-Verlauf, Autostart, Benutzer, Details, Dienste).");
        var s = Config.Current;
        bool ifeoActive = TaskManagerSystemHook.IsSystemReplaced();

        var openBtn = Btn("Task-Manager jetzt öffnen", () => App.Current.OpenTaskManager(force: true), accent: true);
        var origBtn = Btn("Windows-Original", () => TaskManagerSystemHook.LaunchOriginalWindowsTaskManager(this));

        p.Children.Add(Card(
            Row("Custom Task-Manager aktivieren",
                "Für FancyEngine-Suche, Startmenü, Dock, Kontrollzentrum und Tray. Das Tastenkürzel lässt sich separat einstellen.",
                Toggle(s.TaskManagerEnabled, v => { s.TaskManagerEnabled = v; RefreshPage("taskmgr"); }), "\uE9D9"),
            Row("Direkt starten",
                "Öffnet die Vorschau. Das Windows-Original ist bei aktivem systemweitem Ersatz nicht direkt verfügbar.",
                Buttons(origBtn, openBtn), "\uE768")));

        p.Children.Add(Section("Integration & Verhalten"));
        p.Children.Add(Card(
            Row("Strg + Shift + Esc abfangen",
                "Gilt nur bei aktiviertem Custom Task-Manager. Der Aufruf über die Windows-Taskleiste ist davon unabhängig.",
                Toggle(s.TaskManagerInterceptShortcut, v => s.TaskManagerInterceptShortcut = v), "\uE765"),
            Row("Windows Task-Manager systemweit ersetzen (optional)",
                ifeoActive
                    ? "✓ Aktiv (IFEO): Auch Taskleiste-Rechtsklick & Strg+Alt+Entf → Task-Manager öffnen das FancyEngine-Design"
                    : "Nutzt den offiziellen Windows-IFEO-Schlüssel (wie Process Explorer, verändert keine Systemdateien, 1-Klick rückgängig)",
                Btn(ifeoActive ? "System-Ersatz aufheben" : "Systemweit ersetzen (Admin)", () =>
                {
                    bool target = !TaskManagerSystemHook.IsSystemReplaced();
                    if (TaskManagerSystemHook.SetSystemReplaced(target))
                    {
                        if (target) s.TaskManagerEnabled = true;
                        Changed();
                    }
                    else
                        MessageBox.Show(this, "Die Änderung wurde abgebrochen oder konnte nicht bestätigt werden. Bitte prüfe den angezeigten Status.",
                            "FancyEngine", MessageBoxButton.OK, MessageBoxImage.Warning);
                    RefreshPage("taskmgr");
                }, accent: !ifeoActive), "\uE7EF"),
            Row("Immer im Vordergrund",
                "Hält das Task-Manager-Fenster über anderen Programmen",
                Toggle(s.TaskManagerAlwaysOnTop, v => s.TaskManagerAlwaysOnTop = v), "\uE718"),
            Row("Aktualisierungsgeschwindigkeit",
                "Wie oft CPU, RAM, Datenträger, Netzwerk und Prozessliste aktualisiert werden",
                Segmented(
                    [("500", "Hoch (0,5 s)"), ("1000", "Normal (1 s)"), ("2000", "Niedrig (2 s)")],
                    s.TaskManagerUpdateMs.ToString(),
                    v => { if (int.TryParse(v, out int ms)) s.TaskManagerUpdateMs = ms; },
                    "taskmgr"), "\uEC4A")));

        return p;
    }
}
