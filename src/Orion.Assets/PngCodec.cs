using System.IO.Compression;
using System.Text;

namespace Orion.Assets;

/// <summary>Minimal dependency-free PNG codec (8-bit, non-interlaced; decode RGB/RGBA/Gray/GrayAlpha; encode RGBA).</summary>
public static class PngCodec
{
    static readonly byte[] Signature = { 137, 80, 78, 71, 13, 10, 26, 10 };

    public static (int width, int height, byte[] rgba) Decode(byte[] data)
    {
        if (data.Length < 8 || data[0] != 137 || data[1] != 80) throw new InvalidDataException("Not a PNG file");
        int pos = 8; int width = 0, height = 0, bitDepth = 8, colorType = 6; byte[] palette = null; byte[] trns = null;
        using var idat = new MemoryStream();
        while (pos + 8 <= data.Length)
        {
            int len = (data[pos] << 24) | (data[pos + 1] << 16) | (data[pos + 2] << 8) | data[pos + 3];
            string type = Encoding.ASCII.GetString(data, pos + 4, 4);
            int dstart = pos + 8;
            if (type == "IHDR")
            {
                width = ReadBE(data, dstart); height = ReadBE(data, dstart + 4);
                bitDepth = data[dstart + 8]; colorType = data[dstart + 9];
                if (data[dstart + 12] != 0) throw new NotSupportedException("Interlaced PNG is not supported");
            }
            else if (type == "PLTE") { palette = new byte[len]; Array.Copy(data, dstart, palette, 0, len); }
            else if (type == "tRNS") { trns = new byte[len]; Array.Copy(data, dstart, trns, 0, len); }
            else if (type == "IDAT") idat.Write(data, dstart, len);
            else if (type == "IEND") break;
            pos = dstart + len + 4;
        }
        if (bitDepth != 8) throw new NotSupportedException($"PNG bit depth {bitDepth} not supported");
        int channels = colorType switch { 0 => 1, 2 => 3, 3 => 1, 4 => 2, 6 => 4, _ => throw new NotSupportedException("PNG color type " + colorType) };
        int stride = width * channels;
        byte[] raw = new byte[height * (stride + 1)];
        idat.Position = 0;
        using (var z = new ZLibStream(idat, CompressionMode.Decompress)) { int read = 0; while (read < raw.Length) { int n = z.Read(raw, read, raw.Length - read); if (n <= 0) break; read += n; } }
        byte[] pixels = new byte[height * stride];
        int bpp = channels;
        for (int y = 0; y < height; y++)
        {
            int f = raw[y * (stride + 1)];
            int src = y * (stride + 1) + 1, dst = y * stride, prev = (y - 1) * stride;
            for (int x = 0; x < stride; x++)
            {
                int a = x >= bpp ? pixels[dst + x - bpp] : 0;
                int b = y > 0 ? pixels[prev + x] : 0;
                int c = (x >= bpp && y > 0) ? pixels[prev + x - bpp] : 0;
                int rawByte = raw[src + x];
                int val = f switch
                {
                    0 => rawByte,
                    1 => rawByte + a,
                    2 => rawByte + b,
                    3 => rawByte + ((a + b) >> 1),
                    4 => rawByte + Paeth(a, b, c),
                    _ => throw new InvalidDataException("Bad PNG filter " + f)
                };
                pixels[dst + x] = (byte)val;
            }
        }
        byte[] rgba = new byte[width * height * 4];
        for (int i = 0, n = width * height; i < n; i++)
        {
            byte r, g, b, a = 255;
            switch (colorType)
            {
                case 0: r = g = b = pixels[i]; break;
                case 4: r = g = b = pixels[i * 2]; a = pixels[i * 2 + 1]; break;
                case 2: r = pixels[i * 3]; g = pixels[i * 3 + 1]; b = pixels[i * 3 + 2]; break;
                case 3:
                    int idx = pixels[i]; r = palette[idx * 3]; g = palette[idx * 3 + 1]; b = palette[idx * 3 + 2];
                    if (trns != null && idx < trns.Length) a = trns[idx];
                    break;
                default: r = pixels[i * 4]; g = pixels[i * 4 + 1]; b = pixels[i * 4 + 2]; a = pixels[i * 4 + 3]; break;
            }
            rgba[i * 4] = r; rgba[i * 4 + 1] = g; rgba[i * 4 + 2] = b; rgba[i * 4 + 3] = a;
        }
        return (width, height, rgba);
    }

