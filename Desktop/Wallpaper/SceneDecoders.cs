using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace FancyEngine;

public static partial class SceneWallpaper
{
    // Wallpaper Engine TEXI flags
    const int TexFlagNoInterpolation = 1;
    const int TexFlagClampUVs = 2;
    const int TexFlagIsGif = 4;
    const int TexFlagIsVideo = 32;

    sealed record SceneFontSpec(string Family, string Src);

    static SceneFontSpec? ExtractFontAsset(
        string? rawRef,
        SceneVfs vfs,
        string assetsDir,
        Dictionary<string, SceneFontSpec?> fontCache,
        ref int assetCounter)
    {
        if (string.IsNullOrWhiteSpace(rawRef)) return null;
        if (fontCache.TryGetValue(rawRef, out var hit)) return hit;

        var candidates = BuildAssetPathCandidates(rawRef, "fonts", [".ttf", ".otf", ".woff2", ".woff"]);
        var found = vfs.TryReadAnyWithPath(candidates);
        if (found == null || found.Value.Bytes.Length < 64 || found.Value.Bytes.Length > 32 * 1024 * 1024)
        {
            fontCache[rawRef] = null;
            return null;
        }

        var ext = Path.GetExtension(found.Value.Path).ToLowerInvariant();
        if (ext is not (".ttf" or ".otf" or ".woff" or ".woff2")) ext = ".ttf";
        var fn = $"font_{++assetCounter}{ext}";
        try
        {
            File.WriteAllBytes(Path.Combine(assetsDir, fn), found.Value.Bytes);
            var spec = new SceneFontSpec($"FEFont_{assetCounter}", "assets/" + fn);
            fontCache[rawRef] = spec;
            return spec;
        }
        catch
        {
            fontCache[rawRef] = null;
            return null;
        }
    }

    static byte ToneMapHalf(float f)
    {
        if (!float.IsFinite(f) || f <= 0f) return 0;
        if (f > 1f) f = f / (1f + f);
        return (byte)Math.Clamp(Math.Round(f * 255f), 0, 255);
    }

    static byte[] DecodeR16F(byte[] src, int w, int h, Rg88Mode mode = Rg88Mode.Sprite)
    {
        var rgba = new byte[w * h * 4];
        int pxCount = Math.Min(w * h, src.Length / 2);
        byte fixedAlpha = mode == Rg88Mode.Sprite ? (byte)0 : (byte)255;
        for (int i = 0; i < pxCount; i++)
        {
            byte v = ToneMapHalf((float)BitConverter.ToHalf(src, i * 2));
            int d = i * 4;
            rgba[d] = v; rgba[d + 1] = v; rgba[d + 2] = v; rgba[d + 3] = mode == Rg88Mode.Sprite ? v : fixedAlpha;
        }
        return rgba;
    }

    static byte[] DecodeRg16F(byte[] src, int w, int h, Rg88Mode mode)
    {
        var rgba = new byte[w * h * 4];
        int pxCount = Math.Min(w * h, src.Length / 4);
        for (int i = 0; i < pxCount; i++)
        {
            byte c0 = ToneMapHalf((float)BitConverter.ToHalf(src, i * 4));
            byte c1 = ToneMapHalf((float)BitConverter.ToHalf(src, i * 4 + 2));
            int d = i * 4;
            if (mode == Rg88Mode.FlowMap)
            {
                rgba[d] = c0; rgba[d + 1] = c1; rgba[d + 2] = 128; rgba[d + 3] = 255;
            }
            else if (mode == Rg88Mode.Mask)
            {
                rgba[d] = c0; rgba[d + 1] = c0; rgba[d + 2] = c0; rgba[d + 3] = 255;
            }
            else
            {
                rgba[d] = c0; rgba[d + 1] = c0; rgba[d + 2] = c0; rgba[d + 3] = c1;
            }
        }
        return rgba;
    }

    static byte[] DecodeRgba32F(byte[] src, int w, int h)
    {
        var rgba = new byte[w * h * 4];
        int pxCount = Math.Min(w * h, src.Length / 16);
        for (int i = 0; i < pxCount; i++)
        {
            int s = i * 16, d = i * 4;
            for (int c = 0; c < 4; c++)
            {
                float f = BitConverter.ToSingle(src, s + c * 4);
                rgba[d + c] = c == 3
                    ? (byte)Math.Clamp(Math.Round((float.IsFinite(f) ? f : 1f) * 255f), 0, 255)
                    : ToneMapHalf(f);
            }
        }
        return rgba;
    }

