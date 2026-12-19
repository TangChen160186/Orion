using Orion.UI;

namespace Orion.Editor;

/// <summary>Vector icons painted procedurally with the UI draw list (no bitmap assets required).</summary>
public static class Icons
{
    static UIDrawList D => Gui.Draw;

    public static void Foldout(Vector2 center, bool expanded, Color c)
    {
        float s = 3.6f;
        if (expanded)
            D.Triangle(new Vector2(center.x - s, center.y - s * 0.6f), new Vector2(center.x + s, center.y - s * 0.6f), new Vector2(center.x, center.y + s * 0.8f), c);
        else
            D.Triangle(new Vector2(center.x - s * 0.6f, center.y - s), new Vector2(center.x + s * 0.8f, center.y), new Vector2(center.x - s * 0.6f, center.y + s), c);
    }

    public static void Cube(Rect r, Color c)
    {
        // isometric cube: 3 shaded faces
        float cx = r.center.x, cy = r.center.y;
        float s = MathF.Min(r.width, r.height) * 0.36f;
        var top = new Vector2(cx, cy - s * 1.15f);
        var ul = new Vector2(cx - s, cy - s * 0.55f);
        var ur = new Vector2(cx + s, cy - s * 0.55f);
        var ctr = new Vector2(cx, cy + s * 0.05f);
        var bl = new Vector2(cx - s, cy + s * 0.6f);
        var br = new Vector2(cx + s, cy + s * 0.6f);
        var bot = new Vector2(cx, cy + s * 1.2f);
        Color bright = new(MathF.Min(1, c.r * 1.25f + 0.04f), MathF.Min(1, c.g * 1.25f + 0.04f), MathF.Min(1, c.b * 1.25f + 0.04f), c.a);
        Color dark = c * 0.62f; dark.a = c.a;
        Color mid = c * 0.84f; mid.a = c.a;
        D.Triangle(top, ul, ctr, bright); D.Triangle(top, ctr, ur, bright);
        D.Triangle(ul, bl, ctr, mid); D.Triangle(ctr, bl, bot, mid);
        D.Triangle(ur, ctr, br, dark); D.Triangle(ctr, bot, br, dark);
    }

    public static void Sun(Rect r, Color c)
    {
        var ctr = r.center; float rad = MathF.Min(r.width, r.height) * 0.19f;
        D.Circle(ctr, rad, c);
        for (int i = 0; i < 8; i++)
        {
            float a = i * MathF.PI / 4f;
            Vector2 d = new(MathF.Cos(a), MathF.Sin(a));
            D.Line(ctr + d * (rad + 2f), ctr + d * (rad + 5.5f), 1.6f, c);
        }
    }

    public static void Camera(Rect r, Color c)
    {
        float w = r.width, h = r.height;
        var body = new Rect(r.x + w * 0.12f, r.y + h * 0.28f, w * 0.52f, h * 0.46f);
        D.Rect(body, c, 1.5f);
        D.Triangle(new Vector2(body.xMax - 1, body.center.y), new Vector2(r.x + w * 0.9f, r.y + h * 0.2f), new Vector2(r.x + w * 0.9f, r.y + h * 0.82f), c);
        // lens hole
        var hole = new Color(0, 0, 0, 0.55f);
        D.Circle(new Vector2(body.center.x, body.center.y), MathF.Min(w, h) * 0.11f, hole);
    }

    public static void LightBulb(Rect r, Color c)
    {
        var ctr = new Vector2(r.center.x, r.y + r.height * 0.4f);
        float rad = MathF.Min(r.width, r.height) * 0.26f;
        D.Circle(ctr, rad, c);
        D.Rect(new Rect(ctr.x - rad * 0.45f, ctr.y + rad * 0.8f, rad * 0.9f, rad * 0.55f), c, 1.5f);
        for (int i = 0; i < 5; i++)
        {
            float a = -MathF.PI * 0.5f + (i - 2) * 0.62f;
            Vector2 d = new(MathF.Cos(a), MathF.Sin(a));
            D.Line(ctr + d * (rad + 2f), ctr + d * (rad + 5f), 1.5f, c);
        }
    }

