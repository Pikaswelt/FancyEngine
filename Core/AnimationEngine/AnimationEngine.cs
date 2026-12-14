using System;
using System.Windows.Media;

namespace FancyEngine;

/// <summary>Ein WPF-Renderereignis für alle aktiven Desktop-Animationen. Im Leerlauf abgemeldet.</summary>
internal static class AnimationEngine
{
    static EventHandler? active;
    public static event EventHandler Frame
    {
        add
        {
            if (active == null) CompositionTarget.Rendering += Render;
            active += value;
        }
        remove
        {
            active -= value;
            if (active == null) CompositionTarget.Rendering -= Render;
        }
    }

    static void Render(object? sender, EventArgs e) => active?.Invoke(sender, e);
}
