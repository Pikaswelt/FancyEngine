using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;

namespace FancyEngine;

/// <summary>
/// Einstiegspunkt. Läuft FancyEngine schon, wird der Aufruf hier beantwortet – noch bevor WPF
/// überhaupt hochfährt. Beim Kaltstart bekommt der Prozess sofort hohe Priorität, Multi-Core-JIT
/// und wärmt Boot-Video + Wallpaper parallel im RAM-Cache vor.
/// </summary>
public static class Program
{
    // Der Mutex muss den ganzen Prozess über leben.
    static Mutex? _instance;

    [STAThread]
    public static void Main(string[] args)
    {
        // "--mcp": Headless Stdio-MCP-Bridge für Claude Desktop, Claude Code, Antigravity CLI & Antigravity IDE
        // Läuft komplett ohne WPF-Fenster und ohne Single-Instance-Mutex-Konflikt!
        if (args.Contains("--mcp"))
        {
            Environment.ExitCode = FancyMcpServer.RunStdioBridge();
            return;
        }

        EngineModes.HandleSwitch(args);

        // "--uninstall" muss auch dann laufen, wenn die App gerade läuft (beendet sie selbst).
        if (!args.Contains("--uninstall"))
        {
            _instance = new Mutex(true, @"Local\FancyEngine.SingleInstance", out bool owns);
            if (!owns)
            {
                // Läuft schon: nur melden, was gewünscht ist, und sofort beenden.
                try
                {
                    var name = args.Contains("--intro")
                        ? @"Local\FancyEngine.Intro"
                        : (args.Contains("--taskmgr") ? @"Local\FancyEngine.TaskManager" : @"Local\FancyEngine.OpenSettings");
                    EventWaitHandle? signal = null;
                    for (int attempt = 0; attempt < 20; attempt++)
                    {
                        if (EventWaitHandle.TryOpenExisting(name, out signal))
                            break;
                        Thread.Sleep(50);
                    }
                    if (signal == null)
                        signal = new EventWaitHandle(false, EventResetMode.AutoReset, name);
                    using (signal)
                        signal.Set();
                }
                catch { }
                return;
            }
            // Performance-Modus gewählt: Start an FancyEngine 2 weiterreichen
            if (!EngineModes.Prepare(args, ref _instance)) return;
        }

        if (EngineModes.Solo != SoloTask.None)
        {
            var solo = new App();
            solo.InitializeComponent();
            solo.Run();
            return;
        }

        // Maximale Kaltstart-Geschwindigkeit beim Windows-Start (vor allen anderen Autostart-Apps)
        try { Process.GetCurrentProcess().PriorityClass = ProcessPriorityClass.High; } catch { }
        try
        {
            Directory.CreateDirectory(Config.Dir);
            ProfileOptimization.SetProfileRoot(Config.Dir);
            ProfileOptimization.StartProfile("startup.profile");
        }
        catch { }

        // Konfiguration früh laden & Boot-/Wallpaper-Videos sofort parallel in den OS-RAM-Cache vorlesen
        Config.Load();
        WarmVideoFileCacheAsync();

        var app = new App();
        app.InitializeComponent();
        app.Run();
        try { _instance?.ReleaseMutex(); } catch { }
        _instance?.Dispose();
    }

    static void WarmVideoFileCacheAsync()
    {
        var boot = Config.Current.BootVideoPath;
        var wall = Config.Current.WallpaperFile;
        if (string.IsNullOrWhiteSpace(boot) && string.IsNullOrWhiteSpace(wall)) return;

        Task.Run(() =>
        {
            PrefetchFile(boot, 8 * 1024 * 1024); // erste 8 MB (Header + erste Sekunden) in den RAM-Cache
            if (!string.Equals(wall, boot, StringComparison.OrdinalIgnoreCase))
                PrefetchFile(wall, 6 * 1024 * 1024);
        });
    }

    static void PrefetchFile(string? path, int maxBytes)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return;
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 262144, FileOptions.SequentialScan);
            var buf = new byte[262144];
            int total = 0;
            while (total < maxBytes)
            {
                int n = fs.Read(buf, 0, buf.Length);
                if (n <= 0) break;
                total += n;
            }
        }
        catch { }
    }
}
