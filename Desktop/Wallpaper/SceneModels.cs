using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;

namespace FancyEngine;

public static partial class SceneWallpaper
{
    sealed record MeshSkeleton(List<PuppetBoneSpec> Bones, List<PuppetAnimSpec> Anims, List<PuppetAnimLayerSpec> AnimLayers);

    sealed record Mesh(
        string Material,
        string Texture,
        string Blend,
        string Vertices,
        string Indices,
        int Stride,
        double[] Origin,
        double[] Scale,
        double[] Angles,
        ModelShader? Shader,
        int? NodeId = null,
        int Format = 0,
        bool IsVideo = false,
        MeshSkeleton? Skeleton = null);

    // Universal MDLV0004..MDLV0027 static & skeletal 3D mesh loader.
    static void LoadMeshes(
        string path,
        JsonElement obj,
        JsonElement root,
        Dictionary<string, JsonElement> props,
        SceneVfs vfs,
        Func<string, ResolvedModel?> resolve,
        Func<string, string?> texture,
        SceneRenderData data,
        int? nodeId = null)
    {
        // Support indirect models/*.json referencing a .mdl file
        string? materialOverride = null;
        if (path.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
        {
            var jb = vfs.TryReadAny(BuildAssetPathCandidates(path, "models", [".json"]));
            if (jb == null) return;
            try
            {
                using var jdoc = JsonDocument.Parse(jb, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
                var mdlRef = ReadRawStringProp(jdoc.RootElement, "mesh") ?? ReadRawStringProp(jdoc.RootElement, "puppet");
                materialOverride = ReadRawStringProp(jdoc.RootElement, "material");
                if (string.IsNullOrWhiteSpace(mdlRef) || !mdlRef.EndsWith(".mdl", StringComparison.OrdinalIgnoreCase))
                    return;
                path = mdlRef;
            }
            catch { return; }
        }

        var bytes = vfs.TryReadAny(BuildAssetPathCandidates(path, "models", [".mdl"]));
        if (bytes == null || bytes.Length < 21)
        {
            ParityLog.RecordImport("ERROR", "MODEL_3D", "MDL_NOT_FOUND", "3D-Modell (.mdl) nicht im PKG/Projekt gefunden oder zu klein.", ReadStringProp(obj, "name", props), path);
            return;
        }

        double[] Vec(JsonElement e, string key, double x, double y, double z)
        {
            if (e.ValueKind != JsonValueKind.Object) return [x, y, z];
            var v = ReadVec3Prop(e, key, props, x, y, z);
            return [v.X, v.Y, v.Z];
        }

        root.TryGetProperty("camera", out var camera);
        data.Environment3D ??= ReadEnvironment(root, vfs, props);
        data.Camera ??= [Vec(camera, "eye", 0, 0, -3), Vec(camera, "center", 0, 0, 0), Vec(camera, "up", 0, 1, 0)];

        using var ms = new MemoryStream(bytes);
        using var r = new BinaryReader(ms, Encoding.UTF8);
        string version = Encoding.ASCII.GetString(r.ReadBytes(9), 0, 8);
        if (!version.StartsWith("MDLV", StringComparison.Ordinal) || !int.TryParse(version[4..8], out int mdlVer))
        {
            ParityLog.RecordImport("ERROR", "MODEL_3D", "MDL_UNSUPPORTED_HEADER", $"Unbekannter 3D-MDL-Header '{version}' (erwartet MDLV*).", ReadStringProp(obj, "name", props), path);
            return;
        }
        bool modern = mdlVer >= 20;

        byte[] Block()
        {
            if (ms.Position + 4 > ms.Length) throw new InvalidDataException("Truncated MDL block length");
            int n = r.ReadInt32();
            if (n <= 0 || n > 64 * 1024 * 1024 || n > bytes.Length - ms.Position)
                throw new InvalidDataException("Invalid MDL buffer");
            return r.ReadBytes(n);
        }

        static int StrideForFormat(int fmt) => fmt switch
        {
            9 => 20,           // pos3 + uv2
            11 => 32,          // pos3 + norm3 + uv2
            13 => 36,          // pos3 + tan4 + uv2
            15 => 48,          // pos3 + norm3 + tan4 + uv2
            39 => 56,          // pos3 + norm3 + tan4 + uv4
            0x01800009 => 52,  // skinned: pos3 + bi4 + bw4 + uv2
            0x0180000B => 64,  // skinned: pos3 + norm3 + bi4 + bw4 + uv2
            0x0180000F => 80,  // skinned: pos3 + norm3 + tan4 + bi4 + bw4 + uv2
            _ => ComputeDynamicStride(fmt)
        };

        static int ComputeDynamicStride(int fmt)
        {
            if (fmt <= 0) return 0;
            int s = 12; // position always present
            if ((fmt & 0x02) != 0) s += 12; // normal
            if ((fmt & 0x04) != 0) s += 16; // tangent4
            if ((fmt & 0x08) != 0) s += 8;  // uv
            if ((fmt & 0x10) != 0) s += 8;  // uv2
            if ((fmt & 0x20) != 0) s += 8;  // uv3 / extra
            if ((fmt & 0x01000000) != 0) s += 16; // blend indices (4 uint32)
            if ((fmt & 0x00800000) != 0) s += 16; // blend weights (4 float32)
            return s >= 20 && s <= 128 ? s : 0;
        }

        var loadedParts = new List<(string Material, string Texture, string Blend, byte[] Vertices, byte[] Indices, int Stride, int Format, bool IsVideo, ModelShader? Shader)>();

        try
        {
            int format = r.ReadInt32(), skins = r.ReadInt32(), count = r.ReadInt32();
            if (skins is < 1 or > 64 || count is < 1 or > 512) return;

            for (int part = 0; part < count; part++)
            {
                string material = "";
                for (int skin = 0; skin < skins; skin++)
                {
                    int start = (int)ms.Position;
                    int end = Array.IndexOf(bytes, (byte)0, start);
                    if (end < start || end - start > 1024)
                    {
                        ParityLog.RecordImport("WARN", "MODEL_3D", "MDL_PART_BAD_MATERIAL", $"3D-Mesh-Teil #{part} wegen ungültigem Material-String abgebrochen.", ReadStringProp(obj, "name", props), path);
                        break;
                    }
                    if (skin == 0) material = Encoding.UTF8.GetString(bytes, start, end - start);
                    ms.Position = end + 1;
                }
                if (ms.Position + 4 > ms.Length) break;
                if (string.IsNullOrWhiteSpace(material) && !string.IsNullOrWhiteSpace(materialOverride))
                    material = materialOverride;

                int subHeader = r.ReadInt32();
                int partFormat = format;
                if (modern)
                {
                    if (ms.Position + 28 > ms.Length) break;
                    ms.Position += 24;
                    partFormat = r.ReadInt32();
                }
                else if (subHeader == 0 && ms.Position + 4 <= ms.Length)
                {
                    // Check for skinned herald (0x01800009 / 0x0180000F) right before vertex byte count
                    long peekPos = ms.Position;
                    uint maybeHerald = r.ReadUInt32();
                    if ((maybeHerald & 0x01800000u) == 0x01800000u)
                        partFormat = unchecked((int)maybeHerald);
                    else
                        ms.Position = peekPos;
                }

                int stride = StrideForFormat(partFormat);
                var vertices = Block();
                var indices = Block();
                if (modern && ms.Position + 6 <= ms.Length) ms.Position += 6;

                if (stride == 0 || vertices.Length % stride != 0 || indices.Length % 6 != 0)
                {
                    ParityLog.RecordImport("WARN", "MODEL_3D", "MDL_PART_UNSUPPORTED_FORMAT", $"3D-Mesh-Teil #{part} übersprungen (Vertex-Format 0x{partFormat:X}, Stride {stride}, V={vertices.Length}B, I={indices.Length}B).", ReadStringProp(obj, "name", props), path);
                    continue;
                }
                int vCount = vertices.Length / stride;
                bool valid = true;
                for (int i = 0; i < indices.Length; i += 2)
                {
                    if (BitConverter.ToUInt16(indices, i) >= vCount) { valid = false; break; }
                }
                if (!valid) continue;

                var mat = resolve(material);
                var shader = ReadShader(material, vfs, props, texture);
                if (mat?.Tex == null && shader == null)
                {
                    ParityLog.RecordImport("WARN", "MODEL_3D", "MDL_PART_NO_MATERIAL", $"3D-Mesh-Teil #{part} übersprungen (weder Textur noch Shader für Material '{material}' aufgelöst).", ReadStringProp(obj, "name", props), material);
                    continue;
                }

                loadedParts.Add((
                    material,
                    mat?.Tex == null ? "" : "assets/" + mat.Tex.FileName,
                    mat?.Blend ?? "normal",
                    vertices,
                    indices,
                    stride,
                    partFormat,
                    mat?.Tex?.IsVideo == true,
                    shader));
            }
        }
        catch (IOException ex)
        {
            ParityLog.RecordImport("ERROR", "MODEL_3D", "MDL_IO_ERROR", "Lesefehler im 3D-MDL-Format.", ReadStringProp(obj, "name", props), path, ex.Message);
            Config.Log(ex);
        }
        catch (InvalidDataException ex)
        {
            ParityLog.RecordImport("ERROR", "MODEL_3D", "MDL_INVALID_DATA", "Ungültige Binärdaten im 3D-MDL-Format.", ReadStringProp(obj, "name", props), path, ex.Message);
            Config.Log(ex);
        }

        if (loadedParts.Count == 0)
        {
            ParityLog.RecordImport("ERROR", "MODEL_3D", "MDL_EMPTY", "3D-Modell enthält 0 ladbare Mesh-Teile — 3D-Objekt fehlt in der Szene.", ReadStringProp(obj, "name", props), path);
            return;
        }

        // Try reading optional MDLS skeleton & MDLA animations from the remainder of the .mdl file
        MeshSkeleton? skel = null;
        if (ms.Position + 16 < ms.Length)
            skel = TryReadMdlSkeletonAndAnims(r, ms, obj, props);

        var origin = Vec(obj, "origin", 0, 0, 0);
        var scale = Vec(obj, "scale", 1, 1, 1);
        var angles = Vec(obj, "angles", 0, 0, 0);

        foreach (var p in loadedParts)
        {
            data.Meshes.Add(new Mesh(
                p.Material,
                p.Texture,
                p.Blend,
                Convert.ToBase64String(p.Vertices),
                Convert.ToBase64String(p.Indices),
                p.Stride,
                origin,
                scale,
                angles,
                p.Shader,
                nodeId,
                p.Format,
                p.IsVideo,
                skel));
        }
    }

    static MeshSkeleton? TryReadMdlSkeletonAndAnims(BinaryReader br, MemoryStream ms, JsonElement sceneObj, Dictionary<string, JsonElement> userProps)
    {
        try
        {
            // Scan forward for "MDLS" marker
            long startPos = ms.Position;
            int mdlsVer = 0;
            bool foundMdls = false;
            int guard = 0;
            while (ms.Position + 16 < ms.Length && guard++ < 1024)
            {
                long p = ms.Position;
                if (br.ReadByte() == 'M' && ms.Position + 7 <= ms.Length)
                {
                    var rest = Encoding.ASCII.GetString(br.ReadBytes(7));
                    if (rest.StartsWith("DLS", StringComparison.Ordinal) && int.TryParse(rest[3..7], out mdlsVer))
                    {
                        if (ms.Position < ms.Length && br.ReadByte() == 0) { } // consume null terminator
                        foundMdls = true;
                        break;
                    }
                    ms.Position = p + 1;
                }
            }
            if (!foundMdls || ms.Position + 8 > ms.Length) { ms.Position = startPos; return null; }

            _ = br.ReadUInt32(); // bones section size
            ushort boneCount = br.ReadUInt16();
            _ = br.ReadUInt16();
            if (boneCount == 0 || boneCount > 128) return null;

            var bones = new List<PuppetBoneSpec>(boneCount);
            for (int i = 0; i < boneCount; i++)
            {
                var bName = ReadNullTermString(br, 256);
                _ = br.ReadInt32();
                uint parent = br.ReadUInt32();
                uint matBytes = br.ReadUInt32();
                if (matBytes != 64 || ms.Position + 64 > ms.Length) return null;
                var mat = new float[16];
                for (int m = 0; m < 16; m++) mat[m] = br.ReadSingle();
                var simJson = ReadNullTermString(br, 4096);
                bones.Add(new PuppetBoneSpec
                {
                    Name = bName,
                    Parent = parent == 0xFFFFFFFFu ? -1 : (int)parent,
                    Mat = mat,
                    Sim = ParseBoneSim(simJson)
                });
            }

            if (mdlsVer > 1 && ms.Position + 10 < ms.Length)
            {
                _ = br.ReadInt16();
                byte hasTrans = br.ReadByte();
                if (hasTrans != 0) ms.Position += boneCount * 64L;
                if (ms.Position + 4 <= ms.Length)
                {
                    uint unkCount = br.ReadUInt32();
                    if (unkCount < 4096) ms.Position += unkCount * 12L;
                }
                if (ms.Position + 5 <= ms.Length)
                {
                    _ = br.ReadUInt32();
                    byte hasOffTrans = br.ReadByte();
                    if (hasOffTrans != 0) ms.Position += boneCount * 76L;
                }
                if (ms.Position + 1 <= ms.Length)
                {
                    byte hasIdx = br.ReadByte();
                    if (hasIdx != 0) ms.Position += boneCount * 4L;
                }
            }

            // Scan for MDLA animations
            int mdlaVer = 0;
            bool foundMdla = false;
            guard = 0;
            while (ms.Position + 12 < ms.Length && guard++ < 4096)
            {
                var token = ReadNullTermString(br, 64);
                if (token.Length == 8 && token.StartsWith("MDLA", StringComparison.Ordinal))
                {
                    int.TryParse(token[4..8], out mdlaVer);
                    foundMdla = true;
                    break;
                }
                if (token.Length == 8 && token.StartsWith("MDAT", StringComparison.Ordinal) && ms.Position + 6 <= ms.Length)
                {
                    _ = br.ReadUInt32();
                    ushort attCount = br.ReadUInt16();
                    for (int a = 0; a < attCount && ms.Position < ms.Length; a++)
                    {
                        _ = br.ReadUInt16();
                        _ = ReadNullTermString(br, 256);
                        ms.Position += 64;
                    }
                }
            }

            var anims = new List<PuppetAnimSpec>();
            if (foundMdla && mdlaVer > 0 && ms.Position + 8 <= ms.Length)
            {
                _ = br.ReadUInt32();
                uint animCount = Math.Min(64u, br.ReadUInt32());
                for (uint ai = 0; ai < animCount && ms.Position + 16 < ms.Length; ai++)
                {
                    int animId = 0, zg = 0;
                    while (animId == 0 && ms.Position + 4 <= ms.Length && zg++ < 64) animId = br.ReadInt32();
                    if (animId <= 0) break;
                    _ = br.ReadInt32();
                    var animName = ReadNullTermString(br, 256);
                    if (string.IsNullOrEmpty(animName)) animName = ReadNullTermString(br, 256);
                    var mode = ReadNullTermString(br, 32).ToLowerInvariant();
                    if (string.IsNullOrEmpty(mode)) mode = "loop";
                    float fps = br.ReadSingle();
                    if (fps <= 0 || !float.IsFinite(fps)) fps = 30f;
                    int length = br.ReadInt32();
                    _ = br.ReadInt32();
                    uint bNum = br.ReadUInt32();
                    if (bNum > 256) break;
                    var boneFrames = new List<float[]>((int)bNum);
                    bool ok = true;
                    for (uint biIdx = 0; biIdx < bNum; biIdx++)
                    {
                        if (ms.Position + 8 > ms.Length) { ok = false; break; }
                        _ = br.ReadInt32();
                        uint fBytes = br.ReadUInt32();
                        if (fBytes % 36 != 0 || ms.Position + fBytes > ms.Length) { ok = false; break; }
                        var arr = new float[fBytes / 4];
                        for (int k = 0; k < arr.Length; k++) arr[k] = br.ReadSingle();
                        boneFrames.Add(arr);
                    }
                    if (!ok) break;
                    anims.Add(new PuppetAnimSpec { Id = animId, Name = animName, Mode = mode, Fps = fps, Length = Math.Max(1, length), BoneFrames = boneFrames });
                    if (mdlaVer == 3 && ms.Position + 1 <= ms.Length) ms.Position += 1;
                    else if (ms.Position + 4 <= ms.Length)
                    {
                        uint extra = br.ReadUInt32();
                        if (extra <= 128)
                            for (uint ei = 0; ei < extra && ms.Position + 4 < ms.Length; ei++) { _ = br.ReadSingle(); _ = ReadNullTermString(br, 1024); }
                    }
                }
            }

            if (anims.Count == 0 && !bones.Any(b => b.Sim != null)) return null;

            var animLayers = new List<PuppetAnimLayerSpec>();
            if (sceneObj.TryGetProperty("animationlayers", out var alArr) && alArr.ValueKind == JsonValueKind.Array)
            {
                foreach (var al in alArr.EnumerateArray())
                {
                    if (al.ValueKind != JsonValueKind.Object) continue;
                    int aId = (int)Math.Round(ReadNumberProp(al, "animation", userProps, -1));
                    double blend = Math.Clamp(ReadNumberProp(al, "blend", userProps, 1.0), 0, 2);
                    double rate = Math.Clamp(ReadNumberProp(al, "rate", userProps, 1.0), 0, 10);
                    bool vis = ReadBoolProp(al, "visible", userProps, true);
                    if (aId > 0) animLayers.Add(new PuppetAnimLayerSpec { AnimId = aId, Blend = blend, Rate = rate, Visible = vis });
                }
            }
            if (animLayers.Count == 0 && anims.Count > 0)
                animLayers.Add(new PuppetAnimLayerSpec { AnimId = anims[0].Id, Blend = 1.0, Rate = 1.0, Visible = true });

            return new MeshSkeleton(bones, anims, animLayers);
        }
        catch { return null; }
    }

    const string ModelRenderer = """
function renderModels(scene, getNodeTransform3D) {
  const canvas = document.createElement('canvas');
  canvas.style.cssText = 'position:fixed;inset:0;width:100%;height:100%;pointer-events:none';
  document.getElementById('gl').before(canvas);
  const g = canvas.getContext('webgl2', { alpha: true, antialias: true, depth: true, powerPreference: 'high-performance' });
  if (!g) return null;
  const shaderRt = createWeShaderRuntime(g);
  const env = scene.environment3D || { clips: [], lights: [], ambient: [0.2,0.2,0.2], sky: [0.3,0.3,0.3], fov: 50, nearZ: 0.01, farZ: 10000 };
  const clips = env.clips || [];
  const duration = clips.reduce((s, c) => s + c.duration, 0);

  function catmullRom(p0, p1, p2, p3, t) {
    const t2 = t * t, t3 = t2 * t;
    return 0.5 * ((2 * p1) + (-p0 + p2) * t + (2 * p0 - 5 * p1 + 4 * p2 - p3) * t2 + (-p0 + 3 * p1 - 3 * p2 + p3) * t3);
  }

  function camera(time) {
    if (!duration) return scene.camera || [[0,0,-3],[0,0,0],[0,1,0]];
    let t = ((time % duration) + duration) % duration;
    for (const clip of clips) {
      if (t >= clip.duration) { t -= clip.duration; continue; }
      const keys = clip.keys;
      const i = keys.findIndex(k => k.time >= t);
      if (i <= 0) return keys[i === 0 ? 0 : keys.length - 1].pose;
      const a = keys[i - 1], b = keys[i], w = (t - a.time) / (b.time - a.time || 1);
      if (keys.length >= 4) {
        const k0 = keys[Math.max(0, i - 2)], k3 = keys[Math.min(keys.length - 1, i + 1)];
        return a.pose.map((v, j) => v.map((x, k) => catmullRom(k0.pose[j][k], x, b.pose[j][k], k3.pose[j][k], w)));
      }
      return a.pose.map((v, j) => v.map((x, k) => x + (b.pose[j][k] - x) * w));
    }
    return scene.camera || [[0,0,-3],[0,0,0],[0,1,0]];
  }

  const dot = (a, b) => a[0]*b[0] + a[1]*b[1] + a[2]*b[2];
  const unit = v => { const l = Math.hypot(v[0], v[1], v[2]) || 1; return [v[0]/l, v[1]/l, v[2]/l]; };
  const cross = (a, b) => [a[1]*b[2]-a[2]*b[1], a[2]*b[0]-a[0]*b[2], a[0]*b[1]-a[1]*b[0]];
  const mul4 = (a, b) => {
    const out = new Float32Array(16);
    for (let c = 0; c < 4; c++) {
      for (let r = 0; r < 4; r++) {
        out[c*4+r] = a[r]*b[c*4] + a[4+r]*b[c*4+1] + a[8+r]*b[c*4+2] + a[12+r]*b[c*4+3];
      }
    }
    return out;
  };
  const inv4 = m => {
    const inv = new Float32Array(16);
    inv[0]  =  m[5]*m[10]*m[15] - m[5]*m[11]*m[14] - m[9]*m[6]*m[15] + m[9]*m[7]*m[14] + m[13]*m[6]*m[11] - m[13]*m[7]*m[10];
    inv[4]  = -m[4]*m[10]*m[15] + m[4]*m[11]*m[14] + m[8]*m[6]*m[15] - m[8]*m[7]*m[14] - m[12]*m[6]*m[11] + m[12]*m[7]*m[10];
    inv[8]  =  m[4]*m[9]*m[15]  - m[4]*m[11]*m[13] - m[8]*m[5]*m[15] + m[8]*m[7]*m[13] + m[12]*m[5]*m[11] - m[12]*m[7]*m[9];
    inv[12] = -m[4]*m[9]*m[14]  + m[4]*m[10]*m[13] + m[8]*m[5]*m[14] - m[8]*m[6]*m[13] - m[12]*m[5]*m[10] + m[12]*m[6]*m[9];
    inv[1]  = -m[1]*m[10]*m[15] + m[1]*m[11]*m[14] + m[9]*m[2]*m[15] - m[9]*m[3]*m[14] - m[13]*m[2]*m[11] + m[13]*m[3]*m[10];
    inv[5]  =  m[0]*m[10]*m[15] - m[0]*m[11]*m[14] - m[8]*m[2]*m[15] + m[8]*m[3]*m[14] + m[12]*m[2]*m[11] - m[12]*m[3]*m[10];
    inv[9]  = -m[0]*m[9]*m[15]  + m[0]*m[11]*m[13] + m[8]*m[1]*m[15] - m[8]*m[3]*m[13] - m[12]*m[1]*m[11] + m[12]*m[3]*m[9];
    inv[13] =  m[0]*m[9]*m[14]  - m[0]*m[10]*m[13] - m[8]*m[1]*m[14] + m[8]*m[2]*m[13] + m[12]*m[1]*m[10] - m[12]*m[2]*m[9];
    inv[2]  =  m[1]*m[6]*m[15]  - m[1]*m[7]*m[14]  - m[5]*m[2]*m[15] + m[5]*m[3]*m[14] + m[13]*m[2]*m[7]  - m[13]*m[3]*m[6];
    inv[6]  = -m[0]*m[6]*m[15]  + m[0]*m[7]*m[14]  + m[4]*m[2]*m[15] - m[4]*m[3]*m[14] - m[12]*m[2]*m[7]  + m[12]*m[3]*m[6];
    inv[10] =  m[0]*m[5]*m[15]  - m[0]*m[7]*m[13]  - m[4]*m[1]*m[15] + m[4]*m[3]*m[13] + m[12]*m[1]*m[7]  - m[12]*m[3]*m[5];
    inv[14] = -m[0]*m[5]*m[14]  + m[0]*m[6]*m[13]  + m[4]*m[1]*m[14] - m[4]*m[2]*m[13] - m[12]*m[1]*m[6]  + m[12]*m[2]*m[5];
    inv[3]  = -m[1]*m[6]*m[11]  + m[1]*m[7]*m[10]  + m[5]*m[2]*m[11] - m[5]*m[3]*m[10] - m[9]*m[2]*m[7]   + m[9]*m[3]*m[6];
    inv[7]  =  m[0]*m[6]*m[11]  - m[0]*m[7]*m[10]  - m[4]*m[2]*m[11] + m[4]*m[3]*m[10] + m[8]*m[2]*m[7]   - m[8]*m[3]*m[6];
    inv[11] = -m[0]*m[5]*m[11]  + m[0]*m[7]*m[9]   + m[4]*m[1]*m[11] - m[4]*m[3]*m[9]  - m[8]*m[1]*m[7]   + m[8]*m[3]*m[5];
    inv[15] =  m[0]*m[5]*m[10]  - m[0]*m[6]*m[9]   - m[4]*m[1]*m[10] + m[4]*m[2]*m[9]  + m[8]*m[1]*m[6]   - m[8]*m[2]*m[5];
    let det = m[0]*inv[0] + m[1]*inv[4] + m[2]*inv[8] + m[3]*inv[12];
    if (Math.abs(det) < 1e-8) return new Float32Array([1,0,0,0, 0,1,0,0, 0,0,1,0, 0,0,0,1]);
    det = 1 / det;
    for (let i = 0; i < 16; i++) inv[i] *= det;
    return inv;
  };

  function makeViewProj([eye, center, up], aspect) {
    const f = unit([center[0]-eye[0], center[1]-eye[1], center[2]-eye[2]]);
    let rRaw = cross(f, up);
    if (Math.hypot(rRaw[0], rRaw[1], rRaw[2]) < 1e-5) {
      const altUp = Math.abs(f[2]) < 0.9 ? [0, 0, 1] : [1, 0, 0];
      rRaw = cross(f, altUp);
    }
    const r = unit(rRaw);
    const u = cross(r, f);
    const v = new Float32Array([
      r[0], u[0], f[0], 0,
      r[1], u[1], f[1], 0,
      r[2], u[2], f[2], 0,
      -dot(r, eye), -dot(u, eye), -dot(f, eye), 1
    ]);
    const fovRad = ((env.fov || 50) * Math.PI) / 180;
    const t = 1 / Math.tan(fovRad * 0.5);
    const zn = Math.max(0.001, env.nearZ || 0.01);
    const zf = Math.max(zn + 1, env.farZ || 10000);
    const nf = zf / (zf - zn);
    const p = new Float32Array([
      t / Math.max(0.1, aspect), 0, 0, 0,
      0, t, 0, 0,
      0, 0, nf, 1,
      0, 0, -zn * nf, 0
    ]);
    return { view: v, proj: p, vp: mul4(p, v) };
  }

  function buildModelMatrix(origin, scale, angles) {
    const out = [];
    for (let i = 0; i < 3; i++) {
      const v = [0, 0, 0];
      v[i] = scale[i];
      for (let k = 0; k < 3; k++) {
        const a = angles[k] || 0;
        const j = (k + 1) % 3, l = (k + 2) % 3, c = Math.cos(a), s = Math.sin(a);
        const vj = c * v[j] - s * v[l], vl = s * v[j] + c * v[l];
        v[j] = vj; v[l] = vl;
      }
      out.push(v[0], v[1], v[2], 0);
    }
    return new Float32Array([...out, origin[0], origin[1], origin[2], 1]);
  }

  const fallback = {
    vertex: `
      attribute vec3 a_Position, a_Normal;
      attribute vec2 a_TexCoord;
      attribute vec4 a_BlendIndices, a_BlendWeights;
      uniform mat4 g_ModelMatrix, g_ViewProjectionMatrix;
      uniform int g_Skinned;
      uniform mat4 g_Bones[64];
      varying vec3 n, p;
      varying vec2 uv;
      void main() {
        vec4 pos = vec4(a_Position, 1.0);
        vec3 nrm = a_Normal;
        if (g_Skinned > 0) {
          mat4 skin = mat4(0.0);
          float wSum = 0.0;
          int b0 = clamp(int(a_BlendIndices.x + 0.5), 0, 63);
          int b1 = clamp(int(a_BlendIndices.y + 0.5), 0, 63);
          int b2 = clamp(int(a_BlendIndices.z + 0.5), 0, 63);
          int b3 = clamp(int(a_BlendIndices.w + 0.5), 0, 63);
          if (a_BlendWeights.x > 0.001) { skin += g_Bones[b0] * a_BlendWeights.x; wSum += a_BlendWeights.x; }
          if (a_BlendWeights.y > 0.001) { skin += g_Bones[b1] * a_BlendWeights.y; wSum += a_BlendWeights.y; }
          if (a_BlendWeights.z > 0.001) { skin += g_Bones[b2] * a_BlendWeights.z; wSum += a_BlendWeights.z; }
          if (a_BlendWeights.w > 0.001) { skin += g_Bones[b3] * a_BlendWeights.w; wSum += a_BlendWeights.w; }
          if (wSum > 0.001) {
            skin /= wSum;
            pos = skin * pos;
            nrm = mat3(skin) * nrm;
          }
        }
        vec4 w = g_ModelMatrix * pos;
        p = w.xyz;
        n = mat3(g_ModelMatrix) * nrm;
        uv = a_TexCoord;
        gl_Position = g_ViewProjectionMatrix * w;
      }`,
    fragment: `
      uniform sampler2D g_Texture0;
      uniform vec3 g_EyePosition, g_LightsPosition[4], g_LightAmbientColor, g_LightSkylightColor;
      uniform vec4 g_LightsColorRadius[4];
      varying vec3 n, p;
      varying vec2 uv;
      void main() {
        vec4 c = texture(g_Texture0, uv);
        if (c.a < 0.005) discard;
        if (length(n) > 0.01 && (g_LightsColorRadius[0].w > 0.0 || length(g_LightAmbientColor + g_LightSkylightColor) > 0.01)) {
          vec3 N = normalize(n);
          vec3 V = normalize(g_EyePosition - p);
          vec3 L = mix(g_LightAmbientColor, g_LightSkylightColor, N.y * 0.5 + 0.5);
          vec3 spec = vec3(0.0);
          for (int i = 0; i < 4; i++) {
            vec4 l = g_LightsColorRadius[i];
            if (l.w <= 0.0) continue;
            vec3 d = g_LightsPosition[i] - p;
            float dist = length(d);
            vec3 lDir = d / max(dist, 0.001);
            float att = l.w > 1e5 ? 1.0 : pow(max(1.0 - dist / max(l.w, 0.001), 0.0), 2.0);
            float ndl = max(dot(N, lDir), 0.0);
            L += l.rgb * ndl * att;
            vec3 H = normalize(lDir + V);
            spec += l.rgb * pow(max(dot(N, H), 0.0), 32.0) * 0.25 * att * ndl;
          }
          c.rgb = c.rgb * max(L, vec3(0.08)) + spec;
        }
        gl_FragColor = c;
      }`
  };

  const basic = shaderRt.compileProgram(fallback.vertex, fallback.fragment, null, true);
  let dirty = true;
  const videoTextures = [];

  function makeTexture(src, isVideo) {
    const t = g.createTexture();
    const rec = { tex: t, w: 1, h: 1, video: null };
    g.bindTexture(g.TEXTURE_2D, t);
    g.texParameteri(g.TEXTURE_2D, g.TEXTURE_WRAP_S, g.REPEAT);
    g.texParameteri(g.TEXTURE_2D, g.TEXTURE_WRAP_T, g.REPEAT);
    g.texParameteri(g.TEXTURE_2D, g.TEXTURE_MIN_FILTER, g.LINEAR);
    g.texParameteri(g.TEXTURE_2D, g.TEXTURE_MAG_FILTER, g.LINEAR);
    g.texImage2D(g.TEXTURE_2D, 0, g.RGBA, 1, 1, 0, g.RGBA, g.UNSIGNED_BYTE, new Uint8Array([255, 255, 255, 255]));
    if (!src) return rec;
    if (isVideo || /\.(mp4|webm|ogv)$/i.test(src)) {
      const v = document.createElement('video');
      v.src = src; v.autoplay = true; v.loop = true; v.muted = true; v.playsInline = true; v.style.display = 'none';
      document.body.appendChild(v);
      v.play().catch(() => {});
      rec.video = v;
      videoTextures.push(rec);
      return rec;
    }
    const img = new Image();
    img.onerror = () => {
      if (window.__feReportParity) window.__feReportParity('MODEL_3D', 'WARN', 'MODEL_TEX_LOAD_FAILED', '3D-Modell-Textur konnte nicht geladen werden.', null, null, src);
    };
    img.onload = () => {
      rec.w = img.naturalWidth || 1; rec.h = img.naturalHeight || 1;
      g.activeTexture(g.TEXTURE0);
      g.bindTexture(g.TEXTURE_2D, t);
      g.texImage2D(g.TEXTURE_2D, 0, g.RGBA, g.RGBA, g.UNSIGNED_BYTE, img);
      g.generateMipmap(g.TEXTURE_2D);
      g.texParameteri(g.TEXTURE_2D, g.TEXTURE_MIN_FILTER, g.LINEAR_MIPMAP_LINEAR);
      dirty = true;
    };
    img.src = src;
    return rec;
  }

  function makeBuffer(target, b64) {
    const bytes = Uint8Array.from(atob(b64), c => c.charCodeAt(0));
    const buf = g.createBuffer();
    g.bindBuffer(target, buf);
    g.bufferData(target, bytes, g.STATIC_DRAW);
    return { buf, len: bytes.length };
  }

  // 3D Skeletal Animator helper
  function initSkeleton3D(sk) {
    if (!sk || !sk.bones || !sk.bones.length) return null;
    const bones = sk.bones;
    const combined = [], invBind = [];
    const mMul = (a, b, out) => {
      const r = out || new Float32Array(16);
      for (let c = 0; c < 4; c++) {
        const b0=b[c*4], b1=b[c*4+1], b2=b[c*4+2], b3=b[c*4+3];
        r[c*4]   = a[0]*b0+a[4]*b1+a[8]*b2+a[12]*b3;
        r[c*4+1] = a[1]*b0+a[5]*b1+a[9]*b2+a[13]*b3;
        r[c*4+2] = a[2]*b0+a[6]*b1+a[10]*b2+a[14]*b3;
        r[c*4+3] = a[3]*b0+a[7]*b1+a[11]*b2+a[15]*b3;
      }
      return r;
    };
    for (let i = 0; i < bones.length; i++) {
      const bm = new Float32Array(bones[i].mat);
      const p = bones[i].parent;
      combined[i] = (p >= 0 && p < i) ? mMul(combined[p], bm) : bm;
      invBind[i] = inv4(combined[i]);
    }
    const animMap = new Map();
    for (const a of (sk.anims || [])) animMap.set(a.id, a);
    const layers = (sk.animLayers || []).map(al => ({ al, anim: animMap.get(al.animId) || null, curTime: 0 }));
    const flatPalette = new Float32Array(64 * 16);
    for (let i = 0; i < 64; i++) { flatPalette[i*16]=1; flatPalette[i*16+5]=1; flatPalette[i*16+10]=1; flatPalette[i*16+15]=1; }
    return {
      bones, invBind, layers, flatPalette,
      worldMats: bones.map(() => new Float32Array(16)),
      skinMats: bones.map(() => new Float32Array(16)),
      mMul
    };
  }

  function eulerMat4(tx, ty, tz, ex, ey, ez, sx, sy, sz, out) {
    const cx=Math.cos(ex*0.5), srx=Math.sin(ex*0.5), cy=Math.cos(ey*0.5), sry=Math.sin(ey*0.5), cz=Math.cos(ez*0.5), srz=Math.sin(ez*0.5);
    const x=srx*cy*cz-cx*sry*srz, y=cx*sry*cz+srx*cy*srz, z=cx*cy*srz-srx*sry*cz, w=cx*cy*cz+srx*sry*srz;
    const x2=x+x, y2=y+y, z2=z+z, xx=x*x2, xy=x*y2, xz=x*z2, yy=y*y2, yz=y*z2, zz=z*z2, wx=w*x2, wy=w*y2, wz=w*z2;
    const o = out || new Float32Array(16);
    o[0]=(1-(yy+zz))*sx; o[1]=(xy+wz)*sx; o[2]=(xz-wy)*sx; o[3]=0;
    o[4]=(xy-wz)*sy; o[5]=(1-(xx+zz))*sy; o[6]=(yz+wx)*sy; o[7]=0;
    o[8]=(xz+wy)*sz; o[9]=(yz-wx)*sz; o[10]=(1-(xx+yy))*sz; o[11]=0;
    o[12]=tx; o[13]=ty; o[14]=tz; o[15]=1;
    return o;
  }

  const tmpLocalBone = new Float32Array(16);
  function updateSkeleton3D(skRt, dt) {
    for (const l of skRt.layers) {
      if (!l.anim) continue;
      l.curTime += dt * (l.al.rate ?? 1);
      const fps = l.anim.fps || 30, len = Math.max(1, l.anim.length || 1), maxT = len / fps;
      const c = l.anim.mode === 'single' ? Math.min(maxT - 1e-4, Math.max(0, l.curTime))
        : (l.anim.mode === 'mirror' ? (((l.curTime % (maxT * 2)) + maxT * 2) % (maxT * 2)) : (((l.curTime % maxT) + maxT) % maxT));
      let f = c * fps;
      if (l.anim.mode === 'mirror' && f >= len) f = (len * 2) - f;
      l.fa = Math.min(len - 1, Math.floor(f));
      l.fb = Math.min(len - 1, l.fa + 1);
      l.ft = f - Math.floor(f);
    }
    const count = Math.min(64, skRt.bones.length);
    for (let i = 0; i < count; i++) {
      const b = skRt.bones[i];
      const active = skRt.layers.find(l => l.anim && l.al.visible && l.anim.boneFrames[i]?.length >= 9);
      if (active) {
        const bf = active.anim.boneFrames[i];
        const maxF = Math.floor(bf.length / 9) - 1;
        const ia = Math.min(active.fa, maxF) * 9, ib = Math.min(active.fb, maxF) * 9, t = active.ft, omt = 1 - t;
        eulerMat4(
          bf[ia]*omt+bf[ib]*t, bf[ia+1]*omt+bf[ib+1]*t, bf[ia+2]*omt+bf[ib+2]*t,
          bf[ia+3]*omt+bf[ib+3]*t, bf[ia+4]*omt+bf[ib+4]*t, bf[ia+5]*omt+bf[ib+5]*t,
          bf[ia+6]*omt+bf[ib+6]*t, bf[ia+7]*omt+bf[ib+7]*t, bf[ia+8]*omt+bf[ib+8]*t,
          tmpLocalBone
        );
      } else {
        tmpLocalBone.set(b.mat);
      }
      if (b.parent >= 0 && b.parent < i) skRt.mMul(skRt.worldMats[b.parent], tmpLocalBone, skRt.worldMats[i]);
      else skRt.worldMats[i].set(tmpLocalBone);
      skRt.mMul(skRt.worldMats[i], skRt.invBind[i], skRt.skinMats[i]);
      skRt.flatPalette.set(skRt.skinMats[i], i * 16);
    }
  }

  function setupShaderPass(s, baseTexSrc, isVideo) {
    let p = basic;
    if (s) {
      try { p = shaderRt.compileProgram(s.vertex, s.fragment, s.pass, true); }
      catch (e) {
        console.warn('3D shader fallback:', e.message);
        if (window.__feReportParity) window.__feReportParity('MODEL_3D', 'ERROR', 'MODEL_SHADER_FALLBACK', 'Original-3D-Shader fehlgeschlagen — Fallback auf Basis-3D-Shader.', e && e.message ? e.message : String(e), baseTexSrc || null);
      }
    }
    const cache = new Map();
    const loc = k => { if (!cache.has(k)) cache.set(k, g.getUniformLocation(p, k)); return cache.get(k); };
    g.useProgram(p);
    for (let i = 0; i < 8; i++) g.uniform1i(loc('g_Texture' + i), i);
    if (s && p !== basic) shaderRt.applyAnnotatedUniforms(p, loc, s.vertex, s.fragment, s.values, s.pass);
    const textures = [makeTexture(baseTexSrc, isVideo), ...(s?.extra || []).map(x => x ? makeTexture('assets/' + x, false) : null)];
    return { s, p, loc, textures, isOriginal: p !== basic };
  }

  const parts = scene.meshes.map(m => {
    const passSpecs = m.shader ? [m.shader, ...(m.shader.extraPasses || [])] : [null];
    const passes = passSpecs.map(ps => setupShaderPass(ps, m.texture, m.isVideo));

    const vao = g.createVertexArray();
    g.bindVertexArray(vao);
    makeBuffer(g.ARRAY_BUFFER, m.vertices);
    const idxBuf = makeBuffer(g.ELEMENT_ARRAY_BUFFER, m.indices);
    const count = idxBuf.len / 2;

    const skinned = (m.format & 0x01800000) !== 0 || m.stride === 52 || m.stride === 64 || m.stride === 80;
    if (m.stride === 52) {
      // pos3(0), bi4(12), bw4(28), uv2(44)
      g.enableVertexAttribArray(0); g.vertexAttribPointer(0, 3, g.FLOAT, false, 52, 0);
      g.enableVertexAttribArray(5); g.vertexAttribPointer(5, 4, g.UNSIGNED_INT, false, 52, 12);
      g.enableVertexAttribArray(6); g.vertexAttribPointer(6, 4, g.FLOAT, false, 52, 28);
      g.enableVertexAttribArray(1); g.vertexAttribPointer(1, 2, g.FLOAT, false, 52, 44);
    } else if (m.stride === 80) {
      // pos3(0), norm3(12), tan4(24), bi4(40), bw4(56), uv2(72)
      g.enableVertexAttribArray(0); g.vertexAttribPointer(0, 3, g.FLOAT, false, 80, 0);
      g.enableVertexAttribArray(2); g.vertexAttribPointer(2, 3, g.FLOAT, false, 80, 12);
      g.enableVertexAttribArray(3); g.vertexAttribPointer(3, 4, g.FLOAT, false, 80, 24);
      g.enableVertexAttribArray(5); g.vertexAttribPointer(5, 4, g.UNSIGNED_INT, false, 80, 40);
      g.enableVertexAttribArray(6); g.vertexAttribPointer(6, 4, g.FLOAT, false, 80, 56);
      g.enableVertexAttribArray(1); g.vertexAttribPointer(1, 2, g.FLOAT, false, 80, 72);
    } else if (m.stride === 64) {
      // pos3(0), norm3(12), bi4(24), bw4(40), uv2(56)
      g.enableVertexAttribArray(0); g.vertexAttribPointer(0, 3, g.FLOAT, false, 64, 0);
      g.enableVertexAttribArray(2); g.vertexAttribPointer(2, 3, g.FLOAT, false, 64, 12);
      g.enableVertexAttribArray(5); g.vertexAttribPointer(5, 4, g.UNSIGNED_INT, false, 64, 24);
      g.enableVertexAttribArray(6); g.vertexAttribPointer(6, 4, g.FLOAT, false, 64, 40);
      g.enableVertexAttribArray(1); g.vertexAttribPointer(1, 2, g.FLOAT, false, 64, 56);
    } else {
      for (const [i, n, offset] of [[0, 3, 0], [1, 2, m.stride === 56 ? 40 : m.stride - 8], [2, 3, 12], [3, 4, 24], [4, 4, 40]]) {
        if (offset < 0 || offset + 4 * n > m.stride || (i === 3 && m.stride < 48)) continue;
        g.enableVertexAttribArray(i);
        g.vertexAttribPointer(i, n, g.FLOAT, false, m.stride, offset);
      }
    }

    const skelRt = m.skeleton ? initSkeleton3D(m.skeleton) : null;
    return { m, passes, vao, count, staticMatrix: buildModelMatrix(m.origin, m.scale, m.angles), skelRt, skinned: skinned && !!skelRt };
  });

  canvas.dataset.originalShaders = String(parts.filter(pt => pt.passes.some(ps => ps.isOriginal)).length);
  const animated = duration > 0 || videoTextures.length > 0 || !!scene.parallax || !!scene.cameraShake ||
    parts.some(pt => pt.skelRt || pt.m.nodeId != null || pt.passes.some(ps =>
      ps.loc('g_Time') !== null || ps.loc('g_AudioSpectrum16Left[0]') !== null ||
      ps.loc('g_AudioSpectrum32Left[0]') !== null || ps.loc('g_AudioSpectrum64Left[0]') !== null));

  let start, lastTime;
  return (time, mouseNx, mouseNy, audio128) => {
    start ??= time;
    const dt = lastTime != null ? Math.min(0.05, Math.max(0.001, time - lastTime)) : 0.016;
    lastTime = time;
    const elapsed = time - start;
    const w = Math.max(1, Math.round(innerWidth * devicePixelRatio));
    const h = Math.max(1, Math.round(innerHeight * devicePixelRatio));
    if (canvas.width !== w || canvas.height !== h) { canvas.width = w; canvas.height = h; dirty = true; }
    if (!animated && !dirty) return;
    dirty = false;

    // Upload live video textures
    for (const vt of videoTextures) {
      if (vt.video && vt.video.readyState >= 2) {
        vt.w = vt.video.videoWidth || 1; vt.h = vt.video.videoHeight || 1;
        g.activeTexture(g.TEXTURE0);
        g.bindTexture(g.TEXTURE_2D, vt.tex);
        g.texImage2D(g.TEXTURE_2D, 0, g.RGBA, g.RGBA, g.UNSIGNED_BYTE, vt.video);
      }
    }

    const rawPose = camera(elapsed);
    const eye = [...rawPose[0]], center = [...rawPose[1]], up = [...rawPose[2]];
    if (scene.parallax) {
      const pa = (scene.parallaxAmount ?? 0.5) * 0.25;
      const px = ((mouseNx ?? 0.5) - 0.5) * 2 * pa;
      const py = ((mouseNy ?? 0.5) - 0.5) * 2 * pa;
      eye[0] += px; eye[1] -= py;
    }
    if (scene.cameraShake) {
      const spd = scene.cameraShakeSpeed ?? 1, amp = (scene.cameraShakeAmplitude ?? 0.5) * 0.05;
      eye[0] += Math.sin(elapsed * spd * 1.3) * amp;
      eye[1] += Math.cos(elapsed * spd * 1.1) * amp;
    }

    const { view, proj, vp } = makeViewProj([eye, center, up], w / h);
    const nowD = new Date();
    const daytime = (nowD.getHours() * 3600 + nowD.getMinutes() * 60 + nowD.getSeconds()) / 86400;

    g.viewport(0, 0, w, h);
    g.depthMask(true);
    g.clearColor(0, 0, 0, 0);
    g.clear(g.COLOR_BUFFER_BIT | g.DEPTH_BUFFER_BIT);
    g.enable(g.BLEND);

    for (const pt of parts) {
      if (pt.skelRt) updateSkeleton3D(pt.skelRt, dt);

      let matrix = pt.staticMatrix;
      if (pt.m.nodeId != null && typeof getNodeTransform3D === 'function') {
        const nt = getNodeTransform3D(pt.m.nodeId, elapsed);
        if (nt) {
          if (!nt.vis || nt.alpha <= 0.005) continue;
          matrix = buildModelMatrix(nt.origin, nt.scale, nt.angles);
        }
      }
      const mvp = mul4(vp, matrix);
      const modelInv = inv4(matrix);
      const mvpInv = inv4(mvp);

      g.bindVertexArray(pt.vao);
      for (const ps of pt.passes) {
        const { p, loc, textures } = ps;
        const pass = ps.s?.pass;
        g.useProgram(p);

        const blend = (pass?.blending || pt.m.blend || 'normal').toLowerCase();
        if (blend === 'opaque') { g.disable(g.BLEND); }
        else {
          g.enable(g.BLEND);
          g.blendEquation(g.FUNC_ADD);
          if (blend === 'additive' || blend === 'lighter' || blend === 'add')
            g.blendFuncSeparate(g.SRC_ALPHA, g.ONE, g.ONE, g.ONE_MINUS_SRC_ALPHA);
          else if (blend === 'screen')
            g.blendFuncSeparate(g.ONE, g.ONE_MINUS_SRC_COLOR, g.ONE, g.ONE_MINUS_SRC_ALPHA);
          else if (blend === 'multiply')
            g.blendFuncSeparate(g.DST_COLOR, g.ONE_MINUS_SRC_ALPHA, g.ONE, g.ONE_MINUS_SRC_ALPHA);
          else
            g.blendFuncSeparate(g.SRC_ALPHA, g.ONE_MINUS_SRC_ALPHA, g.ONE, g.ONE_MINUS_SRC_ALPHA);
        }

        const cull = (pass?.cullmode || 'nocull').toLowerCase();
        if (cull === 'nocull' || cull === 'none') g.disable(g.CULL_FACE);
        else { g.enable(g.CULL_FACE); g.cullFace(cull === 'ccw' ? g.FRONT : g.BACK); }

        if (pass?.depthtest === 'disabled') g.disable(g.DEPTH_TEST); else g.enable(g.DEPTH_TEST);
        const add = blend === 'additive' || blend === 'lighter' || blend === 'add';
        g.depthMask(pass?.depthwrite !== 'disabled' && !add);

        g.uniformMatrix4fv(loc('g_ModelMatrix'), false, matrix);
        g.uniformMatrix4fv(loc('g_ModelMatrixInverse'), false, modelInv);
        g.uniformMatrix4fv(loc('g_ViewMatrix'), false, view);
        g.uniformMatrix4fv(loc('g_ProjectionMatrix'), false, proj);
        g.uniformMatrix4fv(loc('g_ViewProjectionMatrix'), false, vp);
        g.uniformMatrix4fv(loc('g_ModelViewProjectionMatrix'), false, mvp);
        g.uniformMatrix4fv(loc('g_ModelViewProjectionMatrixInverse'), false, mvpInv);
        g.uniform1f(loc('g_Time'), elapsed);
        g.uniform1f(loc('g_Frametime'), dt);
        g.uniform1f(loc('g_Daytime'), daytime);
        g.uniform3f(loc('g_Screen'), w, h, w / h);
        g.uniform2f(loc('g_PointerPosition'), mouseNx ?? 0.5, 1 - (mouseNy ?? 0.5));
        g.uniform3fv(loc('g_EyePosition'), eye);
        g.uniform3fv(loc('g_LightAmbientColor'), env.ambient);
        g.uniform3fv(loc('g_LightSkylightColor'), env.sky);

        if (pt.skinned && pt.skelRt) {
          g.uniform1i(loc('g_Skinned'), 1);
          const boneSlot = loc('g_Bones[0]');
          if (boneSlot !== null) g.uniformMatrix4fv(boneSlot, false, pt.skelRt.flatPalette);
        } else {
          g.uniform1i(loc('g_Skinned'), 0);
        }

        (env.lights || []).forEach((l, i) => {
          let lpos = l.position;
          if (l.nodeId != null && typeof getNodeTransform3D === 'function') {
            const lt = getNodeTransform3D(l.nodeId, elapsed);
            if (lt) lpos = lt.origin;
          }
          g.uniform3fv(loc('g_LightsPosition[' + i + ']'), lpos);
          g.uniform4fv(loc('g_LightsColorRadius[' + i + ']'), l.colorRadius);
          g.uniform3f(loc('g_LightsColorPremultiplied[' + i + ']'), l.colorRadius[0], l.colorRadius[1], l.colorRadius[2]);
        });

        for (let i = 0; i < 8; i++) {
          const tRec = textures[i] || textures[0];
          g.activeTexture(g.TEXTURE0 + i);
          g.bindTexture(g.TEXTURE_2D, tRec.tex);
          g.uniform4f(loc('g_Texture' + i + 'Resolution'), tRec.w, tRec.h, tRec.w, tRec.h);
        }

        shaderRt.bindAudioUniforms(loc, audio128);
        g.drawElements(g.TRIANGLES, pt.count, g.UNSIGNED_SHORT, 0);
      }
    }
  };
}
""";
}
