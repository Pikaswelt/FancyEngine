using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace FancyEngine;

public partial class StartModeWindow
{
    bool inspecting;

    void TogglePreview()
    {
        inspecting = !inspecting;
        Tools.Visibility = inspecting ? Visibility.Collapsed : Visibility.Visible;
        Stage.Margin = new Thickness(inspecting ? 0 : 18);
        Background = inspecting ? Surface.Background : Paint("#060914","#060914");
        Outline.Visibility = Visibility.Collapsed;
        if (!inspecting && Current is Part p) Choose(p);
        if (inspecting) PlayEntrance();
        else SelectMode(index); // Dauerbewegungen anhalten
        Surface.Focusable = true;
        Surface.Focus();
    }

    void Remember()
    {
        undo.Push(draft.Copy());
        redo.Clear();
    }

    void Restore(Stack<Design> from,Stack<Design> to)
    {
        if (from.Count == 0) return;
        to.Push(draft.Copy());
        draft = from.Pop();
        BuildGlobalMotion();
        SelectMode(index);
    }

    void Add(ModeLayer layer)
    {
        Remember();
        selected = "extra-" + Guid.NewGuid().ToString("N");
        draft.Layout[selected] = layer;
        SelectMode(index);
    }

    void BeginMove(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        var hit = e.OriginalSource as DependencyObject;
        {
            if (PartAt(hit) is Part p)
            {
                if (inspecting)
                {
                    if (p.Element is Button button && button != Go && button != Settings && button != Sound)
                        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    return;
                }
                Choose(p);
                Surface.Focusable = true;
                Surface.Focus();
                if (e.ClickCount == 2 && HasMedia(p)) { PickMedia(p); return; }
                drag = e.GetPosition(Surface);
                startX = Canvas.GetLeft(p.Element) - p.X;
                startY = Canvas.GetTop(p.Element) - p.Y;
                moved = false;
                Surface.CaptureMouse();
                return;
            }
        }
    }

    void MovePart(object sender, MouseEventArgs e)
    {
        if (drag == null || e.LeftButton != MouseButtonState.Pressed || Current is not Part part) return;
        var delta = e.GetPosition(Surface) - drag.Value;
        if (!moved && delta.Length < 3) return;
        if (!moved) { Remember(); moved = true; }
        var state = State(part);
        state.X = Math.Round(startX + delta.X);
        state.Y = Math.Round(startY + delta.Y);
        ApplyPart(part);
    }

    void EditorKey(KeyEventArgs e)
    {
        if (Keyboard.FocusedElement is TextBox or ComboBox || Current is not Part p) return;
        var state = State(p);
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control) && e.Key is Key.Z or Key.Y)
        {
            if (e.Key == Key.Z) Restore(undo,redo); else Restore(redo,undo);
        }
        else if (e.Key == Key.Delete) ToggleLayer(p);
        else if (e.Key is Key.Left or Key.Right or Key.Up or Key.Down)
        {
            Remember();
            int step = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? 10 : 1;
            state.X += e.Key == Key.Right ? step : e.Key == Key.Left ? -step : 0;
            state.Y += e.Key == Key.Down ? step : e.Key == Key.Up ? -step : 0;
            ApplyPart(p);
        }
        else return;
        e.Handled = true;
    }

    void ToggleLayer(Part p)
    {
        Remember();
        State(p).Hidden = !State(p).Hidden;
        SelectMode(index);
    }

    static Button ActionButton(Panel panel,string title,Action click)
    {
        var b = new Button { Content = title, FontSize = 13, Margin = new Thickness(0,0,5,6),
            Padding = new Thickness(10,8,10,8), Background = Paint("#253650","#253650") };
        b.Click += (_,_) => click();
        panel.Children.Add(b);
        return b;
    }

    /// <param name="refresh">false: Objekt nicht neu zeichnen, damit eine gerade gestartete Animation weiterläuft</param>
    void Choose(Part p, bool refresh = true)
    {
        selected = p.Key;
        rebuilding = true;
        Layers.SelectedIndex = parts.IndexOf(p);
        Layers.ScrollIntoView(Layers.SelectedItem);
        rebuilding = false;
        Properties.Children.Clear();
        var state = State(p);
        if (refresh) ApplyPart(p);
        var actions = new WrapPanel();
        Properties.Children.Add(actions);
        ActionButton(actions,state.Hidden ? "+ Wieder einfügen" : "Entfernen",() => ToggleLayer(p));
        ActionButton(actions,"Zurücksetzen",() =>
        {
            Remember();
            bool extra = p.Key.StartsWith("extra-");
            draft.Layout[p.Key] = extra ? new() { Picture = state.Picture, Text = state.Text } : new();
            SelectMode(index);
        });
        if (state.Hidden) return;
        if (HasMedia(p)) MediaSection(p);
        if (p.Original != null && state.Picture == null)
        {
            var input = new TextBox { Text = state.Text ?? p.Original, MaxLength = 180, Margin = new Thickness(0,4,0,7) };
            bool begun = false;
            input.TextChanged += (_,_) =>
            {
                if (!begun) { Remember(); begun = true; }
                state.Text = input.Text;
                ApplyPart(p);
            };
            Properties.Children.Add(input);
        }
        var format = new WrapPanel();
        Properties.Children.Add(format);
        if (p.Original != null || p.Element == Logo)
            ActionButton(format,"Farbe",() =>
            {
                using var dialog = new System.Windows.Forms.ColorDialog { FullOpen = true };
                Topmost = false;
                try
                {
                    if (dialog.ShowDialog() != System.Windows.Forms.DialogResult.OK) return;
                    Remember();
                    state.Color = $"#{dialog.Color.R:X2}{dialog.Color.G:X2}{dialog.Color.B:X2}";
                    ApplyPart(p);
                }
                finally { Topmost = true; }
            });
        if (p.Element != Hero)
        {
            ActionButton(format,"Nach vorn",() => { Remember(); state.Z = draft.Layout.Values.Max(x => x.Z)+1; ApplyPart(p); });
            ActionButton(format,"Zurück",() => { Remember(); state.Z = 0; ApplyPart(p); });
        }
        if (p.Key is "apps-1" or "apps1" or "modes-1" or "modes1")
            ActionButton(format,"Blättern",() => ((Button)p.Element).RaiseEvent(new RoutedEventArgs(Button.ClickEvent)));
        void Range(string title,double value,double min,double max,Action<double> set)
        {
            var label = new TextBlock { Text = $"{title}   {value:P0}", Margin = new Thickness(0,6,0,5) };
            var slider = new Slider { Minimum = min, Maximum = max, Value = value, TickFrequency = .05, IsSnapToTickEnabled = true };
            bool begun = false;
            slider.ValueChanged += (_,_) =>
            {
                if (!begun) { Remember(); begun = true; }
                label.Text = $"{title}   {slider.Value:P0}";
                set(slider.Value);
                ApplyPart(p);
            };
            slider.PreviewMouseLeftButtonUp += (_,_) => begun = false;
            Properties.Children.Add(label);
            Properties.Children.Add(slider);
        }
        Range("Größe",state.Scale,.2,3,v => state.Scale = v);
        Range("Deckkraft",state.Opacity,.05,1,v => state.Opacity = v);
        if (p.Element != Hero) MotionSection(p);
    }
}
