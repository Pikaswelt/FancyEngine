using System;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;

namespace FancyEngine;

/// <summary>Eine transparente WPF-Oberfläche behält beim Verstecken das letzte
/// Bild. Deshalb den leeren Frame noch im sichtbaren Fenster übergeben, statt
/// beim nächsten Öffnen auf einen verdeckten Renderdurchlauf zu warten.</summary>
internal sealed class PopupPresentation
{
    readonly Window window;
    readonly DispatcherTimer timeout = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(100) };
    TimeSpan? firstFrame;
    public bool IsOpen { get; private set; }

    public PopupPresentation(Window window)
    {
        this.window = window;
        timeout.Tick += FinishHide;
        window.Closed += (_, _) => { IsOpen = false; CancelHide(); };
    }

    public void Show()
    {
        CancelHide();
        IsOpen = true;
        try
        {
            window.Show();
            if (Native.GetForegroundWindow() != Native.Handle(window)) Native.ForceForeground(window);
        }
        catch { IsOpen = window.IsVisible; throw; }
    }

    public void HideAfterClear()
    {
        if (!IsOpen) return;
        IsOpen = false;
        firstFrame = null;
        AnimationEngine.Frame += OnRender;
        timeout.Start();
        window.InvalidateVisual();
    }

    void OnRender(object? sender, EventArgs e)
    {
        if (e is not RenderingEventArgs frame) return;
        firstFrame ??= frame.RenderingTime;
        if (firstFrame != frame.RenderingTime) FinishHide(sender, e);
    }

    void FinishHide(object? sender, EventArgs e)
    {
        CancelHide();
        if (!IsOpen && window.IsVisible) window.Hide();
    }

    void CancelHide()
    {
        AnimationEngine.Frame -= OnRender;
        timeout.Stop();
    }
}
