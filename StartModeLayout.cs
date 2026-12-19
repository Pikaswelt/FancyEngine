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
    Dictionary<string, ModeLayer> draft = new();
    readonly Stack<Dictionary<string, ModeLayer>> undo = new(), redo = new();
    string selected = "greeting";
    bool rebuilding;
    Point? drag;
    double startX, startY;
    bool moved;

    static Dictionary<string, ModeLayer> Copy(Dictionary<string, ModeLayer> layout) =>
        layout.ToDictionary(p => p.Key, p => p.Value.Copy());

    void InitLayout()
    {
        draft = Copy(options.Layout);
        if (!preview) return;
        Tools.Visibility = Visibility.Visible;
        Stage.Margin = new Thickness(18);
        FullPreview.Click += (_,_) => TogglePreview();
        foreach (var m in options.Modes)
        {
            var button = ActionButton(ModePicker, m.Name, () =>
            {
                var next = options.Modes.IndexOf(m);
                cardPage = next / 3;
                SelectMode(next);
            });
            button.MaxWidth = 240;
        }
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
            Topmost = false;
            try
            {
                var dlg = new Microsoft.Win32.OpenFileDialog { Filter = "Bilder|*.jpg;*.jpeg;*.png;*.bmp;*.gif;*.tif;*.tiff" };
                if (dlg.ShowDialog(this) == true && CustomImage(dlg.FileName) != null)
                    Add(new() { Picture = dlg.FileName });
            }
            finally { Topmost = true; }
        };
        Commit.Click += (_,_) =>
        {
            var previous = options.Layout;
            options.Layout = Copy(draft);
            try { Config.Save(); Close(); }
            catch (Exception ex)
            {
                options.Layout = previous;
                Config.Log(ex);
                MessageBox.Show(this,"Layout konnte nicht gespeichert werden.");
            }
        };
        CancelEdit.Click += (_,_) => Close();
        ActionButton(History,"Rückgängig", () => Restore(undo,redo));
        ActionButton(History,"Wiederholen", () => Restore(redo,undo));
        ActionButton(History,"Standardlayout", () => { Remember(); draft.Clear(); SelectMode(index); });
    }

    void ClearLayers()
    {
        foreach (var el in generated) Surface.Children.Remove(el);
        generated.Clear();
        foreach (var p in parts)
        {
            if (p.Element is TextBlock t) { t.Text = p.Original; t.Foreground = p.Ink; }
            if (p.Element is ContentControl b && p.Original != null) { b.Content = p.Original; b.Foreground = p.Ink; }
        }
        parts.Clear();
    }

    void PlaceBase()
    {
        Place("background","Hintergrundbild",Hero,0,0);
        Place("logo","Logo",Logo,44,28);
        Place("brand","Markenname",Brand,119,27);
        Place("settings","Einstellungen",Settings,1328,28);
        Place("greeting","Begrüßung",Greeting,56,138);
        Place("subtitle","Untertitel",Subtitle,56,236);
        Place("heading","Überschrift der Apps",Heading,58,324);
        Place("enabled","Beim App-Start anzeigen",EnabledAtStart,44,817);
        Place("skip","Überspringen",Skip,1050,804);
        Place("go","Starten",Go,1281,804);
    }

    void Pager(string key,int count,int size,int page,double y,Action<int> change)
    {
        if (count <= size) return;
        int pages = (count + size - 1) / size;
        foreach (int step in new[]{-1,1})
        {
            var b = new Button { Content = step < 0 ? "‹" : "›", FontSize = 31, Width = 36, Height = 50,
                Background = Paint("#CC142337","#142337") };
            b.Click += (_,_) => change((page+step+pages)%pages);
            Place(key+step,(key == "apps" ? "Apps" : "Modi") + (step < 0 ? " zurück" : " weiter"), b,
                step < 0 ? 5 : key == "apps" ? 918 : 1559,y);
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
        foreach (var pair in draft.Where(p => p.Key.StartsWith("extra-")).ToArray())
        {
            var layer = pair.Value;
            if (layer.Picture != null)
            {
                var src = CustomImage(layer.Picture);
                Place(pair.Key,"Bild · " + System.IO.Path.GetFileName(layer.Picture),
                    src == null ? new TextBlock { Text = "Bild fehlt", FontSize = 24 } :
                    new Image { Source = src, Width = 300, Height = 180, Stretch = Stretch.Uniform },650,340);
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

    static ImageSource? CustomImage(string path)
    {
        try
        {
            if (!System.IO.File.Exists(path)) return null;
            return IconLoader.Thumbnail(path,1200);
        }
        catch { return null; }
    }

    Part? Current => parts.FirstOrDefault(p => p.Key == selected);

    ModeLayer State(Part part)
    {
        if (!draft.TryGetValue(part.Key,out var value))
            draft[part.Key] = value = new();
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
        el.RenderTransform = new ScaleTransform(scale,scale);
        el.Measure(new Size(double.PositiveInfinity,double.PositiveInfinity));
        var width = el.DesiredSize.Width*scale;
        var height = el.DesiredSize.Height*scale;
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
