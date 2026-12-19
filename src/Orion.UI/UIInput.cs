namespace Orion.UI;

public enum UIKey { None, Backspace, Delete, Enter, Escape, Tab, Left, Right, Up, Down, Home, End, F2, F5, A, C, V, Z, X, D, S, F, Y }

/// <summary>Per-frame input snapshot consumed by the immediate-mode UI.</summary>
public sealed class UIInput
{
    public Vector2 MousePos, MouseDelta, PrevMousePos;
    public bool LeftDown, LeftPressed, LeftReleased, RightDown, RightPressed, RightReleased, MiddleDown, MiddlePressed, DoubleClick;
    public float Wheel;
    public bool Ctrl, Shift, Alt;
    public string TypedText = "";
    readonly HashSet<UIKey> _keysDown = new();
    readonly HashSet<UIKey> _keysPressed = new();
    float _lastClickTime = -10f; Vector2 _lastClickPos;
    double _now;

    // Window event callbacks (wheel, typed characters, key presses, double clicks) fire *between* frames, before the
    // render loop calls BeginFrame. They are queued here and merged into the next frame instead of being discarded.
    bool _frameOpen;
    float _pendingWheel;
    string _pendingTyped = "";
    readonly HashSet<UIKey> _pendingKeys = new();
    bool _pendingDoubleClick;

    public void BeginFrame(double time)
    {
        _now = time;
        MouseDelta = MousePos - PrevMousePos; PrevMousePos = MousePos;
        Wheel = _pendingWheel; _pendingWheel = 0;
        TypedText = _pendingTyped; _pendingTyped = "";
        DoubleClick = _pendingDoubleClick; _pendingDoubleClick = false;
        _keysPressed.Clear();
        foreach (var k in _pendingKeys) _keysPressed.Add(k);
        _pendingKeys.Clear();
        _frameOpen = true;
    }

    public void EndFrame()
    {
        LeftPressed = LeftReleased = RightPressed = RightReleased = MiddlePressed = false;
        _frameOpen = false; // events from now until the next BeginFrame are queued for the next frame
    }

    public void SetMouse(Vector2 pos) => MousePos = pos;
    public void MouseDown(int button)
    {
        if (button == 0)
        {
            LeftDown = true; LeftPressed = true;
            double dt = _now - _lastClickTime;
            if (dt < 0.35 && Vector2.Distance(MousePos, _lastClickPos) < 6f)
            {
                if (_frameOpen) DoubleClick = true; else _pendingDoubleClick = true;
            }
            _lastClickTime = (float)_now; _lastClickPos = MousePos;
        }
        else if (button == 1) { RightDown = true; RightPressed = true; }
        else if (button == 2) { MiddleDown = true; MiddlePressed = true; }
    }
    public void MouseUp(int button)
    {
        if (button == 0) { LeftDown = false; LeftReleased = true; }
        else if (button == 1) { RightDown = false; RightReleased = true; }
        else if (button == 2) { MiddleDown = false; }
    }
    /// <summary>Adds wheel movement; only valid during a frame (scripts must call it after BeginFrame). Events between frames use the internal pending queue.</summary>
    public void Scroll(float wheel) { if (_frameOpen) Wheel += wheel; else _pendingWheel += wheel; }
    /// <summary>Forgets the last click so the next press is never treated as a double-click (used by synthetic input scripts).</summary>
    public void ResetClickHistory() { _lastClickTime = -10f; _lastClickPos = default; _pendingDoubleClick = false; }
    public void Char(char c) { if (char.IsControl(c)) return; if (_frameOpen) TypedText += c; else _pendingTyped += c; }
    public void KeyDown(UIKey k)
    {
        if (!_keysDown.Add(k)) return;
        if (_frameOpen) _keysPressed.Add(k); else _pendingKeys.Add(k);
    }
    public void KeyUp(UIKey k) => _keysDown.Remove(k);
    public bool KeyPressed(UIKey k) => _keysPressed.Contains(k);
    public bool KeyDownNow(UIKey k) => _keysDown.Contains(k);
}

public struct UIBatch
{
    public int TextureId;
    public Rect Clip;
    public int IndexStart, IndexCount;
}

/// <summary>Retained vertex/index/clip draw list with automatic batching by texture and scissor rectangle.</summary>
public sealed class UIDrawList
{
    public const int WhiteTexture = 0;
    public const int FontTexture = 1;

    public readonly List<UIVertex> Verts = new(4096);
    public readonly List<uint> Indices = new(8192);
    public readonly List<UIBatch> Batches = new(128);

    int _tex = WhiteTexture;
    Rect _clip = new(-100000, -100000, 200000, 200000);
    bool _batchOpen;
    int _batchStartI;
    int _batchTex;
    Rect _batchClip;

