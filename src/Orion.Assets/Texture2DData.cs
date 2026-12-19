namespace Orion.Assets;

/// <summary>CPU-side RGBA8 texture asset.</summary>
public sealed class Texture2DData
{
    public string Name = "Texture";
    public int Width;
    public int Height;
    public byte[] Rgba = Array.Empty<byte>();

    public Texture2DData() { }
    public Texture2DData(string name, int width, int height, byte[] rgba) { Name = name; Width = width; Height = height; Rgba = rgba; }

    /// <summary>Box-filtered downscale so the largest dimension equals maxSize (never upscales).</summary>
    public Texture2DData Downscale(int maxSize)
    {
        int maxDim = Math.Max(Width, Height);
        if (maxDim <= maxSize) return new Texture2DData(Name, Width, Height, (byte[])Rgba.Clone());
        float scale = (float)maxSize / maxDim;
        int nw = Math.Max(1, (int)MathF.Round(Width * scale)), nh = Math.Max(1, (int)MathF.Round(Height * scale));
        byte[] dst = new byte[nw * nh * 4];
        float sx = (float)Width / nw, sy = (float)Height / nh;
        for (int y = 0; y < nh; y++)
        {
            int y0 = (int)(y * sy), y1 = Math.Min(Height, Math.Max(y0 + 1, (int)((y + 1) * sy)));
            for (int x = 0; x < nw; x++)
            {
                int x0 = (int)(x * sx), x1 = Math.Min(Width, Math.Max(x0 + 1, (int)((x + 1) * sx)));
                int r = 0, g = 0, b = 0, a = 0, n = 0;
                for (int yy = y0; yy < y1; yy++)
                    for (int xx = x0; xx < x1; xx++)
                    {
                        int i = (yy * Width + xx) * 4;
                        r += Rgba[i]; g += Rgba[i + 1]; b += Rgba[i + 2]; a += Rgba[i + 3]; n++;
                    }
                int o = (y * nw + x) * 4;
                dst[o] = (byte)(r / n); dst[o + 1] = (byte)(g / n); dst[o + 2] = (byte)(b / n); dst[o + 3] = (byte)(a / n);
            }
        }
        return new Texture2DData(Name, nw, nh, dst);
    }

    /// <summary>Fits the image inside a square canvas of size x size (transparent padding), preserving aspect.</summary>
    public Texture2DData FitSquare(int size)
    {
        var small = Downscale(size);
        byte[] dst = new byte[size * size * 4];
        int ox = (size - small.Width) / 2, oy = (size - small.Height) / 2;
        for (int y = 0; y < small.Height; y++)
            Buffer.BlockCopy(small.Rgba, y * small.Width * 4, dst, ((y + oy) * size + ox) * 4, small.Width * 4);
        return new Texture2DData(Name, size, size, dst);
    }

    public static Texture2DData Solid(int w, int h, byte r, byte g, byte b, byte a = 255)
    {
        byte[] px = new byte[w * h * 4];
        for (int i = 0; i < w * h; i++) { px[i * 4] = r; px[i * 4 + 1] = g; px[i * 4 + 2] = b; px[i * 4 + 3] = a; }
        return new Texture2DData("Solid", w, h, px);
    }
}