    public static void Sphere(Rect r, Color c)
    {
        var ctr = r.center; float rad = MathF.Min(r.width, r.height) * 0.32f;
        D.Circle(ctr, rad, c);
        D.Circle(ctr + new Vector2(-rad * 0.3f, -rad * 0.32f), rad * 0.32f, new Color(1, 1, 1, 0.35f));
    }

    public static void Folder(Rect r, Color c)
    {
        float w = r.width, h = r.height;
        var tab = new Rect(r.x + w * 0.1f, r.y + h * 0.22f, w * 0.36f, h * 0.16f);
        D.Rect(tab, c, 1.5f);
        var body = new Rect(r.x + w * 0.1f, r.y + h * 0.32f, w * 0.8f, h * 0.48f);
        D.Rect(body, c, 2f);
    }

    public static void File(Rect r, Color c, Color fold)
    {
        float x = r.x + r.width * 0.22f, y = r.y + r.height * 0.14f, w = r.width * 0.56f, h = r.height * 0.72f;
        D.Rect(new Rect(x, y, w, h), c, 1.5f);
        float s = w * 0.36f;
        D.Triangle(new Vector2(x + w - s, y), new Vector2(x + w, y + s), new Vector2(x + w - s, y + s), fold);
    }

    public static void Play(Rect r, Color c)
    {
        float x = r.x + r.width * 0.3f, y = r.y + r.height * 0.22f, w = r.width * 0.48f, h = r.height * 0.56f;
        D.Triangle(new Vector2(x, y), new Vector2(x + w, y + h * 0.5f), new Vector2(x, y + h), c);
    }

    public static void Pause(Rect r, Color c)
    {
        float w = r.width * 0.17f, h = r.height * 0.52f, y = r.y + r.height * 0.24f;
        D.Rect(new Rect(r.x + r.width * 0.28f, y, w, h), c, 1f);
        D.Rect(new Rect(r.x + r.width * 0.56f, y, w, h), c, 1f);
    }

    public static void Step(Rect r, Color c)
    {
        float y = r.y + r.height * 0.24f, h = r.height * 0.52f;
        D.Rect(new Rect(r.x + r.width * 0.28f, y, r.width * 0.15f, h), c, 1f);
        D.Triangle(new Vector2(r.x + r.width * 0.78f, y), new Vector2(r.x + r.width * 0.78f, y + h), new Vector2(r.x + r.width * 0.46f, y + h * 0.5f), c);
    }

    public static void Move(Rect r, Color c)
    {
        const float PI = MathF.PI;
        Vector2 c0 = r.center, d = new Vector2(r.width, r.height) * 0.34f;
        D.Line(c0 - new Vector2(d.x, 0), c0 + new Vector2(d.x, 0), 1.8f, c);
        D.Line(c0 - new Vector2(0, d.y), c0 + new Vector2(0, d.y), 1.8f, c);
        float a = 5f;
        D.Triangle(c0 + new Vector2(d.x + 4, 0), c0 + new Vector2(d.x - 3, -a), c0 + new Vector2(d.x - 3, a), c);
        D.Triangle(c0 + new Vector2(-d.x - 4, 0), c0 + new Vector2(-d.x + 3, -a), c0 + new Vector2(-d.x + 3, a), c);
        D.Triangle(c0 + new Vector2(0, -d.y - 4), c0 + new Vector2(-a, -d.y + 3), c0 + new Vector2(a, -d.y + 3), c);
        D.Triangle(c0 + new Vector2(0, d.y + 4), c0 + new Vector2(-a, d.y - 3), c0 + new Vector2(a, d.y - 3), c);
    }

    public static void Rotate(Rect r, Color c)
    {
        Vector2 c0 = r.center; float rad = MathF.Min(r.width, r.height) * 0.32f;
        // approximate a circular arrow with segments
        int seg = 14;
        for (int i = 0; i < seg; i++)
        {
            float a0 = -2.4f + i * (5.0f / seg), a1 = -2.4f + (i + 1) * (5.0f / seg);
            Vector2 p0 = c0 + new Vector2(MathF.Cos(a0), MathF.Sin(a0)) * rad;
            Vector2 p1 = c0 + new Vector2(MathF.Cos(a1), MathF.Sin(a1)) * rad;
            D.Line(p0, p1, 1.8f, c);
        }
        float ea = -2.4f;
        Vector2 tip = c0 + new Vector2(MathF.Cos(ea), MathF.Sin(ea)) * rad;
        Vector2 tang = new Vector2(-MathF.Sin(ea), MathF.Cos(ea));
        Vector2 nrm = new Vector2(MathF.Cos(ea), MathF.Sin(ea));
        D.Triangle(tip + tang * 5.5f, tip + nrm * 4.2f - tang * 1f, tip - nrm * 4.2f - tang * 1f, c);
    }

