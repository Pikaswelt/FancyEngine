using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace FancyEngine;

public static partial class SceneWallpaper
{
    static readonly Regex ShaderIncludeRx = new(@"^\s*#include\s+[""<]([^"">]+)["">].*$", RegexOptions.Multiline | RegexOptions.Compiled);

    sealed class CustomEffectFboSpec
    {
        public string Name { get; set; } = "";
        public double Scale { get; set; } = 1.0;
    }

    sealed class CustomEffectBindSpec
    {
        public string Name { get; set; } = "";
        public int Index { get; set; }
    }

    sealed class CustomShaderPassSpec
    {
        public string Vertex { get; set; } = "";
        public string Fragment { get; set; } = "";
        public string? Target { get; set; }
        public List<CustomEffectBindSpec>? Binds { get; set; }
        public Dictionary<string, int>? Combos { get; set; }
        public Dictionary<string, string>? Values { get; set; }
        public List<string?>? Textures { get; set; }
        public string Blending { get; set; } = "normal";
        public string CullMode { get; set; } = "nocull";
        public string DepthTest { get; set; } = "disabled";
        public string DepthWrite { get; set; } = "disabled";
        public bool CopyBackground { get; set; }
    }

    sealed class CustomEffectPipelineSpec
    {
        public string Name { get; set; } = "";
        public List<CustomEffectFboSpec> Fbos { get; set; } = new();
        public List<CustomShaderPassSpec> Passes { get; set; } = new();
    }

