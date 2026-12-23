using System;

namespace FancyEngine;

/// <summary>Fortschritt beim Aufbau des Desktops, zählt echte Startschritte. Voll ist er erst, wenn wirklich alles steht.</summary>
public sealed class LoadProgress(int total)
{
    readonly int _total = Math.Max(1, total);
    int _done;
    bool _complete;

    public double Value => _complete ? 1 : Math.Min(0.95, (double)_done / _total);
    public void Step() => _done++;
    public void Complete() => _complete = true;

    /// <summary>Lässt die Anzeige weich zum echten Wert gleiten, nie rückwärts.</summary>
    public static double Glide(double shown, double target, double seconds) =>
        target <= shown ? shown : shown + (target - shown) * (1 - Math.Exp(-7 * Math.Max(0, seconds)));
}