    static int Paeth(int a, int b, int c)
    {
        int p = a + b - c, pa = Math.Abs(p - a), pb = Math.Abs(p - b), pc = Math.Abs(p - c);
        return pa <= pb && pa <= pc ? a : (pb <= pc ? b : c);
    }
    static int ReadBE(byte[] d, int p) => (d[p] << 24) | (d[p + 1] << 16) | (d[p + 2] << 8) | d[p + 3];

    public static byte[] Encode(int width, int height, byte[] rgba)
    {
        using var ms = new MemoryStream();
        ms.Write(Signature, 0, 8);
        // IHDR
        using (var ihdr = new MemoryStream())
        {
            WriteBE(ihdr, width); WriteBE(ihdr, height);
            ihdr.WriteByte(8); ihdr.WriteByte(6); ihdr.WriteByte(0); ihdr.WriteByte(0); ihdr.WriteByte(0);
            WriteChunk(ms, "IHDR", ihdr.ToArray());
        }
        // raw scanlines with filter 0 (fast) — use Sub filter for better compression
        int stride = width * 4;
        byte[] raw = new byte[height * (stride + 1)];
        for (int y = 0; y < height; y++)
        {
            int o = y * (stride + 1); raw[o] = 1; // Sub
            int row = y * stride;
            for (int x = 0; x < stride; x++)
            {
                int cur = rgba[row + x];
                int left = x >= 4 ? rgba[row + x - 4] : 0;
                raw[o + 1 + x] = (byte)(cur - left);
            }
        }
        byte[] compressed;
        using (var cm = new MemoryStream())
        {
            cm.WriteByte(0x78); cm.WriteByte(0x9C);
            using (var ds = new DeflateStream(cm, CompressionLevel.Optimal, true)) ds.Write(raw, 0, raw.Length);
            uint adler = Adler32(raw);
            cm.WriteByte((byte)(adler >> 24)); cm.WriteByte((byte)(adler >> 16)); cm.WriteByte((byte)(adler >> 8)); cm.WriteByte((byte)adler);
            compressed = cm.ToArray();
        }
        WriteChunk(ms, "IDAT", compressed);
        WriteChunk(ms, "IEND", Array.Empty<byte>());
        return ms.ToArray();
    }

    static void WriteBE(Stream s, int v) { s.WriteByte((byte)(v >> 24)); s.WriteByte((byte)(v >> 16)); s.WriteByte((byte)(v >> 8)); s.WriteByte((byte)v); }
    static void WriteChunk(Stream s, string type, byte[] data)
    {
        WriteBE(s, data.Length);
        byte[] t = Encoding.ASCII.GetBytes(type);
        s.Write(t, 0, 4); s.Write(data, 0, data.Length);
        uint crc = Crc32(t, data);
        WriteBE(s, (int)crc);
    }
    static uint[] s_CrcTable;
    static uint Crc32(byte[] type, byte[] data)
    {
        if (s_CrcTable == null)
        {
            s_CrcTable = new uint[256];
            for (uint n = 0; n < 256; n++) { uint c = n; for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1; s_CrcTable[n] = c; }
        }
        uint crc = 0xFFFFFFFFu;
        foreach (byte b in type) crc = s_CrcTable[(crc ^ b) & 0xFF] ^ (crc >> 8);
        foreach (byte b in data) crc = s_CrcTable[(crc ^ b) & 0xFF] ^ (crc >> 8);
        return crc ^ 0xFFFFFFFFu;
    }
    static uint Adler32(byte[] data)
    {
        uint a = 1, b = 0;
        foreach (byte x in data) { a = (a + x) % 65521; b = (b + a) % 65521; }
        return (b << 16) | a;
    }
}