    // ---------- Built-in Wallpaper Engine Standard Shader Headers (Standalone Fallback) ----------
    static readonly Dictionary<string, string> BuiltInWeHeaders = new(StringComparer.OrdinalIgnoreCase)
    {
        ["common.h"] = """
            #ifndef M_PI
            #define M_PI 3.14159265358979323846
            #endif
            #ifndef M_PI_2
            #define M_PI_2 6.28318530717958647692
            #endif
            #define CAST2 vec2
            #define CAST3 vec3
            #define CAST4 vec4
            #define CAST3X3 mat3
            #define CAST4X4 mat4
            float greyscale(vec3 c) { return dot(c, vec3(0.299, 0.587, 0.114)); }
            vec2 rotateVec2(vec2 v, float r) { float c = cos(r), s = sin(r); return vec2(v.x * c - v.y * s, v.x * s + v.y * c); }
            vec3 rgb2hsv(vec3 c) {
              vec4 K = vec4(0.0, -1.0/3.0, 2.0/3.0, -1.0);
              vec4 p = mix(vec4(c.bg, K.wz), vec4(c.gb, K.xy), step(c.b, c.g));
              vec4 q = mix(vec4(p.xyw, c.r), vec4(c.r, p.yzx), step(p.x, c.r));
              float d = q.x - min(q.w, q.y);
              float e = 1.0e-10;
              return vec3(abs(q.z + (q.w - q.y) / (6.0 * d + e)), d / (q.x + e), q.x);
            }
            vec3 hsv2rgb(vec3 c) {
              vec4 K = vec4(1.0, 2.0/3.0, 1.0/3.0, 3.0);
              vec3 p = abs(fract(c.xxx + K.xyz) * 6.0 - K.www);
              return c.z * mix(K.xxx, clamp(p - K.xxx, 0.0, 1.0), c.y);
            }
            float max3(vec3 v) { return max(max(v.x, v.y), v.z); }
            float min3(vec3 v) { return min(min(v.x, v.y), v.z); }
            """,
        ["common_blending.h"] = """
            vec3 ApplyBlending(int mode, vec3 base, vec3 top, float opacity) {
              vec3 r = top;
              if (mode == 1) r = min(base, top); // darken
              else if (mode == 2) r = base * top; // multiply
              else if (mode == 3) r = 1.0 - min(vec3(1.0), (1.0 - base) / max(top, vec3(0.0001))); // color burn
              else if (mode == 4) r = max(vec3(0.0), base + top - 1.0); // linear burn
              else if (mode == 5) r = (dot(base, vec3(0.299,0.587,0.114)) < dot(top, vec3(0.299,0.587,0.114))) ? base : top; // darker color
              else if (mode == 6) r = max(base, top); // lighten
              else if (mode == 7) r = 1.0 - (1.0 - base) * (1.0 - top); // screen
              else if (mode == 8) r = min(vec3(1.0), base / max(vec3(0.0001), 1.0 - top)); // color dodge
              else if (mode == 9) r = min(vec3(1.0), base + top); // linear dodge / add
              else if (mode == 10) r = (dot(base, vec3(0.299,0.587,0.114)) > dot(top, vec3(0.299,0.587,0.114))) ? base : top; // lighter color
              else if (mode == 11) r = mix(2.0 * base * top, 1.0 - 2.0 * (1.0 - base) * (1.0 - top), step(0.5, base)); // overlay
              else if (mode == 12) r = (1.0 - 2.0 * top) * base * base + 2.0 * top * base; // soft light
              else if (mode == 13) r = mix(2.0 * base * top, 1.0 - 2.0 * (1.0 - base) * (1.0 - top), step(0.5, top)); // hard light
              else if (mode == 14) r = mix(1.0 - (1.0 - base) / max(2.0 * top, vec3(0.0001)), base / max(2.0 * (1.0 - top), vec3(0.0001)), step(0.5, top)); // vivid light
              else if (mode == 15) r = clamp(base + 2.0 * top - 1.0, 0.0, 1.0); // linear light
              else if (mode == 16) r = mix(min(base, 2.0 * top), max(base, 2.0 * (top - 0.5)), step(0.5, top)); // pin light
              else if (mode == 17) r = step(1.0, base + top); // hard mix
              else if (mode == 18) r = abs(base - top); // difference
              else if (mode == 19) r = base + top - 2.0 * base * top; // exclusion
              else if (mode == 20) r = max(vec3(0.0), base - top); // subtract
              else if (mode == 21) r = min(vec3(1.0), base / max(top, vec3(0.0001))); // divide
              else if (mode == 31) r = base + top; // additive unclamped
              return mix(base, r, opacity);
            }
            """,
        ["common_vertex.h"] = """
            mat3 BuildTangentSpace(mat3 m, vec3 n, vec4 t) {
              vec3 N = normalize(m * n);
              vec3 T = normalize(m * t.xyz);
              return mat3(T, cross(N, T) * t.w, N);
            }
            """,
        ["common_fragment.h"] = """
            float ComputeMaterialSpecularPower(float rough, float metal) { return mix(128.0, 2.0, clamp(rough, 0.0, 1.0)); }
            float ComputeMaterialSpecularStrength(float rough, float metal) { return mix(0.04, 1.0, metal) * (1.0 - rough); }
            vec3 DecompressNormal(vec4 c) {
              #if defined(TEX1FORMAT) && (TEX1FORMAT == 8)
                vec2 xy = c.rg * 2.0 - 1.0;
              #else
                vec2 xy = c.ag * 2.0 - 1.0;
              #endif
              return normalize(vec3(xy, sqrt(max(0.0, 1.0 - dot(xy, xy)))));
            }
            vec3 DecompressNormalWithMask(vec4 c) { return DecompressNormal(c); }
            vec3 ComputeLightSpecular(vec3 n, vec3 d, vec3 rgb, float radius, vec3 v, float power, float strength, float wrap, float metal, inout vec3 spec) {
              if (radius <= 0.0) return vec3(0.0);
              float dist = length(d);
              vec3 l = d / max(dist, 0.0001);
              float falloff = pow(max(0.0, 1.0 - dist / radius), 2.0);
              float diffuse = max(0.0, mix(dot(n, l), dot(n, l) * 0.5 + 0.5, wrap));
              spec += rgb * falloff * strength * pow(max(0.0, dot(n, normalize(l + v))), max(1.0, power));
              return rgb * falloff * diffuse * (1.0 - metal);
            }
            """,
        ["common_pbr.h"] = "",
        ["common_pbr_2.h"] = "",
        ["common_particles.h"] = "",
        ["common_foliage.h"] = "",
        ["common_parallax.h"] = "",
        ["common_blur.h"] = "",
        ["common_shadows.h"] = ""
    };

