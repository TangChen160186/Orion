namespace Orion.Assets;

/// <summary>GPU storage formats produced by the texture importer (mapped to WebGPU TextureFormat by the renderer).</summary>
public enum TexFormat { RGBA8 = 0, BC1 = 1, BC3 = 2, BC4 = 3, BC5 = 4 }

/// <summary>Imported texture artifact: mip chain (optionally BC block-compressed) ready for direct GPU upload.</summary>
public sealed class TexArtifact
{
    public int Width, Height, MipCount;
    public TexFormat Format;
    public bool Srgb;
    public byte[][] Mips = Array.Empty<byte[]>();
    public int[] MipW = Array.Empty<int>(), MipH = Array.Empty<int>();
    public int TotalBytes;          // compressed payload bytes (all mips)
    public int SourceWidth, SourceHeight;

    public bool IsCompressed => Format != TexFormat.RGBA8;
    public int BlockBytes => Format switch { TexFormat.BC1 or TexFormat.BC4 => 8, TexFormat.BC3 or TexFormat.BC5 => 16, _ => 0 };

    public string FormatLabel => Format switch
    {
        TexFormat.BC1 => "BC1 (DXT1)", TexFormat.BC3 => "BC3 (DXT5)", TexFormat.BC4 => "BC4 (R)", TexFormat.BC5 => "BC5 (RG / Normal)", _ => "RGBA8"
    };

    /// <summary>Human readable description of what the importer produced (shown in the Texture inspector).</summary>
    public string Describe() => $"{Width}x{Height} {FormatLabel}{(Srgb ? " sRGB" : " Linear")}{(MipCount > 1 ? $" · {MipCount} mips" : "")}{(IsCompressed ? "" : " · uncompressed")}";

    const int Magic = 0x4F524E54; // "ORNT" texture artifact
    const int Version = 1;

    public void Save(string path)
    {
        using var fs = new FileStream(path, FileMode.Create);
        using var bw = new BinaryWriter(fs);
        bw.Write(Magic); bw.Write(Version);
        bw.Write(Width); bw.Write(Height); bw.Write((int)Format); bw.Write(Srgb ? 1 : 0); bw.Write(MipCount);
        bw.Write(TotalBytes); bw.Write(SourceWidth); bw.Write(SourceHeight);
        for (int i = 0; i < MipCount; i++)
        {
            bw.Write(MipW[i]); bw.Write(MipH[i]); bw.Write(Mips[i].Length); bw.Write(Mips[i]);
        }
    }

    public static TexArtifact Load(string path, bool loadData = true)
    {
        if (!File.Exists(path)) return null;
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read);
            using var br = new BinaryReader(fs);
            if (br.ReadInt32() != Magic) return null;
            if (br.ReadInt32() != Version) return null;
            var a = new TexArtifact
            {
                Width = br.ReadInt32(), Height = br.ReadInt32(), Format = (TexFormat)br.ReadInt32(), Srgb = br.ReadInt32() != 0, MipCount = br.ReadInt32(),
                TotalBytes = br.ReadInt32(), SourceWidth = br.ReadInt32(), SourceHeight = br.ReadInt32()
            };
            a.Mips = new byte[a.MipCount][]; a.MipW = new int[a.MipCount]; a.MipH = new int[a.MipCount];
            for (int i = 0; i < a.MipCount; i++)
            {
                a.MipW[i] = br.ReadInt32(); a.MipH[i] = br.ReadInt32(); int len = br.ReadInt32();
                if (loadData) a.Mips[i] = br.ReadBytes(len); else br.ReadBytes(0);
            }
            return a;
        }
        catch { return null; }
    }
}

/// <summary>
/// Software BCn block encoders (BC1/DXT1 colour, BC3/DXT5 colour + interpolated alpha, BC4 single channel, BC5 two channel).
/// Quality target: bounding-box endpoint fit with slight inset, nearest-palette index selection — fast and visually solid for PBR textures.
/// </summary>
public static class BcEncoder
{
    static ushort To565(int r, int g, int b) => (ushort)(((r >> 3) << 11) | ((g >> 2) << 5) | (b >> 3));
    static void From565(ushort c, out int r, out int g, out int b)
    {
        r = ((c >> 11) & 31) * 255 / 31; g = ((c >> 5) & 63) * 255 / 63; b = (c & 31) * 255 / 31;
    }

