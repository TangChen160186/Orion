using System.Runtime.InteropServices;

namespace Orion;

[StructLayout(LayoutKind.Sequential)]
public struct Color
{
    public float r, g, b, a;
    public Color(float r, float g, float b, float a = 1f) { this.r = r; this.g = g; this.b = b; this.a = a; }
    public static Color white => new(1, 1, 1, 1);
    public static Color black => new(0, 0, 0, 1);
    public static Color clear => new(0, 0, 0, 0);
    public static Color red => new(1, 0, 0, 1);
    public static Color green => new(0, 1, 0, 1);
    public static Color blue => new(0, 0, 1, 1);
    public static Color yellow => new(1, 0.92f, 0.016f, 1);
    public static Color cyan => new(0, 1, 1, 1);
    public static Color magenta => new(1, 0, 1, 1);
    public static Color gray => new(0.5f, 0.5f, 0.5f, 1);
    public static Color grey => gray;

    public static Color FromBytes(byte r, byte g, byte b, byte a = 255) => new(r / 255f, g / 255f, b / 255f, a / 255f);
    public static Color Hex(uint rgb, float alpha = 1f) => new(((rgb >> 16) & 0xFF) / 255f, ((rgb >> 8) & 0xFF) / 255f, (rgb & 0xFF) / 255f, alpha);
    public static Color Lerp(Color x, Color y, float t) { t = Mathf.Clamp01(t); return new(x.r + (y.r - x.r) * t, x.g + (y.g - x.g) * t, x.b + (y.b - x.b) * t, x.a + (y.a - x.a) * t); }
    public Color WithAlpha(float alpha) => new(r, g, b, alpha);
    public Color Linear => new(MathF.Pow(MathF.Max(r, 0), 2.2f), MathF.Pow(MathF.Max(g, 0), 2.2f), MathF.Pow(MathF.Max(b, 0), 2.2f), a);
    public Vector3 linearRgb => new(MathF.Pow(MathF.Max(r, 0), 2.2f), MathF.Pow(MathF.Max(g, 0), 2.2f), MathF.Pow(MathF.Max(b, 0), 2.2f));
    public uint ToUint() => ((uint)(Mathf.Clamp01(a) * 255f + 0.5f) << 24) | ((uint)(Mathf.Clamp01(r) * 255f + 0.5f) << 16) | ((uint)(Mathf.Clamp01(g) * 255f + 0.5f) << 8) | (uint)(Mathf.Clamp01(b) * 255f + 0.5f);

    public static Color operator *(Color c, float d) => new(c.r * d, c.g * d, c.b * d, c.a * d);
    public static Color operator *(Color a, Color b) => new(a.r * b.r, a.g * b.g, a.b * b.b, a.a * b.a);
    public static Color operator +(Color a, Color b) => new(a.r + b.r, a.g + b.g, a.b + b.b, a.a + b.a);
    public static implicit operator Color(Vector4 v) => new(v.x, v.y, v.z, v.w);
    public static implicit operator Vector4(Color c) => new(c.r, c.g, c.b, c.a);
    public static implicit operator Color(Vector3 v) => new(v.x, v.y, v.z, 1f);
    public static implicit operator Vector3(Color c) => new(c.r, c.g, c.b);
    public override string ToString() => $"RGBA({r:F2}, {g:F2}, {b:F2}, {a:F2})";
}

public struct Color32
{
    public byte r, g, b, a;
    public Color32(byte r, byte g, byte b, byte a = 255) { this.r = r; this.g = g; this.b = b; this.a = a; }
    public static implicit operator Color32(Color c) => new((byte)(Mathf.Clamp01(c.r) * 255f + 0.5f), (byte)(Mathf.Clamp01(c.g) * 255f + 0.5f), (byte)(Mathf.Clamp01(c.b) * 255f + 0.5f), (byte)(Mathf.Clamp01(c.a) * 255f + 0.5f));
    public static implicit operator Color(Color32 c) => Color.FromBytes(c.r, c.g, c.b, c.a);
}