    static string ResolveShaderIncludes(string source, SceneVfs vfs, HashSet<string>? visited = null, int depth = 0)
    {
        if (string.IsNullOrEmpty(source) || depth > 14) return source;
        visited ??= new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        return ShaderIncludeRx.Replace(source, match =>
        {
            var inc = match.Groups[1].Value.Trim().Replace('\\', '/');
            var fileOnly = System.IO.Path.GetFileName(inc);
            if (!visited.Add(inc) && !visited.Add(fileOnly))
                return "";

            byte[]? bytes = vfs.TryReadAny(new[]
            {
                inc,
                "shaders/" + inc,
                "shaders/" + fileOnly,
                "shaders/effects/" + inc,
                "shaders/effects/" + fileOnly
            });

            if (bytes != null && bytes.Length > 0)
            {
                var incSrc = Encoding.UTF8.GetString(bytes);
                return "\n// begin include " + inc + "\n" + ResolveShaderIncludes(incSrc, vfs, visited, depth + 1) + "\n// end include " + inc + "\n";
            }

            if (BuiltInWeHeaders.TryGetValue(fileOnly, out var builtin))
                return "\n// builtin include " + fileOnly + "\n" + builtin + "\n";

            ParityLog.RecordImport("WARN", "SHADER", "SHADER_INCLUDE_MISSING", $"Shader-#include '{inc}' nicht gefunden — kann Kompilierfehler verursachen.", sourceRef: inc);
            return "// unresolved include: " + inc;
        });
    }