    public static readonly Rect InfiniteClip = new(-100000, -100000, 200000, 200000);

    public static uint Pack(Color c) => (uint)(Mathf.Clamp01(c.r) * 255f + 0.5f) | ((uint)(Mathf.Clamp01(c.g) * 255f + 0.5f) << 8) | ((uint)(Mathf.Clamp01(c.b) * 255f + 0.5f) << 16) | ((uint)(Mathf.Clamp01(c.a) * 255f + 0.5f) << 24);

    public void Clear()
    {
        Verts.Clear(); Indices.Clear(); Batches.Clear();
        _tex = WhiteTexture; _clip = InfiniteClip; _batchOpen = false;
    }

    public void SetTexture(int id) => _tex = id;
    public void SetClip(Rect clip) => _clip = clip;
    public Rect Clip => _clip;
    public int CurrentTexture => _tex;

    void SyncBatch()
    {
        if (_batchOpen && (_batchTex != _tex || _batchClip.x != _clip.x || _batchClip.y != _clip.y || _batchClip.width != _clip.width || _batchClip.height != _clip.height))
            CloseBatch();
        if (!_batchOpen)
        {
            _batchOpen = true; _batchTex = _tex; _batchClip = _clip; _batchStartI = Indices.Count;
        }
    }

    void CloseBatch()
    {
        if (!_batchOpen) return;
        int count = Indices.Count - _batchStartI;
        if (count > 0) Batches.Add(new UIBatch { TextureId = _batchTex, Clip = _batchClip, IndexStart = _batchStartI, IndexCount = count });
        _batchOpen = false;
    }

    public void Finish() => CloseBatch();

    public void Quad(Vector2 p0, Vector2 p1, Vector2 p2, Vector2 p3, Vector2 uv0, Vector2 uv1, Vector2 uv2, Vector2 uv3, Color color, Vector4 shape, Vector4 extra)
    {
        if (_clip.width <= 0 || _clip.height <= 0) return;
        SyncBatch();
        int b = Verts.Count;
        uint c = Pack(color);
        Verts.Add(new UIVertex { Pos = p0, UV = uv0, Color = c, Shape = shape, Extra = extra });
        Verts.Add(new UIVertex { Pos = p1, UV = uv1, Color = c, Shape = shape, Extra = extra });
        Verts.Add(new UIVertex { Pos = p2, UV = uv2, Color = c, Shape = shape, Extra = extra });
        Verts.Add(new UIVertex { Pos = p3, UV = uv3, Color = c, Shape = shape, Extra = extra });
        Indices.Add((uint)b); Indices.Add((uint)(b + 1)); Indices.Add((uint)(b + 2));
        Indices.Add((uint)b); Indices.Add((uint)(b + 2)); Indices.Add((uint)(b + 3));
    }

    public void Quad(Rect r, Color color, Vector4 shape, Vector4 extra, Vector4? uvRect = null)
    {
        var uv = uvRect ?? new Vector4(0, 0, 1, 1);
        Quad(new Vector2(r.x, r.y), new Vector2(r.x + r.width, r.y), new Vector2(r.x + r.width, r.y + r.height), new Vector2(r.x, r.y + r.height),
            new Vector2(uv.x, uv.y), new Vector2(uv.z, uv.y), new Vector2(uv.z, uv.w), new Vector2(uv.x, uv.w), color, shape, extra);
    }

    /// <summary>Filled rounded rectangle (SDF anti-aliased).</summary>
    public void Rect(Rect r, Color color, float radius = 0f)
    {
        if (r.width <= 0 || r.height <= 0) return;
        var shape = new Vector4(r.x + r.width * 0.5f, r.y + r.height * 0.5f, r.width * 0.5f, r.height * 0.5f);
        Quad(r, color, shape, new Vector4(MathF.Min(radius, MathF.Min(r.width, r.height) * 0.5f), 0, 0, 0));
    }

    /// <summary>Rounded rectangle outline drawn inside the rect bounds.</summary>
    public void Border(Rect r, Color color, float radius = 0f, float thickness = 1f)
    {
        if (r.width <= 0 || r.height <= 0) return;
        var shape = new Vector4(r.x + r.width * 0.5f, r.y + r.height * 0.5f, r.width * 0.5f, r.height * 0.5f);
        Quad(r, color, shape, new Vector4(MathF.Min(radius, MathF.Min(r.width, r.height) * 0.5f), thickness, 0, 4));
    }

    /// <summary>Soft drop shadow around a rounded rect.</summary>
    public void Shadow(Rect r, float radius, float blur, Color color)
    {
        var q = r.Expand(blur + 1f);
        var shape = new Vector4(r.x + r.width * 0.5f, r.y + r.height * 0.5f, r.width * 0.5f, r.height * 0.5f);
        Quad(q, color, shape, new Vector4(MathF.Min(radius, MathF.Min(r.width, r.height) * 0.5f), blur, 0, 5));
    }

