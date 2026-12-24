using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace FancyEngine;

/// <summary>Editor: Bilder und Videos austauschen, Animationen wählen.</summary>
public partial class StartModeWindow
{
    static bool HasMedia(Part p) => p.Key is "background" or "logo" || p.Key.StartsWith("card-") || p.Key.StartsWith("app-") ||
        p.Key.StartsWith("extra-") && p.Name != "Eigener Text";

    Part? PartAt(DependencyObject? hit)
    {
        while (hit != null && hit != Surface)
        {
            if (parts.FirstOrDefault(p => p.Element == hit) is Part part) return part;
            hit = VisualTreeHelper.GetParent(hit);
        }
        return null;
    }

    /// <summary>Zu welchem Modus Hintergrund oder Karte gehören.</summary>
    string ModeOf(Part p) => p.Key == "background" ? options.Modes[index].LayerId : p.Key["card-".Length..];

    string? MediaOf(Part p) => p.Key == "background" ? draft.Art[ModeOf(p)].Image
        : p.Key.StartsWith("card-") ? draft.Art[ModeOf(p)].Card
        : State(p).Picture;

    void SetMedia(Part p, string? file)
    {
        Remember();
        Notice(null);
        if (p.Key == "background") draft.Art[ModeOf(p)] = draft.Art[ModeOf(p)] with { Image = file ?? "" };
        else if (p.Key.StartsWith("card-")) draft.Art[ModeOf(p)] = draft.Art[ModeOf(p)] with { Card = file ?? "" };
        else State(p).Picture = file;
        SelectMode(index);
    }

    void PickMedia(Part p)
    {
        if (AskForMedia(MediaOf(p)) is string file) SetMedia(p, file);
    }

    string? AskForMedia(string? current = null)
    {
        Topmost = false;
        try
        {
            var dlg = new Microsoft.Win32.OpenFileDialog { Title = "Bild oder Video wählen", Filter = ModeMedia.DialogFilter };
            if (File.Exists(current)) dlg.InitialDirectory = Path.GetDirectoryName(Path.GetFullPath(current));
            return dlg.ShowDialog(this) == true && ModeMedia.Usable(dlg.FileName) ? dlg.FileName : null;
        }
        finally { Topmost = true; }
    }

    static string? DroppedFile(DragEventArgs e) =>
        (e.Data.GetData(DataFormats.FileDrop) as string[])?.FirstOrDefault(ModeMedia.Usable);

    void Notice(string? text)
    {
        Note.Text = text ?? "";
        Note.Visibility = text == null ? Visibility.Collapsed : Visibility.Visible;
    }