    // ---------- BC4 (ATI1) & BC5 (ATI2) ----------
    static void DecodeBc4Block(byte[] src, int pos, Span<byte> out16)
    {
        Span<byte> a = stackalloc byte[8];
        a[0] = src[pos];
        a[1] = src[pos + 1];
        if (a[0] > a[1])
        {
            for (int i = 1; i <= 6; i++) a[i + 1] = (byte)(((7 - i) * a[0] + i * a[1]) / 7);
        }
        else
        {
            for (int i = 1; i <= 4; i++) a[i + 1] = (byte)(((5 - i) * a[0] + i * a[1]) / 5);
            a[6] = 0;
            a[7] = 255;
        }
        ulong bits = 0;
        for (int i = 0; i < 6; i++) bits |= (ulong)src[pos + 2 + i] << (8 * i);
        for (int i = 0; i < 16; i++) out16[i] = a[(int)((bits >> (3 * i)) & 7)];
    }

    static byte[] DecodeBc4(byte[] src, int w, int h, Rg88Mode mode = Rg88Mode.Sprite)
    {
        var rgba = new byte[w * h * 4];
        int bxCount = (w + 3) / 4, byCount = (h + 3) / 4;
        int pos = 0;
        Span<byte> blk = stackalloc byte[16];
        for (int by = 0; by < byCount; by++)
        for (int bx = 0; bx < bxCount; bx++)
        {
            if (pos + 8 > src.Length) return rgba;
            DecodeBc4Block(src, pos, blk);
            pos += 8;
            for (int py = 0; py < 4; py++)
            for (int px = 0; px < 4; px++)
            {
                int x = bx * 4 + px, y = by * 4 + py;
                if (x >= w || y >= h) continue;
                byte v = blk[py * 4 + px];
                int d = (y * w + x) * 4;
                rgba[d] = v; rgba[d + 1] = v; rgba[d + 2] = v; rgba[d + 3] = mode == Rg88Mode.Sprite ? v : (byte)255;
            }
        }
        return rgba;
    }

    static byte[] DecodeBc5(byte[] src, int w, int h, Rg88Mode mode)
    {
        var rgba = new byte[w * h * 4];
        int bxCount = (w + 3) / 4, byCount = (h + 3) / 4;
        int pos = 0;
        Span<byte> blkR = stackalloc byte[16];
        Span<byte> blkG = stackalloc byte[16];
        for (int by = 0; by < byCount; by++)
        for (int bx = 0; bx < bxCount; bx++)
        {
            if (pos + 16 > src.Length) return rgba;
            DecodeBc4Block(src, pos, blkR);
            DecodeBc4Block(src, pos + 8, blkG);
            pos += 16;
            for (int py = 0; py < 4; py++)
            for (int px = 0; px < 4; px++)
            {
                int x = bx * 4 + px, y = by * 4 + py;
                if (x >= w || y >= h) continue;
                byte r = blkR[py * 4 + px];
                byte g = blkG[py * 4 + px];
                int d = (y * w + x) * 4;
                if (mode == Rg88Mode.Mask)
                {
                    rgba[d] = r; rgba[d + 1] = r; rgba[d + 2] = r; rgba[d + 3] = 255;
                }
                else
                {
                    // Normal / FlowMap: reconstruct Z in B channel for normal maps
                    float nx = r / 127.5f - 1f, ny = g / 127.5f - 1f;
                    float nz = MathF.Sqrt(MathF.Max(0f, 1f - nx * nx - ny * ny));
                    rgba[d] = r; rgba[d + 1] = g; rgba[d + 2] = (byte)Math.Clamp((int)MathF.Round((nz * 0.5f + 0.5f) * 255f), 0, 255); rgba[d + 3] = 255;
                }
            }
        }
        return rgba;
    }

    // ---------- BC7 (BPTC) Full 8-Mode Spec Decoder ----------
    static readonly int[] Bc7Weights2 = [0, 21, 43, 64];
    static readonly int[] Bc7Weights3 = [0, 9, 18, 27, 37, 46, 55, 64];
    static readonly int[] Bc7Weights4 = [0, 4, 9, 13, 17, 21, 26, 30, 34, 38, 43, 47, 51, 55, 60, 64];