    /// <summary>Textured quad. radius &gt;= 0 clips the texture with a rounded-rect SDF mask.</summary>
    public void Image(Rect r, int textureId, Color tint, float radius = -1f, Vector4? uvRect = null)
    {
        if (r.width <= 0 || r.height <= 0) return;
        int prev = _tex; _tex = textureId;
        if (radius >= 0)
        {
            var shape = new Vector4(r.x + r.width * 0.5f, r.y + r.height * 0.5f, r.width * 0.5f, r.height * 0.5f);
            Quad(r, tint, shape, new Vector4(MathF.Min(radius, MathF.Min(r.width, r.height) * 0.5f), 0, 0, 3), uvRect);
        }
        else
        {
            Quad(r, tint, default, new Vector4(0, 0, 0, 2), uvRect);
        }
        _tex = prev;
    }

    /// <summary>Solid colored triangle (icons, arrows, gizmo shapes).</summary>
    public void Triangle(Vector2 a, Vector2 b, Vector2 c, Color color)
    {
        if (_clip.width <= 0 || _clip.height <= 0) return;
        int prev = _tex; _tex = WhiteTexture;
        SyncBatch();
        int baseIdx = Verts.Count;
        uint col = Pack(color);
        var extra = new Vector4(0, 0, 0, 6);
        Verts.Add(new UIVertex { Pos = a, UV = Vector2.zero, Color = col, Shape = default, Extra = extra });
        Verts.Add(new UIVertex { Pos = b, UV = Vector2.zero, Color = col, Shape = default, Extra = extra });
        Verts.Add(new UIVertex { Pos = c, UV = Vector2.zero, Color = col, Shape = default, Extra = extra });
        Indices.Add((uint)baseIdx); Indices.Add((uint)(baseIdx + 1)); Indices.Add((uint)(baseIdx + 2));
        _tex = prev;
    }

    /// <summary>Anti-aliased line segment with round-ish thickness.</summary>
    public void Line(Vector2 a, Vector2 b, float thickness, Color color)
    {
        Vector2 d = b - a;
        float len = d.magnitude;
        if (len < 0.001f) return;
        Vector2 dir = d / len;
        Vector2 n = new(-dir.y, dir.x);
        float half = thickness * 0.5f + 1.0f;
        Vector2 off = n * half;
        Vector2 ext = dir * 1.0f;
        int prev = _tex; _tex = WhiteTexture;
        SyncBatch();
        int baseIdx = Verts.Count;
        uint col = Pack(color);
        var shape = new Vector4(a.x, a.y, b.x, b.y);
        var extra = new Vector4(thickness, 0, 0, 7);
        Vector2 p0 = a - off - ext, p1 = b - off + ext, p2 = b + off + ext, p3 = a + off - ext;
        Verts.Add(new UIVertex { Pos = p0, UV = Vector2.zero, Color = col, Shape = shape, Extra = extra });
        Verts.Add(new UIVertex { Pos = p1, UV = Vector2.zero, Color = col, Shape = shape, Extra = extra });
        Verts.Add(new UIVertex { Pos = p2, UV = Vector2.zero, Color = col, Shape = shape, Extra = extra });
        Verts.Add(new UIVertex { Pos = p3, UV = Vector2.zero, Color = col, Shape = shape, Extra = extra });
        Indices.Add((uint)baseIdx); Indices.Add((uint)(baseIdx + 1)); Indices.Add((uint)(baseIdx + 2));
        Indices.Add((uint)baseIdx); Indices.Add((uint)(baseIdx + 2)); Indices.Add((uint)(baseIdx + 3));
        _tex = prev;
    }

    public void Polyline(IReadOnlyList<Vector2> pts, float thickness, Color color, bool closed = false)
    {
        for (int i = 0; i + 1 < pts.Count; i++) Line(pts[i], pts[i + 1], thickness, color);
        if (closed && pts.Count > 2) Line(pts[^1], pts[0], thickness, color);
    }

    public void Circle(Vector2 center, float radius, Color color) => Rect(new Rect(center.x - radius, center.y - radius, radius * 2, radius * 2), color, radius);
    public void Ring(Vector2 center, float radius, Color color, float thickness = 1f) => Border(new Rect(center.x - radius, center.y - radius, radius * 2, radius * 2), color, radius, thickness);

    /// <summary>Emits a textured glyph quad using the font atlas texture.</summary>
    public void GlyphQuad(Rect r, Vector4 uv, Color color)
    {
        int prev = _tex;
        _tex = FontTexture;
        Quad(r, color, default, new Vector4(0, 0, 0, 1), uv);
        _tex = prev;
    }
}
