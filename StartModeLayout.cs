using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace FancyEngine;

public partial class StartModeWindow
{
    sealed record Part(string Key, string Name, FrameworkElement Element, double X, double Y, string? Original, Brush? Ink);
    readonly List<Part> parts = new();
    readonly List<FrameworkElement> generated = new();
    readonly List<ModeMedia> media = new(), hoverMedia = new();
    Design draft = null!;
    readonly Stack<Design> undo = new(), redo = new();
    string selected = "greeting";
    bool rebuilding;
    Point? drag;
    double startX, startY;
    bool moved;

    /// <summary>Motive eines Modus: Hintergrund, Karte und mitgeliefertes Ersatzmotiv.</summary>
    sealed record ModeArt(string Image, string Card, int Artwork);

    /// <summary>Alles, was der Editor ändern kann – Entwurf bis zum Speichern und Stand für Rückgängig.</summary>
    sealed record Design(Dictionary<string, ModeLayer> Layout, Dictionary<string, ModeArt> Art, string Entrance, bool HeroMotion)
    {
        public static Design From(StartModeOptions o) =>
            new(CopyLayers(o.Layout), o.Modes.ToDictionary(m => m.LayerId, m => new ModeArt(m.Image, m.CardImage, m.Artwork)), o.Entrance, o.HeroMotion);

        public Design Copy() => this with { Layout = CopyLayers(Layout), Art = new(Art) };

        public void ApplyTo(StartModeOptions o)
        {
            o.Layout = CopyLayers(Layout.Where(p => !p.Value.IsDefault));
            foreach (var m in o.Modes)
                if (Art.TryGetValue(m.LayerId, out var art)) (m.Image, m.CardImage, m.Artwork) = (art.Image, art.Card, art.Artwork);
            (o.Entrance, o.HeroMotion) = (Entrance, HeroMotion);
        }

        static Dictionary<string, ModeLayer> CopyLayers(IEnumerable<KeyValuePair<string, ModeLayer>> layers) =>
            layers.ToDictionary(p => p.Key, p => p.Value.Copy());
    }

    void InitLayout()
    {
        draft = Design.From(options);
        if (!preview) return;
        Tools.Visibility = Visibility.Visible;
        Stage.Margin = new Thickness(18);
        FullPreview.Click += (_,_) => TogglePreview();
        foreach (var m in options.Modes)
        {
            var button = ActionButton(ModePicker, m.Name, () =>
            {
                var next = options.Modes.IndexOf(m);
                cardPage = next / ModeGrid.Cards;
                SelectMode(next);
            });
            button.MaxWidth = 240;
        }
        // Die Liste scrollt für sich – die Seitenleiste soll dabei bei Bild und Animation stehen bleiben
        Layers.RequestBringIntoView += (_,e) => e.Handled = true;
        Layers.SelectionChanged += (_,_) =>
        {
            if (!rebuilding && Layers.SelectedIndex >= 0) Choose(parts[Layers.SelectedIndex]);
        };
        Surface.PreviewMouseLeftButtonDown += BeginMove;
        Surface.PreviewMouseMove += MovePart;
        Surface.PreviewMouseLeftButtonUp += (_,e) =>
        {
            e.Handled = true;
            drag = null;
            Surface.ReleaseMouseCapture();
        };
        Surface.LostMouseCapture += (_,_) => drag = null;
        Surface.PreviewMouseWheel += (_,e) =>
        {
            e.Handled = true;
            if (inspecting || Current is not Part part) return;
            Remember();
            State(part).Scale = Math.Clamp(State(part).Scale + Math.Sign(e.Delta)*.05,.2,3);
            Choose(part);
        };
        InsertText.Click += (_,_) => Add(new() { Text = "Eigener Text", Color = "#FFFFFF" });
        AddPicture.Click += (_,_) =>
        {
            if (AskForMedia() is string file) Add(new() { Picture = file });
        };
        Surface.AllowDrop = true;
        Surface.DragOver += (_,e) =>
        {
            e.Effects = DroppedFile(e) == null ? DragDropEffects.None : DragDropEffects.Copy;
            e.Handled = true;
        };
        Surface.Drop += (_,e) =>
        {
            e.Handled = true;
            if (DroppedFile(e) is not string file) return;
            if (PartAt(e.OriginalSource as DependencyObject) is Part target && HasMedia(target)) { selected = target.Key; SetMedia(target,file); }
            else Add(new() { Picture = file });
        };
        BuildGlobalMotion();
        Commit.Click += (_,_) =>
        {
            var previous = Design.From(options);
            draft.ApplyTo(options);
            try { Config.Save(); Close(); }
            catch (Exception ex)
            {
                previous.ApplyTo(options);
                Config.Log(ex);
                MessageBox.Show(this,"Der Startbildschirm konnte nicht gespeichert werden.");
            }
        };
        CancelEdit.Click += (_,_) => Close();
        ActionButton(History,"Rückgängig", () => Restore(undo,redo));
        ActionButton(History,"Wiederholen", () => Restore(redo,undo));
        ActionButton(History,"Standardlayout", () => { Remember(); draft.Layout.Clear(); SelectMode(index); });
    }

