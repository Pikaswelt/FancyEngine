using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;

namespace FancyEngine;

public static partial class SceneWallpaper
{
    sealed record CameraKey(double Time, double[][] Pose);
    sealed record CameraClip(double Duration, CameraKey[] Keys);
    sealed record PointLight(double[] Position, double[] ColorRadius, string Type = "point", double[]? Direction = null, int? NodeId = null);

    sealed class ModelEnvironment
    {
        public List<CameraClip> Clips { get; } = new();
        public List<PointLight> Lights { get; } = new();
        public double[] Ambient { get; set; } = [0.2, 0.2, 0.2];
        public double[] Sky { get; set; } = [0.3, 0.3, 0.3];
        public double Fov { get; set; } = 50.0;
        public double NearZ { get; set; } = 0.01;
        public double FarZ { get; set; } = 10000.0;
    }

    static ModelEnvironment ReadEnvironment(JsonElement root, SceneVfs vfs, Dictionary<string, JsonElement> props)
    {
        var env = new ModelEnvironment();
        double[] V(JsonElement e, string key, double x = 0, double y = 0, double z = 0)
        {
            var v = ReadVec3Prop(e, key, props, x, y, z);
            return [v.X, v.Y, v.Z];
        }
        if (root.TryGetProperty("general", out var gen) && gen.ValueKind == JsonValueKind.Object)
        {
            env.Ambient = V(gen, "ambientcolor", 0, 0, 0);
            env.Sky = V(gen, "skylightcolor", 0, 0, 0);
            double fov = ReadNumberProp(gen, "fov", props, 50.0);
            double overrideFov = ReadNumberProp(gen, "perspectiveoverridefov", props, 0.0);
            if (overrideFov > 1.0 && overrideFov < 175.0) fov = overrideFov;
            env.Fov = Math.Clamp(fov, 10.0, 150.0);
            env.NearZ = Math.Clamp(ReadNumberProp(gen, "nearz", props, 0.01), 0.001, 100.0);
            env.FarZ = Math.Clamp(ReadNumberProp(gen, "farz", props, 10000.0), env.NearZ + 1.0, 1000000.0);
        }
        if (root.TryGetProperty("objects", out var objects) && objects.ValueKind == JsonValueKind.Array)
        {
            foreach (var o in objects.EnumerateArray())
            {
                if (o.ValueKind != JsonValueKind.Object) continue;
                var lType = (ReadStringProp(o, "light", props) ?? "").ToLowerInvariant();
                if (lType is not ("point" or "directional" or "spot" or "tube")) continue;
                if (!ReadBoolProp(o, "visible", props, true)) continue;
                var c = V(o, "color", 1, 1, 1);
                double k = ReadNumberProp(o, "intensity", props, 1);
                double radius = lType == "directional"
                    ? 1e6
                    : ReadNumberProp(o, "radius", props, 1);
                int? nodeId = o.TryGetProperty("id", out var idEl) && idEl.ValueKind == JsonValueKind.Number && idEl.TryGetInt32(out var pid) ? pid : null;
                double[]? dir = lType is "directional" or "spot" ? V(o, "angles", 0, 0, 0) : null;
                env.Lights.Add(new(V(o, "origin"), [c[0] * k, c[1] * k, c[2] * k, radius], lType, dir, nodeId));
                if (env.Lights.Count == 4) break;
            }
        }
        if (!root.TryGetProperty("camera", out var camera) || camera.ValueKind != JsonValueKind.Object ||
            !camera.TryGetProperty("paths", out var paths) || paths.ValueKind != JsonValueKind.Array)
            return env;

        foreach (var file in paths.EnumerateArray())
        {
            if (file.ValueKind != JsonValueKind.String) continue;
            var p = file.GetString()!;
            var bytes = vfs.TryRead(p) ?? vfs.TryReadAny(BuildAssetPathCandidates(p, "camera", [".json"]));
            if (bytes == null) continue;
            try
            {
                using var doc = JsonDocument.Parse(bytes, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
                if (!doc.RootElement.TryGetProperty("paths", out var clips) || clips.ValueKind != JsonValueKind.Array) continue;
                foreach (var clip in clips.EnumerateArray())
                {
                    if (!clip.TryGetProperty("transforms", out var frames) || frames.ValueKind != JsonValueKind.Array) continue;
                    var keys = frames.EnumerateArray()
                        .Select(f => new CameraKey(
                            ReadNumberProp(f, "timestamp", props, 0),
                            [V(f, "eye"), V(f, "center", 0, 0, -1), V(f, "up", 0, 1, 0)]))
                        .OrderBy(k => k.Time)
                        .ToArray();
                    if (keys.Length > 0)
                        env.Clips.Add(new(Math.Max(.001, ReadNumberProp(clip, "duration", props, keys[^1].Time)), keys));
                }
            }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException) { Config.Log(ex); }
        }
        return env;
    }

