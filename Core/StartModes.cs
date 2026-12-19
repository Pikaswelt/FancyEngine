using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace FancyEngine;

public sealed class StartModeOptions
{
    public bool Enabled { get; set; }
    public string User { get; set; } = "";
    public string Subtitle { get; set; } = "Wie geht’s dir? Was steht heute an?";
    public Dictionary<string, ModeLayer> Layout { get; set; } = new();
    public int Selected { get; set; }
    public List<StartMode> Modes { get; set; } = Defaults();

    static List<StartMode> Defaults() =>
    [
        new() { Name = "Vibe Coding" },
        new() { Name = "Gaming", Artwork = 1, Color = "#13091C", Accent = "#FF63BA" },
        new() { Name = "Fokus", Artwork = 2, Color = "#091716", Accent = "#83F7CF" }
    ];

    public void Normalize()
    {
        Layout ??= new();
        foreach (var key in Layout.Where(p => p.Value == null).Select(p => p.Key).ToArray()) Layout.Remove(key);
        Modes?.RemoveAll(m => m == null);
        if (Modes == null || Modes.Count == 0) Modes = Defaults();
        Selected = Math.Clamp(Selected, 0, Modes.Count - 1);
        foreach (var m in Modes)
        {
            m.Artwork = Math.Clamp(m.Artwork, 0, 3);
            m.Targets ??= [];
            m.Targets.RemoveAll(t => t == null);
        }
    }
}

public sealed class StartMode
{
    public string LayerId { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "Neuer Modus";
    public int Artwork { get; set; }
    public string Image { get; set; } = "";
    public string Color { get; set; } = "#080D1C";
    public string Accent { get; set; } = "#18EFF5";
    public List<ModeTarget> Targets { get; set; } = [];
}

public sealed class ModeTarget
{
    public string LayerId { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "";
    public string Target { get; set; } = "";
    public string Arguments { get; set; } = "";

    public (string File, string Args) Command()
    {
        var path = Environment.ExpandEnvironmentVariables(Target.Trim().Trim('"'));
        var args = Arguments?.Trim() ?? "";
        if (!File.Exists(path)) return (path, args);
        var file = $"\"{Path.GetFullPath(path)}\"";
        return Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".ps1" => (Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"), $"-NoProfile -File {file} {args}"),
            ".py" => ("python.exe", $"{file} {args}"),
            _ => (path, args)
        };
    }
}

public sealed class ModeLayer
{
    public double X { get; set; }
    public double Y { get; set; }
    public double Scale { get; set; } = 1;
    public double Opacity { get; set; } = 1;
    public bool Hidden { get; set; }
    public string? Text { get; set; }
    public string? Color { get; set; }
    public string? Picture { get; set; }
    public int Z { get; set; }
    public ModeLayer Copy() => (ModeLayer)MemberwiseClone();
}
