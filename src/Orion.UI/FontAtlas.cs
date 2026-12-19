using System.Runtime.InteropServices;
using StbTrueTypeSharp;

namespace Orion.UI;

public struct GlyphInfo
{
    public float U0, V0, U1, V1;
    public int Width, Height;
    public float XOffset, YOffset, Advance;
    public bool Valid;
}

/// <summary>Dynamic SDF-less glyph atlas rasterized with stb_truetype (StbTrueTypeSharp). 1024x1024 R8 atlas, shelf packing.</summary>
public sealed unsafe class FontAtlas : IDisposable
{
    public const int AtlasSize = 1024;
    public byte[] Pixels = new byte[AtlasSize * AtlasSize];
    public bool Dirty = true;

    readonly byte[] _fontData;
    readonly GCHandle _pin;
    StbTrueType.stbtt_fontinfo _info;
    readonly Dictionary<(int cp, int size), GlyphInfo> _cache = new();
    readonly Dictionary<int, float> _scaleCache = new();
    readonly Dictionary<int, (float ascent, float descent, float lineGap)> _vmetrics = new();
    int _penX, _penY, _rowHeight;

    public string FontName { get; private set; } = "";
    public float LineHeight(int pixelSize) { EnsureMetrics(pixelSize, out var asc, out var desc, out var gap); return asc - desc + gap; }
    public float Ascent(int pixelSize) { EnsureMetrics(pixelSize, out var asc, out _, out _); return asc; }

    public FontAtlas(string fontPath, string fallbackPath = null)
    {
        if (!File.Exists(fontPath)) fontPath = fallbackPath;
        if (fontPath == null || !File.Exists(fontPath)) throw new FileNotFoundException("No UI font found");
        FontName = Path.GetFileName(fontPath);
        _fontData = File.ReadAllBytes(fontPath);
        _pin = GCHandle.Alloc(_fontData, GCHandleType.Pinned);
        byte* p = (byte*)_pin.AddrOfPinnedObject();
        _info = new StbTrueType.stbtt_fontinfo();
        int offset = StbTrueType.stbtt_GetFontOffsetForIndex(p, 0);
        if (offset < 0) offset = 0;
        StbTrueType.stbtt_InitFont(_info, p, offset);
    }

    float ScaleFor(int size)
    {
        if (_scaleCache.TryGetValue(size, out var s)) return s;
        s = StbTrueType.stbtt_ScaleForPixelHeight(_info, size);
        _scaleCache[size] = s;
        return s;
    }

    void EnsureMetrics(int size, out float ascent, out float descent, out float lineGap)
    {
        if (_vmetrics.TryGetValue(size, out var m)) { ascent = m.ascent; descent = m.descent; lineGap = m.lineGap; return; }
        int a, d, g;
        StbTrueType.stbtt_GetFontVMetrics(_info, &a, &d, &g);
        float sc = ScaleFor(size);
        ascent = a * sc; descent = d * sc; lineGap = g * sc;
        _vmetrics[size] = (ascent, descent, lineGap);
    }

    /// <summary>Returns glyph metrics, rasterizing on demand into the atlas.</summary>
    public GlyphInfo GetGlyph(int codepoint, int size)
    {
        var key = (codepoint, size);
        if (_cache.TryGetValue(key, out var g)) return g;
        float sc = ScaleFor(size);
        int adv, lsb, w, h, xoff, yoff;
        StbTrueType.stbtt_GetCodepointHMetrics(_info, codepoint, &adv, &lsb);
        byte* bmp = StbTrueType.stbtt_GetCodepointBitmap(_info, 0, sc, codepoint, &w, &h, &xoff, &yoff);
        g = new GlyphInfo { Advance = adv * sc, Width = w, Height = h, XOffset = xoff, YOffset = yoff, Valid = true };
        if (w > 0 && h > 0 && bmp != null)
        {
            if (_penX + w + 1 > AtlasSize) { _penX = 0; _penY += _rowHeight + 1; _rowHeight = 0; }
            if (_penY + h + 1 > AtlasSize) { g.Valid = false; _cache[key] = g; return g; } // atlas full: skip
            for (int y = 0; y < h; y++)
            {
                byte* row = bmp + y * w;
                int dst = (_penY + y) * AtlasSize + _penX;
                for (int x = 0; x < w; x++) Pixels[dst + x] = row[x];
            }
            g.U0 = (float)_penX / AtlasSize; g.V0 = (float)_penY / AtlasSize;
            g.U1 = (float)(_penX + w) / AtlasSize; g.V1 = (float)(_penY + h) / AtlasSize;
            _penX += w + 1;
            if (h > _rowHeight) _rowHeight = h;
            Dirty = true;
        }
        _cache[key] = g;
        return g;
    }

    public float MeasureText(string text, int size, float spacing = 0f)
    {
        if (string.IsNullOrEmpty(text)) return 0f;
        float width = 0f;
        for (int i = 0; i < text.Length; i++)
        {
            var g = GetGlyph(text[i], size);
            width += g.Advance + spacing;
        }
        return width - (spacing > 0 ? spacing : 0f);
    }

    public void Dispose()
    {
        if (_pin.IsAllocated) _pin.Free();
    }
}