    sealed record ModelShader(
        string Vertex,
        string Fragment,
        JsonElement Pass,
        Dictionary<string, string> Values,
        List<string?> Extra,
        List<ModelShader>? ExtraPasses = null);

    static ModelShader? ReadShader(
        string material,
        SceneVfs vfs,
        Dictionary<string, JsonElement> props,
        Func<string, string?> texture)
    {
        var matBytes = vfs.TryReadAny(BuildAssetPathCandidates(material, "materials", [".json"]));
        if (matBytes is not byte[] bytes) return null;
        try
        {
            using var doc = JsonDocument.Parse(bytes, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
            if (!doc.RootElement.TryGetProperty("passes", out var passes) || passes.ValueKind != JsonValueKind.Array || passes.GetArrayLength() == 0)
                return null;

            ModelShader? ParsePass(JsonElement pass)
            {
                if (pass.ValueKind != JsonValueKind.Object) return null;
                var name = ReadRawStringProp(pass, "shader");
                if (string.IsNullOrEmpty(name)) return null;
                var vertBytes = vfs.TryReadAny(new[] { "shaders/" + name + ".vert", name + ".vert" });
                var fragBytes = vfs.TryReadAny(new[] { "shaders/" + name + ".frag", name + ".frag" });
                if (vertBytes == null || fragBytes == null) return null;

                var vertSrc = ResolveShaderIncludes(Encoding.UTF8.GetString(vertBytes), vfs);
                var fragSrc = ResolveShaderIncludes(Encoding.UTF8.GetString(fragBytes), vfs);

                var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                if (pass.TryGetProperty("constantshadervalues", out var constVals) && constVals.ValueKind == JsonValueKind.Object)
                {
                    foreach (var u in constVals.EnumerateObject())
                    {
                        var r = ResolveUserElement(u.Value, props);
                        values[u.Name] = r.ValueKind == JsonValueKind.String ? (r.GetString() ?? "") : r.ToString();
                    }
                }
                if (pass.TryGetProperty("usershadervalues", out var users) && users.ValueKind == JsonValueKind.Object)
                {
                    foreach (var u in users.EnumerateObject())
                    {
                        if (u.Value.ValueKind == JsonValueKind.String && props.TryGetValue(u.Name, out var value))
                            values[u.Value.GetString()!] = value.ValueKind == JsonValueKind.String ? (value.GetString() ?? "") : value.ToString();
                    }
                }

                var extra = new List<string?>();
                if (pass.TryGetProperty("textures", out var t) && t.ValueKind == JsonValueKind.Array)
                {
                    foreach (var entry in t.EnumerateArray().Skip(1).Take(7))
                        extra.Add(entry.ValueKind == JsonValueKind.String ? texture(entry.GetString()!) : null);
                }

                return new ModelShader(vertSrc, fragSrc, pass.Clone(), values, extra);
            }

            var parsedPasses = new List<ModelShader>();
            foreach (var passEl in passes.EnumerateArray())
            {
                var ps = ParsePass(passEl);
                if (ps != null) parsedPasses.Add(ps);
            }
            if (parsedPasses.Count == 0) return null;
            var primary = parsedPasses[0];
            if (parsedPasses.Count > 1)
                return primary with { ExtraPasses = parsedPasses.Skip(1).ToList() };
            return primary;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException) { Config.Log(ex); return null; }
    }
}
