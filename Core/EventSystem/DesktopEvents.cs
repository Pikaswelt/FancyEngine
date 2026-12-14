using System;
using System.Windows.Threading;
using Microsoft.Win32;

namespace FancyEngine;

internal static class DesktopEvents
{
    static readonly DispatcherTimer settle = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(250) };
    static readonly DispatcherTimer clock = new(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(15) };
    static bool started;
    internal static void Listen(bool enabled)
    {
        if (enabled == started) return;
        started = enabled;
        if (enabled)
        {
            DesktopLayer.WindowsChanged += Queue;
            SystemEvents.PowerModeChanged += Power;
            settle.Tick += Tick;
            clock.Tick += Tick;
            clock.Start();
        }
        else
        {
            DesktopLayer.WindowsChanged -= Queue;
            SystemEvents.PowerModeChanged -= Power;
            settle.Stop();
            clock.Stop();
            settle.Tick -= Tick;
            clock.Tick -= Tick;
        }
    }
    static void Power(object? sender, PowerModeChangedEventArgs e) => settle.Dispatcher.BeginInvoke(Queue);
    static void Queue()
    {
        if (started && !settle.IsEnabled) settle.Start();
    }
    static void Tick(object? sender, EventArgs e)
    {
        settle.Stop();
        if (started && !App.Exiting) ProfileManager.Evaluate();
    }
}
