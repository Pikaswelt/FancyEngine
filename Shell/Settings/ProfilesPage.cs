using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;

namespace FancyEngine;

public partial class SettingsWindow
{
    string editing = "game";
    static readonly Dictionary<string,string> ProfileTriggers = new()
    {
        ["game"] = "Vollbildspiel", ["foreground"] = "Aktive App", ["battery"] = "Akkustand unter",
        ["time"] = "Uhrzeit", ["audio"] = "Audiogerät verbunden"
    };

    FrameworkElement ProfilesPage()
    {
        var o = Config.Current.Profiles;
        var page = Page("Profile & Kontrolle", "Strg + Alt + K öffnet das Kontrollzentrum. Manuelle Profile gelten bis zum Wechsel oder bis FancyEngine beendet wird.");
        void SavePage() { Changed(); RefreshPage("profiles"); }
        void Pick(string? id) { ProfileManager.Choose(id); RefreshPage("profiles"); }

        var overrideButtons = new WrapPanel();
        foreach (var (key, title) in ProfileOptions.Names)
            overrideButtons.Children.Add(Compact(title, () => Pick(key), ProfileManager.Manual == key));
        overrideButtons.Children.Add(Compact("Standard", () => Pick(""), ProfileManager.Manual == ""));
        overrideButtons.Children.Add(Compact("Freigeben", () => Pick(null), ProfileManager.Manual == null));

        page.Children.Add(Card(
            Row("Kontrollzentrum", "Profil, Geräte und Medien direkt steuern.", Btn("Öffnen", App.Current.ToggleControlCenter, true)),
            Row("Manuelle Auswahl", "Freigeben übergibt die Steuerung wieder an die Automatik.", null, null, overrideButtons),
            Row("Profile automatisch wechseln", "Die erste passende Regel gewinnt. Ohne Treffer gilt der Standard.",
                Toggle(o.Automatic, value => { o.Automatic = value; ProfileManager.Choose(null); RefreshPage("profiles"); })),
            Row("Szenen im Akkubetrieb reduzieren", "Maximal 30 Bilder/s und 75 % Rendergröße je Achse bei Akku, Energiesparmodus oder reduzierten Effekten.",
                Toggle(o.AdaptiveScenes, v => o.AdaptiveScenes = v))));

        page.Children.Add(Section("Regeln nach Priorität"));
        for (int i = 0; i < o.Rules.Count; i++)
        {
            int index = i;
            var rule = o.Rules[i];
            var controls = new WrapPanel { Margin = new Thickness(0,6,0,0) };
            controls.Children.Add(Choice(ProfileTriggers, rule.Trigger, v => { rule.Trigger = v; rule.Value = ""; SavePage(); }, 172));
            controls.Children.Add(Choice(ProfileOptions.Names, rule.Profile, v => rule.Profile = v, 140));
            if (rule.Trigger != "game") controls.Children.Add(Input(rule.Value ?? "", v => rule.Value = v, 180));
            void MoveRule(int delta)
            {
                o.Rules.RemoveAt(index);
                o.Rules.Insert(index + delta, rule);
                SavePage();
            }
            string hint = rule.Trigger switch
            {
                "foreground" => "Prozessnamen mit Komma trennen, z. B. Code, devenv.exe",
                "battery" => "Prozent von 1 bis 100. Gilt nur ohne Netzstrom.",
                "audio" => "Teil des Namens eines verfügbaren Ausgabegeräts, z. B. Headset",
                "time" => "Im Format 22:00-07:00, auch über Mitternacht",
                _ => "Vollbild im Vordergrund, gängige Browser ausgenommen"
            };
            page.Children.Add(Card(Row($"Regel {i+1}", hint, Buttons(
                MoveButton(true, i > 0, () => MoveRule(-1)),
                MoveButton(false, i + 1 < o.Rules.Count, () => MoveRule(1)),
                IconBtn("\uE74D", "Regel löschen", () => { o.Rules.RemoveAt(index); SavePage(); }),
                Toggle(rule.Enabled, v => rule.Enabled = v)), null, controls)));
        }
        page.Children.Add(Btn("+ Regel hinzufügen", () => { o.Rules.Add(new()); SavePage(); }));

        page.Children.Add(Section("Profil bearbeiten"));
        page.Children.Add(Segmented(ProfileOptions.Names.Select(x => (x.Key, x.Value)).ToArray(), editing, v => editing = v, "profiles"));
        var p = o.Profiles[editing];
        var outputs = new Dictionary<string,string> { [""] = "Nicht wechseln" };
        foreach (var device in VolumeEngine.Outputs()) outputs[device.Id] = device.Name;
        if (!string.IsNullOrEmpty(p.OutputId)) outputs.TryAdd(p.OutputId, "Gerät nicht verbunden");
        var monitors = MonitorHelper.GetMonitors().ToDictionary(x => x.Index.ToString(), x => x.ShortName);
        monitors.TryAdd(p.Monitor.ToString(), $"Bildschirm {p.Monitor} (getrennt)");
        page.Children.Add(Card(
            Row("Live-Hintergründe pausieren", "Videos, Webinhalte und App-Hintergründe", Toggle(p.PauseWallpaper, v => p.PauseWallpaper = v)),
            Row("Widgets pausieren", "Desktop-Symbole bleiben verfügbar.", Toggle(p.PauseWidgets, v => p.PauseWidgets = v)),
            Row("Dock ausblenden", null, Toggle(p.HideDock, v => p.HideDock = v)),
            Row("Nicht stören", "FancyEngine-Banner unterdrücken", Toggle(p.Quiet, v => p.Quiet = v)),
            Row("Fenstereffekte reduzieren", "Wackeln und Einblenden pausieren", Toggle(p.ReduceMotion, v => p.ReduceMotion = v)),
            Row("Beleuchtung", "Nur für aktivierte RGB-Geräte", Choice(new() { [""] = "Unverändert", ["gaming"] = "Bildschirmfarben", ["accent"] = "Akzentfarbe", ["off"] = "Aus" }, p.Lighting, v => p.Lighting = v)),
            Row("Audioausgabe", "Multimedia-Gerät beim Profilwechsel wiederherstellen", Choice(outputs, p.OutputId, v => p.OutputId = v)),
            Row("Lautstärke", Config.Current.VolumeKeepMax ? "Dauerhaftes Maximum ist aktiv." : "Die Stummschaltung bleibt erhalten.",
                SliderBox(-1, 100, p.Volume, v => v < 0 ? "Behalten" : $"{v:0} %", v => p.Volume = (int)Math.Round(v), 1))));
        page.Children.Add(Card(
            Row("Programm beim Wechsel öffnen", string.IsNullOrEmpty(p.Launch) ? "Optional. Geöffnete Programme bleiben beim Verlassen offen." : Path.GetFileName(p.Launch),
                Buttons(Btn("EXE wählen", () =>
                {
                    var dialog = new OpenFileDialog { Filter = "Programm (*.exe)|*.exe", CheckFileExists = true };
                    if (dialog.ShowDialog(this) == true) { p.Launch = dialog.FileName; SavePage(); }
                }), IconBtn("\uE74D", "Programm entfernen", () => { p.Launch = ""; SavePage(); }))),
            Row("Fenster verschieben", "Prozessnamen, z. B. Discord, Code. Maximierte und minimierte Fenster bleiben unverändert.",
                Input(p.WindowApps ?? "", v => p.WindowApps = v)),
            Row("Zielmonitor", "Fehlt der Bildschirm, bleiben die Fenster an ihrem Platz.",
                Choice(monitors, p.Monitor.ToString(), v => p.Monitor = int.Parse(v))),
            Row("Nebeneinander anordnen", "Beim Profilwechsel die ursprünglichen Positionen wiederherstellen.", Toggle(p.Split, v => p.Split = v))));

        page.Children.Add(Section("Kontrollzentrum anpassen"));
        var order = ControlCenterWindow.Order(o).ToList();
        var rows = new List<UIElement>();
        for (int i = 0; i < order.Count; i++)
        {
            int index = i;
            string key = order[i];
            void Move(int delta)
            {
                order.RemoveAt(index);
                order.Insert(index + delta, key);
                o.Order = order;
                SavePage();
            }
            rows.Add(Row(ControlCenterWindow.Labels[key], null, Buttons(
                MoveButton(true, index > 0, () => Move(-1)),
                MoveButton(false, index < order.Count - 1, () => Move(1)),
                Compact(o.Large.Contains(key) ? "Groß" : "Klein", () =>
                {
                    if (!o.Large.Remove(key)) o.Large.Add(key);
                    SavePage();
                }),
                Toggle(!o.Hidden.Contains(key), visible =>
                {
                    o.Hidden.RemoveAll(id => id == key);
                    if (!visible) o.Hidden.Add(key);
                }))));
        }
        page.Children.Add(Card(rows.ToArray()));
        page.Children.Add(Btn("Kacheln zurücksetzen", () => { o.Hidden.Clear(); o.Large.Clear(); o.Order.Clear(); SavePage(); }));
        return page;
    }

    static Button Compact(string title, Action run, bool active = false)
    {
        var button = Btn(title, run, active);
        button.Padding = new Thickness(11,7,11,7);
        button.Margin = new Thickness(2);
        return button;
    }

    static Button MoveButton(bool up, bool enabled, Action action)
    {
        var b = IconBtn(up ? "\uE74A" : "\uE74B", up ? "Nach oben" : "Nach unten", action);
        b.IsEnabled = enabled;
        b.Opacity = enabled ? 1 : 0.3;
        return b;
    }

    ComboBox Choice(Dictionary<string,string> choices, string? selected, Action<string> change, double width = 242)
    {
        var box = new ComboBox
        {
            ItemsSource = choices, DisplayMemberPath = "Value", SelectedValuePath = "Key", SelectedValue = selected ?? "",
            Width = width, Padding = new Thickness(8,6,8,6), Margin = new Thickness(0,0,6,0), Foreground = Brushes.Black
        };
        box.SelectionChanged += (_, _) => { if (box.SelectedValue is string key) { change(key); Changed(); } };
        return box;
    }
}
