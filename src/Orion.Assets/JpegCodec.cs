namespace Orion.Assets;

/// <summary>Minimal baseline JPEG decoder (SOF0 sequential DCT, Huffman, 8-bit, greyscale or YCbCr with any 1..2x chroma
/// subsampling, optional restart intervals). Used by the texture importer for .jpg / .jpeg assets.</summary>
public static class JpegCodec
{
    static readonly int[] ZigZag = {
        0, 1, 8, 16, 9, 2, 3, 10, 17, 24, 32, 25, 18, 11, 4, 5,
        12, 19, 26, 33, 40, 48, 41, 34, 27, 20, 13, 6, 7, 14, 21, 28,
        35, 42, 49, 56, 57, 50, 43, 36, 29, 22, 15, 23, 30, 37, 44, 51,
        58, 59, 52, 45, 38, 31, 39, 46, 53, 60, 61, 54, 47, 55, 62, 63
    };

    sealed class HuffTable
    {
        public readonly Dictionary<uint, int> Map = new(); // (length<<16 | code) -> symbol
        public int MaxLen = 0;
        public void Build(byte[] counts, byte[] symbols)
        {
            int code = 0, k = 0;
            for (int len = 1; len <= 16; len++)
            {
                for (int i = 0; i < counts[len - 1]; i++)
                {
                    if (k >= symbols.Length) break;
                    Map[((uint)len << 16) | (uint)code] = symbols[k++];
                    code++;
                }
                code <<= 1;
                if (counts[len - 1] > 0) MaxLen = len;
            }
        }
    }

    sealed class Component
    {
        public int Id, H = 1, V = 1, Tq;
        public int DcTable, AcTable;
        public int Pred;
        public int BlocksW, BlocksH;
        public byte[] Plane = Array.Empty<byte>(); // BlocksW*8 x BlocksH*8 samples
        public int PlaneW, PlaneH;
    }

    sealed class BitReader
    {
        readonly byte[] _d; int _p; int _bitBuf, _bitCount;
        public BitReader(byte[] data, int pos) { _d = data; _p = pos; }
        public int Position => _p;
        public void Align() { _bitBuf = 0; _bitCount = 0; }
        public int ReadBit()
        {
            if (_bitCount == 0)
            {
                if (_p >= _d.Length) return 0;
                byte b = _d[_p++];
                if (b == 0xFF)
                {
                    if (_p < _d.Length && _d[_p] == 0x00) _p++; // byte stuffing
                    else { _p--; return 0; } // marker: feed zeros
                }
                _bitBuf = b; _bitCount = 8;
            }
            _bitCount--;
            return (_bitBuf >> _bitCount) & 1;
        }
        public int ReadBits(int n)
        {
            int v = 0;
            for (int i = 0; i < n; i++) v = (v << 1) | ReadBit();
            return v;
        }
        public int Decode(HuffTable t)
        {
            int code = 0;
            for (int len = 1; len <= 16; len++)
            {
                code = (code << 1) | ReadBit();
                if (t.Map.TryGetValue(((uint)len << 16) | (uint)code, out int sym)) return sym;
            }
            return 0;
        }
        public bool SkipToMarker(out byte marker)
        {
            // align to byte then scan for FF xx (non-00)
            Align();
            while (_p < _d.Length)
            {
                if (_d[_p] == 0xFF)
                {
                    int q = _p + 1;
                    while (q < _d.Length && _d[q] == 0xFF) q++;
                    if (q < _d.Length)
                    {
                        byte m = _d[q];
                        if (m == 0) { _p = q + 1; continue; }
                        _p = q + 1; marker = m; return true;
                    }
                }
                _p++;
            }
            marker = 0xD9; return false;
        }
    }

