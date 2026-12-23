using System;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace FancyEngine;

/// <summary>Findet die SHA-256-Prüfsumme zu einem Update-Paket: aus der GitHub-API oder aus der .sha256-Datei im Release.</summary>
public static class UpdateChecksum
{
    /// <summary>Update-Paket für diese Bauart. Läuft die x64-Version auf ARM (Emulation), bleibt sie bei x64.</summary>
    public static string PackageName(Architecture arch) =>
        arch == Architecture.Arm64 ? "FancyEngine-win-arm64.zip" : "FancyEngine-win-x64.zip";

    /// <summary>ARM64-Pakete laufen auf x64 nicht und dürfen dort auch nicht als Ersatz dienen.</summary>
    public static bool IsForeignPackage(string name, Architecture arch) =>
        arch != Architecture.Arm64 && name.Contains("arm64", StringComparison.OrdinalIgnoreCase);

    /// <summary>Liest "digest": "sha256:…" des genannten Assets aus der Antwort der Release-API.</summary>
    public static string? FromRelease(string json, string assetName)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array) return null;
            foreach (var asset in assets.EnumerateArray())
            {
                if (!asset.TryGetProperty("name", out var name) || !string.Equals(name.GetString(), assetName, StringComparison.OrdinalIgnoreCase)) continue;
                var digest = asset.TryGetProperty("digest", out var d) && d.ValueKind == JsonValueKind.String ? d.GetString()! : "";
                return digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase) ? Hex(digest[7..]) : null;
            }
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException) { }
        return null;
    }

    /// <summary>Liest das Format von sha256sum ("&lt;hash&gt;  datei.zip"). Steht ein Dateiname dabei, muss er passen.</summary>
    public static string? FromFile(string text, string assetName)
    {
        foreach (var line in text.Split('\n'))
        {
            var parts = line.Split([' ', '\t', '\r'], 2, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (parts.Length == 0 || Hex(parts[0]) is not { } hash) continue;
            if (parts.Length == 1 || string.Equals(parts[1].TrimStart('*'), assetName, StringComparison.OrdinalIgnoreCase)) return hash;
        }
        return null;
    }

    static string? Hex(string value) => value.Length == 64 && value.All(char.IsAsciiHexDigit) ? value.ToLowerInvariant() : null;
}