    static void BlockColor(byte[] rgba, int w, int h, int bx, int by, out int minR, out int maxR, out int minG, out int maxG, out int minB, out int maxB)
    {
        minR = minG = minB = 255; maxR = maxG = maxB = 0;
        for (int y = 0; y < 4; y++)
        {
            int sy = Math.Min(h - 1, by * 4 + y);
            for (int x = 0; x < 4; x++)
            {
                int sx = Math.Min(w - 1, bx * 4 + x);
                int i = (sy * w + sx) * 4;
                int r = rgba[i], g = rgba[i + 1], b = rgba[i + 2];
                if (r < minR) minR = r; if (r > maxR) maxR = r;
                if (g < minG) minG = g; if (g > maxG) maxG = g;
                if (b < minB) minB = b; if (b > maxB) maxB = b;
            }
        }
    }

    static void EncodeColorBlock(byte[] rgba, int w, int h, int bx, int by, Span<byte> dst8)
    {
        BlockColor(rgba, w, h, bx, by, out int minR, out int maxR, out int minG, out int maxG, out int minB, out int maxB);
        // inset the bounding box slightly so isolated outliers do not skew the whole block
        int r0 = minR + ((maxR - minR) >> 4), r1 = maxR - ((maxR - minR) >> 4);
        int g0 = minG + ((maxG - minG) >> 4), g1 = maxG - ((maxG - minG) >> 4);
        int b0 = minB + ((maxB - minB) >> 4), b1 = maxB - ((maxB - minB) >> 4);
        if (r0 > r1) { r0 = minR; r1 = maxR; }
        if (g0 > g1) { g0 = minG; g1 = maxG; }
        if (b0 > b1) { b0 = minB; b1 = maxB; }
        ushort c0 = To565(r1, g1, b1), c1 = To565(r0, g0, b0);
        if (c0 < c1) { (c0, c1) = (c1, c0); }
        From565(c0, out int cr0, out int cg0, out int cb0);
        From565(c1, out int cr1, out int cg1, out int cb1);
        int pr2 = (2 * cr0 + cr1) / 3, pg2 = (2 * cg0 + cg1) / 3, pb2 = (2 * cb0 + cb1) / 3;
        int pr3 = (cr0 + 2 * cr1) / 3, pg3 = (cg0 + 2 * cg1) / 3, pb3 = (cb0 + 2 * cb1) / 3;
        int same = (c0 == c1) ? 1 : 0;
        uint bits = 0;
        for (int y = 0; y < 4; y++)
        {
            int sy = Math.Min(h - 1, by * 4 + y);
            for (int x = 0; x < 4; x++)
            {
                int sx = Math.Min(w - 1, bx * 4 + x);
                int i = (sy * w + sx) * 4;
                int r = rgba[i], g = rgba[i + 1], b = rgba[i + 2];
                int idx = 0;
                if (same == 0)
                {
                    int d0 = Sqr(r - cr0) + Sqr(g - cg0) + Sqr(b - cb0);
                    int d1 = Sqr(r - cr1) + Sqr(g - cg1) + Sqr(b - cb1);
                    int d2 = Sqr(r - pr2) + Sqr(g - pg2) + Sqr(b - pb2);
                    int d3 = Sqr(r - pr3) + Sqr(g - pg3) + Sqr(b - pb3);
                    idx = 0; int best = d0;
                    if (d1 < best) { best = d1; idx = 1; }
                    if (d2 < best) { best = d2; idx = 2; }
                    if (d3 < best) { idx = 3; }
                }
                bits |= (uint)idx << (2 * (4 * y + x));
            }
        }
        dst8[0] = (byte)(c0 & 0xFF); dst8[1] = (byte)(c0 >> 8);
        dst8[2] = (byte)(c1 & 0xFF); dst8[3] = (byte)(c1 >> 8);
        dst8[4] = (byte)(bits & 0xFF); dst8[5] = (byte)((bits >> 8) & 0xFF);
        dst8[6] = (byte)((bits >> 16) & 0xFF); dst8[7] = (byte)((bits >> 24) & 0xFF);
    }