    public static (int width, int height, byte[] rgba) Decode(byte[] data)
    {
        if (data == null || data.Length < 4 || data[0] != 0xFF || data[1] != 0xD8) throw new InvalidDataException("Not a JPEG file");
        int width = 0, height = 0, compCount = 0, restartInterval = 0;
        var comps = new List<Component>();
        var qt = new int[4][];
        var dcTabs = new HuffTable[4];
        var acTabs = new HuffTable[4];
        int hMax = 1, vMax = 1;
        int p = 2;
        byte[] scanData = null; int scanPos = 0; int scanCompCount = 0; var scanComps = new List<(int comp, int dc, int ac)>();

        void ParseSegment()
        {
            while (p < data.Length - 1)
            {
                if (data[p] != 0xFF) { p++; continue; }
                byte marker = data[++p];
                while (marker == 0xFF && p < data.Length - 1) marker = data[++p];
                p++;
                if (marker == 0xD8 || marker == 0x01 || (marker >= 0xD0 && marker <= 0xD7)) continue;
                if (marker == 0xD9) return;
                if (marker == 0xDA) // SOS
                {
                    int len = (data[p] << 8) | data[p + 1]; int q = p + 2;
                    int ns = data[q++];
                    for (int i = 0; i < ns; i++)
                    {
                        int cid = data[q++]; int sel = data[q++];
                        scanComps.Add((cid, sel >> 4, sel & 0x0F));
                    }
                    q += 3; // Ss, Se, Ah/Al
                    p = q;
                    scanCompCount = ns;
                    // entropy coded data starts at p; find next real marker (not FF00 / RST)
                    scanPos = p;
                    int e = p;
                    while (e < data.Length - 1)
                    {
                        if (data[e] == 0xFF)
                        {
                            byte nb = data[e + 1];
                            if (nb == 0x00) { e += 2; continue; }
                            if (nb >= 0xD0 && nb <= 0xD7) { e += 2; continue; }
                            break;
                        }
                        e++;
                    }
                    scanData = data;
                    p = e;
                    return;
                }
                if (p + 2 > data.Length) return;
                int segLen = (data[p] << 8) | data[p + 1];
                int segStart = p + 2, segEnd = p + segLen;
                if (segEnd > data.Length) return;
                switch (marker)
                {
                    case 0xC0: case 0xC1: // SOF0 / SOF1 baseline
                        height = (data[segStart + 1] << 8) | data[segStart + 2];
                        width = (data[segStart + 3] << 8) | data[segStart + 4];
                        compCount = data[segStart + 5];
                        int o = segStart + 6;
                        for (int i = 0; i < compCount; i++)
                        {
                            var c = new Component { Id = data[o], H = data[o + 1] >> 4, V = data[o + 1] & 0x0F, Tq = data[o + 2] };
                            if (c.H < 1) c.H = 1; if (c.V < 1) c.V = 1;
                            hMax = Math.Max(hMax, c.H); vMax = Math.Max(vMax, c.V);
                            comps.Add(c); o += 3;
                        }
                        break;
                    case 0xC2: throw new NotSupportedException("Progressive JPEG is not supported");
                    case 0xC4: // DHT
                        {
                            int q = segStart;
                            while (q < segEnd)
                            {
                                int cls = data[q] >> 4, id = data[q] & 0x0F; q++;
                                var counts = new byte[16];
                                int total = 0;
                                for (int i = 0; i < 16; i++) { counts[i] = data[q + i]; total += counts[i]; }
                                q += 16;
                                var syms = new byte[total];
                                for (int i = 0; i < total; i++) syms[i] = data[q + i];
                                q += total;
                                var t = new HuffTable(); t.Build(counts, syms);
                                if (id < 4) { if (cls == 0) dcTabs[id] = t; else acTabs[id] = t; }
                            }
                        }
                        break;
                    case 0xDB: // DQT
                        {
                            int q = segStart;
                            while (q < segEnd)
                            {
                                int pq = data[q] >> 4, tq = data[q] & 0x0F; q++;
                                var tbl = new int[64];
                                for (int i = 0; i < 64; i++)
                                {
                                    if (pq == 0) tbl[ZigZag[i]] = data[q++];
                                    else { tbl[ZigZag[i]] = (data[q] << 8) | data[q + 1]; q += 2; }
                                }
                                if (tq < 4) qt[tq] = tbl;
                            }
                        }
                        break;
                    case 0xDD: restartInterval = (data[segStart] << 8) | data[segStart + 1]; break;
                }
                p = segEnd;
            }
        }
        ParseSegment();
        if (width <= 0 || height <= 0 || compCount == 0 || scanData == null) throw new InvalidDataException("Unsupported or truncated JPEG");
        if (hMax > 2 || vMax > 2) throw new NotSupportedException("Unsupported JPEG chroma subsampling");
        foreach (var c in comps)
        {
            c.BlocksW = (int)Math.Ceiling(width * (double)c.H / hMax / 8.0);
            c.BlocksH = (int)Math.Ceiling(height * (double)c.V / vMax / 8.0);
            c.PlaneW = c.BlocksW * 8; c.PlaneH = c.BlocksH * 8;
            c.Plane = new byte[c.PlaneW * c.PlaneH];
        }
        // map scan selection to components
        foreach (var sc in scanComps)
        {
            var comp = comps.FirstOrDefault(c => c.Id == sc.comp) ?? comps[Math.Min(comps.IndexOf(comps[0]), comps.Count - 1)];
            comp.DcTable = sc.dc; comp.AcTable = sc.ac;
        }

        int mcuW = hMax * 8, mcuH = vMax * 8;
        int mcusX = (width + mcuW - 1) / mcuW;
        int mcusY = (height + mcuH - 1) / mcuH;
        var br = new BitReader(scanData, scanPos);
        var block = new float[64];
        int mcuSinceRestart = 0;
        for (int my = 0; my < mcusY; my++)
        {
            for (int mx = 0; mx < mcusX; mx++)
            {
                if (restartInterval > 0 && mcuSinceRestart == restartInterval)
                {
                    // expect RST marker: align + skip marker via reader
                    br.Align();
                    // scan to next RSTn
                    while (br.Position < scanData.Length - 1)
                    {
                        if (scanData[br.Position] == 0xFF && scanData[br.Position + 1] >= 0xD0 && scanData[br.Position + 1] <= 0xD7)
                        {
                            br = new BitReader(scanData, br.Position + 2);
                            break;
                        }
                    }
                    foreach (var c in comps) c.Pred = 0;
                    mcuSinceRestart = 0;
                }
                foreach (var c in comps)
                {
                    int bh = c.H, bv = c.V;
                    for (int by = 0; by < bv; by++)
                        for (int bx = 0; bx < bh; bx++)
                        {
                            DecodeBlock(br, c, dcTabs[c.DcTable], acTabs[c.AcTable], qt[c.Tq] ?? new int[64], block);
                            int dstX = (mx * bh + bx) * 8;
                            int dstY = (my * bv + by) * 8;
                            for (int yy = 0; yy < 8; yy++)
                                for (int xx = 0; xx < 8; xx++)
                                {
                                    int px = dstX + xx, py = dstY + yy;
                                    if (px < c.PlaneW && py < c.PlaneH)
                                    {
                                        int v = (int)MathF.Round(block[yy * 8 + xx] + 128f);
                                        c.Plane[py * c.PlaneW + px] = (byte)Math.Clamp(v, 0, 255);
                                    }
                                }
                        }
                }
                mcuSinceRestart++;
            }
        }

        // ---- upsample + colour convert
        var rgba = new byte[width * height * 4];
        if (comps.Count == 1)
        {
            var c = comps[0];
            for (int y = 0; y < height; y++)
                for (int x = 0; x < width; x++)
                {
                    int sx = x * c.H / hMax, sy = y * c.V / vMax;
                    byte v = c.Plane[Math.Min(c.PlaneH - 1, sy) * c.PlaneW + Math.Min(c.PlaneW - 1, sx)];
                    int o = (y * width + x) * 4;
                    rgba[o] = v; rgba[o + 1] = v; rgba[o + 2] = v; rgba[o + 3] = 255;
                }
            return (width, height, rgba);
        }
        var Y = comps[0]; var Cb = comps[1]; var Cr = comps[2];
        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
            {
                int yv = Y.Plane[Math.Min(Y.PlaneH - 1, y * Y.V / vMax) * Y.PlaneW + Math.Min(Y.PlaneW - 1, x * Y.H / hMax)];
                int cbv = Cb.Plane[Math.Min(Cb.PlaneH - 1, y * Cb.V / vMax) * Cb.PlaneW + Math.Min(Cb.PlaneW - 1, x * Cb.H / hMax)] - 128;
                int crv = Cr.Plane[Math.Min(Cr.PlaneH - 1, y * Cr.V / vMax) * Cr.PlaneW + Math.Min(Cr.PlaneW - 1, x * Cr.H / hMax)] - 128;
                int r = (int)MathF.Round(yv + 1.402f * crv);
                int g = (int)MathF.Round(yv - 0.344136f * cbv - 0.714136f * crv);
                int b = (int)MathF.Round(yv + 1.772f * cbv);
                int o = (y * width + x) * 4;
                rgba[o] = (byte)Math.Clamp(r, 0, 255);
                rgba[o + 1] = (byte)Math.Clamp(g, 0, 255);
                rgba[o + 2] = (byte)Math.Clamp(b, 0, 255);
                rgba[o + 3] = 255;
            }
        return (width, height, rgba);
    }