public struct Rect
{
    public float x, y, width, height;
    public Rect(float x, float y, float width, float height) { this.x = x; this.y = y; this.width = width; this.height = height; }
    public static Rect zero => new(0, 0, 0, 0);
    public float xMin { get => x; set { float r = xMax; x = value; width = r - x; } }
    public float yMin { get => y; set { float b = yMax; y = value; height = b - y; } }
    public float xMax { get => x + width; set => width = value - x; }
    public float yMax { get => y + height; set => height = value - y; }
    public Vector2 position { get => new(x, y); set { x = value.x; y = value.y; } }
    public Vector2 size { get => new(width, height); set { width = value.x; height = value.y; } }
    public Vector2 center => new(x + width * 0.5f, y + height * 0.5f);
    public Vector2 min => new(x, y);
    public Vector2 max => new(x + width, y + height);
    public bool Contains(Vector2 p) => p.x >= x && p.x < x + width && p.y >= y && p.y < y + height;
    public bool Contains(float px, float py) => px >= x && px < x + width && py >= y && py < y + height;
    public bool Overlaps(Rect o) => o.x < xMax && o.xMax > x && o.y < yMax && o.yMax > y;
    public Rect Inset(float dx, float dy) => new(x + dx, y + dy, width - dx * 2, height - dy * 2);
    public Rect Inset(float d) => Inset(d, d);
    public Rect Expand(float d) => new(x - d, y - d, width + d * 2, height + d * 2);
    public Rect Offset(float dx, float dy) => new(x + dx, y + dy, width, height);
    public Rect Intersect(Rect o)
    {
        float x0 = MathF.Max(x, o.x), y0 = MathF.Max(y, o.y), x1 = MathF.Min(xMax, o.xMax), y1 = MathF.Min(yMax, o.yMax);
        return x1 > x0 && y1 > y0 ? new Rect(x0, y0, x1 - x0, y1 - y0) : new Rect(x, y, 0, 0);
    }
    public override string ToString() => $"(x:{x:F1}, y:{y:F1}, w:{width:F1}, h:{height:F1})";
}

public struct Bounds
{
    public Vector3 center, extents;
    public Bounds(Vector3 center, Vector3 size) { this.center = center; extents = size * 0.5f; }
    public Vector3 size { get => extents * 2f; set => extents = value * 0.5f; }
    public Vector3 min { get => center - extents; set { Vector3 mx = max; center = (value + mx) * 0.5f; extents = (mx - value) * 0.5f; } }
    public Vector3 max { get => center + extents; set { Vector3 mn = min; center = (mn + value) * 0.5f; extents = (value - mn) * 0.5f; } }
    public void Encapsulate(Vector3 p) { Vector3 mn = Vector3.Min(min, p), mx = Vector3.Max(max, p); SetMinMax(mn, mx); }
    public void Encapsulate(Bounds b) { Vector3 mn = Vector3.Min(min, b.min), mx = Vector3.Max(max, b.max); SetMinMax(mn, mx); }
    void SetMinMax(Vector3 mn, Vector3 mx) { center = (mn + mx) * 0.5f; extents = (mx - mn) * 0.5f; }
    public bool Contains(Vector3 p) => p.x >= min.x && p.x <= max.x && p.y >= min.y && p.y <= max.y && p.z >= min.z && p.z <= max.z;
    public bool Intersects(Bounds b) => min.x <= b.max.x && max.x >= b.min.x && min.y <= b.max.y && max.y >= b.min.y && min.z <= b.max.z && max.z >= b.min.z;
    public Vector3[] Corners() => new[] {
        new Vector3(min.x, min.y, min.z), new Vector3(max.x, min.y, min.z), new Vector3(max.x, max.y, min.z), new Vector3(min.x, max.y, min.z),
        new Vector3(min.x, min.y, max.z), new Vector3(max.x, min.y, max.z), new Vector3(max.x, max.y, max.z), new Vector3(min.x, max.y, max.z) };
    public void Draw() { }
}