    static TextBlock Caption(string text) => new() { Text = text, FontSize = 16, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0,10,0,7) };

    void MediaSection(Part p)
    {
        var file = MediaOf(p);
        bool own = !string.IsNullOrEmpty(file), extra = p.Key.StartsWith("extra-");
        Properties.Children.Add(Caption("Bild oder Video"));
        Properties.Children.Add(new TextBlock
        {
            Text = own ? (File.Exists(file) ? Path.GetFileName(file) : "Datei fehlt – Standard aktiv: " + Path.GetFileName(file)) :
                p.Key.StartsWith("card-") ? "Wie der Hintergrund des Modus" : "Standard",
            Foreground = Paint("#ADC1DD","#FFFFFF"), TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = own ? file : null, Margin = new Thickness(0,0,0,7)
        });
        var buttons = new WrapPanel();
        Properties.Children.Add(buttons);
        var pick = ActionButton(buttons, own ? "Austauschen …" : "Auswählen …", () => PickMedia(p));
        pick.Background = Paint("#136276","#253650");
        if (own && !extra) ActionButton(buttons, "Standard", () => SetMedia(p, null));
        if (own && p.Key == "background" && options.Modes.Count > 1)
            ActionButton(buttons, "Für alle Modi", () =>
            {
                Remember();
                foreach (var id in draft.Art.Keys.ToArray()) draft.Art[id] = draft.Art[id] with { Image = file! };
                SelectMode(index);
            });
        if (p.Key == "background" && !own)
        {
            var strips = new WrapPanel();
            Properties.Children.Add(strips);
            string[] names = ["Stadt","Arcade","Berge","Einfarbig"];
            for (int i = 0; i < names.Length; i++)
            {
                int artwork = i;
                var b = ActionButton(strips, names[i], () =>
                {
                    Remember();
                    draft.Art[ModeOf(p)] = draft.Art[ModeOf(p)] with { Artwork = artwork };
                    SelectMode(index);
                });
                if (draft.Art[ModeOf(p)].Artwork == i) b.Background = Paint("#136276","#253650");
            }
        }
        gallery ??= BuildGallery();
        if (gallery.Children.Count == 0) return;
        Properties.Children.Add(new TextBlock { Text = "Aus deinen Hintergründen", Foreground = Paint("#ADC1DD","#FFFFFF"), Margin = new Thickness(0,4,0,6) });
        Properties.Children.Add(gallery);
    }

    WrapPanel? gallery;

    /// <summary>Vorhandene Wallpaper zum Anklicken. Die Vorschaubilder kommen nach und nach, damit der Editor sofort da ist.</summary>
    WrapPanel BuildGallery()
    {
        var panel = new WrapPanel();
        foreach (var file in GalleryFiles())
        {
            var frame = new Border { Width = 92, Height = 54, CornerRadius = new CornerRadius(8), Background = Paint("#0A1120","#0A1120") };
            var cell = new Grid();
            cell.Children.Add(frame);
            if (ModeMedia.Moves(file))
                cell.Children.Add(new TextBlock { Text = "\uE768", FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 15,
                    HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center });
            var b = new Button { Content = cell, Margin = new Thickness(0,0,5,5), ToolTip = Path.GetFileName(file) };
            b.Click += (_,_) => { if (Current is Part p && HasMedia(p)) SetMedia(p, file); };
            panel.Children.Add(b);
            Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
            {
                if (IsLoaded && IconLoader.Thumbnail(file, 200) is ImageSource image)
                    frame.Background = new ImageBrush(image) { Stretch = Stretch.UniformToFill };
            });
        }
        return panel;
    }

    static IEnumerable<string> GalleryFiles()
    {
        static IEnumerable<string> In(string dir)
        {
            try { return Directory.Exists(dir) ? new DirectoryInfo(dir).GetFiles().OrderByDescending(f => f.LastWriteTimeUtc).Select(f => f.FullName).ToArray() : []; }
            catch { return []; }
        }
        return new[] { Config.Current.WallpaperFile ?? "" }
            .Concat(In(Config.WallpaperDir))
            .Concat(In(Path.Combine(AppContext.BaseDirectory, "StarterWallpapers")))
            .Where(ModeMedia.Usable)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(12);
    }

    void MotionSection(Part p)
    {
        Properties.Children.Add(Caption("Animation"));
        var row = new WrapPanel();
        Properties.Children.Add(row);
        var own = State(p).Animation;
        void Option(string? key, string label)
        {
            var b = ActionButton(row, label, () =>
            {
                Remember();
                State(p).Animation = key;
                ApplyPart(p);
                Enter(p, 0);
                Loop(p, once: true);
                Choose(p, refresh: false);
            });
            if (own == key) b.Background = Paint("#136276","#253650");
        }
        Option(null, "Wie alle");
        foreach (var key in ModeMotion.All) Option(key, ModeMotion.Label(key));
    }

    void BuildGlobalMotion()
    {
        GlobalMotion.Children.Clear();
        GlobalMotion.Children.Add(Caption("Animation für alle"));
        var row = new WrapPanel();
        GlobalMotion.Children.Add(row);
        foreach (var key in ModeMotion.All.Where(k => !ModeMotion.IsLoop(k)))
        {
            var b = ActionButton(row, ModeMotion.Label(key), () =>
            {
                Remember();
                draft = draft with { Entrance = key };
                BuildGlobalMotion();
                PlayEntrance();
            });
            if (draft.Entrance == key) b.Background = Paint("#136276","#253650");
        }
        var drift = new CheckBox { Content = "Hintergrund langsam bewegen", IsChecked = draft.HeroMotion, Foreground = Brushes.White, Margin = new Thickness(0,4,0,8) };
        drift.Click += (_,_) =>
        {
            Remember();
            draft = draft with { HeroMotion = drift.IsChecked == true };
            SelectMode(index);
        };
        GlobalMotion.Children.Add(drift);
        ActionButton(GlobalMotion, "▶  Animationen abspielen", PlayEntrance);
        if (!Motion) GlobalMotion.Children.Add(new TextBlock { Text = "Das aktive Profil reduziert Bewegungen – Animationen sind gerade aus.", Foreground = Paint("#FFD27A","#FFFFFF"), TextWrapping = TextWrapping.Wrap });
    }
}
