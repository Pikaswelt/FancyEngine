using System;
using System.Collections.Generic;
using System.Linq;

namespace FancyEngine;

public sealed record DesktopProfile
{
    public bool PauseWallpaper { get; set; }
    public bool PauseWidgets { get; set; }
    public bool Quiet { get; set; }
    public bool ReduceMotion { get; set; }
    public bool HideDock { get; set; }
    public string Lighting { get; set; } = "";
    public int Volume { get; set; } = -1;
    public string OutputId { get; set; } = "";
    public string Launch { get; set; } = "";
    public string WindowApps { get; set; } = "";
    public int Monitor { get; set; } = 1;
    public bool Split { get; set; }
}

public sealed class ProfileRule
{
    public string Trigger { get; set; } = "foreground";
    public string Value { get; set; } = "";
    public string Profile { get; set; } = "work";
    public bool Enabled { get; set; } = true;
}

public sealed class ProfileOptions
{
    public bool Automatic { get; set; }
    public List<ProfileRule> Rules { get; set; } =
    [
        new() { Trigger = "game", Profile = "game" },
        new() { Trigger = "battery", Value = "30", Profile = "eco" },
        new() { Trigger = "foreground", Value = "Code, devenv, FancyCode", Profile = "work" },
        new() { Trigger = "foreground", Value = "vlc, Netflix", Profile = "cinema" }
    ];
    public Dictionary<string, DesktopProfile> Profiles { get; set; } = Defaults();
    public List<string> Order { get; set; } = [];
    public List<string> Hidden { get; set; } = [];
    public List<string> Large { get; set; } = [];
    public bool AdaptiveScenes { get; set; } = true;
    public static readonly Dictionary<string,string> Names = new()
    {
        ["game"] = "Gaming", ["work"] = "Arbeiten", ["cinema"] = "Kino", ["eco"] = "Energie sparen"
    };
    static Dictionary<string,DesktopProfile> Defaults() => new()
    {
        ["game"] = new() { PauseWallpaper = true, PauseWidgets = true, Quiet = true, ReduceMotion = true, Lighting = "gaming", WindowApps = "Discord", Monitor = 2 },
        ["work"] = new() { Quiet = true, ReduceMotion = true, Lighting = "accent", Split = true },
        ["cinema"] = new() { Quiet = true, HideDock = true, Lighting = "gaming" },
        ["eco"] = new() { PauseWallpaper = true, PauseWidgets = true, ReduceMotion = true, Lighting = "off" }
    };
    internal void Normalize()
    {
        Rules ??= [];
        Rules.RemoveAll(x => x == null || !Names.ContainsKey(x.Profile ?? ""));
        Profiles ??= new();
        foreach (var (id, value) in Defaults())
            if (!Profiles.TryGetValue(id, out var item) || item == null) Profiles[id] = value;
        Order ??= [];
        Hidden ??= [];
        Large ??= [];
    }
}

internal readonly record struct ProfileContext(string Foreground, bool Game, int Battery, TimeOnly Time, string Audio);

internal static class ProfileRules
{
    internal static string[] Names(string? value) => (value ?? "").Split([',',';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .Select(n => n.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? n[..^4] : n)
        .Where(n => n.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

    internal static string Select(ProfileOptions options, string? manual, ProfileContext context)
    {
        if (manual != null) return ProfileOptions.Names.ContainsKey(manual) ? manual : "";
        if (!options.Automatic) return "";
        foreach (var rule in options.Rules)
        {
            if (!rule.Enabled || !ProfileOptions.Names.ContainsKey(rule.Profile)) continue;
            var value = rule.Value?.Trim() ?? "";
            bool match = rule.Trigger switch
            {
                "game" => context.Game,
                "foreground" => Names(value).Contains(context.Foreground, StringComparer.OrdinalIgnoreCase),
                "battery" => context.Battery is >= 0 and <= 100 && int.TryParse(value, out var n) && n is > 0 and <= 100 && context.Battery < n,
                "audio" => value.Length > 0 && context.Audio.Contains(value, StringComparison.OrdinalIgnoreCase),
                "time" => InRange(value, context.Time),
                _ => false
            };
            if (match) return rule.Profile;
        }
        return "";
    }

    static bool InRange(string value, TimeOnly now)
    {
        string[] pair = value.Split('-', StringSplitOptions.TrimEntries);
        return pair.Length == 2 && TimeOnly.TryParseExact(pair[0], "HH:mm", out var from)
            && TimeOnly.TryParseExact(pair[1], "HH:mm", out var to) && now.IsBetween(from, to);
    }
}
