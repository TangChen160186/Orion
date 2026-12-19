using System.Buffers.Binary;

namespace Orion.Rendering;

/// <summary>Decoded Radiance (.hdr) equirectangular image in linear RGB floats.</summary>
public sealed class HdrImage
{
    public int Width, Height;
    public float[] Rgb; // 3 floats per pixel (linear, row 0 = top / +Y pole)

    public static HdrImage Load(string path)
    {
        if (string.IsNullOrEmpty(path) || !File.Exists(path)) return null;
        return FromBytes(File.ReadAllBytes(path));
    }

    /// <summary>Parses a Radiance RGBE file (new-style RLE and flat scanlines).</summary>
    public static HdrImage FromBytes(byte[] data)
    {
        if (data == null || data.Length < 16) return null;
        // ---- header: lines until an empty line (must contain FORMAT=32-bit_rle_rgbe)
        int p = 0, headerEnd = -1;
        while (p < data.Length)
        {
            int e = p;
            while (e < data.Length && data[e] != '\n') e++;
            if (e >= data.Length) return null;
            int len = e - p;
            if (len > 0 && data[p + len - 1] == '\r') len--;
            p = e + 1;
            if (len == 0) { headerEnd = p; break; }
        }
        if (headerEnd < 0) return null;
        // ---- resolution line: "-Y height +X width"
        int width = 0, height = 0;
        {
            int e = headerEnd;
            while (e < data.Length && data[e] != '\n') e++;
            if (e >= data.Length) return null;
            string line = System.Text.Encoding.ASCII.GetString(data, headerEnd, e - headerEnd).Trim();
            var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 4 || parts[0] != "-Y" || parts[2] != "+X" || !int.TryParse(parts[1], out height) || !int.TryParse(parts[3], out width)) return null;
            p = e + 1;
        }
        int pos = p;
        if (width <= 0 || height <= 0 || (long)width * height > 256_000_000L) return null;
        var rgb = new float[width * height * 3];
        var scan = new byte[width * 4];
        for (int y = 0; y < height; y++)
        {
            if (pos + 4 > data.Length) return null;
            bool newRle = width >= 8 && width < 32768 && data[pos] == 2 && data[pos + 1] == 2 && ((data[pos + 2] << 8) | data[pos + 3]) == width && (data[pos + 2] & 0x80) == 0;
            if (newRle)
            {
                pos += 4;
                for (int c = 0; c < 4; c++)
                {
                    int x = 0;
                    while (x < width)
                    {
                        if (pos >= data.Length) return null;
                        int code = data[pos++];
                        if (code > 128)
                        {
                            int count = code - 128;
                            if (count == 0 || x + count > width || pos >= data.Length) return null;
                            byte v = data[pos++];
                            for (int k = 0; k < count; k++) scan[(x++) * 4 + c] = v;
                        }
                        else
                        {
                            int count = code;
                            if (count == 0 || x + count > width || pos + count > data.Length) return null;
                            for (int k = 0; k < count; k++) scan[(x++) * 4 + c] = data[pos++];
                        }
                    }
                }
            }
            else
            {
                // flat RGBE pixels (old format)
                if (pos + width * 4 > data.Length) return null;
                Buffer.BlockCopy(data, pos, scan, 0, width * 4);
                pos += width * 4;
            }
            int o = y * width * 3;
            for (int x = 0; x < width; x++)
            {
                int e = scan[x * 4 + 3];
                if (e == 0) { rgb[o] = rgb[o + 1] = rgb[o + 2] = 0f; }
                else
                {
                    // RGBE -> linear float: colour * 2^(e - 136)
                    float scale = e < 9 ? MathF.ScaleB(1f, e - 136) : BitConverter.Int32BitsToSingle((e - 136 + 127) << 23);
                    rgb[o] = scan[x * 4] * scale;
                    rgb[o + 1] = scan[x * 4 + 1] * scale;
                    rgb[o + 2] = scan[x * 4 + 2] * scale;
                }
                o += 3;
            }
        }
        return new HdrImage { Width = width, Height = height, Rgb = rgb };
    }
}

/// <summary>CPU-side processed environment map: half-float RGBA mip chain (box filtered equirect, for roughness-driven
/// specular lookups) plus SH9 diffuse irradiance coefficients already folded with the cosine lobe (l=0: 1, l=1: 2/3, l=2: 1/4).</summary>
public sealed class EnvironmentMapData
{
    public int Width, Height, MipCount;
    public int[] MipW = Array.Empty<int>(), MipH = Array.Empty<int>();
    public byte[][] MipRgba16F;      // mip 0..MipCount-1, 8 bytes per texel (RGBA half)
    public float[] Sh = new float[9 * 3]; // 9 coefficients x rgb
    public float MaxLuminance;