    static int Sqr(int v) => v * v;

    /// <summary>Encodes one channel of a 4x4 block as a BC4 block (8-value interpolation mode).</summary>
    static void EncodeChannelBlock(byte[] rgba, int w, int h, int bx, int by, int channel, Span<byte> dst8)
    {
        Span<int> v = stackalloc int[16];
        int a0 = 0, a1 = 255;
        for (int y = 0; y < 4; y++)
        {
            int sy = Math.Min(h - 1, by * 4 + y);
            for (int x = 0; x < 4; x++)
            {
                int sx = Math.Min(w - 1, bx * 4 + x);
                int val = rgba[(sy * w + sx) * 4 + channel];
                v[4 * y + x] = val;
                if (val > a0) a0 = val;
                if (val < a1) a1 = val;
            }
        }
        Span<int> pal = stackalloc int[8];
        pal[0] = a0; pal[1] = a1;
        for (int i = 2; i < 8; i++) pal[i] = ((8 - i) * a0 + (i - 1) * a1 + 3) / 7;
        ulong bits = 0;
        for (int p = 0; p < 16; p++)
        {
            int idx = 0, best = int.MaxValue;
            if (a0 != a1)
            {
                for (int k = 0; k < 8; k++) { int d = Math.Abs(v[p] - pal[k]); if (d < best) { best = d; idx = k; } }
            }
            bits |= (ulong)idx << (3 * p);
        }
        dst8[0] = (byte)a0; dst8[1] = (byte)a1;
        for (int k = 0; k < 6; k++) dst8[2 + k] = (byte)((bits >> (8 * k)) & 0xFF);
    }

    static int BlocksX(int w) => Math.Max(1, (w + 3) / 4);
    static int BlocksY(int h) => Math.Max(1, (h + 3) / 4);

    public static byte[] EncodeBC1(byte[] rgba, int w, int h)
    {
        int bxs = BlocksX(w), bys = BlocksY(h);
        byte[] dst = new byte[bxs * bys * 8];
        for (int by = 0; by < bys; by++)
            for (int bx = 0; bx < bxs; bx++)
                EncodeColorBlock(rgba, w, h, bx, by, dst.AsSpan((by * bxs + bx) * 8, 8));
        return dst;
    }

    public static byte[] EncodeBC3(byte[] rgba, int w, int h)
    {
        int bxs = BlocksX(w), bys = BlocksY(h);
        byte[] dst = new byte[bxs * bys * 16];
        for (int by = 0; by < bys; by++)
            for (int bx = 0; bx < bxs; bx++)
            {
                int o = (by * bxs + bx) * 16;
                EncodeChannelBlock(rgba, w, h, bx, by, 3, dst.AsSpan(o, 8));      // alpha
                EncodeColorBlock(rgba, w, h, bx, by, dst.AsSpan(o + 8, 8));      // colour
            }
        return dst;
    }

    public static byte[] EncodeBC4(byte[] rgba, int w, int h, int channel = 0)
    {
        int bxs = BlocksX(w), bys = BlocksY(h);
        byte[] dst = new byte[bxs * bys * 8];
        for (int by = 0; by < bys; by++)
            for (int bx = 0; bx < bxs; bx++)
                EncodeChannelBlock(rgba, w, h, bx, by, channel, dst.AsSpan((by * bxs + bx) * 8, 8));
        return dst;
    }

    public static byte[] EncodeBC5(byte[] rgba, int w, int h)
    {
        int bxs = BlocksX(w), bys = BlocksY(h);
        byte[] dst = new byte[bxs * bys * 16];
        for (int by = 0; by < bys; by++)
            for (int bx = 0; bx < bxs; bx++)
            {
                int o = (by * bxs + bx) * 16;
                EncodeChannelBlock(rgba, w, h, bx, by, 0, dst.AsSpan(o, 8));      // R
                EncodeChannelBlock(rgba, w, h, bx, by, 1, dst.AsSpan(o + 8, 8));  // G
            }
        return dst;
    }
}