    static void DecodeBlock(BitReader br, Component c, HuffTable dc, HuffTable ac, int[] q, float[] outBlock)
    {
        Array.Clear(outBlock, 0, 64);
        int t = br.Decode(dc);
        int diff = t == 0 ? 0 : Extend(br.ReadBits(t), t);
        c.Pred += diff;
        outBlock[0] = c.Pred * q[0];
        int k = 1;
        while (k < 64)
        {
            int rs = br.Decode(ac);
            int r = rs >> 4, s = rs & 15;
            if (s == 0)
            {
                if (r == 15) { k += 16; continue; }
                break; // EOB
            }
            k += r;
            if (k >= 64) break;
            int coeff = Extend(br.ReadBits(s), s);
            outBlock[ZigZag[k]] = coeff * q[ZigZag[k]];
            k++;
        }
        Idct8x8(outBlock);
    }

    static int Extend(int v, int t) => v < (1 << (t - 1)) ? v - (1 << t) + 1 : v;

    static readonly float[] CosTable = BuildCos();
    static float[] BuildCos()
    {
        var t = new float[64];
        for (int u = 0; u < 8; u++)
            for (int x = 0; x < 8; x++)
                t[u * 8 + x] = MathF.Cos((2 * x + 1) * u * MathF.PI / 16f) * (u == 0 ? 0.70710678f : 1f) * 0.5f;
        return t;
    }

    static void Idct8x8(float[] b)
    {
        var tmp = new float[64];
        // rows: 1D IDCT along x
        for (int y = 0; y < 8; y++)
            for (int x = 0; x < 8; x++)
            {
                float s = 0;
                for (int u = 0; u < 8; u++) s += b[y * 8 + u] * CosTable[u * 8 + x];
                tmp[y * 8 + x] = s;
            }
        // columns
        for (int x = 0; x < 8; x++)
            for (int y = 0; y < 8; y++)
            {
                float s = 0;
                for (int v = 0; v < 8; v++) s += tmp[v * 8 + x] * CosTable[v * 8 + y];
                b[y * 8 + x] = s;
            }
    }
}