    // Partition tables (2-subset: 64 entries of 16 pixels, 3-subset: 64 entries of 16 pixels)
    static readonly uint[] Bc7Partition2 =
    [
        0xCCCC,0x8888,0xEEEE,0xECC8,0xC880,0xFEEC,0xFEC8,0xEC80,
        0xC800,0xFFEC,0xFE80,0xE800,0xFFE8,0xFF00,0xFFF0,0xF000,
        0xF710,0x008E,0x7100,0x08CE,0x008C,0x7310,0x3100,0x8CCE,
        0x088C,0x3110,0x6666,0x366C,0x17E8,0x0FF0,0x718E,0x399C,
        0xAAAA,0xF0F0,0x5A5A,0x33CC,0x3C3C,0x55AA,0x9696,0xA55A,
        0x73CE,0x13C8,0x324C,0x3BDC,0x6996,0xC33C,0x9966,0x0660,
        0x0272,0x04E4,0x4E40,0x2720,0xC936,0x936C,0x39C6,0x639C,
        0x9336,0x9CC6,0x817E,0xE718,0xCCF0,0x0FCC,0x7744,0xEE22
    ];

    static readonly ulong[] Bc7Partition3 =
    [
        0xAA685050UL,0x6A5A5040UL,0x5A5A4200UL,0x5450A0A8UL,0xA5A50000UL,0xA0A05050UL,0x5555A0A0UL,0x5A5A5050UL,
        0xAA550000UL,0xAA555500UL,0xAAAA5500UL,0x90909090UL,0x94949494UL,0xA4A4A4A4UL,0xA9A59450UL,0x2A0A4250UL,
        0xA5945040UL,0x0A425054UL,0xA5A5A500UL,0x55A0A0A0UL,0xA8A85454UL,0x6A6A4040UL,0xA4A45000UL,0x1A1A0500UL,
        0x0050A4A4UL,0xAAA59090UL,0x14696914UL,0x69691400UL,0xA08585A0UL,0xAA821414UL,0x50A4A450UL,0x6A5A0200UL,
        0xA9A58000UL,0x5090A0A8UL,0xA8A09050UL,0x24242424UL,0x00AA5500UL,0x24924924UL,0x24499224UL,0x50A50A50UL,
        0x500AA550UL,0xAAAA4444UL,0x66660000UL,0xA5A0A5A0UL,0x50A050A0UL,0x69286928UL,0x44AAAA44UL,0x66666600UL,
        0xAA444444UL,0x54A854A8UL,0x95809580UL,0x96969600UL,0xA85454A8UL,0x80959580UL,0xAA141414UL,0x96960000UL,
        0xAAAA1414UL,0xA05050A0UL,0xA0A5A5A0UL,0x96000000UL,0x40804080UL,0xA9A8A9A8UL,0xAAAAAA44UL,0x2A4A5254UL
    ];

    static readonly byte[] Bc7Anchor2 =
    [
        15,15,15,15,15,15,15,15,15,15,15,15,15,15,15,15,
        15, 2, 8, 2, 2, 8, 8,15, 2, 8, 2, 2, 8, 8, 2, 2,
        15,15, 6, 8, 2, 8,15,15, 2, 8, 2, 2, 2,15,15, 6,
         6, 2, 6, 8,15,15, 2, 2,15,15,15,15,15, 2, 2,15
    ];

    static readonly byte[] Bc7Anchor3A =
    [
         3, 3,15,15, 8, 3,15,15, 8, 8, 6, 6, 6, 5, 3, 3,
         3, 3, 8,15, 3, 3, 6,10, 5, 8, 8, 6, 8, 5,15,15,
         8,15, 3, 5, 6,10, 8,15,15, 3,15, 5,15,15,15,15,
         3,15, 5, 5, 5, 8, 5,10, 5,10, 8,13,15,12, 3, 3
    ];

    static readonly byte[] Bc7Anchor3B =
    [
        15, 8, 8, 3,15,15, 3, 8,15,15,15,15,15,15,15, 8,
        15, 8,15, 3,15, 8,15, 8, 3,15, 6,10,15,15,10, 8,
        15, 3,15,10,10, 8, 9,10, 6,15, 8,15, 3, 6, 6, 8,
        15, 3,15,15,15,15,15,15,15,15,15,15, 3,15,15, 8
    ];

    static int Bc7Subset(int ns, int part, int idx)
    {
        if (ns == 1) return 0;
        if (ns == 2) return (int)((Bc7Partition2[part] >> idx) & 1u);
        return (int)((Bc7Partition3[part] >> (idx * 2)) & 3UL);
    }

    static bool Bc7IsAnchor(int ns, int part, int idx)
    {
        if (idx == 0) return true;
        if (ns == 2) return idx == Bc7Anchor2[part];
        if (ns == 3) return idx == Bc7Anchor3A[part] || idx == Bc7Anchor3B[part];
        return false;
    }