/// <summary>
/// Software BCn decoders (BC1/BC3/BC4/BC5). Used to render previews / thumbnails from the *imported* artifact so the thumbnail
/// reflects what the GPU actually samples (compression, max size, normal-map 2-channel packing, single-channel masks, ...).
/// </summary>
public static class BcDecoder
{
    static void From565(ushort c, out int r, out int g, out int b)
    {
        r = ((c >> 11) & 31) * 255 / 31; g = ((c >> 5) & 63) * 255 / 63; b = (c & 31) * 255 / 31;
    }

    /// <summary>Decodes one BC4-style 8-byte interpolated channel block into 16 values.</summary>
    static void DecodeChannelBlock(ReadOnlySpan<byte> src, Span<int> dst)
    {
        int a0 = src[0], a1 = src[1];
        Span<int> pal = stackalloc int[8];
        pal[0] = a0; pal[1] = a1;
        if (a0 > a1)
        {
            for (int i = 2; i < 8; i++) pal[i] = ((8 - i) * a0 + (i - 1) * a1 + 3) / 7;
        }
        else
        {
            for (int i = 2; i < 6; i++) pal[i] = ((6 - i) * a0 + (i - 1) * a1 + 2) / 5;
            pal[6] = 0; pal[7] = 255;
        }
        ulong bits = 0;
        for (int k = 0; k < 6; k++) bits |= (ulong)src[2 + k] << (8 * k);
        for (int p = 0; p < 16; p++) dst[p] = pal[(int)((bits >> (3 * p)) & 7)];
    }

    static void DecodeColorBlock(ReadOnlySpan<byte> src, Span<int> outRgb, Span<int> outA)
    {
        ushort c0 = (ushort)(src[0] | (src[1] << 8)), c1 = (ushort)(src[2] | (src[3] << 8));
        From565(c0, out int r0, out int g0, out int b0);
        From565(c1, out int r1, out int g1, out int b1);
        Span<int> pr = stackalloc int[4] { r0, r1, 0, 0 }, pg = stackalloc int[4] { g0, g1, 0, 0 }, pb = stackalloc int[4] { b0, b1, 0, 0 }, pa = stackalloc int[4] { 255, 255, 255, 0 };
        if (c0 > c1)
        {
            pr[2] = (2 * r0 + r1) / 3; pg[2] = (2 * g0 + g1) / 3; pb[2] = (2 * b0 + b1) / 3;
            pr[3] = (r0 + 2 * r1) / 3; pg[3] = (g0 + 2 * g1) / 3; pb[3] = (b0 + 2 * b1) / 3;
        }
        else
        {
            pr[2] = (r0 + r1) / 2; pg[2] = (g0 + g1) / 2; pb[2] = (b0 + b1) / 2;
            pa[2] = 255; pr[3] = pg[3] = pb[3] = 0; pa[3] = 0;   // 3-colour mode + transparent black
        }
        uint bits = (uint)(src[4] | (src[5] << 8) | (src[6] << 16) | (src[7] << 24));
        for (int p = 0; p < 16; p++)
        {
            int idx = (int)((bits >> (2 * p)) & 3);
            int o = p * 3;
            outRgb[o] = pr[idx]; outRgb[o + 1] = pg[idx]; outRgb[o + 2] = pb[idx]; outA[p] = pa[idx];
        }
    }

