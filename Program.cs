using System;
using System.Linq;
using System.Threading;
using System.Windows;

namespace FancyEngine;

/// <summary>
/// Einstiegspunkt. Läuft FancyEngine schon, wird der Aufruf hier beantwortet – noch bevor WPF
/// überhaupt hochfährt. Ein Klick auf die Verknüpfung reagiert dadurch sofort.
/// </summary>
public static class Program
{
    // Der Mutex muss den ganzen Prozess über leben.
    static Mutex? _instance;

    [STAThread]
    public static void Main(string[] args)
    {
        // "--uninstall" muss auch dann laufen, wenn die App gerade läuft (beendet sie selbst).
        if (!args.Contains("--uninstall"))
        {
            _instance = new Mutex(true, @"Local\FancyEngine.SingleInstance", out bool owns);
            if (!owns)
            {
                // Läuft schon: nur melden, was gewünscht ist, und sofort beenden.
                try
                {
                    var name = args.Contains("--intro") ? @"Local\FancyEngine.Intro" : @"Local\FancyEngine.OpenSettings";
                    using var signal = new EventWaitHandle(false, EventResetMode.AutoReset, name);
                    signal.Set();
                }
                catch { }
                return;
            }
        }

        var app = new App();
        app.InitializeComponent();
        app.Run();
    }
}