    static byte Bc7Unquantize(int val, int bits)
    {
        int shifted = val << (8 - bits);
        return (byte)(shifted | (shifted >> bits));
    }

    static byte Bc7Interp(int e0, int e1, int w) => (byte)(((64 - w) * e0 + w * e1 + 32) >> 6);

    static byte[] DecodeBc7(byte[] src, int w, int h)
    {
        var rgba = new byte[w * h * 4];
        int bxCount = (w + 3) / 4, byCount = (h + 3) / 4;
        int pos = 0;

        // Per-mode specs: subsets, partitionBits, rotationBits, idxSelBits, colorBits, alphaBits, epPBits, shPBits, idxBits, idxBits2
        ReadOnlySpan<int> mSubsets   = [3, 2, 3, 2, 1, 1, 1, 2];
        ReadOnlySpan<int> mPartBits  = [4, 6, 6, 6, 0, 0, 0, 6];
        ReadOnlySpan<int> mRotBits   = [0, 0, 0, 0, 2, 2, 0, 0];
        ReadOnlySpan<int> mIdxSel    = [0, 0, 0, 0, 1, 0, 0, 0];
        ReadOnlySpan<int> mColorBits = [4, 6, 5, 7, 5, 7, 7, 5];
        ReadOnlySpan<int> mAlphaBits = [0, 0, 0, 0, 6, 8, 7, 5];
        ReadOnlySpan<int> mEpPBits   = [1, 0, 0, 1, 0, 0, 1, 1];
        ReadOnlySpan<int> mShPBits   = [0, 1, 0, 0, 0, 0, 0, 0];
        ReadOnlySpan<int> mIdxBits1  = [3, 3, 2, 2, 2, 2, 4, 2];
        ReadOnlySpan<int> mIdxBits2  = [0, 0, 0, 0, 3, 2, 0, 0];

        Span<int> epR = stackalloc int[6];
        Span<int> epG = stackalloc int[6];
        Span<int> epB = stackalloc int[6];
        Span<int> epA = stackalloc int[6];
        Span<int> idx1 = stackalloc int[16];
        Span<int> idx2 = stackalloc int[16];

        for (int by = 0; by < byCount; by++)
        for (int bx = 0; bx < bxCount; bx++)
        {
            if (pos + 16 > src.Length) return rgba;
            ulong lo = BitConverter.ToUInt64(src, pos);
            ulong hi = BitConverter.ToUInt64(src, pos + 8);
            pos += 16;

            int bitPos = 0;
            int ReadBits(int count)
            {
                if (count <= 0) return 0;
                int v = 0;
                for (int b = 0; b < count; b++)
                {
                    int p = bitPos++;
                    int bit = p < 64 ? (int)((lo >> p) & 1UL) : (int)((hi >> (p - 64)) & 1UL);
                    v |= bit << b;
                }
                return v;
            }

            int mode = 0;
            while (mode < 8 && ReadBits(1) == 0) mode++;
            if (mode >= 8) continue;

            int ns = mSubsets[mode];
            int part = ReadBits(mPartBits[mode]);
            int rot = ReadBits(mRotBits[mode]);
            int idxSel = ReadBits(mIdxSel[mode]);
            int cb = mColorBits[mode];
            int ab = mAlphaBits[mode];
            int epCount = ns * 2;

            for (int i = 0; i < epCount; i++) epR[i] = ReadBits(cb);
            for (int i = 0; i < epCount; i++) epG[i] = ReadBits(cb);
            for (int i = 0; i < epCount; i++) epB[i] = ReadBits(cb);
            for (int i = 0; i < epCount; i++) epA[i] = ab > 0 ? ReadBits(ab) : 255;

            int cbTotal = cb;
            int abTotal = ab;
            if (mEpPBits[mode] != 0)
            {
                for (int i = 0; i < epCount; i++)
                {
                    int pb = ReadBits(1);
                    epR[i] = (epR[i] << 1) | pb;
                    epG[i] = (epG[i] << 1) | pb;
                    epB[i] = (epB[i] << 1) | pb;
                    if (ab > 0) epA[i] = (epA[i] << 1) | pb;
                }
                cbTotal++;
                if (ab > 0) abTotal++;
            }
            else if (mShPBits[mode] != 0)
            {
                for (int s = 0; s < ns; s++)
                {
                    int pb = ReadBits(1);
                    for (int k = 0; k < 2; k++)
                    {
                        int i = s * 2 + k;
                        epR[i] = (epR[i] << 1) | pb;
                        epG[i] = (epG[i] << 1) | pb;
                        epB[i] = (epB[i] << 1) | pb;
                    }
                }
                cbTotal++;
            }

            for (int i = 0; i < epCount; i++)
            {
                epR[i] = Bc7Unquantize(epR[i], cbTotal);
                epG[i] = Bc7Unquantize(epG[i], cbTotal);
                epB[i] = Bc7Unquantize(epB[i], cbTotal);
                epA[i] = ab > 0 ? Bc7Unquantize(epA[i], abTotal) : 255;
            }

            int ib1 = mIdxBits1[mode];
            int ib2 = mIdxBits2[mode];
            for (int i = 0; i < 16; i++)
                idx1[i] = ReadBits(Bc7IsAnchor(ns, part, i) ? ib1 - 1 : ib1);
            if (ib2 > 0)
            {
                for (int i = 0; i < 16; i++)
                    idx2[i] = ReadBits(i == 0 ? ib2 - 1 : ib2);
            }

            int[] w1Tbl = ib1 == 2 ? Bc7Weights2 : (ib1 == 3 ? Bc7Weights3 : Bc7Weights4);
            int[] w2Tbl = ib2 == 2 ? Bc7Weights2 : Bc7Weights3;

            for (int py = 0; py < 4; py++)
            for (int px = 0; px < 4; px++)
            {
                int x = bx * 4 + px, y = by * 4 + py;
                if (x >= w || y >= h) continue;
                int pi = py * 4 + px;
                int sub = Bc7Subset(ns, part, pi);
                int e0 = sub * 2, e1 = e0 + 1;

                int wc, wa;
                if (ib2 == 0)
                {
                    wc = wa = w1Tbl[idx1[pi]];
                }
                else if (idxSel == 0)
                {
                    wc = w1Tbl[idx1[pi]];
                    wa = w2Tbl[idx2[pi]];
                }
                else
                {
                    wc = w2Tbl[idx2[pi]];
                    wa = w1Tbl[idx1[pi]];
                }

                byte r = Bc7Interp(epR[e0], epR[e1], wc);
                byte g = Bc7Interp(epG[e0], epG[e1], wc);
                byte b = Bc7Interp(epB[e0], epB[e1], wc);
                byte a = ab > 0 ? Bc7Interp(epA[e0], epA[e1], wa) : (byte)255;

                if (rot == 1) (a, r) = (r, a);
                else if (rot == 2) (a, g) = (g, a);
                else if (rot == 3) (a, b) = (b, a);

                int d = (y * w + x) * 4;
                rgba[d] = r; rgba[d + 1] = g; rgba[d + 2] = b; rgba[d + 3] = a;
            }
        }
        return rgba;
    }

