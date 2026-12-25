using System;
using System.Diagnostics;
using System.IO;
using System.Windows;
using Microsoft.Win32;

namespace FancyEngine;

/// <summary>
/// Meldet FancyEngine als normale PC-App an: Startmenü-Eintrag (auch über die Windows-Suche)
/// und Eintrag unter "Installierte Apps" mit Deinstallieren-Knopf.
/// </summary>
public static class Install
{
    public static string InstallDir { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "FancyEngine");

    static string Exe => Environment.ProcessPath ?? "";
    static string StartMenuLink => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "FancyEngine.lnk");
    const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\FancyEngine";

    public static bool IsInstalledCopy =>
        !string.IsNullOrEmpty(Exe) &&
        (Path.GetDirectoryName(Exe) ?? "").TrimEnd('\\').Equals(InstallDir.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);

    /// <summary>Wie <see cref="EnsureRegistered"/>, aber abseits der Oberfläche. WScript.Shell braucht einen STA-Thread.</summary>
    public static void EnsureRegisteredAsync()
    {
        if (!IsInstalledCopy) return;
        var thread = new System.Threading.Thread(EnsureRegistered) { Name = "FancyEngine-Register", IsBackground = true };
        thread.SetApartmentState(System.Threading.ApartmentState.STA);
        thread.Start();
    }

    /// <summary>Beim Start aus dem Installationsordner: Einträge anlegen bzw. aktuell halten.</summary>
    static void EnsureRegistered()
    {
        if (!IsInstalledCopy) return;
        try
        {
            // Alte NovaShell-Einträge aufräumen falls vorhanden
            try { File.Delete(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "NovaShell.lnk")); } catch { }
            try { Registry.CurrentUser.DeleteSubKeyTree(@"Software\Microsoft\Windows\CurrentVersion\Uninstall\NovaShell", false); } catch { }

            CreateShortcut(StartMenuLink, Exe, "Einstellungen von FancyEngine öffnen");
            using var k = Registry.CurrentUser.CreateSubKey(UninstallKey);
            k.SetValue("DisplayName", "FancyEngine");
            k.SetValue("DisplayIcon", Exe);
            k.SetValue("DisplayVersion", typeof(Install).Assembly.GetName().Version?.ToString(3) ?? "0.2.0");
            k.SetValue("Publisher", "FancyEngine");
            k.SetValue("InstallLocation", InstallDir);
            k.SetValue("UninstallString", $"\"{Exe}\" --uninstall");
            k.SetValue("NoModify", 1, RegistryValueKind.DWord);
            k.SetValue("NoRepair", 1, RegistryValueKind.DWord);
            long size = 0;
            foreach (var f in Directory.EnumerateFiles(InstallDir, "*", SearchOption.AllDirectories)) size += new FileInfo(f).Length;
            k.SetValue("EstimatedSize", (int)(size / 1024), RegistryValueKind.DWord);
        }
        catch (Exception ex) { Config.Log(ex); }
    }

    static void CreateShortcut(string link, string target, string description)
    {
        var type = Type.GetTypeFromProgID("WScript.Shell");
        if (type == null) return;
        dynamic shell = Activator.CreateInstance(type)!;
        dynamic sc = shell.CreateShortcut(link);
        sc.TargetPath = target;
        sc.WorkingDirectory = Path.GetDirectoryName(target);
        sc.IconLocation = target + ",0";
        sc.Description = description;
        sc.Save();
    }

    /// <summary>"FancyEngine.exe --uninstall" – aufgerufen von "Installierte Apps".</summary>
    public static void Uninstall()
    {
        if (MessageBox.Show("FancyEngine wirklich deinstallieren?\n\nTaskleiste, Desktopsymbole und Hintergrund werden wieder normal. " +
                            "Deine Einstellungen bleiben in %APPDATA%\\FancyEngine erhalten.",
                "FancyEngine deinstallieren", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;

        if (EngineModes.PerformanceRunning) EngineModes.StopPerformance();

        // Laufende Instanz beenden (setzt Taskleiste/Symbole beim Beenden zurück)
        try
        {
            using var quit = new System.Threading.EventWaitHandle(false, System.Threading.EventResetMode.AutoReset, @"Local\FancyEngine.Quit");
            quit.Set();
        }
        catch { }
        try
        {
            using var quitOld = new System.Threading.EventWaitHandle(false, System.Threading.EventResetMode.AutoReset, @"Local\NovaShell.Quit");
            quitOld.Set();
        }
        catch { }
        foreach (var p in Process.GetProcessesByName("FancyEngine"))
        {
            using (p)
            {
                if (p.Id == Environment.ProcessId) continue;
                try { if (!p.WaitForExit(5000)) p.Kill(); } catch { }
            }
        }
        foreach (var p in Process.GetProcessesByName("NovaShell"))
        {
            using (p)
            {
                if (p.Id == Environment.ProcessId) continue;
                try { if (!p.WaitForExit(5000)) p.Kill(); } catch { }
            }
        }
        try { Autostart.Set(false); } catch { }
        try { File.Delete(StartMenuLink); } catch { }
        try { File.Delete(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "NovaShell.lnk")); } catch { }
        try { Registry.CurrentUser.DeleteSubKeyTree(UninstallKey, false); } catch { }
        try { Registry.CurrentUser.DeleteSubKeyTree(@"Software\Microsoft\Windows\CurrentVersion\Uninstall\NovaShell", false); } catch { }

        // Programmordner löschen, sobald dieser Prozess beendet ist (ping statt timeout, da timeout ohne Konsole sofort abbricht)
        if (IsInstalledCopy)
            Process.Start(new ProcessStartInfo("cmd.exe", $"/c ping -n 3 127.0.0.1 >nul & rmdir /s /q \"{InstallDir}\"")
            { CreateNoWindow = true, UseShellExecute = false })?.Dispose();
        MessageBox.Show("FancyEngine wurde deinstalliert.", "FancyEngine", MessageBoxButton.OK, MessageBoxImage.Information);
    }
}