    /// <summary>Decodes an imported texture artifact's block/RGBA payload back into RGBA8 pixels.</summary>
    public static byte[] Decode(TexFormat fmt, byte[] data, int w, int h)
    {
        if (fmt == TexFormat.RGBA8) return data;
        byte[] rgba = new byte[w * h * 4];
        int bxs = Math.Max(1, (w + 3) / 4), bys = Math.Max(1, (h + 3) / 4);
        Span<int> rgb = stackalloc int[48];
        Span<int> alpha = stackalloc int[16];
        Span<int> ch0 = stackalloc int[16];
        Span<int> ch1 = stackalloc int[16];
        int stride = fmt == TexFormat.BC1 ? 8 : 16;
        for (int by = 0; by < bys; by++)
        {
            for (int bx = 0; bx < bxs; bx++)
            {
                int off = (by * bxs + bx) * stride;
                switch (fmt)
                {
                    case TexFormat.BC1:
                        DecodeColorBlock(data.AsSpan(off, 8), rgb, alpha);
                        break;
                    case TexFormat.BC3:
                        DecodeChannelBlock(data.AsSpan(off, 8), alpha);
                        DecodeColorBlock(data.AsSpan(off + 8, 8), rgb, ch1); // ch1 used as scratch for colour-block alpha
                        for (int p = 0; p < 16; p++) alpha[p] = alpha[p] * ch1[p] / 255;
                        break;
                    case TexFormat.BC4:
                        DecodeChannelBlock(data.AsSpan(off, 8), ch0);
                        for (int p = 0; p < 16; p++) { int v = ch0[p]; rgb[p * 3] = v; rgb[p * 3 + 1] = v; rgb[p * 3 + 2] = v; alpha[p] = 255; }
                        break;
                    case TexFormat.BC5:
                        DecodeChannelBlock(data.AsSpan(off, 8), ch0);
                        DecodeChannelBlock(data.AsSpan(off + 8, 8), ch1);
                        for (int p = 0; p < 16; p++)
                        {
                            // reconstruct the tangent-space Z so normal maps preview in their familiar blue/lavender look
                            float nx = ch0[p] / 127.5f - 1f, ny = ch1[p] / 127.5f - 1f;
                            float nz = MathF.Sqrt(MathF.Max(0f, 1f - nx * nx - ny * ny));
                            rgb[p * 3] = ch0[p]; rgb[p * 3 + 1] = ch1[p]; rgb[p * 3 + 2] = (int)MathF.Round((nz * 0.5f + 0.5f) * 255f);
                            alpha[p] = 255;
                        }
                        break;
                }
                for (int y = 0; y < 4; y++)
                {
                    int py = by * 4 + y; if (py >= h) break;
                    for (int x = 0; x < 4; x++)
                    {
                        int px = bx * 4 + x; if (px >= w) break;
                        int p = y * 4 + x, o = (py * w + px) * 4;
                        rgba[o] = (byte)rgb[p * 3]; rgba[o + 1] = (byte)rgb[p * 3 + 1]; rgba[o + 2] = (byte)rgb[p * 3 + 2]; rgba[o + 3] = (byte)alpha[p];
                    }
                }
            }
        }
        return rgba;
    }
}

/// <summary>Texture import pipeline: downsample -> mip chain -> backend-aware format selection -> BC compression -> artifact.</summary>
public static class TextureImporter
{
    public const int ImporterVersion = 1;

    public static byte[] Compress(TexFormat fmt, byte[] rgba, int w, int h) => fmt switch
    {
        TexFormat.BC1 => BcEncoder.EncodeBC1(rgba, w, h),
        TexFormat.BC3 => BcEncoder.EncodeBC3(rgba, w, h),
        TexFormat.BC4 => BcEncoder.EncodeBC4(rgba, w, h),
        TexFormat.BC5 => BcEncoder.EncodeBC5(rgba, w, h),
        _ => rgba,
    };

    static bool HasTransparency(byte[] rgba)
    {
        for (int i = 3; i < rgba.Length; i += 4) if (rgba[i] < 255) return true;
        return false;
    }