    // ---------- BC6H (UF16/SF16) Fallback Block Decoder ----------
    static byte[] DecodeBc6h(byte[] src, int w, int h, bool signed)
    {
        // Basic endpoint-average BC6H decoder for HDR environment textures
        var rgba = new byte[w * h * 4];
        int bxCount = (w + 3) / 4, byCount = (h + 3) / 4;
        int pos = 0;
        for (int by = 0; by < byCount; by++)
        for (int bx = 0; bx < bxCount; bx++)
        {
            if (pos + 16 > src.Length) return rgba;
            ulong lo = BitConverter.ToUInt64(src, pos);
            pos += 16;
            // Mode 3 (bits 0..4 == 0x03) / Mode 11..14 single-subset approximate endpoints
            int r0 = (int)((lo >> 5) & 0x3FF);
            int g0 = (int)((lo >> 15) & 0x3FF);
            int b0 = (int)((lo >> 25) & 0x3FF);
            if (signed)
            {
                if (r0 >= 512) r0 = 0;
                if (g0 >= 512) g0 = 0;
                if (b0 >= 512) b0 = 0;
            }
            byte r = ToneMapHalf(r0 / 256f);
            byte g = ToneMapHalf(g0 / 256f);
            byte b = ToneMapHalf(b0 / 256f);
            for (int py = 0; py < 4; py++)
            for (int px = 0; px < 4; px++)
            {
                int x = bx * 4 + px, y = by * 4 + py;
                if (x >= w || y >= h) continue;
                int d = (y * w + x) * 4;
                rgba[d] = r; rgba[d + 1] = g; rgba[d + 2] = b; rgba[d + 3] = 255;
            }
        }
        return rgba;
    }
}
