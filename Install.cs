using System;
using System.Diagnostics;
using System.IO;
using System.Windows;
using Microsoft.Win32;

namespace NovaShell;

/// <summary>
/// Meldet NovaShell als normale PC-App an: Startmenü-Eintrag (auch über die Windows-Suche)
/// und Eintrag unter "Installierte Apps" mit Deinstallieren-Knopf.
/// </summary>
public static class Install
{
    public static string InstallDir { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "NovaShell");

    static string Exe => Environment.ProcessPath!;
    static string StartMenuLink => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "NovaShell.lnk");
    const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\NovaShell";

    public static bool IsInstalledCopy =>
        Path.GetDirectoryName(Exe)!.TrimEnd('\\').Equals(InstallDir.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);

    /// <summary>Beim Start aus dem Installationsordner: Einträge anlegen bzw. aktuell halten.</summary>
    public static void EnsureRegistered()
    {
        if (!IsInstalledCopy) return;
        try
        {
            CreateShortcut(StartMenuLink, Exe, "Einstellungen von NovaShell öffnen");
            using var k = Registry.CurrentUser.CreateSubKey(UninstallKey);
            k.SetValue("DisplayName", "NovaShell");
            k.SetValue("DisplayIcon", Exe);
            k.SetValue("DisplayVersion", typeof(Install).Assembly.GetName().Version?.ToString(3) ?? "0.2.0");
            k.SetValue("Publisher", "NovaShell");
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

    /// <summary>"NovaShell.exe --uninstall" – aufgerufen von "Installierte Apps".</summary>
    public static void Uninstall()
    {
        if (MessageBox.Show("NovaShell wirklich deinstallieren?\n\nTaskleiste, Desktopsymbole und Hintergrund werden wieder normal. " +
                            "Deine Einstellungen bleiben in %APPDATA%\\NovaShell erhalten.",
                "NovaShell deinstallieren", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;

        // Laufende Instanz beenden (setzt Taskleiste/Symbole beim Beenden zurück)
        try
        {
            using var quit = new System.Threading.EventWaitHandle(false, System.Threading.EventResetMode.AutoReset, @"Local\NovaShell.Quit");
            quit.Set();
        }
        catch { }
        foreach (var p in Process.GetProcessesByName("NovaShell"))
        {
            if (p.Id == Environment.ProcessId) continue;
            try { if (!p.WaitForExit(5000)) p.Kill(); } catch { }
        }
        try { Autostart.Set(false); } catch { }
        try { File.Delete(StartMenuLink); } catch { }
        try { Registry.CurrentUser.DeleteSubKeyTree(UninstallKey, false); } catch { }

        // Programmordner löschen, sobald dieser Prozess beendet ist
        if (IsInstalledCopy)
            Process.Start(new ProcessStartInfo("cmd.exe", $"/c timeout /t 2 /nobreak >nul & rmdir /s /q \"{InstallDir}\"")
            { CreateNoWindow = true, UseShellExecute = false })?.Dispose();
        MessageBox.Show("NovaShell wurde deinstalliert.", "NovaShell", MessageBoxButton.OK, MessageBoxImage.Information);
    }
}