    public static void Scale(Rect r, Color c)
    {
        Vector2 c0 = r.center; float s = MathF.Min(r.width, r.height) * 0.26f;
        var box = new Rect(c0.x - s, c0.y - s, s * 2, s * 2);
        D.Border(box, c, 1.5f, 1.6f);
        D.Line(new Vector2(c0.x - s * 0.2f, c0.y + s * 0.2f), new Vector2(c0.x + s * 0.95f, c0.y - s * 0.95f), 1.8f, c);
        D.Triangle(new Vector2(c0.x + s * 1.15f, c0.y - s * 1.15f), new Vector2(c0.x + s * 0.45f, c0.y - s * 1.0f), new Vector2(c0.x + s * 1.0f, c0.y - s * 0.45f), c);
    }

    public static void Hand(Rect r, Color c)
    {
        Vector2 c0 = r.center; float s = MathF.Min(r.width, r.height);
        D.Rect(new Rect(c0.x - s * 0.17f, c0.y - s * 0.05f, s * 0.34f, s * 0.36f), c, 3f);
        for (int i = 0; i < 4; i++)
            D.Rect(new Rect(c0.x - s * 0.2f + i * s * 0.105f, c0.y - s * 0.3f + MathF.Abs(i - 1.5f) * s * 0.04f, s * 0.075f, s * 0.3f), c, 2f);
    }

    public static void Search(Rect r, Color c)
    {
        Vector2 c0 = new(r.x + r.width * 0.42f, r.y + r.height * 0.42f); float rad = MathF.Min(r.width, r.height) * 0.24f;
        D.Ring(c0, rad, c, 1.6f);
        D.Line(c0 + new Vector2(rad * 0.72f, rad * 0.72f), c0 + new Vector2(rad * 1.75f, rad * 1.75f), 1.8f, c);
    }

    public static void Plus(Rect r, Color c)
    {
        Vector2 c0 = r.center; float s = MathF.Min(r.width, r.height) * 0.28f;
        D.Line(c0 - new Vector2(s, 0), c0 + new Vector2(s, 0), 1.8f, c);
        D.Line(c0 - new Vector2(0, s), c0 + new Vector2(0, s), 1.8f, c);
    }

    public static void Close(Rect r, Color c)
    {
        Vector2 c0 = r.center; float s = MathF.Min(r.width, r.height) * 0.24f;
        D.Line(c0 + new Vector2(-s, -s), c0 + new Vector2(s, s), 1.8f, c);
        D.Line(c0 + new Vector2(s, -s), c0 + new Vector2(-s, s), 1.8f, c);
    }

    public static void Info(Rect r, Color c)
    {
        Vector2 c0 = r.center; float rad = MathF.Min(r.width, r.height) * 0.3f;
        D.Circle(c0, rad, c);
        D.Rect(new Rect(c0.x - 1, c0.y - rad * 0.1f, 2, rad * 0.62f), Color.white, 1f);
        D.Circle(new Vector2(c0.x, c0.y - rad * 0.42f), 1.3f, Color.white);
    }

    public static void Warning(Rect r, Color c)
    {
        float x = r.x + r.width * 0.15f, w = r.width * 0.7f, y = r.y + r.height * 0.16f, h = r.height * 0.68f;
        D.Triangle(new Vector2(x + w * 0.5f, y), new Vector2(x + w, y + h), new Vector2(x, y + h), c);
        D.Rect(new Rect(x + w * 0.5f - 1.1f, y + h * 0.32f, 2.2f, h * 0.36f), Color.Hex(0x1C1C1C), 1f);
        D.Circle(new Vector2(x + w * 0.5f, y + h * 0.82f), 1.4f, Color.Hex(0x1C1C1C));
    }

    public static void Error(Rect r, Color c)
    {
        var ctr = r.center; float rad = MathF.Min(r.width, r.height) * 0.3f;
        D.Circle(ctr, rad, c);
        float s = rad * 0.5f;
        D.Line(ctr + new Vector2(-s, -s), ctr + new Vector2(s, s), 1.8f, Color.white);
        D.Line(ctr + new Vector2(s, -s), ctr + new Vector2(-s, s), 1.8f, Color.white);
    }