    void ClearLayers()
    {
        foreach (var el in generated) Surface.Children.Remove(el);
        generated.Clear();
        foreach (var m in media.Concat(hoverMedia)) m.Dispose();
        media.Clear();
        hoverMedia.Clear();
        foreach (var p in parts)
        {
            if (p.Element is TextBlock t) { t.Text = p.Original; t.Foreground = p.Ink; }
            if (p.Element is ContentControl b && p.Original != null) { b.Content = p.Original; b.Foreground = p.Ink; }
        }
        parts.Clear();
    }

    void PlaceBase()
    {
        PlaceAt("background","Hintergrund",Hero);
        var logo = draft.Layout.TryGetValue("logo",out var layer) && ModeMedia.Usable(layer.Picture)
            ? new ModeMedia(layer.Picture,null,240,Stretch.Uniform) { Width = 32, Height = 27 } : null;
        Logo.Visibility = Visibility.Collapsed;
        if (logo != null) media.Add(logo);
        PlaceAt("logo","Logo",logo ?? (FrameworkElement)Logo);
        PlaceAt("brand","Markenname",Brand);
        PlaceAt("settings","Einstellungen",Settings);
        // Ohne Video oder mit eigener Musik gäbe es nichts zu schalten
        Sound.Visibility = Visibility.Collapsed;
        if (heroHasVideo && !MusicEngine.Owns(MusicArea.Modes)) PlaceAt("sound","Ton an / aus",Sound);
        PlaceAt("greeting","Begrüßung",Greeting);
        PlaceAt("subtitle","Untertitel",Subtitle);
        PlaceAt("enabled","Beim App-Start anzeigen",EnabledAtStart);
        PlaceAt("skip","Überspringen",Skip);
        PlaceAt("go","Starten",Go);
    }

    void PlaceAt(string key,string name,FrameworkElement element)
    {
        var (x,y) = ModeGrid.Base[key];
        Place(key,name,element,x,y);
    }

    void Pager(string key,int count,int size,int page,Action<int> change)
    {
        if (count <= size) return;
        int pages = (count + size - 1) / size;
        foreach (int step in new[]{-1,1})
        {
            var b = new Button { Content = step < 0 ? "‹" : "›", FontSize = 20, Width = 28, Height = 40,
                Background = Paint("#CC142337","#142337") };
            b.Click += (_,_) => change((page+step+pages)%pages);
            Place(key+step,(key == "apps" ? "Apps" : "Modi") + (step < 0 ? " zurück" : " weiter"), b,
                step < 0 ? 26 : key == "apps" ? 688 : 1114, key == "apps" ? 674 : 770);
        }
    }

    void Place(string key,string name,FrameworkElement element,double x,double y)
    {
        if (element.Parent == null)
        {
            Surface.Children.Add(element);
            generated.Add(element);
        }
        string? text = element.Tag is TextBlock caption ? caption.Text :
            element is TextBlock t ? t.Text : (element as ContentControl)?.Content as string;
        var ink = element is TextBlock tb ? tb.Foreground : (element as Control)?.Foreground;
        var part = new Part(key,name,element,x,y,text,ink);
        parts.Add(part);
        ApplyPart(part);
    }