    /// <summary>Picks the storage format for a texture: explicit override, or automatic by type / alpha usage / backend capability.</summary>
    public static TexFormat ResolveFormat(TextureImportSettings s, byte[] rgba, bool bcSupported)
    {
        if (s.Compression == TextureCompressionMode.None || s.Type == TextureType.UI || !bcSupported) return TexFormat.RGBA8;
        switch (s.Compression)
        {
            case TextureCompressionMode.BC1: return TexFormat.BC1;
            case TextureCompressionMode.BC3: return TexFormat.BC3;
            case TextureCompressionMode.BC4: return TexFormat.BC4;
            case TextureCompressionMode.BC5: return TexFormat.BC5;
        }
        // Automatic (Unity-like): normals -> 2-channel BC5, colours -> BC3 when alpha is used else BC1, linear masks -> BC1
        return s.Type switch
        {
            TextureType.NormalMap => TexFormat.BC5,
            TextureType.LinearData => HasTransparency(rgba) ? TexFormat.BC3 : TexFormat.BC1,
            _ => HasTransparency(rgba) ? TexFormat.BC3 : TexFormat.BC1,
        };
    }

    /// <summary>Builds the import artifact for a decoded source texture.</summary>
    public static TexArtifact Build(Texture2DData src, TextureImportSettings s, bool bcSupported)
    {
        int srcW = src.Width, srcH = src.Height;
        var baseData = src.Downscale(Math.Max(32, s.MaxSize));
        bool mips = s.GenerateMipmaps && s.Type != TextureType.UI;
        var art = new TexArtifact
        {
            Width = baseData.Width, Height = baseData.Height, Srgb = s.Srgb, SourceWidth = srcW, SourceHeight = srcH,
            Format = ResolveFormat(s, baseData.Rgba, bcSupported),
        };
        // WebGPU requires compressed copies to be block aligned (width/height multiples of 4): non-aligned textures stay RGBA8
        if (art.Format != TexFormat.RGBA8 && (art.Width % 4 != 0 || art.Height % 4 != 0)) art.Format = TexFormat.RGBA8;
        // build the RGBA mip chain first (box filter 2x2)
        var levels = new List<(byte[] data, int w, int h)>();
        byte[] cur = baseData.Rgba; int cw = baseData.Width, ch = baseData.Height;
        levels.Add((cur, cw, ch));
        if (mips)
        {
            while (cw > 1 || ch > 1)
            {
                int nw = Math.Max(1, cw / 2), nh = Math.Max(1, ch / 2);
                // block-compressed mips must stay block aligned (>= 4x4 and multiples of 4); the tiny tail mips are omitted
                if (art.Format != TexFormat.RGBA8 && (nw < 4 || nh < 4 || nw % 4 != 0 || nh % 4 != 0)) break;
                byte[] next = DownsampleHalf(cur, cw, ch, nw, nh);
                levels.Add((next, nw, nh));
                cur = next; cw = nw; ch = nh;
            }
        }
        int n = levels.Count;
        art.MipCount = n;
        art.Mips = new byte[n][]; art.MipW = new int[n]; art.MipH = new int[n];
        int total = 0;
        for (int i = 0; i < n; i++)
        {
            var (data, w, h) = levels[i];
            byte[] payload = art.Format == TexFormat.RGBA8 ? data : Compress(art.Format, data, w, h);
            art.Mips[i] = payload; art.MipW[i] = w; art.MipH[i] = h; total += payload.Length;
        }
        art.TotalBytes = total;
        return art;
    }

    static byte[] DownsampleHalf(byte[] src, int w, int h, int nw, int nh)
    {
        byte[] dst = new byte[nw * nh * 4];
        for (int y = 0; y < nh; y++)
        {
            int y0 = Math.Min(h - 1, y * 2), y1 = Math.Min(h - 1, y * 2 + 1);
            for (int x = 0; x < nw; x++)
            {
                int x0 = Math.Min(w - 1, x * 2), x1 = Math.Min(w - 1, x * 2 + 1);
                int i00 = (y0 * w + x0) * 4, i10 = (y0 * w + x1) * 4, i01 = (y1 * w + x0) * 4, i11 = (y1 * w + x1) * 4;
                int o = (y * nw + x) * 4;
                for (int c = 0; c < 4; c++) dst[o + c] = (byte)((src[i00 + c] + src[i10 + c] + src[i01 + c] + src[i11 + c] + 2) >> 2);
            }
        }
        return dst;
    }
}