    public static void Curve(Rect r, Color c)
    {
        var pts = new List<Vector2>();
        for (int i = 0; i <= 16; i++)
        {
            float t = i / 16f;
            float x = r.x + r.width * (0.1f + 0.8f * t);
            float y = r.center.y - MathF.Sin(t * MathF.PI * 2f) * r.height * 0.24f;
            pts.Add(new Vector2(x, y));
        }
        D.Polyline(pts, 1.7f, c);
    }

    public static void Gear(Rect r, Color c)
    {
        var ctr = r.center; float rad = MathF.Min(r.width, r.height) * 0.26f;
        for (int i = 0; i < 8; i++)
        {
            float a = i * MathF.PI / 4f;
            Vector2 d = new(MathF.Cos(a), MathF.Sin(a));
            D.Line(ctr + d * rad, ctr + d * (rad + 3.2f), 2.6f, c);
        }
        D.Circle(ctr, rad, c);
        D.Circle(ctr, rad * 0.45f, Theme.BgToolbar);
    }

    public static void Grid(Rect r, Color c)
    {
        float x0 = r.x + r.width * 0.16f, y0 = r.y + r.height * 0.18f, w = r.width * 0.68f, h = r.height * 0.64f;
        D.Border(new Rect(x0, y0, w, h), c, 1f, 1.4f);
        D.Line(new Vector2(x0 + w / 3, y0), new Vector2(x0 + w / 3, y0 + h), 1.2f, c);
        D.Line(new Vector2(x0 + w * 2 / 3, y0), new Vector2(x0 + w * 2 / 3, y0 + h), 1.2f, c);
        D.Line(new Vector2(x0, y0 + h / 3), new Vector2(x0 + w, y0 + h / 3), 1.2f, c);
        D.Line(new Vector2(x0, y0 + h * 2 / 3), new Vector2(x0 + w, y0 + h * 2 / 3), 1.2f, c);
    }

    // ================================================================== flat line-style glyphs (v0.4 icon set)
    // 物体图标按类型区分：网格按基础体形状（方盒/球/圆环/平面/圆柱）画线性线框，空物体与分组用菱形/虚线框，
    // 灯光/相机也改为线条风格，取代之前所有物体共用的立体渐变方块。

    static void StrokeRect(Rect r, Color c, float t = 1.5f) => D.Border(r, c, 2f, t);

    /// <summary>Flat isometric wireframe box (used for cube-like meshes and generic meshes).</summary>
    public static void CubeOutline(Rect r, Color c, float t = 1.5f)
    {
        float cx = r.center.x, cy = r.center.y;
        float s = MathF.Min(r.width, r.height) * 0.30f;
        var top = new Vector2(cx, cy - s * 1.45f);
        var ul = new Vector2(cx - s * 1.25f, cy - s * 0.72f);
        var ur = new Vector2(cx + s * 1.25f, cy - s * 0.72f);
        var ctr = new Vector2(cx, cy);
        var bl = new Vector2(cx - s * 1.25f, cy + s * 0.72f);
        var br = new Vector2(cx + s * 1.25f, cy + s * 0.72f);
        var bot = new Vector2(cx, cy + s * 1.45f);
        // faint top face tint for depth
        D.Triangle(top, ul, ctr, new Color(c.r, c.g, c.b, c.a * 0.22f));
        D.Triangle(top, ctr, ur, new Color(c.r, c.g, c.b, c.a * 0.22f));
        D.Line(top, ul, t, c); D.Line(top, ur, t, c);
        D.Line(ul, bl, t, c); D.Line(ur, br, t, c);
        D.Line(bl, bot, t, c); D.Line(br, bot, t, c);
        D.Line(ul, ctr, t * 0.9f, c); D.Line(ur, ctr, t * 0.9f, c); D.Line(ctr, bot, t * 0.9f, c);
    }

