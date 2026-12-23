using System;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace FancyEngine;

public partial class SettingsWindow
{
    const string MusicFilter = "Musik|*.mp3;*.wav;*.m4a;*.aac;*.flac;*.wma|Alle Dateien|*.*";

    /// <summary>Musik für einen Bereich: Datei oder Spotify-Link, Lautstärke, Wiederholen und Hörprobe.</summary>
    Border MusicCard(MusicSlot slot, string description, params UIElement[] extra)
    {
        var on = Toggle(slot.Enabled, v => slot.Enabled = v);
        var status = new TextBlock { Foreground = Subtle, FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) };
        var volume = SliderBox(0, 1, slot.Volume, v => $"{v * 100:0} %", v => slot.Volume = v);
        Button test = null!;

        bool Usable() => SpotifyLink.Parse(slot.Source) != null || File.Exists(slot.Source.Trim());

        void Refresh()
        {
            var link = SpotifyLink.Parse(slot.Source);
            bool testing = MusicEngine.Testing == slot;
            volume.IsEnabled = link == null;
            volume.Opacity = link == null ? 1 : 0.4;
            volume.ToolTip = link == null ? null : "Bei Spotify stellst du die Lautstärke in Spotify selbst ein.";
            test.Content = testing ? "Stopp" : "Testen";
            test.IsEnabled = testing || Usable();
            test.Opacity = test.IsEnabled ? 1 : 0.4;
            string info =
                link != null ? $"Spotify-{link.Name}. Dafür muss die Spotify-App installiert und angemeldet sein, einen Schlüssel braucht es nicht. " +
                               "Ohne Premium kann Spotify Werbung spielen oder andere Titel wählen. Die Lautstärke stellst du in Spotify ein, und der Start dauert ein paar Sekunden."
                : SpotifyLink.LooksLike(slot.Source) ? "Diesen Spotify-Link kann FancyEngine nicht abspielen. Es gehen Links zu Titeln, Alben und Playlists (in Spotify: Teilen → Link kopieren)."
                : slot.Source.Trim().Length == 0 ? "Noch nichts ausgewählt. Wähle eine Musikdatei oder füge einen Spotify-Link ein (Titel, Album oder Playlist)."
                : File.Exists(slot.Source.Trim()) ? $"Datei: {Path.GetFileName(slot.Source.Trim())}"
                : "Diese Datei gibt es nicht.";
            status.Text = testing && MusicEngine.Status.Length > 0 ? $"Hörprobe: {MusicEngine.Status}" : info;
        }

        var source = Input(slot.Source, v =>
        {
            bool before = Usable();
            slot.Source = v.Trim().Trim('"');
            MusicEngine.SourceChanged();
            if (MusicEngine.Testing == slot) MusicEngine.StopTest();
            if (!before && Usable()) on.IsChecked = true; // wer etwas auswählt, will es auch hören
            Refresh();
        }, 340);
        source.ToolTip = "Pfad zu einer Musikdatei oder Spotify-Link";
        test = Btn("Testen", () => { MusicEngine.ToggleTest(slot); Refresh(); }, accent: true);
        var pick = Btn("Datei …", () =>
        {
            var d = new OpenFileDialog { Filter = MusicFilter };
            if (d.ShowDialog(this) == true) source.Text = d.FileName;
        });

        var rows = new UIElement[4 + extra.Length];
        rows[0] = Row("Musik abspielen", description, on, "\uE8D6");
        var line = Buttons(source, pick, test);
        line.Margin = new Thickness(0, 8, 0, 0);
        rows[1] = Row("Musikdatei oder Spotify-Link", null, null, "\uE8E5", new StackPanel { Children = { line, status } });
        rows[2] = Row("Lautstärke der Musik", null, volume, "\uE767");
        rows[3] = Row("Wiederholen", "Am Ende wieder von vorn beginnen", Toggle(slot.Loop, v => slot.Loop = v), "\uE8EE");
        extra.CopyTo(rows, 4);
        var card = Card(rows);

        Refresh();
        MusicEngine.StatusChanged += Refresh;
        card.Unloaded += (_, _) =>
        {
            MusicEngine.StatusChanged -= Refresh;
            if (MusicEngine.Testing == slot) MusicEngine.StopTest();
        };
        return card;
    }

    /// <summary>Gilt für alle Bereiche, steht beim Hintergrund.</summary>
    FrameworkElement OtherAudioRow()
    {
        var music = Config.Current.Music;
        return Row("Wenn andere Apps Ton abspielen", "Gilt für die Musik in allen Bereichen, auf dem Desktop auch bei Spielen im Vollbild. Spotify wird statt „Leiser“ angehalten.",
            Segmented([("pause", "Anhalten"), ("duck", "Leiser"), ("ignore", "Weiterspielen")], music.OtherAudio, v => music.OtherAudio = v, "wallpaper"), "\uE995");
    }
}
