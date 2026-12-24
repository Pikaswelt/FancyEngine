using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace FancyEngine;

public partial class SettingsWindow
{
    FrameworkElement StartModesPage()
    {
        var o = Config.Current.StartModes;
        var mode = o.Modes[o.Selected];
        var page = Page("Startmodi", "Wähle beim Start von Fancy Engine, welche Apps zusammen geöffnet werden. Esc überspringt die Auswahl.");
        void Update() { SaveNow(); RefreshPage("startmodes"); }
        void AddTarget(string name, string path)
        {
            mode.Targets.Add(new() { Name = name, Target = path });
            Update();
        }
        FrameworkElement MediaRow(string title, string file, string hint, Action<string> set)
        {
            var pick = Btn("Bild / Video wählen …", () =>
            {
                var dlg = new OpenFileDialog { Filter = ModeMedia.DialogFilter };
                if (dlg.ShowDialog(this) == true) { set(dlg.FileName); Update(); }
            });
            return Row(title, file.Length == 0 ? hint : File.Exists(file) ? Path.GetFileName(file) : "Datei fehlt – Ersatzmotiv aktiv",
                file.Length == 0 ? pick : Buttons(pick, Btn("Entfernen", () => { set(""); Update(); })));
        }
        Button Pick(string hex, Action<string> set)
        {
            var b = Btn(hex, () =>
            {
                using var dialog = new System.Windows.Forms.ColorDialog { FullOpen = true };
                try { dialog.Color = System.Drawing.ColorTranslator.FromHtml(hex); } catch { }
                if (dialog.ShowDialog() != System.Windows.Forms.DialogResult.OK) return;
                var c = dialog.Color;
                set($"#{c.R:X2}{c.G:X2}{c.B:X2}");
                Update();
            });
            b.BorderBrush = StartModeWindow.Paint(hex, "#18EFF5");
            b.BorderThickness = new Thickness(5,1,1,1);
            return b;
        }
        page.Children.Add(Card(
            Row("Beim App-Start anzeigen", "Nach dem Intro oder sofort, wenn es ausgeschaltet ist.", Toggle(o.Enabled, v => o.Enabled = v)),
            Row("Begrüßungsname", "Leer verwendet deinen Windows-Namen.", Input(o.User, v => o.User = v)),
            Row("Untertitel", null, Input(o.Subtitle, v => o.Subtitle = v)),
            Row("Startbildschirm gestalten", "Bilder und Videos tauschen, Objekte verschieben, Animationen wählen. Die Vorschau startet keine Apps.", Btn("Vorschau & Editor", () => App.Current.PreviewModes(), true)),
            Row("Animation", "So erscheinen Texte, Apps und Karten. Einzelne Objekte stellst du im Editor ein.",
                Segmented(ModeMotion.All.Where(k => !ModeMotion.IsLoop(k)).Select(k => (k, ModeMotion.Label(k))).ToArray(), o.Entrance, k => o.Entrance = k, "startmodes")),
            Row("Hintergrund langsam bewegen", null, Toggle(o.HeroMotion, v => o.HeroMotion = v))));
        page.Children.Add(Section("Ton"));
        page.Children.Add(Card(
            Row("Ton der Hintergrundvideos", "Eigene Musik für die Startmodi geht vor, dann bleibt das Video stumm.",
                Toggle(o.Sound, v => { o.Sound = v; App.Current.UpdateModesSound(); })),
            Row("Lautstärke", null, SliderBox(0, 1, o.Volume, v => $"{v * 100:0} %", v => { o.Volume = v; App.Current.UpdateModesSound(); }))));
        page.Children.Add(Section("Musik"));
        page.Children.Add(MusicCard(Config.Current.Music.Modes, "Läuft, solange du einen Startmodus auswählst."));
        page.Children.Add(Section("Modus bearbeiten · beim Start vorausgewählt"));
        var tabs = new WrapPanel();
        foreach (var item in o.Modes)
        {
            var tab = Btn(item.Name, () => { o.Selected = o.Modes.IndexOf(item); Update(); }, mode == item);
            tab.MaxWidth = 210;
            tab.Margin = new Thickness(0,0,6,6);
            tabs.Children.Add(tab);
        }
        tabs.Children.Add(Btn("+ Modus", () =>
        {
            o.Modes.Add(new() { Name = $"Modus {o.Modes.Count + 1}" });
            o.Selected = o.Modes.Count - 1;
            Update();
        }));
        page.Children.Add(tabs);
        var nameBox = Input(mode.Name, v => mode.Name = v);
        nameBox.TextChanged += (_,_) => ((Button)tabs.Children[o.Selected]).Content = mode.Name;
        var remove = Btn("Modus entfernen", () =>
        {
            if (MessageBox.Show(this, $"„{mode.Name}“ mit allen Starteinträgen entfernen?", "Startmodi",
                MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
            o.Modes.Remove(mode);
            o.Normalize();
            Update();
        });
        remove.IsEnabled = o.Modes.Count > 1;
        page.Children.Add(Card(
            Row("Name", null, nameBox),
            MediaRow("Eigener Hintergrund", mode.Image, "Bild, GIF oder Video für Hintergrund und Karte", v => mode.Image = v),
            MediaRow("Eigene Karte", mode.CardImage, "Optional · sonst wie der Hintergrund", v => mode.CardImage = v),
            Row("Mitgeliefertes Motiv", "Solange kein eigener Hintergrund gewählt ist", Segmented([("0","Stadt"),("1","Arcade"),("2","Berge"),("3","Einfarbig")],
                string.IsNullOrEmpty(mode.Image) ? mode.Artwork.ToString() : "", k => { mode.Artwork = int.Parse(k); mode.Image = ""; }, "startmodes")),
            Row("Hintergrundfarbe", null, Pick(mode.Color, v => mode.Color = v)),
            Row("Akzentfarbe", null, Pick(mode.Accent, v => mode.Accent = v)),
            Row("Modus verwalten", null, remove)));
        page.Children.Add(Section("Startliste"));
        page.Children.Add(Card(Row("Programme und Skripte", "Nur vertrauenswürdige Dateien hinzufügen. Parameter sind sichtbar und werden lokal gespeichert.",
            Buttons(Btn("Dateien …", () =>
            {
                var dlg = new OpenFileDialog { Multiselect = true, DereferenceLinks = false, Filter = "Alle Dateien|*.*" };
                if (dlg.ShowDialog(this) != true) return;
                foreach (var path in dlg.FileNames)
                    mode.Targets.Add(new() { Name = Path.GetFileNameWithoutExtension(path), Target = path });
                Update();
            }), Btn("+ Pfad / URL", () => AddTarget("", ""))))));
        foreach (var entry in mode.Targets)
        {
            page.Children.Add(Card(
                Row("Anzeigename", null, Input(entry.Name, v => entry.Name = v)),
                Row("Pfad oder URL", null, Input(entry.Target, v => entry.Target = v)),
                Row("Argumente", "Optional · keine Passwörter eintragen", Input(entry.Arguments, v => entry.Arguments = v)),
                Row("Starteintrag", null, Btn("Entfernen", () => { mode.Targets.Remove(entry); Update(); }))));
        }
        page.Children.Add(Section("Installierte Apps"));
        page.Children.Add(AppPicker("App anklicken, um sie der Startliste hinzuzufügen.", AddTarget));
        return page;
    }
}