    public static EnvironmentMapData Build(HdrImage img)
    {
        if (img == null || img.Width <= 0 || img.Height <= 0) return null;
        var env = new EnvironmentMapData { Width = img.Width, Height = img.Height };
        // ---- SH9 irradiance from a strided sample of the base level
        int stepX = Math.Max(1, img.Width / 128), stepY = Math.Max(1, img.Height / 64);
        double dOmega = (2.0 * Math.PI / img.Width) * (Math.PI / img.Height);
        double[] shR = new double[9], shG = new double[9], shB = new double[9];
        for (int y = 0; y < img.Height; y += stepY)
        {
            double theta = (y + 0.5) / img.Height * Math.PI; // 0 = +Y pole
            double sinT = Math.Sin(theta), cosT = Math.Cos(theta);
            for (int x = 0; x < img.Width; x += stepX)
            {
                double phi = ((x + 0.5) / img.Width - 0.5) * 2.0 * Math.PI;
                double dx = sinT * Math.Sin(phi), dy = cosT, dz = -sinT * Math.Cos(phi);
                int o = (y * img.Width + x) * 3;
                double r = img.Rgb[o], g = img.Rgb[o + 1], b = img.Rgb[o + 2];
                double w = dOmega * sinT * stepX * stepY;
                double[] Y =
                {
                    0.282095,
                    0.488603 * dy, 0.488603 * dz, 0.488603 * dx,
                    1.092548 * dx * dy, 1.092548 * dy * dz, 0.315392 * (3.0 * dz * dz - 1.0),
                    1.092548 * dx * dz, 0.546274 * (dx * dx - dy * dy),
                };
                for (int k = 0; k < 9; k++) { shR[k] += r * Y[k] * w; shG[k] += g * Y[k] * w; shB[k] += b * Y[k] * w; }
            }
        }
        double[] lobe = { 1.0, 2.0 / 3.0, 2.0 / 3.0, 2.0 / 3.0, 0.25, 0.25, 0.25, 0.25, 0.25 };
        for (int k = 0; k < 9; k++)
        {
            env.Sh[k * 3] = (float)(shR[k] * lobe[k]);
            env.Sh[k * 3 + 1] = (float)(shG[k] * lobe[k]);
            env.Sh[k * 3 + 2] = (float)(shB[k] * lobe[k]);
        }
        // ---- mip chain (box filter in linear space)
        var levels = new List<(int w, int h, float[] rgb)>();
        int cw = img.Width, ch = img.Height;
        var cur = img.Rgb;
        levels.Add((cw, ch, cur));
        while (cw > 16 && ch > 8)
        {
            int nw = Math.Max(1, cw / 2), nh = Math.Max(1, ch / 2);
            var next = new float[nw * nh * 3];
            for (int y = 0; y < nh; y++)
            {
                int y0 = Math.Min(ch - 1, y * 2), y1 = Math.Min(ch - 1, y * 2 + 1);
                for (int x = 0; x < nw; x++)
                {
                    int x0 = Math.Min(cw - 1, x * 2), x1 = Math.Min(cw - 1, x * 2 + 1);
                    int a = (y0 * cw + x0) * 3, b = (y0 * cw + x1) * 3, c = (y1 * cw + x0) * 3, d = (y1 * cw + x1) * 3;
                    int o = (y * nw + x) * 3;
                    next[o] = 0.25f * (cur[a] + cur[b] + cur[c] + cur[d]);
                    next[o + 1] = 0.25f * (cur[a + 1] + cur[b + 1] + cur[c + 1] + cur[d + 1]);
                    next[o + 2] = 0.25f * (cur[a + 2] + cur[b + 2] + cur[c + 2] + cur[d + 2]);
                }
            }
            cur = next; cw = nw; ch = nh;
            levels.Add((cw, ch, cur));
        }
        env.MipCount = levels.Count;
        env.MipW = new int[levels.Count];
        env.MipH = new int[levels.Count];
        env.MipRgba16F = new byte[levels.Count][];
        float maxLum = 0f;
        for (int m = 0; m < levels.Count; m++)
        {
            var (w, h, rgb) = levels[m];
            env.MipW[m] = w; env.MipH[m] = h;
            var bytes = new byte[w * h * 8];
            for (int i = 0, o = 0; i < w * h; i++, o += 3)
            {
                float r = rgb[o], g = rgb[o + 1], b = rgb[o + 2];
                if (m == 0)
                {
                    float lum = 0.2126f * r + 0.7152f * g + 0.0722f * b;
                    if (lum > maxLum) maxLum = lum;
                }
                int d = i * 8;
                WriteHalf(bytes, d, r); WriteHalf(bytes, d + 2, g); WriteHalf(bytes, d + 4, b); WriteHalf(bytes, d + 6, 1f);
            }
            env.MipRgba16F[m] = bytes;
        }
        env.MaxLuminance = maxLum;
        return env;
    }

    public static void WriteHalf(byte[] dst, int offset, float v)
    {
        ushort bits = BitConverter.HalfToUInt16Bits((Half)v);
        dst[offset] = (byte)(bits & 0xFF);
        dst[offset + 1] = (byte)(bits >> 8);
    }

    /// <summary>Packs the 27 SH floats into 9 data rows (x = coefficient rgb, w = 0).</summary>
    public (Vector4, Vector4, Vector4, Vector4, Vector4, Vector4, Vector4, Vector4, Vector4) ShVectors()
    {
        Vector4 V(int k) => new(Sh[k * 3], Sh[k * 3 + 1], Sh[k * 3 + 2], 0f);
        return (V(0), V(1), V(2), V(3), V(4), V(5), V(6), V(7), V(8));
    }
}