    void FinishLayers()
    {
        foreach (var pair in draft.Layout.Where(p => p.Key.StartsWith("extra-")).ToArray())
        {
            var layer = pair.Value;
            if (layer.Picture != null)
            {
                var picture = ModeMedia.Usable(layer.Picture) ? new ModeMedia(layer.Picture,null,1200,Stretch.Uniform) { Width = 300, Height = 180, Background = Brushes.Transparent } : null;
                if (picture != null) media.Add(picture);
                Place(pair.Key,(ModeMedia.Moves(layer.Picture) ? "Video · " : "Bild · ") + System.IO.Path.GetFileName(layer.Picture),
                    picture ?? (FrameworkElement)new TextBlock { Text = "Datei fehlt", FontSize = 24 },650,340);
            }
            else Place(pair.Key,"Eigener Text",new TextBlock { Text = "", FontSize = 36, FontWeight = FontWeights.SemiBold, MaxWidth = 1200, TextWrapping = TextWrapping.Wrap },600,340);
        }
        if (!preview) return;
        if (inspecting) Background = Surface.Background;
        for (int i = 0; i < ModePicker.Children.Count; i++)
            ((Button)ModePicker.Children[i]).Background = Paint(i == index ? "#136276" : "#253650","#253650");
        rebuilding = true;
        Layers.ItemsSource = parts.Select(p => (State(p).Hidden ? "＋  " : "") + p.Name).ToList();
        rebuilding = false;
        Choose(Current ?? parts[0]);
    }

    Part? Current => parts.FirstOrDefault(p => p.Key == selected);

    ModeLayer State(Part part)
    {
        if (!draft.Layout.TryGetValue(part.Key,out var value))
            draft.Layout[part.Key] = value = new();
        return value;
    }

    void ApplyPart(Part p)
    {
        var s = State(p);
        var el = p.Element;
        el.Visibility = s.Hidden ? Visibility.Collapsed : Visibility.Visible;
        el.Opacity = Math.Clamp(s.Opacity,.05,1);
        Panel.SetZIndex(el,el == Hero ? -1 : Math.Clamp(s.Z,0,9000));
        if (el.Tag is TextBlock caption)
        {
            caption.Text = s.Text ?? p.Original;
            caption.Foreground = s.Color == null ? Brushes.White : Paint(s.Color,"#FFFFFF");
        }
        else if (el is TextBlock t)
        {
            t.Text = s.Text ?? p.Original;
            t.Foreground = s.Color == null ? p.Ink : Paint(s.Color,"#FFFFFF");
        }
        else if (el is ContentControl b && p.Original != null)
        {
            b.Content = s.Text ?? p.Original;
            b.Foreground = s.Color == null ? p.Ink : Paint(s.Color,"#FFFFFF");
        }
        if (el == Logo) Logo.Fill = Paint(s.Color ?? "#18EFF5","#18EFF5");
        var scale = Math.Clamp(s.Scale,.2,3);
        el.Measure(new Size(double.PositiveInfinity,double.PositiveInfinity));
        var width = el.DesiredSize.Width*scale;
        var height = el.DesiredSize.Height*scale;
        // Feste Größe · Zoom um die Mitte und Verschiebung gehören den Animationen
        el.RenderTransform = new TransformGroup { Children =
        {
            new ScaleTransform(scale,scale), new ScaleTransform(1,1,width/2,height/2), new TranslateTransform()
        } };
        double x = Math.Clamp(p.X+s.X, Math.Min(0,1600-width),Math.Max(0,1600-width));
        double y = Math.Clamp(p.Y+s.Y, Math.Min(0,900-height),Math.Max(0,900-height));
        Canvas.SetLeft(el,x);
        Canvas.SetTop(el,y);
        if (!preview || inspecting || p.Key != selected) return;
        Outline.Visibility = s.Hidden ? Visibility.Collapsed : Visibility.Visible;
        Outline.Width = width+10;
        Outline.Height = height+10;
        Canvas.SetLeft(Outline,x-5);
        Canvas.SetTop(Outline,y-5);
    }
}