    static CustomShaderPassSpec? ReadMaterialShaderPass(
        JsonElement pass,
        SceneVfs vfs,
        Dictionary<string, JsonElement> userProps,
        Func<string?, Rg88Mode, DecodedTex?> extractTex,
        JsonElement? overridePass = null,
        JsonElement? effectDefaultPass = null)
    {
        var shaderName = ReadRawStringProp(pass, "shader");
        if (string.IsNullOrEmpty(shaderName)) return null;

        var vertBytes = vfs.TryReadAny(new[] { "shaders/" + shaderName + ".vert", shaderName + ".vert" });
        var fragBytes = vfs.TryReadAny(new[] { "shaders/" + shaderName + ".frag", shaderName + ".frag" });
        if (vertBytes == null || fragBytes == null)
        {
            var missing = vertBytes == null && fragBytes == null ? ".vert/.frag" : (vertBytes == null ? ".vert" : ".frag");
            ParityLog.RecordImport("WARN", "SHADER", "SHADER_SOURCE_MISSING", $"Original-Shader '{shaderName}' ({missing}) nicht im PKG oder WE-Assets gefunden.", sourceRef: shaderName);
            return null;
        }

        var vert = ResolveShaderIncludes(Encoding.UTF8.GetString(vertBytes), vfs);
        var frag = ResolveShaderIncludes(Encoding.UTF8.GetString(fragBytes), vfs);

        var combos = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var textures = new List<string?>();
        bool copyBg = false;

        void MergeFrom(JsonElement p)
        {
            if (p.ValueKind != JsonValueKind.Object) return;
            if (p.TryGetProperty("combos", out var cObj) && cObj.ValueKind == JsonValueKind.Object)
            {
                foreach (var c in cObj.EnumerateObject())
                {
                    if (TryResolvePropNumber(c.Value, userProps, out var n))
                        combos[c.Name.ToUpperInvariant()] = (int)Math.Round(n);
                }
            }
            if (p.TryGetProperty("constantshadervalues", out var cv) && cv.ValueKind == JsonValueKind.Object)
            {
                foreach (var u in cv.EnumerateObject())
                {
                    var r = ResolveUserElement(u.Value, userProps);
                    values[u.Name] = r.ValueKind == JsonValueKind.String ? (r.GetString() ?? "") : r.ToString();
                }
            }
            if (p.TryGetProperty("usershadervalues", out var uv) && uv.ValueKind == JsonValueKind.Object)
            {
                foreach (var u in uv.EnumerateObject())
                {
                    if (u.Value.ValueKind == JsonValueKind.String && userProps.TryGetValue(u.Name, out var val))
                        values[u.Value.GetString()!] = val.ValueKind == JsonValueKind.String ? (val.GetString() ?? "") : val.ToString();
                }
            }
            if (p.TryGetProperty("textures", out var tArr) && tArr.ValueKind == JsonValueKind.Array)
            {
                int slot = 0;
                foreach (var tEl in tArr.EnumerateArray())
                {
                    while (textures.Count <= slot) textures.Add(null);
                    var tRef = ResolvePropString(tEl, userProps);
                    if (!string.IsNullOrWhiteSpace(tRef))
                    {
                        if (tRef.StartsWith("_rt_", StringComparison.OrdinalIgnoreCase))
                        {
                            textures[slot] = tRef;
                            if (tRef.Equals("_rt_FullFrameBuffer", StringComparison.OrdinalIgnoreCase))
                                copyBg = true;
                        }
                        else
                        {
                            var tl = tRef.ToLowerInvariant();
                            var mode = tl.Contains("flow") || tl.Contains("normal") ? Rg88Mode.FlowMap
                                : (tl.Contains("mask") ? Rg88Mode.Mask : Rg88Mode.Sprite);
                            var dec = extractTex(tRef, mode);
                            if (dec != null) textures[slot] = "assets/" + dec.FileName;
                        }
                    }
                    slot++;
                    if (slot >= 8) break;
                }
            }
        }

        MergeFrom(pass);
        if (effectDefaultPass.HasValue) MergeFrom(effectDefaultPass.Value);
        if (overridePass.HasValue) MergeFrom(overridePass.Value);

        string? PickPassStr(string key) =>
            (overridePass.HasValue ? ReadRawStringProp(overridePass.Value, key) : null) ??
            (effectDefaultPass.HasValue ? ReadRawStringProp(effectDefaultPass.Value, key) : null) ??
            ReadRawStringProp(pass, key);

        string blending = (PickPassStr("blending") ?? "normal").ToLowerInvariant();
        string cull = (PickPassStr("cullmode") ?? "nocull").ToLowerInvariant();
        string dtest = (PickPassStr("depthtest") ?? "disabled").ToLowerInvariant();
        string dwrite = (PickPassStr("depthwrite") ?? "disabled").ToLowerInvariant();

        return new CustomShaderPassSpec
        {
            Vertex = vert,
            Fragment = frag,
            Combos = combos.Count > 0 ? combos : null,
            Values = values.Count > 0 ? values : null,
            Textures = textures.Count > 0 ? textures : null,
            Blending = blending,
            CullMode = cull,
            DepthTest = dtest,
            DepthWrite = dwrite,
            CopyBackground = copyBg
        };
    }