    /// <summary>Flat sphere outline with a small specular dot.</summary>
    public static void SphereOutline(Rect r, Color c, float t = 1.5f)
    {
        var ctr = r.center; float rad = MathF.Min(r.width, r.height) * 0.32f;
        D.Ring(ctr, rad, c, t);
        D.Circle(ctr + new Vector2(-rad * 0.34f, -rad * 0.34f), rad * 0.26f, c);
        D.Line(ctr + new Vector2(rad * 0.62f, rad * 0.42f), ctr + new Vector2(rad * 0.2f, rad * 0.72f), t * 0.85f, new Color(c.r, c.g, c.b, c.a * 0.65f));
    }

    /// <summary>Flat torus: two concentric rings.</summary>
    public static void TorusOutline(Rect r, Color c, float t = 1.5f)
    {
        var ctr = r.center; float rad = MathF.Min(r.width, r.height) * 0.34f;
        D.Ring(ctr, rad, c, t);
        D.Ring(ctr, rad * 0.46f, c, t * 0.95f);
    }

    /// <summary>Flat plane / quad: slanted parallelogram outline with a subtle grid line.</summary>
    public static void PlaneOutline(Rect r, Color c, float t = 1.5f)
    {
        var ctr = r.center; float s = MathF.Min(r.width, r.height) * 0.30f;
        var a = new Vector2(ctr.x - s * 1.35f, ctr.y + s * 0.85f);
        var b = new Vector2(ctr.x - s * 0.35f, ctr.y - s * 0.85f);
        var cc = new Vector2(ctr.x + s * 1.35f, ctr.y - s * 0.85f);
        var d = new Vector2(ctr.x + s * 0.35f, ctr.y + s * 0.85f);
        D.Triangle(a, b, cc, new Color(c.r, c.g, c.b, c.a * 0.16f));
        D.Triangle(a, cc, d, new Color(c.r, c.g, c.b, c.a * 0.16f));
        D.Line(a, b, t, c); D.Line(b, cc, t, c); D.Line(cc, d, t, c); D.Line(d, a, t, c);
        D.Line(a, cc, t * 0.7f, new Color(c.r, c.g, c.b, c.a * 0.55f));
    }

    /// <summary>Flat cylinder outline.</summary>
    public static void CylinderOutline(Rect r, Color c, float t = 1.5f)
    {
        var ctr = r.center; float rx = MathF.Min(r.width, r.height) * 0.26f, h = MathF.Min(r.width, r.height) * 0.27f;
        var top = new Vector2(ctr.x, ctr.y - h);
        var bot = new Vector2(ctr.x, ctr.y + h);
        D.Ring(top, rx, c, t);          // top ellipse (circle approximation)
        D.Line(new Vector2(top.x - rx, top.y), new Vector2(bot.x - rx, bot.y), t, c);
        D.Line(new Vector2(top.x + rx, top.y), new Vector2(bot.x + rx, bot.y), t, c);
        // bottom arc
        D.Line(new Vector2(bot.x - rx, bot.y), new Vector2(bot.x, bot.y + rx), t, c);
        D.Line(new Vector2(bot.x + rx, bot.y), new Vector2(bot.x, bot.y + rx), t, c);
    }

    /// <summary>Diamond outline used for empty / group objects.</summary>
    public static void EmptyGlyph(Rect r, Color c, bool filledCenter = false, float t = 1.4f)
    {
        var ctr = r.center; float s = MathF.Min(r.width, r.height) * 0.28f;
        var top = new Vector2(ctr.x, ctr.y - s * 1.25f);
        var right = new Vector2(ctr.x + s * 1.2f, ctr.y);
        var bot = new Vector2(ctr.x, ctr.y + s * 1.25f);
        var left = new Vector2(ctr.x - s * 1.2f, ctr.y);
        D.Line(top, right, t, c); D.Line(right, bot, t, c); D.Line(bot, left, t, c); D.Line(left, top, t, c);
        if (filledCenter) D.Circle(ctr, s * 0.38f, c);
        else D.Circle(ctr, s * 0.22f, new Color(c.r, c.g, c.b, c.a * 0.75f));
    }

    /// <summary>Picks a distinctive flat glyph from the mesh's base shape name.</summary>
    public static void MeshGlyph(string meshName, Rect r, Color c)
    {
        string n = (meshName ?? "").ToLowerInvariant();
        if (n.Contains("sphere") || n.Contains("ball")) SphereOutline(r, c);
        else if (n.Contains("torus") || n.Contains("ring")) TorusOutline(r, c);
        else if (n.Contains("plane") || n.Contains("quad") || n.Contains("ground")) PlaneOutline(r, c);
        else if (n.Contains("cyl") || n.Contains("capsule") || n.Contains("pillar")) CylinderOutline(r, c);
        else CubeOutline(r, c);
    }

