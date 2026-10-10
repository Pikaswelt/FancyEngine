using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Win32;

namespace NovaShell;

public sealed class DockItem
{
    public string Name { get; set; } = "";
    /// <summary>Dateipfad (Umgebungsvariablen erlaubt) oder "shell:AppsFolder\..."</summary>
    public string Path { get; set; } = "";
    public string? Args { get; set; }
}

public sealed class ShellSettings
{
    public string Title { get; set; } = "NovaShell";
    public string Accent { get; set; } = "#7C5CFF";

    public bool BootAnimation { get; set; } = true;
    public string? BootVideoPath { get; set; }

    public bool LockOnStart { get; set; } = true;
    public bool LockOnResume { get; set; } = true;
    public int AutoLockMinutes { get; set; } = 10;
    public string? WallpaperPath { get; set; }

    public bool DockEnabled { get; set; } = true;
    public bool WinKeyOpensLauncher { get; set; }

    public string? PinHash { get; set; }
    public string? PinSalt { get; set; }
    public int PinLength { get; set; }

    public List<DockItem> DockItems { get; set; } = DefaultDockItems();

    public static List<DockItem> DefaultDockItems() =>
    [
        new() { Name = "Explorer", Path = @"%WINDIR%\explorer.exe" },
        new() { Name = "Edge", Path = @"shell:AppsFolder\MSEdge" },
        new() { Name = "Terminal", Path = @"shell:AppsFolder\Microsoft.WindowsTerminal_8wekyb3d8bbwe!App" },
        new() { Name = "Einstellungen", Path = @"shell:AppsFolder\windows.immersivecontrolpanel_cw5n1h2txyewy!microsoft.windows.immersivecontrolpanel" },
        new() { Name = "Task-Manager", Path = @"%WINDIR%\System32\Taskmgr.exe" },
    ];
}

public static class Config
{
    public static string Dir { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "NovaShell");

    static string FilePath => Path.Combine(Dir, "settings.json");
    static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public static ShellSettings Current { get; private set; } = new();

    public static void Load()
    {
        try
        {
            if (File.Exists(FilePath))
                Current = JsonSerializer.Deserialize<ShellSettings>(File.ReadAllText(FilePath), Json) ?? new();
        }
        catch
        {
            // Kaputte Datei sichern statt still zu überschreiben
            try { File.Copy(FilePath, FilePath + ".broken", true); } catch { }
            Current = new();
        }
        Current.DockItems ??= ShellSettings.DefaultDockItems();
    }

    public static void Save()
    {
        Directory.CreateDirectory(Dir);
        var tmp = FilePath + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(Current, Json));
        File.Move(tmp, FilePath, true);
    }

    // ---------- PIN (PBKDF2-Hash, die PIN selbst wird nie gespeichert) ----------
    public static bool HasPin => !string.IsNullOrEmpty(Current.PinHash) && !string.IsNullOrEmpty(Current.PinSalt);

    public static bool IsValidPin(string pin) => pin.Length is >= 4 and <= 12 && pin.All(char.IsAsciiDigit);

    public static void SetPin(string pin)
    {
        var salt = RandomNumberGenerator.GetBytes(16);
        Current.PinSalt = Convert.ToBase64String(salt);
        Current.PinHash = Convert.ToBase64String(Hash(pin, salt));
        Current.PinLength = pin.Length;
    }

    public static bool VerifyPin(string pin)
    {
        if (!HasPin) return false;
        try
        {
            var salt = Convert.FromBase64String(Current.PinSalt!);
            var expected = Convert.FromBase64String(Current.PinHash!);
            return CryptographicOperations.FixedTimeEquals(Hash(pin, salt), expected);
        }
        catch { return false; }
    }

    static byte[] Hash(string pin, byte[] salt) =>
        Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(pin), salt, 120_000, HashAlgorithmName.SHA256, 32);

    public static void Log(Exception ex)
    {
        try
        {
            Directory.CreateDirectory(Dir);
            File.AppendAllText(Path.Combine(Dir, "error.log"), $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {ex}\n\n");
        }
        catch { }
    }
}

public static class Autostart
{
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    const string Name = "NovaShell";

    public static bool IsEnabled
    {
        get
        {
            using var k = Registry.CurrentUser.OpenSubKey(RunKey);
            return k?.GetValue(Name) is string;
        }
    }

    public static void Set(bool on)
    {
        using var k = Registry.CurrentUser.CreateSubKey(RunKey);
        if (on) k.SetValue(Name, $"\"{Environment.ProcessPath}\"");
        else k.DeleteValue(Name, false);
    }
}