    static CustomEffectPipelineSpec? TryReadCustomEffectPipeline(
        JsonElement ef,
        string fileRaw,
        SceneVfs vfs,
        Dictionary<string, JsonElement> userProps,
        Func<string?, Rg88Mode, DecodedTex?> extractTex)
    {
        if (string.IsNullOrWhiteSpace(fileRaw)) return null;
        var efBytes = vfs.TryReadAny(BuildAssetPathCandidates(fileRaw, "effects", [".json"]));
        if (efBytes == null)
        {
            ParityLog.RecordImport("WARN", "SHADER", "EFFECT_JSON_MISSING", "Effekt-Definition (effect.json) nicht im PKG oder WE-Assets gefunden.", sourceRef: fileRaw);
            return null;
        }

        var jsonOpts = new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };
        try
        {
            using var efDoc = JsonDocument.Parse(efBytes, jsonOpts);
            var efRoot = efDoc.RootElement;
            if (!efRoot.TryGetProperty("passes", out var defPasses) || defPasses.ValueKind != JsonValueKind.Array || defPasses.GetArrayLength() == 0)
                return null;

            var pipeline = new CustomEffectPipelineSpec { Name = ReadRawStringProp(efRoot, "name") ?? fileRaw };

            if (efRoot.TryGetProperty("fbos", out var fbosEl) && fbosEl.ValueKind == JsonValueKind.Array)
            {
                foreach (var f in fbosEl.EnumerateArray())
                {
                    if (f.ValueKind != JsonValueKind.Object) continue;
                    var fn = ReadRawStringProp(f, "name");
                    if (string.IsNullOrWhiteSpace(fn)) continue;
                    double sc = Math.Clamp(ReadNumberProp(f, "scale", userProps, 1.0), 0.25, 16.0);
                    pipeline.Fbos.Add(new CustomEffectFboSpec { Name = fn, Scale = sc });
                }
            }

            var instPasses = new List<JsonElement>();
            if (ef.TryGetProperty("passes", out var ipArr) && ipArr.ValueKind == JsonValueKind.Array)
                foreach (var ip in ipArr.EnumerateArray()) instPasses.Add(ip);

            int pIdx = 0;
            foreach (var dp in defPasses.EnumerateArray())
            {
                if (dp.ValueKind != JsonValueKind.Object) { pIdx++; continue; }
                var matPath = ReadRawStringProp(dp, "material");
                if (string.IsNullOrWhiteSpace(matPath)) { pIdx++; continue; }

                var mBytes = vfs.TryReadAny(BuildAssetPathCandidates(matPath, "materials", [".json"]));
                if (mBytes == null)
                {
                    ParityLog.RecordImport("WARN", "SHADER", "MATERIAL_JSON_MISSING", "Effekt-Pass-Material nicht gefunden.", sourceRef: matPath);
                    pIdx++;
                    continue;
                }

                using var mDoc = JsonDocument.Parse(mBytes, jsonOpts);
                if (!mDoc.RootElement.TryGetProperty("passes", out var mPasses) || mPasses.ValueKind != JsonValueKind.Array || mPasses.GetArrayLength() == 0)
                {
                    pIdx++;
                    continue;
                }

                JsonElement? instOverride = pIdx < instPasses.Count ? instPasses[pIdx] : null;
                var shaderPass = ReadMaterialShaderPass(mPasses[0], vfs, userProps, extractTex, instOverride, dp);
                if (shaderPass == null)
                {
                    // If ANY pass is missing its shader source, abort custom pipeline so built-in fallback runs cleanly
                    return null;
                }

                // Also merge pass-level constantshadervalues/combos from effect.json & top-level ef
                if (ef.TryGetProperty("constantshadervalues", out var topCv) && topCv.ValueKind == JsonValueKind.Object)
                {
                    shaderPass.Values ??= new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    foreach (var u in topCv.EnumerateObject())
                    {
                        var r = ResolveUserElement(u.Value, userProps);
                        shaderPass.Values[u.Name] = r.ValueKind == JsonValueKind.String ? (r.GetString() ?? "") : r.ToString();
                    }
                }

                shaderPass.Target = ReadRawStringProp(dp, "target");
                if (dp.TryGetProperty("bind", out var bindsEl) && bindsEl.ValueKind == JsonValueKind.Array)
                {
                    var binds = new List<CustomEffectBindSpec>();
                    foreach (var b in bindsEl.EnumerateArray())
                    {
                        if (b.ValueKind != JsonValueKind.Object) continue;
                        var bn = ReadRawStringProp(b, "name");
                        int bi = (int)Math.Round(ReadNumberProp(b, "index", userProps, -1));
                        if (!string.IsNullOrWhiteSpace(bn) && bi >= 0 && bi < 8)
                            binds.Add(new CustomEffectBindSpec { Name = bn, Index = bi });
                    }
                    if (binds.Count > 0) shaderPass.Binds = binds;
                }

                pipeline.Passes.Add(shaderPass);
                pIdx++;
            }

            return pipeline.Passes.Count > 0 ? pipeline : null;
        }
        catch (Exception ex)
        {
            ParityLog.RecordImport("ERROR", "SHADER", "SHADER_TRANSLATE_ERROR", "Fehler beim Einlesen der Custom-Effekt-Pipeline.", sourceRef: fileRaw, details: ex.Message);
            Config.Log(ex);
            return null;
        }
    }

    // ---------- Unified WE-GLSL -> WebGL2 Shader Transpiler (JS Runtime) ----------
    const string WeShaderTranspilerJs = """
function createWeShaderRuntime(gl) {
  function adaptWeGlsl(source, vert, pass, is3D, convertNumbers) {
    const combos = { GLSL: 1, HLSL: 0, WEBGL: 1 };
    for (const line of source.match(/^\s*#(?:if|elif)\s+[^\r\n]+/gm) || []) {
      for (const key of line.match(/\b[A-Z][A-Z_0-9]*\b/g) || []) {
        if (key !== 'GLSL' && key !== 'HLSL' && key !== 'WEBGL' && !source.includes('#define ' + key))
          combos[key] = 0;
      }
    }
    for (const [key, value] of Object.entries(pass?.combos || {}))
      combos[key.toUpperCase()] = Number(value) | 0;

    // Strip WE metadata comments // {"material":...} AFTER uniform extraction happens externally
    let src = source.replace(/\r\n/g, '\n');
    // Remove any remaining #version / #include / precision lines so our #version 300 es header is always first
    src = src.replace(/^\s*#version\s+.*$/gm, '');
    src = src.replace(/^\s*#include\s+.*$/gm, '');
    src = src.replace(/^\s*precision\s+(?:lowp|mediump|highp)\s+float\s*;.*$/gm, '');

    if (convertNumbers) {
      src = src.replace(/\bint\(([^()]*[.][^()]*)\)/g, (_, expr) =>
        'int(' + expr.replace(/(?:\d+\.\d*|\.\d+|\d+)[eE][+-]?\d+|(?<![.\w])\d+\b(?!\.)/g, n => /[eE]/.test(n) ? n : n + '.0') + ')');
      src = src.split('\n').map(line =>
        /^\s*#|\b(?:int|uint|bool|for|const\s+int|ivec[234])\b/.test(line)
          ? line
          : line.replace(/\[[^\]]*\]|(?:\d+\.\d*|\.\d+|\d+)[eE][+-]?\d+|(?<![.\w])\d+\b(?!\.)/g, n => (n.startsWith('[') || /[eE]/.test(n)) ? n : n + '.0')
      ).join('\n');
    }

    // Opaque 3D material passes sometimes store roughness/masks in alpha
    if (!vert && is3D && pass && (!pass.blending || pass.blending === 'opaque') && /\bvoid\s+main\s*\(/.test(src)) {
      src = src.replace(/\bvoid\s+main\s*\(/g, 'void feMaterial(') + '\nvoid main(){feMaterial();feColor.a=1.0;}';
    }

    const defs = Object.entries(combos)
      .filter(([k]) => /^[a-z_]\w*$/i.test(k))
      .map(([k, v]) => '#define ' + k.toUpperCase() + ' ' + (Number(v) | 0))
      .join('\n');

    const preamble = `#version 300 es
precision highp float;
precision highp int;
${defs}
#define mul(a,b) ((b)*(a))
#define lerp mix
#define frac fract
#define saturate(x) clamp(x, 0.0, 1.0)
#define atan2 atan
#define ddx dFdx
#define ddy dFdy
#define fmod mod
#define rsqrt inversesqrt
#define clip(x) { if ((x) < 0.0) discard; }
#define CAST2 vec2
#define CAST3 vec3
#define CAST4 vec4
#define CAST3X3 mat3
#define CAST4X4 mat4
#define VEC2 vec2
#define VEC3 vec3
#define VEC4 vec4
#define float2 vec2
#define float3 vec3
#define float4 vec4
#define int2 ivec2
#define int3 ivec3
#define int4 ivec4
#define MAT3 mat3
#define MAT4 mat4
#define texSample2D texture
#define texSample2DLod textureLod
#define texSample2DProj textureProj
#define texSample2DGrad textureGrad
#ifndef M_PI
#define M_PI 3.14159265358979323846
#endif
#ifndef M_PI_2
#define M_PI_2 6.28318530717958647692
#endif
${vert ? '' : 'out vec4 feColor;\n'}
` + (vert ? `
mat3 BuildTangentSpace(mat3 m, vec3 n, vec4 t) {
  vec3 N = normalize(m * n);
  vec3 T = normalize(m * t.xyz);
  return mat3(T, cross(N, T) * t.w, N);
}
` : `
float ComputeMaterialSpecularPower(float rough, float metal) { return mix(128.0, 2.0, clamp(rough, 0.0, 1.0)); }
float ComputeMaterialSpecularStrength(float rough, float metal) { return mix(0.04, 1.0, metal) * (1.0 - rough); }
vec3 DecompressNormal(vec4 c) {
  vec2 xy = ${Number(combos.TEX1FORMAT) === 8 ? 'c.rg' : 'c.ag'} * 2.0 - 1.0;
  return normalize(vec3(xy, sqrt(max(0.0, 1.0 - dot(xy, xy)))));
}
vec3 ComputeLightSpecular(vec3 n, vec3 d, vec3 rgb, float radius, vec3 v, float power, float strength, float wrap, float metal, inout vec3 spec) {
  if (radius <= 0.0) return vec3(0.0);
  float dist = length(d);
  vec3 l = d / max(dist, 0.0001);
  float falloff = pow(max(0.0, 1.0 - dist / radius), 2.0);
  float diffuse = max(0.0, mix(dot(n, l), dot(n, l) * 0.5 + 0.5, wrap));
  spec += rgb * falloff * strength * pow(max(0.0, dot(n, normalize(l + v))), max(1.0, power));
  return rgb * falloff * diffuse * (1.0 - metal);
}
`);

    // Strip duplicate helper definitions if shader already included them via ResolveShaderIncludes
    const body = src
      .replace(/\battribute\b/g, 'in')
      .replace(/\bvarying\b/g, vert ? 'out' : 'in')
      .replace(/\bgl_FragColor\b/g, 'feColor')
      .replace(/\btexture2D\b/g, 'texture')
      .replace(/\btexture2DLod\b/g, 'textureLod')
      .replace(/\btexture2DProj\b/g, 'textureProj')
      .replace(/\b(\d+\.\d+|\d+\.|\.\d+)f\b/gi, '$1');

    // Avoid redefinition only if builtin include or shader already defined BuildTangentSpace/DecompressNormal
    let cleanPreamble = preamble;
    if (vert && /\bmat3\s+BuildTangentSpace\s*\(/.test(body))
      cleanPreamble = cleanPreamble.replace(/mat3 BuildTangentSpace[\s\S]*$/m, '');
    else if (!vert && (/\bvec3\s+DecompressNormal\s*\(/.test(body) || /\bfloat\s+ComputeMaterialSpecularPower\s*\(/.test(body)))
      cleanPreamble = cleanPreamble.replace(/float ComputeMaterialSpecularPower[\s\S]*$/m, '');

    return cleanPreamble + '\n' + body;
  }

  function compileProgram(vertSrc, fragSrc, pass, is3D, convertNumbers = false) {
    const p = gl.createProgram();
    try {
      for (const vert of [true, false]) {
        const sh = gl.createShader(vert ? gl.VERTEX_SHADER : gl.FRAGMENT_SHADER);
        const adapted = adaptWeGlsl(vert ? vertSrc : fragSrc, vert, pass, is3D, convertNumbers);
        gl.shaderSource(sh, adapted);
        gl.compileShader(sh);
        if (!gl.getShaderParameter(sh, gl.COMPILE_STATUS)) {
          const log = gl.getShaderInfoLog(sh) || '';
          gl.deleteShader(sh);
          throw new Error((vert ? 'VS: ' : 'FS: ') + log);
        }
        gl.attachShader(p, sh);
        gl.deleteShader(sh);
      }
      ['a_Position', 'a_TexCoord', 'a_Normal', 'a_Tangent4', 'a_TexCoordVec4', 'a_BlendIndices', 'a_BlendWeights', 'a_Color']
        .forEach((k, i) => gl.bindAttribLocation(p, i, k));
      gl.linkProgram(p);
      if (!gl.getProgramParameter(p, gl.LINK_STATUS))
        throw new Error('LINK: ' + gl.getProgramInfoLog(p));
      return p;
    } catch (e) {
      gl.deleteProgram(p);
      if (!convertNumbers) return compileProgram(vertSrc, fragSrc, pass, is3D, true);
      throw e;
    }
  }

  function applyAnnotatedUniforms(p, loc, vertSrc, fragSrc, values, pass) {
    const valMap = new Map();
    if (pass?.constantshadervalues) {
      for (const [k, v] of Object.entries(pass.constantshadervalues)) valMap.set(k.toLowerCase(), v);
    }
    if (values) {
      for (const [k, v] of Object.entries(values)) valMap.set(k.toLowerCase(), v);
    }
    const alphaLoc = loc('g_Alpha');
    if (alphaLoc !== null) gl.uniform1f(alphaLoc, 1.0);
    const re = /uniform\s+(?:(?:lowp|mediump|highp)\s+)?(float|int|bool|vec[234]|ivec[234])\s+(\w+)\s*;\s*\/\/\s*(\{[^\n]*\})/g;
    for (const [, type, key, json] of (vertSrc + '\n' + fragSrc).matchAll(re)) {
      try {
        const meta = JSON.parse(json);
        const name = meta.material;
        const raw = (name != null ? (values && name in values ? values[name] : valMap.get(String(name).toLowerCase())) : undefined)
          ?? pass?.constantshadervalues?.[name]
          ?? meta.default;
        if (raw === undefined || raw === null) continue;
        const uLoc = loc(key);
        if (uLoc === null) continue;
        if (type === 'int' || type === 'bool') {
          const iv = raw === true || raw === 'true' ? 1 : (raw === false || raw === 'false' ? 0 : Math.round(Number(raw)));
          if (Number.isFinite(iv)) gl.uniform1i(uLoc, iv);
          continue;
        }
        const v = Array.isArray(raw) ? raw.map(Number) : String(raw).trim().split(/[ ,]+/).map(Number);
        const want = type === 'float' ? 1 : Number(type[type.length - 1]);
        if (v.length === 1 && want > 1 && Number.isFinite(v[0])) {
          while (v.length < want) v.push(v[0]);
        }
        if (v.every(Number.isFinite) && v.length >= want) {
          const sliced = v.slice(0, want);
          if (type.startsWith('ivec')) gl['uniform' + want + 'iv'](uLoc, sliced.map(Math.round));
          else gl['uniform' + want + 'fv'](uLoc, sliced);
        }
      } catch {}
    }
  }

  const audioResBufs = { 16: new Float32Array(16), 32: new Float32Array(32), 64: new Float32Array(64) };
  function bindAudioUniforms(loc, audio128) {
    if (!audio128) return;
    for (const res of [16, 32, 64]) {
      const step = 64 / res;
      const bands = audioResBufs[res];
      for (const [side, offset] of [['Left', 0], ['Right', 64]]) {
        const slot = loc('g_AudioSpectrum' + res + side + '[0]');
        if (slot === null) continue;
        bands.fill(0);
        for (let i = 0; i < 64; i++) bands[Math.floor(i / step)] += (audio128[offset + i] || 0) / step;
        gl.uniform1fv(slot, bands);
      }
    }
  }

  return { adaptWeGlsl, compileProgram, applyAnnotatedUniforms, bindAudioUniforms };
}
""";
}