    // ---- flat restyle of camera & light glyphs
    public static void CameraFlat(Rect r, Color c)
    {
        float w = r.width, h = r.height;
        var body = new Rect(r.x + w * 0.10f, r.y + h * 0.30f, w * 0.52f, h * 0.42f);
        StrokeRect(body, c, 1.4f);
        var lens = new Vector2(body.center.x, body.center.y);
        D.Ring(lens, MathF.Min(w, h) * 0.085f, c, 1.3f);
        var tri = new[] { new Vector2(body.xMax - 1, body.center.y), new Vector2(r.x + w * 0.90f, r.y + h * 0.24f), new Vector2(r.x + w * 0.90f, r.y + h * 0.78f) };
        D.Line(tri[0], tri[1], 1.5f, c); D.Line(tri[1], tri[2], 1.5f, c); D.Line(tri[2], tri[0], 1.5f, c);
    }

    public static void LightFlat(Rect r, Color c)
    {
        var ctr = new Vector2(r.center.x, r.y + r.height * 0.40f);
        float rad = MathF.Min(r.width, r.height) * 0.24f;
        D.Ring(ctr, rad, c, 1.5f);
        D.Rect(new Rect(ctr.x - rad * 0.55f, ctr.y + rad + 1.2f, rad * 1.1f, rad * 0.55f), c, 1.2f);
        for (int i = 0; i < 5; i++)
        {
            float a = -MathF.PI * 0.5f + (i - 2) * 0.66f;
            Vector2 d = new(MathF.Cos(a), MathF.Sin(a));
            D.Line(ctr + d * (rad + 2.2f), ctr + d * (rad + 5f), 1.4f, c);
        }
    }

    /// <summary>Scene asset glyph: outlined frame with a mountain and a sun dot.</summary>
    public static void SceneGlyph(Rect r, Color c)
    {
        float x = r.x + r.width * 0.14f, y = r.y + r.height * 0.16f, w = r.width * 0.72f, h = r.height * 0.68f;
        D.Border(new Rect(x, y, w, h), c, 2f, 1.4f);
        float bx = x + 1.5f, by = y + h - 1.5f, bw = w - 3f, bh = h - 3f;
        // mountain silhouette
        D.Triangle(new Vector2(bx + bw * 0.02f, by), new Vector2(bx + bw * 0.42f, by - bh * 0.68f), new Vector2(bx + bw * 0.74f, by), c);
        D.Triangle(new Vector2(bx + bw * 0.48f, by), new Vector2(bx + bw * 0.72f, by - bh * 0.42f), new Vector2(bx + bw * 0.98f, by), c);
        // sun
        D.Circle(new Vector2(bx + bw * 0.74f, by - bh * 0.76f), 1.7f, c);
    }

    /// <summary>Shader Graph glyph: two linked nodes flowing into an output node.</summary>
    public static void NodeGraph(Rect r, Color c)
    {
        float w = r.width, h = r.height;
        var n1 = new Rect(r.x + w * 0.06f, r.y + h * 0.16f, w * 0.36f, h * 0.26f);
        var n2 = new Rect(r.x + w * 0.06f, r.y + h * 0.60f, w * 0.36f, h * 0.26f);
        var n3 = new Rect(r.x + w * 0.58f, r.y + h * 0.34f, w * 0.36f, h * 0.34f);
        D.Border(n1, c, 1.6f, 1.4f); D.Border(n2, c, 1.6f, 1.4f);
        D.Rect(n3, c, 1.6f);
        Color line = new(c.r, c.g, c.b, c.a * 0.85f);
        D.Line(new Vector2(n1.xMax, n1.center.y), new Vector2(n3.x, n3.center.y - h * 0.08f), 1.3f, line);
        D.Line(new Vector2(n2.xMax, n2.center.y), new Vector2(n3.x, n3.center.y + h * 0.08f), 1.3f, line);
        D.Circle(new Vector2(n1.xMax, n1.center.y), 1.5f, c);
        D.Circle(new Vector2(n2.xMax, n2.center.y), 1.5f, c);
    }
}
